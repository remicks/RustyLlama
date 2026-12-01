namespace RustyLlama;

/// <summary>A global keyboard shortcut such as "Ctrl+Alt+Space", parsed into RegisterHotKey modifier flags and a virtual-key code.</summary>
public sealed record Hotkey(uint Modifiers, uint VirtualKey, string Text)
{
    public const uint Alt = 0x1, Control = 0x2, Shift = 0x4, Windows = 0x8, NoRepeat = 0x4000;
    public static readonly string[] Presets = ["Ctrl+Alt+Space", "Ctrl+Shift+Space", "Ctrl+Alt+L", "Ctrl+Alt+K", "Ctrl+Shift+L", "Win+Alt+L", "None"];
    /// <summary>Returns null for "None", empty or unsupported text. At least one of Ctrl, Alt or Win is required so typing is never intercepted.</summary>
    public static Hotkey? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Equals("None", StringComparison.OrdinalIgnoreCase)) return null;
        uint modifiers = 0; uint? key = null; var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL" or "CONTROL": modifiers |= Control; break;
                case "ALT": modifiers |= Alt; break;
                case "SHIFT": modifiers |= Shift; break;
                case "WIN" or "WINDOWS": modifiers |= Windows; break;
                default:
                    if (key is not null) return null;
                    var p = part.ToUpperInvariant();
                    if (p == "SPACE") key = 0x20;
                    else if (p.Length == 1 && p[0] is >= 'A' and <= 'Z' or >= '0' and <= '9') key = p[0];
                    else if (p.Length is 2 or 3 && p[0] == 'F' && int.TryParse(p[1..], out var f) && f is >= 1 and <= 12) key = (uint)(0x70 + f - 1);
                    else return null;
                    break;
            }
        }
        if (key is null || (modifiers & (Control | Alt | Windows)) == 0) return null;
        return new Hotkey(modifiers | NoRepeat, key.Value, string.Join("+", parts));
    }
}

public static class OverlayLayout
{
    public static readonly string[] Corners = ["Top right", "Top left", "Bottom right", "Bottom left", "Custom"];
    /// <summary>Places a window of the given size in a corner of the work area, or keeps a custom position inside it.</summary>
    public static (double Left, double Top) Place(string corner, double width, double height, (double Left, double Top, double Width, double Height) work, double customLeft, double customTop, double margin = 16)
    {
        double right = work.Left + work.Width - width - margin, bottom = work.Top + work.Height - height - margin;
        var (left, top) = corner switch
        {
            "Top left" => (work.Left + margin, work.Top + margin),
            "Bottom right" => (right, bottom),
            "Bottom left" => (work.Left + margin, bottom),
            "Custom" when double.IsFinite(customLeft) && double.IsFinite(customTop) => (customLeft, customTop),
            _ => (right, work.Top + margin),
        };
        // Keep it on screen even if the display changed since the position was saved.
        return (Math.Clamp(left, work.Left, Math.Max(work.Left, work.Left + work.Width - width)), Math.Clamp(top, work.Top, Math.Max(work.Top, work.Top + work.Height - height)));
    }
}
