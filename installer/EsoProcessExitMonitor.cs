using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Serialization;

namespace GeurtsESOBeastUI;

internal readonly record struct EsoProcessIdentity(int ProcessId, DateTimeOffset StartedAt)
{
    internal static EsoProcessIdentity? FromWindowsEvent(string? processId, string? processStart, DateTimeOffset occurredAt)
    {
        if (!TryReadHex(processId, out var pid) || pid is <= 0 or > int.MaxValue
            || !TryReadHex(processStart, out var start) || start <= 0)
            return null;
        try
        {
            var startedAt = new DateTimeOffset(DateTime.FromFileTimeUtc(start));
            return startedAt <= occurredAt ? new EsoProcessIdentity((int)pid, startedAt) : null;
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static bool TryReadHex(string? value, out long parsed)
    {
        if (value?.StartsWith("0x", StringComparison.OrdinalIgnoreCase) == true) value = value[2..];
        return long.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out parsed);
    }
}

internal readonly record struct EsoProcessExit(int ProcessId, DateTimeOffset StartedAt, DateTimeOffset OccurredAt,
    int ExitCode, [property: JsonIgnore] string? GamePath = null,
    IReadOnlyList<EsoProcessSample>? RecentSamples = null, bool UsedObservedExitTime = false);

internal readonly record struct EsoProcessSample(DateTimeOffset SampledAt, long WorkingSetBytes,
    long PrivateBytes, int HandleCount, double TotalCpuMilliseconds);

internal readonly record struct EsoRecentClient(DateTimeOffset LastSeen, string? GamePath,
    EsoLiveLoadingCheckpoint? LoadingCheckpoint = null);

internal readonly record struct EsoReporterObservation(DateTimeOffset OccurredAt, string GamePath,
    (int Id, long Started)? Client, bool HasRecentClient = false)
{
    private static readonly TimeSpan DetectionWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MatchWindow = TimeSpan.FromSeconds(15);
    internal DateTimeOffset? ClientStartedAt =>
        Client is { } process ? new DateTimeOffset(new DateTime(process.Started, DateTimeKind.Local)) : null;

    internal static bool IsWithinDetectionWindow(DateTimeOffset timestamp, DateTimeOffset now) =>
        timestamp <= now && !OutsideDetectionWindow(timestamp, now);

    internal static bool OutsideDetectionWindow(DateTimeOffset startedAt, DateTimeOffset now) =>
        now - startedAt >= DetectionWindow;

    internal static EsoReporterObservation Create(DateTimeOffset occurredAt, DateTimeOffset observedAt, string gamePath,
        IReadOnlyDictionary<(int Id, long Started), EsoRecentClient> recentGames)
    {
        var recent = recentGames.Where(game => game.Key.Started <= occurredAt.LocalDateTime.Ticks
            && IsWithinDetectionWindow(game.Value.LastSeen, observedAt)
            && string.Equals(game.Value.GamePath, gamePath, StringComparison.OrdinalIgnoreCase)).ToArray();
        var candidates = recent.Where(game => game.Value.LastSeen >= occurredAt - MatchWindow)
            .Select(game => game.Key).Take(2).ToArray();
        return new EsoReporterObservation(occurredAt, gamePath, candidates.Length == 1 ? candidates[0] : null,
            HasRecentClient: recent.Length != 0);
    }

    internal bool Matches(EsoProcessExit exit) =>
        Client == (exit.ProcessId, exit.StartedAt.LocalDateTime.Ticks)
        // ESO can keep the client open while its reporter is on screen.
        && exit.OccurredAt >= OccurredAt - MatchWindow && exit.OccurredAt <= OccurredAt + DetectionWindow
        && string.Equals(GamePath, exit.GamePath, StringComparison.OrdinalIgnoreCase);
}

internal sealed class EsoProcessExitMonitor : IDisposable
{
    internal static readonly TimeSpan ProcessHistoryRetention = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SampleWindow = TimeSpan.FromMinutes(2);

    private sealed class Client(Process process, string? gamePath)
    {
        private const int SampleLimit = 24;
        private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(5);
        private readonly Queue<EsoProcessSample> samples = new(SampleLimit);
        private long? lastSample;

        internal Process Process { get; } = process;
        internal string? GamePath { get; private set; } = gamePath;

        internal void Sample()
        {
            var timestamp = Stopwatch.GetTimestamp();
            if (lastSample is { } previous && Stopwatch.GetElapsedTime(previous, timestamp) < SampleInterval) return;
            lastSample = timestamp;
            try
            {
                Process.Refresh();
                GamePath ??= ReadGamePath(Process);
                var sample = new EsoProcessSample(DateTimeOffset.UtcNow, Process.WorkingSet64, Process.PrivateMemorySize64,
                    Process.HandleCount, Process.TotalProcessorTime.TotalMilliseconds);
                if (samples.Count == SampleLimit) samples.Dequeue();
                samples.Enqueue(sample);
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
        }

        internal EsoProcessSample[] SamplesBefore(DateTimeOffset eventAt) =>
            WithinSampleWindow(samples, eventAt);
    }

    private readonly Dictionary<(int Id, long Started), Client> tracked = [];
    private readonly Dictionary<(int Id, long Started), EsoProcessExit> exited = [];

    internal IEnumerable<EsoProcessExit> Observe(
        IReadOnlySet<(int Id, long Started)> running)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var key in exited.Where(entry => now - entry.Value.OccurredAt > ProcessHistoryRetention)
            .Select(entry => entry.Key).ToArray())
            exited.Remove(key);
        foreach (var key in running)
        {
            if (tracked.ContainsKey(key)) continue;

            Process? process = null;
            try
            {
                process = Process.GetProcessById(key.Id);
                // Keep a handle open so Windows retains the exit status after the game closes.
                _ = process.SafeHandle;
                if (process.StartTime.Ticks != key.Started) continue;
                tracked.Add(key, new Client(process, ReadGamePath(process)));
                process = null;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { }
            finally { process?.Dispose(); }
        }

        foreach (var (key, client) in tracked.ToArray())
        {
            var process = client.Process;
            EsoProcessExit? observed = null;
            try
            {
                if (!process.HasExited)
                {
                    client.Sample();
                    continue;
                }
                var exitCode = process.ExitCode;
                var startedAt = new DateTimeOffset(new DateTime(key.Started, DateTimeKind.Local));
                var (exitAt, usedObservedTime) = ResolveExitTime(startedAt, ReadExitTime(process), DateTimeOffset.UtcNow);
                var recentSamples = client.SamplesBefore(exitAt);
                var stopped = new EsoProcessExit(key.Id, startedAt, exitAt, exitCode, client.GamePath, recentSamples,
                    UsedObservedExitTime: usedObservedTime);
                exited[key] = stopped;
                observed = stopped;
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }

            tracked.Remove(key);
            process.Dispose();
            if (observed is { } exit) yield return exit;
        }
    }

    private static DateTimeOffset? ReadExitTime(Process process)
    {
        try { return new DateTimeOffset(process.ExitTime); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception) { return null; }
    }

    internal static (DateTimeOffset Timestamp, bool UsedObservation) ResolveExitTime(
        DateTimeOffset startedAt, DateTimeOffset? reportedAt, DateTimeOffset observedAt) =>
        reportedAt is { } timestamp && timestamp >= startedAt && timestamp <= observedAt
            ? (timestamp, false)
            : (observedAt, true);

    internal string? GetGamePath((int Id, long Started) process)
    {
        if (tracked.TryGetValue(process, out var client)) return client.GamePath;
        return exited.TryGetValue(process, out var exit) ? exit.GamePath : null;
    }

    internal EsoProcessExit[] RecentExits(DateTimeOffset now) =>
        exited.Values.Where(exit => EsoReporterObservation.IsWithinDetectionWindow(exit.OccurredAt, now)).ToArray();

    internal EsoProcessExit? FindCorroboratedZeroExit(EsoApplicationError? fault, EsoReporterObservation? reporter)
    {
        if (fault is not null && exited.TryGetValue((fault.Process.ProcessId, fault.Process.StartedAt.LocalDateTime.Ticks), out var faultExit)
            && faultExit.ExitCode == 0 && fault.Matches(faultExit))
            return faultExit;
        if (reporter is { Client: { } client } observation && exited.TryGetValue(client, out var reporterExit)
            && reporterExit.ExitCode == 0 && observation.Matches(reporterExit))
            return reporterExit;
        return null;
    }

    internal EsoProcessSample[] SamplesBefore(EsoProcessIdentity identity, DateTimeOffset eventAt)
    {
        var key = (identity.ProcessId, identity.StartedAt.LocalDateTime.Ticks);
        if (tracked.TryGetValue(key, out var client)) return client.SamplesBefore(eventAt);
        if (!exited.TryGetValue(key, out var stopped)) return [];
        // Windows can publish a fault after the process has already exited.
        var sampleCutoff = eventAt < stopped.OccurredAt ? eventAt : stopped.OccurredAt;
        return WithinSampleWindow(stopped.RecentSamples ?? [], sampleCutoff);
    }

    internal EsoApplicationError? WithFaultSamples(EsoApplicationError? fault) =>
        fault is null ? null : fault with { RecentSamples = SamplesBefore(fault.Process, fault.OccurredAt) };

    private static EsoProcessSample[] WithinSampleWindow(IEnumerable<EsoProcessSample> samples, DateTimeOffset eventAt) =>
        samples.Where(sample => sample.SampledAt <= eventAt && eventAt - sample.SampledAt <= SampleWindow).ToArray();

    internal void Clear()
    {
        foreach (var client in tracked.Values) client.Process.Dispose();
        tracked.Clear();
        exited.Clear();
    }

    private static string? ReadGamePath(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception) { return null; }
    }

    public void Dispose() => Clear();
}
