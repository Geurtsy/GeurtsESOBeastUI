using System.Globalization;
using System.Xml.Linq;

namespace GeurtsESOBeastUI;

internal sealed record EsoApplicationHang(int ProcessId, DateTimeOffset StartedAt, DateTimeOffset OccurredAt)
{
    internal static EsoApplicationHang? Read(string xml, DateTimeOffset occurredAt)
    {
        var data = XDocument.Parse(xml).Descendants().Where(element => element.Name.LocalName == "Data");
        string? Field(string name) => data.FirstOrDefault(element => (string?)element.Attribute("Name") == name)?.Value;

        if (!TryReadHex(Field("ProcessId"), out var pid) || pid is <= 0 or > int.MaxValue
            || !TryReadHex(Field("StartTime"), out var started) || started <= 0)
            return null;

        try
        {
            var startedAt = new DateTimeOffset(DateTime.FromFileTimeUtc(started));
            return startedAt <= occurredAt ? new EsoApplicationHang((int)pid, startedAt, occurredAt) : null;
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static bool TryReadHex(string? value, out long parsed)
    {
        if (value?.StartsWith("0x", StringComparison.OrdinalIgnoreCase) == true) value = value[2..];
        return long.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out parsed);
    }
}
