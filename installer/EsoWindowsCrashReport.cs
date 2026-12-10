using System.Globalization;
using System.Text.Json.Serialization;

namespace GeurtsESOBeastUI;

internal sealed record EsoApplicationError(EsoProcessIdentity Process, DateTimeOffset OccurredAt, string? ExceptionCode,
    string? ApplicationVersion = null, string? FaultModule = null, string? ModuleVersion = null, string? FaultOffset = null,
    IReadOnlyList<EsoProcessSample>? RecentSamples = null, [property: JsonIgnore] string? GamePath = null)
{
    internal static readonly TimeSpan ExitMatchWindow = TimeSpan.FromMinutes(2);

    internal bool Matches(EsoProcessExit exit) =>
        Process == new EsoProcessIdentity(exit.ProcessId, exit.StartedAt)
        && (exit.OccurredAt - OccurredAt).Duration() < ExitMatchWindow;

    internal static EsoApplicationError? Read(IReadOnlyDictionary<string, string> fields, DateTimeOffset occurredAt)
    {
        string? Field(string name) => fields.GetValueOrDefault(name);
        if (EsoProcessIdentity.FromWindowsEvent(Field("ProcessId"), Field("ProcessCreationTime"), occurredAt) is not { } process)
            return null;

        var module = Field("ModuleName")?.Trim();
        if (module is not { Length: > 0 and <= 128 }
            || !module.All(character => char.IsAsciiLetterOrDigit(character) || character is ' ' or '.' or '-' or '_'))
            module = null;
        return new EsoApplicationError(process, occurredAt, NormalizeHex(Field("ExceptionCode"), 8),
            NormalizeVersion(Field("AppVersion")), module, NormalizeVersion(Field("ModuleVersion")),
            NormalizeHex(Field("FaultingOffset"), 16), GamePath: Field("AppPath"));
    }

    private static string? NormalizeVersion(string? value) =>
        Version.TryParse(value, out var version) ? version.ToString() : null;

    private static string? NormalizeHex(string? value, int digits)
    {
        if (value?.StartsWith("0x", StringComparison.OrdinalIgnoreCase) == true) value = value[2..];
        if (!ulong.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var parsed)
            || (digits == 8 && parsed > uint.MaxValue)) return null;
        return "0x" + parsed.ToString(digits == 8 ? "x8" : "x16", CultureInfo.InvariantCulture);
    }
}

internal sealed record EsoWindowsCrashReport(
    string? GameVersion, string? GameBuild, string? FaultModule, string? ModuleVersion,
    string? ExceptionCode, string? FaultSignature, IReadOnlyList<string> GraphicsModules)
{
    private const int ReportLimit = 512 * 1024;
    private static readonly HashSet<string> GraphicsModulesToKeep = new(StringComparer.OrdinalIgnoreCase)
    {
        "d3d11.dll", "dxgi.dll", "nvwgf2umx.dll", "nvldumdx.dll", "amdxx64.dll", "atidxx64.dll",
        "igd10iumd64.dll", "gameoverlayrenderer64.dll", "nvspcap64.dll", "nvppex.dll",
        "discordhook64.dll", "RTSSHooks64.dll", "graphics-hook64.dll", "reshade64.dll",
    };

    internal static EsoWindowsCrashReport? Find(IEnumerable<string> roots, Guid reportId, DateTimeOffset occurredAt)
    {
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                // Queue processing can change directory timestamps. Prefer nearby records and match by report ID.
                var candidates = new DirectoryInfo(root).EnumerateDirectories("AppCrash_eso*.exe_*")
                    .Where(item => (item.Attributes & FileAttributes.ReparsePoint) == 0)
                    .OrderBy(item => (item.LastWriteTimeUtc - occurredAt.UtcDateTime).Duration());
                foreach (var candidate in candidates)
                {
                    var report = new FileInfo(Path.Combine(candidate.FullName, "Report.wer"));
                    if (ReadSnapshot(report, reportId) is { } result) return result;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private static EsoWindowsCrashReport? ReadSnapshot(FileInfo report, Guid reportId)
    {
        try
        {
            if (!report.Exists || report.Length <= 0 || report.Length > ReportLimit
                || (report.Attributes & FileAttributes.ReparsePoint) != 0)
                return null;
            var length = report.Length;
            var savedAt = report.LastWriteTimeUtc;
            using var stream = new FileStream(report.FullName, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            if (Read(reader, reportId) is { } result && stream.Length == length
                && File.GetLastWriteTimeUtc(report.FullName) == savedAt)
                return result;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static EsoWindowsCrashReport? Read(TextReader reader, Guid reportId)
    {
        var signature = new string?[8];
        var modules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matchesId = false;
        while (reader.ReadLine() is { } line)
        {
            var equals = line.IndexOf('=');
            if (equals <= 0) continue;
            var key = line[..equals];
            var value = line[(equals + 1)..];
            if (key == "IntegratorReportIdentifier")
            {
                if (!Guid.TryParse(value, out var parsed) || parsed != reportId) return null;
                matchesId = true;
            }
            else if (key.Length == 12 && key.StartsWith("Sig[", StringComparison.Ordinal)
                && key.AsSpan(5).SequenceEqual("].Value") && key[4] is >= '0' and <= '7' && value.Length <= 128)
                signature[key[4] - '0'] = value;
            else if (key.StartsWith("LoadedModule[", StringComparison.Ordinal))
            {
                var module = Path.GetFileName(value);
                if (GraphicsModulesToKeep.Contains(module)) modules.Add(module.ToLowerInvariant());
            }
        }

        if (!matchesId || (!string.Equals(signature[0], "eso64.exe", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(signature[0], "eso.exe", StringComparison.OrdinalIgnoreCase))
            || signature[3] is null || signature[6] is null || signature[7] is null)
            return null;
        return new EsoWindowsCrashReport(signature[1], signature[2], signature[3], signature[4], signature[6],
            signature[7], modules.Order(StringComparer.Ordinal).ToArray());
    }
}
