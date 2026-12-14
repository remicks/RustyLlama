namespace RustyLlama;

/// <summary>Applies only appearance fields and restores them if persistence fails.</summary>
public static class AppearanceOptions
{
    public static bool TrySave(Preferences target, Preferences pending, Func<bool> save)
    {
        var previous = new Preferences();
        Copy(target, previous);
        Copy(pending, target);
        var committed = false;
        try { return committed = save(); }
        finally { if (!committed) Copy(previous, target); }
    }

    private static void Copy(Preferences from, Preferences to)
    {
        to.ThemeMode = from.ThemeMode;
        to.AccentName = from.AccentName;
        to.CustomAccent = from.CustomAccent;
        to.UiFont = from.UiFont;
        to.ChatStyle = from.ChatStyle;
        to.ChatDensity = from.ChatDensity;
        to.ChatTimestamps = from.ChatTimestamps;
        to.ChatAvatars = from.ChatAvatars;
    }
}
