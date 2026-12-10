using System.Globalization;
using System.Text.Json;

namespace GeurtsESOBeastUI;

internal sealed record EsoLoadingEvent(DateTimeOffset Timestamp, string Event);

internal static class EsoLoadingTimeline
{
    internal const int EventLimit = 96;
    private const string Prefix = "Load Screen - ";
    private static readonly Dictionary<string, string> Markers = new(StringComparer.Ordinal)
    {
        ["Show"] = "LoadingScreenShown",
        ["PLAYER Complete"] = "PlayerLoadComplete",
        ["RENDERER Complete"] = "RendererLoadComplete",
        ["TEXTURES Complete"] = "TexturesLoadComplete",
        ["KEEPS Complete"] = "KeepsLoadComplete",
        ["Systems Loaded And Not Waiting For Teleport"] = "SystemsLoaded",
        ["Hide"] = "LoadingScreenHidden",
        ["Hide - Animation Complete"] = "LoadingScreenAnimationComplete",
        ["OnDisconnectedFromServer"] = "ServerDisconnected",
    };

    internal static EsoLoadingEvent[] ReadSaved(FileInfo file, DateTimeOffset startedAt, DateTimeOffset endedAt)
    {
        try
        {
            if (!file.Exists || file.LastWriteTimeUtc < startedAt.UtcDateTime || file.LastWriteTimeUtc > endedAt.UtcDateTime
                || file.Length > 16 * 1024 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                return [];
            using var stream = File.OpenRead(file.FullName);
            var events = JsonSerializer.Deserialize<EsoLoadingEvent[]>(stream);
            if (events is { Length: > 0 and <= EventLimit } && events.All(item => item is not null
                && item.Timestamp >= startedAt && item.Timestamp <= endedAt
                && Markers.ContainsValue(item.Event)))
                return events;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }

        return [];
    }

    internal static IReadOnlyCollection<EsoLoadingEvent> Read(string path, DateTimeOffset startedAt, DateTimeOffset endedAt)
    {
        var events = new Queue<EsoLoadingEvent>(EventLimit);
        foreach (var line in File.ReadLines(path))
        {
            var separator = line.IndexOf(' ');
            if (separator <= 0 || !line.AsSpan(separator + 1).StartsWith(Prefix, StringComparison.Ordinal))
                continue;
            if (!Markers.TryGetValue(line[(separator + 1 + Prefix.Length)..], out var eventName) ||
                !DateTimeOffset.TryParseExact(line.AsSpan(0, separator), "yyyy-MM-dd'T'HH:mm:ss.fffzzz",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp) ||
                timestamp < startedAt || timestamp > endedAt)
                continue;
            if (events.Count == EventLimit) events.Dequeue();
            events.Enqueue(new EsoLoadingEvent(timestamp, eventName));
        }
        return events;
    }
}
