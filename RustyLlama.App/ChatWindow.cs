using System.Windows.Automation;
using System.Windows.Controls.Primitives;
namespace RustyLlama;

/// <summary>
/// The chat on its own: the main window's chat panel (conversation, options and composer) is moved in here, so a reply that
/// is streaming keeps going. A one-line model status with Start and Stop sits on top. "Dock to side" pins this window to the
/// screen edge the same way Sidebar mode pins the main window; closing it puts the chat back into the main window.
/// </summary>
internal sealed class ChatWindow : Window
{
    private readonly App app;
    private readonly Action<string> report;
    private SidebarDock? dock;
    internal Grid Host { get; } = new();
    internal TextBlock Status { get; } = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    internal Button StartButton { get; } = new() { Content = "Start", MinWidth = 64, Margin = new(0, 0, 6, 0) };
    internal Button StopButton { get; } = new() { Content = "Stop", Margin = new(0, 0, 6, 0) };
    internal Button DockButton { get; } = new() { Margin = new(0), Width = 38, Padding = new(0) };
    internal bool Docked => app.Settings.ChatWindowDocked;
    /// <summary>Set while the main window takes the chat back, so closing doesn't ask for it again.</summary>
    internal bool Releasing { get; set; }
    internal bool IsClosing { get; private set; }
    internal event Action? AttachRequested;

    internal ChatWindow(App app, Action<string> report)
    {
        this.app = app; this.report = report;
        Title = "RustyLlama chat"; Icon = Application.Current.MainWindow?.Icon;
        Width = Math.Clamp(app.Settings.ChatWindowWidth, 360, 2400); Height = Math.Clamp(app.Settings.ChatWindowHeight, 420, 2400);
        MinWidth = 340; MinHeight = 420; WindowStartupLocation = WindowStartupLocation.CenterScreen; UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "TextBrush"); SetResourceReference(FontFamilyProperty, "UiFontFamily"); FontSize = 14;
        StartButton.SetResourceReference(StyleProperty, "PrimaryButton");

        var bar = new DockPanel { Margin = new(0, 0, 0, 10), LastChildFill = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { StartButton, StopButton, DockButton }) buttons.Children.Add(b);
        DockPanel.SetDock(buttons, Dock.Right); bar.Children.Add(buttons);
        bar.Children.Add(Status);
        var root = new DockPanel { Margin = new(12, 10, 12, 12) };
        DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar); root.Children.Add(Host);
        Content = root;

        DockButton.Click += (_, _) => SetDocked(!Docked);
        SourceInitialized += (_, _) =>
        {
            ThemeManager.TitleBar(this);
            try { dock = new SidebarDock(this, report); } catch (Exception ex) { report("Docking is unavailable: " + ex.Message); }
            if (Docked) dock?.Configure(Options(true));
        };
        Closing += (_, e) =>
        {
            if (!Docked && WindowState == WindowState.Normal) { app.Settings.ChatWindowWidth = Math.Round(ActualWidth); app.Settings.ChatWindowHeight = Math.Round(ActualHeight); app.Save(); }
            // Closing it (the X, Alt+F4) puts the chat back into the main window before this window goes away.
            IsClosing = true;
            if (!Releasing && !Dispatcher.HasShutdownStarted) AttachRequested?.Invoke();
        };
        Closed += (_, _) => { dock?.Dispose(); dock = null; };
        UpdateDockButton();
    }
    private static TextBlock Glyph(string glyph) => new() { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    /// <summary>Uses the edge, monitor, width and reserve-space choices from Settings › Sidebar mode.</summary>
    private SidebarOptions Options(bool enabled) => SidebarOptions.From(app.Settings) with { Enabled = enabled };
    internal void SetDocked(bool docked)
    {
        if (!docked && Docked) dock?.Configure(Options(false));
        app.Settings.ChatWindowDocked = docked; app.Save();
        if (docked) dock?.Configure(Options(true));
        UpdateDockButton();
    }
    private void UpdateDockButton()
    {
        var text = Docked ? "Undock" : "Dock to side";
        DockButton.Content = Glyph(Docked ? "\uE8A7" : "\uE90C");
        DockButton.ToolTip = Docked ? "Undock: make this a normal window again" : "Dock to side: pin the chat to the edge of the screen (uses the Sidebar mode settings)";
        AutomationProperties.SetName(DockButton, text);
    }
    /// <summary>Mirrors the main window's model status and button states.</summary>
    internal void UpdateStatus(string text, bool canStart, bool canStop)
    {
        // Only the button that applies shows, so the conversation keeps the room.
        Status.Text = text; Status.ToolTip = text;
        StartButton.Visibility = canStart ? Visibility.Visible : Visibility.Collapsed;
        StopButton.Visibility = canStop ? Visibility.Visible : Visibility.Collapsed; StopButton.IsEnabled = canStop;
    }
    internal SidebarDock? DockForTest => dock;
}
