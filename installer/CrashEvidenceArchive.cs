using System.Globalization;
using System.Text;
using System.Text.Json;

namespace GeurtsESOBeastUI;

internal static class CrashEvidenceArchive
{
    internal static readonly TimeSpan RetryWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan NativeTimestampTolerance = TimeSpan.FromSeconds(2);
    private const string BundleFormat = "yyyyMMdd-HHmmss.fff";
    private const string ExitRecord = "process-exit.json";
    private const string HangRecord = "application-hang.json";
    private const string ApplicationErrorRecord = "application-error.json";
    private const string WindowsReport = "windows-report.json";
    private const string WindowsLocalDump = "windows-local.dmp";
    private const string ReporterObservationRecord = "reporter-observation.json";
    private const string LauncherExitRecord = "launcher-exit.json";
    private const string InstalledAddonsRecord = "installed-addons.json";
    private const string LoadingTimelineRecord = "loading-timeline.json";
    private const string NativeCrashRecord = "native-crash.json";
    private const string PreviousSessionPrefix = "previous-session-";
    private const string AfterSessionPrefix = "after-session-";
    private const int BundleLimit = 12;
    private const int ClosedSessionLimit = 3;
    private const int DumpLimit = 64 * 1024 * 1024;
    private const int LogLimit = 8 * 1024 * 1024;
    private const int SavedVariablesLimit = 64 * 1024 * 1024;
    private const int VerboseHistoryLimit = 512 * 1024;
    private static readonly string[] AddonLogs =
        ["GeurtsWoodlandHUD", "GeurtsESOBeastMinimap", "GeurtsBuildSnapshot", "GeurtsESOBeastPerformance"];
    private static readonly string WindowsLocalDumpRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps");
    private static readonly string[] WindowsReportFolders = ["ReportArchive", "ReportQueue"];
    private static readonly string[] WindowsReportRoots = WindowsReportFolders.SelectMany(folder =>
        new[] { Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.LocalApplicationData }
            .Select(scope => Environment.GetFolderPath(scope)).Where(Path.IsPathFullyQualified)
            .Select(root => Path.Combine(root, "Microsoft", "Windows", "WER", folder))).ToArray();
    private static readonly (string Path, bool RetainTail)[] SessionFiles =
    [
        (Path.Combine("Logs", "interface.log"), true),
        (Path.Combine("Logs", "client.log"), true),
        (Path.Combine("SavedVariables", "LibDebugLogger.lua"), false),
    ];

    internal static int Capture(string? addOnsPath, DateTimeOffset occurredAt, string archiveRoot, EsoProcessExit? exit = null,
        EsoApplicationHang? hang = null, DateTimeOffset? logCutoff = null, Guid? windowsReportId = null,
        EsoReporterObservation? reporter = null, EsoApplicationError? windowsError = null, Guid? nativeReportId = null,
        string? closedSessionRoot = null, string? windowsDumpRoot = null,
        IReadOnlyList<EsoLoadingEvent>? loadingCheckpoint = null)
    {
        var savedSession = closedSessionRoot is null ? null : FindClosedSession(closedSessionRoot, exit, windowsError);
        exit ??= savedSession?.Exit;
        var bundle = BundlePath(archiveRoot, occurredAt);
        var written = exit is { } observed && WriteProcessExit(bundle, observed) ? 1 : 0;
        if (exit is { } gameExit && CopyLauncherExit(bundle, gameExit)) written++;
        if (hang is not null && WriteRecord(Path.Combine(bundle, HangRecord), stream => JsonSerializer.Serialize(stream, hang)))
            written++;
        if (windowsError is not null)
        {
            if (WriteRecord(Path.Combine(bundle, ApplicationErrorRecord), stream => JsonSerializer.Serialize(stream, windowsError)))
                written++;
            var target = Path.Combine(bundle, WindowsLocalDump);
            if (!File.Exists(target)
                && EsoWindowsLocalDump.Find(windowsDumpRoot ?? WindowsLocalDumpRoot, windowsError, DumpLimit) is { } dump
                && CopySnapshot(dump, target, DumpLimit))
                written++;
        }
        if (windowsReportId is { } reportId && CopyWindowsReport(bundle, reportId, windowsError?.OccurredAt ?? occurredAt))
            written++;
        if (reporter is { } observation && WriteRecord(Path.Combine(bundle, ReporterObservationRecord),
            stream => JsonSerializer.Serialize(stream, new
            {
                observation.OccurredAt,
                ClientProcessId = observation.Client?.Id,
                observation.ClientStartedAt,
            })))
            written++;
        var utc = (exit?.OccurredAt ?? occurredAt).UtcDateTime;
        var latestLog = logCutoff is { } cutoff && cutoff.UtcDateTime < utc ? cutoff.UtcDateTime : utc;
        var startedAt = exit?.StartedAt ?? windowsError?.Process.StartedAt ?? hang?.StartedAt ?? reporter?.ClientStartedAt;
        var observedCrash = reporter?.OccurredAt ?? exit?.OccurredAt ?? occurredAt;
        if (startedAt is { } knownStart)
            written += ReclassifyEarlierReporterFiles(bundle, knownStart, observedCrash);
        written += CaptureSessionFiles(addOnsPath, utc, latestLog, bundle, reporter?.OccurredAt.UtcDateTime,
            startedAt?.UtcDateTime, nativeReportId, captureCrashFiles: true);
        if (savedSession is { } session)
            written += RestoreClosedSessionLogs(session.Folder, bundle, session.Exit.StartedAt.UtcDateTime, latestLog);
        if (written > 0 && WriteNativeCrashContext(bundle, startedAt, observedCrash)) written++;
        if ((written > 0 || savedSession is not null || loadingCheckpoint is { Count: > 0 }) && startedAt is { } started
            && WriteLoadingTimeline(bundle, started, latestLog, savedSession?.Folder, loadingCheckpoint))
            written++;
        if (written > 0) PruneBundles(archiveRoot);
        return written;
    }

    internal static int CaptureClosedSession(string? addOnsPath, DateTimeOffset bundleTime, string archiveRoot,
        EsoProcessExit exit, DateTimeOffset? logCutoff, IReadOnlyList<EsoLoadingEvent>? loadingCheckpoint = null)
    {
        var bundle = BundlePath(archiveRoot, bundleTime);
        if (!Directory.Exists(bundle) && Bundles(archiveRoot).Count(directory =>
            string.CompareOrdinal(directory.Name, Path.GetFileName(bundle)) > 0) >= ClosedSessionLimit) return 0;
        var written = WriteProcessExit(bundle, exit) ? 1 : 0;
        var ended = exit.OccurredAt.UtcDateTime;
        var latestLog = logCutoff is { } cutoff && cutoff.UtcDateTime < ended ? cutoff.UtcDateTime : ended;
        written += CaptureSessionFiles(addOnsPath, ended, latestLog, bundle, null, exit.StartedAt.UtcDateTime, null, captureCrashFiles: false);
        if ((written > 0 || loadingCheckpoint is { Count: > 0 })
            && WriteLoadingTimeline(bundle, exit.StartedAt, latestLog, loadingCheckpoint: loadingCheckpoint))
            written++;
        if (written > 0) PruneBundles(archiveRoot, ClosedSessionLimit);
        return written;
    }

    private static (string Folder, EsoProcessExit Exit)? FindClosedSession(string archiveRoot, EsoProcessExit? exit,
        EsoApplicationError? fault)
    {
        if (exit is { ExitCode: not 0 } || (exit is null && fault is null)) return null;

        foreach (var folder in Bundles(archiveRoot).OrderByDescending(directory => directory.Name, StringComparer.Ordinal)
            .Take(ClosedSessionLimit))
        {
            var file = new FileInfo(Path.Combine(folder.FullName, ExitRecord));
            try
            {
                if (!file.Exists || file.Length > 64 * 1024 || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                using var stream = File.OpenRead(file.FullName);
                var saved = JsonSerializer.Deserialize<EsoProcessExit>(stream);
                if (saved.ExitCode != 0 || saved.ProcessId <= 0 || saved.StartedAt >= saved.OccurredAt) continue;

                var matches = exit is { } observed
                    ? saved.ProcessId == observed.ProcessId && saved.StartedAt == observed.StartedAt && saved.OccurredAt == observed.OccurredAt
                    : fault?.Matches(saved) == true;
                if (matches) return (folder.FullName, saved);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }

        return null;
    }

    private static int RestoreClosedSessionLogs(string source, string bundle, DateTime startedAt, DateTime latestLog)
    {
        var written = 0;
        foreach (var (relative, retainTail) in SessionFiles)
        {
            if (!retainTail) continue;
            var name = Path.GetFileName(relative);
            if (Restore(name, LogLimit)) written++;
            if (Restore(TailPath(name), LogLimit)) written++;
        }
        foreach (var addon in AddonLogs)
            if (Restore(AddonLogName(addon), VerboseHistoryLimit)) written++;
        return written;

        bool Restore(string name, long limit)
        {
            var file = new FileInfo(Path.Combine(source, name));
            return file.Exists && InTimeRange(file, startedAt, latestLog) && CopySnapshot(file, Path.Combine(bundle, name), limit);
        }
    }

    private static string BundlePath(string archiveRoot, DateTimeOffset occurredAt) =>
        Path.Combine(archiveRoot, occurredAt.UtcDateTime.ToString(BundleFormat, CultureInfo.InvariantCulture));

    internal static (Guid Id, EsoProcessExit Exit)[] FindNativeReportExits(string? addOnsPath, EsoProcessExit[] exits,
        DateTimeOffset[] runningStarts)
    {
        var profile = GetProfile(addOnsPath);
        if (profile is null || exits.Length == 0) return [];
        var errors = Path.Combine(profile, "Errors");
        if (!Directory.Exists(errors)) return [];
        var earliest = exits.Min(exit => exit.OccurredAt - NativeExitDelay(exit)).UtcDateTime;
        var found = new List<(Guid, EsoProcessExit)>();
        try
        {
            foreach (var file in new DirectoryInfo(errors).EnumerateFiles("*.extra").Where(IsReporterMetadata))
            {
                if (file.LastWriteTimeUtc < earliest) continue;
                var report = ReadNativeContext(file);
                if (report is null) continue;
                var matches = exits.Where(exit => MatchesNativeReport(report, exit, runningStarts)).Take(2).ToArray();
                if (matches is [var match] && match.ExitCode == 0)
                    found.Add((Guid.ParseExact(ReporterId(file.Name), "D"), match));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return found.ToArray();
    }

    private static TimeSpan NativeExitDelay(EsoProcessExit exit) =>
        exit.UsedObservedExitTime ? RetryWindow : TimeSpan.FromSeconds(15);

    private static bool MatchesNativeReport(EsoNativeCrashContext report, EsoProcessExit exit, DateTimeOffset[] runningStarts) =>
        report.AlignToObservedSession(exit.StartedAt, exit.OccurredAt) is
            { SessionStartedAt: { } started, ClientTimestamp: { } crashed }
        && started <= crashed && exit.StartedAt - started <= NativeTimestampTolerance
        && exit.OccurredAt - crashed <= NativeExitDelay(exit) && crashed - exit.OccurredAt <= NativeTimestampTolerance
        && !runningStarts.Any(active => active - started <= NativeTimestampTolerance);

    private static bool WriteNativeCrashContext(string bundle, DateTimeOffset? startedAt, DateTimeOffset observedCrash)
    {
        var contexts = new DirectoryInfo(bundle).EnumerateFiles("*.extra").Where(IsReporterFile)
            .OrderBy(file => file.Name, StringComparer.Ordinal)
            .Select(file => new { Source = file.Name, Context = ReadNativeContext(file)?.AlignToObservedSession(startedAt, observedCrash) })
            .Where(item => item.Context is not null).ToArray();
        var target = Path.Combine(bundle, NativeCrashRecord);
        if (contexts.Length == 0)
        {
            if (!File.Exists(target)) return false;
            File.Delete(target);
            return true;
        }
        var json = JsonSerializer.SerializeToUtf8Bytes(contexts);
        if (File.Exists(target) && new FileInfo(target).Length == json.Length && File.ReadAllBytes(target).AsSpan().SequenceEqual(json))
            return false;
        return WriteRecord(target, stream => stream.Write(json), overwrite: true);
    }

    private static int ReclassifyEarlierReporterFiles(string bundle, DateTimeOffset startedAt, DateTimeOffset observedCrash)
    {
        if (!Directory.Exists(bundle)) return 0;
        var files = new DirectoryInfo(bundle).EnumerateFiles().ToArray();
        var earlier = files.Where(IsPreviousReporterFile).Select(PreviousReporterId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var metadata in files.Where(IsReporterMetadata))
        {
            if (IsEarlierNativeReport(metadata, startedAt, observedCrash)) earlier.Add(ReporterId(metadata.Name));
        }
        return files.Count(file => IsReporterFile(file) && earlier.Contains(ReporterId(file.Name))
            && MoveSnapshot(file.FullName, PrefixedLogPath(file.FullName, PreviousSessionPrefix)));
    }

    private static bool WriteLoadingTimeline(string bundle, DateTimeOffset startedAt, DateTime latestLog,
        string? closedSessionFolder = null, IReadOnlyList<EsoLoadingEvent>? loadingCheckpoint = null)
    {
        var target = new FileInfo(Path.Combine(bundle, LoadingTimelineRecord));
        var endedAt = new DateTimeOffset(latestLog);
        var previous = EsoLoadingTimeline.ReadSaved(target, startedAt, endedAt);
        var events = new List<EsoLoadingEvent>(previous);
        var writtenAt = previous.Length > 0 ? target.LastWriteTimeUtc : startedAt.UtcDateTime;
        if (loadingCheckpoint is not null)
        {
            foreach (var item in loadingCheckpoint)
            {
                if (item.Timestamp < startedAt || item.Timestamp > endedAt) continue;
                events.Add(item);
                if (item.Timestamp.UtcDateTime > writtenAt) writtenAt = item.Timestamp.UtcDateTime;
            }
        }
        if (closedSessionFolder is not null)
        {
            // Earlier markers can survive in the closed session timeline after its log tail rolls over.
            var archived = new FileInfo(Path.Combine(closedSessionFolder, LoadingTimelineRecord));
            var markers = EsoLoadingTimeline.ReadSaved(archived, startedAt, endedAt);
            if (markers.Length > 0)
            {
                events.AddRange(markers);
                if (archived.LastWriteTimeUtc > writtenAt) writtenAt = archived.LastWriteTimeUtc;
            }
        }
        var fullLog = Path.Combine(bundle, "interface.log");
        foreach (var source in new[] { fullLog, TailPath(fullLog) }.Select(path => new FileInfo(path))
            .Where(file => file.Exists && InTimeRange(file, startedAt.UtcDateTime, latestLog)))
        {
            var markers = EsoLoadingTimeline.Read(source.FullName, startedAt, endedAt);
            if (markers.Count == 0) continue;
            events.AddRange(markers);
            if (source.LastWriteTimeUtc > writtenAt) writtenAt = source.LastWriteTimeUtc;
        }

        if (events.Count > 0)
        {
            var recent = EsoLoadingTimeline.Merge(events);
            if (previous.SequenceEqual(recent)) return false;
            return WriteRecord(target.FullName, stream => JsonSerializer.Serialize(stream, recent), writtenAt, overwrite: true);
        }
        if (!target.Exists) return false;
        target.Delete();
        return true;
    }

    private static bool CopyWindowsReport(string bundle, Guid reportId, DateTimeOffset occurredAt)
    {
        var target = Path.Combine(bundle, WindowsReport);
        if (File.Exists(target)) return false;
        try
        {
            var report = EsoWindowsCrashReport.Find(WindowsReportRoots, reportId, occurredAt);
            return report is not null && WriteRecord(target, stream => JsonSerializer.Serialize(stream, report));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool CopyLauncherExit(string bundle, EsoProcessExit exit)
    {
        var target = Path.Combine(bundle, LauncherExitRecord);
        if (File.Exists(target)) return false;
        try
        {
            var report = EsoLauncherExit.Find(exit);
            return report is not null && WriteRecord(target, stream => JsonSerializer.Serialize(stream, report));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? GetProfile(string? addOnsPath)
    {
        if (addOnsPath is null || !string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(addOnsPath)),
            "AddOns", StringComparison.OrdinalIgnoreCase)) return null;
        return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(addOnsPath));
    }

    private static int CaptureSessionFiles(string? addOnsPath, DateTime utc, DateTime latestLog, string bundle,
        DateTime? reporterAt, DateTime? startedAt, Guid? nativeReportId, bool captureCrashFiles)
    {
        if (addOnsPath is null || GetProfile(addOnsPath) is not { } profile) return 0;

        var written = 0;
        var recentSavedHistory = utc.AddHours(-4);
        // Keep early checkpoints from long, identified sessions as well as recent prior-session diagnostics.
        var earliestSavedHistory = startedAt is { } started && (!captureCrashFiles || started < recentSavedHistory)
            ? started : recentSavedHistory;
        var errors = Path.Combine(profile, "Errors");
        if (captureCrashFiles && Directory.Exists(errors))
        {
            var reporterFiles = new DirectoryInfo(errors).EnumerateFiles().Where(IsReporterFile).ToArray();
            var crashIds = reporterFiles.Where(file => IsFromCrash(file, utc)
                    || (reporterAt is { } time && IsFromCrash(file, time)))
                .Select(file => ReporterId(file.Name))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var nativeId = nativeReportId?.ToString("D");
            if (nativeId is not null) crashIds.Add(nativeId);
            if (Directory.Exists(bundle))
            {
                var archived = new DirectoryInfo(bundle).EnumerateFiles().ToArray();
                crashIds.UnionWith(archived.Where(IsReporterFile).Select(file => ReporterId(file.Name)));
                crashIds.ExceptWith(archived.Where(IsPreviousReporterFile).Select(PreviousReporterId));
            }
            if (startedAt is { } sessionStart)
            {
                foreach (var file in reporterFiles.Where(IsReporterMetadata))
                {
                    var id = ReporterId(file.Name);
                    if (crashIds.Contains(id) && IsEarlierNativeReport(file, new DateTimeOffset(sessionStart),
                        new DateTimeOffset(reporterAt ?? utc))) crashIds.Remove(id);
                }
            }
            var recent = reporterFiles.Where(file => crashIds.Contains(ReporterId(file.Name)))
                .OrderByDescending(file => string.Equals(ReporterId(file.Name), nativeId, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(file => file.LastWriteTimeUtc)
                .Take(4);
            foreach (var file in recent)
            {
                var target = Path.Combine(bundle, file.Name);
                if (CopySnapshot(file, target, DumpLimit)) written++;
            }
        }

        if (!File.Exists(Path.Combine(profile, "UserSettings.txt"))) return written;
        foreach (var (relative, retainTail) in SessionFiles)
        {
            if (!captureCrashFiles && !retainTail) continue;
            var file = new FileInfo(Path.Combine(profile, relative));
            var target = Path.Combine(bundle, file.Name);
            // Native logs can have creation dates from a previous run even when ESO overwrites them.
            if (ReclassifySessionLog(target, latestLog, startedAt)) written++;
            if (retainTail && ReclassifySessionLog(TailPath(target), latestLog, startedAt)) written++;
            var earliest = retainTail ? startedAt ?? recentSavedHistory : earliestSavedHistory;
            if (file.Exists && InTimeRange(file, earliest, latestLog)
                && CopySnapshot(file, SessionLogPath(target, file.LastWriteTimeUtc, startedAt), LogLimit, retainTail))
                written++;
        }
        foreach (var addon in AddonLogs)
        {
            var target = Path.Combine(bundle, AddonLogName(addon));
            if (ReclassifySessionLog(target, latestLog, startedAt)) written++;
            if (CopyAddonLog(profile, addon, earliestSavedHistory, latestLog, target, startedAt)) written++;
        }
        if (WriteInstalledAddons(addOnsPath, bundle, startedAt, latestLog)) written++;

        return written;
    }

    private sealed record InstalledAddonsObservation(DateTimeOffset ObservedAt, EsoInstalledAddonSnapshot[] Installed,
        DateTime? ClientStartedAtUtc = null, DateTime? EvidenceCutoffUtc = null)
    {
        public string[]? AddonsWithWritesAfterClientStart => WritesAfter(ClientStartedAtUtc);
        public string[]? AddonsWithWritesAfterEvidenceCutoff => WritesAfter(EvidenceCutoffUtc);

        private string[]? WritesAfter(DateTime? cutoff) => cutoff is { } time
            ? Installed.Where(addon => addon.LatestWriteUtc > time).Select(addon => addon.Addon).ToArray()
            : null;
    }

    private static bool WriteInstalledAddons(string addOnsPath, string bundle, DateTime? startedAt, DateTime cutoff)
    {
        var target = new FileInfo(Path.Combine(bundle, InstalledAddonsRecord));
        InstalledAddonsObservation observation;
        if (target.Exists)
        {
            // A delayed process match can add timing context to the original disk snapshot.
            if (target.Length > 16 * 1024 || (target.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            try
            {
                using var input = File.OpenRead(target.FullName);
                var existing = JsonSerializer.Deserialize<InstalledAddonsObservation>(input);
                if (existing?.Installed is not { Length: > 0 } || existing.Installed.Any(addon => addon is null))
                    return false;
                if (startedAt is null) startedAt = existing.ClientStartedAtUtc;
                if (existing.ClientStartedAtUtc == startedAt && existing.EvidenceCutoffUtc == cutoff)
                    return false;
                observation = existing with { ClientStartedAtUtc = startedAt, EvidenceCutoffUtc = cutoff };
            }
            catch (JsonException) { return false; }
        }
        else
        {
            var installed = AddonLogs.Select(addon => EsoInstalledAddonSnapshot.Read(addOnsPath, addon))
                .OfType<EsoInstalledAddonSnapshot>().ToArray();
            if (installed.Length == 0) return false;
            observation = new InstalledAddonsObservation(DateTimeOffset.UtcNow, installed, startedAt, cutoff);
        }
        return WriteRecord(target.FullName, stream => JsonSerializer.Serialize(stream, observation), overwrite: target.Exists);
    }

    private static string AddonLogName(string addon) => addon + ".verbose.log";

    private static bool CopyAddonLog(string profile, string addon, DateTime earliest, DateTime latest, string target,
        DateTime? startedAt)
    {
        var file = new FileInfo(Path.Combine(profile, "SavedVariables", addon + ".lua"));
        if (!file.Exists || !InTimeRange(file, earliest, latest)) return false;

        try
        {
            var length = file.Length;
            if (length <= 0 || length > SavedVariablesLimit || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                return false;
            var writtenAt = file.LastWriteTimeUtc;
            target = SessionLogPath(target, writtenAt, startedAt);
            if (File.Exists(target) && File.GetLastWriteTimeUtc(target) >= writtenAt) return false;
            using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (input.Length != length) return false;
            using var reader = new StreamReader(input);
            var history = ReadAddonLog(reader, addon + "VerboseLog");
            if (history is null || input.Length != length || File.GetLastWriteTimeUtc(file.FullName) != writtenAt)
                return false;
            return WriteRecord(target, stream =>
            {
                using var writer = new StreamWriter(stream);
                writer.Write(history);
            }, writtenAt, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? ReadAddonLog(TextReader reader, string variable)
    {
        // ESO serializes each global separately, with unindented outer braces.
        var declaration = variable + " =";
        string? line;
        while ((line = reader.ReadLine()) is not null && !line.Equals(declaration, StringComparison.Ordinal)) { }
        if (line is null || reader.ReadLine() != "{") return null;

        var history = new StringBuilder().AppendLine(declaration).AppendLine("{");
        while ((line = reader.ReadLine()) is not null)
        {
            if (line == "}") return history.AppendLine(line).ToString();
            if (line.Length == 0 || !char.IsWhiteSpace(line[0]) || history.Length + line.Length > VerboseHistoryLimit)
                return null;
            history.AppendLine(line);
        }
        return null;
    }

    private static bool WriteProcessExit(string bundle, EsoProcessExit exit) =>
        WriteRecord(Path.Combine(bundle, ExitRecord), stream => JsonSerializer.Serialize(stream, new
        {
            exit.ProcessId,
            exit.StartedAt,
            exit.OccurredAt,
            exit.ExitCode,
            ExitCodeHex = $"0x{unchecked((uint)exit.ExitCode):X8}",
            exit.RecentSamples,
            exit.UsedObservedExitTime
        }));

    private static bool WriteRecord(string target, Action<Stream> write, DateTime? writtenAt = null, bool overwrite = false)
    {
        if (!overwrite && File.Exists(target)) return false;

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                write(stream);
            if (writtenAt is { } time) File.SetLastWriteTimeUtc(temporary, time);
            File.Move(temporary, target, overwrite);
            return true;
        }
        catch (IOException) when (File.Exists(target)) { return false; }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string ReporterId(string fileName) => Path.GetFileNameWithoutExtension(fileName);

    private static bool IsReporterName(string name) =>
        (name.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".extra", StringComparison.OrdinalIgnoreCase))
        && Guid.TryParseExact(ReporterId(name), "D", out _);

    private static bool IsReporterFile(FileInfo file) => IsReporterName(file.Name);

    private static bool IsReporterMetadata(FileInfo file) =>
        file.Extension.Equals(".extra", StringComparison.OrdinalIgnoreCase) && IsReporterFile(file);

    private static bool IsPreviousReporterFile(FileInfo file) => file.Name.StartsWith(PreviousSessionPrefix, StringComparison.OrdinalIgnoreCase)
        && IsReporterName(file.Name[PreviousSessionPrefix.Length..]);

    private static string PreviousReporterId(FileInfo file) => ReporterId(file.Name[PreviousSessionPrefix.Length..]);

    private static bool IsEarlierNativeReport(FileInfo file, DateTimeOffset startedAt, DateTimeOffset observedCrash)
    {
        var report = ReadNativeContext(file)?.AlignToObservedSession(startedAt, observedCrash);
        return report is { SessionStartedAt: { } session, ClientTimestamp: { } timestamp }
            && session <= timestamp && startedAt - timestamp > NativeTimestampTolerance;
    }

    private static EsoNativeCrashContext? ReadNativeContext(FileInfo file)
    {
        try { return EsoNativeCrashContext.Read(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool InTimeRange(FileInfo file, DateTime start, DateTime end) =>
        file.LastWriteTimeUtc >= start && file.LastWriteTimeUtc <= end;

    private static bool IsFromCrash(FileInfo file, DateTime utc)
    {
        var start = utc.AddSeconds(-15);
        var end = utc.AddSeconds(10);
        // A dump created during the crash can keep growing after the reporter's initial window.
        return InTimeRange(file, start, end) || (file.CreationTimeUtc >= start && file.CreationTimeUtc <= end);
    }

    private static string TailPath(string path) => Path.ChangeExtension(path, ".tail.log");

    private static string PrefixedLogPath(string path, string prefix) =>
        Path.Combine(Path.GetDirectoryName(path)!, prefix + Path.GetFileName(path));

    private static string SessionLogPath(string path, DateTime writtenAt, DateTime? startedAt) =>
        startedAt is { } sessionStart && writtenAt < sessionStart
            ? PrefixedLogPath(path, PreviousSessionPrefix)
            : path;

    private static bool ReclassifySessionLog(string path, DateTime latestLog, DateTime? startedAt)
    {
        var file = new FileInfo(path);
        if (!file.Exists) return false;
        // Later process evidence can put an earlier snapshot outside the matched session.
        var writtenAt = file.LastWriteTimeUtc;
        var target = writtenAt > latestLog
            ? PrefixedLogPath(path, AfterSessionPrefix)
            : SessionLogPath(path, writtenAt, startedAt);
        return target != path && MoveSnapshot(path, target);
    }

    private static bool MoveSnapshot(string path, string target)
    {
        try
        {
            File.Move(path, target, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool CopySnapshot(FileInfo file, string target, long limit, bool retainTail = false)
    {
        string? temporary = null;
        try
        {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            var length = file.Length;
            var copyTail = length > limit;
            if (length <= 0 || (copyTail && !retainTail)) return false;
            if (copyTail) target = TailPath(target);
            var writtenAt = file.LastWriteTimeUtc;
            if (File.Exists(target))
            {
                var previous = new FileInfo(target);
                if (previous.LastWriteTimeUtc > writtenAt ||
                    (previous.LastWriteTimeUtc == writtenAt && previous.Length == Math.Min(length, limit)))
                    return false;
            }
            using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (input.Length != length) return false;
            if (copyTail) input.Position = length - limit;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            temporary = target + $".{Guid.NewGuid():N}.tmp";
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                Span<byte> bytes = stackalloc byte[32 * 1024];
                var remaining = length - input.Position;
                while (remaining > 0)
                {
                    var count = input.Read(bytes[..(int)Math.Min(bytes.Length, remaining)]);
                    if (count == 0) return false;
                    output.Write(bytes[..count]);
                    remaining -= count;
                }
            }
            if (input.Length != length || (File.Exists(file.FullName) && File.GetLastWriteTimeUtc(file.FullName) != writtenAt))
                return false;
            File.SetLastWriteTimeUtc(temporary, writtenAt);
            File.Move(temporary, target, overwrite: true);
            temporary = null;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static IEnumerable<DirectoryInfo> Bundles(string archiveRoot) =>
        Directory.Exists(archiveRoot) ? new DirectoryInfo(archiveRoot).EnumerateDirectories()
            .Where(directory => (directory.Attributes & FileAttributes.ReparsePoint) == 0
                && DateTime.TryParseExact(directory.Name, BundleFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) : [];

    private static void PruneBundles(string archiveRoot, int limit = BundleLimit)
    {
        var expired = Bundles(archiveRoot).OrderByDescending(directory => directory.Name, StringComparer.Ordinal).Skip(limit);
        foreach (var directory in expired)
        {
            try
            {
                foreach (var file in directory.EnumerateFiles())
                {
                    if (file.Name.Equals(ExitRecord, StringComparison.OrdinalIgnoreCase)
                        || file.Name.Equals(HangRecord, StringComparison.OrdinalIgnoreCase)
                        || file.Name.Equals(ApplicationErrorRecord, StringComparison.OrdinalIgnoreCase)
                        || file.Name.Equals(WindowsReport, StringComparison.OrdinalIgnoreCase)
                        || file.Name.Equals(WindowsLocalDump, StringComparison.OrdinalIgnoreCase)
                        || file.Name.Equals(ReporterObservationRecord, StringComparison.OrdinalIgnoreCase)
                        || file.Name.Equals(LauncherExitRecord, StringComparison.OrdinalIgnoreCase)
                        || file.Name.Equals(InstalledAddonsRecord, StringComparison.OrdinalIgnoreCase)
                        || file.Name.Equals(LoadingTimelineRecord, StringComparison.OrdinalIgnoreCase)
                        || file.Name.Equals(NativeCrashRecord, StringComparison.OrdinalIgnoreCase)
                        || AddonLogs.Any(addon => IsSessionLogName(file.Name, AddonLogName(addon)))
                        || IsReporterFile(file) || IsPreviousReporterFile(file) || SessionFiles.Any(source =>
                        IsSessionLogName(file.Name, Path.GetFileName(source.Path))
                        || (source.RetainTail && IsSessionLogName(file.Name, Path.GetFileName(TailPath(source.Path))))))
                        file.Delete();
                }
                directory.Delete();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool IsSessionLogName(string name, string current) =>
        name.Equals(current, StringComparison.OrdinalIgnoreCase)
        || name.Equals(PreviousSessionPrefix + current, StringComparison.OrdinalIgnoreCase)
        || name.Equals(AfterSessionPrefix + current, StringComparison.OrdinalIgnoreCase);
}
