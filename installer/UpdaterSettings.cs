using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Win32;

namespace GeurtsESOBeastUI;

internal sealed record UpdaterSettings(string? AddOnsPath, bool AutoUpdate, bool? AutoDetect = null)
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "GeurtsESOBeastUI";
    private static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
    private static readonly string SettingsFile = Path.Combine(DataDirectory, "settings.json");
    internal static readonly string LogFile = Path.Combine(DataDirectory, "updater.log");
    internal bool UsesAutoDetection => AutoDetect ?? (AddOnsPath is null || EsoFolders.IsStandardAddOnsPath(AddOnsPath));

    internal string? ResolveAddOnsPath() => UsesAutoDetection ? EsoFolders.DetectAddOns() : AddOnsPath;

    internal static bool IsConfigured => File.Exists(SettingsFile);

    internal static UpdaterSettings Load() => IsConfigured
        ? JsonSerializer.Deserialize<UpdaterSettings>(File.ReadAllText(SettingsFile))
            ?? throw new InvalidDataException("The updater settings file is empty.")
        : new UpdaterSettings(null, false, true);

    internal void Apply()
    {
        Directory.CreateDirectory(DataDirectory);
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        string? resident = null;
        if (AutoUpdate)
        {
            var source = Environment.ProcessPath ?? throw new InvalidOperationException("The installer executable path is unavailable.");
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            resident = Path.Combine(DataDirectory, $"GeurtsESOBeastUISetup-{version}.exe");
            if (!File.Exists(resident))
            {
                var temporary = resident + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    File.Copy(source, temporary);
                    File.Move(temporary, resident, overwrite: false);
                }
                catch (IOException) when (File.Exists(resident)) { }
                finally
                {
                    File.Delete(temporary);
                }
            }
            run.SetValue(AppName, $"\"{resident}\" --watch");
        }
        else
        {
            run.DeleteValue(AppName, throwOnMissingValue: false);
        }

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

        if (resident is not null)
        {
            using var watcher = Process.Start(new ProcessStartInfo(resident, "--watch")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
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
