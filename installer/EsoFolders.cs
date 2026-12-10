namespace GeurtsESOBeastUI;

internal static class EsoFolders
{
    private const string GameFolder = "Elder Scrolls Online";
    private const int UserSettingsEvidence = 3;
    private static readonly string[] Profiles = ["live", "liveeu"];
    private static readonly string[] OneDriveVariables = ["OneDrive", "OneDriveConsumer", "OneDriveCommercial"];

    internal static string? DetectAddOns() => DetectAddOns(DocumentRoots());

    internal static string? DetectAddOns(IEnumerable<string> documentRoots) =>
        DetectAddOns(documentRoots, Profiles);

    private static string? DetectAddOns(IEnumerable<string> documentRoots, string[] profiles, bool forCrash = false) =>
        documentRoots.Where(Path.IsPathFullyQualified)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany((documents, priority) => profiles.Select(profile => GetCandidate(
                Path.Combine(documents, GameFolder, profile), priority)))
            .Where(candidate => forCrash ? HasCrashProfile(Path.GetDirectoryName(candidate.AddOns)!) : candidate.Evidence > 0)
            .OrderByDescending(candidate => candidate.Evidence)
            .ThenBy(candidate => candidate.Priority)
            .ThenByDescending(candidate => candidate.LastUsed)
            .Select(candidate => candidate.AddOns)
            .FirstOrDefault();

    internal static string? ResolveCrashAddOns(string? configured, string? gamePath) =>
        ResolveCrashAddOns(configured, gamePath, DocumentRoots());

    internal static string? ResolveCrashAddOns(string? configured, string? gamePath, IEnumerable<string> documentRoots)
    {
        if (gamePath is null || !Path.IsPathFullyQualified(gamePath)) return null;
        var clientChannel = Channel(gamePath);
        if (clientChannel == ClientChannel.Unknown) return configured;

        var testClient = clientChannel == ClientChannel.Test;
        var configuredProfile = configured is null ? null : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(configured));
        var configuredForTest = string.Equals(Path.GetFileName(configuredProfile), "pts", StringComparison.OrdinalIgnoreCase);
        if (configuredProfile is not null && testClient == configuredForTest && HasCrashProfile(configuredProfile))
            return configured;

        var gameSettings = configuredProfile is null ? null : Path.GetDirectoryName(configuredProfile);
        var preferredDocuments = string.Equals(Path.GetFileName(gameSettings), GameFolder, StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(gameSettings) : null;
        var roots = preferredDocuments is null ? documentRoots : documentRoots.Prepend(preferredDocuments);
        return DetectAddOns(roots, testClient ? ["pts"] : Profiles, forCrash: true);
    }

    private static bool HasCrashProfile(string profile) =>
        File.Exists(Path.Combine(profile, "UserSettings.txt")) || Directory.Exists(Path.Combine(profile, "Errors"));

    internal static bool CouldShareCrashProfile(string? firstGame, string? secondGame)
    {
        var first = Channel(firstGame);
        var second = Channel(secondGame);
        return first == ClientChannel.Unknown || second == ClientChannel.Unknown || first == second;
    }

    private static ClientChannel Channel(string? gamePath)
    {
        var client = Path.GetDirectoryName(gamePath);
        var game = Path.GetDirectoryName(client);
        var install = Path.GetFileName(Path.GetDirectoryName(game));
        if (string.Equals(install, "The Elder Scrolls Online PTS", StringComparison.OrdinalIgnoreCase))
            return ClientChannel.Test;
        if (string.Equals(install, "The Elder Scrolls Online", StringComparison.OrdinalIgnoreCase))
            return ClientChannel.Live;
        return ClientChannel.Unknown;
    }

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
        var evidence = hasUserSettings ? UserSettingsEvidence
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
    private enum ClientChannel { Unknown, Live, Test }
}
