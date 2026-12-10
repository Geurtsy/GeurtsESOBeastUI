namespace GeurtsESOBeastUI;

internal sealed class EsoCrashSummaryQueue(Action<string> log)
{
    private static readonly TimeSpan ReporterGrace = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FaultMatchWindow = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan FaultRetention = TimeSpan.FromMinutes(5);
    private readonly Queue<CrashSummary> pendingWindows = new();
    private readonly Queue<(CrashSummary Summary, EsoReporterObservation Observation, DateTimeOffset ReadyAt)> pendingReporters = new();
    private readonly List<EsoApplicationError> recentFaults = [];

    internal void AddWindows(CrashSummary summary)
    {
        pendingWindows.Enqueue(summary);
        if (summary.WindowsError is { } fault) recentFaults.Add(fault);
    }

    internal void AddReporter(CrashSummary summary, EsoReporterObservation observation, DateTimeOffset observedAt) =>
        pendingReporters.Enqueue((summary, observation, observedAt + ReporterGrace));

    internal void Flush(DateTimeOffset now, Func<CrashSummary, bool> tryQueue)
    {
        recentFaults.RemoveAll(fault => now - fault.OccurredAt > FaultRetention);
        while (pendingWindows.TryPeek(out var summary) && tryQueue(summary))
            pendingWindows.Dequeue();

        var reporterCount = pendingReporters.Count;
        for (var index = 0; index < reporterCount; index++)
        {
            var pending = pendingReporters.Dequeue();
            if (pending.ReadyAt > now)
            {
                pendingReporters.Enqueue(pending);
                continue;
            }
            var observation = pending.Observation;
            if (observation.Client is { } client && recentFaults.Any(fault =>
                client == (fault.Process.ProcessId, fault.Process.StartedAt.LocalDateTime.Ticks)
                && (fault.OccurredAt - observation.OccurredAt).Duration() <= FaultMatchWindow))
            {
                log("Matched an ESO native reporter to a Windows fault for the same client.");
            }
            else if (!tryQueue(pending.Summary))
            {
                pendingReporters.Enqueue(pending);
            }
        }
    }

    internal void Clear()
    {
        pendingWindows.Clear();
        pendingReporters.Clear();
        recentFaults.Clear();
    }
}
