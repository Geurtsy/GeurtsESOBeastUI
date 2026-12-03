namespace GeurtsESOBeastUI;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                ApplicationConfiguration.Initialize();
                Application.Run(new InstallerForm());
                return 0;
            }

            switch (args[0])
            {
                case "--verify-package" when args.Length == 3:
                    AddonInstaller.VerifyPackage(args[1], Version.Parse(args[2]));
                    return 0;
                case "--watch" when args.Length == 1:
                    EsoWatcher.Run();
                    return 0;
                case "--enable-auto" when args.Length is 1 or 2:
                case "--disable-auto" when args.Length is 1 or 2:
                    var settings = UpdaterSettings.Load();
                    var addOnsPath = args.Length == 2 ? Path.GetFullPath(args[1]) : settings.AddOnsPath;
                    var autoDetect = args.Length != 2 && settings.UsesAutoDetection;
                    new UpdaterSettings(autoDetect ? null : addOnsPath, args[0] == "--enable-auto", autoDetect).Apply();
                    return 0;
                case "--check" when args.Length is 1 or 2:
                case "--update" when args.Length is 1 or 2:
                    CheckOrInstallAsync(args).GetAwaiter().GetResult();
                    return 0;
                default:
                    throw new ArgumentException("Use --check, --update, --enable-auto or --disable-auto, optionally followed by the AddOns path.");
            }
        }
        catch (Exception error)
        {
            UpdaterSettings.Log(error.Message);
            if (args.Length == 0)
                MessageBox.Show(error.Message, "Geurts ESO Beast UI", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static async Task CheckOrInstallAsync(string[] args)
    {
        var path = (args.Length == 2 ? Path.GetFullPath(args[1]) : UpdaterSettings.Load().ResolveAddOnsPath())
            ?? throw new InvalidOperationException("The ESO AddOns folder was not found. Open ESO once or choose the folder in the installer.");
        UpdaterSettings.Log($"ESO AddOns folder: {path}");
        using var github = new GitHubReleases();
        var release = await github.GetLatestAsync(CancellationToken.None);
        if (args[0] == "--check")
        {
            var installed = AddonInstaller.GetInstalledVersion(path)?.ToString() ?? "not installed";
            UpdaterSettings.Log($"{release.Title}. GitHub v{release.Version}. Local {installed}.");
        }
        else
        {
            var result = await new AddonInstaller(github).UpdateAsync(path, release, CancellationToken.None);
            UpdaterSettings.Log(result.InstallMessage ?? $"Add-on v{result.Installed} and its settings library are current.");
        }
    }
}
