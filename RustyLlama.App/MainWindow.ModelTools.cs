namespace RustyLlama;
public partial class MainWindow
{
    private void TaskPresetChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (initializing || TaskPresetPicker.SelectedItem is not TaskPreset preset) return;
        app.Settings.TaskPreset = preset.Id; app.Save();
    }
    /// <summary>Built-in and custom presets in the Task picker, keeping the chosen one.</summary>
    internal void RefreshTaskPresets()
    {
        var was = initializing; initializing = true;
        try
        {
            var all = TaskPresets.For(app.Settings);
            TaskPresetPicker.ItemsSource = all;
            TaskPresetPicker.SelectedItem = all.FirstOrDefault(p => p.Id == app.Settings.TaskPreset) ?? all[0];
        }
        finally { initializing = was; }
        UpdateOptionsSummary();
    }
    private void ManagePresetsClick(object sender, RoutedEventArgs e)
    {
        var window = new PresetsWindow(Window.GetWindow(TaskPresetPicker) ?? this, app);
        window.ShowDialog();
        if (window.Changed) RefreshTaskPresets();
    }
    private async void ModelStorageClick(object sender, RoutedEventArgs e) => await OpenModelToolsAsync(true);
    private async void ModelComparisonClick(object sender, RoutedEventArgs e) => await OpenModelToolsAsync(false);
    private async Task OpenModelToolsAsync(bool storage)
    {
        if (chatBusy || app.ChatBar?.Busy == true || app.Server.ImageBusy || activeDownload is { IsCompleted: false }) { await ShowPageNoticeAsync("Finish the active chat, image work and downloads before opening " + (storage ? "Model storage." : "Compare models."), storage ? "Model storage" : "Compare models"); return; }
        try { localWorkflowOpen = true; new ModelToolsWindow(app, storage) { Owner = this }.ShowDialog(); }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.Text.Json.JsonException) { Dialogs.Problem(this, "Couldn't read the configuration: " + ex.Message, storage ? "Model storage" : "Compare models"); }
        finally { localWorkflowOpen = false; UpdateModelPrompt(); _ = NotifyChatStateAsync(); }
    }
}
