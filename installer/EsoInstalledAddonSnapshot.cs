using System.Security.Cryptography;
using System.Text;

namespace GeurtsESOBeastUI;

internal sealed record EsoInstalledAddonSnapshot(string Addon, string Version, string CodeSha256,
    DateTime LatestWriteUtc)
{
    private const int ManifestLimit = 64 * 1024;
    private const int CodeLimit = 16 * 1024 * 1024;
    private const string VersionPrefix = "## Version:";

    internal static EsoInstalledAddonSnapshot? Read(string addOnsPath, string addon)
    {
        try
        {
            var directory = Path.Combine(addOnsPath, addon);
            var folder = new DirectoryInfo(directory);
            if (!folder.Exists || IsLink(folder)) return null;
            foreach (var extension in new[] { ".txt", ".addon" })
            {
                var candidate = new FileInfo(Path.Combine(directory, addon + extension));
                if (candidate.Exists && (IsLink(candidate) || candidate.Length > ManifestLimit)) return null;
            }

            var manifest = AddonInstaller.GetManifestPath(directory, addon);
            var (manifestBytes, manifestWrite) = ReadFile(manifest, ManifestLimit);
            using var manifestReader = new StreamReader(new MemoryStream(manifestBytes));
            var version = "";
            var entries = new List<string>();
            while (manifestReader.ReadLine() is { } line)
            {
                line = line.Trim();
                if (line.StartsWith(VersionPrefix, StringComparison.Ordinal))
                    version = line[VersionPrefix.Length..].Trim();
                else if (line.Length > 0 && line[0] is not ('#' or ';'))
                {
                    var extension = Path.GetExtension(line);
                    if (extension.Equals(".lua", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".xml", StringComparison.OrdinalIgnoreCase))
                        entries.Add(line);
                }
            }
            if (!System.Version.TryParse(version, out var parsed) || entries.Count == 0) return null;

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(SHA256.HashData(manifestBytes));
            var latestWrite = manifestWrite;
            var remaining = CodeLimit;
            var sources = new List<(string Path, DateTime Write)> { (manifest, manifestWrite) };
            foreach (var relative in entries)
            {
                var parts = relative.Split(['/', '\\']);
                if (parts.Any(part => part is "" or "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                    return null;
                var path = directory;
                foreach (var part in parts[..^1])
                {
                    path = Path.Combine(path, part);
                    var parent = new DirectoryInfo(path);
                    if (!parent.Exists || IsLink(parent)) return null;
                }
                var source = Path.Combine(path, parts[^1]);
                var (bytes, write) = ReadFile(source, remaining);
                remaining -= bytes.Length;
                hash.AppendData(Encoding.UTF8.GetBytes(string.Join('/', parts) + "\n"));
                hash.AppendData(SHA256.HashData(bytes));
                sources.Add((source, write));
                if (write > latestWrite) latestWrite = write;
            }
            if (sources.Any(file => File.GetLastWriteTimeUtc(file.Path) != file.Write)) return null;
            return new EsoInstalledAddonSnapshot(addon, parsed.ToString(), Convert.ToHexStringLower(hash.GetHashAndReset()), latestWrite);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static (byte[] Data, DateTime Write) ReadFile(string path, int limit)
    {
        var file = new FileInfo(path);
        if (!file.Exists || IsLink(file) || file.Length <= 0 || file.Length > limit)
            throw new IOException("Add-on snapshot source unavailable.");
        var data = new byte[(int)file.Length];
        var write = file.LastWriteTimeUtc;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length != data.Length) throw new IOException("Add-on snapshot source changed.");
        stream.ReadExactly(data);
        if (stream.Length != data.Length) throw new IOException("Add-on snapshot source changed.");
        return (data, write);
    }

    private static bool IsLink(FileSystemInfo info) => (info.Attributes & FileAttributes.ReparsePoint) != 0;
}
