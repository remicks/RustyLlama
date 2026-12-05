namespace RustyLlama;

public partial class MainWindow
{
    private SidebarDock? dock;
    private bool syncingSidebarPage;
    private static readonly (string Key, string Label)[] SidebarPages =
        [("Chat", "Chat"), ("Images", "Images"), ("Projects", "Projects"), ("Memory", "Memory"), ("Models", "Your models"), ("Downloads", "Add models"),
         ("Appearance", "Appearance"), ("Settings", "Settings"), ("Updates", "Updates"), ("Performance", "Performance"), ("Logs", "Logs")];
    internal bool SidebarActive => app.Settings.SidebarEnabled;

    /// <summary>Called once the window has a handle (the appbar API needs one).</summary>
    private void InitializeSidebar()
    {
        SidebarPagePicker.ItemsSource = SidebarPages.Select(p => p.Label).ToArray();
        SidebarEdgePicker.ItemsSource = new[] { "Right", "Left" };
        SidebarWidthPicker.ItemsSource = SidebarOptions.Widths;
        LoadSidebarSettings();
        try { dock = new SidebarDock(this, status => Dispatcher.BeginInvoke(() => SidebarStatus.Text = status)); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { SidebarStatus.Text = "Sidebar docking is unavailable: " + ex.Message; }
        if (app.Settings.SidebarEnabled) { ApplySidebarLayout(true); dock?.Configure(SidebarOptions.From(app.Settings)); }
        else dock?.Configure(SidebarOptions.From(app.Settings));
    }
    private void LoadSidebarSettings()
    {
        var options = SidebarOptions.From(app.Settings);
        SidebarEdgePicker.SelectedItem = options.Edge;
        SidebarWidthPicker.SelectedItem = options.Width;
        RefreshSidebarMonitors(options.Monitor);
        SidebarReserveSwitch.IsChecked = options.ReserveSpace;
    }
    private void RefreshSidebarMonitors(string selected)
    {
        var choices = SidebarDock.Choices();
        SidebarMonitorPicker.ItemsSource = choices;
        SidebarMonitorPicker.SelectedItem = choices.FirstOrDefault(c => c.Key == selected) ?? choices[0];
    }
    private void RefreshDisplaysClick(object sender, RoutedEventArgs e) => RefreshSidebarMonitors((SidebarMonitorPicker.SelectedItem as MonitorChoice)?.Key ?? "Current");
    private void ReadSidebarSettings()
    {
        app.Settings.SidebarEdge = SidebarEdgePicker.SelectedItem as string ?? "Right";
        app.Settings.SidebarWidth = SidebarWidthPicker.SelectedItem is int width ? width : 400;
        app.Settings.SidebarMonitor = (SidebarMonitorPicker.SelectedItem as MonitorChoice)?.Key ?? "Current";
        app.Settings.SidebarReserveSpace = SidebarReserveSwitch.IsChecked == true;
    }
    private void ApplySidebarClick(object sender, RoutedEventArgs e)
    {
        ReadSidebarSettings();
        if (app.Save()) { dock?.Configure(SidebarOptions.From(app.Settings)); if (!app.Settings.SidebarEnabled) SidebarStatus.Text = "Saved. Choose Sidebar mode in the navigation or tray menu to dock it."; }
    }
    private void EnterSidebarClick(object sender, RoutedEventArgs e) => SetSidebar(true);
    private void LeaveSidebarClick(object sender, RoutedEventArgs e) => SetSidebar(false);
    internal void ToggleSidebar() { if (!IsVisible) Reveal(); SetSidebar(!app.Settings.SidebarEnabled); }
    internal void SetSidebar(bool enabled)
    {
        if (enabled == app.Settings.SidebarEnabled && dock is not null) return;
        if (enabled) SaveWindowSize(); // remember the full-window size before it is replaced by the docked size
        app.Settings.SidebarEnabled = enabled; app.Save();
        ApplySidebarLayout(enabled);
        dock?.Configure(SidebarOptions.From(app.Settings));
        if (enabled && currentPage != "Chat") SyncSidebarPage();
    }
    /// <summary>Single-pane layout: page picker instead of the left navigation, model buttons under the picker.</summary>
    private void ApplySidebarLayout(bool on)
    {
        NavColumn.Width = new GridLength(on ? 0 : 210);
        NavPane.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        PageHeader.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        SidebarBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ContentGrid.Margin = on ? new Thickness(12, 10, 12, 12) : new Thickness(26, 22, 26, 22);
        StatusCard.Padding = new Thickness(on ? 12 : 16); StatusCard.Margin = new Thickness(0, 0, 0, on ? 10 : 18);
        Grid.SetRow(ModelButtons, on ? 1 : 0); Grid.SetColumn(ModelButtons, on ? 0 : 1);
        ModelButtons.Margin = new Thickness(0, on ? 10 : 0, 0, 0); ModelButtons.HorizontalAlignment = on ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        ModelPicker.MinWidth = on ? 0 : 220; ModelPicker.Margin = new Thickness(0, 8, on ? 0 : 20, 5);
        // WPF enforces MinWidth through the window's size limits, so it must drop before the dock narrows the window.
        MinWidth = on ? 300 : 880; MinHeight = on ? 360 : 630;
        SyncSidebarPage();
    }
    private void SyncSidebarPage()
    {
        syncingSidebarPage = true;
        try { SidebarPagePicker.SelectedIndex = Array.FindIndex(SidebarPages, p => p.Key == currentPage); }
        finally { syncingSidebarPage = false; }
    }
    private async void SidebarPageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSidebarPage || SidebarPagePicker.SelectedIndex < 0) return;
        var key = SidebarPages[SidebarPagePicker.SelectedIndex].Key;
        if (key != currentPage) await NavigateAsync(key);
    }
    private void DisposeSidebar() { dock?.Dispose(); dock = null; }
    /// <summary>UI tests only: renders the window (WebView content excluded) to a PNG when RUSTYLLAMA_UI_SNAPSHOTS names a folder.</summary>
    /// <summary>UI tests only: the chat page itself (WebView2 content isn't part of the WPF visual tree).</summary>
    private async Task SaveChatSnapshotAsync(string name)
    {
        var folder = Environment.GetEnvironmentVariable("RUSTYLLAMA_UI_SNAPSHOTS");
        if (!app.IsUiTest || string.IsNullOrEmpty(folder) || !Directory.Exists(folder) || web?.CoreWebView2 is not { } core) return;
        await using var file = File.Create(Path.Combine(folder, name));
        await core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, file);
    }
    private void SaveUiSnapshot(string name, FrameworkElement? element = null)
    {
        var folder = Environment.GetEnvironmentVariable("RUSTYLLAMA_UI_SNAPSHOTS");
        if (!app.IsUiTest || string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        UpdateLayout();
        var content = element ?? (FrameworkElement)Content;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) { dc.DrawRectangle(Background, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight)); dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight)); }
        bitmap.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name)); encoder.Save(file);
    }
}
