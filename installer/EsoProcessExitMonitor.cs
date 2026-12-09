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
    int ExitCode, [property: JsonIgnore] string? GamePath = null);

internal readonly record struct EsoReporterObservation(DateTimeOffset OccurredAt, string GamePath,
    (int Id, long Started)? Client)
{
    private static readonly TimeSpan MatchWindow = TimeSpan.FromSeconds(15);
    internal DateTimeOffset? ClientStartedAt =>
        Client is { } process ? new DateTimeOffset(new DateTime(process.Started, DateTimeKind.Local)) : null;

    internal static EsoReporterObservation Create(DateTimeOffset occurredAt, string gamePath,
        IReadOnlyDictionary<(int Id, long Started), DateTimeOffset> recentGames)
    {
        var candidates = recentGames.Where(game => game.Key.Started <= occurredAt.LocalDateTime.Ticks
            && game.Value >= occurredAt - MatchWindow).Select(game => game.Key).Take(2).ToArray();
        return new EsoReporterObservation(occurredAt, gamePath, candidates.Length == 1 ? candidates[0] : null);
    }

    internal bool Matches(EsoProcessExit exit) =>
        Client == (exit.ProcessId, exit.StartedAt.LocalDateTime.Ticks)
        && (exit.OccurredAt - OccurredAt).Duration() <= MatchWindow
        && string.Equals(GamePath, exit.GamePath, StringComparison.OrdinalIgnoreCase);
}

internal sealed class EsoProcessExitMonitor : IDisposable
{
    private readonly Dictionary<(int Id, long Started), (Process Process, string? GamePath)> tracked = [];

    internal IEnumerable<EsoProcessExit> Observe(
        IReadOnlySet<(int Id, long Started)> running)
    {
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
                tracked.Add(key, (process, ReadGamePath(process)));
                process = null;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { }
            finally { process?.Dispose(); }
        }

        foreach (var (key, (process, gamePath)) in tracked.ToArray())
        {
            EsoProcessExit? failure = null;
            try
            {
                if (!process.HasExited) continue;
                var exitCode = process.ExitCode;
                if (exitCode != 0)
                    failure = new EsoProcessExit(key.Id, new DateTimeOffset(process.StartTime),
                        new DateTimeOffset(process.ExitTime), exitCode, gamePath);
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }

            tracked.Remove(key);
            process.Dispose();
            if (failure is { } exit) yield return exit;
        }
    }

    internal void Clear()
    {
        foreach (var (process, _) in tracked.Values) process.Dispose();
        tracked.Clear();
    }

    private static string? ReadGamePath(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception) { return null; }
    }

    public void Dispose() => Clear();
}
