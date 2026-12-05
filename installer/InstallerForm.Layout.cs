using System.Diagnostics;
using System.Runtime.InteropServices;
using Theme = GeurtsESOBeastUI.InstallerTheme;

namespace GeurtsESOBeastUI;

internal sealed partial class InstallerForm
{
    private readonly Label installed = Caption("—", 19, Theme.Cyan, bold: true);
    private readonly Label latest = Caption("—", 19, Theme.Green, bold: true);
    private readonly Label availability = Caption("Checking GitHub…", 9, Theme.Muted, ContentAlignment.MiddleRight);
    private readonly Label status = Caption("Checking GitHub for the latest release.", 10, Theme.Text);
    private readonly Label percent = Caption("0%", 9, Theme.Green, ContentAlignment.MiddleRight);
    private readonly HudMeter meter = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleRole = AccessibleRole.ProgressBar };
    private readonly RichTextBox notes = new()
    {
        Name = "ReleaseNotes", AccessibleName = "Release notes", ReadOnly = true,
        ScrollBars = RichTextBoxScrollBars.Vertical, DetectUrls = false, BorderStyle = BorderStyle.None,
        Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Theme.Surface, ForeColor = Theme.Muted,
        Text = "Checking GitHub for release notes…",
    };
    private readonly TextBox path = new()
    {
        Name = "AddOnsFolder", AccessibleName = "ESO AddOns folder", ReadOnly = true, Multiline = true,
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text,
    };
    private readonly CheckBox automatic = new()
    {
        Name = "AutomaticUpdates", Text = "Update installer and add-on automatically", Dock = DockStyle.Fill,
        ForeColor = Theme.Text, BackColor = Theme.Surface, Margin = Padding.Empty,
        FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft, CheckAlign = ContentAlignment.MiddleLeft,
    };
    private readonly CheckBox crashReports = new()
    {
        Name = "CrashReports", Text = "Send ESO crash summaries to public GitHub issues", Dock = DockStyle.Fill,
        ForeColor = Theme.Text, BackColor = Theme.Surface, Margin = Padding.Empty,
        FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft, CheckAlign = ContentAlignment.MiddleLeft,
    };
    private readonly Button browse = MakeButton("Browse");
    private readonly Button detect = MakeButton("Auto-detect");
    private readonly Button check = MakeButton("Check for updates");
    private readonly Button install = MakeButton("Install / Update", primary: true);

    private void BuildLayout()
    {
        Text = $"ESOBeast Installer v{SelfUpdater.CurrentVersion.ToString(3)}";
        Font = Theme.Mono(10);
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Icon = SystemIcons.Application;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(980, 650);
        MinimumSize = new Size(690, 480);

        installed.Name = "InstalledVersion";
        latest.Name = "LatestRelease";
        availability.Name = "UpdateAvailability";
        status.Name = "UpdateStatus";
        status.AccessibleRole = AccessibleRole.StatusBar;
        percent.Name = "UpdatePercent";
        meter.Name = "UpdateProgress";
        automatic.FlatAppearance.BorderColor = Theme.Edge;
        automatic.FlatAppearance.CheckedBackColor = Theme.Green;
        crashReports.FlatAppearance.BorderColor = Theme.Edge;
        crashReports.FlatAppearance.CheckedBackColor = Theme.Green;
        SetActivity(status.Text, 0);

        var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Background };
        var backdrop = new InstallerBackdrop { Dock = DockStyle.Top, Padding = new Padding(22) };
        var frame = new HudPanel(brackets: true) { Dock = DockStyle.Fill, BackColor = Theme.Frame, Padding = new Padding(26, 23, 26, 17) };
        var layout = Rows(Fixed(79), Fixed(95), Fixed(14), Flexible(), Fixed(14), Fixed(66), Fixed(60));
        layout.Controls.Add(BuildHeader(), 0, 0);
        layout.Controls.Add(BuildVersions(), 0, 1);
        layout.Controls.Add(BuildDetails(), 0, 3);
        layout.Controls.Add(BuildActivity(), 0, 5);
        layout.Controls.Add(BuildActions(), 0, 6);
        frame.Controls.Add(layout);
        backdrop.Controls.Add(frame);
        viewport.Controls.Add(backdrop);
        Controls.Add(viewport);

        void FitBackdrop() => backdrop.Height = Math.Max(LogicalToDeviceUnits(632), viewport.ClientSize.Height);
        viewport.ClientSizeChanged += (_, _) => FitBackdrop();
        DpiChanged += (_, _) => FitBackdrop();
        FitBackdrop();
    }

    private Control BuildHeader()
    {
        var header = Columns(new ColumnStyle(SizeType.Absolute, 72), new ColumnStyle(SizeType.Percent, 100),
            new ColumnStyle(SizeType.Absolute, 146));
        header.Padding = new Padding(0, 0, 0, 17);
        header.Controls.Add(new HudMark { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 14, 0), TabStop = false }, 0, 0);

        var product = Rows(Fixed(20), Flexible());
        product.Controls.Add(Caption("ELDER SCROLLS ONLINE", 9, Theme.Green, bold: true), 0, 0);
        product.Controls.Add(new HudTitle { Dock = DockStyle.Fill, Margin = Padding.Empty, TabStop = false }, 0, 1);
        header.Controls.Add(product, 1, 0);

        var platform = Rows(Flexible(), Fixed(20), Fixed(17), Flexible());
        platform.Controls.Add(Caption($"Installer v{SelfUpdater.CurrentVersion.ToString(3)}", 10, Theme.Text, ContentAlignment.MiddleRight, bold: true), 0, 1);
        platform.Controls.Add(Caption("Windows x64", 9, Theme.Muted, ContentAlignment.MiddleRight), 0, 2);
        header.Controls.Add(platform, 2, 0);
        return header;
    }

    private Control BuildVersions()
    {
        var panel = Module(new Padding(16, 13, 16, 13));
        var columns = Columns(new ColumnStyle(SizeType.Percent, 50), new ColumnStyle(SizeType.Percent, 50),
            new ColumnStyle(SizeType.Absolute, 198));
        columns.Controls.Add(VersionCell("INSTALLED ADD-ON", installed, Theme.Cyan), 0, 0);
        columns.Controls.Add(VersionCell("LATEST ADD-ON", latest, Theme.Green), 1, 0);
        columns.Controls.Add(availability, 2, 0);
        panel.Controls.Add(columns);
        return panel;
    }

    private static Control VersionCell(string heading, Label value, Color color)
    {
        var cell = Rows(Fixed(16), Flexible(), Fixed(8));
        cell.Controls.Add(Caption(heading, 9, Theme.Muted, bold: true), 0, 0);
        cell.Controls.Add(value, 0, 1);
        var bar = new Panel { Width = 128, Height = 3, BackColor = color, Margin = new Padding(0, 1, 0, 0) };
        cell.Controls.Add(bar, 0, 2);
        return cell;
    }

    private Control BuildDetails()
    {
        var details = Columns(new ColumnStyle(SizeType.Percent, 52), new ColumnStyle(SizeType.Absolute, 15),
            new ColumnStyle(SizeType.Percent, 48));
        var folder = Module();
        var fields = Rows(Fixed(24), Fixed(53), Fixed(43), Fixed(1), Flexible(), Flexible());
        fields.Controls.Add(Caption("ESO ADDONS FOLDER", 9, Theme.Green, bold: true), 0, 0);
        var field = new HudPanel { BackColor = Theme.Field, Dock = DockStyle.Fill, Padding = new Padding(10, 7, 10, 5), Margin = Padding.Empty };
        field.Controls.Add(path);
        fields.Controls.Add(field, 0, 1);
        var paths = Flow();
        paths.Padding = new Padding(0, 6, 0, 0);
        paths.Controls.Add(browse);
        paths.Controls.Add(detect);
        fields.Controls.Add(paths, 0, 2);
        fields.Controls.Add(new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Theme.Line }, 0, 3);
        fields.Controls.Add(automatic, 0, 4);
        fields.Controls.Add(crashReports, 0, 5);
        folder.Controls.Add(fields);
        details.Controls.Add(folder, 0, 0);

        var release = Module();
        var notesLayout = Rows(Fixed(28), Flexible());
        notesLayout.Controls.Add(Caption("RELEASE NOTES", 9, Theme.Green, bold: true), 0, 0);
        notesLayout.Controls.Add(notes, 0, 1);
        release.Controls.Add(notesLayout);
        details.Controls.Add(release, 2, 0);
        return details;
    }

    private Control BuildActivity()
    {
        var panel = Module(new Padding(15, 7, 15, 11));
        var activity = Rows(Flexible(), Fixed(6));
        var row = Columns(new ColumnStyle(SizeType.Percent, 100), new ColumnStyle(SizeType.Absolute, 52));
        row.Controls.Add(status, 0, 0);
        row.Controls.Add(percent, 1, 0);
        activity.Controls.Add(row, 0, 0);
        activity.Controls.Add(meter, 0, 1);
        panel.Controls.Add(activity);
        return panel;
    }

    private Control BuildActions()
    {
        var row = Columns(new ColumnStyle(SizeType.Percent, 100), new ColumnStyle(SizeType.AutoSize));
        row.Padding = new Padding(0, 13, 0, 0);
        var actions = Flow();
        install.Text = "↓ Install / Update";
        check.Text = "↻ Check for updates";
        install.AccessibleName = "Install / Update";
        check.AccessibleName = "Check for updates";
        install.Padding = check.Padding = new Padding(13, 8, 13, 8);
        actions.Controls.Add(install);
        actions.Controls.Add(check);
        row.Controls.Add(actions, 0, 0);

        var link = new LinkLabel
        {
            Text = "GitHub ↗", AccessibleName = "GitHub repository", AutoSize = true, Anchor = AnchorStyles.Right,
            LinkColor = Theme.Muted, ActiveLinkColor = Theme.Green, VisitedLinkColor = Theme.Muted,
            Margin = new Padding(12, 0, 0, 0),
        };
        link.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo(GitHubReleases.RepositoryUrl) { UseShellExecute = true });
        row.Controls.Add(link, 1, 0);
        return row;
    }

    private void SetActivity(string message, int? progress = null)
    {
        status.Text = message;
        status.AccessibleDescription = message;
        if (progress is not int value) return;
        percent.Text = $"{value}%";
        meter.AccessibleName = $"Update progress {value}%";
        meter.SetValue(value);
    }

    private static HudPanel Module(Padding? padding = null) => new()
    {
        Dock = DockStyle.Fill, BackColor = Theme.Surface, Margin = Padding.Empty, Padding = padding ?? new Padding(15),
    };

    private static TableLayoutPanel Rows(params RowStyle[] styles)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 1, RowCount = styles.Length };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var style in styles) panel.RowStyles.Add(style);
        return panel;
    }

    private static TableLayoutPanel Columns(params ColumnStyle[] styles)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, RowCount = 1, ColumnCount = styles.Length };
        panel.RowStyles.Add(Flexible());
        foreach (var style in styles) panel.ColumnStyles.Add(style);
        return panel;
    }

    private static RowStyle Fixed(int height) => new(SizeType.Absolute, height);
    private static RowStyle Flexible() => new(SizeType.Percent, 100);

    private static FlowLayoutPanel Flow() => new() { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };

    private static Label Caption(string text, float size, Color color, ContentAlignment alignment = ContentAlignment.MiddleLeft, bool bold = false) => new()
    {
        Text = text, Font = Theme.Mono(size, bold ? FontStyle.Bold : FontStyle.Regular), ForeColor = color,
        Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = alignment,
    };

    private static Button MakeButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Theme.Green : Theme.Frame, ForeColor = primary ? Theme.Field : Theme.Text,
            Font = Theme.Mono(10, FontStyle.Bold), Padding = new Padding(9, 4, 9, 4),
            Margin = new Padding(0, 0, 9, 0), MinimumSize = new Size(70, 30),
        };
        button.FlatAppearance.BorderColor = primary ? Theme.Green : Theme.Edge;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(171, 255, 197) : Color.FromArgb(25, 52, 40);
        return button;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        const int captionColor = 35;
        const int captionTextColor = 36;
        var background = ColorTranslator.ToWin32(Theme.Frame);
        var foreground = ColorTranslator.ToWin32(Theme.Text);
        DwmSetWindowAttribute(Handle, captionColor, ref background, sizeof(int));
        DwmSetWindowAttribute(Handle, captionTextColor, ref foreground, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
}
