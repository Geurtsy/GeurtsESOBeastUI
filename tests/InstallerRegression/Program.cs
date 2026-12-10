using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using GeurtsESOBeastUI;

if (args is ["--process-sample-fixture"])
{
    Console.ReadLine();
    return;
}

if (args.Length != 6)
    throw new ArgumentException("Provide the HUD, Minimap and Build Snapshot ZIP paths and versions.");

Archive[] archives =
[
    new(AddonInstaller.Folder, args[0], Version.Parse(args[1])),
    new(AddonInstaller.Minimap, args[2], Version.Parse(args[3])),
    new(AddonInstaller.BuildSnapshot, args[4], Version.Parse(args[5])),
];

await CheckFailedUpdateAsync("Companion download fails", Fault.Network, typeof(HttpRequestException));
await CheckFailedUpdateAsync("Companion archive is invalid", Fault.Archive, typeof(InvalidDataException));
await CheckFailedUpdateAsync("Download is cancelled", Fault.Cancel, typeof(OperationCanceledException));
await CheckFailedUpdateAsync("Companion is locked during upgrade", Fault.Lock, typeof(AddonAccessException));
await CheckFailedUpdateAsync("Companion is locked during fresh install", Fault.Lock, typeof(AddonAccessException), fresh: true);
await CheckCurrentPackagesAsync();
await CheckDamagedHudAsync("MatrixPanel.dds", missing: true);
await CheckDamagedHudAsync("IBMPlexMono-Medium.slug", missing: false);
await CheckBackupRecoveryAsync(useLegacy: false);
await CheckBackupRecoveryAsync(useLegacy: true);
await CheckRepairPreservesRecoveryAsync();
using (var fixture = new Fixture())
{
    var root = Path.GetDirectoryName(fixture.AddOns)!;
    CrashEvidenceChecks.Run(root);
    await CrashEvidenceChecks.CheckOutboxAsync(Path.Combine(root, "crash-outbox"));
}

async Task CheckFailedUpdateAsync(string name, Fault fault, Type expectedException, bool fresh = false)
{
    using var fixture = new Fixture();
    foreach (var archive in archives)
    {
        if (!fresh || archive == archives[^1])
            fixture.Install(archive, Fixture.OldVersion);
    }

    using var cancellation = new CancellationTokenSource();
    var transport = new FixtureTransport(archives, fixture, cancellation);
    using var releases = new GitHubReleases(transport);
    var installer = new AddonInstaller(releases);
    transport.Fault = fault;
    transport.BeforeCompanionDownload = CheckStartingState;
    try
    {
        await installer.UpdateAsync(fixture.AddOns, transport.GetRelease(), cancellation.Token);
        throw new InvalidOperationException($"{name}: update unexpectedly succeeded.");
    }
    catch (Exception error) when (expectedException.IsInstanceOfType(error)) { }
    finally
    {
        transport.ReleaseLock();
    }

    CheckStartingState();
    fixture.CheckNoStagingDirectories();

    transport.Fault = Fault.None;
    var retry = await installer.UpdateAsync(fixture.AddOns, transport.GetRelease(), CancellationToken.None);
    Require(retry.InstalledAddons.Count == archives.Length, "Retry did not install the full suite.");
    foreach (var archive in archives)
        fixture.CheckInstalled(archive, archive.Version);
    fixture.CheckNoStagingDirectories();
    Console.WriteLine($"Passed: {name}, then retry");

    void CheckStartingState()
    {
        foreach (var archive in archives)
        {
            if (fresh && archive != archives[^1])
                Require(!Directory.Exists(Path.Combine(fixture.AddOns, archive.Folder)), $"{archive.Folder} was left installed.");
            else
                fixture.CheckInstalled(archive, Fixture.OldVersion);
        }
    }
}

async Task CheckCurrentPackagesAsync()
{
    using var fixture = new Fixture();
    fixture.Install(archives[0], archives[0].Version);
    fixture.Install(archives[1], Fixture.OldVersion);
    fixture.Install(archives[2], archives[2].Version);
    foreach (var archive in archives[1..])
    {
        var manifest = fixture.Manifest(archive);
        File.Move(manifest, Path.ChangeExtension(manifest, ".addon"));
    }

    var transport = new FixtureTransport(archives, fixture, null);
    using var releases = new GitHubReleases(transport);
    var installer = new AddonInstaller(releases);
    var result = await installer.UpdateAsync(fixture.AddOns, transport.GetRelease(), CancellationToken.None);

    Require(result.InstalledAddons.Count == 1, "Exactly one package needed an update.");
    Require(transport.Downloads.SequenceEqual([archives[1].FileName]), "A current package was downloaded.");
    foreach (var archive in archives)
        fixture.CheckInstalled(archive, archive.Version, expectOriginalDirectory: archive != archives[1]);
    Require(Path.GetExtension(fixture.Manifest(archives[1])) == ".txt",
        "The updated Minimap should use the PC manifest.");
    Require(Path.GetExtension(fixture.Manifest(archives[2])) == ".addon",
        "The current legacy Build Snapshot manifest should remain supported.");
    fixture.CheckNoStagingDirectories();
    Console.WriteLine("Passed: update an outdated legacy manifest and keep a current legacy installation");
}

async Task CheckDamagedHudAsync(string file, bool missing)
{
    using var fixture = new Fixture();
    foreach (var archive in archives)
        fixture.Install(archive, archive.Version);

    var hud = archives[0];
    var damaged = Path.Combine(fixture.AddOns, hud.Folder, file);
    if (missing)
        File.Delete(damaged);
    else
        File.WriteAllBytes(damaged, []);

    var transport = new FixtureTransport(archives, fixture, null);
    using var releases = new GitHubReleases(transport);
    var release = transport.GetRelease();
    Require(AddonInstaller.NeedsAddonUpdate(fixture.AddOns, release), $"The damaged {file} was reported as current.");
    var result = await new AddonInstaller(releases).UpdateAsync(fixture.AddOns, release, CancellationToken.None);
    Require(result.InstalledAddons.Count == 1 && transport.Downloads.SequenceEqual([hud.FileName]),
        "Repair should download only the damaged HUD package.");
    Require(new FileInfo(damaged).Length > 0 && !AddonInstaller.NeedsAddonUpdate(fixture.AddOns, release),
        $"Repair did not restore {file}.");
    foreach (var archive in archives[1..])
        fixture.CheckInstalled(archive, archive.Version, expectOriginalDirectory: true);
    fixture.CheckNoStagingDirectories();
    Console.WriteLine($"Passed: repair {(missing ? "missing" : "empty")} {file} at the current version");
}

async Task CheckBackupRecoveryAsync(bool useLegacy)
{
    using var fixture = new Fixture();
    foreach (var archive in archives)
        fixture.Install(archive, archive.Version);

    var hud = archives[0];
    var prefix = $".{hud.Folder}.previous";
    var backup = useLegacy ? prefix : $"{prefix}-{1:D19}-{Guid.NewGuid():N}";
    var destination = Path.GetFullPath(Path.Combine(fixture.AddOns, hud.Folder));
    var backupPath = Path.GetFullPath(Path.Combine(fixture.AddOns, backup));
    Require(Path.GetDirectoryName(destination) == fixture.AddOns && Path.GetDirectoryName(backupPath) == fixture.AddOns,
        "Backup fixture paths must stay inside the temporary AddOns directory.");
    Directory.Move(destination, backupPath);

    var incomplete = Directory.CreateDirectory(Path.Combine(fixture.AddOns, $"{prefix}-{2:D19}-{Guid.NewGuid():N}"));
    File.WriteAllText(Path.Combine(incomplete.FullName, hud.Folder + ".addon"),
        $"## Version: {hud.Version}\n{hud.Folder}.lua\n");

    fixture.Install(hud, hud.Version);
    var missingArt = Path.Combine(fixture.AddOns, $"{prefix}-{3:D19}-{Guid.NewGuid():N}");
    Require(Path.GetDirectoryName(Path.GetFullPath(missingArt)) == fixture.AddOns,
        "Backup fixture paths must stay inside the temporary AddOns directory.");
    Directory.Move(destination, missingArt);
    File.Delete(Path.Combine(missingArt, "MatrixPanel.dds"));

    var transport = new FixtureTransport(archives, fixture, null) { Offline = true };
    using var releases = new GitHubReleases(transport);
    var result = await new AddonInstaller(releases).UpdateAsync(fixture.AddOns, transport.GetRelease(), CancellationToken.None);

    fixture.CheckInstalled(hud, hud.Version, expectOriginalDirectory: true);
    Require(result.InstalledAddons.Count == 0 && transport.Downloads.Count == 0,
        "Recovery should restore the intact backup without a download.");
    Require(incomplete.Exists && File.Exists(Path.Combine(incomplete.FullName, hud.Folder + ".addon")),
        "Recovery should preserve the skipped backup.");
    Require(Directory.Exists(missingArt) && File.Exists(Path.Combine(destination, "MatrixPanel.dds")),
        "Recovery should skip the newer backup with missing Matrix art.");
    Console.WriteLine($"Passed: recover the {(useLegacy ? "legacy" : "older versioned")} backup while offline");
}

async Task CheckRepairPreservesRecoveryAsync()
{
    using var fixture = new Fixture();
    foreach (var archive in archives)
        fixture.Install(archive, archive.Version);

    var hud = archives[0];
    var destination = Path.GetFullPath(Path.Combine(fixture.AddOns, hud.Folder));
    var prefix = $".{hud.Folder}.previous";
    var oldest = Path.GetFullPath(Path.Combine(fixture.AddOns, $"{prefix}-{1:D19}-{Guid.NewGuid():N}"));
    var lastComplete = Path.GetFullPath(Path.Combine(fixture.AddOns, $"{prefix}-{2:D19}-{Guid.NewGuid():N}"));
    var emptyScript = Path.GetFullPath(Path.Combine(fixture.AddOns, $"{prefix}-{3:D19}-{Guid.NewGuid():N}"));
    var displaced = Path.GetFullPath(Path.Combine(fixture.AddOns, ".repaired-hud"));
    Require(new[] {destination, oldest, lastComplete, emptyScript, displaced}.All(path => Path.GetDirectoryName(path) == fixture.AddOns),
        "Backup fixture paths must stay inside the temporary AddOns directory.");
    Directory.Move(destination, oldest);
    fixture.Install(hud, hud.Version);
    Directory.Move(destination, lastComplete);
    fixture.Install(hud, hud.Version);
    Directory.Move(destination, emptyScript);
    File.WriteAllBytes(Path.Combine(emptyScript, "GeurtsQuestTracker.lua"), []);
    fixture.Install(hud, hud.Version);
    File.Delete(Path.Combine(destination, "MatrixPanel.dds"));

    var transport = new FixtureTransport(archives, fixture, null);
    using var releases = new GitHubReleases(transport);
    var installer = new AddonInstaller(releases);
    var release = transport.GetRelease();
    var repaired = await installer.UpdateAsync(fixture.AddOns, release, CancellationToken.None);
    Require(repaired.InstalledAddons.Count == 1, "The damaged HUD should be repaired.");
    Require(Directory.Exists(lastComplete), "Repair pruned the last complete backup.");
    Require(!Directory.Exists(oldest) && !Directory.Exists(emptyScript), "Repair kept a redundant or incomplete backup.");
    Require(Directory.EnumerateDirectories(fixture.AddOns, $"{prefix}-*").Count() == 2,
        "Repair did not keep both the replaced folder and the complete fallback.");

    Directory.Move(destination, displaced);
    transport.Offline = true;
    transport.Downloads.Clear();
    var (offlineRelease, recoveryMessage) = await installer.GetReleaseOrRestoreHudAsync(fixture.AddOns, CancellationToken.None);
    fixture.CheckInstalled(hud, hud.Version, expectOriginalDirectory: true);
    Require(File.Exists(Path.Combine(destination, "MatrixPanel.dds")), "The restored HUD is missing its texture.");
    Require(new FileInfo(Path.Combine(destination, "GeurtsQuestTracker.lua")).Length > 0, "The restored tracker script is empty.");
    Require(offlineRelease is null && recoveryMessage.Contains($"v{hud.Version}")
        && transport.MetadataRequests == 1 && transport.Downloads.Count == 0,
        "Recovery after repair should use the complete backup without release metadata or package downloads.");
    try
    {
        await installer.GetReleaseOrRestoreHudAsync(fixture.AddOns, CancellationToken.None);
        throw new InvalidOperationException("An offline check should report a network failure when the HUD is already installed.");
    }
    catch (HttpRequestException) { }
    fixture.CheckInstalled(hud, hud.Version, expectOriginalDirectory: true);
    fixture.CheckNoStagingDirectories();
    Console.WriteLine("Passed: preserved the last complete backup during repair and restored it offline");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

file enum Fault { None, Network, Archive, Cancel, Lock }

file sealed record Archive(string Folder, string ArchivePath, Version Version)
{
    internal string FileName => Path.GetFileName(ArchivePath);
    internal byte[] Contents { get; } = File.ReadAllBytes(ArchivePath);
}

file sealed class Fixture : IDisposable
{
    internal static readonly Version OldVersion = new(0, 0, 1);
    private const string Prefix = "ESOBeast-installer-test-";
    private const string MarkerName = "original-directory.txt";
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory(Prefix);
    internal string AddOns { get; }

    internal Fixture()
    {
        AddOns = root.CreateSubdirectory("AddOns").FullName;
        var library = Directory.CreateDirectory(Path.Combine(AddOns, AddonInstaller.SettingsLibrary));
        File.WriteAllText(Path.Combine(library.FullName, AddonInstaller.SettingsLibrary + ".addon"),
            "## AddOnVersion: 43\nLib.lua\n");
        File.WriteAllText(Path.Combine(library.FullName, "Lib.lua"), "-- Installed library fixture");
    }

    internal string Manifest(Archive archive) =>
        AddonInstaller.GetManifestPath(Path.Combine(AddOns, archive.Folder), archive.Folder);

    internal void Install(Archive archive, Version version)
    {
        ZipFile.ExtractToDirectory(archive.ArchivePath, AddOns);
        var manifest = Manifest(archive);
        var original = File.ReadAllText(manifest);
        File.WriteAllText(manifest, original.Replace($"## Version: {archive.Version}",
            $"## Version: {version}", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(AddOns, archive.Folder, MarkerName), archive.Folder);
    }

    internal void CheckInstalled(Archive archive, Version version, bool expectOriginalDirectory = false)
    {
        if (!File.ReadLines(Manifest(archive)).Contains($"## Version: {version}"))
            throw new InvalidOperationException($"{archive.Folder} should be at {version}.");
        if ((expectOriginalDirectory || version == OldVersion)
            && File.ReadAllText(Path.Combine(AddOns, archive.Folder, MarkerName)) != archive.Folder)
            throw new InvalidOperationException($"{archive.Folder} was not restored intact.");
    }

    internal void CheckNoStagingDirectories()
    {
        if (Directory.EnumerateDirectories(AddOns, "*.stage-*").Any())
            throw new InvalidOperationException("An installer staging directory was left behind.");
    }

    public void Dispose()
    {
        var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if (string.Equals(Path.GetDirectoryName(root.FullName), temp, StringComparison.OrdinalIgnoreCase)
            && root.Name.StartsWith(Prefix, StringComparison.Ordinal))
            root.Delete(recursive: true);
    }
}

file sealed class FixtureTransport(Archive[] archives, Fixture fixture, CancellationTokenSource? cancellation) : HttpMessageHandler
{
    private static readonly byte[] InvalidArchive = [1, 2, 3];
    private FileStream? companionLock;
    internal Fault Fault { get; set; }
    internal bool Offline { get; set; }
    internal int MetadataRequests { get; private set; }
    internal Action? BeforeCompanionDownload { get; set; }
    internal List<string> Downloads { get; } = [];

    internal Release GetRelease() => new(archives[0].Version, "Installer test", "",
        archives.Select(archive =>
        {
            var contents = GetContents(archive);
            return new AddonPackage(archive.Folder, archive.Version, new VerifiedAsset(
                new Uri($"https://example.invalid/{archive.FileName}"), contents.Length, SHA256.HashData(contents)));
        }).ToArray(), []);

    private byte[] GetContents(Archive archive) =>
        Fault == Fault.Archive && archive == archives[^1] ? InvalidArchive : archive.Contents;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri!.Host == "api.github.com")
        {
            MetadataRequests++;
            if (!Offline) throw new InvalidOperationException("The fixture must supply metadata for online updates.");
            return Task.FromException<HttpResponseMessage>(new HttpRequestException("Network is unavailable."));
        }
        var archive = archives.Single(package => package.FileName == Path.GetFileName(request.RequestUri!.AbsolutePath));
        Downloads.Add(archive.FileName);
        if (Offline)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        if (archive == archives[^1])
        {
            BeforeCompanionDownload?.Invoke();
            if (Fault == Fault.Network)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            if (Fault == Fault.Cancel)
                cancellation!.Cancel();
            if (Fault == Fault.Lock)
                companionLock = File.Open(fixture.Manifest(archive), FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(GetContents(archive)) });
    }

    internal void ReleaseLock()
    {
        companionLock?.Dispose();
        companionLock = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ReleaseLock();
        base.Dispose(disposing);
    }
}

namespace GeurtsESOBeastUI
{
    // The production updater writes to LocalAppData. The test uses only the temporary AddOns folder.
    internal static class UpdaterSettings
    {
        internal static void Log(string message) { }
    }
}
