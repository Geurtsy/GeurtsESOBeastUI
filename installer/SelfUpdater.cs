using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;

namespace GeurtsESOBeastUI;

internal sealed class SelfUpdater(GitHubReleases releases)
{
    internal const string ResidentPrefix = "GeurtsESOBeastUISetup-";
    internal static readonly Version CurrentVersion = Assembly.GetExecutingAssembly().GetName().Version!;

    internal async Task<string?> StageUpdateAsync(Release release, CancellationToken cancellationToken)
    {
        try
        {
            var update = await releases.GetInstallerUpdateAsync(release, CurrentVersion, cancellationToken);
            if (update is null) return null;

            var path = ResidentPath(update.Version, update.Executable.Digest);
            Directory.CreateDirectory(UpdaterSettings.DataDirectory);
            if (!HasDigest(path, update.Executable.Digest))
            {
                var temporary = path + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    await releases.DownloadInstallerAsync(update.Executable, temporary, cancellationToken);
                    if (ReadVersion(temporary) != update.Version)
                        throw new InvalidDataException("The installer executable does not match the published version.");
                    cancellationToken.ThrowIfCancellationRequested();
                    PublishFile(temporary, path, update.Executable.Digest);
                }
                finally
                {
                    File.Delete(temporary);
                }
            }
            if (ReadVersion(path) != update.Version)
                throw new InvalidDataException("The staged installer has an unexpected version.");
            return path;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            error is IOException or HttpRequestException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
        {
            UpdaterSettings.Log($"Installer update failed. {error.Message}");
            return null;
        }
    }

    internal static string ProcessPath => Environment.ProcessPath
        ?? throw new InvalidOperationException("The installer executable path is unavailable.");

    internal static string StageCurrentInstaller()
    {
        var source = ProcessPath;
        using var stream = File.OpenRead(source);
        var digest = SHA256.HashData(stream);
        var path = ResidentPath(CurrentVersion, digest);
        if (HasDigest(path, digest)) return path;
        stream.Position = 0;

        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var copy = File.Create(temporary))
                stream.CopyTo(copy, 81920);
            PublishFile(temporary, path, digest);
            return path;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static Version ReadVersion(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
    }

    internal static Process Start(string path, params string[] arguments)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new IOException("Windows could not start the installer.");
    }

    private static string ResidentPath(Version version, byte[] digest) => Path.Combine(
        UpdaterSettings.DataDirectory, $"{ResidentPrefix}{version}-{Convert.ToHexString(digest.AsSpan(0, 8))}.exe");

    private static bool HasDigest(string path, byte[] digest)
    {
        if (!File.Exists(path)) return false;
        using var stream = File.OpenRead(path);
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream), digest);
    }

    private static void PublishFile(string temporary, string path, byte[] digest)
    {
        try
        {
            File.Move(temporary, path, overwrite: true);
        }
        catch (IOException) when (HasDigest(path, digest))
        {
            // Another process has already installed the same verified executable.
        }
    }
}
