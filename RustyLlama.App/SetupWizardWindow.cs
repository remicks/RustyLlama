using Microsoft.Win32;
namespace RustyLlama;

public enum SetupOutcome { Cancelled, Later, Skipped, Finished }

/// <summary>Everything the wizard decided. Nothing is applied until <see cref="SetupOutcome.Finished"/>.</summary>
public sealed class SetupChoices
{
    public string ThemeMode = "Dark", AccentName = "Midnight Purple", UiFont = "Barlow", ChatStyle = "bubbles";
    public string? TextRuntime, TextBackend, ImageRuntime, ImageBackend;
    public ModelOffer? DownloadModel; public bool ModelLicenseReviewed; public string? ExistingModel;
    public bool StartWithWindows, StartInTray, CloseToTray = true, ShowInTaskbar = true, CheckUpdates = true;
}

/// <summary>First-run setup, after the pattern of Rusty's PC Toolkit's setup wizard: appearance, runtimes, a first model and behavior.</summary>
internal sealed class SetupWizardWindow : Window
{
    private static readonly (string Key, string Title, string Body)[] Steps =
    [
        ("Welcome", "Welcome to RustyLlama", "RustyLlama runs AI models on this PC. Chats with local models stay here; cloud models are optional and only used if you add your own API key. This short setup picks a look, installs the runtime that runs models, and gets you a first model. You can change everything later in Settings."),
        ("Appearance", "Make it yours", "Pick a theme, font and chat style. The window previews your choices as you go."),
        ("Runtimes", "Install a runtime", "A runtime is the program that actually runs models. RustyLlama downloads the official build from GitHub and checks it against a pinned SHA-256 hash before using it."),
        ("Model", "Choose a first model", "Pick a model to download now, use a GGUF file you already have, or skip and do this later from Add models."),
        ("Behavior", "How RustyLlama runs", "Choose how the app starts and where it lives while you work."),
        ("Finish", "Ready to go", "Review your choices. Nothing is saved until you press Finish."),
    ];
    private readonly App app; private readonly SetupChoices choices = new();
    private readonly string runtimeRoot;
    private int index;
    private readonly TextBlock progress = new() { FontSize = 11, Foreground = Brush("AccentTextBrush") };
    private readonly ProgressBar bar = new() { Height = 4, Minimum = 0, Maximum = Steps.Length, Margin = new(0, 6, 0, 16), IsHitTestVisible = false };
    private readonly TextBlock title = new() { FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 6) };
    private readonly TextBlock body = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 18) };
    private readonly Dictionary<string, FrameworkElement> pages = [];
    private readonly Button back = new() { Content = "Back" }, next = new() { Content = "Next" }, later = new() { Content = "Later" }, skip = new() { Content = "Skip setup" };
    // Appearance
    private readonly ComboBox mode = new(), theme = new(), font = new(), chatStyle = new();
    // Runtimes
    private readonly ComboBox textRuntime = new(), imageRuntime = new();
    private readonly CheckBox wantImages = new() { Content = "Also install the image runtime (for Images)", Margin = new(0, 12, 0, 8) };
    private readonly Button installRuntimes = new() { Content = "Download and install" };
    private readonly ProgressBar runtimeBar = new() { Height = 6, Maximum = 100, Margin = new(0, 12, 0, 6) };
    private readonly TextBlock runtimeStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private CancellationTokenSource? runtimeCancel;
    private string? installedSelection;
    // Model
    private readonly ListBox models = new() { MaxHeight = 230 };
    private readonly CheckBox licenseReviewed = new() { Content = "I have reviewed this model's card and license (link copied with Copy source)", Margin = new(0, 10, 0, 0) };
    private readonly TextBlock modelNote = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new(0, 8, 0, 0) };
    private string? existingModel;
    // Behavior
    private readonly CheckBox startup = new() { Content = "Run RustyLlama when I sign in to Windows" }, inTray = new() { Content = "Start in the system tray" },
        closeToTray = new() { Content = "Close to tray instead of exiting" }, taskbar = new() { Content = "Show a taskbar button while the window is open" }, updates = new() { Content = "Check GitHub for RustyLlama updates once a day" };
    private readonly StackPanel review = new();
    public SetupOutcome Outcome { get; private set; } = SetupOutcome.Cancelled;
    public SetupChoices Choices => choices;
    internal string StepKey => Steps[index].Key;

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
    internal SetupWizardWindow(App app, string runtimeRoot)
    {
        this.app = app; this.runtimeRoot = runtimeRoot;
        Title = "RustyLlama setup"; Width = 720; Height = 640; MinWidth = 600; MinHeight = 560; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = Application.Current.MainWindow?.Icon; ShowInTaskbar = true;
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "TextBrush"); SetResourceReference(FontFamilyProperty, "UiFontFamily"); FontSize = 14;
        title.SetResourceReference(TextBlock.FontFamilyProperty, "HeadingFontFamily"); body.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        SourceInitialized += (_, _) => ThemeManager.TitleBar(this);
        Read(app.Settings);
        pages["Welcome"] = Welcome(); pages["Appearance"] = Appearance(); pages["Runtimes"] = Runtimes(); pages["Model"] = Model(); pages["Behavior"] = Behavior(); pages["Finish"] = new ScrollViewer { Content = review, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var host = new Grid(); foreach (var page in pages.Values) host.Children.Add(page);
        var buttons = new DockPanel { Margin = new(0, 18, 0, 0), LastChildFill = false };
        skip.Style = (Style)Application.Current.Resources["QuietButton"]; later.Style = (Style)Application.Current.Resources["QuietButton"];
        next.Style = (Style)Application.Current.Resources["PrimaryButton"]; next.MinWidth = 96;
        // Enter goes on; Esc closes the wizard like its close button (KeyDown, so an open drop-down keeps its own Esc).
        next.IsDefault = true;
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); } };
        DockPanel.SetDock(skip, Dock.Left); DockPanel.SetDock(later, Dock.Left); DockPanel.SetDock(next, Dock.Right); DockPanel.SetDock(back, Dock.Right);
        buttons.Children.Add(skip); buttons.Children.Add(later); buttons.Children.Add(next); buttons.Children.Add(back);
        skip.ToolTip = "Don't show setup again. You can open it from Settings."; later.ToolTip = "Ask again next time RustyLlama opens.";
        back.Click += (_, _) => GoBack(); next.Click += (_, _) => GoNext();
        later.Click += (_, _) => Finish(SetupOutcome.Later); skip.Click += (_, _) => Finish(SetupOutcome.Skipped);
        var root = new DockPanel { Margin = new(32, 26, 32, 22) };
        var top = new StackPanel(); top.Children.Add(progress); top.Children.Add(bar); top.Children.Add(title); top.Children.Add(body);
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(top); root.Children.Add(buttons); root.Children.Add(host);
        Content = root;
        Closing += (_, _) => { runtimeCancel?.Cancel(); if (Outcome != SetupOutcome.Finished) ThemeManager.Apply(app.Settings); };
        Refresh();
    }
    private void Read(Preferences p)
    {
        choices.ThemeMode = p.ThemeMode; choices.AccentName = p.AccentName; choices.UiFont = FontCatalog.Normalize(p.UiFont); choices.ChatStyle = p.ChatStyle;
        choices.StartInTray = p.StartInTray; choices.CloseToTray = p.CloseToTray; choices.ShowInTaskbar = p.ShowInTaskbar; choices.CheckUpdates = p.CheckUpdatesOnStart;
        if (!app.IsUiTest) try { using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"); choices.StartWithWindows = key?.GetValue("RustyLlama") is not null; } catch (UnauthorizedAccessException) { }
    }
    private static TextBlock Label(string text) => new() { Text = text, Margin = new(0, 8, 0, 4) };
    private static TextBlock Note(string text) { var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new(0, 6, 0, 0) }; t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); return t; }
    private FrameworkElement Welcome()
    {
        var panel = new StackPanel();
        var logo = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/RustyLlama;component/Assets/RustyLlama-ui.png")), Width = 150, Height = 150, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 16) };
        panel.Children.Add(logo);
        panel.Children.Add(Note("About 5 minutes, plus download time. Runtimes are 25–760 MB; models are 2–9 GB."));
        return panel;
    }
    private FrameworkElement Appearance()
    {
        var panel = new StackPanel();
        mode.ItemsSource = ThemeCatalog.Modes; mode.SelectedItem = choices.ThemeMode;
        theme.ItemsSource = ThemeCatalog.Presets.Select(p => p.Name).ToArray(); theme.SelectedItem = choices.AccentName; if (theme.SelectedIndex < 0) theme.SelectedIndex = 0;
        font.ItemsSource = FontCatalog.Names; font.SelectedItem = choices.UiFont;
        chatStyle.ItemsSource = MainWindow.ChatStyles.Select(s => s.Label).ToArray(); chatStyle.SelectedIndex = Math.Max(0, Array.FindIndex(MainWindow.ChatStyles, s => s.Key == choices.ChatStyle));
        foreach (var box in new[] { mode, theme, font }) box.SelectionChanged += (_, _) => Preview();
        panel.Children.Add(Label("Mode")); panel.Children.Add(mode); panel.Children.Add(Label("Theme")); panel.Children.Add(theme);
        panel.Children.Add(Label("Font")); panel.Children.Add(font); panel.Children.Add(Label("Chat style")); panel.Children.Add(chatStyle);
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
    private void Preview()
    {
        ReadPages();
        ThemeManager.Apply(new Preferences { ThemeMode = choices.ThemeMode, AccentName = choices.AccentName, CustomAccent = app.Settings.CustomAccent, UiFont = choices.UiFont });
        ThemeManager.TitleBar(this);
    }
    private FrameworkElement Runtimes()
    {
        var panel = new StackPanel();
        var gpus = RuntimeCatalog.DetectGpus();
        panel.Children.Add(new TextBlock { Text = gpus.Count > 0 ? "Graphics: " + string.Join(", ", gpus) : "No dedicated graphics adapter was detected.", TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
        var installed = RuntimeInstaller.Installed(runtimeRoot);
        var texts = RuntimeCatalog.Offers.Where(o => o.Kind == "text").ToList();
        var textItems = new List<object>();
        if (File.Exists(app.Settings.TextRuntime)) textItems.Add("Keep my current runtime: " + app.Settings.TextRuntime);
        textItems.AddRange(texts.Select(o => Describe(o, installed)));
        textItems.Add("Skip for now");
        textRuntime.ItemsSource = textItems;
        // Keep a working runtime when there is one; otherwise preselect the recommended download.
        textRuntime.SelectedIndex = File.Exists(app.Settings.TextRuntime) ? 0 : Math.Max(0, texts.FindIndex(o => o.Id == RuntimeCatalog.RecommendedText(gpus)));
        var images = RuntimeCatalog.Offers.Where(o => o.Kind == "image").ToList();
        imageRuntime.ItemsSource = images.Select(o => Describe(o, installed)).ToList();
        imageRuntime.SelectedIndex = Math.Max(0, images.FindIndex(o => o.Id == RuntimeCatalog.RecommendedImage(gpus)));
        wantImages.Style = (Style)Application.Current.Resources["SettingSwitch"];
        imageRuntime.IsEnabled = false; wantImages.Click += (_, _) => { imageRuntime.IsEnabled = wantImages.IsChecked == true; UpdateNextLabel(); };
        textRuntime.SelectionChanged += (_, _) => UpdateNextLabel(); imageRuntime.SelectionChanged += (_, _) => UpdateNextLabel();
        var web = WebView2Runtime.InstalledVersion();
        panel.Children.Add(Label("Text runtime (chat and coding)")); panel.Children.Add(textRuntime);
        panel.Children.Add(wantImages); panel.Children.Add(imageRuntime);
        panel.Children.Add(Note(web is null ? "Microsoft Edge WebView2 Runtime (needed for chat) is missing and will be installed from Microsoft." : "Microsoft Edge WebView2 Runtime (for chat) is installed: " + web));
        installRuntimes.HorizontalAlignment = HorizontalAlignment.Left; installRuntimes.Margin = new(0, 14, 0, 0);
        installRuntimes.Click += async (_, _) => await InstallRuntimesAsync();
        panel.Children.Add(installRuntimes); panel.Children.Add(runtimeBar); panel.Children.Add(runtimeStatus);
        panel.Children.Add(Note("Vulkan works on AMD, NVIDIA and Intel graphics and is the recommended choice. CUDA (NVIDIA) and ROCm (AMD) can be faster on supported cards but are much larger downloads."));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
    private static string Describe(RuntimeOffer o, IReadOnlyList<InstalledRuntime> installed) =>
        o.Title + " · " + (installed.Any(r => r.Id == o.Id && r.Version == o.Version) ? "installed ✓" : $"{o.Bytes / 1_000_000d:0} MB");
    private RuntimeOffer? SelectedText() => textRuntime.SelectedItem is string s ? RuntimeCatalog.Offers.FirstOrDefault(o => o.Kind == "text" && s.StartsWith(o.Title, StringComparison.Ordinal)) : null;
    private RuntimeOffer? SelectedImage() => wantImages.IsChecked == true && imageRuntime.SelectedIndex >= 0 ? RuntimeCatalog.Offers.Where(o => o.Kind == "image").ElementAt(imageRuntime.SelectedIndex) : null;
    private string RuntimeSelection() => SelectedText()?.Id + "|" + SelectedImage()?.Id;
    /// <summary>A runtime is chosen on the Runtimes page but not yet installed by this wizard.</summary>
    private bool RuntimesPending() => (SelectedText() is not null || SelectedImage() is not null) && installedSelection != RuntimeSelection();
    private void UpdateNextLabel() { if (StepKey == "Runtimes") next.Content = RuntimesPending() ? "Install and continue" : "Next"; }
    private async Task InstallThenNextAsync() { if (await InstallRuntimesAsync() && StepKey == "Runtimes") { ReadPages(); index++; Refresh(); } }
    internal async Task<bool> InstallRuntimesAsync()
    {
        if (runtimeCancel is not null) { runtimeCancel.Cancel(); return false; }
        bool ok = false;
        runtimeCancel = new CancellationTokenSource(); installRuntimes.Content = "Cancel"; next.IsEnabled = back.IsEnabled = false;
        try
        {
            if (WebView2Runtime.InstalledVersion() is null)
                await WebView2Runtime.InstallAsync(Path.Combine(runtimeRoot, ".webview2"), new Progress<string>(s => runtimeStatus.Text = s), runtimeCancel.Token);
            using var installer = new RuntimeInstaller();
            var progress = new Progress<DownloadProgress>(p => { runtimeBar.Value = p.Percent; runtimeStatus.Text = $"{p.Stage} · {p.Percent:0}% · {p.Received / 1_000_000d:0} / {p.Total / 1_000_000d:0} MB"; });
            if (SelectedText() is { } text) { var r = await installer.InstallAsync(text, runtimeRoot, progress, runtimeCancel.Token); choices.TextRuntime = r.Executable; choices.TextBackend = text.Backend; }
            if (SelectedImage() is { } image) { var r = await installer.InstallAsync(image, runtimeRoot, progress, runtimeCancel.Token); choices.ImageRuntime = r.Executable; choices.ImageBackend = image.Backend; }
            runtimeStatus.Text = "Installed and verified."; runtimeBar.Value = 100; installedSelection = RuntimeSelection(); ok = true;
        }
        catch (OperationCanceledException) { runtimeStatus.Text = "Cancelled. Nothing partial was kept."; }
        catch (Exception ex) { Status.Problem(runtimeStatus, "Couldn't install: " + ex.Message + " Choose Skip for now to continue without it."); }
        finally { runtimeCancel.Dispose(); runtimeCancel = null; installRuntimes.Content = "Download and install"; next.IsEnabled = back.IsEnabled = true; UpdateNextLabel(); }
        return ok;
    }
    private FrameworkElement Model()
    {
        var panel = new StackPanel();
        var offers = ModelCatalog.Offers.Where(o => o.Kind == "Text").ToList();
        models.ItemsSource = offers.Select(o => $"{o.Name} · {o.Bytes / 1_000_000_000d:0.0} GB").Prepend("Skip for now").ToList();
        ScrollViewer.SetHorizontalScrollBarVisibility(models, ScrollBarVisibility.Disabled);
        models.SelectedIndex = 0;
        var copy = new Button { Content = "Copy source link", Margin = new(0, 0, 8, 0) };
        var choose = new Button { Content = "Choose a GGUF file…", Margin = new(0) };
        choose.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Filter = "GGUF model (*.gguf)|*.gguf", CheckFileExists = true };
            if (picker.ShowDialog(this) != true) return;
            models.SelectedIndex = 0; existingModel = picker.FileName; modelNote.Text = "Will add: " + existingModel;
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 10, 0, 0) }; buttons.Children.Add(copy); buttons.Children.Add(choose);
        copy.Click += (_, _) => { if (SelectedOffer() is { } o) try { Clipboard.SetText(o.Source.AbsoluteUri); modelNote.Text = "Copied " + o.Source.AbsoluteUri; } catch (System.Runtime.InteropServices.COMException) { } };
        models.SelectionChanged += (_, _) =>
        {
            licenseReviewed.IsChecked = false;
            existingModel = null; modelNote.Text = SelectedOffer() is { } o ? o.Summary : "You can download models any time from Add models.";
        };
        panel.Children.Add(models); panel.Children.Add(buttons); panel.Children.Add(licenseReviewed); panel.Children.Add(modelNote);
        panel.Children.Add(Note("Downloads start after Finish and continue in Add models, verified against pinned SHA-256 hashes. Start with a smaller model at 4K context if you're unsure."));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
    private ModelOffer? SelectedOffer() => models.SelectedIndex > 0 ? ModelCatalog.Offers.Where(o => o.Kind == "Text").ElementAt(models.SelectedIndex - 1) : null;
    private FrameworkElement Behavior()
    {
        var panel = new StackPanel();
        foreach (var (box, value) in new[] { (startup, choices.StartWithWindows), (inTray, choices.StartInTray), (closeToTray, choices.CloseToTray), (taskbar, choices.ShowInTaskbar), (updates, choices.CheckUpdates) })
        { box.Style = (Style)Application.Current.Resources["SettingSwitch"]; box.IsChecked = value; box.Margin = new(0, 0, 0, 12); panel.Children.Add(box); }
        panel.Children.Add(Note("Sidebar mode and overlays can be turned on later from the window and Settings."));
        return panel;
    }
    private void ReadPages()
    {
        choices.ThemeMode = mode.SelectedItem as string ?? choices.ThemeMode; choices.AccentName = theme.SelectedItem as string ?? choices.AccentName;
        choices.UiFont = font.SelectedItem as string ?? choices.UiFont; choices.ChatStyle = MainWindow.ChatStyles[Math.Max(0, chatStyle.SelectedIndex)].Key;
        choices.DownloadModel = SelectedOffer(); choices.ModelLicenseReviewed = licenseReviewed.IsChecked == true; choices.ExistingModel = existingModel;
        choices.StartWithWindows = startup.IsChecked == true; choices.StartInTray = inTray.IsChecked == true; choices.CloseToTray = closeToTray.IsChecked == true;
        choices.ShowInTaskbar = taskbar.IsChecked == true; choices.CheckUpdates = updates.IsChecked == true;
    }
    private void RenderReview()
    {
        ReadPages(); review.Children.Clear();
        void Row(string label, string value) { var g = new DockPanel { Margin = new(0, 0, 0, 8) }; var l = new TextBlock { Text = label, Width = 170 }; l.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); g.Children.Add(l); g.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap }); review.Children.Add(g); }
        Row("Look", $"{choices.ThemeMode} · {choices.AccentName} · {choices.UiFont}");
        Row("Chat style", MainWindow.ChatStyles.First(s => s.Key == choices.ChatStyle).Label);
        Row("Text runtime", choices.TextRuntime ?? (File.Exists(app.Settings.TextRuntime) ? "Current: " + app.Settings.TextRuntime : SelectedText() is { } t ? t.Title + " (not installed yet — press Back to install, or do it later)" : "Not set"));
        Row("Image runtime", choices.ImageRuntime ?? "Not set");
        Row("First model", choices.DownloadModel is { } m ? m.Name + (choices.ModelLicenseReviewed ? " — download starts after Finish" : " — opens in Add models for license review") : choices.ExistingModel ?? "Skip for now");
        Row("Startup", (choices.StartWithWindows ? "With Windows" : "Manually") + (choices.StartInTray ? ", in the tray" : ""));
        Row("Window", (choices.CloseToTray ? "Close to tray" : "Close exits") + (choices.ShowInTaskbar ? ", taskbar button" : ", tray only"));
        Row("Updates", choices.CheckUpdates ? "Check daily" : "Only when I ask");
    }
#if UI_TESTS
    /// <summary>UI tests: pick a theme and chat style the way a user would.</summary>
    internal void ChooseForTest(string accent, string chat, bool taskbarButton)
    { theme.SelectedItem = accent; chatStyle.SelectedIndex = Array.FindIndex(MainWindow.ChatStyles, s => s.Key == chat); taskbar.IsChecked = taskbarButton; textRuntime.SelectedIndex = textRuntime.Items.Count - 1; }
    internal void SaveSnapshot(string path)
    {
        UpdateLayout(); var content = (FrameworkElement)Content;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) { dc.DrawRectangle(Background, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight)); dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight)); }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }
#endif
    internal void GoNext()
    {
        // Next on the Runtimes page installs what's chosen there; "Skip for now" moves on without installing.
        if (StepKey == "Runtimes" && RuntimesPending()) { _ = InstallThenNextAsync(); return; }
        if (index < Steps.Length - 1) { ReadPages(); index++; Refresh(); } else Finish(SetupOutcome.Finished);
    }
    internal void GoBack() { if (index > 0) { index--; Refresh(); } }
    internal void Finish(SetupOutcome outcome) { ReadPages(); Outcome = outcome; Close(); }
    private void Refresh()
    {
        var step = Steps[index];
        progress.Text = $"STEP {index + 1} OF {Steps.Length}"; bar.Value = index + 1; title.Text = step.Title; body.Text = step.Body;
        foreach (var (key, page) in pages) page.Visibility = key == step.Key ? Visibility.Visible : Visibility.Collapsed;
        if (step.Key == "Finish") RenderReview();
        back.Visibility = index == 0 ? Visibility.Hidden : Visibility.Visible;
        next.Content = index == Steps.Length - 1 ? "Finish" : index == 0 ? "Get started" : "Next";
        UpdateNextLabel();
    }
}
