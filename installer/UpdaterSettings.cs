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
    internal static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
    private static readonly string SettingsFile = Path.Combine(DataDirectory, "settings.json");
    internal static readonly string LogFile = Path.Combine(DataDirectory, "updater.log");
    internal bool NeedsWatcher => AutoUpdate || ReportCrashes;
    internal bool UsesAutoDetection => AutoDetect ?? (AddOnsPath is null || EsoFolders.IsStandardAddOnsPath(AddOnsPath));

    internal string? ResolveAddOnsPath() => UsesAutoDetection ? EsoFolders.DetectAddOns() : AddOnsPath;

    internal static bool IsConfigured => File.Exists(SettingsFile);

    internal static UpdaterSettings Load()
    {
        if (!IsConfigured) return new UpdaterSettings(null, false, true);
        using var source = File.Open(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return JsonSerializer.Deserialize<UpdaterSettings>(source)
            ?? throw new InvalidDataException("The updater settings file is empty.");
    }

    internal void Apply()
    {
        Directory.CreateDirectory(DataDirectory);
        using var registrationLock = new Mutex(false, RegistrationMutex);
        AcquireRegistrationLock(registrationLock);
        try { ApplySettings(); }
        finally { registrationLock.ReleaseMutex(); }
    }

    private void ApplySettings()
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        var previous = Load();
        var registration = run.GetValue(AppName) as string;
        var installed = ReadResidentPath(registration);
        var installedVersion = installed is not null && File.Exists(installed) ? SelfUpdater.ReadVersion(installed) : null;
        var resident = !NeedsWatcher ? null
            : installedVersion >= SelfUpdater.CurrentVersion ? installed : SelfUpdater.StageCurrentInstaller();
        try
        {
            if (installedVersion < FirstSelfUpdatingInstaller && previous.AutoUpdate)
            {
                // Older watchers only stop in response to the preference, not a changed startup path.
                (previous with { AutoUpdate = false }).Save();
                using var watcher = new Mutex(false, WatcherMutex);
                if (!TryAcquire(watcher, TimeSpan.FromSeconds(40)))
                    throw new IOException("The previous updater is still busy. Run Install / Update again once it finishes.");
                watcher.ReleaseMutex();
            }
            Save();
            if (resident is null) run.DeleteValue(AppName, throwOnMissingValue: false);
            else RegisterWatcher(run, resident, registration);
        }
        catch
        {
            previous.Save();
            throw;
        }
    }

    internal static bool IsRegisteredWatcher()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        return IsCurrentProcess(ReadResidentPath(run?.GetValue(AppName) as string));
    }

    internal static bool ActivateUpgrade(string replacement, bool updateAddonsOnStart)
    {
        using var registrationLock = new Mutex(false, RegistrationMutex);
        AcquireRegistrationLock(registrationLock);
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            var registration = run.GetValue(AppName) as string;
            if (!Load().AutoUpdate || !IsCurrentProcess(ReadResidentPath(registration))) return false;
            RegisterWatcher(run, replacement, registration, updateAddonsOnStart);
            return true;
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

    private static void RegisterWatcher(RegistryKey run, string resident, string? previous, bool updateAddonsOnStart = false)
    {
        run.SetValue(AppName, $"\"{resident}{WatchArguments}");
        try
        {
            using var watcher = updateAddonsOnStart
                ? SelfUpdater.Start(resident, "--watch", "--update-addons")
                : SelfUpdater.Start(resident, "--watch");
        }
        catch
        {
            if (previous is null) run.DeleteValue(AppName, throwOnMissingValue: false);
            else run.SetValue(AppName, previous);
            throw;
        }
    }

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
            Directory.CreateDirectory(DataDirectory);
            File.AppendAllText(LogFile, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {message}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
