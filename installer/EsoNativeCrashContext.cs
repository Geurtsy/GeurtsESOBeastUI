using System.Globalization;
using System.Text.Json.Serialization;

namespace GeurtsESOBeastUI;

internal sealed record EsoNativeCrashContext(string? ClientVersion, int? Build, string? Mode, string? Renderer,
    DateTimeOffset? SessionStartedAt, DateTimeOffset? ClientTimestamp, double? UptimeSeconds,
    double? SecondsSinceLoad, string? GraphicsDriverVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool UsedUtcWallClock = false)
{
    private const long MetadataLimit = 128 * 1024;

    internal static EsoNativeCrashContext? Read(FileInfo file)
    {
        if (file.Length is <= 0 or > MetadataLimit || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            return null;

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var inExtra = false;
        foreach (var raw in File.ReadLines(file.FullName))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inExtra = line.Equals("[extra]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            var equals = line.IndexOf('=');
            if (inExtra && equals > 0) fields.TryAdd(line[..equals].Trim(), line[(equals + 1)..].Trim());
        }
        if (!string.Equals(fields.GetValueOrDefault("ProductName"), "eso", StringComparison.OrdinalIgnoreCase))
            return null;

        var version = Token(fields.GetValueOrDefault("Version"), 64);
        var build = int.TryParse(fields.GetValueOrDefault("exe.buildnum"), NumberStyles.None, CultureInfo.InvariantCulture,
            out var parsedBuild) && parsedBuild > 0 ? parsedBuild : (int?)null;
        var graphics = Version.TryParse(fields.GetValueOrDefault("gfx.description"), out var driver) ? driver.ToString() : null;
        return new EsoNativeCrashContext(version, build, Token(fields.GetValueOrDefault("client.mode"), 24),
            Token(fields.GetValueOrDefault("client.renderertype"), 24), Timestamp(fields.GetValueOrDefault("client.session_start_timestamp")),
            Timestamp(fields.GetValueOrDefault("client.timestamp")), Seconds(fields.GetValueOrDefault("client.uptime")),
            Seconds(fields.GetValueOrDefault("client.time_since_load")), graphics);
    }

    internal EsoNativeCrashContext AlignToObservedSession(DateTimeOffset? observedStart, DateTimeOffset observedCrash)
    {
        if (observedStart is not { } clientStart || SessionStartedAt is not { } session || ClientTimestamp is not { } crash
            || UptimeSeconds is not { } uptime || session.Offset == TimeSpan.Zero || session.Offset != crash.Offset
            || crash < session || Math.Abs((crash - session).TotalSeconds - uptime) > 2)
            return this;

        // Some native reports append a local offset to UTC clock readings.
        var utcStart = new DateTimeOffset(session.DateTime, TimeSpan.Zero);
        var utcCrash = new DateTimeOffset(crash.DateTime, TimeSpan.Zero);
        if (utcStart < clientStart.AddSeconds(-2) || utcStart > clientStart.AddSeconds(15)
            || utcCrash < observedCrash.AddMinutes(-1) || utcCrash > observedCrash.AddSeconds(2))
            return this;

        return this with { SessionStartedAt = utcStart, ClientTimestamp = utcCrash, UsedUtcWallClock = true };
    }

    private static string? Token(string? value, int maximum) =>
        value is { Length: > 0 } && value.Length <= maximum
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-') ? value : null;

    private static DateTimeOffset? Timestamp(string? value)
    {
        // client.timestamp may append an ESO frame counter after the ISO timestamp.
        var timestamp = value?.Split(' ', 2)[0];
        return DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed : null;
    }

    private static double? Seconds(string? value) =>
        double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
        && double.IsFinite(parsed) && parsed >= 0 ? parsed : null;
}
