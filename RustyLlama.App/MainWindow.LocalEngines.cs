namespace RustyLlama;

public partial class MainWindow
{
    private LocalEngineStore Engines => new(app.Store.LocalFolder);
    internal TokenSnapshot ExternalTokens { get; private set; } = new("Idle");
    private IReadOnlyList<LocalEngineProfile> EngineProfiles
    {
        get { try { return Engines.Load(); } catch (Exception ex) when (ex is IOException or ArgumentException or System.Text.Json.JsonException) { return []; } }
    }
    private LocalEngineProfile? SelectedExternalModel => EngineProfiles.FirstOrDefault(p => p.Key == app.Settings.ChatModelKey);
    private ExternalChatBackend ExternalBackend(LocalEngineProfile profile) => new(profile,
        snapshot => Dispatcher.BeginInvoke(() => { if (app.Settings.ChatModelKey == profile.Key) { ExternalTokens = snapshot; UpdateTokens(); app.ExternalTokensChanged(); } }),
        measurement => Dispatcher.BeginInvoke(() => app.Server.Performance.Add(new(DateTimeOffset.UtcNow, profile.Label, profile.Engine.ToString(), measurement.Compute,
            profile.Context, "Completed", measurement.Tokens, measurement.TokensPerSecond, false, measurement.FirstTokenMs, measurement.ElapsedMs, null))));
    private async void GuidedLocalSetupClick(object sender, RoutedEventArgs e)
    {
        if (chatBusy || app.ChatBar?.Busy == true) { MessageBox.Show(this, "Finish or cancel the active chat before configuring another local model.", "Local setup"); return; }
        var wizard = new LocalSetupWindow(app) { Owner = this };
        if (wizard.ShowDialog() == true)
        {
            RefreshModels(app.Settings.SelectedId); RefreshChatModels();
            await ChatModelSwitchedAsync();
        }
    }
}
