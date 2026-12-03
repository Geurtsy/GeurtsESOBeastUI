using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GeurtsESOBeastUI;

internal sealed class GitHubReleases : IDisposable
{
    internal const string Repository = "Geurtsy/GeurtsESOBeastUI";
    internal const string RepositoryUrl = "https://github.com/" + Repository;
    internal const string ReleasesUrl = RepositoryUrl + "/releases/latest";
    private const int MaxDownloadBytes = 16 * 1024 * 1024;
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
        var asset = data.Assets?.SingleOrDefault(asset => asset.Name == fileName)
            ?? throw new InvalidDataException($"GitHub release {data.Tag} is missing {fileName}.");
        var expectedUrl = $"{RepositoryUrl}/releases/download/{data.Tag}/{fileName}";
        if (asset.DownloadUrl != expectedUrl || asset.Size is <= 0 or > MaxDownloadBytes ||
            asset.Digest is null || !asset.Digest.StartsWith("sha256:", StringComparison.Ordinal) || asset.Digest.Length != 71)
            throw new InvalidDataException("GitHub did not provide a valid package URL, size and SHA-256 digest.");

        var digest = Convert.FromHexString(asset.Digest[7..]);
        var title = string.IsNullOrWhiteSpace(data.Title) ? $"Geurts ESO Beast UI {version}" : data.Title;
        return new Release(version, title, data.Notes ?? "", new Uri(expectedUrl), asset.Size, digest);
    }

    internal Task<byte[]> DownloadAsync(Release release, CancellationToken cancellationToken) =>
        DownloadVerifiedAsync(release.DownloadUrl, release.Digest, release.Size, cancellationToken);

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

    private sealed record ReleaseAsset(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("browser_download_url")] string? DownloadUrl,
        [property: JsonPropertyName("size")] int Size,
        [property: JsonPropertyName("digest")] string? Digest);
}

internal sealed record Release(Version Version, string Title, string Notes, Uri DownloadUrl, int Size, byte[] Digest);
