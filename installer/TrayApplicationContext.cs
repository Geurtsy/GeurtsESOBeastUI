namespace GeurtsESOBeastUI;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private static string OpenEventName => $@"Local\GeurtsESOBeastUI.Open.{Path.GetFileName(SelfUpdater.ProcessPath)}";
    private readonly EventWaitHandle openRequest = new(false, EventResetMode.AutoReset, OpenEventName);
    private readonly System.Windows.Forms.Timer openTimer = new() { Interval = 250 };
    private readonly CancellationTokenSource stopping = new();
    private readonly NotifyIcon trayIcon;
    private readonly ContextMenuStrip menu = new();
    private readonly bool updateAddonsOnStart;
    private readonly bool openInstaller;
    private readonly bool checkAlreadyRunning;
    private UpdaterSettings? resume;
    private InstallerForm? installer;
    private Task<bool> watcher = Task.FromResult(false);
    private volatile bool installerVisible;

    internal TrayApplicationContext(bool updateAddonsOnStart, bool openInstaller, UpdaterSettings? resume, bool checkAlreadyRunning)
    {
        this.updateAddonsOnStart = updateAddonsOnStart;
        this.openInstaller = openInstaller;
        this.resume = resume;
        this.checkAlreadyRunning = checkAlreadyRunning;
        menu.Items.Add("Open Installer", null, (_, _) => OpenInstaller());
        menu.Items.Add("Restart", null, async (_, _) => await StopAsync(restart: true));
        menu.Items.Add("Exit", null, async (_, _) => await StopAsync());
        trayIcon = new NotifyIcon
        {
            Text = "Geurts ESO Beast UI Installer",
            Icon = SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        trayIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) OpenInstaller();
        };
        openTimer.Tick += (_, _) =>
        {
            if (openRequest.WaitOne(0)) OpenInstaller();
        };
        openTimer.Start();
        Application.Idle += StartWatcher;
    }

    internal static bool TryNotifyRunningInstaller(bool openInstaller)
    {
        if (!EventWaitHandle.TryOpenExisting(OpenEventName, out var request)) return false;
        using (request) return !openInstaller || request.Set();
    }

    private async void StartWatcher(object? sender, EventArgs e)
    {
        Application.Idle -= StartWatcher;
        if (stopping.IsCancellationRequested) return;
        if (openInstaller) OpenInstaller();

        watcher = Task.Run(async () =>
        {
            try
            {
                await EsoWatcher.RunAsync(updateAddonsOnStart, checkAlreadyRunning, () => !installerVisible, stopping.Token);
                return true;
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
            catch (Exception error) { UpdaterSettings.Log($"The ESO watcher stopped. {error.Message}"); }
            return false;
        });
        if (await watcher && !stopping.IsCancellationRequested) await StopAsync();
    }

    private void OpenInstaller()
    {
        if (stopping.IsCancellationRequested) return;
        try
        {
            if (installer is null || installer.IsDisposed)
            {
                installer = new InstallerForm(resume);
                resume = null;
                installer.VisibleChanged += (_, _) => installerVisible = installer.Visible;
                installer.Upgraded += async (_, _) => await StopAsync();
            }
            installer.Show();
            installer.WindowState = FormWindowState.Normal;
            installer.Activate();
        }
        catch (Exception error)
        {
            UpdaterSettings.Log(error.Message);
            MessageBox.Show(error.Message, trayIcon.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task StopAsync(bool restart = false)
    {
        if (stopping.IsCancellationRequested) return;
        openTimer.Stop();
        trayIcon.Visible = false;
        await stopping.CancelAsync();
        if (installer is { IsDisposed: false }) await installer.StopAsync();
        await watcher;
        try
        {
            if (restart && UpdaterSettings.IsRegisteredWatcher())
            {
                using var next = SelfUpdater.Start(SelfUpdater.ProcessPath, "--watch", "--restart");
            }
        }
        catch (Exception error)
        {
            UpdaterSettings.Log($"Could not restart the installer. {error.Message}");
            MessageBox.Show(error.Message, trayIcon.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { ExitThread(); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Application.Idle -= StartWatcher;
            trayIcon.Dispose();
            menu.Dispose();
            openTimer.Dispose();
            openRequest.Dispose();
            stopping.Dispose();
        }
        base.Dispose(disposing);
    }
}
