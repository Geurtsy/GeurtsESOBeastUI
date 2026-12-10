using System.Text.Json;
using Microsoft.Win32;

namespace GeurtsESOBeastUI;

internal sealed record UpdaterSettings(string? AddOnsPath, bool AutoUpdate, bool? AutoDetect = null, bool ReportCrashes = false)
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "GeurtsESOBeastUI";
    private const string WatchArguments = "\" --watch";
    private static readonly Version FirstSelfUpdatingInstaller = new(1, 0, 5, 0);
    internal const string WatcherMutex = @"Local\GeurtsESOBeastUI.UpdateWatcher";
    private const string RegistrationMutex = @"Local\GeurtsESOBeastUI.UpdateRegistration";
    private const string LogMutex = @"Local\GeurtsESOBeastUI.UpdaterLog";
    internal static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
    private static readonly string SettingsFile = Path.Combine(DataDirectory, "settings.json");
    internal static readonly string LogFile = Path.Combine(DataDirectory, "updater.log");
    internal bool UsesAutoDetection => AutoDetect ?? (AddOnsPath is null || EsoFolders.IsStandardAddOnsPath(AddOnsPath));

    internal string? ResolveAddOnsPath() => UsesAutoDetection ? EsoFolders.DetectAddOns() : AddOnsPath;

    internal static bool IsConfigured => File.Exists(SettingsFile);

    internal static UpdaterSettings Load() => Load(SettingsFile);

    private static UpdaterSettings Load(string path)
    {
        try
        {
            using var source = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<UpdaterSettings>(source)
                ?? throw new InvalidDataException("The updater settings file is empty.");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new UpdaterSettings(null, false, true);
        }
    }

    internal static UpdaterSettings? TryLoad(string? path = null)
    {
        try { return Load(path ?? SettingsFile); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    internal static UpdaterSettings? LoadForWatcher(string component, ref bool settingsUnavailable)
    {
        var settings = TryLoad();
        if (settings is null && !settingsUnavailable)
            Log($"{component} will retry when the ESOBeast settings file can be read.");
        if (settings is not null && settingsUnavailable)
            Log($"{component} can read ESOBeast settings again.");
        settingsUnavailable = settings is null;
        return settings;
    }

    internal void Apply()
    {
        Directory.CreateDirectory(DataDirectory);
        using var registrationLock = new Mutex(false, RegistrationMutex);
        AcquireRegistrationLock(registrationLock);
        try { Save(); }
        finally { registrationLock.ReleaseMutex(); }
    }

    internal static string RegisterInstaller()
    {
        Directory.CreateDirectory(DataDirectory);
        using var registrationLock = new Mutex(false, RegistrationMutex);
        AcquireRegistrationLock(registrationLock);
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            var installed = ReadResidentPath(run.GetValue(AppName) as string);
            var installedVersion = installed is not null && File.Exists(installed) ? SelfUpdater.ReadVersion(installed) : null;
            if (installedVersion >= SelfUpdater.CurrentVersion) return installed!;

            var resident = SelfUpdater.StageCurrentInstaller();
            var previous = Load();
            if (installedVersion < FirstSelfUpdatingInstaller && previous.AutoUpdate)
            {
                // Older watchers need the preference turned off before they release the mutex.
                (previous with { AutoUpdate = false }).Save();
                try
                {
                    using var watcher = new Mutex(false, WatcherMutex);
                    if (!TryAcquire(watcher, TimeSpan.FromSeconds(40)))
                        throw new IOException("The previous updater is still busy. Try reopening the installer once it finishes.");
                    watcher.ReleaseMutex();
                }
                finally { previous.Save(); }
            }
            SetStartupPath(run, resident);
            return resident;
        }
        finally { registrationLock.ReleaseMutex(); }
    }

    internal static void StartWatcher()
    {
        var resident = RegisterInstaller();
        using var watcher = SelfUpdater.Start(resident, "--watch");
    }

    internal static bool IsRegisteredWatcher()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        return IsCurrentProcess(ReadResidentPath(run?.GetValue(AppName) as string));
    }

    internal static bool ActivateUpgrade(string replacement, CancellationToken cancellationToken, bool requireAutoUpdate,
        params string[] arguments)
    {
        using var registrationLock = new Mutex(false, RegistrationMutex);
        AcquireRegistrationLock(registrationLock);
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            var registration = run.GetValue(AppName) as string;
            cancellationToken.ThrowIfCancellationRequested();
            if ((requireAutoUpdate && !Load().AutoUpdate) || !IsCurrentProcess(ReadResidentPath(registration))) return false;
            SetStartupPath(run, replacement);
            try
            {
                using var watcher = SelfUpdater.Start(replacement, arguments);
                return true;
            }
            catch
            {
                run.SetValue(AppName, registration!);
                throw;
            }
        }
        finally { registrationLock.ReleaseMutex(); }
    }

    private static bool IsCurrentProcess(string? path) =>
        string.Equals(path, SelfUpdater.ProcessPath, StringComparison.OrdinalIgnoreCase);

    private static string? ReadResidentPath(string? command)
    {
        if (command is null || !command.StartsWith('"') || !command.EndsWith(WatchArguments, StringComparison.Ordinal))
            return null;
        var path = command[1..^WatchArguments.Length];
        return string.Equals(Path.GetDirectoryName(path), DataDirectory, StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(path).StartsWith(SelfUpdater.ResidentPrefix, StringComparison.OrdinalIgnoreCase) &&
            Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private static void SetStartupPath(RegistryKey run, string resident) =>
        run.SetValue(AppName, $"\"{resident}{WatchArguments}");

    private static void AcquireRegistrationLock(Mutex mutex)
    {
        if (!TryAcquire(mutex, TimeSpan.FromSeconds(45)))
            throw new IOException("Another installer is saving the automatic update settings.");
    }

    internal static bool TryAcquire(Mutex mutex, TimeSpan timeout)
    {
        try { return mutex.WaitOne(timeout); }
        catch (AbandonedMutexException) { return true; }
    }

    private void Save()
    {
        var pending = SettingsFile + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(pending, JsonSerializer.Serialize(this));
            File.Move(pending, SettingsFile, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    internal static void Log(string message)
    {
        try
        {
            using var loggingLock = new Mutex(false, LogMutex);
            if (!TryAcquire(loggingLock, TimeSpan.FromSeconds(2))) return;
            try
            {
                Directory.CreateDirectory(DataDirectory);
                File.AppendAllText(LogFile, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {message}{Environment.NewLine}");
            }
            finally { loggingLock.ReleaseMutex(); }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
