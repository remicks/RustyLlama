namespace RustyLlama;
public partial class MainWindow
{
    private void TaskPresetChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (initializing || TaskPresetPicker.SelectedItem is not TaskPreset preset) return;
        app.Settings.TaskPreset = preset.Id; app.Save();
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
