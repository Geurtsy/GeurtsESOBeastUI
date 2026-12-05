using Theme = GeurtsESOBeastUI.InstallerTheme;

namespace GeurtsESOBeastUI;

internal sealed partial class InstallerForm : Form
{
    private readonly GitHubReleases github = new();
    private readonly CancellationTokenSource closing = new();
    private readonly ToolTip crashReportingInfo = new();
    private bool autoDetectFolder;
    private Release? availableRelease;
    private Task activity = Task.CompletedTask;

    internal event EventHandler? Upgraded;

    internal InstallerForm(UpdaterSettings? resume = null)
    {
        BuildLayout();
        var configured = resume ?? UpdaterSettings.Load();
        autoDetectFolder = configured.UsesAutoDetection;
        path.Text = configured.ResolveAddOnsPath() ?? "";
        automatic.Checked = configured.AutoUpdate || (resume is null && !UpdaterSettings.IsConfigured);
        crashReports.Checked = configured.ReportCrashes;
        crashReportingInfo.SetToolTip(crashReports,
            "Uses your GitHub credentials to post versions and fault details to Geurtsy/GeurtsESOBeastUI. Logs and dumps stay on this PC.");
        UpdateInstalledStatus();

        Shown += async (_, _) =>
        {
            await RunAsync(resume is null ? CheckAsync : InstallAsync);
            if (!IsDisposed) path.DeselectAll();
        };
        check.Click += async (_, _) => await RunAsync(CheckAsync);
        install.Click += async (_, _) => await RunAsync(InstallAsync);
        browse.Click += (_, _) => SelectFolder();
        detect.Click += (_, _) =>
        {
            autoDetectFolder = true;
            RefreshFolder();
            UpdateInstalledStatus();
            SetActivity(path.Text.Length > 0 ? "ESO AddOns folder detected." : MissingFolder, 0);
        };
        automatic.CheckedChanged += async (_, _) =>
        {
            if (!UpdaterSettings.IsConfigured) return;
            await RunAsync(async () =>
            {
                var current = UpdaterSettings.Load();
                var preferences = current with { AutoUpdate = automatic.Checked };
                await Task.Run(preferences.Apply);
                SetActivity(automatic.Checked ? "Automatic installer and add-on updates are on." : "Automatic updates are off.");
            });
        };
        crashReports.CheckedChanged += async (_, _) => await RunAsync(async () =>
        {
            var preferences = UpdaterSettings.Load() with { ReportCrashes = crashReports.Checked };
            await Task.Run(preferences.Apply);
            SetActivity(crashReports.Checked ? "ESO crash reporting is enabled." : "ESO crash reporting is off.");
        });
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized) Hide();
        };
        FormClosing += (_, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing || closing.IsCancellationRequested) return;
            e.Cancel = true;
            Hide();
        };
        FormClosed += (_, _) =>
        {
            closing.Cancel();
            github.Dispose();
            crashReportingInfo.Dispose();
        };
    }

    internal async Task StopAsync()
    {
        Hide();
        await closing.CancelAsync();
        await activity;
        if (!IsDisposed) Close();
    }

    private Task RunAsync(Func<Task> operation) => activity = RunOperationAsync(operation);

    private async Task RunOperationAsync(Func<Task> operation)
    {
        install.Enabled = check.Enabled = browse.Enabled = detect.Enabled = automatic.Enabled = crashReports.Enabled = false;
        status.ForeColor = Theme.Text;
        try
        {
            await operation();
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!IsDisposed) ShowError(error);
        }
        finally
        {
            if (!IsDisposed) install.Enabled = check.Enabled = browse.Enabled = detect.Enabled = automatic.Enabled = crashReports.Enabled = true;
        }
    }

    private async Task CheckAsync()
    {
        RefreshFolder();
        SetActivity("Checking GitHub for the latest release.", 0);
        var release = await github.GetLatestAsync(closing.Token);
        SetActivity(ShowRelease(release));
    }

    private async Task InstallAsync()
    {
        RefreshFolder();
        if (path.Text.Length == 0) throw new InvalidOperationException(MissingFolder);
        SetActivity("Checking GitHub for updates.", 0);
        var installer = new AddonInstaller(github);
        var (release, recoveryMessage) = await installer.GetReleaseOrRestoreHudAsync(path.Text, closing.Token);
        if (release is null)
        {
            UpdateInstalledStatus();
            SetActivity(recoveryMessage, 100);
            UpdaterSettings.Log(status.Text);
            return;
        }
        ShowRelease(release);
        var preferences = new UpdaterSettings(autoDetectFolder ? null : path.Text, automatic.Checked, autoDetectFolder, crashReports.Checked);
        SetActivity("Checking for a new installer.", 20);
        var replacement = await new SelfUpdater(github).StageUpdateAsync(release, closing.Token);
        if (replacement is not null)
        {
            var arguments = new[] { "--resume-install", path.Text, preferences.AutoUpdate.ToString(),
                autoDetectFolder.ToString(), preferences.ReportCrashes.ToString() };
            if (await Task.Run(() => UpdaterSettings.ActivateUpgrade(replacement, closing.Token, requireAutoUpdate: false, arguments)))
            {
                Upgraded?.Invoke(this, EventArgs.Empty);
                return;
            }
        }
        SetActivity("Checking and installing the ESO Beast add-ons.", 40);
        var result = await installer.UpdateAsync(path.Text, release, closing.Token);
        UpdateInstalledStatus();
        SetActivity("Saving update preferences.", 85);
        try
        {
            await Task.Run(preferences.Apply);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException
            or System.ComponentModel.Win32Exception { NativeErrorCode: 5 })
        {
            throw new InvalidOperationException($"ESOBeast v{result.Installed} is installed. Windows blocked saving the updater settings. {error.Message}", error);
        }
        SetActivity(result.InstallMessage is { } message ? $"{message} Use /reloadui if already in ESO."
            : $"{result.CurrentMessage} Automatic updates are {(automatic.Checked ? "on" : "off")}.", 100);
        UpdaterSettings.Log(status.Text);
    }

    private const string MissingFolder = "ESO AddOns folder not found. Open ESO once or choose the folder with Browse.";

    private void RefreshFolder()
    {
        if (autoDetectFolder) path.Text = EsoFolders.DetectAddOns() ?? "";
    }

    private string UpdateInstalledStatus()
    {
        var folder = path.Text;
        var version = folder.Length > 0 ? AddonInstaller.GetInstalledVersion(folder) : null;
        installed.Text = version is null ? "Not installed" : $"v{version}";
        if (availableRelease is not { } release) return "";

        var (badge, message, current) = DescribeInstallation(folder, version, release);
        availability.ForeColor = current ? Theme.Green : Theme.Amber;
        availability.Text = badge;
        return message;
    }

    private static (string Badge, string Message, bool Current) DescribeInstallation(
        string folder, Version? installedVersion, Release release)
    {
        if (folder.Length == 0)
            return ("◇ Folder needed", MissingFolder, false);
        if (installedVersion is null)
            return ("◇ Ready to install", $"v{release.Version} is available.", false);
        if (installedVersion < release.Version)
            return ("◇ Update available", $"v{release.Version} is available.", false);
        if (AddonInstaller.NeedsAddonUpdate(folder, release))
            return ("◇ Install / repair", "Use Install / Update to install or repair the ESO Beast add-ons.", false);
        if (AddonInstaller.NeedsSettingsLibrary(folder))
            return ("◇ Library needed", "Use Install / Update to set up LibAddonMenu-2.0.", false);
        return ("◇ Up to date", "Your ESO Beast add-ons are current.", true);
    }

    private string ShowRelease(Release release)
    {
        availableRelease = release;
        latest.Text = $"v{release.Version}";
        var body = release.Notes.Length > 0 ? release.Notes : release.Title;
        using var bold = new Font(notes.Font, FontStyle.Bold);
        notes.Clear();
        foreach (var line in body.ReplaceLineEndings("\n").Split('\n'))
        {
            var heading = line.Length > 4 && line.StartsWith("**", StringComparison.Ordinal) && line.EndsWith("**", StringComparison.Ordinal);
            notes.SelectionColor = heading ? Theme.Text : Theme.Muted;
            notes.SelectionFont = heading ? bold : notes.Font;
            notes.AppendText(line.Replace("**", "", StringComparison.Ordinal) + Environment.NewLine);
        }
        notes.Select(0, 0);
        return UpdateInstalledStatus();
    }

    private void SelectFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Select the Elder Scrolls Online AddOns folder",
            UseDescriptionForTitle = true,
            SelectedPath = path.Text,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (!Path.GetFileName(Path.TrimEndingDirectorySeparator(dialog.SelectedPath)).Equals("AddOns", StringComparison.OrdinalIgnoreCase))
        {
            SetActivity("Choose the AddOns folder inside the ESO live folder.", 0);
            return;
        }
        autoDetectFolder = false;
        path.Text = dialog.SelectedPath;
        UpdateInstalledStatus();
        SetActivity("Folder selected. Click Install / Update to save it.", 0);
    }

    private void ShowError(Exception error)
    {
        SetActivity(error.Message);
        status.ForeColor = Theme.Amber;
        if (availableRelease is null)
        {
            availability.Text = "Release unavailable";
            availability.ForeColor = Theme.Amber;
            notes.Text = "Use Check for updates to try again.";
        }
        UpdaterSettings.Log(error.Message);
    }
}
