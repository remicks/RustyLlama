namespace RustyLlama;

public partial class MainWindow
{
    private bool gamingChanging;
    private sealed record PerformanceRow(string Title, string Detail, string Metrics);
    private async void PerformanceClick(object sender, RoutedEventArgs e) => await NavigateAsync("Performance");
    private void ClearPerformanceClick(object sender, RoutedEventArgs e) => app.Server.Performance.Clear();
    private void PerformanceChanged() => Dispatcher.BeginInvoke(RefreshPerformance);
    private void RefreshPerformance()
    {
        var entries = app.Server.Performance.Entries;
        PerformanceEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PerformanceRows.ItemsSource = entries.Reverse().Select(p => new PerformanceRow(
            p.Model + " · " + p.Outcome,
            $"{p.CompletedUtc.ToLocalTime():g} · {p.Runtime} · {p.Compute} · Context {p.Context:N0}",
            $"{(p.Tokens is int tokens ? tokens.ToString("N0") : "—")} tokens  |  {(p.TokensPerSecond is double speed ? speed.ToString("0.0") + " tok/s" + (p.Sampled ? " (observed)" : "") : "Speed unavailable")}\n" +
            $"First token: {(p.FirstTokenMs is double first ? (first / 1000).ToString("0.00") + " s" : "unavailable")}  |  Total: {p.ElapsedMs / 1000:0.00} s  |  Process RAM: {(p.ProcessRamBytes is long bytes ? (bytes / 1048576d).ToString("N0") + " MB" : "unavailable")}"));
    }
    private async void GamingClick(object sender, RoutedEventArgs e) => await ToggleGamingModeAsync();
    internal async Task ToggleGamingModeAsync(bool confirm = true)
    {
        if (gamingChanging) return;
        bool enable = !app.Server.GamingMode;
        if (enable && confirm && (app.Server.ImageBusy || app.Server.State is "Ready" or "Starting") && MessageBox.Show(this,
            "Gaming mode stops this app's model, cancels active requests, and blocks model starts until you turn it off. Continue?",
            "Gaming mode", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        gamingChanging = true; GamingButton.IsEnabled = false;
        try
        {
            app.Settings.GamingMode = enable; app.Save();
            if (enable) { generation?.Cancel(); chatSession++; partialResponse = ""; }
            await app.Server.SetGamingModeAsync(enable);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Gaming mode"); }
        finally { gamingChanging = false; GamingButton.IsEnabled = true; UpdateState(); }
    }
}
