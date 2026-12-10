using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Security.Principal;
using System.Xml.Linq;

namespace GeurtsESOBeastUI;

internal static class EsoCrashReporter
{
    private static readonly string Outbox = Path.Combine(UpdaterSettings.DataDirectory, "CrashReports");
    private static readonly string EvidenceRoot = Path.Combine(UpdaterSettings.DataDirectory, "CrashEvidence");
    private static readonly string ClosedSessionRoot = Path.Combine(UpdaterSettings.DataDirectory, "SessionEvidence");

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
        var summaries = new EsoCrashSummaryQueue(UpdaterSettings.Log);
        var seenReporters = new HashSet<(int Id, DateTime Started)>();
        var recentGames = new Dictionary<(int Id, long Started), EsoRecentClient>();
        (int Id, long Started)? previouslyOnlyClient = null;
        var recoveredReports = new Dictionary<Guid, EsoProcessIdentity>();
        var evidence = new EsoCrashEvidenceQueue();
        var closedSessions = new EsoCrashEvidenceQueue();
        var outbox = new EsoCrashOutbox(Outbox, UpdaterSettings.Log);
        var windows = new EsoWindowsEventSubscription(
            (since, admit, reportFailure) => WatchWindowsEvents(account.User, events, hangs, since, admit, reportFailure),
            UpdaterSettings.Log);
        CancellationTokenSource? enabled = null;
        var upload = Task.CompletedTask;
        var nextUpload = DateTimeOffset.MinValue;
        var settingsUnavailable = false;

        try
        {
            do
            {
                var settings = UpdaterSettings.LoadForWatcher("ESO crash monitoring", ref settingsUnavailable);
                if (settings is null) continue;
                if (!settings.ReportCrashes || !UpdaterSettings.IsRegisteredWatcher())
                {
                    if (enabled is not null)
                    {
                        windows.Stop();
                        await enabled.CancelAsync();
                        await upload;
                        enabled.Dispose();
                        enabled = null;
                        events.Clear();
                        hangs.Clear();
                        summaries.Clear();
                        recentGames.Clear();
                        previouslyOnlyClient = null;
                        recoveredReports.Clear();
                        evidence.Clear();
                        closedSessions.Clear();
                        processExits.Clear();
                    }
                    continue;
                }

                var now = DateTimeOffset.UtcNow;
                if (enabled is null)
                {
                    enabled = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                    nextUpload = now;
                    UpdaterSettings.Log("ESO crash reporting is monitoring this Windows session.");
                }

                windows.Poll(now);
                var running = EsoWatcher.FindGameProcesses(session);
                var exits = processExits.Observe(running).ToArray();
                (int Id, long Started)? onlyClient = running.Count == 1 ? running.Single() : null;
                foreach (var game in running)
                {
                    var gamePath = processExits.GetGamePath(game);
                    recentGames.TryGetValue(game, out var previous);
                    var checkpoint = previous.LoadingCheckpoint;
                    if (onlyClient == game)
                    {
                        checkpoint ??= new EsoLiveLoadingCheckpoint(now);
                        if (previouslyOnlyClient != game) checkpoint.Resume(now);
                        if (gamePath is not null)
                            checkpoint.Sample(EsoFolders.ResolveCrashAddOns(settings.ResolveAddOnsPath(), gamePath), now);
                    }
                    recentGames[game] = new EsoRecentClient(now, gamePath, checkpoint);
                }
                previouslyOnlyClient = onlyClient;
                foreach (var game in recentGames.Where(entry => now - entry.Value.LastSeen > EsoProcessExitMonitor.ProcessHistoryRetention)
                    .Select(entry => entry.Key).ToArray())
                    recentGames.Remove(game);
                foreach (var current in FindEsoReporters(session))
                {
                    var occurredAt = new DateTimeOffset(current.Started);
                    var observedAt = DateTimeOffset.UtcNow;
                    if (!EsoReporterObservation.IsWithinDetectionWindow(occurredAt, observedAt)
                        || !seenReporters.Add((current.Id, current.Started))) continue;
                    var observation = EsoReporterObservation.Create(occurredAt, observedAt, current.Game, recentGames);
                    evidence.Schedule(occurredAt, observedAt, reporterObservation: observation);
                    if (observation.HasRecentClient)
                    {
                        var summary = CreateSummary(occurredAt, true, ReadGameVersion(current.Game), null, null, null, null, null,
                            settings, current.Game);
                        summaries.AddReporter(summary, observation, observedAt);
                    }
                    else
                        UpdaterSettings.Log("ESO's crash reporter had no recently observed client from the same installation. Checking local crash evidence.");
                }
                seenReporters.RemoveWhere(process =>
                    EsoReporterObservation.OutsideDetectionWindow(new DateTimeOffset(process.Started), now));

                while (events.TryDequeue(out var report))
                {
                    evidence.Schedule(report.OccurredAt, now, windowsReportId: report.WindowsReportId, windowsError: report.WindowsError);
                    summaries.AddWindows(report);
                }
                foreach (var exit in exits)
                {
                    if (exit.ExitCode == 0)
                    {
                        closedSessions.Schedule(exit.OccurredAt, now, exit);
                        continue;
                    }
                    UpdaterSettings.Log($"ESO client exited with code {exit.ExitCode} at {exit.OccurredAt:O}. Checking for local crash evidence.");
                    evidence.Schedule(exit.OccurredAt, now, exit);
                }
                while (hangs.TryDequeue(out var hang))
                {
                    var started = hang.StartedAt.LocalDateTime.Ticks;
                    if (!recentGames.ContainsKey((hang.ProcessId, started))) continue;
                    var identity = new EsoProcessIdentity(hang.ProcessId, hang.StartedAt);
                    var samples = processExits.SamplesBefore(identity, hang.OccurredAt);
                    evidence.Schedule(hang.OccurredAt, now, hang: hang with { RecentSamples = samples });
                    UpdaterSettings.Log("Windows recorded an ESO application hang. Checking for local diagnostic evidence.");
                }
                RecoverNativeReportFiles(settings, now, running, recentGames, processExits, evidence, recoveredReports);
                foreach (var item in evidence.GetPending(now))
                    TryCaptureEvidence(settings, item, recentGames, processExits);
                foreach (var item in closedSessions.GetPending(now))
                    TryCaptureEvidence(settings, item, recentGames, processExits, closedSession: true);
                summaries.Flush(now, outbox.TryQueue);

                if (upload.IsCompleted && now >= nextUpload)
                {
                    nextUpload = now.AddMinutes(1);
                    upload = outbox.SendNextAsync(github.SendAsync, enabled.Token);
                }
            }
            while (await timer.WaitForNextTickAsync(stopping));
        }
        finally
        {
            windows.Dispose();
            if (enabled is not null)
            {
                await enabled.CancelAsync();
                await upload;
                enabled.Dispose();
            }
        }
    }

    private static void RecoverNativeReportFiles(UpdaterSettings settings, DateTimeOffset now, IReadOnlySet<(int Id, long Started)> running,
        IReadOnlyDictionary<(int Id, long Started), EsoRecentClient> recentGames, EsoProcessExitMonitor processExits,
        EsoCrashEvidenceQueue evidence, Dictionary<Guid, EsoProcessIdentity> recoveredReports)
    {
        foreach (var id in recoveredReports.Where(report => !recentGames.ContainsKey(
            (report.Value.ProcessId, report.Value.StartedAt.LocalDateTime.Ticks))).Select(report => report.Key).ToArray())
            recoveredReports.Remove(id);

        var recent = processExits.RecentExits(now);
        if (!recent.Any(exit => exit.ExitCode == 0 && !recoveredReports.ContainsValue(new EsoProcessIdentity(exit.ProcessId, exit.StartedAt))))
            return;

        var configured = settings.ResolveAddOnsPath();
        var activeClients = running.Select(client => new
        {
            Profile = EsoFolders.ResolveCrashAddOns(configured, processExits.GetGamePath(client)),
            Started = new DateTimeOffset(new DateTime(client.Started, DateTimeKind.Local)),
        }).ToArray();
        foreach (var profile in recent.GroupBy(exit => EsoFolders.ResolveCrashAddOns(configured, exit.GamePath), StringComparer.OrdinalIgnoreCase))
        {
            var runningStarts = activeClients.Where(client => client.Profile is null
                || string.Equals(client.Profile, profile.Key, StringComparison.OrdinalIgnoreCase)).Select(client => client.Started).ToArray();
            foreach (var (id, exit) in CrashEvidenceArchive.FindNativeReportExits(profile.Key, profile.ToArray(), runningStarts))
            {
                var process = new EsoProcessIdentity(exit.ProcessId, exit.StartedAt);
                if (recoveredReports.ContainsValue(process) || !recoveredReports.TryAdd(id, process)) continue;
                evidence.Schedule(exit.OccurredAt, now, exit, nativeReportId: id);
                UpdaterSettings.Log("Recovered local ESO crash evidence from a native report after the client exited.");
            }
        }
    }

    private static void TryCaptureEvidence(UpdaterSettings settings, EsoCrashEvidence item,
        IReadOnlyDictionary<(int Id, long Started), EsoRecentClient> recentGames, EsoProcessExitMonitor processExits,
        bool closedSession = false)
    {
        try
        {
            var exit = item.Exit ?? processExits.FindCorroboratedZeroExit(item.WindowsError, item.Reporter);
            var gamePath = exit?.GamePath ?? item.Reporter?.GamePath ?? item.WindowsError?.GamePath;
            IReadOnlyList<EsoLoadingEvent>? checkpoint = null;
            if (item.Process is { } process)
            {
                var key = (process.ProcessId, process.StartedAt.LocalDateTime.Ticks);
                gamePath ??= processExits.GetGamePath(key);
                if (recentGames.TryGetValue(key, out var recent)) checkpoint = recent.LoadingCheckpoint?.Events;
            }
            var addOns = EsoFolders.ResolveCrashAddOns(settings.ResolveAddOnsPath(), gamePath);
            var logCutoff = item.GetLogCutoff(recentGames.Where(game => EsoFolders.CouldShareCrashProfile(gamePath, game.Value.GamePath))
                .Select(game => game.Key));
            if (closedSession)
            {
                if (exit is { } sessionExit &&
                    CrashEvidenceArchive.CaptureClosedSession(addOns, item.OccurredAt, ClosedSessionRoot, sessionExit, logCutoff, checkpoint) > 0)
                    UpdaterSettings.Log("Preserved local ESO session diagnostics after an exit with code 0.");
                return;
            }
            if (CrashEvidenceArchive.Capture(addOns, item.OccurredAt, EvidenceRoot, exit,
                item.Hang, logCutoff, item.WindowsReportId, item.Reporter, processExits.WithFaultSamples(item.WindowsError),
                item.NativeReportId, closedSessionRoot: ClosedSessionRoot, loadingCheckpoint: checkpoint) > 0)
                UpdaterSettings.Log(addOns is null ? "Preserved local ESO crash evidence. The game's log profile was unavailable."
                    : "Preserved local ESO crash evidence.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            UpdaterSettings.Log($"Could not preserve local ESO diagnostics. {error.GetType().Name}");
        }
    }

    private static EventLogWatcher? WatchWindowsEvents(SecurityIdentifier? user, ConcurrentQueue<CrashSummary> events,
        ConcurrentQueue<EsoApplicationHang> hangs, DateTimeOffset since, Func<long?, DateTimeOffset, bool> admit,
        Action<Exception> reportFailure)
    {
        EventLogWatcher? watcher = null;
        try
        {
            var filter = $"*[System[TimeCreated[@SystemTime >= '{since.UtcDateTime:O}'] and " +
                "((Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002))] and " +
                "EventData[Data[@Name='AppName']='eso64.exe' or Data[@Name='AppName']='eso.exe']]";
            var query = new EventLogQuery("Application", PathType.LogName, filter);
            watcher = new EventLogWatcher(query, bookmark: null, readExistingEvents: true);
            watcher.EventRecordWritten += (_, args) =>
            {
                if (args.EventException is { } failure)
                {
                    reportFailure(failure);
                    return;
                }
                using var record = args.EventRecord;
                try
                {
                    if (record?.UserId is not { } owner) return;
                    if (owner != user && !(record.Id == 1002 && owner.IsWellKnown(WellKnownSidType.LocalSystemSid))) return;
                    var settings = UpdaterSettings.TryLoad();
                    if (settings is null)
                    {
                        // Leave this event unseen so a fresh subscription can replay it after settings recover.
                        reportFailure(new IOException("ESOBeast settings were unavailable while reading a Windows crash event."));
                        return;
                    }
                    if (!settings.ReportCrashes) return;
                    var created = record.TimeCreated?.ToUniversalTime() ?? DateTime.UtcNow;
                    var occurredAt = new DateTimeOffset(created);
                    if (record.Id == 1002)
                    {
                        if (EsoApplicationHang.Read(record.ToXml(), created) is { } hang
                            && admit(record.RecordId, occurredAt))
                            hangs.Enqueue(hang);
                        return;
                    }
                    var summary = ReadCrashSummary(record, occurredAt, settings);
                    if (admit(record.RecordId, occurredAt)) events.Enqueue(summary);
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
            reportFailure(error);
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

    private static CrashSummary ReadCrashSummary(EventRecord record, DateTimeOffset occurredAt, UpdaterSettings settings)
    {
        var data = XDocument.Parse(record.ToXml()).Descendants().Where(element => element.Name.LocalName == "Data")
            .ToDictionary(element => element.Attribute("Name")?.Value ?? "", element => element.Value, StringComparer.Ordinal);
        string? Field(string name) => data.GetValueOrDefault(name);
        return CreateSummary(occurredAt, false, Field("AppVersion"), Field("AppTimeStamp"),
            Field("ModuleName"), Field("ModuleVersion"), Field("ExceptionCode"), Field("FaultingOffset"), settings, Field("AppPath")) with
        {
            WindowsReportId = Guid.TryParse(Field("IntegratorReportId"), out var id) ? id : null,
            WindowsError = EsoApplicationError.Read(data, occurredAt)
        };
    }

    private static CrashSummary CreateSummary(DateTimeOffset time, bool reporterOnly, string? clientVersion, string? build,
        string? module, string? moduleVersion, string? exception, string? offset, UpdaterSettings settings, string? gamePath)
    {
        var addOns = EsoFolders.ResolveCrashAddOns(settings.ResolveAddOnsPath(), gamePath);
        return new CrashSummary(time, reporterOnly, clientVersion, build, module, moduleVersion, exception, offset,
            ReadAddonVersion(addOns, "GeurtsWoodlandHUD"), ReadAddonVersion(addOns, "GeurtsESOBeastMinimap")).Redacted();
    }

    private static string? ReadAddonVersion(string? addOns, string name)
    {
        if (addOns is null) return null;
        try
        {
            const string prefix = "## Version:";
            var manifest = AddonInstaller.GetManifestPath(Path.Combine(addOns, name), name);
            var value = File.ReadLines(manifest).FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
            return value?[prefix.Length..].Trim();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
