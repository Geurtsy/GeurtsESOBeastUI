using System.IO.Compression;

namespace GeurtsESOBeastUI;

internal sealed class AddonInstaller(GitHubReleases releases)
{
    internal const string Folder = "GeurtsWoodlandHUD";
    private const string Manifest = Folder + ".addon";
    private const string Previous = "." + Folder + ".previous";
    private const int MaxUncompressedBytes = 32 * 1024 * 1024;
    private static readonly string[] RequiredFiles =
    [
        Manifest, "GeurtsWoodlandHUD.lua", "GeurtsSettingsMenu.lua", "Bindings.xml",
        "AttributeBars.dds", "ButtonBevel.dds",
    ];

    internal static Version? GetInstalledVersion(string addOnsPath) =>
        ReadVersion(Path.Combine(addOnsPath, Folder, Manifest));

    internal async Task<UpdateResult> UpdateAsync(
        string addOnsPath, Release? release, CancellationToken cancellationToken)
    {
        var parent = Path.GetFullPath(addOnsPath);
        if (!Path.GetFileName(Path.TrimEndingDirectorySeparator(parent)).Equals("AddOns", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Select ESO's live AddOns folder.");

        release ??= await releases.GetLatestAsync(cancellationToken);
        Directory.CreateDirectory(parent);
        await using var updateLock = await AcquireLockAsync(parent, cancellationToken);
        var destination = Path.Combine(parent, Folder);
        var previous = Path.Combine(parent, Previous);
        EnsureRegularDirectory(destination);
        EnsureRegularDirectory(previous);
        if (!Directory.Exists(destination) && Directory.Exists(previous))
            Directory.Move(previous, destination);

        var installed = GetInstalledVersion(parent);
        if (installed is not null && installed >= release.Version)
            return new UpdateResult(release, installed, false);

        var data = await releases.DownloadAsync(release, cancellationToken);
        var stage = Path.Combine(parent, $".{Folder}.stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        try
        {
            ExtractPackage(data, stage, release.Version);
            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination))
            {
                DeleteOwnedDirectory(parent, previous);
                Directory.Move(destination, previous);
            }

            try
            {
                Directory.Move(stage, destination);
            }
            catch
            {
                if (!Directory.Exists(destination) && Directory.Exists(previous))
                    Directory.Move(previous, destination);
                throw;
            }
            return new UpdateResult(release, release.Version, true);
        }
        finally
        {
            DeleteOwnedDirectory(parent, stage);
        }
    }

    private static Version? ReadVersion(string manifestPath)
    {
        if (!File.Exists(manifestPath)) return null;
        const string prefix = "## Version:";
        var version = File.ReadLines(manifestPath).FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        return version is not null && Version.TryParse(version[prefix.Length..].Trim(), out var value) ? value : null;
    }

    private static async Task<FileStream> AcquireLockAsync(string parent, CancellationToken cancellationToken)
    {
        var path = Path.Combine(parent, $".{Folder}.update.lock");
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < 50)
            {
                await Task.Delay(200, cancellationToken);
            }
        }
    }

    private static void EnsureRegularDirectory(string path)
    {
        if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"The add-on folder is a link or junction and cannot be replaced: {path}");
    }

    private static void DeleteOwnedDirectory(string parent, string path)
    {
        if (!Directory.Exists(path)) return;
        var leaf = Path.GetFileName(path);
        var canonical = Path.GetFullPath(path);
        if (!string.Equals(Path.GetDirectoryName(canonical), Path.TrimEndingDirectorySeparator(parent), StringComparison.OrdinalIgnoreCase) ||
            (leaf != Previous && !leaf.StartsWith($".{Folder}.stage-", StringComparison.Ordinal)))
            throw new IOException("The update tried to clean up an unexpected folder.");
        EnsureRegularDirectory(path);
        Directory.Delete(path, true);
    }

    private static void ExtractPackage(byte[] data, string stage, Version expectedVersion)
    {
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        var extracted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long size = 0;
        foreach (var entry in zip.Entries)
        {
            var path = entry.FullName.Replace('\\', '/');
            if (path == Folder + "/") continue;
            if (!path.StartsWith(Folder + "/", StringComparison.Ordinal))
                throw new InvalidDataException("The ZIP must contain only the GeurtsWoodlandHUD folder.");

            var file = path[(Folder.Length + 1)..];
            if ((!RequiredFiles.Contains(file, StringComparer.Ordinal) && file != "README.txt") ||
                !extracted.Add(file) || entry.Length <= 0 ||
                (size += entry.Length) > MaxUncompressedBytes)
                throw new InvalidDataException($"Unexpected or invalid package entry: {file}");

            using var source = entry.Open();
            using var target = new FileStream(Path.Combine(stage, file), FileMode.CreateNew, FileAccess.Write);
            var buffer = new byte[81920];
            int read;
            while ((read = source.Read(buffer)) > 0)
            {
                if (target.Length + read > entry.Length)
                    throw new InvalidDataException($"Package entry exceeds its declared length: {file}");
                target.Write(buffer, 0, read);
            }
            if (target.Length != entry.Length)
                throw new InvalidDataException($"Package entry has an incorrect length: {file}");
        }

        if (RequiredFiles.Any(file => !extracted.Contains(file)))
            throw new InvalidDataException("The package is missing one or more required add-on files.");
        if (ReadVersion(Path.Combine(stage, Manifest)) != expectedVersion)
            throw new InvalidDataException("The version in the packaged manifest does not match the GitHub release.");
    }
}

internal sealed record UpdateResult(Release Release, Version Installed, bool Changed);
