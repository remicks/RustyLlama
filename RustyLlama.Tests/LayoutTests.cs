using RustyLlama;
internal static class LayoutTests
{
    public static void Run(string root, Action<bool, string> check)
    {
        var work = new ScreenArea(0, 0, 2560, 1400);
        check(SidebarLayout.Dock(work, "Right", 400) == new ScreenArea(2160, 0, 2560, 1400) && SidebarLayout.Dock(work, "Left", 400) == new ScreenArea(0, 0, 400, 1400), "Sidebar docks to the chosen edge at full height");
        check(SidebarLayout.PixelWidth(400, 144, 2560) == 600 && SidebarLayout.PixelWidth(480, 96, 800) == 400 && SidebarLayout.PixelWidth(999, 96, 2560) == 400, "Sidebar width scales with DPI, keeps half the screen free and rejects odd widths");
        check(SidebarLayout.FitWindow(new ScreenArea(3000, -50, 4100, 730), work) == new ScreenArea(1460, 0, 2560, 780), "Off-screen windows are pulled back onto the work area");
        var odd = new SidebarOptions(true, false, "Top", @"C:\evil", 123).Normalize();
        check(odd is { Edge: "Right", Monitor: "Current", Width: 400 } && SidebarLayout.ValidMonitor(@"\\.\DISPLAY2"), "Sidebar settings normalize unexpected values");
        var store = new ProfileStore(Path.Combine(root, "prefs"));
        var p = store.Load(); p.SidebarEnabled = true; p.SidebarEdge = "Left"; p.SidebarWidth = 440; p.ChatStyle = "discord"; p.ChatTimestamps = false; p.ChatDensity = "compact"; store.Save(p);
        var back = store.Load();
        check(back is { SidebarEnabled: true, SidebarEdge: "Left", SidebarWidth: 440, ChatStyle: "discord", ChatTimestamps: false, ChatDensity: "compact", ChatAvatars: true }, "Sidebar and chat style settings persist");
    }
}
