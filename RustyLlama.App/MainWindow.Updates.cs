using System.Diagnostics;
using System.Net.Http;
namespace RustyLlama;

public partial class MainWindow
{
    private readonly UpdateService updates = new();
    private AvailableUpdate? availableUpdate;
    private CancellationTokenSource? updateCancellation;
    private Task? updateTask;
    private readonly UpdateMutationGate updateGate = new();
    private static string AppFolder => Path.GetFullPath(AppContext.BaseDirectory);
    private string UpdatesFolder => Path.Combine(app.Store.LocalFolder, "Updates");
    private async void UpdatesClick(object sender, RoutedEventArgs e) => await NavigateAsync("Updates");

    private void RefreshUpdateDetails()
    {
        var checkedAt = app.Settings.LastUpdateCheck;
        UpdateDetails.Text = "Current version: " + UpdateService.Current +
            "\nUpdate channel: " + (app.Settings.IncludePreviewReleases ? "Stable and preview" : "Stable") +
            "\nLast successful check: " + (checkedAt == default ? "Never" : DateTime.SpecifyKind(checkedAt, DateTimeKind.Utc).ToLocalTime().ToString("g"));
    }

    private void LoadUpdatePreferences()
    {
        UpdateCheckSwitch.IsChecked = app.Settings.CheckUpdatesOnStart;
        PreviewUpdatesSwitch.IsChecked = app.Settings.IncludePreviewReleases;
    }

    private bool UpdatePreferencesDirty =>
        (UpdateCheckSwitch.IsChecked == true) != app.Settings.CheckUpdatesOnStart ||
        (PreviewUpdatesSwitch.IsChecked == true) != app.Settings.IncludePreviewReleases;

    private void DiscardUpdatePreferencesClick(object sender, RoutedEventArgs e)
    {
        LoadUpdatePreferences(); UpdatePreferencesStatus.Text = "Changes discarded.";
    }
    private void SaveUpdatePreferencesClick(object sender, RoutedEventArgs e) => SaveUpdatePreferences();

    private bool SaveUpdatePreferences()
    {
        var candidate = app.Settings.StageSettingsEdit();
        var channelChanged = candidate.IncludePreviewReleases != (PreviewUpdatesSwitch.IsChecked == true);
        if (channelChanged && updateTask is { IsCompleted: false })
        {
            Status.Problem(UpdatePreferencesStatus, "Wait for the current update action to finish before changing the channel.");
            return false;
        }
        candidate.CheckUpdatesOnStart = UpdateCheckSwitch.IsChecked == true;
        candidate.IncludePreviewReleases = PreviewUpdatesSwitch.IsChecked == true;
        if (!app.CommitSettingsEdit(candidate))
        {
            Status.Problem(UpdatePreferencesStatus, "Update preferences could not be saved.");
            return false;
        }
        if (channelChanged)
        {
            availableUpdate = null;
            StageUpdateButton.IsEnabled = false;
            UpdateStatus.Text = "Channel changed. Check for updates to see what is available.";
        }
        RefreshUpdateDetails();
        UpdatePreferencesStatus.Text = "Update preferences saved.";
        return true;
    }

    private bool LeavingUpdates()
    {
        if (!UpdatePreferencesDirty) return true;
        if (app.IsUiTest) { LoadUpdatePreferences(); return true; }
        var answer = Dialogs.Show(this, "Save your update preferences before leaving?", "Unsaved update preferences", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
        if (answer == MessageBoxResult.No) { LoadUpdatePreferences(); return true; }
        return answer == MessageBoxResult.Yes && SaveUpdatePreferences();
    }
    private void CopyReleasesLinkClick(object sender, RoutedEventArgs e) => CopyLink(availableUpdate?.Page.ToString() ?? UpdateService.ReleasesPage);
    private async void CheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesAsync();
    }
    private Task CheckForUpdatesAsync() => updateTask is { IsCompleted: false } ? updateTask : updateGate.Busy ? Task.CompletedTask : updateTask = RunUpdateActionAsync(false);
    internal async Task CheckForUpdatesFromTrayAsync()
    {
        Reveal();
        await NavigateAsync("Updates");
        if (currentPage == "Updates") await CheckForUpdatesAsync();
    }
    private async void StageUpdateClick(object sender, RoutedEventArgs e)
    {
        if (updateTask is { IsCompleted: false } || updateGate.Busy || availableUpdate is null) return;
        var running = app.Server.ImageBusy || app.Server.State is "Starting" or "Ready";
        var message = "Install RustyLlama " + availableUpdate.Version + (availableUpdate.Prerelease ? " (preview)" : "") + " now?\n\nRustyLlama will download and verify the update, " +
            (running ? "stop the model it owns, " : "") + "replace its program files and restart. Your settings, chats, models and runtimes are not changed. The current version is kept so you can roll back.";
        if (Dialogs.Show(this, message, "Install update", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        updateTask = RunUpdateActionAsync(true); await updateTask;
    }
    private void CancelUpdateClick(object sender, RoutedEventArgs e) { if (updateGate.CanCancel) updateCancellation?.Cancel(); }
    private async void RollbackUpdateClick(object sender, RoutedEventArgs e)
    {
        if (updateTask is { IsCompleted: false } || updateGate.Busy) return;
        var journal = UpdateInstaller.ReadJournal(AppFolder);
        if (journal is null) { RefreshRollbackState(); return; }
        if (Dialogs.Show(this, "Restore RustyLlama " + journal.FromVersion + " and restart? This stops any model currently owned by RustyLlama.", "Restore previous version", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (!updateGate.TryBegin(cancellable: false)) return;
        CheckUpdatesButton.IsEnabled = StageUpdateButton.IsEnabled = RollbackUpdateButton.IsEnabled = false;
        updateTask = RestoreVersionAsync(journal.FromVersion);
        await updateTask;
    }
    private async Task RestoreVersionAsync(string version)
    {
        try
        {
            await Task.Run(() => UpdateInstaller.RestorePrevious(AppFolder));
            try { StartUpdatedProcess(CreateUpdatedProcessInfo()); }
            catch (Exception) { UpdateStatus.Text = "Restored " + version + " on disk, but couldn’t restart it. Close this window and open RustyLlama again."; return; }
            UpdateStatus.Text = "Restored " + version + ".";
            FinishRestart();
        }
        catch (Exception ex) { UpdateStatus.Text = "Restore failed: " + ex.Message; }
        finally
        {
            updateGate.End();
            RestoreUpdateControls();
        }
    }
    private void RestoreUpdateControls()
    {
        CheckUpdatesButton.IsEnabled = true;
        StageUpdateButton.IsEnabled = availableUpdate?.Signature is not null;
        RefreshRollbackState();
    }
    private void RefreshRollbackState()
    {
        var journal = UpdateInstaller.ReadJournal(AppFolder);
        RollbackUpdateButton.IsEnabled = !updateGate.Busy;
        RollbackUpdateButton.Visibility = journal is not null && journal.ToVersion == UpdateService.Current.ToString() ? Visibility.Visible : Visibility.Collapsed;
        if (journal is not null) RollbackUpdateButton.Content = "Restore " + journal.FromVersion;
    }
    internal void ShowUpdateResult(string? previous)
    {
        RefreshRollbackState();
        if (previous is not null) UpdateStatus.Text = "Updated from " + previous + " to " + UpdateService.Current + ".";
    }
    private async Task RunUpdateActionAsync(bool install)
    {
        if (!updateGate.TryBegin(cancellable: true)) return;
        CheckUpdatesButton.IsEnabled = false; StageUpdateButton.IsEnabled = false; RollbackUpdateButton.IsEnabled = false; CancelUpdateButton.IsEnabled = true; CancelUpdateButton.Visibility = Visibility.Visible;
        // Installing has no overall time limit (a large update on a slow link keeps going while data arrives; each read has an
        // idle limit), and Cancel stops it. A check gives up after 30 seconds.
        updateCancellation = install ? new CancellationTokenSource() : new CancellationTokenSource(TimeSpan.FromSeconds(30));
        bool restarting = false;
        try
        {
            if (install && availableUpdate is { } release)
            {
                UpdateInstaller.EnsureInstallable(AppFolder);
                UpdateStatus.Text = "Checking " + release.Version + "'s signature, then downloading and verifying it…";
                var zip = await updates.StageAsync(release, UpdatesFolder, updateCancellation.Token);
                UpdateStatus.Text = "Unpacking the verified update…";
                var extracted = Path.Combine(UpdatesFolder, "extracted-" + release.Version);
                await Task.Run(() => UpdateInstaller.Extract(zip, extracted), updateCancellation.Token);
                updateCancellation.Token.ThrowIfCancellationRequested();
                updateGate.BeginCommit();
                CancelUpdateButton.IsEnabled = false;
                CancelUpdateButton.Visibility = Visibility.Collapsed;
                UpdateStatus.Text = "Stopping the model and installing " + release.Version + "…";
                await app.Server.StopAsync();
                var info = CreateUpdatedProcessInfo();
                await Task.Run(() => UpdateInstaller.Apply(extracted, AppFolder, UpdateService.Current, release.Version,
                    () => StartUpdatedProcess(info), recordInstalledManifest: true));
                restarting = true;
                try { Directory.Delete(extracted, true); File.Delete(zip); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                FinishRestart();
            }
            else
            {
                UpdateStatus.Text = "Checking GitHub releases…";
                availableUpdate = await updates.CheckAsync(updateCancellation.Token, app.Settings.IncludePreviewReleases);
                app.Settings.LastUpdateCheck = DateTime.UtcNow; app.Save();
                RefreshUpdateDetails();
                UpdateStatus.Text = DescribeAvailable();
            }
        }
        catch (OperationCanceledException) { UpdateStatus.Text = "Update cancelled or timed out. Nothing was installed."; }
        catch (UpdateRecoveryException ex) { UpdateStatus.Text = ex.Message; }
        catch (UpdateRestartException)
        { UpdateStatus.Text = "The new version could not be started. Your previous version and rollback were restored."; }
        catch (Exception ex) { UpdateStatus.Text = (install ? "Update not installed: " : "") + ex.Message; }
        finally
        {
            updateCancellation.Dispose(); updateCancellation = null; CancelUpdateButton.IsEnabled = false; CancelUpdateButton.Visibility = Visibility.Collapsed;
            updateGate.End();
            if (!restarting) RestoreUpdateControls();
        }
    }
    private string DescribeAvailable() => availableUpdate is null
        ? "RustyLlama " + UpdateService.Current + " is up to date."
        : "RustyLlama " + availableUpdate.Version + (availableUpdate.Prerelease ? " (preview)" : "") + " is available. You have " + UpdateService.Current + "." +
          (availableUpdate.Signature is null ? " It isn't signed for in-app updates, so download it from the release page instead." : "");
    private ProcessStartInfo CreateUpdatedProcessInfo()
    {
        var info = new ProcessStartInfo(Path.Combine(AppFolder, "RustyLlama.exe")) { UseShellExecute = false, WorkingDirectory = AppFolder };
        info.ArgumentList.Add("--after-update"); info.ArgumentList.Add(Environment.ProcessId.ToString());
        info.ArgumentList.Add("--previous-version"); info.ArgumentList.Add(UpdateService.Current.ToString());
        if (!IsVisible) info.ArgumentList.Add("--tray");
        return info;
    }

    private sealed class UpdateRestartException(Exception inner) : IOException("RustyLlama could not be restarted.", inner);
    private static void StartUpdatedProcess(ProcessStartInfo info)
    {
        try { using var started = Process.Start(info) ?? throw new IOException("No restart process was returned."); }
        catch (Exception ex) { throw new UpdateRestartException(ex); }
    }

    private void FinishRestart()
    {
        // Exit after the current update task unwinds; PrepareExitAsync awaits that task.
        _ = Dispatcher.BeginInvoke(async () => await app.ExitAsync(true));
    }
    /// <summary>Quiet background check, at most once a day, when the user has it enabled.</summary>
    internal async Task CheckForUpdatesInBackgroundAsync()
    {
        if (!app.Settings.CheckUpdatesOnStart || DateTime.UtcNow - app.Settings.LastUpdateCheck < TimeSpan.FromHours(20)) return;
        await Task.Delay(TimeSpan.FromSeconds(20));
        if (!app.Settings.CheckUpdatesOnStart || updateTask is { IsCompleted: false } ||
            DateTime.UtcNow - app.Settings.LastUpdateCheck < TimeSpan.FromHours(20)) return;
        var channel = app.Settings.IncludePreviewReleases;
        var lastCheck = app.Settings.LastUpdateCheck;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var release = await updates.CheckAsync(timeout.Token, channel);
            if (!app.Settings.CheckUpdatesOnStart || channel != app.Settings.IncludePreviewReleases ||
                lastCheck != app.Settings.LastUpdateCheck || updateTask is { IsCompleted: false }) return;
            availableUpdate = release;
            app.Settings.LastUpdateCheck = DateTime.UtcNow; app.Save();
            RefreshUpdateDetails();
            UpdateStatus.Text = DescribeAvailable(); StageUpdateButton.IsEnabled = availableUpdate?.Signature is not null;
            if (availableUpdate is not null) app.NotifyUpdateAvailable(availableUpdate);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException) { }
    }
}
