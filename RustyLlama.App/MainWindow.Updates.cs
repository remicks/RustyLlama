namespace RustyLlama;

public partial class MainWindow
{
    private readonly UpdateService updates = new();
    private AvailableUpdate? availableUpdate;
    private CancellationTokenSource? updateCancellation;
    private Task? updateTask;
    private async void UpdatesClick(object sender, RoutedEventArgs e) => await NavigateAsync("Updates");
    private void CopyReleasesLinkClick(object sender, RoutedEventArgs e) => CopyLink(UpdateService.ReleasesPage);
    private async void CheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        if (updateTask is { IsCompleted: false }) return;
        updateTask = RunUpdateActionAsync(false); await updateTask;
    }
    private async void StageUpdateClick(object sender, RoutedEventArgs e)
    {
        if (updateTask is { IsCompleted: false }) return;
        updateTask = RunUpdateActionAsync(true); await updateTask;
    }
    private void CancelUpdateClick(object sender, RoutedEventArgs e) => updateCancellation?.Cancel();
    private async Task RunUpdateActionAsync(bool stage)
    {
        CheckUpdatesButton.IsEnabled = false; StageUpdateButton.IsEnabled = false; CancelUpdateButton.IsEnabled = true;
        updateCancellation = new CancellationTokenSource(stage ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(30));
        try
        {
            if (stage && availableUpdate is { } release)
            {
                UpdateStatus.Text = "Downloading and checking the portable ZIP. Nothing will be installed or executed.";
                var path = await updates.StageAsync(release, Path.Combine(app.Store.Folder, "Updates"), updateCancellation.Token);
                UpdateStatus.Text = "ZIP checksum and archive checks passed. Staged at: " + path + "\nAutomatic installation is unavailable until signed packages and rollback are configured.";
            }
            else
            {
                UpdateStatus.Text = "Checking GitHub releases…"; availableUpdate = await updates.CheckAsync(updateCancellation.Token);
                UpdateStatus.Text = availableUpdate is null ? "Version " + UpdateService.Current + " is current for the accessible stable release channel." : "Version " + availableUpdate.Version + " is available. You can download and verify its ZIP before installing manually.";
            }
        }
        catch (OperationCanceledException) { UpdateStatus.Text = "Update operation cancelled or timed out."; }
        catch (Exception ex) { UpdateStatus.Text = ex.Message; }
        finally { updateCancellation.Dispose(); updateCancellation = null; CheckUpdatesButton.IsEnabled = true; StageUpdateButton.IsEnabled = availableUpdate is not null; CancelUpdateButton.IsEnabled = false; }
    }
}
