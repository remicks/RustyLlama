namespace RustyLlama;
public partial class MainWindow
{
    private void TaskPresetChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (initializing || TaskPresetPicker.SelectedItem is not TaskPreset preset) return;
        app.Settings.TaskPreset = preset.Id; app.Save();
    }
    private void ModelStorageClick(object sender, RoutedEventArgs e) => OpenModelTools(true);
    private void ModelComparisonClick(object sender, RoutedEventArgs e) => OpenModelTools(false);
    private void OpenModelTools(bool storage)
    {
        if (chatBusy || app.ChatBar?.Busy == true || app.Server.ImageBusy || activeDownload is { IsCompleted: false }) { MessageBox.Show(this, "Finish active chat, image work and downloads before opening model tools.", "Model tools"); return; }
        try { localWorkflowOpen = true; new ModelToolsWindow(app, storage) { Owner = this }.ShowDialog(); }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.Text.Json.JsonException) { MessageBox.Show(this, "Model tools could not read the configuration: " + ex.Message, "Model tools"); }
        finally { localWorkflowOpen = false; UpdateModelPrompt(); _ = NotifyChatStateAsync(); }
    }
}
