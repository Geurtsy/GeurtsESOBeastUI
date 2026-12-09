using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace GeurtsESOBeastUI;

internal sealed record CrashSummary(
    DateTimeOffset OccurredAt, bool ReporterOnly, string? ClientVersion, string? ClientBuild,
    string? Module, string? ModuleVersion, string? ExceptionCode, string? Offset, string? HudVersion, string? MinimapVersion)
{
    [JsonIgnore]
    internal Guid? WindowsReportId { get; init; }
    [JsonIgnore]
    internal EsoApplicationError? WindowsError { get; init; }

    private static readonly HashSet<string> KnownModules = new(StringComparer.OrdinalIgnoreCase)
    {
        "eso64.exe", "eso.exe", "ntdll.dll", "kernelbase.dll", "kernel32.dll", "d3d11.dll", "dxgi.dll",
        "nvwgf2umx.dll", "nvldumdx.dll", "amdxx64.dll", "atidxx64.dll", "igd10iumd64.dll", "ucrtbase.dll",
    };

    internal static CrashSummary FromEvent(EventRecord record, UpdaterSettings settings)
    {
        var data = XDocument.Parse(record.ToXml()).Descendants().Where(element => element.Name.LocalName == "Data")
            .ToDictionary(element => element.Attribute("Name")?.Value ?? "", element => element.Value, StringComparer.Ordinal);
        string? Field(string name) => data.GetValueOrDefault(name);
        var occurredAt = new DateTimeOffset(record.TimeCreated?.ToUniversalTime() ?? DateTime.UtcNow);
        var process = EsoProcessIdentity.FromWindowsEvent(Field("ProcessId"), Field("ProcessCreationTime"), occurredAt);
        return Create(occurredAt, false, Field("AppVersion"), Field("AppTimeStamp"),
            Field("ModuleName"), Field("ModuleVersion"), Field("ExceptionCode"), Field("FaultingOffset"), settings) with
        {
            WindowsReportId = Guid.TryParse(Field("IntegratorReportId"), out var id) ? id : null,
            WindowsError = process is { } identity ? new EsoApplicationError(identity, occurredAt,
                PublicHex(Field("ExceptionCode"), 8)) : null
        };
    }

    internal static CrashSummary Create(DateTimeOffset time, bool reporterOnly, string? clientVersion, string? build,
        string? module, string? moduleVersion, string? exception, string? offset, UpdaterSettings settings)
    {
        var addOns = settings.ResolveAddOnsPath();
        return new CrashSummary(time, reporterOnly, clientVersion, build, module, moduleVersion, exception, offset,
            ReadAddonVersion(addOns, "GeurtsWoodlandHUD"), ReadAddonVersion(addOns, "GeurtsESOBeastMinimap")).Redacted();
    }

    internal CrashSummary Redacted()
    {
        var known = Module is not null && KnownModules.Contains(Module);
        return this with
        {
            ClientVersion = PublicVersion(ClientVersion), ClientBuild = PublicHex(ClientBuild, 8),
            Module = known ? Module!.ToLowerInvariant() : null,
            ModuleVersion = known ? PublicVersion(ModuleVersion) : null,
            ExceptionCode = PublicHex(ExceptionCode, 8),
            Offset = known ? PublicHex(Offset, 8) : null,
            HudVersion = PublicVersion(HudVersion), MinimapVersion = PublicVersion(MinimapVersion),
        };
    }

    internal string Signature()
    {
        var key = string.Join('|', ReporterOnly, ClientVersion, ClientBuild, Module, ModuleVersion, ExceptionCode, Offset, HudVersion, MinimapVersion);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
    }

    internal string IssueBody() =>
        $"""
        ESOBeast captured a crash diagnostic on {OccurredAt.UtcDateTime:yyyy-MM-dd} UTC.

        | Field | Value |
        | --- | --- |
        | Evidence | {(ReporterOnly ? "ESO crash reporter observed" : "Windows Application Error 1000")} |
        | ESO executable version | {ClientVersion ?? "Unavailable"} |
        | ESO executable build stamp | {ClientBuild ?? "Unavailable"} |
        | Exception code | {ExceptionCode ?? "Unavailable"} |
        | Faulting module | {Module ?? "Unknown or unlisted"} |
        | Module version | {ModuleVersion ?? "Unavailable"} |
        | Module offset | {Offset ?? "Unavailable"} |
        | ESOBeast HUD | {HudVersion ?? "Unavailable"} |
        | ESOBeast minimap | {MinimapVersion ?? "Unavailable"} |

        This is an automated crash summary. It does not establish the cause of the crash.
        """;

    private static string? ReadAddonVersion(string? addOns, string name)
    {
        if (addOns is null) return null;
        try
        {
            const string prefix = "## Version:";
            var manifest = AddonInstaller.GetManifestPath(Path.Combine(addOns, name), name);
            var value = File.ReadLines(manifest).FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
            return value?[prefix.Length..].Trim();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static string? PublicVersion(string? value) => Version.TryParse(value, out var version) ? version.ToString() : null;

    private static string? PublicHex(string? value, int digits)
    {
        if (value is null) return null;
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) value = value[2..];
        value = value.TrimStart('0');
        if (value.Length == 0) value = "0";
        return value.Length <= digits && uint.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var parsed)
            ? $"0x{parsed:x8}" : null;
    }
}
