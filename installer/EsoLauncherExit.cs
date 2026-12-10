using System.Globalization;
using System.Text.Json;

namespace GeurtsESOBeastUI;

internal sealed record EsoLauncherExit(DateTimeOffset Timestamp, int ExitCode, double RuntimeSeconds, bool LaunchSucceeded)
{
    private const string RecordPrefix = " CONSOLE - [ANALYTICS] trackEvent ";
    private const int LogTailLimit = 4 * 1024 * 1024;
    private const int HistoricalLogLimit = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions LauncherJson = new(JsonSerializerDefaults.Web);
    private sealed record ProcessCompletion(string? Event, string? Application, int? ExitCode, double? TimeRunning, bool? Successful);

    internal static EsoLauncherExit? Find(EsoProcessExit exit)
    {
        var gamePath = exit.GamePath;
        if (gamePath is null) return null;
        var client = Directory.GetParent(gamePath);
        var game = client?.Parent;
        if (client?.Name.Equals("client", StringComparison.OrdinalIgnoreCase) != true
            || game?.Name.Equals("game", StringComparison.OrdinalIgnoreCase) != true || game.Parent is not { } installation)
            return null;

        var executable = Path.GetFileName(gamePath);
        var localExit = exit.OccurredAt.LocalDateTime;
        var from = localExit.AddSeconds(-10);
        var until = localExit.AddSeconds(10);
        var runtime = (exit.OccurredAt - exit.StartedAt).TotalSeconds;
        EsoLauncherExit? best = null;
        var bestDelta = TimeSpan.MaxValue;
        foreach (var root in new[] { installation, installation.Parent })
        {
            if (root is null) continue;
            for (var date = from.Date; date <= until.Date; date = date.AddDays(1))
            {
                var log = Path.Combine(root.FullName, "Launcher",
                    "host.developer." + date.ToString("MM.dd.yyyy", CultureInfo.InvariantCulture) + ".log");
                if (!File.Exists(log)) continue;

                using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var logLimit = File.GetLastWriteTimeUtc(log) > exit.OccurredAt.UtcDateTime.AddSeconds(10)
                    ? HistoricalLogLimit : LogTailLimit;
                var offset = stream.Length - logLimit;
                var skipPartialLine = false;
                if (offset > 0)
                {
                    stream.Position = offset - 1;
                    skipPartialLine = stream.ReadByte() != '\n';
                }
                using var reader = new StreamReader(stream);
                if (skipPartialLine) reader.ReadLine();
                while (reader.ReadLine() is { } line)
                {
                    var recordStart = line.IndexOf(RecordPrefix, StringComparison.Ordinal);
                    if (recordStart != 19 || !DateTime.TryParseExact(line.AsSpan(0, recordStart), "MM/dd/yyyy HH:mm:ss",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp)
                        || timestamp < from || timestamp > until)
                        continue;

                    var completion = ReadCompletion(line.AsSpan(recordStart + RecordPrefix.Length));
                    if (completion?.Event != "ProcessComplete" || completion.ExitCode != exit.ExitCode
                        || !string.Equals(completion.Application, executable, StringComparison.OrdinalIgnoreCase)
                        || completion.TimeRunning is not double seconds || !double.IsFinite(seconds)
                        || Math.Abs(seconds - runtime) > 20
                        || completion.Successful is not bool launched)
                        continue;

                    var delta = (timestamp - localExit).Duration();
                    if (delta >= bestDelta) continue;
                    bestDelta = delta;
                    best = new EsoLauncherExit(new DateTimeOffset(timestamp), exit.ExitCode, seconds, launched);
                }
            }
        }
        return best;
    }

    private static ProcessCompletion? ReadCompletion(ReadOnlySpan<char> text)
    {
        try { return JsonSerializer.Deserialize<ProcessCompletion>(text, LauncherJson); }
        catch (JsonException) { return null; }
    }
}
