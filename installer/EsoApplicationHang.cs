using System.Globalization;
using System.Xml.Linq;

namespace GeurtsESOBeastUI;

internal sealed record EsoApplicationHang(int ProcessId, DateTimeOffset StartedAt, DateTimeOffset OccurredAt,
    IReadOnlyList<EsoProcessSample>? RecentSamples = null, string? ApplicationVersion = null, string? HangType = null,
    uint? TerminationTime = null, Guid? ReportId = null)
{
    internal static EsoApplicationHang? Read(string xml, DateTimeOffset occurredAt)
    {
        var data = XDocument.Parse(xml).Descendants().Where(element => element.Name.LocalName == "Data");
        string? Field(string name) => data.FirstOrDefault(element => (string?)element.Attribute("Name") == name)?.Value;

        if (EsoProcessIdentity.FromWindowsEvent(Field("ProcessId"), Field("StartTime"), occurredAt) is not { } process)
            return null;

        var hangType = Field("HangType")?.Trim();
        var applicationVersion = Version.TryParse(Field("AppVersion"), out var version) ? version.ToString() : null;
        uint? terminationTime = uint.TryParse(Field("TerminationTime"), NumberStyles.None, CultureInfo.InvariantCulture,
            out var termination) ? termination : null;
        Guid? reportId = Guid.TryParse(Field("ReportId"), out var id) && id != Guid.Empty ? id : null;
        return new EsoApplicationHang(process.ProcessId, process.StartedAt, occurredAt, ApplicationVersion: applicationVersion,
            HangType: hangType is { Length: > 0 and <= 80 } && !hangType.Any(char.IsControl) ? hangType : null,
            TerminationTime: terminationTime, ReportId: reportId);
    }
}
