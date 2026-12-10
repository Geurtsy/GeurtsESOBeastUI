using System.ComponentModel;
using System.Diagnostics;

namespace GeurtsESOBeastUI;

internal static class EsoWatcher
{
    internal static async Task RunAsync(bool updateAddonsOnStart, bool checkAlreadyRunning, Func<bool> canUpgradeInstaller,
        CancellationToken cancellationToken)
    {
        using var self = Process.GetCurrentProcess();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var crashReporting = EsoCrashReporter.RunAsync(self.SessionId, stopping.Token);
        try { await RunUpdatesAsync(self.SessionId, updateAddonsOnStart, checkAlreadyRunning, canUpgradeInstaller, stopping.Token); }
        finally
        {
            await stopping.CancelAsync();
            await crashReporting;
        }
    }

    private static async Task RunUpdatesAsync(int session, bool updateAddonsOnStart, bool checkAlreadyRunning,
        Func<bool> canUpgradeInstaller, CancellationToken cancellationToken)
    {
        using var releases = new GitHubReleases();
        using var interval = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var installer = new AddonInstaller(releases);
        var selfUpdater = new SelfUpdater(releases);
        var seen = FindGameProcesses(session);
        var firstCheck = true;
        var retryWhenGameCloses = false;
        var settingsUnavailable = false;
        do
        {
            if (!UpdaterSettings.IsRegisteredWatcher()) return;
            var preferences = UpdaterSettings.LoadForWatcher("ESO add-on updates", ref settingsUnavailable);
            if (preferences is null) continue;
            if (!preferences.AutoUpdate)
            {
                firstCheck = true;
                continue;
            }
            var running = FindGameProcesses(session);
            var started = running.Except(seen).Any();
            var checkingExistingGame = checkAlreadyRunning && running.Count != 0;
            checkAlreadyRunning = false;
            seen = running;
            var updateAddon = started || checkingExistingGame || updateAddonsOnStart || (retryWhenGameCloses && running.Count == 0);
            var checkInstaller = canUpgradeInstaller();
            if (!updateAddon && (!firstCheck || !checkInstaller)) continue;
            if (checkInstaller) firstCheck = false;
            if (updateAddon) retryWhenGameCloses = false;

            UpdaterSettings.Log(started ? "ESO launched. Checking GitHub for updates."
                : checkingExistingGame ? "ESO was already running. Checking GitHub for updates."
                : updateAddonsOnStart ? "Continuing the add-on update after the installer upgrade."
                : updateAddon ? "ESO closed. Retrying the add-on update."
                : "Automatic updater started. Checking GitHub for an installer update.");
            updateAddonsOnStart = false;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    if (!UpdaterSettings.IsRegisteredWatcher()) return;
                    if (!UpdaterSettings.Load().AutoUpdate) break;
                    var release = await releases.GetLatestAsync(cancellationToken);
                    var replacement = checkInstaller ? await selfUpdater.StageUpdateAsync(release, cancellationToken) : null;
                    if (replacement is not null && !canUpgradeInstaller()) firstCheck = true;
                    else if (replacement is not null)
                    {
                        var arguments = updateAddon ? new[] { "--watch", "--update-addons" } : ["--watch"];
                        if (!UpdaterSettings.ActivateUpgrade(replacement, cancellationToken, requireAutoUpdate: true, arguments)) break;
                        UpdaterSettings.Log($"Automatic installer update. Switched to v{SelfUpdater.ReadVersion(replacement)}.");
                        return;
                    }
                    if (!updateAddon) break;
                    var current = UpdaterSettings.Load();
                    if (!UpdaterSettings.IsRegisteredWatcher()) return;
                    if (!current.AutoUpdate) break;
                    var addOnsPath = current.ResolveAddOnsPath()
                        ?? throw new IOException("The ESO AddOns folder was not found. Open ESO once or choose the folder in the installer.");
                    var result = await installer.UpdateAsync(addOnsPath, release, cancellationToken);
                    UpdaterSettings.Log(result.InstallMessage is { } message
                        ? $"Automatic ESO update. {message} Reload ESO's UI if already in game."
                        : result.CurrentMessage);
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (AddonAccessException error) when (running.Count != 0)
                {
                    retryWhenGameCloses = true;
                    UpdaterSettings.Log($"The add-on update will retry when ESO closes. {error.Message}");
                    break;
                }
                catch (AddonAccessException error)
                {
                    UpdaterSettings.Log(error.Message);
                    break;
                }
                catch (Exception error) when (error is HttpRequestException or IOException or TaskCanceledException)
                {
                    UpdaterSettings.Log($"Automatic update attempt {attempt} failed. {error.Message}");
                    if (attempt < 3) await Task.Delay(TimeSpan.FromSeconds(8 * attempt), cancellationToken);
                }
                catch (Exception error)
                {
                    UpdaterSettings.Log($"Automatic update failed. {error.Message}");
                    break;
                }
            }
        }
        while (await interval.WaitForNextTickAsync(cancellationToken));
    }

    internal static HashSet<(int Id, long Started)> FindGameProcesses(int session)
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
