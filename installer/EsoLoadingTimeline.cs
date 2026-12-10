using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GeurtsESOBeastUI;

internal sealed record EsoLoadingEvent(DateTimeOffset Timestamp, string Event,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WaitingOn = null);

internal static class EsoLoadingTimeline
{
    internal const int EventLimit = 96;
    private const string Prefix = "Load Screen - ";
    private const string WaitPrefix = "Waiting On: ";
    private const string WaitEvent = "LoadingDependenciesPending";
    private static readonly HashSet<string> LoadingDependencies = new(StringComparer.Ordinal)
    {
        "CHARACTER_ACTIVATED", "CHARACTER_GEOMETRY", "DYNAMIC_OBJECTS", "FIXTURE_ASSETS", "FIXTURE_PHYSICS",
        "GAME_DATA", "KEEPS", "PLAYER", "RENDERER", "RESUME_FROM_SUSPEND", "SHARED_CHARACTER_OBJECT",
        "TERRAIN_GEOMETRY", "TEXTURES", "USER_INTERFACE",
    };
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
                || file.Length > 48 * 1024 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                return [];
            using var stream = File.OpenRead(file.FullName);
            var events = JsonSerializer.Deserialize<EsoLoadingEvent[]>(stream);
            if (events is { Length: > 0 and <= EventLimit } && events.All(item => item is not null
                && item.Timestamp >= startedAt && item.Timestamp <= endedAt
                && (item.Event == WaitEvent ? IsKnownWaitList(item.WaitingOn)
                    : item.WaitingOn is null && Markers.ContainsValue(item.Event))))
                return events;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }

        return [];
    }

    internal static IReadOnlyCollection<EsoLoadingEvent> Read(string path, DateTimeOffset startedAt, DateTimeOffset endedAt) =>
        ReadLines(File.ReadLines(path), startedAt, endedAt);

    internal static EsoLoadingEvent[] ReadLines(IEnumerable<string> lines, DateTimeOffset startedAt, DateTimeOffset endedAt) =>
        CollapseWaitingSnapshots(ReadMarkers(lines, startedAt, endedAt)).TakeLast(EventLimit).ToArray();

    internal static EsoLoadingEvent[] Merge(IEnumerable<EsoLoadingEvent> events) =>
        CollapseWaitingSnapshots(events.Distinct().OrderBy(item => item.Timestamp))
            .OrderBy(item => item.Timestamp).TakeLast(EventLimit).ToArray();

    private static IEnumerable<EsoLoadingEvent> CollapseWaitingSnapshots(IEnumerable<EsoLoadingEvent> events)
    {
        EsoLoadingEvent? latestWait = null;
        foreach (var item in events)
        {
            if (item.Event == WaitEvent)
            {
                latestWait = item;
                continue;
            }
            // ESO can report pending systems before showing the loading screen.
            if (latestWait is not null && item.Event is ("SystemsLoaded" or "LoadingScreenHidden"
                or "LoadingScreenAnimationComplete" or "ServerDisconnected"))
            {
                yield return latestWait;
                latestWait = null;
            }
            yield return item;
        }
        if (latestWait is not null) yield return latestWait;
    }

    private static IEnumerable<EsoLoadingEvent> ReadMarkers(IEnumerable<string> lines, DateTimeOffset startedAt, DateTimeOffset endedAt)
    {
        foreach (var untrimmed in lines)
        {
            var line = untrimmed.TrimEnd('\r');
            var separator = line.IndexOf(' ');
            if (separator <= 0 || !line.AsSpan(separator + 1).StartsWith(Prefix, StringComparison.Ordinal))
                continue;
            var message = line[(separator + 1 + Prefix.Length)..];
            var isWaiting = message.StartsWith(WaitPrefix, StringComparison.Ordinal);
            if ((!Markers.TryGetValue(message, out var eventName) && !isWaiting)
                || !DateTimeOffset.TryParseExact(line.AsSpan(0, separator), "yyyy-MM-dd'T'HH:mm:ss.fffzzz",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp)
                || timestamp < startedAt || timestamp > endedAt)
                continue;

            if (eventName is not null)
            {
                yield return new EsoLoadingEvent(timestamp, eventName);
                continue;
            }

            var waitingOn = message[WaitPrefix.Length..].TrimEnd().TrimEnd(',');
            if (IsKnownWaitList(waitingOn))
                yield return new EsoLoadingEvent(timestamp, WaitEvent, waitingOn);
        }
    }

    private static bool IsKnownWaitList(string? waitingOn) =>
        waitingOn is { Length: > 0 and <= 256 }
        && waitingOn.Split(", ").All(LoadingDependencies.Contains);
}

internal sealed class EsoLiveLoadingCheckpoint(DateTimeOffset startedObserving)
{
    private const int TailLimit = 64 * 1024;
    private DateTimeOffset exclusiveSince = startedObserving;
    private string? sourcePath;
    private (long Length, DateTime Write)? readVersion;
    internal IReadOnlyList<EsoLoadingEvent> Events { get; private set; } = [];

    internal void Resume(DateTimeOffset since)
    {
        exclusiveSince = since;
        readVersion = null;
    }

    internal void Sample(string? addOns, DateTimeOffset observedAt)
    {
        if (addOns is null || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(addOns)) is not { } profile) return;
        var path = Path.Combine(profile, "Logs", "interface.log");
        if (sourcePath is not null && !string.Equals(sourcePath, path, StringComparison.OrdinalIgnoreCase))
        {
            Events = [];
            readVersion = null;
        }
        sourcePath = path;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) return;
            var version = (info.Length, info.LastWriteTimeUtc);
            if (version == readVersion || version.Length == 0 || version.LastWriteTimeUtc < exclusiveSince.UtcDateTime
                || version.LastWriteTimeUtc > observedAt.UtcDateTime)
                return;

            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = (int)Math.Min(version.Length, TailLimit);
            var offset = version.Length - length;
            input.Position = offset;
            var bytes = new byte[length];
            input.ReadExactly(bytes);
            var first = offset == 0 ? 0 : Array.IndexOf(bytes, (byte)'\n') + 1;
            var last = Array.LastIndexOf(bytes, (byte)'\n');
            if (last < first) return;
            var text = Encoding.UTF8.GetString(bytes, first, last - first + 1).TrimStart('\uFEFF');
            var observed = EsoLoadingTimeline.ReadLines(text.Split('\n'), exclusiveSince, observedAt);
            if (observed.Length > 0) Events = EsoLoadingTimeline.Merge(Events.Concat(observed));
            readVersion = version;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
