using Microsoft.Win32;
namespace RustyLlama;

public partial class MainWindow
{
    internal string RuntimeRoot => app.Store.PortableRoot is { } portable ? PortableLayout.RuntimesFolder(portable) : Path.Combine(app.Store.Folder, "Runtimes");
    private bool setupWizardOpen;
    private void OpenSetupWizardClick(object sender, RoutedEventArgs e) => _ = RunSetupWizardAsync();
    /// <summary>Shows the wizard and applies its choices only when the user presses Finish.</summary>
    internal async Task<SetupOutcome> RunSetupWizardAsync(Action<SetupWizardWindow>? drive = null)
    {
        var wizard = new SetupWizardWindow(app, RuntimeRoot) { Owner = IsVisible ? this : null };
        setupWizardOpen = true;
        try
        {
            if (drive is null) wizard.ShowDialog();
            else { wizard.Show(); drive(wizard); }
        }
        finally { setupWizardOpen = false; }
        var outcome = wizard.Outcome;
        if (outcome == SetupOutcome.Finished) await ApplySetupAsync(wizard.Choices);
        else if (outcome is SetupOutcome.Later or SetupOutcome.Skipped && app.Settings.SetupWizard != "Done")
        { app.Settings.SetupWizard = outcome == SetupOutcome.Later ? "Later" : "Skipped"; app.Save(); }
        return outcome;
    }
    internal static string AccelerationFor(string? backend) => backend switch { "Vulkan" => "Vulkan", "CPU" => "CPU", _ => "Auto" };
    private async Task ApplySetupAsync(SetupChoices c)
    {
        var p = app.Settings;
        p.ThemeMode = c.ThemeMode; p.AccentName = c.AccentName; p.UiFont = c.UiFont; p.ChatStyle = c.ChatStyle;
        if (c.TextRuntime is not null)
        {
            p.TextRuntime = c.TextRuntime;
            // Profiles whose runtime is missing (fresh setups) start using the new one; working profiles are left alone.
            foreach (var profile in p.Profiles.Where(x => x.Runtime == "llama.cpp" && !File.Exists(x.Executable))) { profile.Executable = c.TextRuntime; profile.Acceleration = AccelerationFor(c.TextBackend); }
        }
        if (c.ImageRuntime is not null) { p.Image.Executable = c.ImageRuntime; p.Image.Backend = c.ImageBackend == "CPU" ? "CPU" : "Vulkan"; }
        if (c.ExistingModel is not null && File.Exists(c.ExistingModel) && !p.Profiles.Any(x => string.Equals(x.Model, c.ExistingModel, StringComparison.OrdinalIgnoreCase)))
        {
            var profile = new ModelProfile { Name = Path.GetFileNameWithoutExtension(c.ExistingModel), Model = c.ExistingModel, Executable = p.TextRuntime, Acceleration = AccelerationFor(c.TextBackend), Context = 4096 };
            p.Profiles.Add(profile); p.SelectedId = profile.Id;
        }
        p.StartInTray = c.StartInTray; p.CloseToTray = c.CloseToTray; p.ShowInTaskbar = c.ShowInTaskbar; p.CheckUpdatesOnStart = c.CheckUpdates;
        p.SetupWizard = "Done";
        // Isolated UI tests must never change the real Windows sign-in entry.
        if (!app.IsUiTest) try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (c.StartWithWindows) key.SetValue("RustyLlama", "\"" + Environment.ProcessPath + "\" --tray"); else key.DeleteValue("RustyLlama", false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        app.Save();
        ThemeManager.Apply(p); await SendThemeAsync(); await SendChatViewAsync();
        ModePicker.SelectedItem = p.ThemeMode; ThemePicker.SelectedItem = p.AccentName; FontPicker.SelectedItem = p.UiFont;
        ChatStylePicker.SelectedIndex = Math.Max(0, Array.FindIndex(ChatStyles, s => s.Key == p.ChatStyle));
        StartupSwitch.IsChecked = c.StartWithWindows;
        LoadWindowPreferences(); RefreshModels(p.SelectedId);
        if (c.DownloadModel is { } offer)
        {
            await OpenAddModelsAsync(cloud: false);
            CatalogFilter.SelectedIndex = 0; CatalogPicker.SelectedItem = offer; CatalogLicense.IsChecked = c.ModelLicenseReviewed;
            if (c.ModelLicenseReviewed && activeDownload is not { IsCompleted: false })
            { downloadCancellation = new CancellationTokenSource(); activeDownload = DownloadAndAddAsync(offer, downloadCancellation.Token); }
            else DownloadStatus.Text = "Review the model card and license, tick the confirmation, then press Download.";
        }
    }
}
