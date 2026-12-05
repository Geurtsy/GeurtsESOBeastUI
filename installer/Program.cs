namespace GeurtsESOBeastUI;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
                return RunInstaller(args);

            switch (args[0])
            {
                case "--verify-package" when args.Length is 3 or 4:
                    AddonInstaller.VerifyPackage(args[1], Version.Parse(args[2]),
                        args.Length == 4 ? args[3] : AddonInstaller.Folder);
                    return 0;
                case "--watch" when args.Length == 1 || args is [_, "--update-addons" or "--restart"]:
                    return RunTray(updateAddonsOnStart: args is [_, "--update-addons"], restarting: args is [_, "--restart"]);
                case "--resume-install" when args.Length is 4 or 5:
                    return RunInstaller(args, new UpdaterSettings(Path.GetFullPath(args[1]), bool.Parse(args[2]), bool.Parse(args[3]),
                        args.Length == 5 ? bool.Parse(args[4]) : UpdaterSettings.Load().ReportCrashes));
                case "--enable-auto" when args.Length is 1 or 2:
                case "--disable-auto" when args.Length is 1 or 2:
                    var settings = UpdaterSettings.Load();
                    var addOnsPath = args.Length == 2 ? Path.GetFullPath(args[1]) : settings.AddOnsPath;
                    var autoDetect = args.Length != 2 && settings.UsesAutoDetection;
                    new UpdaterSettings(autoDetect ? null : addOnsPath, args[0] == "--enable-auto", autoDetect, settings.ReportCrashes).Apply();
                    if (args[0] == "--enable-auto") UpdaterSettings.StartWatcher();
                    return 0;
                case "--enable-crash-reports" when args.Length == 1:
                case "--disable-crash-reports" when args.Length == 1:
                    (UpdaterSettings.Load() with { ReportCrashes = args[0] == "--enable-crash-reports" }).Apply();
                    if (args[0] == "--enable-crash-reports") UpdaterSettings.StartWatcher();
                    return 0;
                case "--check-crash-reports" when args.Length == 1:
                    using (var issues = new GitHubCrashIssues())
                        issues.CheckAsync(CancellationToken.None).GetAwaiter().GetResult();
                    UpdaterSettings.Log("GitHub crash reporting verified its credentials and issue access.");
                    return 0;
                case "--check" when args.Length is 1 or 2:
                case "--update" when args.Length is 1 or 2:
                    return CheckOrInstallAsync(args).GetAwaiter().GetResult();
                default:
                    throw new ArgumentException("Use --check, --update, --enable-auto, --disable-auto, --enable-crash-reports, --disable-crash-reports or --check-crash-reports.");
            }
        }
        catch (Exception error)
        {
            UpdaterSettings.Log(error.Message);
            if (args.Length == 0 || args[0] == "--resume-install")
                MessageBox.Show(error.Message, "Geurts ESO Beast UI", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static int RunInstaller(string[] args, UpdaterSettings? resume = null)
    {
        var resident = UpdaterSettings.RegisterInstaller();
        if (!string.Equals(resident, SelfUpdater.ProcessPath, StringComparison.OrdinalIgnoreCase))
        {
            using var next = SelfUpdater.Start(resident, args);
            return 0;
        }
        return RunTray(openInstaller: true, resume: resume);
    }

    private static int RunTray(bool updateAddonsOnStart = false, bool openInstaller = false, UpdaterSettings? resume = null,
        bool restarting = false)
    {
        using var watcherLock = new Mutex(false, UpdaterSettings.WatcherMutex);
        // The previous executable may still be releasing the mutex during an upgrade or restart.
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (!UpdaterSettings.TryAcquire(watcherLock, TimeSpan.FromMilliseconds(250)))
        {
            if (!restarting && !updateAddonsOnStart && resume is null && TrayApplicationContext.TryNotifyRunningInstaller(openInstaller))
                return 0;
            if (wait.Elapsed >= TimeSpan.FromSeconds(30))
                throw new IOException("The ESO Beast installer is already running or is still shutting down.");
        }
        try
        {
            if (!UpdaterSettings.IsRegisteredWatcher()) return 0;
            ApplicationConfiguration.Initialize();
            using var tray = new TrayApplicationContext(updateAddonsOnStart, openInstaller, resume, checkAlreadyRunning: !openInstaller && !restarting);
            Application.Run(tray);
            return 0;
        }
        finally { watcherLock.ReleaseMutex(); }
    }

    private static async Task<int> CheckOrInstallAsync(string[] args)
    {
        var path = (args.Length == 2 ? Path.GetFullPath(args[1]) : UpdaterSettings.Load().ResolveAddOnsPath())
            ?? throw new InvalidOperationException("The ESO AddOns folder was not found. Open ESO once or choose the folder in the installer.");
        UpdaterSettings.Log($"ESO AddOns folder: {path}");
        using var github = new GitHubReleases();
        if (args[0] == "--check")
        {
            var release = await github.GetLatestAsync(CancellationToken.None);
            var installed = AddonInstaller.GetInstalledVersion(path)?.ToString() ?? "not installed";
            var status = AddonInstaller.NeedsAddonUpdate(path, release) ? "Add-on updates or repairs are available."
                : AddonInstaller.NeedsSettingsLibrary(path) ? "LibAddonMenu-2.0 needs to be installed."
                : "ESO Beast add-ons are current.";
            UpdaterSettings.Log($"{release.Title}. GitHub v{release.Version}. Local HUD {installed}. {status}");
        }
        else
        {
            var installer = new AddonInstaller(github);
            var (release, recoveryMessage) = await installer.GetReleaseOrRestoreHudAsync(path, CancellationToken.None);
            if (release is null)
            {
                UpdaterSettings.Log(recoveryMessage);
                return 0;
            }
            var replacement = await new SelfUpdater(github).StageUpdateAsync(release, CancellationToken.None);
            if (replacement is not null)
            {
                using var next = SelfUpdater.Start(replacement, "--update", path);
                await next.WaitForExitAsync();
                return next.ExitCode;
            }
            var result = await installer.UpdateAsync(path, release, CancellationToken.None);
            UpdaterSettings.Log(result.InstallMessage ?? result.CurrentMessage);
        }
        return 0;
    }
}
