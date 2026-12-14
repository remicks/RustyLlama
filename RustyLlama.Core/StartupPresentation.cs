namespace RustyLlama;

/// <summary>Controls presentation without opting the user into Windows sign-in startup.</summary>
public static class StartupPresentation
{
    public static bool ShouldReveal(IReadOnlyCollection<string> arguments, bool startInTray)
    {
        // A desktop shortcut can explicitly launch hidden without touching the Windows Run entry.
        if (arguments.Contains("--launch-to-tray")) return false;
        // The updater passes --tray only when the old instance was already hidden.
        if (arguments.Contains("--after-update")) return !arguments.Contains("--tray");
        // Normal launch and the existing Windows Run entry both honor the same separate preference.
        return !startInTray;
    }
}
