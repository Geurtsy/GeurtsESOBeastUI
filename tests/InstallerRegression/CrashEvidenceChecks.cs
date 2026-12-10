using System.Text.Json;
using System.Globalization;
using System.Diagnostics;
using GeurtsESOBeastUI;

internal static class CrashEvidenceChecks
{
    internal static void Run(string root)
    {
        CheckSavedHistory(Path.Combine(root, "saved-history"));
        CheckSavedHistorySession(Path.Combine(root, "saved-history-session"));
        CheckLongSessionSavedHistory(Path.Combine(root, "long-session-saved-history"));
        CheckLateReporterFiles(Path.Combine(root, "late-reporter-files"));
        CheckNativeStartupCrash(Path.Combine(root, "native-startup-crash"));
        CheckEarlierNativeReportAttribution(Path.Combine(root, "earlier-native-report"));
        CheckNativeReportAfterZeroExit(Path.Combine(root, "native-report-after-zero-exit"));
        CheckFinalSessionLogs(Path.Combine(root, "final-session-logs"));
        CheckClosedSessionEvidence(Path.Combine(root, "closed-session-evidence"));
        CheckNativeLogSession(Path.Combine(root, "native-log-session"));
        CheckCrashLogProfiles(Path.Combine(root, "crash-log-profiles"));
        CheckLoadingTimeline(Path.Combine(root, "loading-timeline"));
        CheckLiveLoadingCheckpoint(Path.Combine(root, "live-loading-checkpoint"));
        CheckInstalledAddonSnapshot(Path.Combine(root, "installed-addon-snapshot"));
        CheckHangAndExitRecords(Path.Combine(root, "hang-and-exit"));
        CheckApplicationErrorRecord(Path.Combine(root, "application-error"));
        CheckLateFaultProcessSamples(Path.Combine(root, "late-fault-samples"));
        CheckWindowsReport(Path.Combine(root, "windows-report"));
        CheckWindowsLocalDump(Path.Combine(root, "windows-local-dump"));
        CheckLauncherExit(Path.Combine(root, "launcher-exit"));
        CheckReporterOnly(Path.Combine(root, "reporter-only"));
        CheckReporterFreshness();
        CheckReporterBundleRetention(Path.Combine(root, "reporter-retention"));
        CheckReporterProcessMatch(Path.Combine(root, "reporter-process-match"));
        CheckOverlappingCrashSummaries();
        CheckEvidenceProcessIsolation();
        CheckDelayedWindowsFaultMatch();
        CheckWindowsEventSubscriptionRecovery();
    }

    private static void CheckOverlappingCrashSummaries()
    {
        var firstAt = new DateTimeOffset(2026, 12, 10, 3, 40, 0, TimeSpan.FromHours(8));
        var secondAt = firstAt.AddSeconds(2);
        var first = new EsoProcessIdentity(42, firstAt.AddHours(-1));
        var second = new EsoProcessIdentity(83, secondAt.AddMinutes(-1));
        var reused = first with { StartedAt = first.StartedAt.AddMinutes(1) };
        const string game = @"C:\ESO\game\client\eso64.exe";
        var firstSummary = new CrashSummary(firstAt, true, "12.1.7", null, null, null, null, null, null, null);
        var secondSummary = firstSummary with { OccurredAt = secondAt, ClientVersion = "12.1.8" };
        var unboundSummary = firstSummary with { OccurredAt = secondAt, ClientVersion = "12.1.9" };
        var faultSummary = firstSummary with { OccurredAt = secondAt, ReporterOnly = false };
        var matchingWindows = faultSummary with { WindowsError = new EsoApplicationError(second, secondAt, null) };
        var unrelatedWindows = faultSummary with { WindowsError = new EsoApplicationError(reused, secondAt, null) };
        var logs = new List<string>();
        var queued = new List<CrashSummary>();
        var summaries = new EsoCrashSummaryQueue(logs.Add);
        bool Save(CrashSummary summary)
        {
            queued.Add(summary);
            return true;
        }

        var firstReporter = new EsoReporterObservation(firstAt, game, (first.ProcessId, first.StartedAt.LocalDateTime.Ticks));
        var secondReporter = new EsoReporterObservation(secondAt, game, (second.ProcessId, second.StartedAt.LocalDateTime.Ticks));
        var observedAt = secondAt.AddSeconds(5);
        summaries.AddWindows(matchingWindows);
        summaries.AddReporter(firstSummary, firstReporter, observedAt);
        summaries.AddReporter(secondSummary, secondReporter, observedAt);
        summaries.AddReporter(unboundSummary, new EsoReporterObservation(secondAt, game, null), observedAt);
        summaries.AddWindows(unrelatedWindows);
        summaries.Flush(observedAt.AddSeconds(29), Save);
        Require(queued.SequenceEqual([matchingWindows, unrelatedWindows]), "A reporter skipped the Windows fault grace period.");
        summaries.Flush(observedAt.AddSeconds(30), summary => summary != firstSummary && Save(summary));
        Require(queued.SequenceEqual([matchingWindows, unrelatedWindows, unboundSummary]) && logs.Count == 1,
            "An overlapping reporter was lost, blocked by a write failure, or matched to the wrong Windows fault.");
        summaries.Flush(observedAt.AddSeconds(31), Save);
        Require(queued.SequenceEqual([matchingWindows, unrelatedWindows, unboundSummary, firstSummary]),
            "A write failure dropped an independent ESO reporter summary.");

        summaries.AddWindows(matchingWindows);
        summaries.AddReporter(firstSummary, firstReporter, observedAt);
        summaries.Clear();
        summaries.AddReporter(secondSummary, secondReporter, observedAt);
        summaries.Flush(observedAt.AddSeconds(31), Save);
        Require(queued.SequenceEqual([matchingWindows, unrelatedWindows, unboundSummary, firstSummary, secondSummary]),
            "Clearing monitoring left a queued summary or reused a Windows fault in the new session.");
        Console.WriteLine("Passed: isolated overlapping ESO reporter summaries and retried an independent outbox failure");
    }

    internal static async Task CheckOutboxAsync(string root)
    {
        var logs = new List<string>();
        var outbox = new EsoCrashOutbox(root, logs.Add);
        var report = new CrashSummary(DateTimeOffset.UtcNow, false, "12.1.7", null, "eso64.exe", null,
            "0xc0000005", "0x00000010", null, null);
        var ordered = new[] { report, report with { Offset = "0x00000011" } }.OrderBy(item => item.Signature(), StringComparer.Ordinal).ToArray();
        var locked = ordered[0];
        var valid = ordered[1];
        Require(outbox.TryQueue(locked) && outbox.TryQueue(valid), "The crash outbox did not queue both valid summaries.");
        var lockedPath = Path.Combine(root, locked.Signature() + ".json");
        var badEntries = new Dictionary<string, string>
        {
            ["0000000000000000"] = "{",
            ["0000000000000001"] = "{}",
            ["0000000000000002"] = JsonSerializer.Serialize(valid)
        };
        foreach (var (name, content) in badEntries)
            File.WriteAllText(Path.Combine(root, name + ".json"), content);

        var sent = new List<CrashSummary>();
        Task<int> SendAsync(CrashSummary item, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            sent.Add(item);
            return Task.FromResult(1);
        }

        using (File.Open(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await outbox.SendNextAsync(SendAsync, CancellationToken.None);
            Require(sent.SequenceEqual([valid]), "Invalid or locked summaries prevented delivery of a valid summary.");
            Require(File.Exists(lockedPath), "The locked summary did not remain queued for retry.");
        }
        foreach (var name in badEntries.Keys)
            Require(File.Exists(Path.Combine(root, name + ".invalid")), "An invalid summary was not quarantined.");
        Require(File.Exists(Path.Combine(root, valid.Signature() + ".sent")), "A delivered summary was not marked as sent.");
        Require(logs.Count(line => line.Contains("Set aside an invalid", StringComparison.Ordinal)) == badEntries.Count &&
            logs.Any(line => line.Contains("The file will retry", StringComparison.Ordinal)), "Outbox recovery did not log both failure types.");

        await outbox.SendNextAsync((_, _) => throw new HttpRequestException("Simulated delivery error."), CancellationToken.None);
        Require(File.Exists(lockedPath), "A delivery failure did not leave the crash summary queued.");
        await outbox.SendNextAsync(SendAsync, CancellationToken.None);
        Require(sent.SequenceEqual([valid, locked]), "The previously locked summary did not deliver after retry.");
        Require(outbox.TryQueue(locked) && !File.Exists(lockedPath), "A delivered summary was queued again.");
        Console.WriteLine("Passed: quarantined invalid summaries, skipped a locked summary, and retried failed crash report delivery");
    }

    private sealed class TestEventSubscription(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private static void CheckWindowsEventSubscriptionRecovery()
    {
        var now = DateTimeOffset.UtcNow;
        var logs = new List<string>();
        var attempts = 0;
        var disposed = 0;
        Action<Exception>? report = null;
        Func<long?, DateTimeOffset, bool>? admit = null;
        var replaySince = DateTimeOffset.MinValue;
        using var subscription = new EsoWindowsEventSubscription((since, admitRecord, onFailure) =>
        {
            report = onFailure;
            replaySince = since;
            admit = admitRecord;
            attempts++;
            if (attempts == 1)
            {
                onFailure(new UnauthorizedAccessException());
                return null;
            }
            if (attempts == 3) onFailure(new IOException());
            return new TestEventSubscription(() => disposed++);
        }, logs.Add);

        subscription.Poll(now);
        subscription.Poll(now.AddSeconds(29));
        Require(attempts == 1 && disposed == 0 && logs.Count == 1,
            "A failed initial subscription was retried too soon or was not logged.");
        subscription.Poll(now.AddSeconds(30));
        subscription.Poll(now.AddSeconds(31));
        Require(attempts == 2 && logs.Count == 2 && logs[^1].Contains("resumed", StringComparison.Ordinal),
            "Windows crash monitoring did not resume after the initial failure.");
        Require(replaySince == now && admit!(42, now.AddSeconds(15)) && !admit(42, now.AddSeconds(15)) &&
            !admit(12, now.AddSeconds(-1)), "Initial recovery skipped outage events or admitted a duplicate or older record.");

        report!(new IOException());
        report!(new IOException());
        subscription.Poll(now.AddSeconds(35));
        Require(disposed == 1 && logs.Count == 3,
            "The running subscription did not release its failed Windows watcher and log the interruption.");
        subscription.Poll(now.AddSeconds(65));
        Require(attempts == 3 && disposed == 2 && logs.Count == 3,
            "An error during startup kept a failed watcher alive or incorrectly logged a recovery.");
        subscription.Poll(now.AddSeconds(95));
        Require(attempts == 4 && logs.Count == 4 && logs[^1].Contains("resumed", StringComparison.Ordinal),
            "Repeated failures prevented the watcher from resuming Windows crash monitoring.");
        Require(replaySince == now && admit is not null &&
            !admit(42, now.AddSeconds(15)) && admit(44, now.AddSeconds(50)) && admit(42, now.AddSeconds(51)),
            "A reconnect dropped a new record or replayed a record from the active monitoring session.");

        report!(new IOException());
        subscription.Stop();
        var restarted = now.AddSeconds(96);
        subscription.Poll(restarted);
        Require(attempts == 5 && disposed == 3 && logs.Count == 4,
            "Disabling and re-enabling crash reporting reused a stale subscription failure.");
        Require(replaySince == restarted && admit is not null && !admit(51, now.AddSeconds(95)) && admit(51, restarted),
            "Re-enabled Windows monitoring tried to replay events from before the new monitoring session.");
        Console.WriteLine("Passed: replayed Windows crash events across subscription failures without duplicates");
    }

    private static void CheckInstalledAddonSnapshot(string root)
    {
        const string addon = "GeurtsWoodlandHUD";
        var profile = Path.Combine(root, "live");
        var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
        var package = Directory.CreateDirectory(Path.Combine(addOns, addon)).FullName;
        var scripts = Directory.CreateDirectory(Path.Combine(package, "Modules")).FullName;
        var occurredAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");
        var manifest = Path.Combine(package, addon + ".addon");
        File.WriteAllText(manifest, "## Version: 1.0.274\nModules/Hotfix.lua\n");
        var lua = Path.Combine(scripts, "Hotfix.lua");
        File.WriteAllText(lua, "return 1");
        var before = EsoInstalledAddonSnapshot.Read(addOns, addon)
            ?? throw new InvalidOperationException("The installed legacy manifest could not be fingerprinted.");
        File.WriteAllText(lua, "return 2");
        var after = EsoInstalledAddonSnapshot.Read(addOns, addon);
        Require(after is not null && before.Version == after.Version && before.CodeSha256 != after.CodeSha256,
            "Two code revisions with the same package version produced the same fingerprint.");

        var archive = Path.Combine(root, "archive");
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 1,
            "The installed code fingerprint did not enter the local crash bundle.");
        var bundle = Directory.GetDirectories(archive).Single();
        var snapshot = File.ReadAllText(Path.Combine(bundle, "installed-addons.json"));
        using var document = JsonDocument.Parse(snapshot);
        var installed = document.RootElement.GetProperty("Installed")[0];
        Require(installed.GetProperty("CodeSha256").GetString() == after!.CodeSha256
            && installed.GetProperty("LatestWriteUtc").GetDateTime() >= occurredAt.UtcDateTime
            && !snapshot.Contains("return 2", StringComparison.Ordinal) && !snapshot.Contains("Hotfix.lua", StringComparison.Ordinal),
            "The archive omitted the code identity or included package content.");
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 0,
            "The crash retry replaced the original installed package snapshot.");

        var startedAt = occurredAt.AddMinutes(-10);
        File.WriteAllText(lua, "return 3");
        var replacement = EsoInstalledAddonSnapshot.Read(addOns, addon)
            ?? throw new InvalidOperationException("The updated test package could not be fingerprinted.");
        Require(replacement.CodeSha256 != after.CodeSha256, "The updated fixture did not change code.");
        var exit = new EsoProcessExit(42, startedAt, occurredAt, 1);
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive, exit) == 2,
            "A later process match did not annotate the original snapshot.");
        using var matched = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundle, "installed-addons.json")));
        Require(matched.RootElement.GetProperty("ObservedAt").GetDateTimeOffset()
                == document.RootElement.GetProperty("ObservedAt").GetDateTimeOffset()
            && matched.RootElement.GetProperty("ClientStartedAtUtc").GetDateTime() == startedAt.UtcDateTime
            && matched.RootElement.GetProperty("EvidenceCutoffUtc").GetDateTime() == occurredAt.UtcDateTime
            && matched.RootElement.GetProperty("Installed")[0].GetProperty("CodeSha256").GetString() == after.CodeSha256
            && matched.RootElement.GetProperty("AddonsWithWritesAfterClientStart")[0].GetString() == addon
            && matched.RootElement.GetProperty("AddonsWithWritesAfterEvidenceCutoff")[0].GetString() == addon,
            "The late match replaced the first fingerprint or obscured writes made after the session.");
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive, exit) == 0,
            "Repeated process evidence rewrote an already matched installation snapshot.");

        File.WriteAllText(Path.Combine(addOns, "Outside.lua"), "return 3");
        File.WriteAllText(manifest, "## Version: 1.0.274\n../Outside.lua\n");
        Require(EsoInstalledAddonSnapshot.Read(addOns, addon) is null, "The fingerprint read outside the installed add-on.");
        Console.WriteLine("Passed: fingerprinted same-version ESO hotfixes and kept package contents out of crash metadata");
    }

    private static void CheckNativeLogSession(string root)
    {
        var profile = Path.Combine(root, "live");
        var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(profile, "Logs")).FullName;
        var archive = Path.Combine(root, "archive");
        File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");
        var source = Path.Combine(logs, "interface.log");
        var occurredAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var startedAt = occurredAt.AddMinutes(-10);
        var olderWrite = startedAt.UtcDateTime.AddSeconds(-1);
        File.WriteAllText(source, "previous client log");
        File.SetCreationTimeUtc(source, olderWrite.AddHours(-1));
        File.SetLastWriteTimeUtc(source, olderWrite);
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 1,
            "A native log without known process identity was lost before it could be attributed.");
        var bundle = Directory.GetDirectories(archive).Single();
        var current = Path.Combine(bundle, "interface.log");
        var previous = Path.Combine(bundle, "previous-session-interface.log");

        var reportClient = new EsoReporterObservation(occurredAt, @"C:\Game\eso64.exe", (42, startedAt.LocalDateTime.Ticks));
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive, reporter: reportClient) == 2
            && !File.Exists(current) && File.ReadAllText(previous) == "previous client log",
            "A provisional native log written before the identified launch remained attributed to the crash.");
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive, reporter: reportClient) == 0,
            "A log from before the known process started was captured again.");

        File.WriteAllText(source, "current client log");
        File.SetCreationTimeUtc(source, olderWrite.AddHours(-1));
        File.SetLastWriteTimeUtc(source, occurredAt.UtcDateTime.AddSeconds(-1));
        var exit = new EsoProcessExit(42, startedAt, occurredAt, 1);
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive, exit) == 2
            && File.ReadAllText(current) == "current client log"
            && File.ReadAllText(previous) == "previous client log",
            "A log file reused by the current client was not archived with the matching exit.");
        Console.WriteLine("Passed: separated previous ESO logs while retaining files reused by the current session");
    }

    private static void CheckCrashLogProfiles(string root)
    {
        var documents = Path.Combine(root, "Documents");
        var eso = Path.Combine(documents, "Elder Scrolls Online");
        var liveGame = Path.Combine(root, "games", "The Elder Scrolls Online", "game", "client", "eso64.exe");
        var ptsGame = Path.Combine(root, "games", "The Elder Scrolls Online PTS", "game", "client", "eso64.exe");
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-3);
        var occurredAt = startedAt.AddMinutes(2);
        var logsWritten = occurredAt.AddSeconds(-1).UtcDateTime;
        string CreateProfile(string name)
        {
            var profile = Path.Combine(eso, name);
            var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
            var logs = Directory.CreateDirectory(Path.Combine(profile, "Logs")).FullName;
            File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");
            var log = Path.Combine(logs, "interface.log");
            File.WriteAllText(log, name + " client fixture");
            File.SetLastWriteTimeUtc(log, logsWritten);
            return addOns;
        }

        var live = CreateProfile("live");
        Require(EsoFolders.ResolveCrashAddOns(live, liveGame, [documents]) == live &&
            EsoFolders.ResolveCrashAddOns(live, ptsGame, [documents]) is null &&
            EsoFolders.ResolveCrashAddOns(live, null, [documents]) is null,
            "Missing PTS or unidentified clients fell back to the Live profile.");
        var archive = Path.Combine(root, "archive");
        var exit = new EsoProcessExit(42, startedAt, occurredAt, 1, ptsGame);
        CrashEvidenceArchive.Capture(EsoFolders.ResolveCrashAddOns(live, ptsGame, [documents]), occurredAt, archive, exit);
        var bundle = Directory.GetDirectories(archive).Single();
        var file = Path.Combine(bundle, "interface.log");
        Require(File.Exists(Path.Combine(bundle, "process-exit.json")) && !File.Exists(file),
            "A PTS crash without a profile lost its process exit or captured a Live interface log.");

        var pts = CreateProfile("pts");
        Require(EsoFolders.ResolveCrashAddOns(live, ptsGame, []) == pts &&
            EsoFolders.ResolveCrashAddOns(pts, liveGame, [documents]) == live &&
            EsoFolders.DetectAddOns([documents]) == live, "Profile discovery did not keep crash and installation paths separate.");
        var liveRestart = (Id: 83, Started: startedAt.AddMinutes(1).LocalDateTime.Ticks);
        var evidence = new EsoCrashEvidence(occurredAt, occurredAt.AddMinutes(1), exit, null, null, null, null);
        var subsequentClients = new Dictionary<(int Id, long Started), string> { [liveRestart] = liveGame };
        var cutoff = evidence.GetLogCutoff(subsequentClients.Where(client => EsoFolders.CouldShareCrashProfile(ptsGame, client.Value))
            .Select(client => client.Key));
        Require(cutoff is null && EsoFolders.CouldShareCrashProfile(ptsGame, ptsGame) &&
            EsoFolders.CouldShareCrashProfile(ptsGame, null), "A Live restart cut off PTS logs or an unidentified restart was ignored.");
        CrashEvidenceArchive.Capture(EsoFolders.ResolveCrashAddOns(live, ptsGame, [documents]), occurredAt, archive, exit, logCutoff: cutoff);
        Require(File.ReadAllText(file) == "pts client fixture", "A PTS crash captured the wrong profile's interface log.");
        Console.WriteLine("Passed: separated Live and PTS profiles while preserving process evidence without a matching profile");
    }

    private static void CheckLoadingTimeline(string root)
    {
        var profile = Path.Combine(root, "live");
        var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(profile, "Logs")).FullName;
        var archive = Path.Combine(root, "archive");
        File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");

        var startedAt = new DateTimeOffset(2026, 12, 10, 3, 0, 0, TimeSpan.FromHours(8));
        var shownAt = startedAt.AddMinutes(1);
        var playerAt = shownAt.AddSeconds(1);
        var rendererAt = shownAt.AddSeconds(2);
        var texturesAt = shownAt.AddSeconds(3);
        var keepsAt = shownAt.AddSeconds(4);
        var loadedAt = shownAt.AddSeconds(5);
        var hiddenAt = loadedAt.AddSeconds(1);
        var animationAt = hiddenAt.AddSeconds(1);
        var disconnectedAt = loadedAt.AddMinutes(20);
        var exit = new EsoProcessExit(42, startedAt, disconnectedAt.AddSeconds(5), 0);
        var source = Path.Combine(logs, "interface.log");
        string Line(DateTimeOffset time, string message) =>
            time.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture) + " Load Screen - " + message;
        File.WriteAllLines(source,
        [
            Line(startedAt.AddSeconds(-1), "OnDisconnectedFromServer"),
            Line(shownAt, "Waiting On: RESUME_FROM_SUSPEND, "),
            Line(shownAt, "Show"),
            Line(shownAt, "Waiting On: fixture character name"),
            Line(shownAt.AddMilliseconds(150), "Waiting On: PLAYER, RENDERER, TEXTURES, "),
            Line(playerAt, "PLAYER Complete"),
            Line(rendererAt, "RENDERER Complete"),
            Line(texturesAt, "TEXTURES Complete"),
            Line(keepsAt, "KEEPS Complete"),
            Line(keepsAt.AddMilliseconds(500), "Waiting On: USER_INTERFACE, CHARACTER_ACTIVATED, "),
            Line(keepsAt.AddMilliseconds(750), "Waiting On: CHARACTER_ACTIVATED, fixture character name, "),
            Line(loadedAt, "Systems Loaded And Not Waiting For Teleport"),
            Line(hiddenAt, "Hide"),
            Line(animationAt, "Hide - Animation Complete"),
            Line(disconnectedAt, "OnDisconnectedFromServer"),
            Line(exit.OccurredAt.AddSeconds(2), "Show"),
        ]);
        File.SetLastWriteTimeUtc(source, disconnectedAt.UtcDateTime);

        CrashEvidenceArchive.Capture(addOns, exit.OccurredAt, archive, exit);
        var bundle = Directory.GetDirectories(archive).Single();
        var path = Path.Combine(bundle, "loading-timeline.json");
        var entries = JsonSerializer.Deserialize<EsoLoadingEvent[]>(File.ReadAllText(path));
        Require(entries is not null && entries.SequenceEqual(
        [
            new EsoLoadingEvent(shownAt, "LoadingScreenShown"),
            new EsoLoadingEvent(playerAt, "PlayerLoadComplete"),
            new EsoLoadingEvent(rendererAt, "RendererLoadComplete"),
            new EsoLoadingEvent(texturesAt, "TexturesLoadComplete"),
            new EsoLoadingEvent(keepsAt, "KeepsLoadComplete"),
            new EsoLoadingEvent(keepsAt.AddMilliseconds(500), "LoadingDependenciesPending", "USER_INTERFACE, CHARACTER_ACTIVATED"),
            new EsoLoadingEvent(loadedAt, "SystemsLoaded"),
            new EsoLoadingEvent(hiddenAt, "LoadingScreenHidden"),
            new EsoLoadingEvent(animationAt, "LoadingScreenAnimationComplete"),
            new EsoLoadingEvent(disconnectedAt, "ServerDisconnected"),
        ]), "The timeline lost or misattributed a loading event or disconnect.");

        var tail = Path.Combine(bundle, "interface.tail.log");
        var secondShownAt = disconnectedAt.AddSeconds(1);
        File.WriteAllLines(tail,
        [
            Line(disconnectedAt, "OnDisconnectedFromServer"),
            Line(secondShownAt, "Show"),
            Line(secondShownAt.AddMilliseconds(300), "Waiting On: TERRAIN_GEOMETRY, TEXTURES, "),
            Line(secondShownAt.AddMilliseconds(700), "Waiting On: TEXTURES, "),
        ]);
        File.SetLastWriteTimeUtc(tail, secondShownAt.AddMilliseconds(700).UtcDateTime);
        CrashEvidenceArchive.Capture(addOns, exit.OccurredAt, archive, exit,
            hang: new EsoApplicationHang(exit.ProcessId, exit.StartedAt, secondShownAt));
        entries = JsonSerializer.Deserialize<EsoLoadingEvent[]>(File.ReadAllText(path));
        Require(entries is not null && entries.SequenceEqual(
        [
            new EsoLoadingEvent(shownAt, "LoadingScreenShown"),
            new EsoLoadingEvent(playerAt, "PlayerLoadComplete"),
            new EsoLoadingEvent(rendererAt, "RendererLoadComplete"),
            new EsoLoadingEvent(texturesAt, "TexturesLoadComplete"),
            new EsoLoadingEvent(keepsAt, "KeepsLoadComplete"),
            new EsoLoadingEvent(keepsAt.AddMilliseconds(500), "LoadingDependenciesPending", "USER_INTERFACE, CHARACTER_ACTIVATED"),
            new EsoLoadingEvent(loadedAt, "SystemsLoaded"),
            new EsoLoadingEvent(hiddenAt, "LoadingScreenHidden"),
            new EsoLoadingEvent(animationAt, "LoadingScreenAnimationComplete"),
            new EsoLoadingEvent(disconnectedAt, "ServerDisconnected"),
            new EsoLoadingEvent(secondShownAt, "LoadingScreenShown"),
            new EsoLoadingEvent(secondShownAt.AddMilliseconds(700), "LoadingDependenciesPending", "TEXTURES"),
        ]), "A newer interface tail erased earlier loading markers or duplicated an overlapping marker.");

        File.Delete(source);
        File.Delete(Path.Combine(bundle, "interface.log"));
        var finalWaitAt = secondShownAt.AddSeconds(1);
        File.WriteAllLines(tail, [Line(finalWaitAt, "Waiting On: USER_INTERFACE, ")]);
        File.SetLastWriteTimeUtc(tail, finalWaitAt.UtcDateTime);
        CrashEvidenceArchive.Capture(addOns, exit.OccurredAt, archive, exit,
            reporter: new EsoReporterObservation(finalWaitAt, "later-wait-fixture", null));
        var newerEntries = JsonSerializer.Deserialize<EsoLoadingEvent[]>(File.ReadAllText(path));
        var expected = entries![..^1].Append(new EsoLoadingEvent(finalWaitAt, "LoadingDependenciesPending", "USER_INTERFACE"));
        Require(newerEntries?.SequenceEqual(expected) == true,
            "An updated log tail duplicated the wait snapshot or lost earlier transitions.");

        File.WriteAllLines(tail, [Line(finalWaitAt.AddSeconds(1), "Waiting On: fixture")]);
        File.SetLastWriteTimeUtc(tail, finalWaitAt.AddSeconds(1).UtcDateTime);
        CrashEvidenceArchive.Capture(addOns, exit.OccurredAt, archive, exit,
            reporter: new EsoReporterObservation(secondShownAt, "fixture", null));
        Require(JsonSerializer.Deserialize<EsoLoadingEvent[]>(File.ReadAllText(path))?.SequenceEqual(newerEntries!) == true,
            "An updated interface tail without milestones erased the validated timeline.");

        CrashEvidenceArchive.Capture(addOns, exit.OccurredAt, archive, exit, logCutoff: disconnectedAt.AddSeconds(-1));
        Require(!File.Exists(path) && File.Exists(Path.Combine(bundle, "after-session-interface.tail.log")),
            "A reclassified native log still had a loading timeline attributed to the matched session.");
        var closedSessions = Path.Combine(root, "closed-loading-session");
        // A large log retains only its tail, so each snapshot can replace the preceding markers.
        var padding = new string('x', 8 * 1024 * 1024);
        File.WriteAllLines(source, [padding, Line(shownAt, "Show")]);
        File.SetLastWriteTimeUtc(source, shownAt.UtcDateTime);
        CrashEvidenceArchive.CaptureClosedSession(addOns, exit.OccurredAt, closedSessions, exit, null);
        File.WriteAllLines(source, [padding, Line(hiddenAt, "Hide")]);
        File.SetLastWriteTimeUtc(source, hiddenAt.UtcDateTime);
        CrashEvidenceArchive.CaptureClosedSession(addOns, exit.OccurredAt, closedSessions, exit, null);
        var closed = Directory.GetDirectories(closedSessions).Single();
        Require(JsonSerializer.Deserialize<EsoLoadingEvent[]>(File.ReadAllText(Path.Combine(closed, "loading-timeline.json")))
            ?.Select(item => item.Event).SequenceEqual(["LoadingScreenShown", "LoadingScreenHidden"]) == true,
            "The closed session did not retain both markers before recovery.");

        var faultAt = exit.OccurredAt.AddSeconds(12);
        var fault = new EsoApplicationError(new EsoProcessIdentity(exit.ProcessId, exit.StartedAt), faultAt, "0xC0000005");
        File.WriteAllLines(source, [Line(faultAt, "Show")]);
        File.SetLastWriteTimeUtc(source, faultAt.UtcDateTime);
        var recovered = Path.Combine(root, "recovered-loading-crash");
        CrashEvidenceArchive.Capture(addOns, faultAt, recovered, windowsError: fault, closedSessionRoot: closedSessions);
        var recoveredTimeline = Path.Combine(Directory.GetDirectories(recovered).Single(), "loading-timeline.json");
        Require(JsonSerializer.Deserialize<EsoLoadingEvent[]>(File.ReadAllText(recoveredTimeline))?.SequenceEqual(
        [
            new EsoLoadingEvent(shownAt, "LoadingScreenShown"),
            new EsoLoadingEvent(hiddenAt, "LoadingScreenHidden"),
        ]) == true, "A delayed fault lost original loading markers after the interface log was overwritten.");

        Console.WriteLine("Passed: preserved loading and disconnect markers inside the matched ESO session only");
    }

    private static void CheckLiveLoadingCheckpoint(string root)
    {
        var profile = Path.Combine(root, "live");
        var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(profile, "Logs")).FullName;
        File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");
        var source = Path.Combine(logs, "interface.log");
        var observed = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds());
        var start = observed.AddMinutes(-4);
        var show = observed.AddSeconds(1);
        var loaded = observed.AddSeconds(2);
        var ended = observed.AddSeconds(3);
        var replacement = ended.AddSeconds(1);
        string Line(DateTimeOffset time, string message) =>
            time.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture) + " Load Screen - " + message;
        var checkpoint = new EsoLiveLoadingCheckpoint(observed);
        File.WriteAllLines(source,
        [
            Line(observed.AddSeconds(-1), "OnDisconnectedFromServer"),
            new string('x', 70 * 1024),
            Line(show, "Show"),
            Line(loaded, "TEXTURES Complete"),
        ]);
        File.SetLastWriteTimeUtc(source, loaded.UtcDateTime);
        using (File.Open(source, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            checkpoint.Sample(addOns, ended);
        Require(checkpoint.Events.SequenceEqual(
        [
            new EsoLoadingEvent(show, "LoadingScreenShown"),
            new EsoLoadingEvent(loaded, "TexturesLoadComplete"),
        ]), "The live checkpoint did not preserve only the matched native loading events.");

        File.WriteAllText(source, Line(replacement, "Show"));
        File.SetLastWriteTimeUtc(source, replacement.UtcDateTime);
        var archive = Path.Combine(root, "archive");
        var exit = new EsoProcessExit(42, start, ended, 1);
        CrashEvidenceArchive.Capture(addOns, ended, archive, exit, loadingCheckpoint: checkpoint.Events);
        var bundle = Directory.GetDirectories(archive).Single();
        var timeline = Path.Combine(bundle, "loading-timeline.json");
        Require(File.Exists(timeline) && !File.Exists(Path.Combine(bundle, "interface.log"))
            && JsonSerializer.Deserialize<EsoLoadingEvent[]>(File.ReadAllText(timeline))?.SequenceEqual(checkpoint.Events) == true,
            "An immediate restart discarded the earlier client loading checkpoint or attributed the new log to it.");
        var resumed = replacement.AddSeconds(1);
        var hidden = resumed.AddSeconds(1);
        checkpoint.Resume(resumed);
        File.WriteAllLines(source,
        [
            Line(replacement, "PLAYER Complete"),
            Line(hidden, "Hide"),
        ]);
        File.SetLastWriteTimeUtc(source, hidden.UtcDateTime);
        checkpoint.Sample(addOns, hidden);
        Require(checkpoint.Events.SequenceEqual(
        [
            new EsoLoadingEvent(show, "LoadingScreenShown"),
            new EsoLoadingEvent(loaded, "TexturesLoadComplete"),
            new EsoLoadingEvent(hidden, "LoadingScreenHidden"),
        ]), "A resumed checkpoint lost its earlier observations or included a shared-log event from the overlap.");
        Console.WriteLine("Passed: kept loading events observed while ESO was running after a fast restart");
    }

    private static void CheckApplicationErrorRecord(string archive)
    {
        var occurredAt = DateTimeOffset.UtcNow.AddSeconds(-40);
        var startedAt = occurredAt.AddHours(-1);
        var process = EsoProcessIdentity.FromWindowsEvent("0x189f", $"0x{startedAt.UtcDateTime.ToFileTimeUtc():x}", occurredAt)
            ?? throw new InvalidOperationException("The Windows fault process was not decoded.");
        Require(EsoProcessIdentity.FromWindowsEvent("0x0", "0x0", occurredAt) is null
            && EsoProcessIdentity.FromWindowsEvent("0x189f", $"0x{occurredAt.AddSeconds(1).UtcDateTime.ToFileTimeUtc():x}", occurredAt) is null
            && EsoProcessIdentity.FromWindowsEvent("0x189f", "0x7fffffffffffffff", occurredAt) is null,
            "Invalid Windows process fields were accepted.");
        var fields = new Dictionary<string, string>
        {
            ["ProcessId"] = "0x189f",
            ["ProcessCreationTime"] = $"0x{startedAt.UtcDateTime.ToFileTimeUtc():x}",
            ["AppVersion"] = "1.0.0.1",
            ["ModuleName"] = "unknown",
            ["ModuleVersion"] = "0.0.0.0",
            ["ExceptionCode"] = "C0000005",
            ["FaultingOffset"] = "00007ff7cd6adac0",
            ["AppPath"] = @"C:\private-application-fault-fixture\game\client\eso64.exe",
        };
        var error = EsoApplicationError.Read(fields, occurredAt)
            ?? throw new InvalidOperationException("The Windows fault event was not decoded.");
        var exit = new EsoProcessExit(6303, startedAt, occurredAt.AddSeconds(30), 1);
        Require(error.Matches(exit) && error.GamePath == fields["AppPath"],
            "A delayed ESO exit failed to match the Windows application fault or its executable path was lost.");
        Require(!error.Matches(exit with { ProcessId = 6304 })
            && !error.Matches(exit with { StartedAt = startedAt.AddTicks(1) })
            && !error.Matches(exit with { OccurredAt = occurredAt.AddMinutes(2) }),
            "A different process or stale exit was paired with the Windows application fault.");
        Require(CrashEvidenceArchive.Capture(null, occurredAt, archive, exit, windowsError: error) == 2,
            "The Windows fault metadata was lost when no WER report was available.");
        var bundle = Directory.GetDirectories(archive).Single();
        var faultJson = File.ReadAllText(Path.Combine(bundle, "application-error.json"));
        using var stored = JsonDocument.Parse(faultJson);
        Require(stored.RootElement.GetProperty("Process").GetProperty("ProcessId").GetInt32() == 6303
            && stored.RootElement.GetProperty("Process").GetProperty("StartedAt").GetDateTimeOffset() == startedAt
            && stored.RootElement.GetProperty("ExceptionCode").GetString() == "0xc0000005",
            "The local archive did not preserve the Windows fault identity and exception code.");
        Require(stored.RootElement.GetProperty("ApplicationVersion").GetString() == "1.0.0.1"
            && stored.RootElement.GetProperty("FaultModule").GetString() == "unknown"
            && stored.RootElement.GetProperty("ModuleVersion").GetString() == "0.0.0.0"
            && stored.RootElement.GetProperty("FaultOffset").GetString() == "0x00007ff7cd6adac0"
            && !faultJson.Contains("private-application-fault-fixture", StringComparison.Ordinal),
            "The local archive omitted Windows fault details or included the executable path.");
        fields["ModuleName"] = fields["AppPath"];
        fields["FaultingOffset"] = "invalid";
        Require(EsoApplicationError.Read(fields, occurredAt) is { FaultModule: null, FaultOffset: null },
            "An invalid fault offset or full module path entered local metadata.");
        Console.WriteLine("Passed: captured and matched Windows ESO fault records without a WER report");
    }

    private static void CheckLateFaultProcessSamples(string root)
    {
        var startInfo = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            CreateNoWindow = true,
        };
        if (Path.GetFileNameWithoutExtension(startInfo.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            startInfo.ArgumentList.Add(typeof(CrashEvidenceChecks).Assembly.Location);
        startInfo.ArgumentList.Add("--process-sample-fixture");
        using var child = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start a fixture client.");
        using var monitor = new EsoProcessExitMonitor();
        try
        {
            var startedAt = new DateTimeOffset(child.StartTime);
            var identity = new EsoProcessIdentity(child.Id, startedAt);
            var gamePath = child.MainModule?.FileName ?? throw new InvalidOperationException("The fixture client executable path is unavailable.");
            var key = (child.Id, startedAt.LocalDateTime.Ticks);
            Require(!monitor.Observe(new HashSet<(int, long)> { key }).Any()
                && string.Equals(monitor.GetGamePath(key), gamePath, StringComparison.OrdinalIgnoreCase)
                && monitor.SamplesBefore(identity, DateTimeOffset.UtcNow).Length > 0,
                "The live process fixture did not provide its executable and process samples.");
            child.StandardInput.WriteLine();
            child.StandardInput.Flush();
            Require(child.WaitForExit(5000) && child.ExitCode == 0, "The process fixture did not exit cleanly.");
            var exitedAt = new DateTimeOffset(child.ExitTime);
            var observedExit = monitor.Observe(new HashSet<(int, long)>()).Single();
            Require(observedExit.ExitCode == 0 && observedExit.ProcessId == child.Id && observedExit.OccurredAt == exitedAt,
                "The process observer lost or reclassified the client's zero exit.");
            Require(string.Equals(monitor.GetGamePath(key), gamePath, StringComparison.OrdinalIgnoreCase),
                "The recently exited process lost its executable path.");
            var faultAt = exitedAt.AddMinutes(3);
            Require(monitor.SamplesBefore(identity, faultAt) is { Length: > 0 } samples
                && samples.All(sample => sample.SampledAt <= exitedAt),
                "A delayed Windows fault lost the final samples from a cleanly exited process.");
            Require(monitor.SamplesBefore(identity with { StartedAt = startedAt.AddSeconds(1) }, faultAt).Length == 0,
                "A delayed fault adopted samples from a different process lifetime.");
            var fault = monitor.WithFaultSamples(new EsoApplicationError(identity, faultAt, "0xc0000005"));
            Require(monitor.FindCorroboratedZeroExit(fault, null) is null,
                "A fault outside the process exit match window adopted the client's exit.");
            Require(CrashEvidenceArchive.Capture(null, faultAt, root, windowsError: fault) == 1,
                "A delayed Windows fault without an abnormal exit was not archived.");
            var bundle = Directory.GetDirectories(root).Single();
            using var evidence = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundle, "application-error.json")));
            var archived = evidence.RootElement.GetProperty("RecentSamples");
            Require(archived.GetArrayLength() > 0 && archived[0].GetProperty("SampledAt").GetDateTimeOffset() <= exitedAt
                && archived[0].GetProperty("WorkingSetBytes").GetInt64() > 0
                && !File.Exists(Path.Combine(bundle, "process-exit.json")),
                "The fault archive dropped its process samples or invented an abnormal exit.");
            Console.WriteLine("Passed: retained pre-exit process samples for a delayed Windows fault");
            CheckCorroboratedZeroExit(Path.Combine(root, "zero-exit"), monitor, identity, exitedAt, gamePath);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    private static void CheckCorroboratedZeroExit(string root, EsoProcessExitMonitor monitor, EsoProcessIdentity identity,
        DateTimeOffset exitedAt, string gamePath)
    {
        var reporterAt = exitedAt.AddSeconds(5);
        var reporter = new EsoReporterObservation(reporterAt, gamePath, (identity.ProcessId, identity.StartedAt.LocalDateTime.Ticks));
        var fault = new EsoApplicationError(identity, reporterAt, "0xc0000005");
        Require(monitor.FindCorroboratedZeroExit(null, null) is null &&
            monitor.FindCorroboratedZeroExit(fault with { Process = identity with { StartedAt = identity.StartedAt.AddSeconds(1) } }, null) is null &&
            monitor.FindCorroboratedZeroExit(null, reporter with { GamePath = gamePath + ".other" }) is null &&
            monitor.FindCorroboratedZeroExit(null, reporter with { OccurredAt = reporterAt.AddMinutes(1) }) is null,
            "An uncorroborated exit was matched to crash evidence.");

        var exit = monitor.FindCorroboratedZeroExit(null, reporter)
            ?? throw new InvalidOperationException("A matched native reporter lost the client's zero exit code.");
        Require(exit.ExitCode == 0 && exit.OccurredAt == exitedAt && monitor.FindCorroboratedZeroExit(fault, null) == exit,
            "The reporter and fault did not match the same observed process exit.");

        var profile = Path.Combine(root, "live");
        var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(profile, "Logs")).FullName;
        File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");
        var afterExit = Path.Combine(logs, "interface.log");
        File.WriteAllText(afterExit, "log written after the matched client exited");
        File.SetLastWriteTimeUtc(afterExit, exitedAt.AddSeconds(1).UtcDateTime);
        var archive = Path.Combine(root, "archive");
        CrashEvidenceArchive.Capture(addOns, reporterAt, archive, reporter: reporter);
        CrashEvidenceArchive.Capture(addOns, reporterAt, archive, exit, reporter: reporter);
        var bundle = Directory.GetDirectories(archive).Single();
        using var evidence = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundle, "process-exit.json")));
        Require(evidence.RootElement.GetProperty("ExitCode").GetInt32() == 0 &&
            evidence.RootElement.GetProperty("OccurredAt").GetDateTimeOffset() == exitedAt &&
            File.Exists(Path.Combine(bundle, "after-session-interface.log")) &&
            !File.Exists(Path.Combine(bundle, "interface.log")),
            "A corroborated zero exit was lost or the crash bundle retained a log written after the observed exit.");
        Console.WriteLine("Passed: retained the matched zero exit and its log cutoff with independent crash evidence");
    }

    private static void CheckClosedSessionEvidence(string root)
    {
        var profile = Path.Combine(root, "live");
        var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(profile, "Logs")).FullName;
        var saves = Directory.CreateDirectory(Path.Combine(profile, "SavedVariables")).FullName;
        var errors = Directory.CreateDirectory(Path.Combine(profile, "Errors")).FullName;
        var archive = Path.Combine(root, "SessionEvidence");
        File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");
        var ended = DateTimeOffset.UtcNow.AddMinutes(-5);
        var exit = new EsoProcessExit(42, ended.AddHours(-1), ended, 0);
        var source = Path.Combine(logs, "interface.log");
        var history = Path.Combine(saves, "GeurtsESOBeastMinimap.lua");
        var privateLog = Path.Combine(saves, "LibDebugLogger.lua");
        var dump = Path.Combine(errors, Guid.NewGuid().ToString("D") + ".dmp");
        void Write(string file, string content, DateTimeOffset timestamp)
        {
            File.WriteAllText(file, content);
            File.SetLastWriteTimeUtc(file, timestamp.UtcDateTime);
        }
        Write(source, "last log entry from the closed session", ended.AddSeconds(-1));
        Write(history, "GeurtsESOBeastMinimapVerboseLog =\n{\n    [\"message\"] = \"fixture transition\",\n}\n", ended.AddSeconds(-2));
        Write(privateLog, "optional library fixture", ended.AddSeconds(-2));
        Write(dump, "raw dump fixture", ended.AddSeconds(-2));

        Require(CrashEvidenceArchive.CaptureClosedSession(addOns, ended, archive, exit, null) == 3,
            "The zero-exit archive lost its exit status, native log, or ESOBeast history.");
        var bundle = Directory.GetDirectories(archive).Single();
        Require(!File.Exists(Path.Combine(bundle, Path.GetFileName(dump))) && !File.Exists(Path.Combine(bundle, Path.GetFileName(privateLog))),
            "A zero-exit archive copied crash or unrelated logging data.");

        Write(source, "new client session", ended.AddSeconds(2));
        Require(CrashEvidenceArchive.CaptureClosedSession(addOns, ended, archive, exit, ended.AddSeconds(1)) == 0 &&
            File.ReadAllText(Path.Combine(bundle, "interface.log")) == "last log entry from the closed session",
            "A restart replaced the previous session's archived interface log.");

        Write(history, "GeurtsESOBeastMinimapVerboseLog =\n{\n    [\"message\"] = \"replacement session\",\n}\n", ended.AddSeconds(3));
        var faultAt = ended.AddSeconds(12);
        var fault = new EsoApplicationError(new EsoProcessIdentity(exit.ProcessId, exit.StartedAt), faultAt, "0xC0000005");
        var crashArchive = Path.Combine(root, "matched-crash");
        CrashEvidenceArchive.Capture(addOns, faultAt, crashArchive, windowsError: fault, closedSessionRoot: archive);
        var match = Directory.GetDirectories(crashArchive).Single();
        var restoredLog = Path.Combine(match, "interface.log");
        var restoredHistory = Path.Combine(match, "GeurtsESOBeastMinimap.verbose.log");
        Require(File.Exists(restoredLog)
            && File.ReadAllText(restoredLog) == "last log entry from the closed session"
            && File.ReadAllText(restoredHistory).Contains("fixture transition", StringComparison.Ordinal)
            && File.Exists(Path.Combine(match, "process-exit.json")),
            "A delayed Windows report lost the matching closed-session logs after a restart.");

        var differentProcess = fault with { Process = new EsoProcessIdentity(exit.ProcessId, ended.AddSeconds(1)) };
        var unrelatedArchive = Path.Combine(root, "unrelated-crash");
        CrashEvidenceArchive.Capture(null, faultAt, unrelatedArchive, windowsError: differentProcess, closedSessionRoot: archive);
        var unrelated = Directory.GetDirectories(unrelatedArchive).Single();
        Require(!File.Exists(Path.Combine(unrelated, "interface.log")) && !File.Exists(Path.Combine(unrelated, "process-exit.json")),
            "A reused process ID pulled evidence from the wrong ESO session.");

        for (var count = 1; count <= 3; count++)
        {
            var later = ended.AddMinutes(count);
            CrashEvidenceArchive.CaptureClosedSession(null, later, archive, exit with { OccurredAt = later }, null);
        }
        Require(Directory.GetDirectories(archive).Length == 3 && !Directory.Exists(bundle) &&
            CrashEvidenceArchive.CaptureClosedSession(addOns, ended, archive, exit, null) == 0,
            "The closed-session retention limit failed or a retry recreated a pruned session.");
        Console.WriteLine("Passed: retained zero-exit ESO session logs across a restart with a three-session limit");
    }

    private static void CheckFinalSessionLogs(string root)
    {
        var profile = Path.Combine(root, "live");
        var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(profile, "Logs")).FullName;
        var saved = Directory.CreateDirectory(Path.Combine(profile, "SavedVariables")).FullName;
        var archive = Path.Combine(root, "archive");
        File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");
        var interfaceLog = Path.Combine(logs, "interface.log");
        var clientLog = Path.Combine(logs, "client.log");
        var historyFile = Path.Combine(saved, "GeurtsWoodlandHUD.lua");
        var reporterAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var exit = new EsoProcessExit(42, reporterAt.AddMinutes(-8), reporterAt.AddSeconds(5), 1);
        const int tailLimit = 8 * 1024 * 1024;

        void WriteSources(string detail, DateTimeOffset timestamp)
        {
            File.WriteAllText(interfaceLog, detail);
            using (var client = File.Create(clientLog))
            {
                client.Position = tailLimit;
                client.Write(System.Text.Encoding.ASCII.GetBytes(detail));
            }
            File.WriteAllText(historyFile, $"GeurtsWoodlandHUDVerboseLog =\n{{\n    [\"message\"] = \"{detail}\",\n}}\n");
            foreach (var file in new[] { interfaceLog, clientLog, historyFile })
                File.SetLastWriteTimeUtc(file, timestamp.UtcDateTime);
        }

        WriteSources("before reporter", reporterAt.AddSeconds(-1));
        Require(CrashEvidenceArchive.Capture(addOns, reporterAt, archive) == 3,
            "The initial full log, bounded log tail and add-on history were not preserved.");
        var bundle = Directory.GetDirectories(archive).Single();
        var full = Path.Combine(bundle, "interface.log");
        var tail = Path.Combine(bundle, "client.tail.log");
        var history = Path.Combine(bundle, "GeurtsWoodlandHUD.verbose.log");
        Require(File.ReadAllText(full) == "before reporter", "The initial snapshot was lost.");

        WriteSources("last teleport detail", reporterAt.AddSeconds(3));
        Require(CrashEvidenceArchive.Capture(addOns, reporterAt, archive, exit) == 4,
            "The game exit and updated logs were not captured together.");
        Require(File.ReadAllText(full) == "last teleport detail"
            && new FileInfo(tail).Length == tailLimit
            && File.ReadAllText(tail).EndsWith("last teleport detail", StringComparison.Ordinal)
            && File.ReadAllText(history).Contains("last teleport detail", StringComparison.Ordinal),
            "The final pre-exit detail is missing from a session log.");
        Require(CrashEvidenceArchive.Capture(addOns, reporterAt, archive, exit) == 0,
            "Unchanged snapshots were needlessly recopied.");

        WriteSources("new client session", exit.OccurredAt.AddSeconds(1));
        Require(CrashEvidenceArchive.Capture(addOns, reporterAt, archive, exit) == 0
            && File.ReadAllText(full) == "last teleport detail",
            "Logs from the restarted client replaced the archived session.");
        Console.WriteLine("Passed: refreshed full logs, bounded tails and add-on history through the matched client exit");

        var lateArchive = Path.Combine(root, "late-evidence");
        var lateReporterAt = exit.OccurredAt.AddSeconds(8);
        Require(CrashEvidenceArchive.Capture(addOns, lateReporterAt, lateArchive) == 3,
            "The fixture did not capture the files before the older process exit was known.");
        var lateBundle = Directory.GetDirectories(lateArchive).Single();
        Require(CrashEvidenceArchive.Capture(addOns, lateReporterAt, lateArchive, exit) == 4,
            "Snapshots written after the matched ESO client exited stayed in its current session evidence.");
        foreach (var name in new[] { "interface.log", "client.tail.log", "GeurtsWoodlandHUD.verbose.log" })
        {
            Require(!File.Exists(Path.Combine(lateBundle, name))
                && File.ReadAllText(Path.Combine(lateBundle, "after-session-" + name))
                    .Contains("new client session", StringComparison.Ordinal),
                "A post-exit snapshot was discarded or kept without the after-session label.");
        }
        WriteSources("recovered pre-exit evidence", exit.OccurredAt.AddSeconds(-1));
        Require(CrashEvidenceArchive.Capture(addOns, lateReporterAt, lateArchive, exit) == 3
            && File.ReadAllText(Path.Combine(lateBundle, "interface.log")) == "recovered pre-exit evidence",
            "A post-exit snapshot prevented recovery of the earlier matching evidence.");
        Console.WriteLine("Passed: relabelled snapshots after an ESO exit was matched retroactively");

        var restartedAt = exit.OccurredAt.AddSeconds(1);
        WriteSources("replacement client log", restartedAt);
        var fault = new EsoApplicationError(new EsoProcessIdentity(exit.ProcessId, exit.StartedAt), lateReporterAt, "0xc0000005");
        var queue = new EsoCrashEvidenceQueue();
        queue.Schedule(lateReporterAt, lateReporterAt, windowsError: fault);
        var pending = queue.GetPending(lateReporterAt).Single();
        Require(pending.GetLogCutoff([(42, exit.StartedAt.LocalDateTime.Ticks)]) is null,
            "The crashed client's own start was treated as a later launch.");
        var cutoff = pending.GetLogCutoff(
            [(84, restartedAt.AddSeconds(2).LocalDateTime.Ticks), (42, restartedAt.LocalDateTime.Ticks)]);
        var restartedArchive = Path.Combine(root, "known-restart");
        Require(cutoff == restartedAt.AddTicks(-1)
            && CrashEvidenceArchive.Capture(addOns, lateReporterAt, restartedArchive, logCutoff: cutoff, windowsError: fault) == 1,
            "A delayed Windows fault attached the first log from a restarted client before its exit was matched.");
        Console.WriteLine("Passed: limited delayed fault evidence to just before the first newer ESO launch");
    }

    private static void CheckReporterOnly(string archive)
    {
        var first = DateTimeOffset.UtcNow.AddSeconds(-10);
        var second = first.AddSeconds(5);
        var startedAt = first.AddMinutes(-15);
        const string gamePath = @"C:\Private\ESO\eso64.exe";
        var matched = new EsoReporterObservation(first, gamePath, (42, startedAt.LocalDateTime.Ticks));
        var unmatched = EsoReporterObservation.Create(second, second, gamePath,
            new Dictionary<(int Id, long Started), EsoRecentClient>());

        Require(CrashEvidenceArchive.Capture(null, first, archive, reporter: matched) == 1
            && CrashEvidenceArchive.Capture(null, second, archive, reporter: unmatched) == 1,
            "Reporter-only crashes without an ESO profile were discarded or deduplicated.");
        Require(CrashEvidenceArchive.Capture(null, first, archive, reporter: matched) == 0,
            "An archive retry rewrote the same reporter observation.");

        var bundles = Directory.GetDirectories(archive).Order(StringComparer.Ordinal).ToArray();
        Require(bundles.Length == 2, "Expected one local bundle per distinct reporter observation.");
        var contents = File.ReadAllText(Path.Combine(bundles[0], "reporter-observation.json"));
        using var firstRecord = JsonDocument.Parse(contents);
        using var secondRecord = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundles[1], "reporter-observation.json")));
        Require(firstRecord.RootElement.GetProperty("OccurredAt").GetDateTimeOffset() == first
            && firstRecord.RootElement.GetProperty("ClientProcessId").GetInt32() == 42
            && firstRecord.RootElement.GetProperty("ClientStartedAt").GetDateTimeOffset() == startedAt
            && !contents.Contains("Private", StringComparison.Ordinal)
            && secondRecord.RootElement.GetProperty("OccurredAt").GetDateTimeOffset() == second
            && secondRecord.RootElement.GetProperty("ClientProcessId").ValueKind == JsonValueKind.Null
            && secondRecord.RootElement.GetProperty("ClientStartedAt").ValueKind == JsonValueKind.Null,
            "A reporter archive lost its timestamp or misattributed the game process.");
        Console.WriteLine("Passed: retained separate local reporter observations without dumps, files, or known game processes");
    }

    private static void CheckReporterFreshness()
    {
        var now = DateTimeOffset.UtcNow;
        Require(EsoReporterObservation.IsWithinDetectionWindow(now, now)
            && EsoReporterObservation.IsWithinDetectionWindow(now.AddSeconds(-59), now)
            && !EsoReporterObservation.IsWithinDetectionWindow(DateTimeOffset.MinValue, now),
            "A fresh reporter or game sample was skipped, or a missing sample was treated as recent.");
        Require(!EsoReporterObservation.IsWithinDetectionWindow(now.AddMinutes(-1), now)
            && !EsoReporterObservation.IsWithinDetectionWindow(now.AddHours(-2), now),
            "An old crash reporter was admitted because a new ESO client was running.");
        Require(!EsoReporterObservation.IsWithinDetectionWindow(now.AddSeconds(1), now),
            "A report outside the observation window was admitted.");
        Require(EsoReporterObservation.OutsideDetectionWindow(now.AddMinutes(-1), now)
            && !EsoReporterObservation.OutsideDetectionWindow(now.AddSeconds(-59), now),
            "Reporter deduplication expired before the observation window closed.");
        Console.WriteLine("Passed: admitted fresh ESO reporter processes and skipped stale reporters after restart");
    }

    private static void CheckReporterBundleRetention(string archive)
    {
        var first = DateTimeOffset.UtcNow.AddMinutes(-10);
        for (var index = 0; index < 15; index++)
        {
            var occurredAt = first.AddSeconds(index);
            var reporter = new EsoReporterObservation(occurredAt, string.Empty, null);
            Require(CrashEvidenceArchive.Capture(null, occurredAt, archive, reporter: reporter) == 1,
                "A distinct reporter-only crash was not archived.");
            if (index == 0)
                File.WriteAllText(Path.Combine(Directory.GetDirectories(archive).Single(), "after-session-client.tail.log"),
                    "replacement client log");
        }

        var bundles = Directory.GetDirectories(archive).Order(StringComparer.Ordinal).ToArray();
        Require(bundles.Length == 12, "Reporter-only bundles escaped the local retention limit.");
        using var oldest = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundles[0], "reporter-observation.json")));
        Require(oldest.RootElement.GetProperty("OccurredAt").GetDateTimeOffset() == first.AddSeconds(3),
            "Retention did not keep the most recent reporter observations.");
        Console.WriteLine("Passed: pruned old reporter-only crash bundles");
    }

    private static void CheckReporterProcessMatch(string root)
    {
        var reporterAt = new DateTimeOffset(2026, 12, 10, 1, 56, 29, TimeSpan.FromHours(8));
        var observedAt = reporterAt.AddSeconds(4);
        var startedAt = reporterAt.AddHours(-4);
        const string clientPath = @"C:\Game\game\client\eso64.exe";
        const string otherInstall = @"D:\OtherGame\game\client\eso64.exe";
        var otherClient = (Id: 28, Started: startedAt.AddMinutes(1).LocalDateTime.Ticks);
        var recentGames = new Dictionary<(int Id, long Started), EsoRecentClient>
        {
            [(42, startedAt.LocalDateTime.Ticks)] = new(reporterAt.AddSeconds(-1), clientPath.ToUpperInvariant()),
            [(83, reporterAt.AddSeconds(2).LocalDateTime.Ticks)] = new(reporterAt.AddSeconds(3), clientPath),
            [(79, startedAt.AddMinutes(-10).LocalDateTime.Ticks)] = new(reporterAt.AddMinutes(-1), clientPath),
            [otherClient] = new(reporterAt, otherInstall),
            [(61, startedAt.AddMinutes(2).LocalDateTime.Ticks)] = new(reporterAt, null),
        };
        var reporter = EsoReporterObservation.Create(reporterAt, observedAt, clientPath, recentGames);
        var exit = new EsoProcessExit(42, startedAt, reporterAt.AddSeconds(5), 1, clientPath);
        Require(reporter.HasRecentClient && reporter.Matches(exit),
            "Other installs or path casing prevented the reporter from matching its ESO exit.");
        Require(!reporter.Matches(exit with { ProcessId = 83 })
            && !reporter.Matches(exit with { StartedAt = startedAt.AddSeconds(1) })
            && !reporter.Matches(exit with { GamePath = @"D:\OtherGame\game\client\eso64.exe" })
            && !reporter.Matches(exit with { OccurredAt = reporterAt.AddSeconds(61) })
            && !reporter.Matches(exit with { OccurredAt = reporterAt.AddSeconds(-16) }),
            "Unrelated client metadata matched the ESO reporter.");
        recentGames[(25, startedAt.AddMinutes(1).LocalDateTime.Ticks)] = new(reporterAt, clientPath);
        var ambiguous = EsoReporterObservation.Create(reporterAt, observedAt, clientPath, recentGames);
        Require(ambiguous.HasRecentClient && ambiguous.Client is null && !ambiguous.Matches(exit),
            "An ambiguous reporter was attributed to one of two observed game clients.");
        recentGames.Remove((25, startedAt.AddMinutes(1).LocalDateTime.Ticks));
        recentGames[(42, startedAt.LocalDateTime.Ticks)] = new(reporterAt.AddSeconds(-25), clientPath);
        var delayed = EsoReporterObservation.Create(reporterAt, observedAt, clientPath, recentGames);
        Require(delayed.HasRecentClient && delayed.Client is null,
            "A delayed reporter either lost its recently observed installation or adopted an unproven process identity.");
        recentGames.Remove((42, startedAt.LocalDateTime.Ticks));
        var unbound = EsoReporterObservation.Create(reporterAt, observedAt, clientPath, recentGames);
        Require(!unbound.HasRecentClient && unbound.Client is null,
            "A different installation, a future client, or an unreadable executable corroborated a native reporter.");

        var queue = new EsoCrashEvidenceQueue();
        var otherFault = new EsoApplicationError(new EsoProcessIdentity(otherClient.Id, startedAt.AddMinutes(1)),
            reporterAt.AddSeconds(1), "0xc0000005");
        queue.Schedule(otherFault.OccurredAt, observedAt, windowsError: otherFault);
        queue.Schedule(reporterAt, observedAt, reporterObservation: unbound);
        var pending = queue.GetPending(observedAt);
        Require(pending.Length == 2 && pending.Single(item => item.Reporter == unbound).Process is null,
            "A nearby Windows fault assigned an unbound reporter to a different installation.");

        var profile = Path.Combine(root, "live");
        var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
        var errors = Directory.CreateDirectory(Path.Combine(profile, "Errors")).FullName;
        var archive = Path.Combine(root, "archive");
        File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");
        var earlierDump = Path.Combine(errors, Guid.NewGuid().ToString("D") + ".dmp");
        File.WriteAllText(earlierDump, "native crash dump");
        File.SetCreationTimeUtc(earlierDump, reporterAt.UtcDateTime.AddSeconds(-12));
        File.SetLastWriteTimeUtc(earlierDump, reporterAt.UtcDateTime.AddSeconds(-12));
        var exitObservedAt = reporterAt.AddSeconds(20);
        var epoch = new DateTimeOffset(DateTime.FromFileTimeUtc(0));
        var estimated = EsoProcessExitMonitor.ResolveExitTime(startedAt, epoch, exitObservedAt);
        Require(estimated == (exitObservedAt, true)
            && EsoProcessExitMonitor.ResolveExitTime(startedAt, null, exitObservedAt) == estimated
            && EsoProcessExitMonitor.ResolveExitTime(startedAt, exitObservedAt.AddMinutes(1), exitObservedAt) == estimated
            && EsoProcessExitMonitor.ResolveExitTime(startedAt, exit.OccurredAt, exitObservedAt) == (exit.OccurredAt, false),
            "An invalid exit timestamp was retained or a valid Windows exit timestamp was discarded.");
        var delayedExit = exit with { OccurredAt = estimated.Timestamp, UsedObservedExitTime = estimated.UsedObservation };
        var delayedEvidence = new EsoCrashEvidenceQueue();
        delayedEvidence.Schedule(reporterAt, observedAt, reporterObservation: reporter);
        delayedEvidence.Schedule(delayedExit.OccurredAt, exitObservedAt, exit: delayedExit);
        var matched = delayedEvidence.GetPending(exitObservedAt).Single();
        Require(matched.OccurredAt == reporterAt && matched.Exit == delayedExit && matched.Reporter == reporter
            && CrashEvidenceArchive.Capture(addOns, matched.OccurredAt, archive, matched.Exit, reporter: matched.Reporter) == 3,
            "The matched crash bundle did not preserve both the early dump and the later client exit.");
        var bundle = Directory.GetDirectories(archive).Single();
        Require(File.Exists(Path.Combine(bundle, Path.GetFileName(earlierDump)))
            && File.Exists(Path.Combine(bundle, "process-exit.json"))
            && File.Exists(Path.Combine(bundle, "reporter-observation.json")),
            "The early dump and later client exit were not archived together.");
        using var exitRecord = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundle, "process-exit.json")));
        Require(exitRecord.RootElement.GetProperty("OccurredAt").GetDateTimeOffset() == exitObservedAt
            && exitRecord.RootElement.GetProperty("UsedObservedExitTime").GetBoolean(),
            "The archived ESO exit did not disclose its fallback observation time.");
        Console.WriteLine("Passed: correlated a delayed ESO exit when Windows returned the FILETIME epoch");
    }

    private static void CheckEvidenceProcessIsolation()
    {
        var occurredAt = DateTimeOffset.UtcNow.AddSeconds(-10);
        var observedAt = occurredAt.AddSeconds(8);
        var first = new EsoProcessIdentity(42, occurredAt.AddMinutes(-16));
        var second = new EsoProcessIdentity(43, occurredAt.AddMinutes(-15));
        var gamePath = @"C:\Game\game\client\eso64.exe";
        var queue = new EsoCrashEvidenceQueue();
        var hang = new EsoApplicationHang(first.ProcessId, first.StartedAt, occurredAt);
        var fault = new EsoApplicationError(second, occurredAt.AddSeconds(1), "0xc0000005");
        var exit = new EsoProcessExit(second.ProcessId, second.StartedAt, occurredAt.AddSeconds(7), 1, gamePath);
        queue.Schedule(occurredAt, observedAt, hang: hang);
        queue.Schedule(fault.OccurredAt, observedAt, windowsError: fault);
        queue.Schedule(exit.OccurredAt, observedAt, exit);
        var evidence = queue.GetPending(observedAt);
        Require(evidence.Length == 2
            && evidence.Single(item => item.Hang == hang).WindowsError is null
            && evidence.Single(item => item.WindowsError == fault).Exit == exit,
            "Nearby evidence crossed process identities or a delayed matching exit was lost.");

        var ambiguous = new EsoReporterObservation(occurredAt.AddSeconds(2), gamePath, null);
        queue.Schedule(ambiguous.OccurredAt, observedAt, reporterObservation: ambiguous);
        evidence = queue.GetPending(observedAt);
        Require(evidence.Length == 3 && evidence.Single(item => item.Reporter == ambiguous).Process is null,
            "An ambiguous reporter observation was attached to an arbitrary process.");

        queue.Clear();
        var samePidNewLaunch = new EsoProcessIdentity(first.ProcessId, first.StartedAt.AddMinutes(1));
        var otherExit = exit with { ProcessId = samePidNewLaunch.ProcessId, StartedAt = samePidNewLaunch.StartedAt };
        var originalFault = new EsoApplicationError(first, occurredAt.AddSeconds(1), "0xc0000005");
        var matchingHang = new EsoApplicationHang(samePidNewLaunch.ProcessId, samePidNewLaunch.StartedAt,
            otherExit.OccurredAt.AddSeconds(1));
        queue.Schedule(occurredAt, observedAt, hang: hang);
        queue.Schedule(originalFault.OccurredAt, observedAt, windowsError: originalFault);
        queue.Schedule(otherExit.OccurredAt, observedAt, otherExit);
        queue.Schedule(matchingHang.OccurredAt, observedAt, hang: matchingHang);
        evidence = queue.GetPending(observedAt);
        Require(evidence.Length == 2
            && evidence.Single(item => item.Hang == hang).WindowsError == originalFault
            && evidence.Single(item => item.Hang == matchingHang).Exit == otherExit,
            "An ESO process reused after restart was confused with its predecessor.");
        Require(queue.GetPending(observedAt + CrashEvidenceArchive.RetryWindow).Length == 0,
            "The evidence queue retained expired matches.");
        Console.WriteLine("Passed: correlated crash records by process identity and isolated ambiguous evidence");
    }

    private static void CheckDelayedWindowsFaultMatch()
    {
        var faultAt = DateTimeOffset.UtcNow.AddMinutes(-2);
        var process = new EsoProcessIdentity(512, faultAt.AddHours(-4));
        var fault = new EsoApplicationError(process, faultAt, "0xc0000005");
        var exit = new EsoProcessExit(process.ProcessId, process.StartedAt, faultAt.AddSeconds(61), unchecked((int)0xc0000005));
        var queue = new EsoCrashEvidenceQueue();

        queue.Schedule(faultAt, faultAt, windowsError: fault);
        Require(queue.GetPending(faultAt.AddSeconds(60)).Length == 0, "A Windows fault kept scanning source files past the retry window.");
        queue.Schedule(exit.OccurredAt, exit.OccurredAt, exit);
        var evidence = queue.GetPending(exit.OccurredAt).Single();
        Require(evidence.OccurredAt == faultAt && evidence.WindowsError == fault && evidence.Exit == exit,
            "The launcher exit after 61 seconds did not rejoin its Windows fault.");

        queue.Clear();
        queue.Schedule(exit.OccurredAt, exit.OccurredAt, exit);
        var observedAt = exit.OccurredAt.AddSeconds(61);
        Require(queue.GetPending(observedAt).Length == 0, "An exit kept scanning source files while waiting for Windows evidence.");
        queue.Schedule(faultAt, observedAt, windowsError: fault);
        evidence = queue.GetPending(observedAt).Single();
        Require(evidence.OccurredAt == exit.OccurredAt && evidence.WindowsError == fault && evidence.Exit == exit,
            "A Windows fault delivered late did not rejoin the already archived exit.");

        queue.Clear();
        queue.Schedule(faultAt, faultAt, windowsError: fault);
        var tooLate = exit with { OccurredAt = faultAt + EsoApplicationError.ExitMatchWindow };
        queue.Schedule(tooLate.OccurredAt, tooLate.OccurredAt, tooLate);
        Require(queue.GetPending(tooLate.OccurredAt).Single().WindowsError is null,
            "An exit outside the Windows fault pairing window was merged.");
        Console.WriteLine("Passed: correlated delayed ESO faults and exits after local file retries stopped");
    }

    private static void CheckSavedHistory(string root)
    {
        var profile = Path.Combine(root, "live");
        var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
        var saved = Directory.CreateDirectory(Path.Combine(profile, "SavedVariables")).FullName;
        var archive = Path.Combine(root, "archive");
        File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");
        var occurredAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        const string history = """
            GeurtsWoodlandHUDVerboseLog =
            {
                ["entries"] =
                {
                    [1] =
                    {
                        ["message"] = "last teleport detail",
                    },
                },
            }
            """;
        var file = Path.Combine(saved, "GeurtsWoodlandHUD.lua");
        File.WriteAllText(file, """
            GeurtsWoodlandHUDSavedVariables =
            {
                ["private-setting"] = true,
            }
            """ + "\n" + history + "\n" + """
            GeurtsWoodlandHUDChatHistory =
            {
                ["private-chat"] = "fixture message",
            }
            """);
        File.SetLastWriteTimeUtc(file, occurredAt.UtcDateTime.AddSeconds(-2));
        var newer = Path.Combine(saved, "GeurtsESOBeastMinimap.lua");
        File.WriteAllText(newer, "GeurtsESOBeastMinimapVerboseLog =\n{\n    [\"entries\"] = {},\n}\n");
        File.SetLastWriteTimeUtc(newer, occurredAt.UtcDateTime.AddSeconds(2));
        var performance = Path.Combine(saved, "GeurtsESOBeastPerformance.lua");
        const string performanceHistory = "GeurtsESOBeastPerformanceVerboseLog =\n{\n    [\"message\"] = \"video tooltips initialized\",\n}\n";
        File.WriteAllText(performance, performanceHistory);
        File.SetLastWriteTimeUtc(performance, occurredAt.UtcDateTime.AddSeconds(-1));

        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 2, "Expected the two pre-crash add-on histories.");
        var bundle = Directory.GetDirectories(archive).Single();
        var snapshot = Path.Combine(bundle, "GeurtsWoodlandHUD.verbose.log");
        Require(File.ReadAllText(snapshot).ReplaceLineEndings("\n").TrimEnd() == history.ReplaceLineEndings("\n"),
            "Saved diagnostic history was lost or included adjacent private data.");
        Require(File.ReadAllText(Path.Combine(bundle, "GeurtsESOBeastPerformance.verbose.log")).ReplaceLineEndings("\n") == performanceHistory,
            "The Performance add-on diagnostic history was lost.");
        Require(File.GetLastWriteTimeUtc(snapshot) == File.GetLastWriteTimeUtc(file), "The save timestamp was lost.");
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 0, "The history snapshot was copied twice.");
        Console.WriteLine("Passed: saved only the eligible ESOBeast history without LibDebugLogger");
    }

    private static void CheckSavedHistorySession(string root)
    {
        const string addon = "GeurtsWoodlandHUD";
        var profile = Path.Combine(root, "live");
        var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
        var saved = Directory.CreateDirectory(Path.Combine(profile, "SavedVariables")).FullName;
        var archive = Path.Combine(root, "archive");
        File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");
        var occurredAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var startedAt = occurredAt.AddMinutes(-10);
        var historic = startedAt.UtcDateTime.AddMinutes(-1);
        var addonSave = Path.Combine(saved, addon + ".lua");
        var optionalSave = Path.Combine(saved, "LibDebugLogger.lua");
        const string previous = "GeurtsWoodlandHUDVerboseLog =\n{\n    [\"message\"] = \"previous session\",\n}\n";
        File.WriteAllText(addonSave, previous);
        File.SetLastWriteTimeUtc(addonSave, historic);
        File.WriteAllText(optionalSave, "previous optional diagnostic");
        File.SetLastWriteTimeUtc(optionalSave, historic);

        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 2,
            "Saved history was lost before the crashed process was identified.");
        var bundle = Directory.GetDirectories(archive).Single();
        var currentAddon = Path.Combine(bundle, addon + ".verbose.log");
        var previousAddon = Path.Combine(bundle, "previous-session-" + addon + ".verbose.log");
        var currentOptional = Path.Combine(bundle, "LibDebugLogger.lua");
        var previousOptional = Path.Combine(bundle, "previous-session-LibDebugLogger.lua");
        var reporter = new EsoReporterObservation(occurredAt, string.Empty, (42, startedAt.LocalDateTime.Ticks));
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive, reporter: reporter) == 3
            && !File.Exists(currentAddon) && !File.Exists(currentOptional),
            "A saved history from before the matching client started remained in its current evidence.");
        Require(File.ReadAllText(previousAddon).ReplaceLineEndings("\n") == previous
            && File.ReadAllText(previousOptional) == "previous optional diagnostic",
            "The prior saved histories were not preserved.");
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive, reporter: reporter) == 0,
            "Repeated capture rewrote prior-session artifacts.");

        File.WriteAllText(addonSave, previous.Replace("previous session", "current session", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(addonSave, occurredAt.UtcDateTime.AddSeconds(-2));
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive, reporter: reporter) == 1
            && File.ReadAllText(currentAddon).Contains("current session", StringComparison.Ordinal)
            && File.ReadAllText(previousAddon).Contains("previous session", StringComparison.Ordinal),
            "A fresh save after the matched client started replaced or inherited the prior-session label.");
        Console.WriteLine("Passed: distinguished saved histories written before and after the matched ESO client start");
    }

    private static void CheckLongSessionSavedHistory(string root)
    {
        var profile = Path.Combine(root, "live");
        var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
        var saved = Directory.CreateDirectory(Path.Combine(profile, "SavedVariables")).FullName;
        var archive = Path.Combine(root, "archive");
        File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");
        var occurredAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var startedAt = occurredAt.AddHours(-8);
        var earlySave = startedAt.UtcDateTime.AddMinutes(10);
        var addonSave = Path.Combine(saved, "GeurtsWoodlandHUD.lua");
        const string history = "GeurtsWoodlandHUDVerboseLog =\n{\n    [\"message\"] = \"early session event\",\n}\n";
        File.WriteAllText(addonSave, history);
        File.SetLastWriteTimeUtc(addonSave, earlySave);
        var optionalSave = Path.Combine(saved, "LibDebugLogger.lua");
        File.WriteAllText(optionalSave, "early optional diagnostic");
        File.SetLastWriteTimeUtc(optionalSave, earlySave);
        var olderSave = Path.Combine(saved, "GeurtsESOBeastMinimap.lua");
        File.WriteAllText(olderSave, history.Replace("GeurtsWoodlandHUD", "GeurtsESOBeastMinimap", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(olderSave, startedAt.UtcDateTime.AddMinutes(-1));
        var reporter = new EsoReporterObservation(occurredAt, string.Empty, (42, startedAt.LocalDateTime.Ticks));

        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 0,
            "Old saves were captured before matching the crashed client.");
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive, reporter: reporter) == 3,
            "Early saves from the matched ESO client were lost during a long session.");
        var bundle = Directory.GetDirectories(archive).Single();
        Require(File.ReadAllText(Path.Combine(bundle, "GeurtsWoodlandHUD.verbose.log")).ReplaceLineEndings("\n") == history
            && File.ReadAllText(Path.Combine(bundle, "LibDebugLogger.lua")) == "early optional diagnostic"
            && !File.Exists(Path.Combine(bundle, "GeurtsESOBeastMinimap.verbose.log"))
            && !File.Exists(Path.Combine(bundle, "previous-session-GeurtsESOBeastMinimap.verbose.log")),
            "Long-session evidence included an unrelated save or omitted a matched save.");
        Console.WriteLine("Passed: retained early saves from the matching ESO process during a long session");
    }

    private static void CheckLateReporterFiles(string root)
    {
        var profile = Path.Combine(root, "live");
        var addOns = Directory.CreateDirectory(Path.Combine(profile, "AddOns")).FullName;
        var errors = Directory.CreateDirectory(Path.Combine(profile, "Errors")).FullName;
        var archive = Path.Combine(root, "archive");
        File.WriteAllText(Path.Combine(profile, "UserSettings.txt"), "fixture");
        var occurredAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var dump = Path.Combine(errors, Guid.NewGuid().ToString("D") + ".dmp");
        File.WriteAllText(dump, "partial snapshot");
        File.SetCreationTimeUtc(dump, occurredAt.UtcDateTime.AddSeconds(1));
        File.SetLastWriteTimeUtc(dump, occurredAt.UtcDateTime.AddSeconds(3));
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 1, "The first dump snapshot was lost.");

        File.WriteAllText(dump, "whole snapshot");
        File.SetLastWriteTimeUtc(dump, occurredAt.UtcDateTime.AddSeconds(30));
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 1, "The finished dump was missed.");
        var bundle = Directory.GetDirectories(archive).Single();
        Require(File.ReadAllText(Path.Combine(bundle, Path.GetFileName(dump))) == "whole snapshot",
            "The finished dump did not replace the earlier snapshot.");

        File.Delete(dump);
        var extra = Path.ChangeExtension(dump, ".extra");
        File.WriteAllText(extra, "late metadata");
        File.SetCreationTimeUtc(extra, occurredAt.UtcDateTime.AddSeconds(38));
        File.SetLastWriteTimeUtc(extra, occurredAt.UtcDateTime.AddSeconds(39));
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 1, "Metadata did not match the archived dump.");
        Require(File.ReadAllText(Path.Combine(bundle, Path.GetFileName(extra))) == "late metadata", "Late metadata was lost.");
        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 0, "Unchanged reporter files were recopied.");
        Console.WriteLine("Passed: retained the completed dump and metadata written after native dump cleanup");
    }

    private static void CheckNativeStartupCrash(string root)
    {
        var profile = Path.Combine(root, "Documents", "Elder Scrolls Online", "live");
        var errors = Directory.CreateDirectory(Path.Combine(profile, "Errors")).FullName;
        var archive = Path.Combine(root, "archive");
        var game = Path.Combine(root, "The Elder Scrolls Online", "game", "client", "eso64.exe");
        var occurredAt = new DateTimeOffset(2026, 12, 10, 20, 0, 12, TimeSpan.FromHours(8));
        var startedAt = occurredAt.AddSeconds(-13);
        var reportName = Guid.NewGuid().ToString("D") + ".extra";
        var source = Path.Combine(errors, reportName);
        File.WriteAllText(source, """
            [reporter]
            version = 0.01
            [extra]
            ProductName = eso
            Version = eso.live.12.1.7.3318083
            exe.buildnum = 3318083
            client.mode = teleload
            client.renderertype = D3D11
            client.timestamp = 2026-12-10T20:00:12.000+08:00 -frme 12-
            client.session_start_timestamp = 2026-12-10T19:59:59.000+08:00
            client.uptime = 13.2
            client.time_since_load = 2
            gfx.description = 32.0.16.3020
            char.account = private-account-fixture
            computer.name = private-device-fixture
            data.dir = C:/private-installation-fixture
            login.address = 192.0.2.10
            [other]
            client.mode = ignored-mode
            """);
        File.SetLastWriteTimeUtc(source, occurredAt.UtcDateTime);
        var documents = Path.Combine(root, "Documents");
        var addOns = EsoFolders.ResolveCrashAddOns(null, game, [documents]);
        Require(addOns == Path.Combine(profile, "AddOns"), "Crash discovery skipped a fresh profile containing only native error files.");
        Require(EsoFolders.DetectAddOns([documents]) is null, "The add-on updater treated a crash-only folder as a complete profile.");

        Require(CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 2, "The native report or its context summary was lost.");
        var bundle = Directory.GetDirectories(archive).Single();
        var json = File.ReadAllText(Path.Combine(bundle, "native-crash.json"));
        using var summary = JsonDocument.Parse(json);
        var report = summary.RootElement[0];
        var context = report.GetProperty("Context");
        Require(report.GetProperty("Source").GetString() == reportName && File.Exists(Path.Combine(bundle, reportName)) &&
            context.GetProperty("Mode").GetString() == "teleload" && context.GetProperty("Build").GetInt32() == 3318083 &&
            context.GetProperty("ClientTimestamp").GetDateTimeOffset() == occurredAt &&
            context.GetProperty("SessionStartedAt").GetDateTimeOffset() == startedAt &&
            context.GetProperty("UptimeSeconds").GetDouble() == 13.2d &&
            context.GetProperty("SecondsSinceLoad").GetDouble() == 2d,
            "Native crash context did not preserve the source, phase, build, and client timing.");
        Require(!json.Contains("private-", StringComparison.Ordinal) && !json.Contains("192.0.2.10", StringComparison.Ordinal) &&
            CrashEvidenceArchive.Capture(addOns, occurredAt, archive) == 0,
            "The native context included private raw fields or was rewritten on an unchanged retry.");
        Console.WriteLine("Passed: captured native ESO crash context before the game created UserSettings.txt");
    }

    private static void CheckEarlierNativeReportAttribution(string root)
    {
        var profile = Path.Combine(root, "live");
        var errors = Directory.CreateDirectory(Path.Combine(profile, "Errors")).FullName;
        var addOns = Path.Combine(profile, "AddOns");
        var occurredAt = new DateTimeOffset(2026, 12, 10, 19, 0, 0, TimeSpan.FromHours(8));
        var startedAt = occurredAt.AddMinutes(-1);
        var exit = new EsoProcessExit(42, startedAt, occurredAt, 1);
        var previousId = Guid.NewGuid().ToString("D");
        var currentId = Guid.NewGuid().ToString("D");
        var provisionalArchive = Path.Combine(root, "provisional");
        var attributedArchive = Path.Combine(root, "attributed");

        void WriteReport(string id, DateTimeOffset session, DateTimeOffset timestamp)
        {
            var metadata = Path.Combine(errors, id + ".extra");
            var dump = Path.Combine(errors, id + ".dmp");
            File.WriteAllText(metadata, FormattableString.Invariant($"""
                [extra]
                ProductName = eso
                client.mode = teleload
                client.session_start_timestamp = {session:O}
                client.timestamp = {timestamp:O}
                """));
            File.WriteAllText(dump, "dump fixture");
            File.SetLastWriteTimeUtc(metadata, occurredAt.UtcDateTime);
            File.SetLastWriteTimeUtc(dump, occurredAt.UtcDateTime);
        }

        WriteReport(previousId, startedAt.AddHours(-1), startedAt.AddMinutes(-1));
        CrashEvidenceArchive.Capture(addOns, occurredAt, provisionalArchive);
        var provisional = Directory.GetDirectories(provisionalArchive).Single();
        var summaryFile = Path.Combine(provisional, "native-crash.json");
        Require(File.Exists(summaryFile) && File.Exists(Path.Combine(provisional, previousId + ".dmp")),
            "Unassigned native evidence was discarded before the session identity was known.");

        CrashEvidenceArchive.Capture(addOns, occurredAt, provisionalArchive, exit);
        Require(File.Exists(Path.Combine(provisional, "previous-session-" + previousId + ".extra")) &&
            File.Exists(Path.Combine(provisional, "previous-session-" + previousId + ".dmp")) &&
            !File.Exists(Path.Combine(provisional, previousId + ".extra")) &&
            !File.Exists(Path.Combine(provisional, previousId + ".dmp")) && !File.Exists(summaryFile),
            "An older native report and its dump stayed attributed to the matched ESO process.");

        // The reported wall clock is UTC, even though the appended suffix claims Perth time.
        DateTimeOffset MislabeledUtc(DateTimeOffset time) => new(time.UtcDateTime.AddSeconds(1).Ticks, time.Offset);
        WriteReport(currentId, MislabeledUtc(startedAt), MislabeledUtc(occurredAt));
        var currentMetadata = Path.Combine(errors, currentId + ".extra");
        File.AppendAllText(currentMetadata, "\nclient.uptime = 60");
        File.SetLastWriteTimeUtc(currentMetadata, occurredAt.UtcDateTime);
        CrashEvidenceArchive.Capture(addOns, occurredAt, attributedArchive, exit);
        var attributed = Directory.GetDirectories(attributedArchive).Single();
        Require(File.Exists(Path.Combine(attributed, currentId + ".extra")) &&
            File.Exists(Path.Combine(attributed, currentId + ".dmp")) &&
            !File.Exists(Path.Combine(attributed, previousId + ".extra")) &&
            !File.Exists(Path.Combine(attributed, previousId + ".dmp")) &&
            !File.ReadAllText(Path.Combine(attributed, "native-crash.json")).Contains(previousId, StringComparison.Ordinal),
            "A fresh file write made an older native report look current, or a matching report was lost.");

        using var corrected = JsonDocument.Parse(File.ReadAllText(Path.Combine(attributed, "native-crash.json")));
        var context = corrected.RootElement[0].GetProperty("Context");
        Require(context.GetProperty("UsedUtcWallClock").GetBoolean()
            && context.GetProperty("SessionStartedAt").GetDateTimeOffset() == startedAt.AddSeconds(1)
            && context.GetProperty("ClientTimestamp").GetDateTimeOffset() == occurredAt.AddSeconds(1),
            "The archived report did not disclose and correct the corroborated UTC wall clock.");

        File.Delete(Path.Combine(errors, previousId + ".extra"));
        CrashEvidenceArchive.Capture(addOns, occurredAt, provisionalArchive, exit);
        Require(!File.Exists(Path.Combine(provisional, previousId + ".dmp")) &&
            File.Exists(Path.Combine(provisional, currentId + ".dmp")),
            "A reclassified dump was copied back into the matched session after its source metadata was removed.");
        Console.WriteLine("Passed: distinguished an earlier native report by its embedded crash timestamp");
    }

    private static void CheckNativeReportAfterZeroExit(string root)
    {
        var profile = Path.Combine(root, "live");
        var errors = Directory.CreateDirectory(Path.Combine(profile, "Errors")).FullName;
        var addOns = Path.Combine(profile, "AddOns");
        var archive = Path.Combine(root, "archive");
        var exitedAt = new DateTimeOffset(2026, 12, 10, 20, 30, 0, TimeSpan.FromHours(8));
        var startedAt = exitedAt.AddHours(-1);
        var exit = new EsoProcessExit(42, startedAt, exitedAt, 0);
        var laterLaunch = exitedAt.AddSeconds(3);
        Require(CrashEvidenceArchive.FindNativeReportExits(addOns, [exit], []).Length == 0,
            "A zero exit without native report evidence was recovered as a crash.");

        var unrelated = Guid.NewGuid();
        var report = Guid.NewGuid();
        void WriteReport(Guid id, DateTimeOffset session, DateTimeOffset time)
        {
            var metadata = Path.Combine(errors, id.ToString("D") + ".extra");
            File.WriteAllText(metadata, FormattableString.Invariant($"""
                [extra]
                ProductName = eso
                client.mode = teleload
                client.session_start_timestamp = {session:O}
                client.timestamp = {time:O}
                """));
            File.SetCreationTimeUtc(metadata, exitedAt.AddSeconds(30).UtcDateTime);
            File.SetLastWriteTimeUtc(metadata, exitedAt.AddSeconds(31).UtcDateTime);
        }
        WriteReport(unrelated, startedAt.AddHours(-2), startedAt.AddHours(-1));
        DateTimeOffset MislabeledUtc(DateTimeOffset time) => new(time.UtcDateTime.Ticks, time.Offset);
        WriteReport(report, MislabeledUtc(startedAt.AddSeconds(1)), MislabeledUtc(exitedAt.AddSeconds(-1)));
        var source = Path.Combine(errors, report.ToString("D") + ".extra");
        Require(CrashEvidenceArchive.FindNativeReportExits(addOns, [exit], []).Length == 0,
            "A mislabeled report without an uptime check was recovered.");
        File.AppendAllText(source, "\nclient.uptime = 30");
        File.SetLastWriteTimeUtc(source, exitedAt.AddSeconds(31).UtcDateTime);
        Require(CrashEvidenceArchive.FindNativeReportExits(addOns, [exit], []).Length == 0,
            "An inconsistent uptime was accepted as UTC wall-clock evidence.");
        WriteReport(report, MislabeledUtc(startedAt.AddSeconds(1)), MislabeledUtc(exitedAt.AddSeconds(-1)));
        File.AppendAllText(source, "\nclient.uptime = 3598");
        File.SetLastWriteTimeUtc(source, exitedAt.AddSeconds(31).UtcDateTime);
        Require(CrashEvidenceArchive.FindNativeReportExits(addOns, [exit], [startedAt]).Length == 0 &&
            CrashEvidenceArchive.FindNativeReportExits(addOns, [exit, exit with { ProcessId = 73 }], []).Length == 0 &&
            CrashEvidenceArchive.FindNativeReportExits(addOns, [exit with { ExitCode = 1 }], []).Length == 0,
            "A report was recovered for an ambiguous or already reported exit.");
        var match = CrashEvidenceArchive.FindNativeReportExits(addOns, [exit], [laterLaunch]).Single();
        Require(match.Id == report && match.Exit == exit, "The late native report did not match the observed ESO exit.");

        var fault = new EsoApplicationError(new EsoProcessIdentity(exit.ProcessId, startedAt), exitedAt.AddSeconds(4), "0xc0000005");
        var observedAt = exitedAt.AddSeconds(33);
        var queue = new EsoCrashEvidenceQueue();
        queue.Schedule(fault.OccurredAt, observedAt, windowsError: fault);
        queue.Schedule(exit.OccurredAt, observedAt, exit, nativeReportId: match.Id);
        var evidence = queue.GetPending(observedAt).Single();
        Require(evidence.Exit == exit && evidence.NativeReportId == report && evidence.WindowsError == fault,
            "Recovery created a separate bundle for a matching Windows fault or lost the native report identifier.");
        CrashEvidenceArchive.Capture(addOns, evidence.OccurredAt, archive, evidence.Exit,
            windowsError: evidence.WindowsError, nativeReportId: evidence.NativeReportId);
        var bundle = Directory.GetDirectories(archive).Single();
        Require(File.Exists(Path.Combine(bundle, report.ToString("D") + ".extra")) &&
            File.Exists(Path.Combine(bundle, "process-exit.json")) && File.Exists(Path.Combine(bundle, "native-crash.json")) &&
            !File.Exists(Path.Combine(bundle, unrelated.ToString("D") + ".extra")),
            "The explicit late native report was omitted or replaced by unrelated metadata.");
        Console.WriteLine("Passed: recovered an unambiguous late native report for a zero-code ESO exit");
    }

    private static void CheckHangAndExitRecords(string root)
    {
        var archive = Path.Combine(root, "archive");
        var occurredAt = DateTimeOffset.UtcNow.AddSeconds(-5);
        var startedAt = occurredAt.AddMinutes(-6);
        var reportId = Guid.NewGuid();
        var xml = $"""
            <Event><EventData>
                <Data Name="ProcessId">0x2a</Data>
                <Data Name="StartTime">0x{startedAt.UtcDateTime.ToFileTimeUtc():x}</Data>
                <Data Name="AppVersion">1.2.3.4</Data>
                <Data Name="HangType">Unknown</Data>
                <Data Name="TerminationTime">648</Data>
                <Data Name="ReportId">{reportId}</Data>
                <Data Name="ExeFileName">C:\private-installation-hang-fixture\ESO\eso64.exe</Data>
            </EventData></Event>
            """;
        var hang = EsoApplicationHang.Read(xml, occurredAt)
            ?? throw new InvalidOperationException("The Windows hang event was not decoded.");
        var invalidOptional = EsoApplicationHang.Read(xml.Replace(">648<", ">-1<", StringComparison.Ordinal)
            .Replace(reportId.ToString(), "invalid-report", StringComparison.Ordinal), occurredAt);
        Require(invalidOptional is { TerminationTime: null, ReportId: null },
            "Invalid optional hang metadata removed the event or was treated as valid.");
        var sample = new EsoProcessSample(occurredAt.AddSeconds(-3), 2_148_000_000, 3_219_000_000, 7284, 46050d);
        hang = hang with { RecentSamples = [sample] };
        var exit = new EsoProcessExit(42, startedAt, occurredAt, unchecked((int)0xC0000005), RecentSamples: [sample]);
        Require(CrashEvidenceArchive.Capture(null, occurredAt, archive, exit, hang) == 2,
            "Hang or exit metadata was lost when the game profile was absent.");
        var bundle = Directory.GetDirectories(archive).Single();
        using var observedExit = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundle, "process-exit.json")));
        var hangJson = File.ReadAllText(Path.Combine(bundle, "application-hang.json"));
        using var observedHang = JsonDocument.Parse(hangJson);
        Require(observedExit.RootElement.GetProperty("ExitCodeHex").GetString() == "0xC0000005"
            && observedHang.RootElement.GetProperty("ProcessId").GetInt32() == 42
            && observedHang.RootElement.GetProperty("StartedAt").GetDateTimeOffset() == startedAt,
            "Archived evidence lost the process identity or exception code.");
        Require(observedHang.RootElement.GetProperty("ApplicationVersion").GetString() == "1.2.3.4"
            && observedHang.RootElement.GetProperty("HangType").GetString() == "Unknown"
            && observedHang.RootElement.GetProperty("TerminationTime").GetUInt32() == 648
            && observedHang.RootElement.GetProperty("ReportId").GetGuid() == reportId
            && !hangJson.Contains("private-installation-hang-fixture", StringComparison.Ordinal),
            "Archived hang evidence lost Windows metadata or included the executable path.");
        var savedSample = observedExit.RootElement.GetProperty("RecentSamples")[0];
        Require(savedSample.GetProperty("SampledAt").GetDateTimeOffset() == sample.SampledAt
            && savedSample.GetProperty("WorkingSetBytes").GetInt64() == sample.WorkingSetBytes
            && savedSample.GetProperty("PrivateBytes").GetInt64() == sample.PrivateBytes
            && savedSample.GetProperty("HandleCount").GetInt32() == sample.HandleCount,
            "Archived evidence lost the pre-exit process counters.");
        var hangArchive = Path.Combine(root, "hang-without-exit");
        Require(CrashEvidenceArchive.Capture(null, occurredAt, hangArchive, hang: hang) == 1,
            "A hang without an exit record did not produce a local diagnostic.");
        var hangBundle = Directory.GetDirectories(hangArchive).Single();
        using var hangOnly = JsonDocument.Parse(File.ReadAllText(Path.Combine(hangBundle, "application-hang.json")));
        Require(hangOnly.RootElement.GetProperty("RecentSamples")[0].GetProperty("PrivateBytes").GetInt64() == sample.PrivateBytes,
            "The OS hang report lost the pre-hang process counters.");
        Console.WriteLine("Passed: retained Windows hang and exit records without a game profile");
    }

    private static void CheckWindowsLocalDump(string root)
    {
        var archive = Path.Combine(root, "evidence");
        var dumps = Directory.CreateDirectory(Path.Combine(root, "CrashDumps")).FullName;
        var occurred = new DateTimeOffset(2026, 12, 9, 13, 10, 12, TimeSpan.Zero).AddMilliseconds(110);
        var process = new EsoProcessIdentity(42, occurred.AddMinutes(-5));
        var fault = new EsoApplicationError(process, occurred, "0xC0000005");
        var source = Path.Combine(dumps, "eso64.exe.42.dmp");

        void WriteDump(int pid, DateTimeOffset started, uint code, DateTimeOffset captured, uint flags = 3)
        {
            using var writer = new BinaryWriter(File.Create(source));
            writer.Write(0x504D444Du);
            writer.Write(0xA793u);
            writer.Write(2u);
            writer.Write(32u);
            writer.Write(0u);
            writer.Write((uint)captured.ToUnixTimeSeconds());
            writer.Write(0ul);
            writer.Write(15u);
            writer.Write(24u);
            writer.Write(56u);
            writer.Write(6u);
            writer.Write(168u);
            writer.Write(80u);
            writer.Write(24u);
            writer.Write(flags);
            writer.Write((uint)pid);
            writer.Write((uint)started.ToUnixTimeSeconds());
            writer.Write(0ul);
            writer.Write(1ul); // Thread and alignment.
            writer.Write(code);
            writer.Write(new byte[156]);
        }

        int Capture() => CrashEvidenceArchive.Capture(null, occurred, archive, windowsError: fault, windowsDumpRoot: dumps);
        Require(Capture() == 1, "The Windows fault was lost while its minidump was pending.");
        var bundle = Directory.GetDirectories(archive).Single();
        var archived = Path.Combine(bundle, "windows-local.dmp");
        var capturedAt = occurred.AddSeconds(6);
        WriteDump(42, process.StartedAt.AddSeconds(-1), 0xC0000005u, capturedAt);
        Require(Capture() == 0 && !File.Exists(archived), "An earlier process with the same PID supplied a crash dump.");
        WriteDump(43, process.StartedAt, 0xC0000005u, capturedAt);
        Require(Capture() == 0 && !File.Exists(archived), "The watcher trusted a filename with the wrong embedded PID.");
        WriteDump(42, process.StartedAt, 0xC000001Du, capturedAt);
        Require(Capture() == 0 && !File.Exists(archived), "A dump from a different fault was archived.");
        WriteDump(42, process.StartedAt, 0xC0000005u, occurred.AddMinutes(-3));
        Require(Capture() == 0 && !File.Exists(archived), "An out-of-window dump was archived.");
        WriteDump(42, process.StartedAt, 0xC0000005u, capturedAt, flags: 1);
        Require(Capture() == 0 && !File.Exists(archived), "A dump without a recorded process start was archived.");
        WriteDump(42, process.StartedAt, 0xC0000005u, capturedAt);
        using (var truncated = File.OpenWrite(source)) truncated.SetLength(90);
        Require(Capture() == 0 && !File.Exists(archived), "A partially written dump was archived.");
        WriteDump(42, process.StartedAt, 0xC0000005u, capturedAt);
        var expected = File.ReadAllBytes(source);
        if (OperatingSystem.IsWindows())
        {
            using var stillWriting = File.Open(source, FileMode.Open, FileAccess.Write, FileShare.Read);
            Require(Capture() == 0 && !File.Exists(archived), "An open Windows dump writer was not allowed to finish.");
        }
        Require(Capture() == 1 && File.ReadAllBytes(archived).AsSpan().SequenceEqual(expected),
            "The matched Windows local dump was not retained with the correct crash.");
        File.Delete(source);
        Require(Capture() == 0 && File.ReadAllBytes(archived).AsSpan().SequenceEqual(expected),
            "A retry lost the preserved dump after Windows removed the source.");
        for (var index = 1; index <= 12; index++)
        {
            var time = occurred.AddMinutes(index);
            CrashEvidenceArchive.Capture(null, time, archive, hang: new EsoApplicationHang(100 + index, process.StartedAt, time));
        }
        Require(!Directory.Exists(bundle), "A Windows local dump prevented the crash archive retention limit.");
        Console.WriteLine("Passed: preserved matched Windows local dumps and rejected stale or incomplete dumps");
    }

    private static void CheckWindowsReport(string root)
    {
        var reportId = Guid.NewGuid();
        var occurredAt = DateTimeOffset.UtcNow.AddSeconds(-5);
        var archive = Path.Combine(root, "ReportArchive");
        var queue = Path.Combine(root, "ReportQueue");
        var unrelatedReport = Directory.CreateDirectory(Path.Combine(archive, "AppCrash_eso64.exe_unrelated")).FullName;
        var lockedReport = Directory.CreateDirectory(Path.Combine(archive, "AppCrash_eso64.exe_locked")).FullName;
        var matchedReport = Directory.CreateDirectory(Path.Combine(queue, "AppCrash_eso64.exe_matched")).FullName;
        string[] folders = [archive, queue];
        var fields = $"""
            ReportIdentifier={reportId}
            Sig[0].Value=eso64.exe
            Sig[1].Value=1.0.0.1
            Sig[2].Value=6aebcc71
            Sig[3].Value=StackHash_2264
            Sig[4].Value=0.0.0.0
            Sig[6].Value=c0000005
            Sig[7].Value=PCH_96_FROM_unknown
            LoadedModule[0]=C:/fixture-private-directory/gameoverlayrenderer64.dll
            LoadedModule[1]=C:/fixture-private-directory/dxgi.dll
            LoadedModule[2]=C:/fixture-private-directory/other.dll
            """;
        File.WriteAllText(Path.Combine(unrelatedReport, "Report.wer"),
            $"IntegratorReportIdentifier={Guid.NewGuid()}\n" + fields);
        Require(EsoWindowsCrashReport.Find(folders, reportId, occurredAt) is null, "An unrelated Windows report was accepted.");
        var locked = Path.Combine(lockedReport, "Report.wer");
        File.WriteAllText(locked, $"IntegratorReportIdentifier={reportId}\n" + fields);
        File.WriteAllText(Path.Combine(matchedReport, "Report.wer"), $"IntegratorReportIdentifier={reportId}\n" + fields);
        Directory.SetLastWriteTimeUtc(matchedReport, occurredAt.UtcDateTime.AddHours(2));
        EsoWindowsCrashReport? report;
        using (File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            report = EsoWindowsCrashReport.Find(folders, reportId, occurredAt);
        Require(report is not null && report.FaultModule == "StackHash_2264" && report.ExceptionCode == "c0000005"
            && report.GraphicsModules.SequenceEqual(new[] { "dxgi.dll", "gameoverlayrenderer64.dll" }),
            "The matching Windows crash report did not preserve the allowlisted diagnostic fields.");
        Require(!JsonSerializer.Serialize(report).Contains("fixture-private-directory", StringComparison.Ordinal),
            "The crash archive exposed a user directory.");
        File.WriteAllText(locked, $"IntegratorReportIdentifier={reportId}\n" +
            fields.Replace("StackHash_2264", "StackHash_Archive", StringComparison.Ordinal));
        Require(EsoWindowsCrashReport.Find(folders, reportId, occurredAt)?.FaultModule == "StackHash_Archive",
            "The finalized Windows report was ignored when both stores contained the matching ID.");
        Console.WriteLine("Passed: matched queued or finalized Windows reports, even with delayed timestamps and locked files");
    }

    private static void CheckLauncherExit(string root)
    {
        var launcher = Directory.CreateDirectory(Path.Combine(root, "Launcher")).FullName;
        var game = Path.Combine(root, "private-installation-name", "game", "client", "eso64.exe");
        var occurredAt = new DateTimeOffset(DateTime.Today.AddSeconds(3));
        var exit = new EsoProcessExit(42, occurredAt.AddHours(-2), occurredAt, 1, game);
        var launcherTime = occurredAt.AddSeconds(-5);
        var previousDay = launcherTime.LocalDateTime.ToString("MM.dd.yyyy", CultureInfo.InvariantCulture);
        var log = Path.Combine(launcher, $"host.developer.{previousDay}.log");
        var today = occurredAt.LocalDateTime.ToString("MM.dd.yyyy", CultureInfo.InvariantCulture);
        var currentLog = Path.Combine(launcher, $"host.developer.{today}.log");
        File.WriteAllText(currentLog, Line(occurredAt, 1, 10, "eso64.exe"));
        File.WriteAllText(log, Line(launcherTime, 1, 7199.5, "eso64.exe")
            + Line(launcherTime.AddSeconds(1), 2, 7199.5, "eso64.exe")
            + Line(launcherTime.AddSeconds(1), 1, 7199.5, "unrelated.exe"));
        File.AppendAllText(log, new string('x', 4 * 1024 * 1024 + 1024) + Environment.NewLine);
        File.SetLastWriteTimeUtc(log, launcherTime.UtcDateTime.AddMinutes(2));

        var archive = Path.Combine(root, "archive");
        Require(CrashEvidenceArchive.Capture(null, occurredAt, archive, exit) == 2,
            "The matching launcher exit across midnight and beyond the live log tail was not archived.");
        var bundle = Directory.GetDirectories(archive).Single();
        var metadata = File.ReadAllText(Path.Combine(bundle, "launcher-exit.json"));
        using var parsed = JsonDocument.Parse(metadata);
        Require(parsed.RootElement.GetProperty("RuntimeSeconds").GetDouble() == 7199.5,
            "The launcher record came from the wrong game session.");
        Require(!metadata.Contains("private-installation-name", StringComparison.Ordinal)
            && !File.ReadAllText(Path.Combine(bundle, "process-exit.json")).Contains("private-installation-name", StringComparison.Ordinal),
            "An installation path entered the diagnostic archive.");
        Require(CrashEvidenceArchive.Capture(null, occurredAt, archive, exit) == 0, "The launcher record was duplicated.");
        var boundary = occurredAt.AddHours(6);
        var record = Line(boundary, 1, 10, "eso64.exe");
        var padding = new string('x', 4 * 1024 * 1024 - System.Text.Encoding.UTF8.GetByteCount(record));
        File.WriteAllText(currentLog, "Earlier record" + Environment.NewLine + record + padding);
        File.SetLastWriteTimeUtc(currentLog, boundary.UtcDateTime);
        var boundaryExit = new EsoProcessExit(42, boundary.AddSeconds(-10), boundary, 1, game);
        Require(EsoLauncherExit.Find(boundaryExit)?.Timestamp == boundary,
            "The first full record at the launcher tail boundary was skipped.");
        Console.WriteLine("Passed: matched older launcher exits across midnight and kept install paths out of archived data");

        static string Line(DateTimeOffset time, int code, double runtime, string executable) =>
            time.LocalDateTime.ToString("MM/dd/yyyy HH:mm:ss", CultureInfo.InvariantCulture)
            + " CONSOLE - [ANALYTICS] trackEvent "
            + JsonSerializer.Serialize(new { @event = "ProcessComplete", application = executable,
                exitCode = code, timeRunning = runtime, successful = true }) + Environment.NewLine;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
