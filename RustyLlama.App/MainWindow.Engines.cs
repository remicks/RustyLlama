namespace RustyLlama;
public partial class MainWindow
{
    private async void EngineDashboardClick(object sender, RoutedEventArgs e)
    {
        if (localWorkflowOpen) return;
        EngineDashboardWindow? dashboard = null;
        try { localWorkflowOpen = true; dashboard = new EngineDashboardWindow(app) { Owner = this }; dashboard.ShowDialog(); }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.Text.Json.JsonException or UnauthorizedAccessException) { MessageBox.Show(this, "Could not read the engine profiles. " + ex.Message, "Engine dashboard"); }
        finally { localWorkflowOpen = false; RefreshModels(app.Settings.SelectedId); RefreshChatModels(); UpdateModelPrompt(); await NotifyChatStateAsync(); }
        if (dashboard?.OpenSetup == true) GuidedLocalSetupClick(this, e);
    }
    private void ModelAdvisorClick(object sender, RoutedEventArgs e) => new ModelAdvisorWindow(app, CatalogPicker.SelectedItem as ModelOffer) { Owner = this }.ShowDialog();
}
