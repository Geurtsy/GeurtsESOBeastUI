using System.Buffers;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GeurtsESOBeastUI;

internal sealed class GitHubReleases : IDisposable
{
    internal const string Repository = "Geurtsy/GeurtsESOBeastUI";
    internal const string RepositoryUrl = "https://github.com/" + Repository;
    internal const string ReleasesUrl = RepositoryUrl + "/releases/latest";
    internal const string InstallerName = "GeurtsESOBeastUISetup.exe";
    internal const string InstallerVersionName = "GeurtsESOBeastUISetup.version.txt";
    private const int MaxDownloadBytes = 16 * 1024 * 1024;
    private const int MaxInstallerBytes = 128 * 1024 * 1024;
    private readonly HttpClient http;

    internal GitHubReleases(HttpMessageHandler? handler = null)
    {
        http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromSeconds(30);
        http.MaxResponseContentBufferSize = MaxDownloadBytes;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GeurtsESOBeastUISetup/1.0");
    }

    internal async Task<Release> GetLatestAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("GitHub has no published stable release yet.");
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"GitHub returned HTTP {(int)response.StatusCode}. Try again shortly.");

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var data = JsonSerializer.Deserialize<ReleaseResponse>(json)
            ?? throw new InvalidDataException("GitHub returned empty release metadata.");
        if (data.Draft || data.Prerelease || data.Tag is null || !data.Tag.StartsWith('v') ||
            !Version.TryParse(data.Tag[1..], out var version) || version.Build < 0 || version.Revision != -1 ||
            data.Tag != $"v{version}")
            throw new InvalidDataException("The release needs a stable tag such as v1.0.52.");

        var fileName = $"GeurtsESOBeastUI-{version}.zip";
        var assets = data.Assets ?? [];
        var package = ReadAsset(assets, version, fileName, MaxDownloadBytes);
        var title = string.IsNullOrWhiteSpace(data.Title) ? $"Geurts ESO Beast UI {version}" : data.Title;
        return new Release(version, title, data.Notes ?? "", package, assets);
    }

    internal Task<byte[]> DownloadAsync(Release release, CancellationToken cancellationToken) =>
        DownloadVerifiedAsync(release.Package.Url, release.Package.Digest, release.Package.Size, cancellationToken);

    internal async Task<InstallerRelease?> GetInstallerUpdateAsync(
        Release release, Version installedVersion, CancellationToken cancellationToken)
    {
        // Older releases shipped the executable without version metadata.
        if (!release.Assets.Any(asset => asset.Name == InstallerVersionName)) return null;
        var marker = ReadAsset(release.Assets, release.Version, InstallerVersionName, 64);
        var data = await DownloadVerifiedAsync(marker.Url, marker.Digest, marker.Size, cancellationToken);
        var text = Encoding.UTF8.GetString(data).Trim();
        if (!Version.TryParse(text, out var version) || version.Revision < 0 || text != version.ToString())
            throw new InvalidDataException("The release has invalid installer version metadata.");

        return version > installedVersion
            ? new InstallerRelease(version, ReadAsset(release.Assets, release.Version, InstallerName, MaxInstallerBytes))
            : null;
    }

    private static VerifiedAsset ReadAsset(ReleaseAsset[] assets, Version release, string name, int maxSize)
    {
        var matches = assets.Where(asset => asset.Name == name).ToArray();
        var expectedUrl = $"{RepositoryUrl}/releases/download/v{release}/{name}";
        if (matches is not [var asset] || asset.DownloadUrl != expectedUrl || asset.Size <= 0 || asset.Size > maxSize ||
            asset.Digest is null || !asset.Digest.StartsWith("sha256:", StringComparison.Ordinal) || asset.Digest.Length != 71)
            throw new InvalidDataException($"GitHub release v{release} did not provide a valid URL, size and SHA-256 digest for {name}.");

        try
        {
            return new VerifiedAsset(new Uri(expectedUrl), asset.Size, Convert.FromHexString(asset.Digest[7..]));
        }
        catch (FormatException error)
        {
            throw new InvalidDataException($"GitHub provided an invalid SHA-256 digest for {name}.", error);
        }
    }

    internal async Task DownloadInstallerAsync(VerifiedAsset asset, string path, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        using var response = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(token);
        await using var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var bytes = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            var remaining = asset.Size;
            int count;
            while ((count = await source.ReadAsync(bytes.AsMemory(0, Math.Min(bytes.Length, remaining + 1)), token)) > 0)
            {
                remaining -= count;
                if (remaining < 0) break;
                hash.AppendData(bytes, 0, count);
                await destination.WriteAsync(bytes.AsMemory(0, count), token);
            }
            if (remaining != 0 || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), asset.Digest))
                throw new InvalidDataException("The installer download did not pass its integrity check.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    internal async Task<byte[]> DownloadVerifiedAsync(
        Uri uri, byte[] digest, int? expectedSize, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(uri, cancellationToken);
        response.EnsureSuccessStatusCode();
        var data = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if ((expectedSize is int size && data.Length != size) ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(data), digest))
            throw new InvalidDataException($"The archive {Path.GetFileName(uri.AbsolutePath)} did not pass its integrity check.");
        return data;
    }

    public void Dispose() => http.Dispose();

    private sealed record ReleaseResponse(
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("name")] string? Title,
        [property: JsonPropertyName("body")] string? Notes,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("prerelease")] bool Prerelease,
        [property: JsonPropertyName("assets")] ReleaseAsset[]? Assets);

    internal sealed record ReleaseAsset(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("browser_download_url")] string? DownloadUrl,
        [property: JsonPropertyName("size")] int Size,
        [property: JsonPropertyName("digest")] string? Digest);
}

internal sealed record VerifiedAsset(Uri Url, int Size, byte[] Digest);
internal sealed record InstallerRelease(Version Version, VerifiedAsset Executable);
internal sealed record Release(Version Version, string Title, string Notes, VerifiedAsset Package, GitHubReleases.ReleaseAsset[] Assets);
