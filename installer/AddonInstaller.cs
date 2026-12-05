using System.IO.Compression;

namespace GeurtsESOBeastUI;

internal sealed class AddonInstaller(GitHubReleases releases)
{
    internal const string Folder = "GeurtsWoodlandHUD";
    internal const string SettingsLibrary = "LibAddonMenu-2.0";
    private const string Manifest = Folder + ".addon";
    private const int LibraryVersion = 43;
    private const int MaxUncompressedBytes = 32 * 1024 * 1024;
    private const string LibrarySha256 = "3EF4870617B588784C0509C458577862E885E510D2A6683206C290DBD4F28C95";
    private static readonly Uri LibraryArchive = new("https://cdn.esoui.com/downloads/file7/LibAddonMenu-2.0r43.zip");
    private static readonly string[] RequiredFiles =
    [
        Manifest, "GeurtsWoodlandHUD.lua", "GeurtsSettingsMenu.lua", "Bindings.xml",
        "AttributeBars.dds", "ButtonBevel.dds",
    ];
    private static readonly string[] AdditionalFiles =
    [
        "GeurtsInteractionPanel.lua", "GeurtsLootLog.lua", "GeurtsPanelLayout.lua", "GeurtsQuestTracker.lua", "GeurtsQuestTravel.lua", "GeurtsQuickslots.lua",
        "IBMPlexMono-Medium.slug", "IBMPlexMono-OFL.txt",
        "MatrixPanel.dds", "README.txt",
    ];
    private static readonly string[] LibraryFiles =
    [
        SettingsLibrary + ".addon", "LibAddonMenu-2.0.lua", "LICENSE", "exampleoptions.lua",
        "controls/button.lua", "controls/checkbox.lua", "controls/colorpicker.lua", "controls/custom.lua",
        "controls/description.lua", "controls/divider.lua", "controls/dropdown.lua", "controls/editbox.lua",
        "controls/header.lua", "controls/iconpicker.lua", "controls/panel.lua", "controls/slider.lua",
        "controls/submenu.lua", "controls/texture.lua",
    ];

    internal static Version? GetInstalledVersion(string addOnsPath) =>
        ReadVersion(Path.Combine(addOnsPath, Folder, Manifest));

    internal static bool NeedsSettingsLibrary(string addOnsPath) =>
        ReadLibraryVersion(Path.Combine(addOnsPath, SettingsLibrary)) < LibraryVersion;

    internal async Task<UpdateResult> UpdateAsync(
        string addOnsPath, Release? release, CancellationToken cancellationToken)
    {
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(addOnsPath));
        if (!Path.GetFileName(parent).Equals("AddOns", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Select ESO's live AddOns folder.");

        release ??= await releases.GetLatestAsync(cancellationToken);
        Directory.CreateDirectory(parent);
        await using var updateLock = await AcquireLockAsync(parent, cancellationToken);
        RecoverPackage(parent, Folder);
        var installed = GetInstalledVersion(parent);
        if (installed is not null && installed >= release.Version)
        {
            var dependenciesInstalled = await EnsureSettingsLibraryAsync(parent, cancellationToken);
            return new UpdateResult(release, installed, false, dependenciesInstalled);
        }

        var data = await releases.DownloadAsync(release, cancellationToken);
        var installedLibrary = false;
        await ReplacePackageAsync(parent, Folder, async stage =>
        {
            ExtractAddon(data, stage, release.Version);
            installedLibrary = await EnsureSettingsLibraryAsync(parent, cancellationToken);
        }, cancellationToken);
        return new UpdateResult(release, release.Version, true, installedLibrary);
    }

    internal static void VerifyPackage(string archive, Version version)
    {
        var data = File.ReadAllBytes(archive);
        var stage = Directory.CreateTempSubdirectory("GeurtsESOBeastUI-");
        try
        {
            ExtractAddon(data, stage.FullName, version);
        }
        finally
        {
            stage.Delete(recursive: true);
        }
    }

    private static void ExtractAddon(byte[] data, string stage, Version version)
    {
        ExtractFiles(data, stage, Folder, RequiredFiles, AdditionalFiles);
        var manifest = Path.Combine(stage, Manifest);
        if (ReadVersion(manifest) != version)
            throw new InvalidDataException($"The version in the packaged manifest does not match v{version}.");
        if (!HasManifestFiles(stage, manifest))
            throw new InvalidDataException("The package is missing files listed in its add-on manifest.");
    }

    private async Task<bool> EnsureSettingsLibraryAsync(string parent, CancellationToken cancellationToken)
    {
        if (!NeedsSettingsLibrary(parent)) return false;
        RecoverPackage(parent, SettingsLibrary);
        if (!NeedsSettingsLibrary(parent)) return false;

        var data = await releases.DownloadVerifiedAsync(
            LibraryArchive, Convert.FromHexString(LibrarySha256), null, cancellationToken);
        await ReplacePackageAsync(parent, SettingsLibrary, stage =>
        {
            ExtractFiles(data, stage, SettingsLibrary, LibraryFiles);
            if (ReadLibraryVersion(stage) != LibraryVersion)
                throw new InvalidDataException("The settings library archive is incomplete or has an unexpected version.");
            return Task.CompletedTask;
        }, cancellationToken);
        return true;
    }

    private static string PreviousFolder(string folder) => "." + folder + ".previous";

    private static void RecoverPackage(string parent, string folder)
    {
        var destination = Path.Combine(parent, folder);
        var previous = Path.Combine(parent, PreviousFolder(folder));
        EnsureRegularDirectory(destination);
        EnsureRegularDirectory(previous);
        if (!Directory.Exists(destination) && Directory.Exists(previous))
            Directory.Move(previous, destination);
    }

    private static async Task ReplacePackageAsync(
        string parent, string folder, Func<string, Task> prepare, CancellationToken cancellationToken)
    {
        var destination = Path.Combine(parent, folder);
        var previous = Path.Combine(parent, PreviousFolder(folder));
        var stage = Path.Combine(parent, $".{folder}.stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        try
        {
            await prepare(stage);
            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination))
            {
                DeleteOwnedDirectory(parent, previous, folder);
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
        }
        finally
        {
            DeleteOwnedDirectory(parent, stage, folder);
        }
    }

    private static Version? ReadVersion(string manifestPath)
    {
        if (!File.Exists(manifestPath)) return null;
        const string prefix = "## Version:";
        var version = File.ReadLines(manifestPath).FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        return version is not null && Version.TryParse(version[prefix.Length..].Trim(), out var value) ? value : null;
    }

    private static int ReadLibraryVersion(string folder)
    {
        var manifest = Path.Combine(folder, SettingsLibrary + ".addon");
        if (!File.Exists(manifest)) manifest = Path.Combine(folder, SettingsLibrary + ".txt");
        if (!File.Exists(manifest)) return 0;
        var lines = File.ReadAllLines(manifest);
        const string prefix = "## AddOnVersion:";
        var line = lines.FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        if (line is null || !int.TryParse(line[prefix.Length..].Trim(), out var version)) return 0;
        return HasManifestFiles(folder, manifest) ? version : 0;
    }

    private static bool HasManifestFiles(string folder, string manifest)
    {
        var files = File.ReadLines(manifest).Select(line => line.Trim())
            .Where(line => line.Length > 0 && line[0] is not ('#' or ';')).ToArray();
        return files.Length > 0 && files.All(file => IsPresentInFolder(folder, file));
    }

    private static bool IsPresentInFolder(string folder, string file)
    {
        if (Path.IsPathRooted(file)) return false;
        try
        {
            var resolved = Path.GetFullPath(Path.Combine(folder, file));
            return resolved.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(resolved);
        }
        catch (ArgumentException)
        {
            return false;
        }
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

    private static void DeleteOwnedDirectory(string parent, string path, string folder)
    {
        if (!Directory.Exists(path)) return;
        var leaf = Path.GetFileName(path);
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), parent, StringComparison.OrdinalIgnoreCase) ||
            (leaf != PreviousFolder(folder) && !leaf.StartsWith($".{folder}.stage-", StringComparison.Ordinal)))
            throw new IOException("The update tried to clean up an unexpected folder.");
        EnsureRegularDirectory(path);
        Directory.Delete(path, true);
    }

    private static void ExtractFiles(byte[] data, string stage, string folder, string[] required, string[]? optional = null)
    {
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        var extracted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var prefix = folder + "/";
        long size = 0;
        var buffer = new byte[81920];
        foreach (var entry in zip.Entries)
        {
            var path = entry.FullName.Replace('\\', '/');
            if (path == prefix) continue;
            if (!path.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidDataException($"The ZIP must contain only the {folder} folder.");

            var file = path[prefix.Length..];
            if ((!required.Contains(file, StringComparer.Ordinal) && optional?.Contains(file, StringComparer.Ordinal) != true) ||
                !extracted.Add(file) || entry.Length <= 0 ||
                (size += entry.Length) > MaxUncompressedBytes)
                throw new InvalidDataException($"Unexpected or invalid package entry: {file}");

            var destination = Path.Combine(stage, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var source = entry.Open();
            using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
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

        if (required.Any(file => !extracted.Contains(file)))
            throw new InvalidDataException($"The package is missing required {folder} files.");
    }
}

internal sealed record UpdateResult(Release Release, Version Installed, bool Changed, bool DependencyInstalled)
{
    internal string? InstallMessage => (Changed, DependencyInstalled) switch
    {
        (true, true) => $"Installed v{Installed} and LibAddonMenu-2.0.",
        (true, false) => $"Installed v{Installed}.",
        (false, true) => "Installed LibAddonMenu-2.0.",
        _ => null,
    };
}
