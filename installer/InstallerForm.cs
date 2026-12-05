using Theme = GeurtsESOBeastUI.InstallerTheme;

namespace GeurtsESOBeastUI;

internal sealed partial class InstallerForm : Form
{
    private readonly GitHubReleases github = new();
    private readonly CancellationTokenSource closing = new();
    private readonly ToolTip crashReportingInfo = new();
    private bool autoDetectFolder;
    private Version? availableVersion;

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
        UpdateInstalledLabel();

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
            UpdateInstalledLabel();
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
        FormClosed += (_, _) =>
        {
            closing.Cancel();
            github.Dispose();
            crashReportingInfo.Dispose();
        };
    }

    private async Task RunAsync(Func<Task> operation)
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
        var version = ShowRelease(release);
        SetActivity(path.Text.Length == 0 ? MissingFolder
            : version is null || version < release.Version ? $"v{release.Version} is available."
            : AddonInstaller.NeedsAddonUpdate(path.Text, release) ? "Use Install / Update to install or repair the ESO Beast add-ons."
            : AddonInstaller.NeedsSettingsLibrary(path.Text) ? "Use Install / Update to set up LibAddonMenu-2.0."
            : "Your ESO Beast add-ons are current.");
    }

    private async Task InstallAsync()
    {
        RefreshFolder();
        if (path.Text.Length == 0) throw new InvalidOperationException(MissingFolder);
        SetActivity("Checking GitHub for updates.", 0);
        var release = await github.GetLatestAsync(closing.Token);
        ShowRelease(release);
        var preferences = new UpdaterSettings(autoDetectFolder ? null : path.Text, automatic.Checked, autoDetectFolder, crashReports.Checked);
        SetActivity("Checking for a new installer.", 20);
        var replacement = await new SelfUpdater(github).StageUpdateAsync(release, closing.Token);
        if (replacement is not null)
        {
            using var next = SelfUpdater.Start(replacement, "--resume-install", path.Text,
                preferences.AutoUpdate.ToString(), autoDetectFolder.ToString(), preferences.ReportCrashes.ToString());
            Close();
            return;
        }
        SetActivity("Checking and installing the ESO Beast add-ons.", 40);
        var result = await new AddonInstaller(github).UpdateAsync(path.Text, release, closing.Token);
        UpdateInstalledLabel();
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

    private Version? UpdateInstalledLabel()
    {
        var version = path.Text.Length > 0 ? AddonInstaller.GetInstalledVersion(path.Text) : null;
        installed.Text = version is null ? "Not installed" : $"v{version}";
        if (availableVersion is not null)
        {
            var current = version >= availableVersion;
            availability.ForeColor = current ? Theme.Green : Theme.Amber;
            availability.Text = current ? "◇ Up to date" : version is null ? "◇ Ready to install" : "◇ Update available";
        }
        return version;
    }

    private Version? ShowRelease(Release release)
    {
        availableVersion = release.Version;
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
        return UpdateInstalledLabel();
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
        UpdateInstalledLabel();
        SetActivity("Folder selected. Click Install / Update to save it.", 0);
    }

    private void ShowError(Exception error)
    {
        SetActivity(error.Message);
        status.ForeColor = Theme.Amber;
        if (availableVersion is null)
        {
            availability.Text = "Release unavailable";
            availability.ForeColor = Theme.Amber;
            notes.Text = "Use Check for updates to try again.";
        }
        UpdaterSettings.Log(error.Message);
        MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
