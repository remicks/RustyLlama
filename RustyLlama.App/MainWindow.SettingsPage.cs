using Microsoft.Win32;
namespace RustyLlama;

/// <summary>Settings page bookkeeping: one Save for every section, and a prompt before unsaved changes are left behind.</summary>
public partial class MainWindow
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private string settingsSnapshot = "";
    private readonly Dictionary<string, ReplySettings> pendingReplies = [];
    private bool loadingReplies;

    /// <summary>Everything the Settings page can change, as one comparable string.</summary>
    private string SettingsSnapshot()
    {
        static string On(CheckBox box) => box.IsChecked == true ? "1" : "0";
        var parts = new List<string>
        {
            On(StartupSwitch), On(StartInTraySwitch), On(MinimizeSwitch), On(TaskbarSwitch), On(CloseSwitch), On(AutoModelSwitch), On(ConfirmExitSwitch),
            On(NotificationsSwitch), On(WindowSizeSwitch), On(UpdateCheckSwitch), On(SaveHistorySwitch), IdleUnloadPicker.SelectedIndex.ToString(),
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

    private static bool StartupEntryExists()
    {
        try { using var key = Registry.CurrentUser.OpenSubKey(RunKey); return key?.GetValue("RustyLlama") is string; }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }
    /// <summary>Matches the Windows sign-in entry to the switch. Isolated UI tests never touch the real entry.</summary>
    private bool WriteStartupEntry()
    {
        bool wanted = StartupSwitch.IsChecked == true;
        if (app.IsUiTest || wanted == StartupEntryExists()) return true;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (wanted) key.SetValue("RustyLlama", "\"" + Environment.ProcessPath + "\" --tray"); else key.DeleteValue("RustyLlama", false);
            return true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { StartupSwitch.IsChecked = !wanted; return false; }
    }
    /// <summary>Puts every Settings section back to its saved values.</summary>
    private void DiscardSettings()
    {
        pendingReplies.Clear();
        LoadSettingsPage(); StartupSwitch.IsChecked = StartupEntryExists();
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
        if (currentPage == "Chat" && web?.CoreWebView2 is not null) { await ScriptAsync("showNotice", text); return; }
        if (currentPage == "Downloads") { Status.Problem(DownloadStatus, text); return; }
        Dialogs.Show(this, text, caption);
    }
}
