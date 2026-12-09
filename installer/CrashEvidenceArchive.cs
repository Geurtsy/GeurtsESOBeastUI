using System.Globalization;
using System.Text.Json;

namespace GeurtsESOBeastUI;

internal static class CrashEvidenceArchive
{
    private const string BundleFormat = "yyyyMMdd-HHmmss.fff";
    private const string ExitRecord = "process-exit.json";
    private const int BundleLimit = 12;
    private const int DumpLimit = 64 * 1024 * 1024;
    private const int LogLimit = 8 * 1024 * 1024;
    private static readonly (string Path, bool RetainTail)[] SessionFiles =
    [
        (Path.Combine("Logs", "interface.log"), true),
        (Path.Combine("Logs", "client.log"), true),
        (Path.Combine("SavedVariables", "LibDebugLogger.lua"), false),
    ];

    internal static int Capture(string? addOnsPath, DateTimeOffset occurredAt, string archiveRoot, EsoProcessExit? exit = null)
    {
        var bundle = Path.Combine(archiveRoot, occurredAt.UtcDateTime.ToString(BundleFormat, CultureInfo.InvariantCulture));
        var written = exit is { } observed && WriteProcessExit(bundle, observed) ? 1 : 0;
        written += CaptureSessionFiles(addOnsPath, (exit?.OccurredAt ?? occurredAt).UtcDateTime, bundle);
        if (written > 0) PruneBundles(archiveRoot);
        return written;
    }

    private static int CaptureSessionFiles(string? addOnsPath, DateTime utc, string bundle)
    {
        if (addOnsPath is null || !string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(addOnsPath)),
            "AddOns", StringComparison.OrdinalIgnoreCase)) return 0;

        var profile = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(addOnsPath));
        if (profile is null || !File.Exists(Path.Combine(profile, "UserSettings.txt"))) return 0;

        var written = 0;
        var errors = Path.Combine(profile, "Errors");
        if (Directory.Exists(errors))
        {
            var recent = new DirectoryInfo(errors).EnumerateFiles()
                .Where(file => IsReporterFile(file) && InTimeRange(file, utc.AddSeconds(-15), utc.AddSeconds(10)))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Take(4);
            foreach (var file in recent)
            {
                var target = Path.Combine(bundle, file.Name);
                if (CopySnapshot(file, target, DumpLimit)) written++;
            }
        }

        foreach (var (relative, retainTail) in SessionFiles)
        {
            var file = new FileInfo(Path.Combine(profile, relative));
            // The active client replaces these logs when it restarts.
            if (file.Exists && InTimeRange(file, utc.AddHours(-4), utc)
                && CopySnapshot(file, Path.Combine(bundle, file.Name), LogLimit, retainTail))
                written++;
        }

        return written;
    }

    private static bool WriteProcessExit(string bundle, EsoProcessExit exit)
    {
        var target = Path.Combine(bundle, ExitRecord);
        if (File.Exists(target)) return false;

        Directory.CreateDirectory(bundle);
        var temporary = target + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(stream, new
                {
                    exit.ProcessId,
                    exit.StartedAt,
                    exit.OccurredAt,
                    exit.ExitCode,
                    ExitCodeHex = $"0x{unchecked((uint)exit.ExitCode):X8}"
                });
            File.Move(temporary, target);
            return true;
        }
        catch (IOException) when (File.Exists(target)) { return false; }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool IsReporterFile(FileInfo file) =>
        (file.Extension.Equals(".dmp", StringComparison.OrdinalIgnoreCase)
            || file.Extension.Equals(".extra", StringComparison.OrdinalIgnoreCase))
        && Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "D", out _);

    private static bool InTimeRange(FileInfo file, DateTime start, DateTime end) =>
        file.LastWriteTimeUtc >= start && file.LastWriteTimeUtc <= end;

    private static string TailPath(string path) => Path.ChangeExtension(path, ".tail.log");

    private static bool CopySnapshot(FileInfo file, string target, long limit, bool retainTail = false)
    {
        string? temporary = null;
        try
        {
            if (File.Exists(target) || (retainTail && File.Exists(TailPath(target)))
                || (file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            var length = file.Length;
            var copyTail = length > limit;
            if (length <= 0 || (copyTail && !retainTail)) return false;
            if (copyTail) target = TailPath(target);
            var writtenAt = file.LastWriteTimeUtc;
            using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (input.Length != length) return false;
            if (copyTail) input.Position = length - limit;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            temporary = target + $".{Guid.NewGuid():N}.tmp";
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                Span<byte> bytes = stackalloc byte[32 * 1024];
                var remaining = length - input.Position;
                while (remaining > 0)
                {
                    var count = input.Read(bytes[..(int)Math.Min(bytes.Length, remaining)]);
                    if (count == 0) return false;
                    output.Write(bytes[..count]);
                    remaining -= count;
                }
            }
            if (input.Length != length || (File.Exists(file.FullName) && File.GetLastWriteTimeUtc(file.FullName) != writtenAt))
                return false;
            File.SetLastWriteTimeUtc(temporary, writtenAt);
            File.Move(temporary, target);
            temporary = null;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static void PruneBundles(string archiveRoot)
    {
        var expired = new DirectoryInfo(archiveRoot).EnumerateDirectories()
            .Where(directory => (directory.Attributes & FileAttributes.ReparsePoint) == 0
                && DateTime.TryParseExact(directory.Name, BundleFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            .OrderByDescending(directory => directory.Name, StringComparer.Ordinal)
            .Skip(BundleLimit);
        foreach (var directory in expired)
        {
            try
            {
                foreach (var file in directory.EnumerateFiles())
                {
                    if (file.Name.Equals(ExitRecord, StringComparison.OrdinalIgnoreCase)
                        || IsReporterFile(file) || SessionFiles.Any(source =>
                        string.Equals(Path.GetFileName(source.Path), file.Name, StringComparison.OrdinalIgnoreCase)
                        || (source.RetainTail && string.Equals(Path.GetFileName(TailPath(source.Path)),
                            file.Name, StringComparison.OrdinalIgnoreCase))))
                        file.Delete();
                }
                directory.Delete();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
