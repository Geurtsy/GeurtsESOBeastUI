using System.Xml.Linq;

namespace GeurtsESOBeastUI;

internal sealed record EsoApplicationHang(int ProcessId, DateTimeOffset StartedAt, DateTimeOffset OccurredAt,
    IReadOnlyList<EsoProcessSample>? RecentSamples = null)
{
    internal static EsoApplicationHang? Read(string xml, DateTimeOffset occurredAt)
    {
        var data = XDocument.Parse(xml).Descendants().Where(element => element.Name.LocalName == "Data");
        string? Field(string name) => data.FirstOrDefault(element => (string?)element.Attribute("Name") == name)?.Value;

        return EsoProcessIdentity.FromWindowsEvent(Field("ProcessId"), Field("StartTime"), occurredAt) is { } process
            ? new EsoApplicationHang(process.ProcessId, process.StartedAt, occurredAt) : null;
    }
}
