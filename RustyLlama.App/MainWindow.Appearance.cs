namespace RustyLlama;

public partial class MainWindow
{
    private bool appearancePreview, loadingAppearance;
    /// <summary>Hooks the Appearance controls so every change previews immediately across the app and the chat.</summary>
    private void InitializeAppearancePreview()
    {
        foreach (var picker in new[] { ModePicker, ThemePicker, FontPicker, ChatStylePicker, ChatDensityPicker }) picker.SelectionChanged += (_, _) => PreviewAppearance();
        foreach (var box in new[] { ChatTimestampsSwitch, ChatAvatarsSwitch }) box.Click += (_, _) => PreviewAppearance();
        CustomAccent.TextChanged += (_, _) => { if (ThemeCatalog.ValidHex(CustomAccent.Text)) PreviewAppearance(); };
    }
    private Preferences AppearanceFromControls() => new()
    {
        ThemeMode = ModePicker.SelectedItem as string ?? app.Settings.ThemeMode,
        AccentName = ThemePicker.SelectedItem as string ?? app.Settings.AccentName,
        CustomAccent = ThemeCatalog.ValidHex(CustomAccent.Text) ? ThemeCatalog.NormalizeHex(CustomAccent.Text) : app.Settings.CustomAccent,
        UiFont = FontPicker.SelectedItem as string ?? app.Settings.UiFont,
        ChatStyle = ChatStyles[Math.Max(0, ChatStylePicker.SelectedIndex)].Key,
        ChatDensity = ChatDensityPicker.SelectedIndex == 1 ? "compact" : "comfortable",
        ChatTimestamps = ChatTimestampsSwitch.IsChecked == true, ChatAvatars = ChatAvatarsSwitch.IsChecked == true,
    };
    private async void PreviewAppearance()
    {
        if (initializing || loadingAppearance) return;
        var preview = AppearanceFromControls();
        appearancePreview = true; AppearanceStatus.Text = "Previewing — Save appearance to keep it, or Discard.";
        ThemeManager.Apply(preview); await SendThemeAsync(preview); await SendChatViewAsync(preview);
    }
    /// <summary>Puts the saved look back on screen and in the controls.</summary>
    private async Task DiscardAppearanceAsync()
    {
        loadingAppearance = true;
        try
        {
            ModePicker.SelectedItem = app.Settings.ThemeMode; ThemePicker.SelectedItem = app.Settings.AccentName; CustomAccent.Text = app.Settings.CustomAccent;
            FontPicker.SelectedItem = FontCatalog.Normalize(app.Settings.UiFont);
            ChatStylePicker.SelectedIndex = Math.Max(0, Array.FindIndex(ChatStyles, s => s.Key == app.Settings.ChatStyle));
            ChatDensityPicker.SelectedIndex = app.Settings.ChatDensity == "compact" ? 1 : 0;
            ChatTimestampsSwitch.IsChecked = app.Settings.ChatTimestamps; ChatAvatarsSwitch.IsChecked = app.Settings.ChatAvatars;
        }
        finally { loadingAppearance = false; }
        appearancePreview = false; AppearanceStatus.Text = "";
        ThemeManager.Apply(app.Settings); await SendThemeAsync(); await SendChatViewAsync();
    }
    private async void DiscardAppearanceClick(object sender, RoutedEventArgs e) => await DiscardAppearanceAsync();
    /// <summary>Leaving the page without saving drops the preview.</summary>
    private async Task LeavingAppearanceAsync() { if (appearancePreview) await DiscardAppearanceAsync(); }
}
