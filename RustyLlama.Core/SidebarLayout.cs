namespace RustyLlama;

// Ported from Rusty's PC Toolkit (RMPCS.Core/SidebarLayout.cs).
public readonly record struct ScreenArea(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>Snapshot of the sidebar preferences the dock acts on.</summary>
public sealed record SidebarOptions(bool Enabled = false, bool ReserveSpace = false, string Edge = "Right", string Monitor = "Current", int Width = 400)
{
    public static readonly int[] Widths = [360, 400, 440, 480];
    public SidebarOptions Normalize() => this with
    {
        Edge = Edge == "Left" ? "Left" : "Right",
        Monitor = SidebarLayout.ValidMonitor(Monitor) ? Monitor : "Current",
        Width = Widths.Contains(Width) ? Width : 400,
    };
    public static SidebarOptions From(Preferences p) => new SidebarOptions(p.SidebarEnabled, p.SidebarReserveSpace, p.SidebarEdge, p.SidebarMonitor, p.SidebarWidth).Normalize();
}

public static class SidebarLayout
{
    public static ScreenArea FitWindow(ScreenArea window, ScreenArea work, bool center = false)
    {
        if (work.Width <= 0 || work.Height <= 0) throw new ArgumentException("No usable monitor work area.");
        int width = Math.Clamp(window.Width, 1, work.Width), height = Math.Clamp(window.Height, 1, work.Height);
        int left = center ? work.Left + (work.Width - width) / 2 : Math.Clamp(window.Left, work.Left, work.Right - width);
        int top = center ? work.Top + (work.Height - height) / 2 : Math.Clamp(window.Top, work.Top, work.Bottom - height);
        return new(left, top, left + width, top + height);
    }
    public static bool ValidMonitor(string? value) => value == "Current" ||
        (value is { Length: > 11 and <= 24 } && value.StartsWith(@"\\.\DISPLAY", StringComparison.Ordinal) && value[11..].All(c => c is >= '0' and <= '9'));

    public static int PixelWidth(int logicalWidth, uint dpi, int availableWidth)
    {
        if (availableWidth <= 0) throw new ArgumentOutOfRangeException(nameof(availableWidth));
        int width = SidebarOptions.Widths.Contains(logicalWidth) ? logicalWidth : 400;
        double scale = dpi is >= 96 and <= 768 ? dpi / 96.0 : 1;
        // Leave at least half the monitor available to other applications.
        return Math.Clamp((int)Math.Round(width * scale), 1, Math.Max(1, availableWidth / 2));
    }

    public static ScreenArea Dock(ScreenArea area, string edge, int width)
    {
        if (area.Width <= 0 || area.Height <= 0) throw new ArgumentException("No usable monitor area.");
        width = Math.Clamp(width, 1, area.Width);
        return edge == "Left" ? area with { Right = area.Left + width } : area with { Left = area.Right - width };
    }
}
