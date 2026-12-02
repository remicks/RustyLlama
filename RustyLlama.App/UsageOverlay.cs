using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Shapes;
namespace RustyLlama;

/// <summary>Small always-on-top panel with the model's live state and speed. Never takes focus; optional click-through.
/// Window handling follows Rusty's PC Toolkit's monitoring overlay.</summary>
internal sealed class UsageOverlay : Window
{
    private readonly App app;
    private readonly Border frame = new() { CornerRadius = new(10), Padding = new(12, 9, 14, 10), BorderThickness = new(1) };
    private readonly Ellipse dot = new() { Width = 9, Height = 9, Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock model = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 };
    private readonly TextBlock state = new(), speed = new() { FontWeight = FontWeights.SemiBold }, last = new();
    private bool placing;
    // A layered window passes clicks through fully transparent pixels; this near-invisible fill keeps drag and right-click working.
    internal UsageOverlay(App app)
    {
        this.app = app;
        Title = "RustyLlama usage"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; ShowActivated = false; Topmost = true; SizeToContent = SizeToContent.WidthAndHeight; Focusable = false;
        SetResourceReference(FontFamilyProperty, "UiFontFamily"); SetResourceReference(ForegroundProperty, "TextBrush");
        frame.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        foreach (var t in new[] { state, last }) t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        speed.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
        var header = new StackPanel { Orientation = Orientation.Horizontal }; header.Children.Add(dot); header.Children.Add(model);
        var stack = new StackPanel { MinWidth = 190 }; stack.Children.Add(header); stack.Children.Add(state); stack.Children.Add(speed); stack.Children.Add(last);
        frame.Child = stack; Content = frame;
        MouseLeftButtonDown += (_, e) => { if (!app.Settings.OverlayLocked) { DragMove(); SavePosition(); } };
        ContextMenu = BuildMenu();
        SourceInitialized += (_, _) => ApplyStyle();
        SizeChanged += (_, _) => { if (!placing && app.Settings.OverlayCorner != "Custom") Place(); };
        app.Server.Changed += Refresh; app.Server.TelemetryChanged += Refresh; ThemeManager.Applied += Refresh;
        Closed += (_, _) => { app.Server.Changed -= Refresh; app.Server.TelemetryChanged -= Refresh; ThemeManager.Applied -= Refresh; };
        Configure();
    }
    internal void Configure()
    {
        var p = app.Settings;
        Opacity = SystemParameters.HighContrast ? 1 : Math.Clamp(p.OverlayOpacity, 40, 100) / 100d;
        FontSize = Math.Clamp(p.OverlayTextSize, 10, 22); model.FontSize = FontSize + 1;
        ApplyStyle(); Refresh(); Place();
        ContextMenu = BuildMenu();
    }
    internal void ShowOverlay() { if (!IsVisible) Show(); Configure(); }
    private void Refresh() => Dispatcher.BeginInvoke(() =>
    {
        var s = app.Server; var t = s.Tokens;
        model.Text = s.ActiveProfile?.Name ?? (app.Window.SelectedName ?? "No model selected");
        state.Text = s.GamingMode ? "Gaming mode · starts paused" : s.State + (s.IsReady ? " · " + s.Compute : "");
        bool busy = s.IsReady && t.Phase is "Processing prompt" or "Generating";
        speed.Text = !s.IsReady ? "" : t.Phase == "Generating" && t.Rate is double r ? $"{r:0.0} tok/s · {t.Tokens} tokens" : t.Phase == "Processing prompt" ? "Reading prompt…" : "Idle";
        speed.Visibility = speed.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        last.Text = s.IsReady && t.LastRate is double lr ? $"Last {lr:0.0} tok/s · {t.LastTokens} tokens" : "";
        last.Visibility = last.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (app.Window.ExternalSelected && !s.GamingMode)
        {
            t = app.Window.ExternalTokens; model.Text = app.Window.ChatModelLabel;
            state.Text = "External local engine - " + t.Phase; busy = t.Phase == "Generating";
            speed.Text = busy ? "Generating - exact speed reported at completion" : "";
            speed.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            last.Text = t.LastRate is double rate ? $"Last {rate:0.0} tok/s - {t.LastTokens} tokens" : "";
            last.Visibility = last.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        var color = s.State == "Failed" ? "#E46D82" : busy || s.ImageBusy || s.State is "Starting" or "Stopping" ? ThemeManager.Accent : s.IsReady ? "#5BC48A" : "#8793A6";
        dot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    });
    private void Place()
    {
        if (!IsLoaded && ActualWidth == 0) UpdateLayout();
        var p = app.Settings; var work = SystemParameters.WorkArea;
        // Custom positions may be on any monitor, so they are kept inside the whole virtual desktop; corners use the main display.
        var area = p.OverlayCorner == "Custom" ? (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight) : (work.Left, work.Top, work.Width, work.Height);
        var (left, top) = OverlayLayout.Place(p.OverlayCorner, Math.Max(ActualWidth, 200), Math.Max(ActualHeight, 80), area, p.OverlayLeft ?? double.NaN, p.OverlayTop ?? double.NaN);
        placing = true; Left = left; Top = top; placing = false;
    }
    private void SavePosition() { var p = app.Settings; p.OverlayCorner = "Custom"; p.OverlayLeft = Left; p.OverlayTop = Top; app.Save(); }
    /// <summary>Extended styles: never activate, no Alt+Tab entry, and click-through only when chosen.</summary>
    internal void ApplyStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return;
        long style = GetWindowLongPtrW(hwnd, -20).ToInt64();
        style = (style | 0x08000080L) & ~0x20L; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
        if (app.Settings.OverlayClickThrough) style |= 0x20L; // WS_EX_TRANSPARENT
        SetWindowLongPtrW(hwnd, -20, new IntPtr(style));
    }
    internal long ExtendedStyle => GetWindowLongPtrW(new WindowInteropHelper(this).Handle, -20).ToInt64();
    private ContextMenu BuildMenu()
    {
        var p = app.Settings; var menu = new ContextMenu();
        MenuItem Item(string header, Action action, bool? check = null) { var i = new MenuItem { Header = header }; if (check is bool c) { i.IsCheckable = true; i.IsChecked = c; } i.Click += (_, _) => action(); return i; }
        void Change(Action<Preferences> edit) { edit(p); app.Save(); Configure(); app.Window.LoadOverlaySettings(); }
        menu.Items.Add(Item("Lock position", () => Change(x => x.OverlayLocked = !x.OverlayLocked), p.OverlayLocked));
        menu.Items.Add(Item("Click-through (turn off in Settings or the tray)", () => Change(x => x.OverlayClickThrough = true), p.OverlayClickThrough));
        var corner = new MenuItem { Header = "Position" };
        foreach (var c in OverlayLayout.Corners.Where(c => c != "Custom")) corner.Items.Add(Item(c, () => Change(x => { x.OverlayCorner = c; x.OverlayLeft = x.OverlayTop = null; }), p.OverlayCorner == c));
        var opacity = new MenuItem { Header = "Opacity" };
        foreach (var o in new[] { 100, 90, 75, 60 }) opacity.Items.Add(Item(o + "%", () => Change(x => x.OverlayOpacity = o), p.OverlayOpacity == o));
        var size = new MenuItem { Header = "Text size" };
        foreach (var (label, value) in new[] { ("Small", 11), ("Normal", 13), ("Large", 15), ("Extra large", 18) }) size.Items.Add(Item(label, () => Change(x => x.OverlayTextSize = value), p.OverlayTextSize == value));
        menu.Items.Add(corner); menu.Items.Add(opacity); menu.Items.Add(size); menu.Items.Add(new Separator());
        menu.Items.Add(Item("Overlay settings…", () => app.Window.OpenOverlaySettings()));
        menu.Items.Add(Item("Hide overlay", Hide));
        return menu;
    }
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowLongPtrW(nint hwnd, int index, IntPtr value);
}
