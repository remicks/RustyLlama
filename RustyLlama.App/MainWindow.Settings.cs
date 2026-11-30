using Microsoft.Win32;
using System.Diagnostics;
namespace RustyLlama;

public partial class MainWindow
{
    private readonly ModelDownloader downloader = new();
    private CancellationTokenSource? downloadCancellation;
    private Task? activeDownload;

    private void LoadWindowPreferences()
    {
        var p = app.Settings;
        StartInTraySwitch.IsChecked = p.StartInTray;
        MinimizeSwitch.IsChecked = p.MinimizeToTray;
        CloseSwitch.IsChecked = p.CloseToTray;
        AutoModelSwitch.IsChecked = p.AutoStartModel;
        ConfirmExitSwitch.IsChecked = p.ConfirmExit;
        NotificationsSwitch.IsChecked = p.TrayNotifications;
        UpdateCheckSwitch.IsChecked = p.CheckUpdatesOnStart;
        TaskbarSwitch.IsChecked = p.ShowInTaskbar; ShowInTaskbar = p.ShowInTaskbar;
        WindowSizeSwitch.IsChecked = p.RememberWindowSize;
        DownloadFolderBox.Text = p.DownloadFolder;
        TextRuntimeBox.Text = p.TextRuntime;
        LoadImageEditor();
        CatalogFilter.ItemsSource = new[] { "Text models", "Image models and components", "All models" };
        CatalogFilter.SelectedIndex = 0;
        if (p.RememberWindowSize && double.IsFinite(p.WindowWidth) && double.IsFinite(p.WindowHeight))
        {
            Width = Math.Clamp(p.WindowWidth, MinWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width));
            Height = Math.Clamp(p.WindowHeight, MinHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height));
        }
    }
    internal void SaveWindowSize()
    {
        if (!app.Settings.RememberWindowSize || app.Settings.SidebarEnabled) return; // the docked size is not the window size to remember
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height) && bounds.Width >= MinWidth && bounds.Height >= MinHeight)
        {
            app.Settings.WindowWidth = bounds.Width; app.Settings.WindowHeight = bounds.Height; app.Save();
        }
    }
    internal void HideToTray() { Hide(); _ = DetachHiddenChatAsync(); }
    private async Task DetachHiddenChatAsync()
    {
        var view = web;
        if (view?.CoreWebView2 is not { } core) { ReleaseChat(false); return; }
        try
        {
            var draft = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("document.getElementById('prompt').value"));
            if (ReferenceEquals(web, view) && !IsVisible)
            {
                if (draft is { Length: <= 24000 }) draftText = draft;
                ReleaseChat(false);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException or JsonException) { }
    }
    internal void ToggleFromTray()
    {
        if (IsVisible && WindowState != WindowState.Minimized) HideToTray();
        else Reveal();
    }
    private void UpdateLogTimer()
    {
        if (logTimer is null) return;
        if (IsVisible && currentPage == "Logs") logTimer.Start(); else logTimer.Stop();
    }
    private async void DownloadsClick(object sender, RoutedEventArgs e) => await NavigateAsync("Downloads");
    private async void SettingsClick(object sender, RoutedEventArgs e) => await NavigateAsync("Settings");
    private void SaveSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = DownloadFolderBox.Text.Trim();
            if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException("Choose a folder on a local drive.");
            var p = app.Settings;
            p.StartInTray = StartInTraySwitch.IsChecked == true;
            p.MinimizeToTray = MinimizeSwitch.IsChecked == true;
            p.CloseToTray = CloseSwitch.IsChecked == true;
            p.AutoStartModel = AutoModelSwitch.IsChecked == true;
            p.ConfirmExit = ConfirmExitSwitch.IsChecked == true;
            p.TrayNotifications = NotificationsSwitch.IsChecked == true;
            p.CheckUpdatesOnStart = UpdateCheckSwitch.IsChecked == true;
            p.ShowInTaskbar = TaskbarSwitch.IsChecked == true; ShowInTaskbar = p.ShowInTaskbar;
            p.RememberWindowSize = WindowSizeSwitch.IsChecked == true;
            p.DownloadFolder = Path.GetFullPath(folder);
            var runtime = TextRuntimeBox.Text.Trim();
            if (runtime.Length > 0 && (!Path.IsPathFullyQualified(runtime) || !File.Exists(runtime) || !runtime.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Select an existing text runtime executable, or leave it blank until installed.");
            p.TextRuntime = runtime;
            if (app.Save()) DetailText.Text = "Settings saved.";
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Settings"); }
    }
    private void BrowseDownloadFolderClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Choose a model download folder" };
        if (Directory.Exists(DownloadFolderBox.Text)) picker.InitialDirectory = DownloadFolderBox.Text;
        if (picker.ShowDialog(this) == true) DownloadFolderBox.Text = picker.FolderName;
    }
    private void CatalogSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CatalogPicker.SelectedItem is not ModelOffer offer) return;
        CatalogSummary.Text = offer.Summary;
        PublisherUrl.Text = offer.Source.AbsoluteUri;
        CatalogLicense.IsChecked = false;
    }
    private void CatalogFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        var filter = CatalogFilter.SelectedIndex;
        CatalogPicker.ItemsSource = ModelCatalog.Offers.Where(x => filter == 2 || (filter == 0 ? x.Kind == "Text" : x.Kind != "Text")).ToArray();
        CatalogPicker.SelectedIndex = 0;
    }
    private void CopyPublisherClick(object sender, RoutedEventArgs e)
    {
        if (CatalogPicker.SelectedItem is not ModelOffer offer) return;
        try { Clipboard.SetText(offer.Source.AbsoluteUri); DownloadStatus.Text = "Model/distributor source link copied."; }
        catch (System.Runtime.InteropServices.COMException) { DownloadStatus.Text = "Clipboard is busy. You can select and copy the publisher address above."; }
    }
    private async void DownloadModelClick(object sender, RoutedEventArgs e)
    {
        if (activeDownload is { IsCompleted: false } || CatalogPicker.SelectedItem is not ModelOffer offer) return;
        if (CatalogLicense.IsChecked != true) { DownloadStatus.Text = "Review the selected model card/license and check the confirmation first."; return; }
        downloadCancellation = new CancellationTokenSource();
        activeDownload = DownloadAndAddAsync(offer, downloadCancellation.Token);
        await activeDownload;
    }
    private async Task DownloadAndAddAsync(ModelOffer offer, CancellationToken token)
    {
        DownloadButton.IsEnabled = false; CancelDownloadButton.IsEnabled = true; CatalogPicker.IsEnabled = false;
        DownloadStatus.Text = "Preparing download. Large models can take several minutes.";
        try
        {
            var progress = new Progress<DownloadProgress>(p => { DownloadBar.Value = p.Percent; DownloadStatus.Text = p.ToString(); });
            var path = await downloader.DownloadAsync(offer, app.Settings.DownloadFolder, progress, token);
            if (offer.Kind != "Text")
            {
                var image = app.Settings.Image;
                if (offer.Kind is "SDXL" or "FLUX2") { image.Family = offer.Kind == "SDXL" ? "SDXL" : "FLUX.2 Klein 4B"; image.Model = path; }
                if (offer.Kind == "Encoder") image.Encoder = path;
                if (offer.Kind == "VAE") image.Vae = path;
                app.Save(); LoadImageEditor(); DownloadStatus.Text = "Verified image model/component saved. Review setup on Images; nothing was started."; return;
            }
            var existing = app.Settings.Profiles.FirstOrDefault(p => string.Equals(p.Model, path, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) { RefreshModels(existing.Id); DownloadStatus.Text = "Verified. The existing model profile was selected."; return; }
            var template = app.Settings.Profiles.FirstOrDefault(p => p.Runtime == "llama.cpp" && File.Exists(p.Executable));
            var profile = new ModelProfile {
                Name = offer.Name, Model = path, Runtime = "llama.cpp", Executable = template?.Executable ?? app.Settings.TextRuntime,
                Device = template?.Device ?? "", Acceleration = template?.Acceleration ?? "Auto", Context = 4096, Port = template?.Port ?? 8088
            };
            app.Settings.Profiles.Add(profile); RefreshModels(profile.Id);
            DownloadStatus.Text = template is null ? "Verified and added. Select a native llama.cpp executable in Models before starting." : "Verified and added. Open Models to review it, then press Start when ready.";
        }
        catch (OperationCanceledException) { DownloadStatus.Text = token.IsCancellationRequested ? "Download cancelled." : "The model host stopped responding; retry when ready."; }
        catch (Exception ex) { DownloadStatus.Text = "Download failed: " + ex.Message; }
        finally
        {
            downloadCancellation?.Dispose(); downloadCancellation = null;
            if (downloader.PartialFileRetained) DownloadStatus.Text += " A temporary file could not be removed; check the download folder.";
            DownloadButton.IsEnabled = true; CancelDownloadButton.IsEnabled = false; CatalogPicker.IsEnabled = true;
        }
    }
    private void CancelDownloadClick(object sender, RoutedEventArgs e) => downloadCancellation?.Cancel();
    internal async Task PrepareExitAsync()
    {
        generation?.Cancel();
        refineCancellation?.Cancel();
        if (refineTask is not null) await refineTask;
        imageTaskCancellation?.Cancel(); app.Server.CancelImage();
        if (imageTask is not null) await imageTask;
        updateCancellation?.Cancel();
        if (updateTask is not null) await updateTask;
        if (activeChatTask is not null) await activeChatTask;
        downloadCancellation?.Cancel();
        if (activeDownload is not null) await activeDownload;
        downloader.Dispose();
        updates.Dispose();
    }
    internal async Task RunUiTestAsync()
    {
        if (app.Server.State != "Stopped") throw new InvalidOperationException("UI-only test must not load a model.");
        if (Icon is null) throw new InvalidOperationException("Application icon is missing.");
        foreach (var theme in ThemeCatalog.Presets)
        foreach (var mode in new[] { "Dark", "Light" })
        {
            app.Settings.AccentName = theme.Name; app.Settings.ThemeMode = mode;
            ThemeManager.Apply(app.Settings);
            await Task.Delay(1);
            var actual = (Background as SolidColorBrush)?.Color;
            var expected = (Color)ColorConverter.ConvertFromString(ThemeManager.Palette.Window);
            if (actual != expected) throw new InvalidOperationException("Window theme not applied: " + theme.Name + "/" + mode);
            if ((PageTitle.Foreground as SolidColorBrush)?.Color != ((SolidColorBrush)Application.Current.Resources["TextBrush"]).Color)
                throw new InvalidOperationException("Heading text is not themed.");
            foreach (var look in Enum.GetValues<TrayLook>()) { using var trayIcon = TrayIconFactory.Create(look); if (trayIcon.Width <= 0) throw new InvalidOperationException("Tray icon failed: " + look); }
        }
        app.Settings.AccentName = "Midnight Purple"; app.Settings.ThemeMode = "Dark"; ThemeManager.Apply(app.Settings);
        await NavigateAsync("Settings");
        SaveSettingsClick(this, new RoutedEventArgs());
        var stored = app.Store.Load();
        if (stored.MinimizeToTray != app.Settings.MinimizeToTray || stored.CloseToTray != app.Settings.CloseToTray) throw new InvalidOperationException("Settings persistence failed.");
        if (TrayIconFactory.LookFor("Stopped", false, "Stopped") != TrayLook.Stopped || TrayIconFactory.LookFor("Ready", false, "Idle") != TrayLook.Idle ||
            TrayIconFactory.LookFor("Ready", false, "Generating") != TrayLook.Busy || TrayIconFactory.LookFor("Ready", false, "Processing prompt") != TrayLook.Busy ||
            TrayIconFactory.LookFor("Starting", false, "Starting") != TrayLook.Busy || TrayIconFactory.LookFor("Stopped", true, "Stopped") != TrayLook.Busy ||
            TrayIconFactory.LookFor("Failed", false, "Failed") != TrayLook.Failed) throw new InvalidOperationException("Tray idle/busy mapping failed.");
        TaskbarSwitch.IsChecked = false; SaveSettingsClick(this, new RoutedEventArgs());
        if (ShowInTaskbar || app.Store.Load().ShowInTaskbar) throw new InvalidOperationException("Hiding the taskbar button failed to apply or persist.");
        var savedMinimize = app.Settings.MinimizeToTray; app.Settings.MinimizeToTray = false;
        Reveal(); WindowState = WindowState.Minimized; await Task.Delay(20);
        if (IsVisible) throw new InvalidOperationException("Minimizing without a taskbar button must hide to the tray.");
        app.Settings.MinimizeToTray = savedMinimize; Reveal();
        TaskbarSwitch.IsChecked = true; SaveSettingsClick(this, new RoutedEventArgs());
        if (!ShowInTaskbar || !app.Store.Load().ShowInTaskbar) throw new InvalidOperationException("Restoring the taskbar button failed.");
        Reveal(); WindowState = WindowState.Normal; Width = 1000; Height = 700; await Task.Delay(50);
        var fullWidth = ActualWidth;
        SetSidebar(true); await Task.Delay(400);
        if (NavPane.Visibility == Visibility.Visible || SidebarBar.Visibility != Visibility.Visible || ActualWidth > 520 || !Topmost || !app.Store.Load().SidebarEnabled)
            throw new InvalidOperationException($"Entering sidebar mode failed (width {ActualWidth}, topmost {Topmost}). {SidebarStatus.Text}");
        if (SystemParameters.WorkArea.Height - ActualHeight > 40) throw new InvalidOperationException("Sidebar is not full height: " + ActualHeight);
        SaveUiSnapshot("sidebar-chat.png");
        SidebarPagePicker.SelectedIndex = Array.FindIndex(SidebarPages, p => p.Key == "Settings"); await Task.Delay(20);
        SaveUiSnapshot("sidebar-settings.png");
        if (currentPage != "Settings") throw new InvalidOperationException("Sidebar page picker did not navigate.");
        await NavigateAsync("Chat");
        if (SidebarPagePicker.SelectedIndex != 0) throw new InvalidOperationException("Sidebar page picker did not follow navigation.");
        SetSidebar(false); await Task.Delay(400);
        if (NavPane.Visibility != Visibility.Visible || Math.Abs(ActualWidth - fullWidth) > 2 || app.Store.Load().SidebarEnabled)
            throw new InvalidOperationException($"Leaving sidebar mode did not restore the window ({ActualWidth} vs {fullWidth}).");
        Reveal(); ToggleFromTray(); if (IsVisible) throw new InvalidOperationException("Tray click did not hide the window.");
        ToggleFromTray(); if (!IsVisible) throw new InvalidOperationException("Tray click did not show the window.");
        app.Settings.MinimizeToTray = true; WindowState = WindowState.Minimized; await Task.Delay(20);
        if (IsVisible) throw new InvalidOperationException("Minimize-to-tray failed.");
        Reveal(); app.Settings.MinimizeToTray = false; WindowState = WindowState.Minimized; await Task.Delay(20);
        if (!IsVisible) throw new InvalidOperationException("Normal minimize was hidden.");
        Reveal(); app.Settings.CloseToTray = true; Close();
        if (IsVisible) throw new InvalidOperationException("Close-to-tray failed.");
        Reveal();
        await RunChatUiTestsAsync();
        if (app.Server.State != "Stopped") throw new InvalidOperationException("UI test unexpectedly loaded a model.");
    }
}
