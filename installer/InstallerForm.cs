using System.Diagnostics;

namespace GeurtsESOBeastUI;

internal sealed class InstallerForm : Form
{
    private static readonly Color Background = Color.FromArgb(20, 28, 26);
    private static readonly Color Surface = Color.FromArgb(31, 43, 38);
    private static readonly Color Foreground = Color.FromArgb(234, 244, 237);
    private static readonly Color Muted = Color.FromArgb(176, 198, 186);
    private static readonly Color Accent = Color.FromArgb(120, 215, 161);
    private readonly GitHubReleases github = new();
    private readonly CancellationTokenSource closing = new();
    private readonly Label installed = Caption(fontSize: 11);
    private readonly Label latest = Caption(fontSize: 11);
    private readonly Label status = Caption(fontSize: 10);
    private readonly TextBox notes = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        BackColor = Surface, ForeColor = Foreground, BorderStyle = BorderStyle.FixedSingle,
        Dock = DockStyle.Fill, TabStop = false,
    };
    private readonly TextBox path = new()
    {
        ReadOnly = true, BackColor = Surface, ForeColor = Foreground, BorderStyle = BorderStyle.FixedSingle,
        Dock = DockStyle.Fill, AccessibleName = "ESO AddOns folder",
    };
    private readonly CheckBox automatic = new()
    {
        Text = "Update installer and add-on automatically", AutoSize = true, ForeColor = Foreground,
        Margin = new Padding(0, 3, 0, 7),
    };
    private readonly Button browse = MakeButton("Browse");
    private readonly Button detect = MakeButton("Auto-detect");
    private bool autoDetectFolder;
    private readonly Button check = MakeButton("Check for updates");
    private readonly Button install = MakeButton("Install / Update", primary: true);

    internal InstallerForm(UpdaterSettings? resume = null)
    {
        Text = $"Geurts ESO Beast UI Installer v{SelfUpdater.CurrentVersion}";
        Font = new Font("Segoe UI", 10);
        BackColor = Background;
        ForeColor = Foreground;
        Icon = SystemIcons.Application;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(620, 430);
        MinimumSize = new Size(590, 440);
        AutoScaleMode = AutoScaleMode.Dpi;

        var configured = resume ?? UpdaterSettings.Load();
        autoDetectFolder = configured.UsesAutoDetection;
        path.Text = configured.ResolveAddOnsPath() ?? "";
        automatic.Checked = configured.AutoUpdate || (resume is null && !UpdaterSettings.IsConfigured);
        UpdateInstalledLabel();
        latest.Text = "Latest release    Checking GitHub";
        status.Text = "Checking GitHub for the latest release.";
        var panel = new TableLayoutPanel
        {
            BackColor = Background, ColumnCount = 1, RowCount = 8, Dock = DockStyle.Fill, Padding = new Padding(20, 14, 20, 10),
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var height in new[] { 45, 52, 23 })
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (var height in new[] { 38, 34, 40, 34 })
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, height));

        panel.Controls.Add(Caption("Geurts ESO Beast UI", 22, bold: true), 0, 0);
        var versions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        versions.Controls.Add(installed);
        versions.Controls.Add(latest);
        panel.Controls.Add(versions, 0, 1);
        panel.Controls.Add(Caption("Release notes", 10, bold: true), 0, 2);
        panel.Controls.Add(notes, 0, 3);

        var location = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Padding = new Padding(0, 5, 0, 0) };
        location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        location.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        location.Controls.Add(Caption("ESO AddOns", 10), 0, 0);
        location.Controls.Add(path, 1, 0);
        location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        location.Controls.Add(browse, 2, 0);
        location.Controls.Add(detect, 3, 0);
        panel.Controls.Add(location, 0, 4);

        var options = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0, 5, 0, 0), WrapContents = false };
        options.Controls.Add(automatic);
        var link = new LinkLabel
        {
            Text = "GitHub repository", AutoSize = true, LinkColor = Accent, ActiveLinkColor = Foreground,
            VisitedLinkColor = Accent, Margin = new Padding(12, 4, 0, 0),
        };
        link.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo(GitHubReleases.RepositoryUrl) { UseShellExecute = true });
        options.Controls.Add(link);
        panel.Controls.Add(options, 0, 5);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        actions.Controls.Add(install);
        actions.Controls.Add(check);
        panel.Controls.Add(actions, 0, 6);
        status.AutoSize = false;
        status.Dock = DockStyle.Fill;
        status.ForeColor = Muted;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.AutoEllipsis = true;
        panel.Controls.Add(status, 0, 7);
        Controls.Add(panel);

        Shown += async (_, _) => await RunAsync(resume is null ? CheckAsync : InstallAsync);
        check.Click += async (_, _) => await RunAsync(CheckAsync);
        install.Click += async (_, _) => await RunAsync(InstallAsync);
        browse.Click += (_, _) => SelectFolder();
        detect.Click += (_, _) =>
        {
            autoDetectFolder = true;
            RefreshFolder();
            UpdateInstalledLabel();
            status.Text = path.Text.Length > 0 ? "ESO AddOns folder detected." : MissingFolder;
        };
        automatic.CheckedChanged += async (_, _) =>
        {
            if (!UpdaterSettings.IsConfigured) return;
            await RunAsync(async () =>
            {
                var current = UpdaterSettings.Load();
                var preferences = current with { AutoUpdate = automatic.Checked };
                await Task.Run(preferences.Apply);
                status.Text = automatic.Checked ? "Automatic installer and add-on updates are on." : "Automatic updates are off.";
            });
        };
        FormClosed += (_, _) =>
        {
            closing.Cancel();
            github.Dispose();
        };
    }

    private async Task RunAsync(Func<Task> operation)
    {
        install.Enabled = check.Enabled = browse.Enabled = detect.Enabled = automatic.Enabled = false;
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
            if (!IsDisposed) install.Enabled = check.Enabled = browse.Enabled = detect.Enabled = automatic.Enabled = true;
        }
    }

    private async Task CheckAsync()
    {
        RefreshFolder();
        status.Text = "Checking GitHub for the latest release.";
        var release = await github.GetLatestAsync(closing.Token);
        ShowRelease(release);
        var version = UpdateInstalledLabel();
        status.Text = path.Text.Length == 0 ? MissingFolder
            : version is null || version < release.Version ? $"v{release.Version} is available."
            : AddonInstaller.NeedsSettingsLibrary(path.Text) ? "Use Install / Update to set up LibAddonMenu-2.0."
            : "You have the latest add-on version.";
    }

    private async Task InstallAsync()
    {
        RefreshFolder();
        if (path.Text.Length == 0) throw new InvalidOperationException(MissingFolder);
        status.Text = "Checking and installing from GitHub.";
        var release = await github.GetLatestAsync(closing.Token);
        ShowRelease(release);
        var preferences = new UpdaterSettings(autoDetectFolder ? null : path.Text, automatic.Checked, autoDetectFolder);
        status.Text = "Checking for a new installer.";
        var replacement = await new SelfUpdater(github).StageUpdateAsync(release, closing.Token);
        if (replacement is not null)
        {
            using var next = SelfUpdater.Start(replacement, "--resume-install", path.Text,
                preferences.AutoUpdate.ToString(), autoDetectFolder.ToString());
            Close();
            return;
        }
        status.Text = "Checking and installing the add-on.";
        var result = await new AddonInstaller(github).UpdateAsync(path.Text, release, closing.Token);
        UpdateInstalledLabel();
        try
        {
            await Task.Run(preferences.Apply);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException
            or System.ComponentModel.Win32Exception { NativeErrorCode: 5 })
        {
            throw new InvalidOperationException($"ESOBeast v{result.Installed} is installed. Windows blocked saving the updater settings. {error.Message}", error);
        }
        status.Text = result.InstallMessage is { } message ? $"{message} Use /reloadui if already in ESO."
            : $"v{result.Installed} is current. Automatic updates are {(automatic.Checked ? "on" : "off")}.";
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
        installed.Text = $"Installed    {(version is null ? "Not installed" : $"v{version}")}";
        return version;
    }

    private void ShowRelease(Release release)
    {
        latest.Text = $"Latest release    v{release.Version}";
        var body = release.Notes.Length > 0 ? release.Notes : release.Title;
        notes.Text = body.Replace("**", "", StringComparison.Ordinal).ReplaceLineEndings();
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
            status.Text = "Choose the AddOns folder inside the ESO live folder.";
            return;
        }
        autoDetectFolder = false;
        path.Text = dialog.SelectedPath;
        UpdateInstalledLabel();
        status.Text = "Folder selected. Click Install / Update to save it.";
    }

    private void ShowError(Exception error)
    {
        status.Text = error.Message;
        UpdaterSettings.Log(error.Message);
        MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private static Label Caption(string text = "", int fontSize = 10, bool bold = false) => new()
    {
        Text = text, AutoSize = true, ForeColor = Foreground,
        Font = new Font("Segoe UI", fontSize, bold ? FontStyle.Bold : FontStyle.Regular),
        Margin = new Padding(0, 2, 7, 4),
    };

    private static Button MakeButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Accent : Surface, ForeColor = primary ? Background : Foreground,
            Font = new Font("Segoe UI", 10, FontStyle.Bold), Padding = new Padding(8, 1, 8, 1),
            Margin = new Padding(0, 0, 8, 0), MinimumSize = new Size(72, 26),
        };
        button.FlatAppearance.BorderSize = 0;
        return button;
    }
}
