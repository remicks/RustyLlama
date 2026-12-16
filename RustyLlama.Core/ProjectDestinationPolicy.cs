namespace RustyLlama;

public sealed record ProjectDestinationRule(string Kind, string Identity, string Label);

public static class ProjectDestinationPolicy
{
    public static bool Allows(string? projectId, Project? persistedProject, ChatDestination destination)
    {
        if (!destination.IsRemote || projectId is null) return true;
        return persistedProject?.Id == projectId && persistedProject.Destinations?.Any(rule =>
            rule is not null && rule.Kind == destination.Kind && rule.Identity == destination.Identity) == true;
    }
    /// <summary>A rule saved by RustyLlama 1.0.0 or earlier, whose identity was tied to the API key or encrypted credential.</summary>
    public static bool IsLegacy(ProjectDestinationRule? rule) =>
        rule?.Identity is { } identity && !identity.StartsWith(ChatDestination.StablePrefix, StringComparison.Ordinal);
    public static bool HasLegacyRule(Project? project, string kind) =>
        project?.Destinations?.Any(rule => IsLegacy(rule) && rule!.Kind == kind) == true;
    /// <summary>Moves an old rule that matches <paramref name="legacyIdentity"/> (the destination's identity in the old format, with today's key) to the
    /// destination's stable identity, so a later key change no longer breaks it and the key hash is no longer kept. Returns true when the project changed.</summary>
    public static bool MigrateLegacy(Project project, ChatDestination destination, string legacyIdentity)
    {
        if (!destination.IsRemote || !destination.Identity.StartsWith(ChatDestination.StablePrefix, StringComparison.Ordinal) || project.Destinations is not { } rules) return false;
        int index = rules.FindIndex(rule => IsLegacy(rule) && rule.Kind == destination.Kind && rule.Identity == legacyIdentity);
        if (index < 0) return false;
        var label = rules[index].Label;
        rules.RemoveAt(index);
        if (!rules.Any(rule => rule is not null && rule.Kind == destination.Kind && rule.Identity == destination.Identity))
            rules.Insert(index, new(destination.Kind, destination.Identity, label));
        return true;
    }
}
