namespace GeurtsESOBeastUI;

internal sealed record EsoCrashEvidence(DateTimeOffset OccurredAt, DateTimeOffset RetryUntil, EsoProcessExit? Exit,
    EsoApplicationHang? Hang, Guid? WindowsReportId, EsoReporterObservation? Reporter,
    EsoApplicationError? WindowsError, Guid? NativeReportId = null)
{
    internal DateTimeOffset MatchUntil => (Exit is null) != (WindowsError is null)
        ? RetryUntil + EsoApplicationError.ExitMatchWindow
        : RetryUntil;

    internal EsoProcessIdentity? Process =>
        Exit is { } exit ? new EsoProcessIdentity(exit.ProcessId, exit.StartedAt)
        : WindowsError is { } error ? error.Process
        : Hang is { } hang ? new EsoProcessIdentity(hang.ProcessId, hang.StartedAt)
        : Reporter is { Client: { } client, ClientStartedAt: { } started } ? new EsoProcessIdentity(client.Id, started)
        : null;

    internal DateTimeOffset? GetLogCutoff(IEnumerable<(int Id, long Started)> observedClients)
    {
        if (Process is not { } process) return null;
        var started = process.StartedAt.LocalDateTime.Ticks;
        // The next client can overwrite the shared logs before a delayed crash or hang is reported.
        var successor = observedClients.Where(client => client.Started > started).Select(client => (long?)client.Started).Min();
        return successor is { } ticks
            ? new DateTimeOffset(new DateTime(ticks, DateTimeKind.Local)).AddTicks(-1)
            : null;
    }
}

internal sealed class EsoCrashEvidenceQueue
{
    private static readonly TimeSpan NearbyWindow = TimeSpan.FromSeconds(3);
    private readonly Dictionary<DateTimeOffset, EsoCrashEvidence> pending = [];

    internal void Schedule(DateTimeOffset occurredAt, DateTimeOffset observedAt, EsoProcessExit? exit = null,
        EsoApplicationHang? hang = null, Guid? windowsReportId = null,
        EsoReporterObservation? reporterObservation = null, EsoApplicationError? windowsError = null, Guid? nativeReportId = null)
    {
        var incoming = new EsoCrashEvidence(occurredAt, observedAt + CrashEvidenceArchive.RetryWindow, exit, hang,
            windowsReportId, reporterObservation, windowsError, nativeReportId);
        var matching = pending.Values.Where(existing => existing.MatchUntil > observedAt
                && (existing.RetryUntil > observedAt || MatchesWindowsError(existing, incoming))
                && CanCombine(existing, incoming))
            .OrderBy(existing => (existing.OccurredAt - occurredAt).Duration()).ToArray();
        var existing = matching.FirstOrDefault(item => MatchesWindowsError(item, incoming))
            ?? matching.FirstOrDefault(item => MatchesReporter(item, incoming));
        if (existing is null)
        {
            var nearby = matching.Where(item => (item.OccurredAt - occurredAt).Duration() <= NearbyWindow).ToArray();
            var eligible = nearby.Where(item => (exit is null || item.Reporter is null)
                && (reporterObservation is null || item.Exit is null));
            existing = eligible.FirstOrDefault(item => incoming.Process is { } process && item.Process == process);
            if (existing is null && nearby.Length == 1) existing = eligible.SingleOrDefault();
        }

        var bundleTime = existing?.OccurredAt ?? occurredAt;
        // Bundle directory names have millisecond precision.
        while (existing is null && pending.Keys.Any(time =>
            time.ToUnixTimeMilliseconds() == bundleTime.ToUnixTimeMilliseconds()))
            bundleTime = bundleTime.AddMilliseconds(1);
        pending[bundleTime] = new EsoCrashEvidence(bundleTime, incoming.RetryUntil, exit ?? existing?.Exit,
            hang ?? existing?.Hang, windowsReportId ?? existing?.WindowsReportId,
            reporterObservation ?? existing?.Reporter, windowsError ?? existing?.WindowsError, nativeReportId ?? existing?.NativeReportId);
    }

    private static bool CanCombine(EsoCrashEvidence existing, EsoCrashEvidence incoming) =>
        (existing.Process == incoming.Process
            || (existing.Process is null && existing.Reporter is null)
            || (incoming.Process is null && incoming.Reporter is null))
        && (incoming.Exit is null || existing.Exit is null)
        && (incoming.Hang is null || existing.Hang is null)
        && (incoming.WindowsReportId is null || existing.WindowsReportId is null || existing.WindowsReportId == incoming.WindowsReportId)
        && (incoming.Reporter is null || existing.Reporter is null)
        && (incoming.WindowsError is null || existing.WindowsError is null || existing.WindowsError == incoming.WindowsError)
        && (incoming.Exit is not { } exit || existing.WindowsError?.Matches(exit) != false)
        && (existing.Exit is not { } previousExit || incoming.WindowsError?.Matches(previousExit) != false);

    private static bool MatchesWindowsError(EsoCrashEvidence existing, EsoCrashEvidence incoming) =>
        (incoming.Exit is { } exit && existing.WindowsError?.Matches(exit) == true)
        || (existing.Exit is { } previousExit && incoming.WindowsError?.Matches(previousExit) == true);

    private static bool MatchesReporter(EsoCrashEvidence existing, EsoCrashEvidence incoming) =>
        (incoming.Exit is { } exit && existing.Reporter?.Matches(exit) == true)
        || (existing.Exit is { } previousExit && incoming.Reporter?.Matches(previousExit) == true);

    internal EsoCrashEvidence[] GetPending(DateTimeOffset now)
    {
        foreach (var item in pending.Values.Where(item => item.MatchUntil <= now).ToArray())
            pending.Remove(item.OccurredAt);
        return pending.Values.Where(item => item.RetryUntil > now).ToArray();
    }

    internal void Clear() => pending.Clear();
}
