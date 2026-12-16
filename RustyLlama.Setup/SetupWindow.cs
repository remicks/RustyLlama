using System.Diagnostics;
using Microsoft.Win32;
namespace RustyLlama;

/// <summary>Themed per-user installer: install options, optional runtimes, progress and finish.</summary>
internal sealed class SetupWindow : Window
{
    private enum Page { Welcome, Options, Runtimes, Installing, Done }
    private readonly string? payloadOverride, uiTestFolder;
    private readonly Installation install;
    private readonly string runtimeRoot, dataFolder;
    private Page page = Page.Welcome;
    private readonly Grid host = new();
    private readonly Dictionary<Page, FrameworkElement> pages = [];
    private readonly TextBlock heading = new() { FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock intro = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 18) };
    // Enter presses the primary button and Esc presses Cancel, like any Windows installer.
    private readonly Button back = new() { Content = "Back", Width = 110, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new(0, 0, 8, 0) }, next = new() { Content = "Next", Width = 110, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true }, cancel = new() { Content = "Cancel", IsCancel = true };
    // Options
    private readonly TextBox folder = new();
    private readonly CheckBox startMenu = new() { Content = "Start menu shortcut", IsChecked = true }, desktop = new() { Content = "Desktop shortcut", IsChecked = true },
        startup = new() { Content = "Start RustyLlama when I sign in to Windows" }, launch = new() { Content = "Open RustyLlama when setup finishes", IsChecked = true };
    // Runtimes
    private readonly ComboBox textRuntime = new(), imageRuntime = new();
    private readonly CheckBox wantImages = new() { Content = "Also install the image runtime (for Images)", Margin = new(0, 14, 0, 8) };
    private readonly CheckBox webView = new() { Content = "Microsoft Edge WebView2 Runtime (needed for chat)", Margin = new(0, 14, 0, 0) };
    // Installing
    private readonly ProgressBar bar = new() { Height = 8, Maximum = 100, Margin = new(0, 4, 0, 10) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox log = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 210, Margin = new(0, 12, 0, 0), FontSize = 12 };
    private readonly TextBlock doneText = new() { TextWrapping = TextWrapping.Wrap };
    private CancellationTokenSource? work;
    private string installedFolder = "";

    internal SetupWindow(string? payloadOverride, string? uiTestFolder)
    {
        this.payloadOverride = payloadOverride; this.uiTestFolder = uiTestFolder;
        var testing = uiTestFolder is not null;
        // UI tests install into a throwaway folder with redirected registry keys and shortcut folders.
        install = testing ? new Installation { UninstallKey = @"Software\RustyLlama-Tests\setup-ui\Uninstall", RunKey = @"Software\RustyLlama-Tests\setup-ui\Run", StartMenuFolder = Path.Combine(uiTestFolder!, "start"), DesktopFolder = Path.Combine(uiTestFolder!, "desktop") } : new Installation();
        runtimeRoot = testing ? Path.Combine(uiTestFolder!, "runtimes") : RuntimeInstaller.DefaultRoot;
        dataFolder = testing ? Path.Combine(uiTestFolder!, "data") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RustyLlama");
        // Never taller or wider than the screen's work area (small laptops at 125-150% scaling), and resizable; every page scrolls.
        var area = SystemParameters.WorkArea;
        Title = "RustyLlama " + AppVersion.Current + " setup"; Width = Math.Min(760, area.Width); Height = Math.Min(600, area.Height);
        MinWidth = Math.Min(640, area.Width); MinHeight = Math.Min(480, area.Height); ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/RustyLlama.ico"));
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "TextBrush"); SetResourceReference(FontFamilyProperty, "UiFontFamily"); FontSize = 14;
        SourceInitialized += (_, _) => ThemeManager.TitleBar(this);
        heading.SetResourceReference(TextBlock.FontFamilyProperty, "HeadingFontFamily"); intro.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var existing = install.ExistingFolder();
        folder.Text = existing ?? (testing ? Installation.DefaultFolderUnder(Path.Combine(uiTestFolder!, "local")) : Installation.DefaultFolder);
        folder.IsReadOnly = existing is not null;
        try { startup.IsChecked = existing is not null && install.StartsWithWindows(existing); } catch (UnauthorizedAccessException) { }
        pages[Page.Welcome] = Welcome(); pages[Page.Options] = Options(); pages[Page.Runtimes] = Runtimes(); pages[Page.Installing] = Installing(); pages[Page.Done] = Done();
        foreach (var p in pages.Values) host.Children.Add(p);

        // Left brand panel + right content, like the app's navigation layout.
        var brand = new Border { Width = 210, Padding = new(22, 28, 18, 22), BorderThickness = new(0, 0, 1, 0) };
        brand.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); brand.SetResourceReference(Border.BorderBrushProperty, "SubtleBorderBrush");
        var brandStack = new StackPanel();
        var rusty = new TextBlock { Text = "RUSTY", FontSize = 13, FontWeight = FontWeights.Bold, Margin = new(2, 0, 0, 0) }; rusty.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
        var llama = new TextBlock { Text = "Llama", FontSize = 34, FontWeight = FontWeights.SemiBold, Margin = new(0, -2, 0, 3) }; llama.SetResourceReference(TextBlock.FontFamilyProperty, "HeadingFontFamily");
        var tag = new TextBlock { Text = "Bad Decisions.\nGreat AI management.", FontSize = 11, Margin = new(2, 0, 0, 24) }; tag.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        brandStack.Children.Add(rusty); brandStack.Children.Add(llama); brandStack.Children.Add(tag);
        brandStack.Children.Add(new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/RustyLlama-ui.png")), Width = 150, Height = 150, HorizontalAlignment = HorizontalAlignment.Left });
        var version = new TextBlock { Text = "Version " + AppVersion.Current + "\nInstalls for this Windows user.\nNo administrator rights needed.", FontSize = 11, LineHeight = 17, Margin = new(2, 22, 0, 0) };
        version.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); brandStack.Children.Add(version);
        brand.Child = brandStack;

        next.Style = (Style)Application.Current.Resources["PrimaryButton"]; cancel.Style = (Style)Application.Current.Resources["QuietButton"];
        var buttons = new DockPanel { Margin = new(0, 16, 0, 0), LastChildFill = false };
        DockPanel.SetDock(cancel, Dock.Left); DockPanel.SetDock(next, Dock.Right); DockPanel.SetDock(back, Dock.Right);
        buttons.Children.Add(cancel); buttons.Children.Add(next); buttons.Children.Add(back);
        back.Click += (_, _) => Go(page - 1); next.Click += async (_, _) => await NextSafelyAsync(); cancel.Click += (_, _) => { work?.Cancel(); if (page != Page.Installing) Close(); };
        var content = new DockPanel { Margin = new(30, 26, 30, 22) };
        var top = new StackPanel(); top.Children.Add(heading); top.Children.Add(intro);
        DockPanel.SetDock(top, Dock.Top); DockPanel.SetDock(buttons, Dock.Bottom);
        content.Children.Add(top); content.Children.Add(buttons);
        content.Children.Add(new ScrollViewer { Content = host, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
        var root = new DockPanel(); DockPanel.SetDock(brand, Dock.Left); root.Children.Add(brand); root.Children.Add(content);
        Content = root;
        Closing += (_, e) => { if (page == Page.Installing && work is not null) { e.Cancel = true; work.Cancel(); } };
        Go(Page.Welcome);
#if UI_TESTS
        if (testing) Loaded += async (_, _) => await RunUiTestAsync();
#endif
    }
    private static TextBlock Muted(string text, double top = 6) { var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new(0, top, 0, 0) }; t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); return t; }
    private FrameworkElement Welcome()
    {
        var panel = new StackPanel();
        foreach (var line in new[] { "Chat with AI models that run entirely on this PC.", "Generate images with your own GPU.", "Use your local model from coding tools.", "Switch it all off with Gaming mode when you play." })
        { var t = new TextBlock { Text = "•  " + line, Margin = new(0, 0, 0, 8) }; panel.Children.Add(t); }
        if (install.ExistingFolder() is { } existing) panel.Children.Add(Muted("RustyLlama is already installed in " + existing + ". Setup will update it and keep your settings.", 14));
        return panel;
    }
    private FrameworkElement Options()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = "Install folder", Margin = new(0, 0, 0, 6) });
        var browse = new Button { Content = "Browse…", Margin = new(8, 0, 0, 0), IsEnabled = !folder.IsReadOnly };
        browse.Click += (_, _) => { var d = new OpenFolderDialog { Title = "Choose where to install RustyLlama" }; if (d.ShowDialog(this) == true) folder.Text = Path.Combine(d.FolderName, "RustyLlama"); };
        var row = new DockPanel(); DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse); row.Children.Add(folder); panel.Children.Add(row);
        panel.Children.Add(Muted("Your settings, chats and models are stored separately and are kept when you update or uninstall."));
        foreach (var box in new[] { startMenu, desktop, startup, launch })
        { box.Style = (Style)Application.Current.Resources["SettingSwitch"]; box.Margin = new(0, box == startMenu ? 20 : 0, 0, 12); panel.Children.Add(box); }
        return panel;
    }
    private FrameworkElement Runtimes()
    {
        var panel = new StackPanel();
        var gpus = RuntimeCatalog.DetectGpus();
        panel.Children.Add(new TextBlock { Text = gpus.Count > 0 ? "Graphics: " + string.Join(", ", gpus) : "No dedicated graphics adapter was detected.", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) });
        var installed = RuntimeInstaller.Installed(runtimeRoot);
        string Describe(RuntimeOffer o) => o.Title + " · " + (installed.Any(r => r.Id == o.Id && r.Version == o.Version) ? "already installed ✓" : $"{o.Bytes / 1_000_000d:0} MB download");
        var texts = RuntimeCatalog.Offers.Where(o => o.Kind == "text").ToList();
        textRuntime.ItemsSource = texts.Select(Describe).Append("Don't install a text runtime now").ToList();
        textRuntime.SelectedIndex = Math.Max(0, texts.FindIndex(o => o.Id == RuntimeCatalog.RecommendedText(gpus)));
        var images = RuntimeCatalog.Offers.Where(o => o.Kind == "image").ToList();
        imageRuntime.ItemsSource = images.Select(Describe).ToList(); imageRuntime.SelectedIndex = Math.Max(0, images.FindIndex(o => o.Id == RuntimeCatalog.RecommendedImage(gpus)));
        imageRuntime.IsEnabled = false; wantImages.Click += (_, _) => imageRuntime.IsEnabled = wantImages.IsChecked == true;
        var web = WebView2Runtime.InstalledVersion();
        webView.IsChecked = web is null; webView.IsEnabled = web is null; if (web is not null) webView.Content = "Microsoft Edge WebView2 Runtime is already installed (" + web + ")";
        wantImages.Style = webView.Style = (Style)Application.Current.Resources["SettingSwitch"];
        panel.Children.Add(new TextBlock { Text = "Text runtime (chat and coding)", Margin = new(0, 0, 0, 6) }); panel.Children.Add(textRuntime);
        panel.Children.Add(wantImages); panel.Children.Add(imageRuntime); panel.Children.Add(webView);
        panel.Children.Add(Muted("Runtimes come from the official llama.cpp and stable-diffusion.cpp releases on GitHub and are checked against pinned SHA-256 hashes. WebView2 comes from Microsoft and must carry Microsoft's signature. Vulkan works on AMD, NVIDIA and Intel graphics; CUDA and ROCm builds are much larger.", 16));
        return panel; // the page host scrolls
    }
    private FrameworkElement Installing() { var p = new StackPanel(); p.Children.Add(status); p.Children.Add(bar); p.Children.Add(log); return p; }
    private FrameworkElement Done() { var p = new StackPanel(); p.Children.Add(doneText); return p; }
    private void Go(Page target)
    {
        page = target;
        foreach (var (key, element) in pages) element.Visibility = key == target ? Visibility.Visible : Visibility.Collapsed;
        (heading.Text, intro.Text) = target switch
        {
            Page.Welcome => ("Install RustyLlama " + AppVersion.Current, "A lightweight Windows app for running AI models privately on this PC."),
            Page.Options => ("Where and how", "Choose the install folder and shortcuts."),
            Page.Runtimes => ("Runtimes", "A runtime is the program that runs models. Setup can download and install them now, or you can do it later from the app."),
            Page.Installing => ("Installing", "This can take a few minutes while runtimes download."),
            _ => ("All set", ""),
        };
        back.Visibility = target is Page.Options or Page.Runtimes ? Visibility.Visible : Visibility.Hidden;
        next.Content = target switch { Page.Welcome => "Get started", Page.Runtimes => "Install", Page.Done => "Finish", _ => "Next" };
        next.IsEnabled = target != Page.Installing; cancel.Visibility = target == Page.Done ? Visibility.Hidden : Visibility.Visible;
    }
    /// <summary>Next is an async void click handler: an error none of the steps expected shows a message instead of closing setup.</summary>
    private async Task NextSafelyAsync()
    {
        try { await NextAsync(); }
        catch (Exception ex) { SetupApp.ShowUnexpected(this, ex); }
    }
    private async Task NextAsync()
    {
        switch (page)
        {
            case Page.Welcome: Go(Page.Options); break;
            case Page.Options:
                var path = folder.Text.Trim();
                if (install.ExistingFolder() is { } existing && !string.Equals(Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar), existing, StringComparison.OrdinalIgnoreCase)) { MessageBox.Show(this, "An installed copy already exists. Upgrade it in its current folder.", "Install folder"); return; }
                if (!Installation.IsSafeTarget(path)) { MessageBox.Show(this, "Choose a dedicated folder for RustyLlama (for example " + Installation.DefaultFolder + ").", "Install folder"); return; }
                if (!Installation.IsEmptyOrExistingInstall(Path.GetFullPath(path))) { MessageBox.Show(this, "That folder already has other files in it. Choose an empty folder or an existing RustyLlama folder (for example " + Installation.DefaultFolder + ").", "Install folder"); return; }
                Go(Page.Runtimes); break;
            case Page.Runtimes: Go(Page.Installing); await InstallAsync(); break;
            case Page.Done:
                if (launch.IsChecked == true && uiTestFolder is null && File.Exists(Path.Combine(installedFolder, "RustyLlama.exe")))
                    Process.Start(new ProcessStartInfo(Path.Combine(installedFolder, "RustyLlama.exe")) { UseShellExecute = false, WorkingDirectory = installedFolder })?.Dispose();
                Close(); break;
        }
    }
    private void Log(string line) { log.AppendText(line + Environment.NewLine); log.ScrollToEnd(); status.Text = line; }
    private Stream? Payload() => payloadOverride is not null ? File.OpenRead(payloadOverride) : typeof(SetupWindow).Assembly.GetManifestResourceStream("RustyLlama-app.zip");
    /// <summary>True while a RustyLlama.exe inside <paramref name="target"/> is running. Sibling folders that only share its name's start don't count.</summary>
    private static bool IsRunningFrom(string target)
    {
        var root = target.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        bool found = false;
        foreach (var p in Process.GetProcessesByName("RustyLlama"))
            using (p)
            {
                try { found |= p.MainModule?.FileName is { } f && f.StartsWith(root, StringComparison.OrdinalIgnoreCase); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        return found;
    }
    /// <summary>What to show for a failed optional step. A timeout surfaces as a cancellation, which reads as if the user had cancelled.</summary>
    private static string Reason(Exception ex) => ex is OperationCanceledException ? "the download stopped responding (timed out)" : ex.Message;
    /// <summary>Runs an install step that must not stop setup once the app files are in place (shortcuts, registry entries).</summary>
    private static void Optional(List<string> problems, string what, Action step)
    {
        try { step(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { problems.Add(what + ": " + ex.Message); }
    }
    private async Task InstallAsync()
    {
        using var setupLock = QuietUpdate.NewSetupMutex(true, out var setupCreated);
        if (!setupCreated)
        {
            Log("Another RustyLlama setup is already running. Close it and try again.");
            Go(Page.Runtimes);
            return;
        }
        var cts = work = new CancellationTokenSource();
        var target = Path.GetFullPath(folder.Text.Trim());
        var temp = Path.Combine(Path.GetTempPath(), "RustyLlama-setup-" + Guid.NewGuid().ToString("N"));
        var problems = new List<string>();
        try
        {
            if (install.ExistingFolder() is { } existing && !string.Equals(target.TrimEnd(Path.DirectorySeparatorChar), existing, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("An installed copy already exists. Upgrade it in its current folder.");
            while (IsRunningFrom(target))
                if (MessageBox.Show(this, "RustyLlama is running from " + target + ".\n\nChoose Exit and stop model from its tray menu, then press OK. Press Cancel to stop setup.", "Close RustyLlama", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
                { cts.Cancel(); cts.Token.ThrowIfCancellationRequested(); }
            Directory.CreateDirectory(temp);
            Log("Unpacking RustyLlama " + AppVersion.Current + "…"); bar.Value = 5;
            var zip = Path.Combine(temp, "app.zip");
            await using (var payload = Payload() ?? throw new InvalidOperationException("This setup file does not contain the app. Download RustyLlama-Setup again from the releases page."))
            await using (var output = File.Create(zip)) await payload.CopyToAsync(output, cts.Token);
            await Task.Run(() => Installation.InstallFiles(zip, target, temp), cts.Token);
            installedFolder = target; bar.Value = 25;
            Log("Adding shortcuts and the Installed apps entry…");
            long bytes = await Task.Run(() => Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length));
            // The app files are in place: a shortcut or registry failure is reported at the end instead of stopping setup.
            Optional(problems, "Installed apps entry", () => install.Register(target, bytes));
            Optional(problems, "Shortcuts", () => install.CreateShortcuts(target, startMenu.IsChecked == true, desktop.IsChecked == true));
            Optional(problems, "Start with Windows", () => install.SetStartWithWindows(target, startup.IsChecked == true));
            bar.Value = 30;
            if (webView.IsChecked == true && webView.IsEnabled && uiTestFolder is null)
            {
                try { await WebView2Runtime.InstallAsync(temp, new Progress<string>(Log), cts.Token); Log("Microsoft WebView2 Runtime is ready."); }
                // Anything but the user's own Cancel (a timeout included) is a failed optional part, not a cancelled setup.
                catch (Exception ex) when (!cts.IsCancellationRequested) { problems.Add("WebView2: " + Reason(ex)); Log("WebView2 could not be installed: " + Reason(ex)); }
            }
            var texts = RuntimeCatalog.Offers.Where(o => o.Kind == "text").ToList();
            var images = RuntimeCatalog.Offers.Where(o => o.Kind == "image").ToList();
            var chosen = new List<RuntimeOffer>();
            if (textRuntime.SelectedIndex >= 0 && textRuntime.SelectedIndex < texts.Count) chosen.Add(texts[textRuntime.SelectedIndex]);
            if (wantImages.IsChecked == true && imageRuntime.SelectedIndex >= 0 && imageRuntime.SelectedIndex < images.Count) chosen.Add(images[imageRuntime.SelectedIndex]);
            string? text = null, textBackend = null, image = null, imageBackend = null;
            try
            {
                using var runtimes = new RuntimeInstaller();
                for (int i = 0; i < chosen.Count; i++)
                {
                    var offer = chosen[i];
                    try
                    {
                        // Each runtime gets its own share of 30-95%, so the bar never jumps back when the next one starts.
                        double start = 30 + 65d * i / chosen.Count, share = 65d / chosen.Count;
                        var progress = new Progress<DownloadProgress>(p => { bar.Value = start + p.Percent * share / 100; status.Text = $"{p.Stage} · {p.Percent:0}% · {p.Received / 1_000_000d:0} / {p.Total / 1_000_000d:0} MB"; });
                        Log("Installing " + offer.Title + "…");
                        var r = await runtimes.InstallAsync(offer, runtimeRoot, progress, cts.Token);
                        if (offer.Kind == "text") (text, textBackend) = (r.Executable, offer.Backend); else (image, imageBackend) = (r.Executable, offer.Backend);
                        Log(offer.Title + " installed and verified.");
                    }
                    // One optional runtime failing (or timing out) never turns an installed app into "could not be installed".
                    catch (Exception ex) when (!cts.IsCancellationRequested)
                    { problems.Add(offer.Title + ": " + Reason(ex)); Log(offer.Title + " failed: " + Reason(ex)); }
                }
            }
            finally
            {
                // Hand over what did install, even when a later runtime failed or the user cancelled.
                if (text is not null || image is not null)
                    Optional(problems, "Runtime settings", () => new SetupHandoff(text, textBackend, image, imageBackend).Write(dataFolder));
            }
            bar.Value = 100;
            doneText.Text = "RustyLlama " + AppVersion.Current + " is installed in " + target + "." +
                (problems.Count == 0 ? "" : "\n\nSome optional parts could not be installed. You can add them later from Settings > Open setup wizard:\n• " + string.Join("\n• ", problems)) +
                "\n\nThe first time it opens, RustyLlama walks you through a short setup to pick a look and a first model. Uninstall any time from Windows Settings > Apps > Installed apps.";
            Go(Page.Done);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        { Log("Setup was cancelled."); doneText.Text = installedFolder.Length > 0 ? "Setup stopped after installing the app files. Run setup again to finish." : "Setup was cancelled. Nothing was installed."; launch.IsChecked = false; Go(Page.Done); }
        catch (Exception ex)
        {
            Log("Setup failed: " + Reason(ex));
            doneText.Text = installedFolder.Length > 0
                ? "Setup stopped after installing the app files:\n" + Reason(ex) + "\n\nRun setup again to finish."
                : "RustyLlama could not be installed:\n" + Reason(ex) + "\n\nNo app files were changed.";
            launch.IsChecked = false; Go(Page.Done);
        }
        finally { work = null; cts.Dispose(); try { Directory.Delete(temp, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

#if UI_TESTS
    /// <summary>--ui-test &lt;folder&gt;: walks every page, installs the payload into the folder (no runtimes), saves page snapshots and a result file.</summary>
    private async Task RunUiTestAsync()
    {
        var result = Path.Combine(uiTestFolder!, "setup-ui-result.txt");
        try
        {
            void Snap(string name)
            {
                UpdateLayout(); var c = (FrameworkElement)Content;
                var v = new DrawingVisual(); using (var dc = v.RenderOpen()) { dc.DrawRectangle(Background, null, new Rect(0, 0, c.ActualWidth, c.ActualHeight)); dc.DrawRectangle(new VisualBrush(c), null, new Rect(0, 0, c.ActualWidth, c.ActualHeight)); }
                var b = new System.Windows.Media.Imaging.RenderTargetBitmap((int)c.ActualWidth, (int)c.ActualHeight, 96, 96, PixelFormats.Pbgra32); b.Render(v);
                var e = new System.Windows.Media.Imaging.PngBitmapEncoder(); e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b)); using var f = File.Create(Path.Combine(uiTestFolder!, "setup-" + name + ".png")); e.Save(f);
            }
            await Task.Delay(200); Snap("1-welcome"); await NextAsync(); await Task.Delay(50); Snap("2-options");
            await NextAsync(); textRuntime.SelectedIndex = textRuntime.Items.Count - 1; await Task.Delay(50); Snap("3-runtimes");
            await NextAsync(); await Task.Delay(50); Snap("4-done");
            var exe = Path.Combine(installedFolder, "RustyLlama.exe");
            if (page != Page.Done || !File.Exists(exe) || install.ExistingFolder() != installedFolder || !File.Exists(install.StartMenuShortcut)) throw new InvalidOperationException("Install did not complete: " + log.Text);
            install.Uninstall(installedFolder, Path.Combine(uiTestFolder!, "trash"));
            if (Directory.Exists(installedFolder) || install.ExistingFolder() is not null) throw new InvalidOperationException("Uninstall did not clean up.");
            File.WriteAllText(result, "PASS: setup pages, install, shortcuts, registration and uninstall (test keys, no runtimes).");
        }
        catch (Exception ex) { File.WriteAllText(result, "FAIL: " + ex); }
        finally { Registry.CurrentUser.DeleteSubKeyTree(@"Software\RustyLlama-Tests", false); Close(); }
    }
#endif
}
