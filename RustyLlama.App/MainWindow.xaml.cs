using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
namespace RustyLlama;

public partial class MainWindow : Window
{
    private readonly App app;
    private readonly DispatcherTimer logTimer;
    private WebView2? web;
    private string currentPage = "Chat";
    private bool initializing = true;
    private readonly List<ChatMessage> history = [];
    private CancellationTokenSource? generation;
    private bool chatBusy;
    private int chatSession;
    private string draftText = "", partialResponse = "";
    internal bool AllowClose;
    private bool closeExitPending;
    private ModelProfile? Selected => ModelPicker.SelectedItem as ModelProfile;
    public MainWindow(App app)
    {
        this.app = app;
        InitializeComponent();
        RefreshTaskPresets();
        ModelPicker.ItemsSource = app.Settings.Profiles;
        ModelPicker.SelectedItem = app.Settings.Profiles.FirstOrDefault(p => p.Id == app.Settings.SelectedId) ?? app.Settings.Profiles.FirstOrDefault();
        RuntimePicker.ItemsSource = new[] { "llama.cpp", "llamafile" };
        AccelerationPicker.ItemsSource = new[] { "Vulkan", "Auto", "CPU" };
        InitializeAdvancedEditor();
        ModePicker.ItemsSource = ThemeCatalog.Modes;
        ThemePicker.ItemsSource = ThemeCatalog.Presets.Select(p => p.Name).Append("Custom").ToArray();
        FontPicker.ItemsSource = FontCatalog.Names;
        ModePicker.SelectedItem = app.Settings.ThemeMode;
        ThemePicker.SelectedItem = app.Settings.AccentName;
        FontPicker.SelectedItem = FontCatalog.Normalize(app.Settings.UiFont);
        ChatStylePicker.ItemsSource = ChatStyles.Select(s => s.Label).ToArray(); ChatStylePicker.SelectedIndex = Math.Max(0, Array.FindIndex(ChatStyles, s => s.Key == app.Settings.ChatStyle));
        ChatDensityPicker.ItemsSource = new[] { "Comfortable", "Compact" }; ChatDensityPicker.SelectedIndex = app.Settings.ChatDensity == "compact" ? 1 : 0;
        ChatTimestampsSwitch.IsChecked = app.Settings.ChatTimestamps; ChatAvatarsSwitch.IsChecked = app.Settings.ChatAvatars;
        CustomAccent.Text = app.Settings.CustomAccent;
        LoadStartupSwitch();
        LoadEditor();
        LoadWindowPreferences();
        UpdateStatus.Text = "Current version: " + UpdateService.Current; VersionLabel.Text = "RustyLlama · v" + UpdateService.Current; RefreshRollbackState(); LoadUpdatePreferences(); RefreshUpdateDetails();
        LoadOverlaySettings(); LoadCopySettings(); LoadCloudSettings();
        InitializeAppearancePreview();
        initializing = false;
        app.Server.Changed += ServerChanged;
        app.Server.ManagedJobsChanged += () => Dispatcher.BeginInvoke((Action)UpdateManagedJobControls);
        app.Server.TelemetryChanged += TokensChanged;
        app.Server.Performance.Changed += PerformanceChanged;
        SourceInitialized += (_, _) => { ThemeManager.TitleBar(this); InitializeSidebar(); };
        Closing += ClosingWindow;
        Loaded += (_, _) => Accessibility.NameUnlabelledControls(this);
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized && (app.Settings.MinimizeToTray || !app.Settings.ShowInTaskbar)) HideToTray(); };
        logTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        IsVisibleChanged += (_, _) => UpdateLogTimer();
        logTimer.Tick += (_, _) => { if (currentPage == "Logs") RefreshLogs(); };
        SystemEvents.UserPreferenceChanged += WindowsPreferenceChanged;
        StartIdleWatch();
        UpdateState();
        _ = NavigateAsync("Chat");
    }
    private void WindowsPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) =>
        Dispatcher.BeginInvoke(async () => await ApplyAppearanceAsync(appearancePreview ? AppearanceFromControls() : null));
    internal void Reveal()
    {
        Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (currentPage == "Chat" && ChatAvailable) _ = EnsureChatAsync();
    }
    private void ClosingWindow(object? sender, CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true; SaveWindowSize();
            if (app.Settings.CloseToTray) HideToTray();
            else if (!closeExitPending)
            {
                // The stopped-model exit can complete synchronously. Do not call Window.Close()
                // again inside WPF's current Closing event; first let it finish cancelling.
                closeExitPending = true;
                _ = Dispatcher.BeginInvoke(async () =>
                {
                    try { await app.ExitAsync(); }
                    finally { closeExitPending = false; }
                });
            }
        }
        else { CloseChatWindow(); DisposeSidebar(); SystemEvents.UserPreferenceChanged -= WindowsPreferenceChanged; app.Server.Changed -= ServerChanged; app.Server.TelemetryChanged -= TokensChanged; app.Server.Performance.Changed -= PerformanceChanged; }
    }
    internal void ReleaseChat(bool cancelRequest = true)
    {
        if (cancelRequest) generation?.Cancel();
        var old = web; web = null;
        WebHost.Children.Clear(); old?.Dispose();
        ChatPlaceholder.Visibility = Visibility.Visible; ApplyChatLayout();
    }
    private void ServerChanged() => Dispatcher.BeginInvoke(() => { UpdateState(); if (!CloudSelected) RefreshChatModels(); if (ChatOnScreen && ChatAvailable) _ = EnsureChatAsync(); });
    private void UpdateManagedJobControls()
    {
        var jobs = app.Server.Jobs.Snapshot;
        if (app.Server.ManagedJobs && app.Server.ManagedIdleProfileId != idleUnloadedId) idleUnloadedId = app.Server.ManagedIdleProfileId;
        ManagedJobsStatus.Text = app.Server.ManagedRestartRequired ? "Managed jobs blocked. Restart after checking the runtime." : app.Server.ManagedJobs
            ? $"Managed: {(jobs.Paused ? "paused" : jobs.Active == "Byte" ? "text job" : jobs.Active ?? "idle")}, {jobs.Queued} queued. Direct API discovery disabled."
            : "Legacy direct: other apps may bypass the job queue.";
        GenerateImageButton.IsEnabled = !app.Server.ManagedRestartRequired && !jobs.Paused && !app.Server.GamingMode && !app.Server.IsBusy;
        StartButton.IsEnabled = !app.Server.ManagedRestartRequired && !jobs.Paused && jobs.Active is null && !app.Server.GamingMode && !app.Server.IsBusy && Selected is not null && !app.Server.IsReady;
        RestartButton.IsEnabled = !app.Server.ManagedRestartRequired && !jobs.Paused && jobs.Active is null && !app.Server.GamingMode && !app.Server.IsBusy && app.Server.IsReady;
        StopButton.IsEnabled = app.Server.ImageBusy || app.Server.State is "Ready" or "Starting";
        ModelPicker.IsEnabled = !app.Server.IsBusy && jobs.Active is null && !jobs.Paused;
        chatWindow?.UpdateStatus(StatusText.Text, StartButton.IsEnabled, StopButton.IsEnabled);
    }
    private void UpdateState()
    {
        UpdateTokens();
        UpdateManagedJobControls();
        GamingLabel.Text = app.Server.GamingMode ? "Gaming mode: On" : "Gaming mode: Off"; GamingButton.Tag = app.Server.GamingMode ? "Selected" : null;
        UpdateChatTargetBadge();
        DetailText.Text = app.Server.GamingMode ? "Model starts are paused for gaming. Turn Gaming mode off, then press Start when ready." :
            idleUnloadedId is not null && !app.Server.IsReady && !app.Server.IsBusy ? "Unloaded while idle to free graphics memory. Your next chat message starts it again." : app.Server.Detail;
        // A local model stopping cancels a local reply; cloud chats carry on.
        if (web is not null) { if ((!CloudSelected && !ExternalSelected && !app.Server.IsReady && !wakingLocal) || ExternalSelected && app.Server.GamingMode) generation?.Cancel(); _ = NotifyChatStateAsync(); }
        UpdateModelPrompt();
        FollowServerState();
        chatWindow?.UpdateStatus(StatusText.Text, StartButton.IsEnabled, StopButton.IsEnabled);
    }
    /// <summary>When no model (or no runtime) is installed, the chat area says so and offers the ways to get one.</summary>
    private void UpdateModelPrompt()
    {
        if (ExternalSelected)
        {
            NoModelActions.Visibility = Visibility.Collapsed;
            PlaceholderTitle.Text = ChatModelLabel;
            PlaceholderBody.Text = "Connects to your configured local engine when you send a message. Stop the managed model first to free memory.";
            return;
        }
        bool hasModel = app.Settings.Profiles.Any(p => File.Exists(p.Model));
        bool hasRuntime = File.Exists(app.Settings.TextRuntime) || app.Settings.Profiles.Any(p => File.Exists(p.Executable));
        NoModelActions.Visibility = hasModel && hasRuntime ? Visibility.Collapsed : Visibility.Visible;
        (PlaceholderTitle.Text, PlaceholderBody.Text) = (hasModel, hasRuntime) switch
        {
            (false, false) => ("Let's get you a model", "RustyLlama needs a runtime and a model to chat. Run setup installs both, or download a model from the verified catalog and add a runtime in Settings."),
            (false, true) => ("No model installed yet", "Download one from the verified catalog, or add a GGUF file you already have."),
            (true, false) => ("Almost there", "Your model needs a runtime to run. Run setup downloads and verifies one for your graphics card."),
            _ => ("Ready when you are.", "Start your selected model to open chat here.\nNo browser windows. No terminal windows."),
        };
        NoRuntimeButton.Style = hasRuntime ? (Style)FindResource(typeof(Button)) : (Style)FindResource("PrimaryButton");
    }
    private void TokensChanged() => Dispatcher.BeginInvoke(UpdateTokens);
    // The state is already shown above; speed and token counts only mean something while a model runs.
    private void UpdateTokens()
    {
        TokenText.Text = ExternalSelected ? ExternalTokens.Display : app.Server.IsReady ? app.Server.Tokens.Display : "";
        TokenText.Visibility = TokenText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private async Task NavigateAsync(string page)
    {
        if (currentPage == "Settings" && page != "Settings" && !await LeavingSettingsAsync()) return;
        if (currentPage == "Appearance" && page != "Appearance") await LeavingAppearanceAsync();
        if (currentPage == "Updates" && page != "Updates" && !LeavingUpdates()) { SyncSidebarPage(); return; }
        if (currentPage == "Help" && page != "Help") ClearDiagnosticsPreview();
        currentPage = page;
        ApplyChatLayout();
        if (!ChatDetached) ChatPage.Visibility = page == "Chat" ? Visibility.Visible : Visibility.Collapsed;
        ModelsPage.Visibility = page == "Models" ? Visibility.Visible : Visibility.Collapsed;
        AppearancePage.Visibility = page == "Appearance" ? Visibility.Visible : Visibility.Collapsed;
        LogsPage.Visibility = page == "Logs" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        DownloadsPage.Visibility = page == "Downloads" ? Visibility.Visible : Visibility.Collapsed;
        PerformancePage.Visibility = page == "Performance" ? Visibility.Visible : Visibility.Collapsed;
        ImagesPage.Visibility = page == "Images" ? Visibility.Visible : Visibility.Collapsed;
        ProjectsPage.Visibility = page == "Projects" ? Visibility.Visible : Visibility.Collapsed;
        MemoryPage.Visibility = page == "Memory" ? Visibility.Visible : Visibility.Collapsed;
        UpdatesPage.Visibility = page == "Updates" ? Visibility.Visible : Visibility.Collapsed;
        HelpPage.Visibility = page == "Help" ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = page switch { "Chat" => "Chat", "Images" => "Images", "Projects" => "Projects", "Memory" => "Memory", "Updates" => "Updates", "Help" => "Help & About", "Models" => "Your models", "Appearance" => "Appearance", "Settings" => "Settings", "Downloads" => "Add models", "Performance" => "Performance", _ => "Logs" };
        PageSubtitle.Text = page switch { "Chat" => "Your local model, or Claude and OpenAI models with your own API key.", "Projects" => "Shared instructions and reference files for related chats.", "Memory" => "Things every model should know about you.", "Images" => "Create images with your local GPU or CPU.", "Updates" => "Check for and install new versions from GitHub.", "Models" => "Keep your local models and runtimes in one place.", "Appearance" => "Preview the app and chat appearance before saving.", "Settings" => "Manage startup, model behavior and privacy.", "Help" => "Setup, privacy, troubleshooting and version details.", "Downloads" => "Download a verified local model, or connect Claude and OpenAI with your API key.", "Performance" => "Session measurements for your in-app requests.", _ => "See what your local runtime is doing." };
        foreach (var pair in new[] { (ChatNav, "Chat"), (ProjectsNav, "Projects"), (MemoryNav, "Memory"), (ModelsNav, "Models"), (AppearanceNav, "Appearance"), (LogsNav, "Logs"), (SettingsNav, "Settings"), (DownloadsNav, "Downloads"), (PerformanceNav, "Performance"), (ImagesNav, "Images"), (UpdatesNav, "Updates"), (HelpNav, "Help") })
            pair.Item1.Tag = pair.Item2 == page ? "Selected" : null;
        SyncSidebarPage();
        if (page == "Updates") RefreshUpdateDetails();
        if (page == "Help") RefreshHelp();
        if (page == "Models") LoadEditor();
        if (page == "Projects") LoadProjectsPage();
        if (page == "Memory") LoadMemoryPage();
        if (page == "Logs") RefreshLogs();
        if (page == "Performance") RefreshPerformance();
        if (page == "Settings") { LoadReplySettings(); MarkSettingsClean(); }
        if (page == "Chat" && ChatAvailable) await EnsureChatAsync();
        UpdateLogTimer();
    }
    private async void ChatClick(object sender, RoutedEventArgs e) => await NavigateAsync("Chat");
    private async void ModelsClick(object sender, RoutedEventArgs e) => await NavigateAsync("Models");
    private async void AppearanceClick(object sender, RoutedEventArgs e) => await NavigateAsync("Appearance");
    private async void LogsClick(object sender, RoutedEventArgs e) => await NavigateAsync("Logs");
    private async void ExitClick(object sender, RoutedEventArgs e) => await app.ExitAsync();
    private async void StartClick(object sender, RoutedEventArgs e) => await StartSelectedAsync();
    private async void RestartClick(object sender, RoutedEventArgs e) => await StartSelectedAsync();
    private async void StopClick(object sender, RoutedEventArgs e) => await StopModelAsync();
    internal async Task StartSelectedAsync()
    {
        if (app.IsUiTest || app.Server.GamingMode || localWorkflowOpen) return;
            if (Selected is null || app.Server.IsBusy) return;
        try
        {
            // Starting or switching the local model keeps the conversation (it is saved); only a local reply in progress stops.
            if (!CloudSelected && chatBusy) { generation?.Cancel(); }
            idleUnloadedId = null;
            await app.Server.StartAsync(Selected);
            UpdateState();
            if (ChatOnScreen) await EnsureChatAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (IsVisible) Dialogs.Problem(this, ex.Message, "Model startup"); else app.Server.Log(ex.Message); }
    }
    internal async Task StopModelAsync()
    {
        try { idleUnloadedId = null; generation?.Cancel(); await app.Server.StopAsync(); ReleaseChat(); }
        catch (Exception ex) { Dialogs.Problem(this, ex.Message, "Couldn't stop the model"); }
    }
    private void ModelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || Selected is null) return;
        app.Settings.SelectedId = Selected.Id; app.Save(); LoadEditor(); UpdateState(); RefreshChatModels();
        if (app.Server.IsReady && app.Server.ActiveProfile?.Id != Selected.Id)
            DetailText.Text = app.Server.ActiveProfile?.Name + " is still running. Press Restart to switch to the selected model.";
    }
    private void RefreshModels(string id)
    {
        initializing = true; ModelPicker.ItemsSource = null; ModelPicker.ItemsSource = app.Settings.Profiles;
        ModelPicker.SelectedItem = app.Settings.Profiles.FirstOrDefault(p => p.Id == id) ?? app.Settings.Profiles.FirstOrDefault();
        initializing = false;
        app.Settings.SelectedId = Selected?.Id ?? ""; app.Save(); LoadEditor(); UpdateState();
    }
    private void LoadEditor()
    {
        if (Selected is not { } p) return;
        ProfileName.Text = p.Name; ExePath.Text = p.Executable; ModelPath.Text = p.Model;
        RuntimePicker.SelectedItem = p.Runtime; AccelerationPicker.SelectedItem = p.Acceleration;
        DeviceName.Text = p.Device; ContextSize.Text = p.Context.ToString(); PortNumber.Text = p.Port.ToString(); OverlaySwitch.IsChecked = p.ExcludeOverlays;
        LoadAdvanced(p);
    }
    private void NewProfileClick(object sender, RoutedEventArgs e)
    {
        var p = new ModelProfile { Executable = app.Settings.TextRuntime }; app.Settings.Profiles.Add(p); RefreshModels(p.Id);
    }
    private void DeleteProfileClick(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } p) return;
        if (app.Server.ActiveProfile?.Id == p.Id) { Status.Problem(ProfileStatus, "Stop this model before deleting its profile."); return; }
        if (!Dialogs.Confirm(this, "Delete the profile \"" + p.Name + "\"? The model file stays on disk.", "Delete profile", destructive: true)) return;
        app.Settings.Profiles.Remove(p); RefreshModels("");
    }
    private void SaveProfileClick(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } selected) return;
        try
        {
            if (!int.TryParse(ContextSize.Text, out var context) || !int.TryParse(PortNumber.Text, out var port)) throw new ArgumentException("Context and port must be whole numbers.");
            var p = new ModelProfile { Id = selected.Id, Name = ProfileName.Text.Trim(), Executable = ExePath.Text.Trim(), Model = ModelPath.Text.Trim(), Runtime = RuntimePicker.SelectedItem as string ?? "", Acceleration = AccelerationPicker.SelectedItem as string ?? "", Device = DeviceName.Text.Trim(), Context = context, Port = port, ExcludeOverlays = OverlaySwitch.IsChecked == true };
            ReadAdvanced(p);
            p.Validate();
            app.Settings.Profiles[app.Settings.Profiles.IndexOf(selected)] = p; RefreshModels(p.Id);
            ProfileStatus.Text = "Profile saved. Changes apply the next time you start this model.";
        } catch (Exception ex) { Status.Problem(ProfileStatus, ex.Message); }
    }
    private void BrowseExeClick(object sender, RoutedEventArgs e) { var d = new OpenFileDialog { Filter = "Model runtime (*.exe)|*.exe", CheckFileExists = true }; if (d.ShowDialog(this) == true) ExePath.Text = d.FileName; }
    private void BrowseModelClick(object sender, RoutedEventArgs e) { var d = new OpenFileDialog { Filter = "GGUF model (*.gguf)|*.gguf", CheckFileExists = true }; if (d.ShowDialog(this) == true) ModelPath.Text = d.FileName; }
    private void RefreshLogs() { var text = app.Server.LogText; if (LogsText.Text != text) { LogsText.Text = text; LogsText.ScrollToEnd(); } }

    private async Task EnsureChatAsync()
    {
        if (web is not null || !ChatAvailable || !ChatHostVisible) return;
        var view = new WebView2(); web = view; WebHost.Children.Add(view);
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(app.Store.LocalFolder, "WebView2"));
            await view.EnsureCoreWebView2Async(env);
            if (!ReferenceEquals(web, view)) return;
            var core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.SetVirtualHostNameToFolderMapping("rustyllama.local", Path.Combine(AppContext.BaseDirectory, "Chat"), CoreWebView2HostResourceAccessKind.DenyCors);
            core.NavigationStarting += (_, e) => { if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "rustyllama.local") e.Cancel = true; };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => {
                if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) || uri.Host != "rustyllama.local")
                    e.Response = env.CreateWebResourceResponse(new MemoryStream(), 403, "Blocked", "Content-Type: text/plain");
            };
            core.WebMessageReceived += ChatMessageReceived;
            core.NavigationCompleted += async (_, e) => {
                if (!ReferenceEquals(web, view)) return;
                if (!e.IsSuccess) { ChatError.Text = "Chat could not load: " + e.WebErrorStatus; return; }
                ChatPlaceholder.Visibility = Visibility.Collapsed; ApplyChatLayout();
                await SendThemeAsync(); await SendChatViewAsync(); await RestoreChatAsync(); await NotifyChatStateAsync();
            };
            view.Source = new Uri("https://rustyllama.local/index.html");
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(web, view)) { ReleaseChat(); ChatError.Text = "Embedded chat requires Microsoft Edge WebView2 Runtime. " + ex.Message; }
        }
    }
    private Task SendThemeAsync(Preferences? look = null)
    {
        var p = ThemeManager.Palette;
        string Brush(string name) { var c = ((SolidColorBrush)Application.Current.Resources[name]).Color; return $"#{c.R:X2}{c.G:X2}{c.B:X2}"; }
        return ScriptAsync("applyTheme", new { window = Brush("WindowBrush"), surface = Brush("SurfaceBrush"), raised = Brush("RaisedBrush"), text = Brush("TextBrush"), muted = Brush("MutedBrush"), border = Brush("SubtleBorderBrush"), accent = Brush("AccentBrush"), accentText = Brush("AccentTextBrush"), onAccent = Brush("OnAccentBrush"), dark = ThemeManager.Dark, font = FontCatalog.CssFamily((look ?? app.Settings).UiFont) });
    }
    private object RenderMessage(ChatMessage m, int index)
    {
            var meta = Meta(m);
            string? usage = meta.Usage is { } u ? $"{u.InputTokens + u.OutputTokens:N0} tokens" + (u.Cost is { } c ? $" · ${c:0.0000}" : "") + (u.WebSearches > 0 ? $" · {u.WebSearches} web search{(u.WebSearches == 1 ? "" : "es")}" : "") : null;
            return new { index, role = m.Role, content = m.Content, time = meta.Time.ToString("o"), model = meta.Model, usage, truncated = meta.Truncated,
                files = meta.FileChips.Select(f => new { name = f.Name, kind = f.Kind }).ToArray() };
    }
    private async Task<bool> AppendChatTurnAsync(int index)
    {
        if (index < 0 || index >= history.Count || web?.CoreWebView2 is not { } core) return false;
        try
        {
            var json = JsonSerializer.Serialize(RenderMessage(history[index], index));
            return await core.ExecuteScriptAsync("appendSavedMessage(" + json + ");") == "true";
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException) { return false; }
    }
    private async Task RestoreChatAsync()
    {
        await ScriptAsync("restoreMessages", history.Select(RenderMessage).ToArray());
        await ScriptAsync("setEditing", editIndex ?? -1);
        if (partialResponse.Length > 0) await ScriptAsync("updateAssistant", partialResponse);
        await ScriptAsync("setDraft", draftText);
        await ScriptAsync("setBusy", chatBusy);
    }
    private Task NotifyChatStateAsync() => ScriptAsync("setReady", ChatAvailable);
    private async Task ScriptAsync(string function, object value)
    {
        try { if (web?.CoreWebView2 is { } core) await core.ExecuteScriptAsync(function + "(" + JsonSerializer.Serialize(value) + ");"); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException) { }
    }
#if UI_TESTS
    internal async Task RunSmokeTestAsync()
    {
        async Task WaitForAsync(Func<Task<bool>> condition, string name, int seconds = 60)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < deadline)
            {
                if (await condition()) return;
                await Task.Delay(200);
            }
            throw new InvalidOperationException("Smoke test timed out: " + name + ". " + ChatError.Text);
        }
        if (Selected is null) throw new InvalidOperationException("No model profile.");
        await app.Server.StartAsync(Selected);
        await EnsureChatAsync();
        await WaitForAsync(async () => web?.CoreWebView2 is { } c && await c.ExecuteScriptAsync("typeof applyTheme") == "\"function\"", "embedded chat initialization");
        await NotifyChatStateAsync();
        await web!.CoreWebView2.ExecuteScriptAsync("document.getElementById('prompt').value='Reply with one short sentence confirming RustyLlama is ready.';document.getElementById('send').click();");
        await WaitForAsync(() => Task.FromResult(history.LastOrDefault()?.Role == "assistant" && !chatBusy), "WebView2 to local model round trip", 90);
        var rendered = await web.CoreWebView2.ExecuteScriptAsync("document.querySelector('.assistant .bubble').textContent");
        if (string.IsNullOrEmpty(JsonSerializer.Deserialize<string>(rendered))) throw new InvalidOperationException("Assistant response was not rendered.");
        app.Settings.AccentName = "Graphite"; app.Settings.UiFont = "Outfit";
        ThemeManager.Apply(app.Settings); await SendThemeAsync();
        var font = await web.CoreWebView2.ExecuteScriptAsync("getComputedStyle(document.body).fontFamily");
        if (!font.Contains("Outfit")) throw new InvalidOperationException("Embedded font update failed.");
        Hide(); ReleaseChat();
        if (!app.Server.IsReady) throw new InvalidOperationException("Hiding chat stopped the model.");
        Reveal(); await EnsureChatAsync();
        await WaitForAsync(async () => web?.CoreWebView2 is { } c && await c.ExecuteScriptAsync("document.querySelectorAll('.assistant .bubble').length") == "1", "chat restore after reopening");
        await app.Server.StopAsync();
        if (app.Server.State != "Stopped") throw new InvalidOperationException("Model did not stop.");
    }
#endif
}
