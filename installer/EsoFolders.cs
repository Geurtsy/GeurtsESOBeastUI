namespace GeurtsESOBeastUI;

internal static class EsoFolders
{
    private const string GameFolder = "Elder Scrolls Online";
    private static readonly string[] Profiles = ["live", "liveeu"];
    private static readonly string[] OneDriveVariables = ["OneDrive", "OneDriveConsumer", "OneDriveCommercial"];

    internal static string? DetectAddOns() => DetectAddOns(DocumentRoots());

    internal static string? DetectAddOns(IEnumerable<string> documentRoots) =>
        documentRoots.Where(Path.IsPathFullyQualified)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany((documents, priority) => Profiles.Select(profile => GetCandidate(
                Path.Combine(documents, GameFolder, profile), priority)))
            .Where(candidate => candidate.Evidence > 0)
            .OrderByDescending(candidate => candidate.Evidence)
            .ThenBy(candidate => candidate.Priority)
            .ThenByDescending(candidate => candidate.LastUsed)
            .Select(candidate => candidate.AddOns)
            .FirstOrDefault();

    internal static bool IsStandardAddOnsPath(string path) =>
        DocumentRoots().SelectMany(documents => Profiles.Select(profile => Path.Combine(documents, GameFolder, profile, "AddOns")))
            .Contains(Path.TrimEndingDirectorySeparator(path), StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> DocumentRoots()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify);
        if (Path.IsPathFullyQualified(documents)) yield return documents;

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (Path.IsPathFullyQualified(profile))
        {
            yield return Path.Combine(profile, "Documents");
            yield return Path.Combine(profile, "OneDrive", "Documents");
        }

        foreach (var variable in OneDriveVariables)
        {
            var root = Environment.GetEnvironmentVariable(variable);
            if (root is not null && Path.IsPathFullyQualified(root)) yield return Path.Combine(root, "Documents");
        }
    }

    private static Candidate GetCandidate(string profile, int priority)
    {
        var addOns = Path.Combine(profile, "AddOns");
        var userSettings = Path.Combine(profile, "UserSettings.txt");
        var addonSettings = Path.Combine(profile, "AddOnSettings.txt");
        var hasUserSettings = File.Exists(userSettings);
        var hasAddonSettings = File.Exists(addonSettings);
        var evidence = hasUserSettings ? 3
            : hasAddonSettings || Directory.Exists(Path.Combine(profile, "SavedVariables")) ? 2
            : Directory.Exists(addOns) ? 1 : 0;
        var lastUsed = hasUserSettings ? File.GetLastWriteTimeUtc(userSettings) : DateTime.MinValue;
        if (hasAddonSettings)
        {
            var lastAddonSettings = File.GetLastWriteTimeUtc(addonSettings);
            if (lastAddonSettings > lastUsed) lastUsed = lastAddonSettings;
        }
        return new Candidate(addOns, priority, evidence, lastUsed);
    }

    private sealed record Candidate(string AddOns, int Priority, int Evidence, DateTime LastUsed);
}
