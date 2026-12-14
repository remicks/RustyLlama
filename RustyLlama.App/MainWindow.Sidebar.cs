namespace RustyLlama;

public partial class MainWindow
{
    private SidebarDock? dock;
    private bool syncingSidebarPage;
    private static readonly (string Key, string Label)[] SidebarPages =
        [("Chat", "Chat"), ("Images", "Images"), ("Projects", "Projects"), ("Memory", "Memory"), ("Models", "Your models"), ("Downloads", "Add models"),
         ("Settings", "Settings"), ("Appearance", "Appearance"), ("Updates", "Updates"), ("Help", "Help & About"), ("Performance", "Performance"), ("Logs", "Logs")];
    internal bool SidebarActive => app.Settings.SidebarEnabled;
    private bool statusFolded; private string lastServerState = "";

    /// <summary>Called once the window has a handle (the appbar API needs one).</summary>
    private void InitializeSidebar()
    {
        SidebarPagePicker.ItemsSource = SidebarPages.Select(p => p.Label).ToArray();
        SidebarEdgePicker.ItemsSource = new[] { "Right", "Left" };
        SidebarWidthPicker.ItemsSource = SidebarOptions.Widths;
        ChatToolbar.SizeChanged += (_, _) => FitChatModelPicker();
        Loaded += (_, _) => FitNav();
        // A new font changes how wide the navigation labels are.
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(FontFamilyProperty, typeof(Window)).AddValueChanged(this, (_, _) => Dispatcher.BeginInvoke(FitNav, System.Windows.Threading.DispatcherPriority.Loaded));
        NavScroll.ScrollChanged += (_, e) => { if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) FitNav(); };
        TaskPresetPicker.SelectionChanged += (_, _) => UpdateOptionsSummary();
        ChatProjectPicker.SelectionChanged += (_, _) => UpdateOptionsSummary();
        ChatModelPicker.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(UpdateOptionsSummary, System.Windows.Threading.DispatcherPriority.Loaded);
        // At the narrowest widths the page picker needs the wordmark's room; the window title still names the app.
        SidebarBar.SizeChanged += (_, e) => SidebarTitle.Visibility = e.NewSize.Width < 340 ? Visibility.Collapsed : Visibility.Visible;
        WebSearchToggle.IsVisibleChanged += (_, _) => Dispatcher.BeginInvoke(FitChatModelPicker, System.Windows.Threading.DispatcherPriority.Loaded);
        LoadSidebarSettings();
        try { dock = new SidebarDock(this, status => Dispatcher.BeginInvoke(() => SidebarStatus.Text = status)); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { SidebarStatus.Text = "Sidebar docking is unavailable: " + ex.Message; }
        if (app.Settings.SidebarEnabled) { ApplySidebarLayout(true); dock?.Configure(SidebarOptions.From(app.Settings)); }
        else dock?.Configure(SidebarOptions.From(app.Settings));
        // The chat comes back in its own window if it was there when the app closed.
        if (!app.Settings.SidebarEnabled && app.Settings.ChatDetached && !app.IsUiTest) Dispatcher.BeginInvoke(DetachChat, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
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
    private void ReadSidebarSettings(Preferences target)
    {
        target.SidebarEdge = SidebarEdgePicker.SelectedItem as string ?? "Right";
        target.SidebarWidth = SidebarWidthPicker.SelectedItem is int width ? width : 400;
        target.SidebarMonitor = (SidebarMonitorPicker.SelectedItem as MonitorChoice)?.Key ?? "Current";
        target.SidebarReserveSpace = SidebarReserveSwitch.IsChecked == true;
    }
    private void EnterSidebarClick(object sender, RoutedEventArgs e) => SetSidebar(true);
    private void LeaveSidebarClick(object sender, RoutedEventArgs e) => SetSidebar(false);
    internal void ToggleSidebar() { if (!IsVisible) Reveal(); SetSidebar(!app.Settings.SidebarEnabled); }
    internal void SetSidebar(bool enabled)
    {
        if (enabled == app.Settings.SidebarEnabled && dock is not null) return;
        if (enabled && ChatDetached) AttachChat(); // one docked panel at a time
        if (enabled) SaveWindowSize(); // remember the full-window size before it is replaced by the docked size
        app.Settings.SidebarEnabled = enabled; app.Save();
        ApplySidebarLayout(enabled);
        dock?.Configure(SidebarOptions.From(app.Settings));
        if (enabled && currentPage != "Chat") SyncSidebarPage();
    }
    /// <summary>Single-pane layout: page picker instead of the left navigation, model buttons under the picker.</summary>
    private void ApplySidebarLayout(bool on)
    {
        NavPane.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        NavSplitter.Visibility = NavPane.Visibility;
        FitNav();
        SidebarBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ContentGrid.Margin = on ? new Thickness(12, 10, 12, 12) : new Thickness(26, 22, 26, 22);
        Grid.SetRow(ModelButtons, on ? 1 : 0); Grid.SetColumn(ModelButtons, on ? 0 : 1);
        ModelButtons.Margin = new Thickness(0, on ? 10 : 0, 0, 0); ModelButtons.HorizontalAlignment = on ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        ModelPicker.MinWidth = on ? 0 : 220; ModelPicker.Margin = new Thickness(0, 8, on ? 0 : 20, 5);
        FitChatModelPicker();
        // Projects: the list sits above the editor instead of beside it.
        Grid.SetRow(ProjectListPane, 0); Grid.SetRowSpan(ProjectListPane, on ? 1 : 2); Grid.SetColumnSpan(ProjectListPane, on ? 2 : 1);
        ProjectListPane.MaxHeight = on ? 220 : double.PositiveInfinity; ProjectList.MinHeight = on ? 80 : 0; ProjectListPane.Margin = on ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 16, 0);
        Grid.SetRow(ProjectEditorScroll, on ? 1 : 0); Grid.SetRowSpan(ProjectEditorScroll, on ? 1 : 2);
        Grid.SetColumn(ProjectEditorScroll, on ? 0 : 1); Grid.SetColumnSpan(ProjectEditorScroll, on ? 2 : 1);
        // WPF enforces MinWidth through the window's size limits, so it must drop before the dock narrows the window.
        MinWidth = on ? 300 : 880; MinHeight = on ? 360 : 630;
        ApplyChatLayout();
        SyncSidebarPage();
    }
    /// <summary>
    /// Which chrome sits above the page. The model status card belongs to Chat and Your models. On Chat there is no page
    /// title (the navigation already says where you are), the status card folds to one line while a model runs, and the
    /// options fold away (by default) so the conversation gets the room.
    /// </summary>
    private void ApplyChatLayout()
    {
        var chat = currentPage == "Chat";
        PageHeader.Visibility = SidebarActive || chat ? Visibility.Collapsed : Visibility.Visible;
        StatusCard.Visibility = currentPage is "Chat" or "Models" ? Visibility.Visible : Visibility.Collapsed;
        var folded = chat && statusFolded;
        StatusDetails.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        if (StatusText.Parent is FrameworkElement statusColumn) statusColumn.VerticalAlignment = folded ? VerticalAlignment.Center : VerticalAlignment.Top;
        StatusToggle.Visibility = chat ? Visibility.Visible : Visibility.Collapsed;
        StatusCard.Padding = folded ? new Thickness(14, 8, 10, 8) : new Thickness(SidebarActive ? 12 : 16);
        StatusCard.Margin = new Thickness(0, 0, 0, folded || SidebarActive ? 10 : 18);
        SetChevron(StatusToggle, StatusGlyph, !folded, "model status details");
        ChatDetachedNotice.Visibility = ChatDetached && chat ? Visibility.Visible : Visibility.Collapsed;
        DetachChatText.Text = ChatDetached ? "Back to main window" : "Pop out"; DetachChatGlyph.Text = ChatDetached ? "\uE73F" : "\uE8A7";
        var open = app.Settings.ChatOptionsExpanded;
        OptionsBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SetChevron(OptionsToggle, OptionsGlyph, open, "chat options");
        UpdateOptionsSummary();
    }
    /// <summary>
    /// The navigation is as wide as its longest line in the current font (so nothing is ever cut off) or wider if the user
    /// dragged it wider. Double-clicking the edge goes back to the narrowest width that fits.
    /// </summary>
    private void FitNav()
    {
        if (SidebarActive) { NavColumn.MinWidth = 0; NavColumn.Width = new GridLength(0); return; }
        NavPane.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var fit = Math.Ceiling(NavPane.DesiredSize.Width) + (NavScroll.ComputedVerticalScrollBarVisibility == Visibility.Visible ? 12 : 0);
        fit = Math.Clamp(fit, 180, NavColumn.MaxWidth);
        NavColumn.MinWidth = fit;
        NavColumn.Width = new GridLength(Math.Clamp(app.Settings.NavWidth, fit, NavColumn.MaxWidth));
    }
    private void NavSplitterDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        app.Settings.NavWidth = Math.Round(NavColumn.ActualWidth); app.Save();
    }
    private void NavSplitterDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        app.Settings.NavWidth = 0; app.Save(); FitNav();
    }
    /// <summary>Up chevron while open (press to fold), down chevron while folded; the name says what pressing does.</summary>
    private static void SetChevron(Button button, TextBlock glyph, bool open, string what)
    {
        glyph.Text = open ? "\uE70E" : "\uE70D";
        var name = (open ? "Hide " : "Show ") + what;
        button.ToolTip = name; System.Windows.Automation.AutomationProperties.SetName(button, name);
    }
    /// <summary>While the options are folded, their header says what is chosen.</summary>
    private void UpdateOptionsSummary()
    {
        var parts = new List<string> { ChatModelLabel };
        if (TaskPresetPicker.SelectedItem is { } task) parts.Add(task.ToString() ?? "");
        if (ChatProjectPicker.SelectedItem is { } project && project.ToString() is { Length: > 0 } name && name != "None") parts.Add("Project: " + name);
        if (WebSearchToggle.IsVisible && WebSearchToggle.IsChecked == true) parts.Add("Web search on");
        OptionsSummary.Text = app.Settings.ChatOptionsExpanded ? "" : string.Join(" · ", parts.Where(p => p.Length > 0));
    }
    private void StatusToggleClick(object sender, RoutedEventArgs e) { statusFolded = !statusFolded; ApplyChatLayout(); }
    private void OptionsToggleClick(object sender, RoutedEventArgs e)
    {
        app.Settings.ChatOptionsExpanded = !app.Settings.ChatOptionsExpanded; app.Save();
        ApplyChatLayout();
    }
    /// <summary>The status card folds when a model becomes ready and opens again when it stops, so Start is always in reach.</summary>
    private void FollowServerState()
    {
        var state = app.Server.State;
        if (state == lastServerState) return;
        if (state == "Ready") statusFolded = true;
        else if (state is "Stopped" or "Failed") statusFolded = false;
        lastServerState = state;
        ApplyChatLayout();
    }
    /// <summary>The chat model picker keeps its full width in the window; in the sidebar it takes what the toolbar row has left.</summary>
    private void FitChatModelPicker()
    {
        if (!SidebarActive || ChatToolbar.ActualWidth <= 0) { ChatModelPicker.Width = 250; return; }
        // Everything else in the picker's row (the "Model" label, the Web toggle) keeps its size.
        var used = ((Panel)ChatModelPicker.Parent).Children.OfType<FrameworkElement>().Where(c => c != ChatModelPicker && c.Visibility != Visibility.Collapsed)
            .Sum(c => c.ActualWidth + c.Margin.Left + c.Margin.Right) + ChatModelPicker.Margin.Left + ChatModelPicker.Margin.Right + 2;
        ChatModelPicker.Width = Math.Clamp(ChatToolbar.ActualWidth - used, 140, 250);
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
#if UI_TESTS
    /// <summary>UI tests only: the chat page itself (WebView2 content isn't part of the WPF visual tree).</summary>
    private async Task SaveChatSnapshotAsync(string name)
    {
        var folder = Environment.GetEnvironmentVariable("RUSTYLLAMA_UI_SNAPSHOTS");
        if (!app.IsUiTest || string.IsNullOrEmpty(folder) || !Directory.Exists(folder) || web?.CoreWebView2 is not { } core) return;
        await using var file = File.Create(Path.Combine(folder, name));
        await core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, file);
    }
    /// <summary>UI tests only: renders the window (WebView content excluded) to a PNG when RUSTYLLAMA_UI_SNAPSHOTS names a folder.</summary>
    private void SaveUiSnapshot(string name, FrameworkElement? element = null)
    {
        var folder = Environment.GetEnvironmentVariable("RUSTYLLAMA_UI_SNAPSHOTS");
        if (!app.IsUiTest || string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        UpdateLayout();
        var content = element ?? (FrameworkElement)Content;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) { dc.DrawRectangle(Background, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight)); dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(VisualTreeHelper.GetOffset(content).X, VisualTreeHelper.GetOffset(content).Y, content.ActualWidth, content.ActualHeight) }, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight)); }
        bitmap.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name)); encoder.Save(file);
    }
#endif
}
