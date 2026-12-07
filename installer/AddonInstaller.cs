using System.IO.Compression;

namespace GeurtsESOBeastUI;

internal sealed class AddonInstaller(GitHubReleases releases)
{
    internal const string Folder = "GeurtsWoodlandHUD";
    internal const string Minimap = "GeurtsESOBeastMinimap";
    internal const string BuildSnapshot = "GeurtsBuildSnapshot";
    internal const string SettingsLibrary = "LibAddonMenu-2.0";
    private const string DiagnosticsFile = "GeurtsESOBeastLog.lua";
    private const string MatrixFont = "IBMPlexMono-Medium.slug";
    private const string MatrixTexture = "MatrixPanel.dds";
    private const int LibraryVersion = 43;
    private const int MaxUncompressedBytes = 32 * 1024 * 1024;
    private const string LibrarySha256 = "3EF4870617B588784C0509C458577862E885E510D2A6683206C290DBD4F28C95";
    private static readonly Uri LibraryArchive = new("https://cdn.esoui.com/downloads/file7/LibAddonMenu-2.0r43.zip");
    private static readonly Version MatrixFontVersion = new(1, 0, 62);
    private static readonly Version MatrixTextureVersion = new(1, 0, 67);
    private static readonly string[] HudFiles =
    [
        "GeurtsWoodlandHUD.lua", "GeurtsSettingsMenu.lua", "Bindings.xml",
        "AttributeBars.dds", "ButtonBevel.dds",
    ];
    private static readonly string[] HudFilesWithFont = [.. HudFiles, MatrixFont];
    private static readonly string[] HudFilesWithMatrix = [.. HudFilesWithFont, MatrixTexture];
    private static readonly string[] AdditionalFiles =
    [
        "GeurtsBoons.lua", "GeurtsChatBox.lua", "GeurtsCombatChat.lua", "GeurtsConsumables.lua", "GeurtsDeathRecap.lua", "GeurtsEquipmentRepair.lua", "GeurtsModeLayout.lua",
        "GeurtsHeavyAttack.lua", "GeurtsInteractionPanel.lua", "GeurtsLootLog.lua", "GeurtsPanelLayout.lua",
        "GeurtsQuestTracker.lua", "GeurtsQuestTravel.lua", "GeurtsQuickslots.lua",
        "GeurtsWoodlandHUDNamespace.lua", "HeavyAttackRing.dds", MatrixFont, "IBMPlexMono-OFL.txt",
        MatrixTexture, "README.txt", DiagnosticsFile,
    ];
    private static readonly string[] MinimapFiles =
    [
        Minimap + ".lua", "MinimapFrame.lua", "QuestMarkers.lua", "QuestOffers.lua",
        "QuestWorldGuide.lua", "IBMPlexMono-Medium.slug", "IBMPlexMono-OFL.txt", "MapCornerCutouts.dds",
        "MatrixPanel.dds", "POIFrame.dds", "PlayerChevron.dds", "QuestAvailable.dds", "QuestAvailableBlue.dds",
        "QuestDiamond.dds", "QuestDoorGreen.dds", "QuestDoorRed.dds", "QuestDoorYellow.dds", "QuestReticleGreen.dds",
        "QuestReticleRed.dds", "QuestReticleYellow.dds", "QuestWorldGreen.dds", "QuestWorldRed.dds",
        "QuestWorldYellow.dds", "WaypointDiamond.dds", "WaypointSquare.dds",
    ];
    private static readonly string[] SnapshotFiles =
    [
        BuildSnapshot + ".lua", "GeurtsSettingsMenu.lua",
    ];
    private static readonly string[] CompanionAdditionalFiles = [DiagnosticsFile, "README.txt"];
    private static readonly string[] MinimapAdditionalFiles = [.. CompanionAdditionalFiles, "WalkableRoutes.lua"];
    private static readonly string[] LibraryFiles =
    [
        SettingsLibrary + ".addon", "LibAddonMenu-2.0.lua", "LICENSE", "exampleoptions.lua",
        "controls/button.lua", "controls/checkbox.lua", "controls/colorpicker.lua", "controls/custom.lua",
        "controls/description.lua", "controls/divider.lua", "controls/dropdown.lua", "controls/editbox.lua",
        "controls/header.lua", "controls/iconpicker.lua", "controls/panel.lua", "controls/slider.lua",
        "controls/submenu.lua", "controls/texture.lua",
    ];

    internal static Version? GetInstalledVersion(string addOnsPath) =>
        ReadVersion(GetManifestPath(Path.Combine(addOnsPath, Folder), Folder));

    internal static string GetManifestPath(string directory, string folder)
    {
        var desktopManifest = Path.Combine(directory, folder + ".txt");
        var legacyManifest = Path.Combine(directory, folder + ".addon");
        var desktopVersion = ReadVersion(desktopManifest);
        var legacyVersion = ReadVersion(legacyManifest);
        return legacyVersion is not null && (desktopVersion is null || legacyVersion > desktopVersion)
            ? legacyManifest
            : desktopManifest;
    }

    internal static bool NeedsSettingsLibrary(string addOnsPath) =>
        ReadLibraryVersion(Path.Combine(addOnsPath, SettingsLibrary)) < LibraryVersion;

    internal static bool NeedsAddonUpdate(string addOnsPath, Release release) =>
        release.Packages.Any(package => NeedsAddonUpdate(addOnsPath, package));

    private static bool NeedsAddonUpdate(string addOnsPath, AddonPackage package)
    {
        var directory = Path.Combine(addOnsPath, package.Folder);
        var manifest = GetManifestPath(directory, package.Folder);
        var installed = ReadVersion(manifest);
        if (installed is null || installed < package.Version) return true;
        return installed == package.Version &&
            (!HasManifestFiles(directory, manifest, requireContent: true) || !HasRequiredFiles(directory, package.Folder, installed));
    }

    private static string GetAddOnsDirectory(string addOnsPath)
    {
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(addOnsPath));
        if (!Path.GetFileName(parent).Equals("AddOns", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Select ESO's live AddOns folder.");
        return parent;
    }

    internal async Task<(Release? Release, string RecoveryMessage)> GetReleaseOrRestoreHudAsync(
        string addOnsPath, CancellationToken cancellationToken)
    {
        try
        {
            return (await releases.GetLatestAsync(cancellationToken), "");
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
            && (error is HttpRequestException or OperationCanceledException))
        {
            var parent = GetAddOnsDirectory(addOnsPath);
            if (!Directory.Exists(parent)) throw;
            await using var updateLock = await AcquireLockAsync(parent, cancellationToken);
            var restored = false;
            await RetryFileAccessAsync(() => restored = RecoverPackage(parent, Folder), cancellationToken);
            if (!restored) throw;
            var version = GetInstalledVersion(parent);
            var message = version is null ? "Restored the ESO Beast HUD backup." : $"Restored the ESO Beast HUD backup (v{version}).";
            return (null, message + " GitHub could not be reached.");
        }
    }

    internal async Task<UpdateResult> UpdateAsync(
        string addOnsPath, Release release, CancellationToken cancellationToken)
    {
        var parent = GetAddOnsDirectory(addOnsPath);
        UpdaterSettings.Log($"Installer update requested for suite v{release.Version}.");
        try
        {
            Directory.CreateDirectory(parent);
            await using var updateLock = await AcquireLockAsync(parent, cancellationToken);
            return await InstallReleaseAsync(parent, release, cancellationToken);
        }
        catch (Exception error) when (IsFileAccessError(error))
        {
            throw new AddonAccessException(parent, error);
        }
    }

    private async Task<UpdateResult> InstallReleaseAsync(
        string parent, Release release, CancellationToken cancellationToken)
    {
        var staged = new List<StagedPackage>();
        try
        {
            foreach (var package in release.Packages)
                await RetryFileAccessAsync(() => RecoverPackage(parent, package.Folder), cancellationToken);

            await StageSettingsLibraryAsync(parent, staged, cancellationToken);
            foreach (var package in release.Packages)
            {
                if (!NeedsAddonUpdate(parent, package))
                {
                    UpdaterSettings.Log($"Package {package.Folder} v{package.Version} is current.");
                    continue;
                }

                UpdaterSettings.Log($"Downloading package {package.Folder} v{package.Version}.");
                var data = await releases.DownloadAsync(package.Asset, cancellationToken);
                var name = package.Folder switch
                {
                    Folder => "ESO Beast UI",
                    Minimap => "Minimap",
                    BuildSnapshot => "Build Snapshot",
                    _ => package.Folder,
                };
                StagePackage(parent, package.Folder, $"{name} v{package.Version}", staged,
                    stage => ExtractAddon(data, stage, package.Folder, package.Version));
                UpdaterSettings.Log($"Verified package {package.Folder} v{package.Version}.");
            }

            // Finish verifying the suite before replacing any installed files.
            await CommitStagedPackagesAsync(parent, staged, cancellationToken);

            return new UpdateResult(GetInstalledVersion(parent) ?? release.Version,
                staged.Select(package => package.Label).ToArray());
        }
        finally
        {
            foreach (var package in staged)
            {
                try { DeleteOwnedDirectory(parent, package.Stage, package.Folder); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    UpdaterSettings.Log($"Could not clean up the {package.Folder} staging folder. {error.Message}");
                }
            }
        }
    }

    internal static void VerifyPackage(string archive, Version version, string folder = Folder)
    {
        var data = File.ReadAllBytes(archive);
        var stage = Directory.CreateTempSubdirectory("GeurtsESOBeastUI-");
        try
        {
            ExtractAddon(data, stage.FullName, folder, version);
        }
        finally
        {
            stage.Delete(recursive: true);
        }
    }

    private static string[] GetRequiredFiles(string folder, Version version) => folder switch
    {
        Folder when version >= MatrixTextureVersion => HudFilesWithMatrix,
        Folder when version >= MatrixFontVersion => HudFilesWithFont,
        Folder => HudFiles,
        Minimap => MinimapFiles,
        BuildSnapshot => SnapshotFiles,
        _ => throw new InvalidDataException($"Unknown add-on package: {folder}"),
    };

    private static void ExtractAddon(byte[] data, string stage, string folder, Version version)
    {
        var optional = folder switch
        {
            Folder => AdditionalFiles,
            Minimap => MinimapAdditionalFiles,
            _ => CompanionAdditionalFiles,
        };
        ExtractFiles(data, stage, folder, GetRequiredFiles(folder, version), [.. optional, folder + ".txt", folder + ".addon"]);
        if (File.Exists(Path.Combine(stage, folder + ".txt")) && File.Exists(Path.Combine(stage, folder + ".addon")))
            throw new InvalidDataException($"The {folder} package contains two manifests.");
        var manifest = GetManifestPath(stage, folder);
        if (ReadVersion(manifest) != version)
            throw new InvalidDataException($"The {folder} manifest does not match v{version}.");
        if (!HasManifestFiles(stage, manifest))
            throw new InvalidDataException($"The {folder} package is missing files listed in its manifest.");
    }

    private async Task StageSettingsLibraryAsync(
        string parent, List<StagedPackage> staged, CancellationToken cancellationToken)
    {
        if (!NeedsSettingsLibrary(parent)) return;
        await RetryFileAccessAsync(() => RecoverPackage(parent, SettingsLibrary), cancellationToken);
        if (!NeedsSettingsLibrary(parent)) return;

        var data = await releases.DownloadVerifiedAsync(
            LibraryArchive, Convert.FromHexString(LibrarySha256), null, cancellationToken);
        StagePackage(parent, SettingsLibrary, SettingsLibrary, staged, stage =>
        {
            ExtractFiles(data, stage, SettingsLibrary, LibraryFiles);
            if (ReadLibraryVersion(stage) != LibraryVersion)
                throw new InvalidDataException("The settings library archive is incomplete or has an unexpected version.");
        });
    }

    private static string PreviousFolder(string folder) => "." + folder + ".previous";

    private static bool IsVersionedBackup(string name, string folder)
    {
        var prefix = PreviousFolder(folder) + "-";
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var suffix = name.AsSpan(prefix.Length);
        return suffix.Length == 52 && suffix[19] == '-' && long.TryParse(suffix[..19], out _) &&
            Guid.TryParseExact(suffix[20..], "N", out _);
    }

    private static IEnumerable<string> VersionedBackups(string parent, string folder) =>
        Directory.EnumerateDirectories(parent, PreviousFolder(folder) + "-*")
            .Where(path => IsVersionedBackup(Path.GetFileName(path), folder));

    private static bool RecoverPackage(string parent, string folder)
    {
        var destination = Path.Combine(parent, folder);
        EnsureRegularDirectory(destination);
        if (Directory.Exists(destination)) return false;

        var backups = VersionedBackups(parent, folder).OrderDescending(StringComparer.Ordinal)
            .Append(Path.Combine(parent, PreviousFolder(folder)));
        foreach (var previous in backups)
        {
            if (!Directory.Exists(previous)) continue;
            try
            {
                EnsureRegularDirectory(previous);
                if (!IsCompleteBackup(previous, folder))
                {
                    UpdaterSettings.Log($"Skipped an incomplete {folder} backup.");
                    continue;
                }
                Directory.Move(previous, destination);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                UpdaterSettings.Log($"Could not restore a {folder} backup. {error.Message}");
            }
        }
        return false;
    }

    private static bool IsCompleteBackup(string directory, string folder)
    {
        if (folder == SettingsLibrary) return ReadLibraryVersion(directory) > 0;
        var manifest = GetManifestPath(directory, folder);
        var version = ReadVersion(manifest);
        return version is not null
            && HasFileContent(Path.Combine(directory, folder + ".lua"))
            && HasManifestFiles(directory, manifest, requireContent: true)
            && (folder != Folder || version < MatrixFontVersion || HasRequiredFiles(directory, folder, version));
    }

    private sealed record StagedPackage(string Folder, string Label, string Stage, string Destination, string Previous);

    private static void StagePackage(
        string parent, string folder, string label, List<StagedPackage> staged, Action<string> prepare)
    {
        var stage = Path.Combine(parent, $".{folder}.stage-{Guid.NewGuid():N}");
        var destination = Path.Combine(parent, folder);
        var previous = Path.Combine(parent, $"{PreviousFolder(folder)}-{DateTime.UtcNow.Ticks:D19}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        staged.Add(new StagedPackage(folder, label, stage, destination, previous));
        prepare(stage);
    }

    private static async Task CommitStagedPackagesAsync(
        string parent, List<StagedPackage> staged, CancellationToken cancellationToken)
    {
        var committed = new List<(StagedPackage Package, bool HadPrevious)>();
        try
        {
            foreach (var package in staged)
            {
                var hadPrevious = false;
                await RetryFileAccessAsync(() =>
                {
                    RecoverPackage(parent, package.Folder);
                    hadPrevious = ReplaceDirectory(package.Destination, package.Stage, package.Previous);
                }, cancellationToken);
                committed.Add((package, hadPrevious));
            }
        }
        catch
        {
            // Undo completed replacements while the update lock is still held, even on cancellation.
            for (var i = committed.Count - 1; i >= 0; i--)
            {
                var (package, hadPrevious) = committed[i];
                try
                {
                    await RetryFileAccessAsync(() =>
                    {
                        EnsureRegularDirectory(package.Destination);
                        if (hadPrevious) EnsureRegularDirectory(package.Previous);
                        ReplaceDirectory(package.Destination, hadPrevious ? package.Previous : null, package.Stage);
                    }, CancellationToken.None);
                    UpdaterSettings.Log($"Rolled back the {package.Folder} replacement.");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    UpdaterSettings.Log($"Could not roll back {package.Folder}. {error.Message}");
                }
            }
            throw;
        }

        foreach (var (package, hadPrevious) in committed)
        {
            if (hadPrevious) PruneBackups(parent, package.Folder, package.Previous);
            UpdaterSettings.Log($"Installed {package.Label}.");
        }
    }

    private static bool ReplaceDirectory(string destination, string? replacement, string backup)
    {
        var hadDestination = Directory.Exists(destination);
        if (hadDestination)
            Directory.Move(destination, backup);

        try
        {
            if (replacement is not null) Directory.Move(replacement, destination);
        }
        catch
        {
            if (hadDestination && !Directory.Exists(destination) && Directory.Exists(backup))
                Directory.Move(backup, destination);
            throw;
        }
        return hadDestination;
    }

    private static void PruneBackups(string parent, string folder, string currentBackup)
    {
        try
        {
            var backups = VersionedBackups(parent, folder)
                .Where(path => !string.Equals(path, currentBackup, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (backups.Length == 0) return;

            // Repair can back up a damaged installation. Keep the last usable fallback as well.
            EnsureRegularDirectory(currentBackup);
            var fallback = IsCompleteBackup(currentBackup, folder) ? null
                : backups.OrderDescending(StringComparer.Ordinal).FirstOrDefault(path =>
                {
                    EnsureRegularDirectory(path);
                    return IsCompleteBackup(path, folder);
                });
            foreach (var path in backups)
            {
                if (string.Equals(path, fallback, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    DeleteOwnedDirectory(parent, path, folder);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    UpdaterSettings.Log($"Kept an older {folder} backup. {error.Message}");
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            UpdaterSettings.Log($"Could not review older {folder} backups. {error.Message}");
        }
    }

    private static bool IsFileAccessError(Exception error) => error is UnauthorizedAccessException ||
        error is IOException && (error.HResult & 0xffff) is 5 or 32 or 33;

    private static async Task RetryFileAccessAsync(Action operation, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                operation();
                return;
            }
            catch (Exception error) when (attempt < 8 && IsFileAccessError(error))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            }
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

    private static bool HasManifestFiles(string folder, string manifest, bool requireContent = false)
    {
        var files = File.ReadLines(manifest).Select(line => line.Trim())
            .Where(line => line.Length > 0 && line[0] is not ('#' or ';')).ToArray();
        return files.Length > 0 && files.All(file => IsPresentInFolder(folder, file, requireContent));
    }

    private static bool HasRequiredFiles(string directory, string folder, Version version) =>
        GetRequiredFiles(folder, version).All(file => HasFileContent(Path.Combine(directory, file)));

    private static bool HasFileContent(string path)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length > 0;
    }

    private static bool IsPresentInFolder(string folder, string file, bool requireContent)
    {
        if (Path.IsPathRooted(file)) return false;
        try
        {
            var resolved = Path.GetFullPath(Path.Combine(folder, file));
            return resolved.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                (requireContent ? HasFileContent(resolved) : File.Exists(resolved));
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
            catch (Exception error) when (attempt < 50 && IsFileAccessError(error))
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
            (!IsVersionedBackup(leaf, folder) && !leaf.StartsWith($".{folder}.stage-", StringComparison.Ordinal)))
            throw new IOException("The update tried to clean up an unexpected folder.");
        EnsureRegularDirectory(path);
        var entries = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var file in Directory.EnumerateFiles(path, "*", entries))
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        }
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

internal sealed class AddonAccessException(string folder, Exception inner) : IOException(
    $"Windows blocked access to {folder}. Close ESO or another app using the folder, or choose a writable AddOns folder. {inner.Message}", inner);

internal sealed record UpdateResult(Version Installed, IReadOnlyList<string> InstalledAddons)
{
    internal string? InstallMessage => InstalledAddons.Count == 0
        ? null
        : $"Installed {string.Join(", ", InstalledAddons)}.";

    internal string CurrentMessage => $"ESO Beast add-ons are current (HUD v{Installed}).";
}
