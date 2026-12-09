using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Security.Principal;
using System.Text.Json;

namespace GeurtsESOBeastUI;

internal static class EsoCrashReporter
{
    private const string EsoFailures = "*[System[(Provider[@Name='Application Error'] and EventID=1000) or " +
        "(Provider[@Name='Application Hang'] and EventID=1002)] and " +
        "EventData[Data[@Name='AppName']='eso64.exe' or Data[@Name='AppName']='eso.exe']]";
    private static readonly string Outbox = Path.Combine(UpdaterSettings.DataDirectory, "CrashReports");
    private static readonly string EvidenceRoot = Path.Combine(UpdaterSettings.DataDirectory, "CrashEvidence");

    internal static async Task RunAsync(int session, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await MonitorAsync(session, stopping);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                UpdaterSettings.Log($"ESO crash monitoring will restart. {error.GetType().Name}");
            }

            try { await Task.Delay(TimeSpan.FromSeconds(10), stopping); }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { return; }
        }
    }

    private static async Task MonitorAsync(int session, CancellationToken stopping)
    {
        using var account = WindowsIdentity.GetCurrent();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        using var github = new GitHubCrashIssues();
        using var processExits = new EsoProcessExitMonitor();
        var events = new ConcurrentQueue<CrashSummary>();
        var hangs = new ConcurrentQueue<EsoApplicationHang>();
        var pendingSummaries = new Queue<CrashSummary>();
        var seenReporters = new HashSet<(int Id, DateTime Started)>();
        var recentGames = new Dictionary<(int Id, long Started), DateTimeOffset>();
        var evidence = new Dictionary<DateTimeOffset, (DateTimeOffset RetryUntil, EsoProcessExit? Exit,
            EsoApplicationHang? Hang, DateTimeOffset? LogCutoff, Guid? WindowsReportId, EsoReporterObservation? Reporter,
            EsoApplicationError? WindowsError)>();

        void ScheduleEvidence(DateTimeOffset occurredAt, DateTimeOffset observedAt, EsoProcessExit? exit = null,
            EsoApplicationHang? hang = null, DateTimeOffset? logCutoff = null, Guid? windowsReportId = null,
            EsoReporterObservation? reporterObservation = null, EsoApplicationError? windowsError = null)
        {
            var eligible = evidence.Where(entry =>
                (exit is null || entry.Value.Exit is null) && (hang is null || entry.Value.Hang is null)
                && (windowsReportId is null || entry.Value.WindowsReportId is null || entry.Value.WindowsReportId == windowsReportId)
                && (reporterObservation is null || entry.Value.Reporter is null)
                && (windowsError is null || entry.Value.WindowsError is null || windowsError == entry.Value.WindowsError)
                && (exit is not { } gameExit || entry.Value.WindowsError?.Matches(gameExit) != false)
                && (entry.Value.Exit is not { } previousExit || windowsError?.Matches(previousExit) != false));
            var existing = eligible.FirstOrDefault(entry =>
                (exit is { } gameExit && entry.Value.WindowsError?.Matches(gameExit) == true)
                || (entry.Value.Exit is { } previousExit && windowsError?.Matches(previousExit) == true));
            if (existing.Key == default)
                existing = eligible.FirstOrDefault(entry =>
                    (exit is { } gameExit && entry.Value.Reporter?.Matches(gameExit) == true)
                    || (entry.Value.Exit is { } previousExit && reporterObservation?.Matches(previousExit) == true));
            if (existing.Key == default)
                existing = eligible.FirstOrDefault(entry => (entry.Key - occurredAt).Duration() <= TimeSpan.FromSeconds(3)
                    && (exit is null || entry.Value.Reporter is null)
                    && (reporterObservation is null || entry.Value.Exit is null));

            var bundleTime = existing.Key == default ? occurredAt : existing.Key;
            // Bundle directory names have millisecond precision.
            while (existing.Key == default && evidence.Keys.Any(time =>
                time.ToUnixTimeMilliseconds() == bundleTime.ToUnixTimeMilliseconds()))
                bundleTime = bundleTime.AddMilliseconds(1);
            evidence[bundleTime] = (observedAt + CrashEvidenceArchive.RetryWindow, exit ?? existing.Value.Exit,
                hang ?? existing.Value.Hang, logCutoff ?? existing.Value.LogCutoff,
                windowsReportId ?? existing.Value.WindowsReportId, reporterObservation ?? existing.Value.Reporter,
                windowsError ?? existing.Value.WindowsError);
        }
        EventLogWatcher? windows = null;
        CancellationTokenSource? enabled = null;
        var upload = Task.CompletedTask;
        var nextUpload = DateTimeOffset.MinValue;
        var lastGame = DateTimeOffset.MinValue;
        var lastWindowsCrash = DateTimeOffset.MinValue;
        CrashSummary? reporter = null;

        try
        {
            do
            {
                var settings = UpdaterSettings.Load();
                if (!settings.ReportCrashes || !UpdaterSettings.IsRegisteredWatcher())
                {
                    if (enabled is not null)
                    {
                        windows?.Dispose();
                        windows = null;
                        await enabled.CancelAsync();
                        await upload;
                        enabled.Dispose();
                        enabled = null;
                        events.Clear();
                        hangs.Clear();
                        pendingSummaries.Clear();
                        recentGames.Clear();
                        evidence.Clear();
                        processExits.Clear();
                        reporter = null;
                    }
                    continue;
                }

                var now = DateTimeOffset.UtcNow;
                if (enabled is null)
                {
                    enabled = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                    windows = WatchWindowsEvents(account.User, events, hangs);
                    nextUpload = now;
                    UpdaterSettings.Log("ESO crash reporting is monitoring this Windows session.");
                }

                var running = EsoWatcher.FindGameProcesses(session);
                if (running.Count != 0) lastGame = now;
                foreach (var game in running) recentGames[game] = now;
                foreach (var game in recentGames.Where(entry => now - entry.Value > EsoProcessExitMonitor.ProcessHistoryRetention)
                    .Select(entry => entry.Key).ToArray())
                    recentGames.Remove(game);
                foreach (var current in FindEsoReporters(session))
                {
                    if (seenReporters.Add((current.Id, current.Started)) && now - lastGame < TimeSpan.FromMinutes(1))
                    {
                        var occurredAt = new DateTimeOffset(current.Started);
                        reporter = CrashSummary.Create(occurredAt, true, ReadGameVersion(current.Game), null, null, null, null, null, settings);
                        ScheduleEvidence(occurredAt, now,
                            reporterObservation: EsoReporterObservation.Create(occurredAt, current.Game, recentGames));
                    }
                }
                seenReporters.RemoveWhere(process => now.UtcDateTime - process.Started > TimeSpan.FromDays(1));

                while (events.TryDequeue(out var report))
                {
                    lastWindowsCrash = report.OccurredAt;
                    ScheduleEvidence(report.OccurredAt, now, windowsReportId: report.WindowsReportId, windowsError: report.WindowsError);
                    pendingSummaries.Enqueue(report);
                }
                foreach (var exit in processExits.Observe(running))
                {
                    UpdaterSettings.Log($"ESO client exited with code {exit.ExitCode} at {exit.OccurredAt:O}. Checking for local crash evidence.");
                    ScheduleEvidence(exit.OccurredAt, now, exit);
                }
                while (hangs.TryDequeue(out var hang))
                {
                    var started = hang.StartedAt.LocalDateTime.Ticks;
                    if (!recentGames.ContainsKey((hang.ProcessId, started))) continue;
                    var successor = recentGames.Keys.Where(game => game.Started > started)
                        .Select(game => (long?)game.Started).Min();
                    DateTimeOffset? logCutoff = successor is long ticks
                        ? new DateTimeOffset(new DateTime(ticks, DateTimeKind.Local)).AddTicks(-1)
                        : null;
                    var identity = new EsoProcessIdentity(hang.ProcessId, hang.StartedAt);
                    var samples = processExits.SamplesBefore(identity, hang.OccurredAt);
                    ScheduleEvidence(hang.OccurredAt, now, hang: hang with { RecentSamples = samples }, logCutoff: logCutoff);
                    UpdaterSettings.Log("Windows recorded an ESO application hang. Checking for local diagnostic evidence.");
                }
                foreach (var (occurredAt, (retryUntil, exit, hang, logCutoff, windowsReportId, observedReporter, windowsError)) in evidence.ToArray())
                {
                    if (now >= retryUntil)
                    {
                        evidence.Remove(occurredAt);
                        continue;
                    }
                    TryCaptureEvidence(settings, occurredAt, exit, hang, logCutoff, windowsReportId, observedReporter,
                        windowsError);
                }
                while (pendingSummaries.TryPeek(out var summary) && TryQueue(summary))
                    pendingSummaries.Dequeue();

                if (reporter is not null && now - reporter.OccurredAt > TimeSpan.FromSeconds(30))
                {
                    if ((reporter.OccurredAt - lastWindowsCrash).Duration() <= TimeSpan.FromSeconds(45) || TryQueue(reporter))
                        reporter = null;
                }

                if (upload.IsCompleted && now >= nextUpload)
                {
                    nextUpload = now.AddMinutes(1);
                    upload = SendNextAsync(github, enabled.Token);
                }
            }
            while (await timer.WaitForNextTickAsync(stopping));
        }
        finally
        {
            windows?.Dispose();
            if (enabled is not null)
            {
                await enabled.CancelAsync();
                await upload;
                enabled.Dispose();
            }
        }
    }

    private static void TryCaptureEvidence(UpdaterSettings settings, DateTimeOffset occurredAt, EsoProcessExit? exit,
        EsoApplicationHang? hang, DateTimeOffset? logCutoff, Guid? windowsReportId, EsoReporterObservation? reporter,
        EsoApplicationError? windowsError)
    {
        try
        {
            if (CrashEvidenceArchive.Capture(settings.ResolveAddOnsPath(), occurredAt, EvidenceRoot, exit, hang, logCutoff, windowsReportId,
                reporter?.OccurredAt, windowsError, reporter?.ClientStartedAt) > 0)
                UpdaterSettings.Log("Preserved local ESO crash evidence.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            UpdaterSettings.Log($"Could not preserve local ESO crash evidence. {error.GetType().Name}");
        }
    }

    private static EventLogWatcher? WatchWindowsEvents(SecurityIdentifier? user, ConcurrentQueue<CrashSummary> events,
        ConcurrentQueue<EsoApplicationHang> hangs)
    {
        EventLogWatcher? watcher = null;
        try
        {
            watcher = new EventLogWatcher(new EventLogQuery("Application", PathType.LogName, EsoFailures));
            watcher.EventRecordWritten += (_, args) =>
            {
                using var record = args.EventRecord;
                try
                {
                    if (record?.UserId is not { } owner) return;
                    if (record.Id == 1002)
                    {
                        if ((owner == user || owner.IsWellKnown(WellKnownSidType.LocalSystemSid))
                            && UpdaterSettings.Load().ReportCrashes
                            && EsoApplicationHang.Read(record.ToXml(), record.TimeCreated?.ToUniversalTime() ?? DateTime.UtcNow) is { } hang)
                            hangs.Enqueue(hang);
                        return;
                    }
                    if (owner != user) return;
                    var settings = UpdaterSettings.Load();
                    if (settings.ReportCrashes) events.Enqueue(CrashSummary.FromEvent(record, settings));
                }
                catch (Exception error)
                {
                    UpdaterSettings.Log($"Could not collect the ESO crash event. {error.GetType().Name}");
                }
            };
            watcher.Enabled = true;
            return watcher;
        }
        catch (Exception error) when (error is EventLogException or UnauthorizedAccessException)
        {
            watcher?.Dispose();
            UpdaterSettings.Log("Windows crash events are unavailable. Monitoring the ESO crash reporter process.");
            return null;
        }
    }

    private static IEnumerable<(int Id, DateTime Started, string Game)> FindEsoReporters(int session)
    {
        foreach (var process in Process.GetProcessesByName("ZoCrashReporter"))
        {
            using (process)
            {
                (int Id, DateTime Started, string Game)? found = null;
                try
                {
                    var executable = process.MainModule?.FileName;
                    if (process.SessionId == session && executable is not null &&
                        executable.EndsWith(@"\game\client\ZoCrashReporter.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        var game = Path.Combine(Path.GetDirectoryName(executable)!, "eso64.exe");
                        if (File.Exists(game)) found = (process.Id, process.StartTime.ToUniversalTime(), game);
                    }
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
                if (found is { } match) yield return match;
            }
        }
    }

    private static string? ReadGameVersion(string game)
    {
        try { return FileVersionInfo.GetVersionInfo(game).FileVersion; }
        catch (IOException) { return null; }
        catch (Win32Exception) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static void Queue(CrashSummary report)
    {
        report = report.Redacted();
        Directory.CreateDirectory(Outbox);
        var path = Path.Combine(Outbox, report.Signature() + ".json");
        if (File.Exists(path) || File.Exists(Path.ChangeExtension(path, ".sent"))) return;
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(report));
            File.Move(temporary, path, overwrite: false);
            UpdaterSettings.Log($"Queued ESO crash summary {report.Signature()}.");
        }
        finally { File.Delete(temporary); }
    }

    private static bool TryQueue(CrashSummary report)
    {
        try
        {
            Queue(report);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            UpdaterSettings.Log("The crash summary queue is unavailable. Queueing will retry.");
            return false;
        }
    }

    internal static async Task SendNextAsync(GitHubCrashIssues github, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(Outbox)) return;
        try
        {
            var path = Directory.EnumerateFiles(Outbox, "*.json").Order(StringComparer.Ordinal).FirstOrDefault();
            if (path is null) return;
            CrashSummary report;
            try
            {
                report = JsonSerializer.Deserialize<CrashSummary>(await File.ReadAllTextAsync(path, cancellationToken))
                    ?? throw new JsonException("Empty crash summary.");
            }
            catch (JsonException)
            {
                File.Move(path, Path.ChangeExtension(path, ".invalid"), overwrite: true);
                UpdaterSettings.Log("Set aside an unreadable crash summary.");
                return;
            }
            cancellationToken.ThrowIfCancellationRequested();
            var issue = await github.SendAsync(report, cancellationToken);
            File.Move(path, Path.ChangeExtension(path, ".sent"), overwrite: true);
            UpdaterSettings.Log($"ESO crash summary available at {GitHubReleases.RepositoryUrl}/issues/{issue}.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        {
            UpdaterSettings.Log(error.Message);
        }
        catch (Exception error)
        {
            UpdaterSettings.Log($"Crash report delivery will retry. {error.GetType().Name}");
        }
    }
}
