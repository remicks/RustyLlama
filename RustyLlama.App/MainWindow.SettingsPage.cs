namespace RustyLlama;

/// <summary>Settings page bookkeeping: one Save for every section, and a prompt before unsaved changes are left behind.</summary>
public partial class MainWindow
{
    private string settingsSnapshot = "";
    private readonly Dictionary<string, ReplySettings> pendingReplies = [];
    private bool loadingReplies;

    /// <summary>Everything the Settings page can change, as one comparable string.</summary>
    private string SettingsSnapshot()
    {
        static string On(CheckBox box) => box.IsChecked == true ? "1" : "0";
        var parts = new List<string>
        {
            On(StartupSwitch), On(StartInTraySwitch), On(MinimizeSwitch), On(TaskbarSwitch), On(CloseSwitch), On(AutoModelSwitch), On(ManagedJobsSwitch), On(ConfirmExitSwitch),
            On(NotificationsSwitch), On(WindowSizeSwitch), On(SaveHistorySwitch), IdleUnloadPicker.SelectedIndex.ToString(),
            TextRuntimeBox.Text.Trim(), DownloadFolderBox.Text.Trim(),
            SidebarEdgePicker.SelectedItem?.ToString() ?? "", SidebarWidthPicker.SelectedItem?.ToString() ?? "", (SidebarMonitorPicker.SelectedItem as MonitorChoice)?.Key ?? "", On(SidebarReserveSwitch),
            (ReplyModelPicker.SelectedItem as ChatModelChoice)?.Key ?? "", ReplyLengthPicker.SelectedIndex.ToString(), ReplyTemperaturePicker.SelectedIndex.ToString(),
            string.Join(",", pendingReplies.Select(r => r.Key + "=" + r.Value.MaxTokens + "/" + r.Value.Temperature)),
            On(OverlayOnStartSwitch), On(OverlayLockSwitch), On(OverlayClickSwitch), On(ChatBarSwitch),
            OverlayCornerPicker.SelectedItem as string ?? "", OverlayOpacityPicker.SelectedIndex.ToString(), OverlayTextPicker.SelectedIndex.ToString(),
            OverlayHotkeyPicker.SelectedItem as string ?? "", ChatBarHotkeyPicker.SelectedItem as string ?? "",
        };
        return string.Join("\u001f", parts);
    }
    private void MarkSettingsClean() => settingsSnapshot = SettingsSnapshot();
    internal bool SettingsDirty => settingsSnapshot.Length > 0 && settingsSnapshot != SettingsSnapshot();

    /// <summary>Shows whether this copy starts with Windows. The installer's ownership checks decide: an entry that starts another copy
    /// (the installed app, a portable copy or a development build) never shows as on here, and this copy can't change it.</summary>
    private void LoadStartupSwitch()
    {
        bool ours = false, foreign = false;
        try { var install = new Installation(); ours = install.StartsWithWindows(AppFolder); foreign = install.StartupOwnedByAnotherCopy(AppFolder); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        StartupSwitch.IsChecked = ours;
        StartupSwitch.IsEnabled = !foreign;
        StartupSwitch.Content = foreign ? "Start with Windows (another copy of RustyLlama already starts with Windows)" : "Start with Windows";
    }
    /// <summary>Matches this copy's Windows sign-in entry to the switch, and never changes or removes another copy's. Isolated UI tests never touch the real entry.</summary>
    private string? WriteStartupEntry()
    {
        bool wanted = StartupSwitch.IsChecked == true;
        if (app.IsUiTest) return null;
        try
        {
            var install = new Installation();
            if (wanted == install.StartsWithWindows(AppFolder)) return null;
            install.SetStartWithWindows(AppFolder, wanted);
            return null;
        }
        catch (InvalidOperationException) { LoadStartupSwitch(); return "Another copy of RustyLlama starts with Windows, so its sign-in entry was left unchanged."; }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { LoadStartupSwitch(); return "Windows didn't allow changing the sign-in startup entry."; }
    }
    /// <summary>Puts every Settings section back to its saved values.</summary>
    private void DiscardSettings()
    {
        pendingReplies.Clear();
        LoadSettingsPage(); LoadStartupSwitch();
        LoadSidebarSettings(); LoadOverlaySettings(); LoadReplySettings();
        SettingsSaveStatus.Text = "Changes discarded.";
        MarkSettingsClean();
    }
    private void DiscardSettingsClick(object sender, RoutedEventArgs e) => DiscardSettings();
    /// <summary>Asks before leaving unsaved Settings. False keeps the user on the page.</summary>
    private async Task<bool> LeavingSettingsAsync()
    {
        if (!SettingsDirty) return true;
        if (app.IsUiTest) { DiscardSettings(); return true; }
        var answer = Dialogs.Show(this, "Save your changes to Settings before leaving?", "Unsaved settings", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
        if (answer == MessageBoxResult.Cancel) { SyncSidebarPage(); return false; }
        if (answer == MessageBoxResult.No) { DiscardSettings(); return true; }
        if (await SaveSettingsAsync()) return true;
        SyncSidebarPage(); return false;
    }
}

public partial class MainWindow
{
    /// <summary>Shows a short "not right now" note where the user is looking: the chat's notice line, the Add models status, or a message box elsewhere.</summary>
    private async Task ShowPageNoticeAsync(string text, string caption)
    {
        if (ChatOnScreen && web?.CoreWebView2 is not null) { await ScriptAsync("showNotice", text); return; }
        if (currentPage == "Downloads") { Status.Problem(DownloadStatus, text); return; }
        Dialogs.Show(this, text, caption);
    }
}

public partial class MainWindow
{
#if UI_TESTS
    /// <summary>
    /// UI test helper: visible controls that their row cuts off (right edge past the parent's width) or that get less
    /// width than their text needs. Text boxes, lists and horizontally scrolling areas are allowed to scroll their content.
    /// </summary>
    private List<string> ClippedControls() => ClippedControls(this);
    /// <summary>Controls that are cut off, squeezed or wrapped in a window as it is laid out now.</summary>
    private static List<string> ClippedControls(Window window)
    {
        window.UpdateLayout();
        var problems = new List<string>();
        static string Label(FrameworkElement e)
        {
            var text = e switch
            {
                ContentControl { Content: string s } => s, TextBlock t => t.Text,
                _ when e.Name.Length > 0 => e.Name,
                Panel { Children.Count: > 0 } p when p.Children[0] is FrameworkElement first => $"row starting with {Label(first)}",
                _ => e.GetType().Name,
            };
            for (var up = VisualTreeHelper.GetParent(e) as FrameworkElement; up != null && e is Panel; up = VisualTreeHelper.GetParent(up) as FrameworkElement)
                if (up.Name.Length > 0) { text += $" in {up.Name}"; break; }
            return text.Length > 40 ? text[..40] + "…" : text;
        }
        void Walk(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                if (VisualTreeHelper.GetChild(parent, i) is not FrameworkElement child || !child.IsVisible) continue;
                if (child.TemplatedParent is null && parent is Panel panel && panel.ActualWidth > 0)
                {
                    var right = child.TranslatePoint(new Point(child.ActualWidth, 0), panel).X + child.Margin.Right;
                    if (right > panel.ActualWidth + 1) problems.Add($"{Label(child)} is cut off ({right:0} of {panel.ActualWidth:0})");
                }
                if (child.TemplatedParent is null && child is TextBlock { TextTrimming: TextTrimming.None } or System.Windows.Controls.Primitives.ButtonBase
                    && child.DesiredSize.Width > child.ActualWidth + child.Margin.Left + child.Margin.Right + 1)
                    problems.Add($"{Label(child)} needs {child.DesiredSize.Width:0}, gets {child.ActualWidth:0}");
                if (child is ComboBox combo && combo.ActualHeight > 46) problems.Add($"{(combo.Name.Length > 0 ? combo.Name : "drop-down")} wraps its text ({combo.ActualHeight:0}px tall)");
                if (child is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox or ItemsControl or System.Windows.Interop.HwndHost
                    || child is ScrollViewer { HorizontalScrollBarVisibility: not ScrollBarVisibility.Disabled }) continue;
                Walk(child);
            }
        }
        Walk((DependencyObject)window.Content);
        return problems.Distinct().ToList();
    }
#endif
}
