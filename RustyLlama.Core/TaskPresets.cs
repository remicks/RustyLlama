using System.Text.RegularExpressions;
namespace RustyLlama;

/// <summary>Instructions added to new messages. <paramref name="Shortcut"/> is typed as "/shortcut" at the start of a message.</summary>
public sealed record TaskPreset(string Id, string Label, string Instructions, string Shortcut = "")
{
    public bool Custom => Id.StartsWith(TaskPresets.CustomPrefix, StringComparison.Ordinal);
    public override string ToString() => Label;
}
/// <summary>A preset the user wrote, as saved in settings.</summary>
public sealed class CustomPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Shortcut { get; set; } = "";
    public string Instructions { get; set; } = "";
}
/// <summary>The text and optional preset shortcut shared by chat preview and send.</summary>
public sealed record ResolvedChatDraft(string Text, TaskPreset? ShortcutPreset)
{
    public bool ChangesPresetOnly(int attachmentCount) => ShortcutPreset is not null && Text.Length == 0 && attachmentCount == 0;
}
public static class TaskPresets
{
    public const string CustomPrefix = "custom:";
    public const int MaxCustom = 30, MaxName = 40, MaxInstructions = 4000;
    public static IReadOnlyList<TaskPreset> All { get; } = [
        new("balanced", "Balanced chat", "Be clear, concise and useful. Ask when essential information is missing.", "chat"),
        new("coding", "Coding", "Prioritize correct, secure, stable and efficient code. Explain relevant tradeoffs and validation. Never invent test results.", "code"),
        new("reasoning", "Reasoning", "Check assumptions, evaluate alternatives, and give a concise justification and practical conclusion. State uncertainty.", "reason")
    ];
    /// <summary>Built-in presets followed by the user's own (invalid saved entries are skipped).</summary>
    public static IReadOnlyList<TaskPreset> For(Preferences settings) =>
        All.Concat(settings.CustomPresets.Where(c => Problem(c, settings.CustomPresets) is null).Select(c => new TaskPreset(CustomPrefix + c.Id, c.Name.Trim(), c.Instructions.Trim(), c.Shortcut.Trim().ToLowerInvariant()))).ToList();
    public static TaskPreset Find(string? id) => All.FirstOrDefault(p => p.Id == id) ?? All[0];
    public static TaskPreset Find(string? id, Preferences settings) => For(settings).FirstOrDefault(p => p.Id == id) ?? All[0];

    public static ResolvedChatDraft ResolveDraft(string text, Preferences settings)
    {
        var (preset, body) = ParseShortcut(text.Trim(), For(settings));
        return new(body, preset);
    }

    /// <summary>Why a custom preset can't be saved, or null if it can.</summary>
    public static string? Problem(CustomPreset preset, IEnumerable<CustomPreset> all)
    {
        var name = preset.Name.Trim(); var shortcut = preset.Shortcut.Trim().ToLowerInvariant();
        if (name.Length is 0 or > MaxName) return $"Give the preset a name of up to {MaxName} characters.";
        if (preset.Instructions.Trim().Length is 0 or > MaxInstructions) return $"Write instructions of up to {MaxInstructions:N0} characters.";
        if (shortcut.Length > 0 && !Regex.IsMatch(shortcut, "^[a-z0-9][a-z0-9-]{0,19}$")) return "Shortcuts use up to 20 letters, digits or dashes, with no spaces or slash.";
        var others = all.Where(o => o.Id != preset.Id).ToList();
        if (All.Any(p => p.Label.Equals(name, StringComparison.OrdinalIgnoreCase)) || others.Any(o => o.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase))) return "Another preset already has this name.";
        if (shortcut.Length > 0 && (All.Any(p => p.Shortcut == shortcut) || others.Any(o => o.Shortcut.Trim().Equals(shortcut, StringComparison.OrdinalIgnoreCase)))) return "/" + shortcut + " is already used by another preset.";
        return null;
    }
    /// <summary>
    /// "/code fix this" → the Coding preset and "fix this". Only a known shortcut followed by a space or the end counts, so a
    /// message that starts with a path such as "/etc/hosts" is sent unchanged.
    /// </summary>
    public static (TaskPreset? Preset, string Text) ParseShortcut(string text, IReadOnlyList<TaskPreset> presets)
    {
        var m = Regex.Match(text, @"^/([A-Za-z0-9-]{1,20})(?:\s+|$)");
        if (!m.Success) return (null, text);
        var preset = presets.FirstOrDefault(p => p.Shortcut.Length > 0 && p.Shortcut.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
        return preset is null ? (null, text) : (preset, text[m.Length..].Trim());
    }
}

/// <summary>One-click requests about text on the clipboard, for the floating chat bar.</summary>
public static class QuickActions
{
    public const int MaxText = 7000;
    public static IReadOnlyList<(string Key, string Label)> All { get; } = [("explain", "Explain"), ("summarize", "Summarize"), ("fix", "Fix"), ("translate", "Translate")];
    /// <summary>Reads once on explicit action, only for the app-owned local backend.</summary>
    public static string? BuildForOwnedModel(IChatBackend? backend, string key, Func<string> readClipboard, string language)
    {
        if (backend is not LocalChatBackend) return null;
        var current = readClipboard();
        return string.IsNullOrWhiteSpace(current) ? null : Build(key, current, language);
    }
    /// <summary>The message to send, with the clipboard text quoted below the request (cut to <see cref="MaxText"/> characters).</summary>
    public static string Build(string key, string text, string language)
    {
        var body = text.Trim();
        var cut = body.Length > MaxText;
        if (cut) body = body[..MaxText];
        var request = key switch
        {
            "explain" => "Explain what this means or does, in plain language.",
            "summarize" => "Summarize this in a few short bullet points.",
            "fix" => "Fix any mistakes in this (spelling, grammar or code bugs). Reply with the corrected version, then list what you changed.",
            "translate" => $"Translate this into {language}. If it is already in {language}, translate it into English.",
            _ => throw new ArgumentException("Unknown quick action.", nameof(key)),
        };
        return request + (cut ? $" (Only the first {MaxText:N0} characters are included.)" : "") + "\n\n\"\"\"\n" + body + "\n\"\"\"";
    }
}
