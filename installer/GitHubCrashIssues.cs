using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace GeurtsESOBeastUI;

internal sealed class GitHubCrashIssues(HttpMessageHandler? handler = null) : IDisposable
{
    private const string Endpoint = "https://api.github.com/repos/" + GitHubReleases.Repository + "/issues";
    private const string TokenVariable = "ESO_BEAST_GITHUB_TOKEN";
    private readonly HttpClient http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20),
        MaxResponseContentBufferSize = 16 * 1024 * 1024,
    };

    internal async Task<int> SendAsync(CrashSummary report, CancellationToken cancellationToken)
    {
        report = report.Redacted();
        var title = $"ESO crash [{report.Signature()}]";
        var token = await RequireTokenAsync(cancellationToken);
        using var list = await RequestAsync(HttpMethod.Get, Endpoint + "?state=all&per_page=100", token, null, cancellationToken);
        foreach (var issue in list.RootElement.EnumerateArray())
            if (!issue.TryGetProperty("pull_request", out _) && issue.GetProperty("title").GetString() == title)
                return issue.GetProperty("number").GetInt32();

        using var created = await RequestAsync(HttpMethod.Post, Endpoint, token,
            JsonContent.Create(new { title, body = report.IssueBody() }), cancellationToken);
        return created.RootElement.GetProperty("number").GetInt32();
    }

    internal async Task CheckAsync(CancellationToken cancellationToken)
    {
        var token = await RequireTokenAsync(cancellationToken);
        using var result = await RequestAsync(HttpMethod.Get, Endpoint + "?per_page=1", token, null, cancellationToken);
    }

    private async Task<JsonDocument> RequestAsync(HttpMethod method, string url, string token, HttpContent? content,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd("GeurtsESOBeastUISetup/1.0");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"GitHub crash reporting returned HTTP {(int)response.StatusCode}.");
        using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
    }

    private static async Task<string> RequireTokenAsync(CancellationToken cancellationToken)
    {
        var configured = Environment.GetEnvironmentVariable(TokenVariable)
            ?? Environment.GetEnvironmentVariable(TokenVariable, EnvironmentVariableTarget.User);
        if (!string.IsNullOrWhiteSpace(configured)) return configured.Trim();

        var start = new ProcessStartInfo("git", "credential fill")
        {
            WorkingDirectory = UpdaterSettings.DataDirectory,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GCM_INTERACTIVE"] = "Never";
        start.Environment.Remove("GIT_ASKPASS");
        try
        {
            using var process = Process.Start(start);
            if (process is not null)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    var input = $"protocol=https\nhost=github.com\npath={GitHubReleases.Repository}.git\n\n";
                    await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token);
                    process.StandardInput.Close();
                    var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                    var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                    await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token));
                    var password = output.Result.Split('\n').FirstOrDefault(line => line.StartsWith("password=", StringComparison.Ordinal));
                    if (process.ExitCode == 0 && password is { Length: > 9 }) return password[9..].Trim();
                }
                finally
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (System.ComponentModel.Win32Exception) { }
        catch (IOException) { }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }

        throw new InvalidOperationException("Crash reports are queued until GitHub credentials are available.");
    }

    public void Dispose() => http.Dispose();
}
