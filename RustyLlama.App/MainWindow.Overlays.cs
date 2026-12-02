namespace RustyLlama;

public partial class MainWindow
{
    internal string? SelectedName => Selected?.Name;
    /// <summary>Selects a model profile as if chosen in the main picker (saved as the selected model).</summary>
    internal void SelectProfile(string id) { if (app.Settings.Profiles.FirstOrDefault(p => p.Id == id) is { } profile && !ReferenceEquals(ModelPicker.SelectedItem, profile)) ModelPicker.SelectedItem = profile; }
    private static readonly (string Label, int Value)[] OverlayTextSizes = [("Small", 11), ("Normal", 13), ("Large", 15), ("Extra large", 18)];
    private static readonly int[] OverlayOpacities = [100, 90, 75, 60, 50];
    internal void LoadOverlaySettings()
    {
        var p = app.Settings;
        OverlayCornerPicker.ItemsSource = OverlayLayout.Corners; OverlayCornerPicker.SelectedItem = OverlayLayout.Corners.Contains(p.OverlayCorner) ? p.OverlayCorner : "Top right";
        OverlayOpacityPicker.ItemsSource = OverlayOpacities.Select(o => o + "%").ToArray(); OverlayOpacityPicker.SelectedIndex = Math.Max(0, Array.IndexOf(OverlayOpacities, p.OverlayOpacity));
        OverlayTextPicker.ItemsSource = OverlayTextSizes.Select(s => s.Label).ToArray(); OverlayTextPicker.SelectedIndex = Math.Max(0, Array.FindIndex(OverlayTextSizes, s => s.Value == p.OverlayTextSize));
        OverlayHotkeyPicker.ItemsSource = Hotkey.Presets; OverlayHotkeyPicker.SelectedItem = Hotkey.Presets.Contains(p.OverlayHotkey) ? p.OverlayHotkey : "None";
        ChatBarHotkeyPicker.ItemsSource = Hotkey.Presets; ChatBarHotkeyPicker.SelectedItem = Hotkey.Presets.Contains(p.ChatBarHotkey) ? p.ChatBarHotkey : "None";
        OverlayOnStartSwitch.IsChecked = p.OverlayOnStart; OverlayLockSwitch.IsChecked = p.OverlayLocked; OverlayClickSwitch.IsChecked = p.OverlayClickThrough; ChatBarSwitch.IsChecked = p.ChatBarEnabled;
    }
    /// <summary>Installed (registered by setup), portable (data beside the app) or a plain unzipped copy that keeps data on this PC.</summary>
    internal string CopyKindName()
    {
        var folder = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\');
        if (app.Store.PortableRoot is not null) return "portable";
        try { return string.Equals(new Installation().ExistingFolder()?.TrimEnd('\\'), folder, StringComparison.OrdinalIgnoreCase) ? "installed" : "unzipped"; }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return "unknown"; }
    }
    private void LoadCopySettings()
    {
        var folder = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\');
        var kind = CopyKindName();
        CopyModeText.Text = kind switch
        {
            "portable" => "This is a portable copy in " + folder + ". Its settings, models and runtimes are kept in that folder, so it works from a USB stick on any PC.",
            "installed" => "This copy is installed for your Windows account in " + folder + ". Copy it to a USB stick to use your models on other PCs, or switch to a portable copy.",
            "unknown" => "This copy runs from " + folder + ". Windows installer metadata is unavailable for this account; installation status could not be checked.",
            _ => "This copy was unzipped to " + folder + " and keeps its settings on this PC. Install it for shortcuts and an Installed apps entry, or make it portable.",
        };
        SwitchPortableButton.Visibility = kind == "portable" ? Visibility.Collapsed : Visibility.Visible;
        InstallHereButton.Visibility = kind == "installed" ? Visibility.Collapsed : Visibility.Visible;
    }
    private void CopyToFolderClick(object sender, RoutedEventArgs e) => new CopyWindow(app, CopyMode.CopyToFolder) { Owner = this }.ShowDialog();
    private void SwitchPortableClick(object sender, RoutedEventArgs e) => new CopyWindow(app, CopyMode.SwitchToPortable) { Owner = this }.ShowDialog();
    private void InstallHereClick(object sender, RoutedEventArgs e) => new CopyWindow(app, CopyMode.InstallOnThisPc) { Owner = this }.ShowDialog();
    internal void ShowHotkeyProblems(List<string> problems) { if (problems.Count > 0) OverlayStatus.Text = string.Join(" ", problems); }
    internal async void OpenOverlaySettings() { Reveal(); await NavigateAsync("Settings"); OverlaySection.BringIntoView(); }
    private void ApplyOverlaySettingsClick(object sender, RoutedEventArgs e)
    {
        var p = app.Settings;
        var corner = OverlayCornerPicker.SelectedItem as string ?? "Top right";
        if (corner != p.OverlayCorner && corner != "Custom") { p.OverlayLeft = p.OverlayTop = null; }
        p.OverlayCorner = corner;
        p.OverlayOpacity = OverlayOpacities[Math.Max(0, OverlayOpacityPicker.SelectedIndex)];
        p.OverlayTextSize = OverlayTextSizes[Math.Max(0, OverlayTextPicker.SelectedIndex)].Value;
        p.OverlayHotkey = OverlayHotkeyPicker.SelectedItem as string ?? "None"; p.ChatBarHotkey = ChatBarHotkeyPicker.SelectedItem as string ?? "None";
        p.OverlayOnStart = OverlayOnStartSwitch.IsChecked == true; p.OverlayLocked = OverlayLockSwitch.IsChecked == true; p.OverlayClickThrough = OverlayClickSwitch.IsChecked == true;
        p.ChatBarEnabled = ChatBarSwitch.IsChecked == true;
        if (p.OverlayHotkey != "None" && p.OverlayHotkey == p.ChatBarHotkey && p.ChatBarEnabled) { OverlayStatus.Text = "The overlay and chat bar need different shortcuts."; return; }
        if (!app.Save()) return;
        app.Overlay?.Configure();
        var problems = app.ApplyHotkeys();
        OverlayStatus.Text = problems.Count == 0 ? "Overlay settings saved." : string.Join(" ", problems);
    }
    private void ToggleOverlayClick(object sender, RoutedEventArgs e) => app.ToggleOverlay();
    private void OpenChatBarClick(object sender, RoutedEventArgs e) => app.OpenChatBar();
    /// <summary>Moves a quick-chat conversation into the main chat. Refused while the main chat is answering.</summary>
    internal bool ImportConversation(IReadOnlyList<ChatMessage> messages)
    {
        if (chatBusy || messages.Count == 0) return chatBusy ? false : true;
        foreach (var m in messages) history.Add(Stamp(new ChatMessage(m.Role, m.Content)));
        TrimHistory();
        Reveal(); _ = NavigateAsync("Chat").ContinueWith(_ => Dispatcher.BeginInvoke(async () => await RestoreChatAsync()));
        return true;
    }
}
