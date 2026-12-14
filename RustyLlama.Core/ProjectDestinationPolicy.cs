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
}
