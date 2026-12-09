using System.ComponentModel;
using System.Diagnostics;

namespace GeurtsESOBeastUI;

internal readonly record struct EsoProcessExit(int ProcessId, DateTimeOffset StartedAt, DateTimeOffset OccurredAt, int ExitCode);

internal sealed class EsoProcessExitMonitor : IDisposable
{
    private readonly Dictionary<(int Id, long Started), Process> tracked = [];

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
                tracked.Add(key, process);
                process = null;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { }
            finally { process?.Dispose(); }
        }

        foreach (var (key, process) in tracked.ToArray())
        {
            EsoProcessExit? failure = null;
            try
            {
                if (!process.HasExited) continue;
                var exitCode = process.ExitCode;
                if (exitCode != 0)
                    failure = new EsoProcessExit(key.Id, new DateTimeOffset(process.StartTime), new DateTimeOffset(process.ExitTime), exitCode);
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }

            tracked.Remove(key);
            process.Dispose();
            if (failure is { } exit) yield return exit;
        }
    }

    internal void Clear()
    {
        foreach (var process in tracked.Values) process.Dispose();
        tracked.Clear();
    }

    public void Dispose() => Clear();
}
