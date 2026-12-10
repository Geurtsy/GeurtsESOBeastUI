using System.Text.Json;

namespace GeurtsESOBeastUI;

internal sealed class EsoCrashOutbox(string directory, Action<string> log)
{
    internal bool TryQueue(CrashSummary report)
    {
        report = report.Redacted();
        var signature = report.Signature();
        var path = Path.Combine(directory, signature + ".json");
        try
        {
            Directory.CreateDirectory(directory);
            if (File.Exists(path) || File.Exists(Path.ChangeExtension(path, ".sent"))) return true;
            var temporary = path + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(report));
                File.Move(temporary, path, overwrite: false);
            }
            finally { File.Delete(temporary); }
            log($"Queued ESO crash summary {signature}.");
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log($"The crash summary queue is unavailable. Queueing will retry. {error.GetType().Name}");
            return false;
        }
    }

    internal async Task SendNextAsync(Func<CrashSummary, CancellationToken, Task<int>> send, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directory)) return;
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var report = await ReadAsync(path, cancellationToken);
                if (report is null) continue;

                cancellationToken.ThrowIfCancellationRequested();
                var issue = await send(report, cancellationToken);
                File.Move(path, Path.ChangeExtension(path, ".sent"), overwrite: true);
                log($"ESO crash summary available at {GitHubReleases.RepositoryUrl}/issues/{issue}.");
                return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        {
            log(error.Message);
        }
        catch (Exception error)
        {
            log($"Crash report delivery will retry. {error.GetType().Name}");
        }
    }

    private async Task<CrashSummary?> ReadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            try
            {
                var report = JsonSerializer.Deserialize<CrashSummary>(await File.ReadAllTextAsync(path, cancellationToken))?.Redacted();
                if (report is not null && report.OccurredAt != default &&
                    string.Equals(Path.GetFileNameWithoutExtension(path), report.Signature(), StringComparison.OrdinalIgnoreCase))
                    return report;
            }
            catch (JsonException) { }

            File.Move(path, Path.ChangeExtension(path, ".invalid"), overwrite: true);
            log("Set aside an invalid ESO crash summary.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log($"An ESO crash summary file is unavailable. The file will retry. {error.GetType().Name}");
        }
        return null;
    }
}
