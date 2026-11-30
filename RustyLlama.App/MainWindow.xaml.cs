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
    internal bool AllowClose;
    private ModelProfile? Selected => ModelPicker.SelectedItem as ModelProfile;
    public MainWindow(App app)
    {
        this.app = app;
        InitializeComponent();
        ModelPicker.ItemsSource = app.Settings.Profiles;
        ModelPicker.SelectedItem = app.Settings.Profiles.FirstOrDefault(p => p.Id == app.Settings.SelectedId) ?? app.Settings.Profiles.FirstOrDefault();
        RuntimePicker.ItemsSource = new[] { "llama.cpp", "llamafile" };
        AccelerationPicker.ItemsSource = new[] { "Vulkan", "Auto", "CPU" };
        ModePicker.ItemsSource = ThemeCatalog.Modes;
        ThemePicker.ItemsSource = ThemeCatalog.Presets.Select(p => p.Name).Append("Custom").ToArray();
        FontPicker.ItemsSource = FontCatalog.Names;
        ModePicker.SelectedItem = app.Settings.ThemeMode;
        ThemePicker.SelectedItem = app.Settings.AccentName;
        FontPicker.SelectedItem = FontCatalog.Normalize(app.Settings.UiFont);
        CustomAccent.Text = app.Settings.CustomAccent;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            StartupSwitch.IsChecked = key?.GetValue("RustyLlama") is string;
        }
        catch (System.Security.SecurityException) { StartupSwitch.IsChecked = false; }
        catch (UnauthorizedAccessException) { StartupSwitch.IsChecked = false; }
        LoadEditor();
        LoadWindowPreferences();
        initializing = false;
        app.Server.Changed += ServerChanged;
        app.Server.TelemetryChanged += TokensChanged;
        SourceInitialized += (_, _) => ThemeManager.TitleBar(this);
        Closing += ClosingWindow;
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized && app.Settings.MinimizeToTray) HideToTray(); };
        logTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        IsVisibleChanged += (_, _) => UpdateLogTimer();
        logTimer.Tick += (_, _) => { if (currentPage == "Logs") RefreshLogs(); };
        SystemEvents.UserPreferenceChanged += WindowsPreferenceChanged;
        UpdateState();
        _ = NavigateAsync("Chat");
    }
    private void WindowsPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) => Dispatcher.BeginInvoke(async () => { ThemeManager.Apply(app.Settings); await SendThemeAsync(); });
    internal void Reveal()
    {
        Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (currentPage == "Chat" && app.Server.IsReady) _ = EnsureChatAsync();
    }
    private void ClosingWindow(object? sender, CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true; SaveWindowSize();
            if (app.Settings.CloseToTray) HideToTray();
            else _ = app.ExitAsync();
        }
        else { SystemEvents.UserPreferenceChanged -= WindowsPreferenceChanged; app.Server.Changed -= ServerChanged; app.Server.TelemetryChanged -= TokensChanged; }
    }
    internal void ReleaseChat()
    {
        generation?.Cancel();
        var old = web; web = null;
        WebHost.Children.Clear(); old?.Dispose();
        ChatPlaceholder.Visibility = Visibility.Visible;
    }
    private void ServerChanged() => Dispatcher.BeginInvoke(() => { UpdateState(); if (IsVisible && currentPage == "Chat" && app.Server.IsReady) _ = EnsureChatAsync(); });
    private void UpdateState()
    {
        UpdateTokens();
        StatusText.Text = app.Server.State + " · " + app.Server.Compute;
        DetailText.Text = app.Server.Detail;
        StartButton.IsEnabled = !app.Server.IsBusy && Selected is not null && !app.Server.IsReady;
        RestartButton.IsEnabled = !app.Server.IsBusy && app.Server.IsReady;
        StopButton.IsEnabled = app.Server.State is "Ready" or "Starting";
        ModelPicker.IsEnabled = !app.Server.IsBusy;
        if (!app.Server.IsReady && web is not null) { generation?.Cancel(); _ = NotifyChatStateAsync(); }
    }
    private void TokensChanged() => Dispatcher.BeginInvoke(UpdateTokens);
    private void UpdateTokens() => TokenText.Text = app.Server.IsReady ? app.Server.Tokens.Display : app.Server.State;
    private async Task NavigateAsync(string page)
    {
        currentPage = page;
        ChatPage.Visibility = page == "Chat" ? Visibility.Visible : Visibility.Collapsed;
        ModelsPage.Visibility = page == "Models" ? Visibility.Visible : Visibility.Collapsed;
        AppearancePage.Visibility = page == "Appearance" ? Visibility.Visible : Visibility.Collapsed;
        LogsPage.Visibility = page == "Logs" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        DownloadsPage.Visibility = page == "Downloads" ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = page switch { "Chat" => "Local chat", "Models" => "Your models", "Appearance" => "Make it yours", "Settings" => "App settings", "Downloads" => "Get models", _ => "Server logs" };
        PageSubtitle.Text = page switch { "Chat" => "A dedicated space for your local coding assistant.", "Models" => "Keep your local models and runtimes in one place.", "Appearance" => "A familiar look, shared with Rusty's PC Toolkit.", "Settings" => "Choose how RustyLlama runs in the background.", "Downloads" => "Verified downloads from the official publisher.", _ => "See what your local runtime is doing." };
        foreach (var pair in new[] { (ChatNav, "Chat"), (ModelsNav, "Models"), (AppearanceNav, "Appearance"), (LogsNav, "Logs"), (SettingsNav, "Settings"), (DownloadsNav, "Downloads") })
            pair.Item1.SetResourceReference(Control.BackgroundProperty, pair.Item2 == page ? "SelectionBrush" : "SurfaceBrush");
        if (page == "Models") LoadEditor();
        if (page == "Logs") RefreshLogs();
        if (page == "Chat" && app.Server.IsReady) await EnsureChatAsync();
        UpdateLogTimer();
    }
    private async void ChatClick(object sender, RoutedEventArgs e) => await NavigateAsync("Chat");
    private async void ModelsClick(object sender, RoutedEventArgs e) => await NavigateAsync("Models");
    private async void AppearanceClick(object sender, RoutedEventArgs e) => await NavigateAsync("Appearance");
    private async void LogsClick(object sender, RoutedEventArgs e) => await NavigateAsync("Logs");
    private void HideClick(object sender, RoutedEventArgs e) => HideToTray();
    private async void ExitClick(object sender, RoutedEventArgs e) => await app.ExitAsync();
    private async void StartClick(object sender, RoutedEventArgs e) => await StartSelectedAsync();
    private async void RestartClick(object sender, RoutedEventArgs e) => await StartSelectedAsync();
    private async void StopClick(object sender, RoutedEventArgs e) => await StopModelAsync();
    internal async Task StartSelectedAsync()
    {
        if (app.IsUiTest) return;
            if (Selected is null || app.Server.IsBusy) return;
        try
        {
            generation?.Cancel(); history.Clear(); ReleaseChat();
            await app.Server.StartAsync(Selected);
            UpdateState();
            if (IsVisible && currentPage == "Chat") await EnsureChatAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (IsVisible) MessageBox.Show(this, ex.Message, "Model startup"); else app.Server.Log(ex.Message); }
    }
    internal async Task StopModelAsync()
    {
        try { generation?.Cancel(); await app.Server.StopAsync(); ReleaseChat(); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Unable to stop model"); }
    }
    private void ModelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || Selected is null) return;
        app.Settings.SelectedId = Selected.Id; app.Save(); LoadEditor(); UpdateState();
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
    }
    private void NewProfileClick(object sender, RoutedEventArgs e)
    {
        var p = new ModelProfile(); app.Settings.Profiles.Add(p); RefreshModels(p.Id);
    }
    private void DeleteProfileClick(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } p) return;
        if (app.Server.ActiveProfile?.Id == p.Id) { MessageBox.Show(this, "Stop this model before deleting its profile.", "Model in use"); return; }
        if (MessageBox.Show(this, "Delete this profile? Model files will remain on disk.", "Delete profile", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        app.Settings.Profiles.Remove(p); RefreshModels("");
    }
    private void SaveProfileClick(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } selected) return;
        try
        {
            if (!int.TryParse(ContextSize.Text, out var context) || !int.TryParse(PortNumber.Text, out var port)) throw new ArgumentException("Context and port must be whole numbers.");
            var p = new ModelProfile { Id = selected.Id, Name = ProfileName.Text.Trim(), Executable = ExePath.Text.Trim(), Model = ModelPath.Text.Trim(), Runtime = RuntimePicker.SelectedItem as string ?? "", Acceleration = AccelerationPicker.SelectedItem as string ?? "", Device = DeviceName.Text.Trim(), Context = context, Port = port, ExcludeOverlays = OverlaySwitch.IsChecked == true };
            p.Validate();
            app.Settings.Profiles[app.Settings.Profiles.IndexOf(selected)] = p; RefreshModels(p.Id);
            DetailText.Text = "Profile saved. Changes apply the next time you start this model.";
        } catch (Exception ex) { MessageBox.Show(this, ex.Message, "Check profile"); }
    }
    private void BrowseExeClick(object sender, RoutedEventArgs e) { var d = new OpenFileDialog { Filter = "Model runtime (*.exe)|*.exe", CheckFileExists = true }; if (d.ShowDialog(this) == true) ExePath.Text = d.FileName; }
    private void BrowseModelClick(object sender, RoutedEventArgs e) { var d = new OpenFileDialog { Filter = "GGUF model (*.gguf)|*.gguf", CheckFileExists = true }; if (d.ShowDialog(this) == true) ModelPath.Text = d.FileName; }
    private async void ApplyAppearanceClick(object sender, RoutedEventArgs e)
    {
        if (!ThemeCatalog.ValidHex(CustomAccent.Text)) { MessageBox.Show(this, "Enter an accent like #D58AFF.", "Accent color"); return; }
        app.Settings.ThemeMode = ModePicker.SelectedItem as string ?? "Dark";
        app.Settings.AccentName = ThemePicker.SelectedItem as string ?? "Midnight Purple";
        app.Settings.CustomAccent = ThemeCatalog.NormalizeHex(CustomAccent.Text);
        app.Settings.UiFont = FontPicker.SelectedItem as string ?? "Barlow";
        ThemeManager.Apply(app.Settings); app.Save(); await SendThemeAsync();
    }
    private void StartupClick(object sender, RoutedEventArgs e)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (StartupSwitch.IsChecked == true) key.SetValue("RustyLlama", "\"" + Environment.ProcessPath + "\" --tray"); else key.DeleteValue("RustyLlama", false);
        }
        catch (Exception ex) { StartupSwitch.IsChecked = !StartupSwitch.IsChecked; MessageBox.Show(this, ex.Message, "Startup setting"); }
    }
    private void RefreshLogs() { var text = app.Server.LogText; if (LogsText.Text != text) { LogsText.Text = text; LogsText.ScrollToEnd(); } }

    private async Task EnsureChatAsync()
    {
        if (web is not null || !app.Server.IsReady || !IsVisible) return;
        var view = new WebView2(); web = view; WebHost.Children.Add(view);
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(app.Store.Folder, "WebView2"));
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
                ChatPlaceholder.Visibility = Visibility.Collapsed;
                await SendThemeAsync(); await RestoreChatAsync(); await NotifyChatStateAsync();
            };
            view.Source = new Uri("https://rustyllama.local/index.html");
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(web, view)) { ReleaseChat(); ChatError.Text = "Embedded chat requires Microsoft Edge WebView2 Runtime. " + ex.Message; }
        }
    }
    private Task SendThemeAsync()
    {
        var p = ThemeManager.Palette;
        string Brush(string name) { var c = ((SolidColorBrush)Application.Current.Resources[name]).Color; return $"#{c.R:X2}{c.G:X2}{c.B:X2}"; }
        return ScriptAsync("applyTheme", new { window = Brush("WindowBrush"), surface = Brush("SurfaceBrush"), raised = Brush("RaisedBrush"), text = Brush("TextBrush"), muted = Brush("MutedBrush"), border = Brush("SubtleBorderBrush"), accent = Brush("AccentBrush"), accentText = Brush("AccentTextBrush"), onAccent = Brush("OnAccentBrush"), dark = ThemeManager.Dark, font = app.Settings.UiFont == "Windows system" ? "Segoe UI" : app.Settings.UiFont });
    }
    private Task RestoreChatAsync() => ScriptAsync("restoreMessages", history.Select(m => new { role = m.Role, content = m.Content }).ToArray());
    private Task NotifyChatStateAsync() => ScriptAsync("setReady", app.Server.IsReady);
    private async Task ScriptAsync(string function, object value)
    {
        try { if (web?.CoreWebView2 is { } core) await core.ExecuteScriptAsync(function + "(" + JsonSerializer.Serialize(value) + ");"); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException) { }
    }
    private async void ChatMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith("https://rustyllama.local/", StringComparison.Ordinal)) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return;
            var command = type.GetString();
            if (command == "cancel") { generation?.Cancel(); return; }
            if (command == "clear") { if (!chatBusy) { history.Clear(); await RestoreChatAsync(); } return; }
            if (command != "send" || chatBusy || !app.Server.IsReady) return;
            if (!doc.RootElement.TryGetProperty("text", out var input) || input.ValueKind != JsonValueKind.String) return;
            var text = input.GetString()?.Trim() ?? "";
            if (text.Length == 0 || text.Length > 24000) return;
            int context = app.Server.ActiveProfile?.Context ?? 8192;
            int output = Math.Clamp(context / 4, 128, 2048);
            int budget = Math.Clamp((context - output - 256) * 2, 256, 100000);
            if (text.Length > budget) { await ScriptAsync("showNotice", "This message is too long for the selected context. Shorten it or increase context in Models."); await ScriptAsync("setBusy", false); return; }
            chatBusy = true;
            generation = new CancellationTokenSource();
            var user = new ChatMessage("user", text);
            history.Add(user);
            while (history.Count > 80 || history.Sum(m => m.Content.Length) > 160000) history.RemoveRange(0, Math.Min(2, history.Count - 1));
            await RestoreChatAsync(); await ScriptAsync("setBusy", true);
            try
            {
                var recent = history.TakeLast(20).ToList();
                while (recent.Count > 1 && recent.Sum(m => m.Content.Length) > budget) recent.RemoveAt(0);
                while (recent.Count > 1 && recent[0].Role != "user") recent.RemoveAt(0);
                var messages = new[] { new ChatMessage("system", "You are a helpful local coding assistant. Give accurate, concise explanations and code. State uncertainty clearly.") }.Concat(recent).ToArray();
                var answer = await app.Server.ChatAsync(messages, generation.Token);
                history.Add(new ChatMessage("assistant", answer));
            }
            catch (OperationCanceledException) { history.Remove(user); await ScriptAsync("showNotice", "Generation cancelled."); }
            catch (Exception ex) { history.Remove(user); await ScriptAsync("showNotice", ex.Message); }
            finally
            {
                generation.Dispose(); generation = null; chatBusy = false;
                await RestoreChatAsync(); await ScriptAsync("setBusy", false);
            }
        }
        catch (JsonException) { }
    }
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
}
