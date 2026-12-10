using System.Globalization;

namespace GeurtsESOBeastUI;

internal sealed record EsoLoadingEvent(DateTimeOffset Timestamp, string Event);

internal static class EsoLoadingTimeline
{
    private const int EventLimit = 32;
    private const string Prefix = "Load Screen - ";

    internal static IReadOnlyCollection<EsoLoadingEvent> Read(string path, DateTimeOffset startedAt, DateTimeOffset endedAt)
    {
        var events = new Queue<EsoLoadingEvent>(EventLimit);
        foreach (var line in File.ReadLines(path))
        {
            var separator = line.IndexOf(' ');
            if (separator <= 0 || !line.AsSpan(separator + 1).StartsWith(Prefix, StringComparison.Ordinal))
                continue;
            var eventName = line[(separator + 1 + Prefix.Length)..] switch
            {
                "Show" => "LoadingScreenShown",
                "Systems Loaded And Not Waiting For Teleport" => "SystemsLoaded",
                "OnDisconnectedFromServer" => "ServerDisconnected",
                _ => null
            };
            if (eventName is null ||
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
