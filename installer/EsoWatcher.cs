using System.ComponentModel;
using System.Diagnostics;

namespace GeurtsESOBeastUI;

internal static class EsoWatcher
{
    internal static void Run()
    {
        using var watcherLock = new Mutex(false, @"Local\GeurtsESOBeastUI.UpdateWatcher");
        bool ownsLock;
        try
        {
            ownsLock = watcherLock.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            ownsLock = true;
        }
        if (!ownsLock) return;
        try
        {
            RunAsync().GetAwaiter().GetResult();
        }
        finally
        {
            watcherLock.ReleaseMutex();
        }
    }

    private static async Task RunAsync()
    {
        using var self = Process.GetCurrentProcess();
        using var releases = new GitHubReleases();
        using var interval = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var installer = new AddonInstaller(releases);
        var seen = new HashSet<(int Id, long Started)>();
        do
        {
            var settings = UpdaterSettings.Load();
            if (!settings.AutoUpdate) return;
            var running = FindGameProcesses(self.SessionId);
            var started = running.Except(seen).Any();
            seen = running;
            if (!started) continue;

            UpdaterSettings.Log("ESO launched. Checking GitHub for an add-on update.");
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    var current = UpdaterSettings.Load();
                    if (!current.AutoUpdate) return;
                    var addOnsPath = current.ResolveAddOnsPath()
                        ?? throw new IOException("The ESO AddOns folder was not found. Open ESO once or choose the folder in the installer.");
                    var result = await installer.UpdateAsync(addOnsPath, null, CancellationToken.None);
                    UpdaterSettings.Log(result.InstallMessage is { } message
                        ? $"Automatic ESO update. {message} Reload ESO's UI if already in game."
                        : $"Add-on v{result.Installed} and its settings library are current.");
                    break;
                }
                catch (Exception error) when (error is HttpRequestException or IOException or TaskCanceledException)
                {
                    UpdaterSettings.Log($"ESO launch update attempt {attempt} failed. {error.Message}");
                    if (attempt < 3) await Task.Delay(TimeSpan.FromSeconds(8 * attempt));
                }
                catch (Exception error)
                {
                    UpdaterSettings.Log($"ESO launch update failed. {error.Message}");
                    break;
                }
            }
        }
        while (await interval.WaitForNextTickAsync());
    }

    private static HashSet<(int Id, long Started)> FindGameProcesses(int session)
    {
        var result = new HashSet<(int, long)>();
        foreach (var name in new[] { "eso64", "eso" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.SessionId == session)
                            result.Add((process.Id, process.StartTime.Ticks));
                    }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                }
            }
        }
        return result;
    }
}
