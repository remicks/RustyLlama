using Microsoft.Win32;

namespace RustyLlama;

public partial class MainWindow
{
    private bool appearancePreview, loadingAppearance;
    private int appearanceRevision;

    private async Task ApplyAppearanceAsync(Preferences? preview = null)
    {
        int revision = ++appearanceRevision;
        ThemeManager.Apply(preview ?? app.Settings);
        await SendThemeAsync(preview);
        if (revision == appearanceRevision) await SendChatViewAsync(preview);
    }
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
        await ApplyAppearanceAsync(preview);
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
        appearancePreview = false; AppearanceStatus.Text = "Changes preview immediately. Save to keep them.";
        await ApplyAppearanceAsync();
    }
    private async void DiscardAppearanceClick(object sender, RoutedEventArgs e)
    {
        await DiscardAppearanceAsync();
        AppearanceStatus.Text = "Appearance changes discarded.";
    }

    private async void ApplyAppearanceClick(object sender, RoutedEventArgs e)
    {
        if (ThemePicker.SelectedItem as string == "Custom" && !ThemeCatalog.ValidHex(CustomAccent.Text))
        {
            Status.Problem(AppearanceStatus, "Enter a custom accent like #D58AFF.");
            return;
        }
        if (!AppearanceOptions.TrySave(app.Settings, AppearanceFromControls(), () => app.TrySave(app.Settings, showError: false)))
        {
            await DiscardAppearanceAsync();
            Status.Problem(AppearanceStatus, "Appearance could not be saved. The previous appearance was restored.");
            return;
        }
        appearancePreview = false;
        AppearanceStatus.Text = "Appearance saved.";
        await ApplyAppearanceAsync();
    }

    private void ResetThemeClick(object sender, RoutedEventArgs e)
    {
        var defaults = new Preferences();
        loadingAppearance = true;
        try
        {
            ModePicker.SelectedItem = defaults.ThemeMode;
            ThemePicker.SelectedItem = defaults.AccentName;
            CustomAccent.Text = defaults.CustomAccent;
        }
        finally { loadingAppearance = false; }
        PreviewAppearance();
    }

    private void ImportPaletteClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Family palette (*.palette.json)|*.palette.json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            ValidatePaletteFile(dialog.FileName);
            using var stream = File.OpenRead(dialog.FileName);
            var accent = FamilyPalette.Read(stream);
            loadingAppearance = true;
            try { ThemePicker.SelectedItem = "Custom"; CustomAccent.Text = accent; }
            finally { loadingAppearance = false; }
            PreviewAppearance();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { Status.Problem(AppearanceStatus, "Palette not imported. " + ex.Message); }
    }

    private void ExportPaletteClick(object sender, RoutedEventArgs e)
    {
        var current = AppearanceFromControls();
        if (current.AccentName == "Custom" && !ThemeCatalog.ValidHex(CustomAccent.Text))
        {
            Status.Problem(AppearanceStatus, "Enter a valid custom accent before exporting.");
            return;
        }
        var dialog = new SaveFileDialog { Filter = "Family palette (*.palette.json)|*.palette.json", DefaultExt = FamilyPalette.Extension, FileName = "RustyLlama.palette.json", OverwritePrompt = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            ValidatePaletteFile(dialog.FileName);
            File.WriteAllBytes(dialog.FileName, FamilyPalette.Write(ThemeCatalog.Accent(current.AccentName, current.CustomAccent)));
            AppearanceStatus.Text = "Palette exported. No other settings were included.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { Status.Problem(AppearanceStatus, "Palette not exported. " + ex.Message); }
    }
    private static void ValidatePaletteFile(string path)
    {
        if (!path.EndsWith(FamilyPalette.Extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Use the .palette.json extension.");
        var root = Path.GetPathRoot(path);
        if (!Path.IsPathFullyQualified(path) || root is not { Length: 3 } ||
            root[1] != ':' || new DriveInfo(root).DriveType == DriveType.Network)
            throw new InvalidDataException("Choose a palette file on a local drive.");
    }

    /// <summary>Leaving the page without saving drops the preview.</summary>
    private async Task LeavingAppearanceAsync() { if (appearancePreview) await DiscardAppearanceAsync(); }
}
