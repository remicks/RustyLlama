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
        LoadSettingsPage();
        LoadImageEditor();
        CatalogFilter.ItemsSource = new[] { "Text models", "Image models and components", "All models" };
        CatalogFilter.SelectedIndex = 0;
        if (p.RememberWindowSize && double.IsFinite(p.WindowWidth) && double.IsFinite(p.WindowHeight))
        {
            Width = Math.Clamp(p.WindowWidth, MinWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width));
            Height = Math.Clamp(p.WindowHeight, MinHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height));
        }
    }
    /// <summary>Puts the saved general settings back into the Settings page controls.</summary>
    private void LoadSettingsPage()
    {
        var p = app.Settings;
        StartInTraySwitch.IsChecked = p.StartInTray;
        MinimizeSwitch.IsChecked = p.MinimizeToTray;
        CloseSwitch.IsChecked = p.CloseToTray;
        AutoModelSwitch.IsChecked = p.AutoStartModel;
        ManagedJobsSwitch.IsChecked = p.ManagedJobs;
        ConfirmExitSwitch.IsChecked = p.ConfirmExit;
        NotificationsSwitch.IsChecked = p.TrayNotifications;
        TaskbarSwitch.IsChecked = p.ShowInTaskbar; ShowInTaskbar = p.ShowInTaskbar;
        WindowSizeSwitch.IsChecked = p.RememberWindowSize;
        DownloadFolderBox.Text = p.DownloadFolder;
        LoadIdleSetting();
        TextRuntimeBox.Text = p.TextRuntime;
        SaveHistorySwitch.IsChecked = p.SaveChatHistory;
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
    internal void HideToTray() { Hide(); if (!ChatDetached) _ = DetachHiddenChatAsync(); }
    private async Task DetachHiddenChatAsync()
    {
        var view = web;
        if (view?.CoreWebView2 is not { } core) { ReleaseChat(false); return; }
        try
        {
            var draft = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("document.getElementById('prompt').value"));
            if (ReferenceEquals(web, view) && !ChatHostVisible)
            {
                if (draft is { Length: <= 24000 }) draftText = draft;
                ReleaseChat(false);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException or JsonException) { }
    }
    private bool MainWindowShowing => IsVisible && WindowState != WindowState.Minimized;
    // Check native disablement as well as owned WPF windows; Windows file pickers don't appear in OwnedWindows.
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(nint hwnd);
    internal bool TrayCommandsBlocked
    {
        get
        {
            // Detached chat intentionally has no owner and stays independently visible.
            if (setupWizardOpen || localWorkflowOpen || OwnedWindows.OfType<Window>().Any(w => w.IsVisible)) return true;
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            return handle != 0 && !IsWindowEnabled(handle);
        }
    }
    internal string TrayWindowAction => TrayCommandsBlocked ? "Finish open dialog first" : MainWindowShowing ? "Hide RustyLlama" : "Open RustyLlama";
    internal void ToggleFromTray()
    {
        if (TrayCommandsBlocked) return;
        if (MainWindowShowing) HideToTray();
        else Reveal();
    }
    internal async Task OpenSettingsFromTrayAsync()
    {
        if (TrayCommandsBlocked) return;
        Reveal();
        await NavigateAsync("Settings");
    }
    private void UpdateLogTimer()
    {
        if (logTimer is null) return;
        if (IsVisible && currentPage == "Logs") logTimer.Start(); else logTimer.Stop();
    }
    private async void DownloadsClick(object sender, RoutedEventArgs e) => await OpenAddModelsAsync(cloud: false);
    private async void SettingsClick(object sender, RoutedEventArgs e) => await NavigateAsync("Settings");
    /// <summary>Saves every section of the Settings page at once: general, sidebar, replies, saved chats, overlay and chat bar.</summary>
    private async void SaveSettingsClick(object sender, RoutedEventArgs e) => await SaveSettingsAsync();
    private async Task<bool> SaveSettingsAsync()
    {
        try
        {
            if (OverlayHotkeyPicker.SelectedItem as string is { } hotkey && hotkey != "None" && hotkey == ChatBarHotkeyPicker.SelectedItem as string && ChatBarSwitch.IsChecked == true)
                throw new ArgumentException("The overlay and chat bar need different shortcuts.");
            var folder = DownloadFolderBox.Text.Trim();
            if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException("Choose a folder on a local drive.");
            var p = app.Settings.StageSettingsEdit();
            p.StartInTray = StartInTraySwitch.IsChecked == true;
            p.MinimizeToTray = MinimizeSwitch.IsChecked == true;
            p.CloseToTray = CloseSwitch.IsChecked == true;
            p.AutoStartModel = AutoModelSwitch.IsChecked == true;
            p.ManagedJobs = ManagedJobsSwitch.IsChecked == true;
            p.ConfirmExit = ConfirmExitSwitch.IsChecked == true;
            p.TrayNotifications = NotificationsSwitch.IsChecked == true;
            p.ShowInTaskbar = TaskbarSwitch.IsChecked == true;
            p.RememberWindowSize = WindowSizeSwitch.IsChecked == true;
            p.UnloadIdleMinutes = IdleChoices[Math.Max(0, IdleUnloadPicker.SelectedIndex)];
            p.DownloadFolder = Path.GetFullPath(folder);
            var runtime = TextRuntimeBox.Text.Trim();
            if (runtime.Length > 0 && (!Path.IsPathFullyQualified(runtime) || !File.Exists(runtime) || !runtime.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Select an existing text runtime executable, or leave it blank until installed.");
            p.TextRuntime = runtime;
            bool historyChanged = p.SaveChatHistory != (SaveHistorySwitch.IsChecked == true);
            p.SaveChatHistory = SaveHistorySwitch.IsChecked == true;
            ReadSidebarSettings(p);
            ApplyReplyEdits(p);
            ReadOverlaySettings(p);
            if (!app.CommitSettingsEdit(p)) { Status.Problem(SettingsSaveStatus, "Settings couldn't be saved. Check free space and folder access."); return false; }
            pendingReplies.Clear();
            ShowInTaskbar = p.ShowInTaskbar;
            var problems = new List<string>();
            if (WriteStartupEntry() is { } startupProblem) problems.Add(startupProblem);
            dock?.Configure(SidebarOptions.From(app.Settings));
            app.Overlay?.Configure();
            problems.AddRange(app.ApplyHotkeys());
            UpdateModelPrompt();
            if (historyChanged) await SendChatViewAsync();
            settingsSnapshot = SettingsSnapshot();
            if (problems.Count > 0) Status.Problem(SettingsSaveStatus, "Settings saved, but: " + string.Join(" ", problems));
            else SettingsSaveStatus.Text = p.ManagedJobs == app.Server.ManagedJobs ? "Settings saved." : "Settings saved. Restart RustyLlama to change job mode.";
            return true;
        }
        catch (ArgumentException ex) { Status.Problem(SettingsSaveStatus, ex.Message); return false; }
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
                app.Save(); LoadImageEditor();
                DownloadStatus.Text = "Verified image model/component saved." + (File.Exists(image.Executable) ? " Review setup on Images; nothing was started." : " Next, open Images and press Install image runtime — images need it to run."); return;
            }
            var existing = app.Settings.Profiles.FirstOrDefault(p => string.Equals(p.Model, path, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) { RefreshModels(existing.Id); DownloadStatus.Text = "Verified. The existing model profile was selected."; return; }
            var template = app.Settings.Profiles.FirstOrDefault(p => p.Runtime == "llama.cpp" && File.Exists(p.Executable));
            ModelProfile profile;
            if (ModelCatalog.IsPinnedGptOss20B(offer))
            {
                var recommended = RuntimeCatalog.Get(RuntimeCatalog.RecommendedText(RuntimeCatalog.DetectGpus()));
                var installed = RuntimeInstaller.Find(RuntimeInstaller.DefaultRoot, recommended);
                profile = ModelCatalog.NewGptOss20BProfile(path, template, recommended, installed);
            }
            else profile = new ModelProfile {
                Name = offer.Name, Model = path, Runtime = "llama.cpp", Executable = template?.Executable ?? app.Settings.TextRuntime,
                Device = template?.Device ?? "", Acceleration = template?.Acceleration ?? "Auto", Context = 4096, Port = template?.Port ?? 8088
            };
            app.Settings.Profiles.Add(profile); RefreshModels(profile.Id);
            DownloadStatus.Text = string.IsNullOrEmpty(profile.Executable)
                ? "Verified and added. Select a current native llama.cpp runtime in Models before starting."
                : "Verified and added. Open Models to review it, then press Start when ready.";
        }
        catch (OperationCanceledException) { DownloadStatus.Text = token.IsCancellationRequested ? "Download cancelled." : "The model host stopped responding; retry when ready."; }
        catch (Exception ex) { DownloadStatus.Text = "Download failed: " + ex.Message; }
        finally
        {
            downloadCancellation?.Dispose(); downloadCancellation = null;
            if (downloader.PartialFileRetained) DownloadStatus.Text += " Retained download parts can be resumed by downloading the same model again, or discarded in Model storage.";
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
#if UI_TESTS
    internal async Task RunUiTestAsync()
    {
        if (app.Server.State != "Stopped") throw new InvalidOperationException("UI-only test must not load a model.");
        if (Icon is null) throw new InvalidOperationException("Application icon is missing.");
        await TestPinnedGptOssCatalogAsync();
        File.WriteAllText(Path.Combine(app.Store.Folder, "pinned-model-ui-result.txt"), "PASS: pinned gpt-oss selection, source and MXFP4 display, license reset and profile isolation. No actual download or model start.");
        foreach (var theme in ThemeCatalog.Presets)
        foreach (var mode in new[] { "Dark", "Light" })
        {
            app.Settings.AccentName = theme.Name; app.Settings.ThemeMode = mode;
            ThemeManager.Apply(app.Settings);
            await Task.Delay(1);
            var expectedShell = (Brush)Application.Current.Resources["ShellBackgroundBrush"];
            var expectedCanvas = SystemParameters.HighContrast ? SystemColors.WindowColor : (Color)ColorConverter.ConvertFromString(ThemeManager.Palette.Window);
            if (!ReferenceEquals(Background, expectedShell) ||
                Application.Current.Resources["WindowBrush"] is not SolidColorBrush canvas || canvas.Color != expectedCanvas ||
                (ThemeCatalog.Find(theme.Name)?.Background is not null && !SystemParameters.HighContrast && expectedShell is not DrawingBrush))
                throw new InvalidOperationException("Window theme not applied: " + theme.Name + "/" + mode);
            if ((PageTitle.Foreground as SolidColorBrush)?.Color != ((SolidColorBrush)Application.Current.Resources["TextBrush"]).Color)
                throw new InvalidOperationException("Heading text is not themed.");
            foreach (var look in Enum.GetValues<TrayLook>()) { using var trayIcon = TrayIconFactory.Create(look); if (trayIcon.Width <= 0) throw new InvalidOperationException("Tray icon failed: " + look); }
        }
        app.Settings.AccentName = "Midnight Purple"; app.Settings.ThemeMode = "Dark"; ThemeManager.Apply(app.Settings);
        // Local-engine/model tools render without contacting an engine or loading weights, and nothing in them is cut off.
        var dialogProblems = new List<string>();
        void Fits(Window w) => dialogProblems.AddRange(ClippedControls(w).Select(p => $"{w.Title}: {p}"));
        foreach (var mode in new[] { "Dark", "Light" })
        {
            app.Settings.ThemeMode = mode; ThemeManager.Apply(app.Settings);
            var localSetup = new LocalSetupWindow(app) { Owner = this }; localSetup.Show();
            var tabs = ((Grid)localSetup.Content).Children.OfType<TabControl>().Single();
            if (tabs.Items.Count != 3) throw new InvalidOperationException("Guided engine tabs missing.");
            for (int i = 0; i < tabs.Items.Count; i++) { tabs.SelectedIndex = i; await Task.Delay(30); Fits(localSetup); SaveUiSnapshot($"local-setup-{mode}-{i}.png", (FrameworkElement)localSetup.Content); }
            localSetup.Close();
            var dashboard = new EngineDashboardWindow(app) { Owner = this }; dashboard.Show(); await Task.Delay(50);
            Fits(dashboard); SaveUiSnapshot($"engine-dashboard-{mode}.png", (FrameworkElement)dashboard.Content); dashboard.Close();
            var advisor = new ModelAdvisorWindow(app) { Owner = this }; advisor.Show(); await Task.Delay(250);
            Fits(advisor); SaveUiSnapshot($"model-advisor-{mode}.png", (FrameworkElement)advisor.Content); advisor.Close();
            var preview = new ContextPreviewWindow(PrepareOutgoingContext("UI fixture draft", [])) { Owner = this }; preview.Show(); await Task.Delay(40);
            Fits(preview); SaveUiSnapshot($"context-preview-{mode}.png", (FrameworkElement)preview.Content); preview.Close();
            foreach (var storage in new[] { true, false })
            {
                var tools = new ModelToolsWindow(app, storage) { Owner = this }; tools.Show(); await Task.Delay(30);
                Fits(tools); SaveUiSnapshot($"model-tools-{mode}-{storage}.png", (FrameworkElement)tools.Content); tools.Close();
            }
            var presets = new PresetsWindow(this, app); presets.Show(); await Task.Delay(30); Fits(presets); presets.Close();
            var rename = new TextPromptWindow(this, "Rename chat", "Name", "A chat", "Rename"); rename.Show(); await Task.Delay(30); Fits(rename); SaveUiSnapshot($"rename-{mode}.png", (FrameworkElement)rename.Content); rename.Close();
        }
        if (dialogProblems.Count > 0) throw new InvalidOperationException("Dialog controls are cut off: " + string.Join("; ", dialogProblems.Distinct().Take(8)));
        app.Settings.ThemeMode = "Dark"; ThemeManager.Apply(app.Settings);
        await NavigateAsync("Settings");
        await SaveSettingsAsync();
        var stored = app.Store.Load();
        if (stored.MinimizeToTray != app.Settings.MinimizeToTray || stored.CloseToTray != app.Settings.CloseToTray) throw new InvalidOperationException("Settings persistence failed.");
        if (TrayIconFactory.LookFor("Stopped", false, "Stopped") != TrayLook.Stopped || TrayIconFactory.LookFor("Ready", false, "Idle") != TrayLook.Idle ||
            TrayIconFactory.LookFor("Ready", false, "Generating") != TrayLook.Busy || TrayIconFactory.LookFor("Ready", false, "Processing prompt") != TrayLook.Busy ||
            TrayIconFactory.LookFor("Starting", false, "Starting") != TrayLook.Busy || TrayIconFactory.LookFor("Stopped", true, "Stopped") != TrayLook.Busy ||
            TrayIconFactory.LookFor("Failed", false, "Failed") != TrayLook.Failed) throw new InvalidOperationException("Tray idle/busy mapping failed.");
        TaskbarSwitch.IsChecked = false; await SaveSettingsAsync();
        if (ShowInTaskbar || app.Store.Load().ShowInTaskbar) throw new InvalidOperationException("Hiding the taskbar button failed to apply or persist.");
        var savedMinimize = app.Settings.MinimizeToTray; app.Settings.MinimizeToTray = false;
        Reveal(); WindowState = WindowState.Minimized; await Task.Delay(20);
        if (IsVisible) throw new InvalidOperationException("Minimizing without a taskbar button must hide to the tray.");
        app.Settings.MinimizeToTray = savedMinimize; Reveal();
        TaskbarSwitch.IsChecked = true; await SaveSettingsAsync();
        if (!ShowInTaskbar || !app.Store.Load().ShowInTaskbar) throw new InvalidOperationException("Restoring the taskbar button failed.");
        // Navigation marks exactly the current page.
        await NavigateAsync("Updates");
        if ((string?)UpdatesNav.Tag != "Selected" || ChatNav.Tag is not null) throw new InvalidOperationException("Navigation selection is wrong.");
        var savedChannel = app.Settings.IncludePreviewReleases;
        PreviewUpdatesSwitch.IsChecked = !savedChannel;
        if (app.Settings.IncludePreviewReleases != savedChannel || !UpdatePreferencesDirty)
            throw new InvalidOperationException("Update preferences changed without saving.");
        await NavigateAsync("Settings");
        if (SettingsDirty || app.Settings.IncludePreviewReleases != savedChannel)
            throw new InvalidOperationException("Update edits leaked into general settings.");
        await NavigateAsync("Help");
        PreviewDiagnosticsClick(this, new RoutedEventArgs());
        if ((string?)HelpNav.Tag != "Selected" || DiagnosticsPreviewPanel.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(DiagnosticsPreview.Text))
            throw new InvalidOperationException("Offline diagnostics preview was not shown.");
        await NavigateAsync("Updates");
        if (DiagnosticsPreview.Text.Length != 0 || DiagnosticsPreviewPanel.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Diagnostics preview was retained after leaving Help.");
        Height = 640; await Task.Delay(50); SaveUiSnapshot("full-window.png");
        // Live appearance preview: applies at once, is dropped when leaving unsaved, and kept when saved.
        await NavigateAsync("Appearance");
        var savedAccent = app.Settings.AccentName; var savedFile = File.ReadAllText(app.Store.SettingsPath);
        ThemePicker.SelectedItem = "Forest Mist"; FontPicker.SelectedItem = "Poppins"; await Task.Delay(30);
        if (ThemeManager.Accent != ThemeCatalog.Accent("Forest Mist", "") || File.ReadAllText(app.Store.SettingsPath) != savedFile) throw new InvalidOperationException("Appearance preview did not apply live, or saved early.");
        await NavigateAsync("Settings");
        if (ThemeManager.Accent != ThemeCatalog.Accent(savedAccent, app.Settings.CustomAccent) || (string)ThemePicker.SelectedItem != savedAccent) throw new InvalidOperationException("Leaving Appearance did not discard the preview.");
        await NavigateAsync("Appearance"); ThemePicker.SelectedItem = "Forest Mist"; ApplyAppearanceClick(this, new RoutedEventArgs()); await Task.Delay(30);
        if (app.Store.Load().AccentName != "Forest Mist") throw new InvalidOperationException("Save appearance did not persist.");
        ThemePicker.SelectedItem = savedAccent; FontPicker.SelectedItem = "Barlow"; ApplyAppearanceClick(this, new RoutedEventArgs()); await Task.Delay(30);
        // No model installed: the chat area explains it and offers ways to get one.
        var keptProfiles = app.Settings.Profiles.ToList(); var keptRuntime = app.Settings.TextRuntime;
        app.Settings.Profiles.Clear(); app.Settings.TextRuntime = ""; UpdateModelPrompt();
        if (NoModelActions.Visibility != Visibility.Visible || !PlaceholderTitle.Text.Contains("model")) throw new InvalidOperationException("Missing-model prompt not shown.");
        app.Settings.Profiles.AddRange(keptProfiles); app.Settings.TextRuntime = keptRuntime; UpdateModelPrompt();
        // Quick chat bar with no model running: placeholder lines up with the caret; a model picker sits next to Start model.
        if (app.Settings.Profiles.Count == 0) app.Settings.Profiles.Add(new ModelProfile { Name = "UI fixture model" });
        app.OpenChatBar(); var quick = app.ChatBar!; await Task.Delay(150);
        var (gapX, gapY) = quick.HintOffsetForTest();
        if (gapX > 1 || gapY > 2) throw new InvalidOperationException($"Chat bar placeholder is offset from the caret by {gapX:0.#},{gapY:0.#} px.");
        if (!quick.ModelPickerShownForTest) throw new InvalidOperationException("Chat bar model picker is not shown while no model runs.");
        // The bar never probes the clipboard to decide whether to show the controls.
        var clipShown = quick.ClipActionsShownForTest;
        quick.SetInputForTest("typing"); var clipHiddenWhileTyping = !quick.ClipActionsShownForTest; quick.SetInputForTest("");
        if (!clipShown || !clipHiddenWhileTyping) throw new InvalidOperationException("The chat bar's local clipboard actions did not show and hide as expected.");
        SaveUiSnapshot("chat-bar-idle.png", (FrameworkElement)quick.Content);
        var previousModel = app.Settings.ChatModelKey;
        foreach (var nonOwned in new[] { CloudCatalog.Claude[0].Id, "server:fixture" })
        {
            app.Settings.ChatModelKey = nonOwned;
            quick.SetInputForTest("fixture"); quick.SetInputForTest("");
            if (quick.ClipActionsShownForTest) throw new InvalidOperationException("Clipboard actions appeared on a non-owned backend.");
            await quick.AskAboutClipboardAsync("explain");
        }
        app.Settings.ChatModelKey = previousModel;
        quick.Hide();
        // Copy to USB/folder: the dialog copies the app into a portable folder with its settings.
        var usb = Path.Combine(Path.GetTempPath(), "rl-usb-test-" + Guid.NewGuid().ToString("N"), "RustyLlama");
        var copier = new CopyWindow(app, CopyMode.CopyToFolder) { Owner = this }; copier.Show(); await Task.Delay(100);
        if (Environment.GetEnvironmentVariable("RUSTYLLAMA_UI_SNAPSHOTS") is { Length: > 0 } snapDir && Directory.Exists(snapDir)) SaveUiSnapshot("copy-window.png", (FrameworkElement)copier.Content);
        await copier.CopyAppOnlyForTestAsync(usb); copier.Close();
        if (!File.Exists(Path.Combine(usb, "RustyLlama.exe")) || !PortableLayout.IsPortable(usb) || !File.Exists(Path.Combine(usb, "Data", "settings.json")) || Directory.Exists(Path.Combine(usb, "Models")) && Directory.EnumerateFiles(Path.Combine(usb, "Models")).Any())
            throw new InvalidOperationException("Copy to folder did not produce a portable copy: " + copier.StatusText);
        if (CopyKindName() != "unknown" && CopyKindName() != (app.Store.PortableRoot is null ? "unzipped" : "portable") || CopyModeText.Text.Length == 0 || CopyKindName() == "unknown" && !CopyModeText.Text.Contains("unavailable")) throw new InvalidOperationException("Copy mode description is wrong: " + CopyKindName());
        Directory.Delete(Path.GetDirectoryName(usb)!, true);
        // Setup wizard: cancelling saves nothing and undoes the theme preview; Finish saves the choices.
        var before = File.ReadAllText(app.Store.SettingsPath); var accentBefore = ThemeManager.Accent;
        var snapshots = Environment.GetEnvironmentVariable("RUSTYLLAMA_UI_SNAPSHOTS");
        var cancelled = await RunSetupWizardAsync(w =>
        {
            w.GoNext(); w.ChooseForTest("Ocean Slate", "discord", false);
            if (ThemeManager.Accent == accentBefore) throw new InvalidOperationException("Wizard theme preview did not apply.");
            while (w.StepKey != "Finish") { if (snapshots is { Length: > 0 } && Directory.Exists(snapshots)) w.SaveSnapshot(Path.Combine(snapshots, "wizard-" + w.StepKey + ".png")); w.GoNext(); }
            if (snapshots is { Length: > 0 } && Directory.Exists(snapshots)) w.SaveSnapshot(Path.Combine(snapshots, "wizard-Finish.png"));
            w.Close();
        });
        if (cancelled != SetupOutcome.Cancelled || File.ReadAllText(app.Store.SettingsPath) != before || ThemeManager.Accent != accentBefore) throw new InvalidOperationException("Cancelling the setup wizard changed settings or kept the preview.");
        var finished = await RunSetupWizardAsync(w => { w.GoNext(); w.ChooseForTest("Ocean Slate", "discord", false); while (w.StepKey != "Finish") w.GoNext(); w.GoNext(); });
        var saved = app.Store.Load();
        if (finished != SetupOutcome.Finished || saved.SetupWizard != "Done" || saved.ChatStyle != "discord" || saved.ShowInTaskbar || saved.AccentName != "Ocean Slate" || ShowInTaskbar)
            throw new InvalidOperationException("Finishing the setup wizard did not apply its choices.");
        app.Settings.ShowInTaskbar = true; app.Settings.ChatStyle = "bubbles"; app.Settings.AccentName = "Midnight Purple"; app.Save(); LoadWindowPreferences(); ThemeManager.Apply(app.Settings);
        Reveal(); WindowState = WindowState.Normal; Width = 1000; Height = 700; await Task.Delay(50);
        var fullWidth = ActualWidth;
        SetSidebar(true); await Task.Delay(400);
        if (NavPane.Visibility == Visibility.Visible || SidebarBar.Visibility != Visibility.Visible || ActualWidth > 520 || !Topmost || !app.Store.Load().SidebarEnabled)
            throw new InvalidOperationException($"Entering sidebar mode failed (width {ActualWidth}, topmost {Topmost}). {SidebarStatus.Text}");
        if (SystemParameters.WorkArea.Height - ActualHeight > 40) throw new InvalidOperationException("Sidebar is not full height: " + ActualHeight);
        SaveUiSnapshot("sidebar-chat.png");
        if (app.TrayMenu is { } menu)
        {
            var gamingItem = menu.Items.OfType<MenuItem>().First(i => (string)i.Header == "Gaming mode");
            var sidebarItem = menu.Items.OfType<MenuItem>().First(i => (string)i.Header == "Sidebar mode");
            gamingItem.IsCheckable = sidebarItem.IsCheckable = true; sidebarItem.IsChecked = true;
            menu.IsOpen = true; await Task.Delay(150); menu.UpdateLayout();
            // Every item's text must start at the same x position, checked or not.
            var lefts = menu.Items.OfType<MenuItem>().Select(i => Math.Round(((ContentPresenter)FindPresenter(i)!).TranslatePoint(new Point(0, 0), menu).X)).Distinct().ToList();
            SaveUiSnapshot("tray-menu.png", menu); menu.IsOpen = false;
            if (lefts.Count != 1) throw new InvalidOperationException("Tray menu items are not aligned: " + string.Join(", ", lefts));
            static DependencyObject? FindPresenter(DependencyObject parent)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                { var child = VisualTreeHelper.GetChild(parent, i); if (child is ContentPresenter) return child; if (FindPresenter(child) is { } found) return found; }
                return null;
            }
        }
        SidebarPagePicker.SelectedIndex = Array.FindIndex(SidebarPages, p => p.Key == "Settings"); await Task.Delay(20);
        if (currentPage != "Settings") throw new InvalidOperationException("Sidebar page picker did not navigate.");
        // Every page must fit the sidebar at its narrowest and default widths: no control cut off by its row, no text squeezed.
        var clipped = new List<string>(); var savedWidth = app.Settings.SidebarWidth;
        foreach (var width in new[] { SidebarOptions.Widths.Min(), savedWidth })
        {
            app.Settings.SidebarWidth = width; dock?.Configure(SidebarOptions.From(app.Settings)); await Task.Delay(300);
            foreach (var (key, label) in SidebarPages)
            {
                await NavigateAsync(key); await Task.Delay(30);
                clipped.AddRange(ClippedControls().Select(problem => $"{label} at {ActualWidth:0}px: {problem}"));
                if (key == "Settings" && width == savedWidth) SaveUiSnapshot("sidebar-settings.png");
                if (key is "Projects" or "Downloads" or "Images" && width != savedWidth) SaveUiSnapshot($"sidebar-{key.ToLowerInvariant()}-narrow.png");
            }
        }
        app.Settings.SidebarWidth = savedWidth; dock?.Configure(SidebarOptions.From(app.Settings)); await Task.Delay(300);
        if (clipped.Count > 0) throw new InvalidOperationException("Controls don't fit the sidebar: " + string.Join("; ", clipped.Take(12)));
        await NavigateAsync("Chat");
        if (SidebarPagePicker.SelectedIndex != 0) throw new InvalidOperationException("Sidebar page picker did not follow navigation.");
        SetSidebar(false); await Task.Delay(400);
        if (NavPane.Visibility != Visibility.Visible || Math.Abs(ActualWidth - fullWidth) > 2 || app.Store.Load().SidebarEnabled)
            throw new InvalidOperationException($"Leaving sidebar mode did not restore the window ({ActualWidth} vs {fullWidth}).");
        Reveal(); ToggleFromTray(); if (IsVisible || TrayWindowAction != "Open RustyLlama") throw new InvalidOperationException("Tray click did not hide the window or update the tray action.");
        ToggleFromTray(); if (!IsVisible || TrayWindowAction != "Hide RustyLlama") throw new InvalidOperationException("Tray click did not show the window or update the tray action.");
        await NavigateAsync("Chat");
        var trayGuardFixture = new Window { Owner = this, ShowInTaskbar = false, Width = 240, Height = 100 };
        try
        {
            trayGuardFixture.Show();
            ToggleFromTray();
            await OpenSettingsFromTrayAsync();
            if (!IsVisible || !trayGuardFixture.IsVisible || currentPage != "Chat" || !TrayCommandsBlocked || TrayWindowAction != "Finish open dialog first")
                throw new InvalidOperationException("Tray commands hid or navigated behind an open dialog.");
        }
        finally { trayGuardFixture.Close(); }
        if (TrayCommandsBlocked) throw new InvalidOperationException("Tray commands stayed blocked after the dialog closed.");
        await OpenSettingsFromTrayAsync();
        if (currentPage != "Settings") throw new InvalidOperationException("The tray Settings command did not open Settings.");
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
#endif
}
