using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using GeurtsESOBeastUI;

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

    var transport = new FixtureTransport(archives, fixture, null);
    using var releases = new GitHubReleases(transport);
    var installer = new AddonInstaller(releases);
    var result = await installer.UpdateAsync(fixture.AddOns, transport.GetRelease(), CancellationToken.None);

    Require(result.InstalledAddons.Count == 1, "Exactly one package needed an update.");
    Require(transport.Downloads.SequenceEqual([archives[1].FileName]), "A current package was downloaded.");
    foreach (var archive in archives)
        fixture.CheckInstalled(archive, archive.Version, expectOriginalDirectory: archive != archives[1]);
    fixture.CheckNoStagingDirectories();
    Console.WriteLine("Passed: download only the outdated package");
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

    internal string Manifest(Archive archive) => Path.Combine(AddOns, archive.Folder, archive.Folder + ".addon");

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
        var archive = archives.Single(package => package.FileName == Path.GetFileName(request.RequestUri!.AbsolutePath));
        Downloads.Add(archive.FileName);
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
