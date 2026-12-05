using Microsoft.Win32;
namespace RustyLlama;

/// <summary>Explicit, cancellable setup. External engines stay user-managed; no services or terminals are launched.</summary>
internal sealed class LocalSetupWindow : Window
{
    private readonly App app;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
    private readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 12) };
    private readonly TextBox repository = new(), runtime = new(), endpoint = new() { Text = "http://127.0.0.1:11434" }, pullName = new();
    private readonly ComboBox files = new(), models = new(), context = new(), compute = new();
    private readonly CheckBox license = new() { Content = "I reviewed the model card, license and download size", Margin = new(0, 8, 0, 12) };
    private readonly List<Button> actions = [];
    private CancellationTokenSource? cancellation;
    private Task? work;
    private bool closing, nativeTest, completed;
    private string? localFile;
    internal LocalSetupWindow(App app)
    {
        this.app = app;
        void ServerChanged() { if (app.Server.GamingMode) _ = Dispatcher.BeginInvoke(() => cancellation?.Cancel()); }
        app.Server.Changed += ServerChanged; Closed += (_, _) => app.Server.Changed -= ServerChanged;
        Title = "Guided local model setup"; Width = 740; Height = 720; MinWidth = 520; MinHeight = 480; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "TextBrush"); SetResourceReference(FontFamilyProperty, "UiFontFamily"); FontSize = 14;
        var layout = new Grid { Margin = new(22) }; layout.RowDefinitions.Add(new() { Height = GridLength.Auto }); layout.RowDefinitions.Add(new()); layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var heading = new TextBlock { Text = "Choose an engine, configure a model, then test it", FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 16) }; layout.Children.Add(heading);
        var tabs = new TabControl(); Grid.SetRow(tabs, 1); layout.Children.Add(tabs);
        var native = new StackPanel { Margin = new(12) }; var ollama = new StackPanel { Margin = new(12) };
        tabs.Items.Add(new TabItem { Header = "GGUF / Hugging Face", Content = new ScrollViewer { Content = native, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        tabs.Items.Add(new TabItem { Header = "Ollama", Content = new ScrollViewer { Content = ollama, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        var compatible = new StackPanel { Margin = new(12) };
        tabs.Items.Add(new TabItem { Header = "LM Studio / local API", Content = new ScrollViewer { Content = compatible, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        Label(compatible, "Connect a local OpenAI-compatible server");
        Text(compatible, "In LM Studio, download a text model, choose GPU/context settings, load it, and start the server in Developer. For another host, enable /v1/models and streaming /v1/chat/completions. Enter the root address without /v1. Only 127.0.0.1 is accepted. The host controls inference and may route requests elsewhere: verify its privacy settings and local model before testing. RustyLlama does not start, stop or unload external services.");
        Action(compatible, "Copy official LM Studio installation link", _ => { Clipboard.SetText("https://lmstudio.ai/download"); return Task.CompletedTask; });
        var kind = new ComboBox { ItemsSource = new[] { LocalEngineKind.LMStudio, LocalEngineKind.OpenAICompatible }, SelectedIndex = 0 }; compatible.Children.Add(kind);
        var address = new TextBox { Text = "http://127.0.0.1:1234" }; Label(compatible, "Local root address"); compatible.Children.Add(address);
        var credential = new PasswordBox(); Label(compatible, "Optional server token (encrypted for this Windows user on this PC)"); compatible.Children.Add(credential);
        var choices = new ComboBox();
        LocalEngineProfile Profile(string id) => new LocalEngineProfile { Name = id, Model = id, Endpoint = address.Text.Trim(), Engine = (LocalEngineKind)kind.SelectedItem }.WithCredential(credential.Password);
        Action(compatible, "Detect server and list models", async token => { using var client = new LocalEngineClient(); choices.ItemsSource = await client.ListModelsAsync(Profile("probe"), token); choices.SelectedIndex = choices.Items.Count > 0 ? 0 : -1; status.Text = "Choose a text model. The chat test checks compatibility, not the host's privacy policy."; });
        compatible.Children.Add(choices);
        Action(compatible, "Test and add local connection", async token => {
            if (choices.SelectedItem is not EngineModel model) throw new ArgumentException("Detect and select a model first.");
            await PrepareProbeAsync(); var profile = Profile(model.Id);
            var reply = await new ExternalChatBackend(profile).StreamAsync("Be concise.", [new("user", "Reply with Ready.")], new(), new Progress<string>(s => status.Text = "Testing: " + s[..Math.Min(120, s.Length)]), token);
            if (string.IsNullOrWhiteSpace(reply.Text)) throw new IOException("No text returned. Choose a chat-capable model.");
            var saved = new LocalEngineStore(app.Store.LocalFolder).Save(profile with { TestedUtc = DateTimeOffset.UtcNow }); app.Settings.ChatModelKey = saved.Key;
            if (!app.Save()) throw new IOException("Could not select this connection."); completed = true;
        });
        Label(compatible, "Saved connections"); var connections = new ComboBox();
        void ReloadConnections() { connections.ItemsSource = new LocalEngineStore(app.Store.LocalFolder).Load(); connections.DisplayMemberPath = "Label"; connections.SelectedIndex = connections.Items.Count > 0 ? 0 : -1; }
        ReloadConnections(); compatible.Children.Add(connections);
        Action(compatible, "Remove selected connection", _ => {
            if (connections.SelectedItem is not LocalEngineProfile selected) return Task.CompletedTask;
            if (MessageBox.Show(this, "Remove this saved connection? Its model files and host service remain installed.", "Remove connection", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return Task.CompletedTask;
            new LocalEngineStore(app.Store.LocalFolder).Remove(selected.Id); if (app.Settings.ChatModelKey == selected.Key) { app.Settings.ChatModelKey = "local"; app.Save(); } ReloadConnections(); status.Text = "Connection removed."; completed = true; return Task.CompletedTask;
        });
        var bottom = new StackPanel { Margin = new(0, 10, 0, 0) }; var cancel = new Button { Content = "Cancel / close", HorizontalAlignment = HorizontalAlignment.Left };
        cancel.Click += async (_, _) => { if (work is { IsCompleted: false }) { closing = true; await CancelAsync(); } else Close(); };
        bottom.Children.Add(cancel); bottom.Children.Add(status); Grid.SetRow(bottom, 2); layout.Children.Add(bottom); Content = layout;

        Label(native, "1. Pick a GGUF file or discover a trusted Hugging Face repository");
        Action(native, "Check hardware and text-model memory estimates", _ => { new ModelAdvisorWindow(app, files.SelectedItem as ModelOffer) { Owner = this }.ShowDialog(); return Task.CompletedTask; });
        Action(native, "Choose a local GGUF…", async token => { var picker = new OpenFileDialog { Filter = "GGUF models|*.gguf", CheckFileExists = true }; if (picker.ShowDialog(this) == true) await InspectAsync(picker.FileName, token); });
        Label(native, "Repository (owner/name)"); native.Children.Add(repository);
        Action(native, "Find publisher GGUF files", async token => {
            using var source = new HuggingFaceModels(); files.ItemsSource = await source.DiscoverAsync(repository.Text.Trim(), token); files.SelectedIndex = files.Items.Count > 0 ? 0 : -1;
            status.Text = files.Items.Count + " single-file GGUF options found. Review quantization, source and license before downloading.";
        });
        native.Children.Add(files); files.SelectionChanged += (_, _) => { license.IsChecked = false; if (files.SelectedItem is ModelOffer offer) detail.Text = offer.Summary + "\n" + offer.Source; };
        native.Children.Add(detail); native.Children.Add(license);
        Action(native, "Download selected GGUF", async token => {
            if (license.IsChecked != true || files.SelectedItem is not ModelOffer offer) throw new ArgumentException("Choose a GGUF file and review its license first.");
            using var downloader = new ModelDownloader();
            var path = await downloader.DownloadAsync(offer, app.Settings.DownloadFolder, new Progress<DownloadProgress>(p => status.Text = p.ToString()), token);
            await InspectAsync(path, token);
        });
        Label(native, "2. Choose a runtime and memory-conscious settings");
        runtime.Text = app.Settings.Profiles.FirstOrDefault(p => p.Runtime == "llama.cpp" && File.Exists(p.Executable))?.Executable ?? app.Settings.TextRuntime;
        native.Children.Add(runtime);
        Action(native, "Browse llama-server.exe…", _ => { var picker = new OpenFileDialog { Filter = "llama.cpp runtime|llama-server.exe", CheckFileExists = true }; if (picker.ShowDialog(this) == true) runtime.Text = picker.FileName; return Task.CompletedTask; });
        Action(native, "Install verified text runtime", async token => {
            var offer = RuntimeCatalog.Get(RuntimeCatalog.RecommendedText(RuntimeCatalog.DetectGpus()));
            using var installer = new RuntimeInstaller(); var installed = await installer.InstallAsync(offer, RuntimeInstaller.DefaultRoot, new Progress<DownloadProgress>(p => status.Text = p.ToString()), token);
            runtime.Text = installed.Executable; status.Text = "Verified runtime installed. Choose GPU/context and run the test.";
        });
        compute.ItemsSource = new[] { "Vulkan", "CPU", "Auto" }; compute.SelectedItem = RuntimeCatalog.DetectGpus().Any() ? "Vulkan" : "CPU";
        native.Children.Add(compute); context.ItemsSource = new[] { 1024, 2048, 4096, 8192, 16384 }; context.SelectedItem = 4096; native.Children.Add(context);
        Label(native, "3. Test with your chosen runtime before adding the profile");
        Action(native, "Test and add GGUF profile", async token => {
            if (localFile is null) throw new ArgumentException("Choose or download a GGUF model first.");
            await PrepareProbeAsync();
            var profile = new ModelProfile { Name = Path.GetFileNameWithoutExtension(localFile)[..Math.Min(100, Path.GetFileNameWithoutExtension(localFile).Length)], Model = localFile, Executable = runtime.Text.Trim(), Context = (int)context.SelectedItem, Acceleration = (string)compute.SelectedItem };
            profile.Validate(); nativeTest = true;
            try { await app.Server.StartAsync(profile); token.ThrowIfCancellationRequested(); var reply = await app.Server.ChatAsync([new("user", "Reply with Ready.")], token); if (string.IsNullOrWhiteSpace(reply)) throw new IOException("The model test returned no text."); }
            catch { await app.Server.StopAsync(); throw; }
            finally { nativeTest = false; if (token.IsCancellationRequested) await app.Server.StopAsync(); }
            app.Settings.Profiles.Add(profile); app.Settings.SelectedId = profile.Id; app.Settings.TextRuntime = profile.Executable; app.Settings.ChatModelKey = "local";
            if (!app.Save()) throw new IOException("The tested profile could not be saved.");
            status.Text = "Runtime test passed: " + app.Server.Compute; completed = true;
        });

        Label(ollama, "1. Install Ollama from its official site, then enable its local server");
        Text(ollama, "External engines stay under your control. RustyLlama connects only to 127.0.0.1 and never stops their services. Engine privacy settings also apply; choose downloaded local models rather than cloud-routed models.");
        Action(ollama, "Copy official Ollama installation link", _ => { Clipboard.SetText("https://ollama.com/download/windows"); status.Text = "Official installation link copied. Install Ollama, then return and detect its local server."; return Task.CompletedTask; });
        Label(ollama, "Local server address"); ollama.Children.Add(endpoint);
        Action(ollama, "Detect server and list installed models", RefreshOllamaAsync); ollama.Children.Add(models);
        Label(ollama, "2. Optional: download another Ollama library model"); ollama.Children.Add(pullName);
        Action(ollama, "Copy official model library link", _ => { Clipboard.SetText("https://ollama.com/library"); status.Text = "Review the model card/license in the official library, then enter its model:tag name above."; return Task.CompletedTask; });
        var consent = new CheckBox { Content = "I reviewed the model's license and download requirements", Margin = new(0, 8, 0, 12) }; ollama.Children.Add(consent);
        Action(ollama, "Download library model", async token => {
            if (consent.IsChecked != true) throw new ArgumentException("Review the model license before downloading.");
            using var client = new LocalEngineClient(); await client.PullAsync(OllamaProfile(pullName.Text.Trim()), pullName.Text.Trim(), new Progress<string>(s => status.Text = s), token); await RefreshOllamaAsync(token);
        });
        Label(ollama, "3. Run a short chat test and verify compute reporting");
        Action(ollama, "Test and add Ollama model", async token => {
            if (models.SelectedItem is not EngineModel model) throw new ArgumentException("Detect the server and choose an installed model first.");
            await PrepareProbeAsync(); var profile = OllamaProfile(model.Id); EngineMeasurement? result = null;
            var backend = new ExternalChatBackend(profile, measured: m => result = m);
            var reply = await backend.StreamAsync("Be concise.", [new("user", "Reply with Ready.")], new(), new Progress<string>(s => status.Text = "Testing response: " + s[..Math.Min(120, s.Length)]), token);
            if (string.IsNullOrWhiteSpace(reply.Text)) throw new IOException("The engine returned no text. Check model compatibility.");
            var saved = new LocalEngineStore(app.Store.LocalFolder).Save(profile with { TestedUtc = DateTimeOffset.UtcNow });
            app.Settings.ChatModelKey = saved.Key; if (!app.Save()) throw new IOException("The connection could not be selected.");
            MessageBox.Show(this, "Chat test passed.\n" + result?.Compute + (result?.TokensPerSecond is double rate ? $"\n{rate:0.0} tokens/second" : "\nToken speed unavailable from this engine."), "Local engine ready");
            completed = true;
        });
        Closing += async (_, e) => { if (work is { IsCompleted: false }) { e.Cancel = true; closing = true; await CancelAsync(); } };
    }
    private LocalEngineProfile OllamaProfile(string model) => new() { Name = model, Model = model, Endpoint = endpoint.Text.Trim() };
    private async Task RefreshOllamaAsync(CancellationToken token)
    {
        using var client = new LocalEngineClient(); models.ItemsSource = await client.ListModelsAsync(OllamaProfile("probe"), token); models.SelectedIndex = models.Items.Count > 0 ? 0 : -1;
        status.Text = models.Items.Count + " local model(s) detected. Select one, then test and add it.";
    }
    private async Task InspectAsync(string path, CancellationToken token) { var info = await GgufInspector.ReadAsync(path, token); localFile = path; detail.Text = info + "\n" + path; status.Text = "GGUF metadata checked. Select runtime, compute and context below. Local files do not have publisher authenticity verification."; }
    private async Task PrepareProbeAsync()
    {
        if (app.Server.GamingMode || app.Server.ImageBusy || app.Server.IsBusy) throw new InvalidOperationException("Turn off Gaming mode and wait for current startup/image work before testing another model.");
        if (app.Server.IsReady)
        {
            if (MessageBox.Show(this, "Stop RustyLlama's managed model to free memory for this test? Other engine services are not stopped.", "Test local model", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) throw new OperationCanceledException();
            await app.Server.StopAsync();
        }
    }
    private void Label(Panel panel, string text) => panel.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 14, 0, 8) });
    private void Text(Panel panel, string text) { var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) }; block.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); panel.Children.Add(block); }
    private void Action(Panel panel, string text, Func<CancellationToken, Task> action)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 6, 0, 6) }; actions.Add(button); panel.Children.Add(button);
        button.Click += async (_, _) => { if (work is { IsCompleted: false }) return; cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(30)); work = RunAsync(action, cancellation.Token); await work; };
    }
    private async Task RunAsync(Func<CancellationToken, Task> action, CancellationToken token)
    {
        foreach (var button in actions) button.IsEnabled = false;
        try { status.Text = "Working…"; await action(token); }
        catch (OperationCanceledException) { status.Text = "Setup cancelled. No unverified profile was added."; }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or System.Net.Http.HttpRequestException or System.Text.Json.JsonException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or FormatException or System.Collections.Generic.KeyNotFoundException)
        { status.Text = ex is System.Net.Http.HttpRequestException ? "The local engine or publisher could not be reached. Check installation, server address and connection." : ex.Message; }
        finally { foreach (var button in actions) button.IsEnabled = true; cancellation?.Dispose(); cancellation = null; work = null; if (completed) DialogResult = true; else if (closing) _ = Dispatcher.BeginInvoke(Close); }
    }
    private async Task CancelAsync() { cancellation?.Cancel(); if (nativeTest) await app.Server.StopAsync(); }
}
