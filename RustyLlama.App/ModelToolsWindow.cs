using System.Diagnostics;
namespace RustyLlama;

internal sealed class ModelToolsWindow : Window
{
    private readonly App app;
    private readonly StackPanel panel = new() { Margin = new(20) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 10) };
    private readonly List<Button> actions = [];
    private CancellationTokenSource? cancellation;
    private bool busy, closing, ownsTest;
    private IReadOnlyList<StoredModel> inventory = [];
    internal ModelToolsWindow(App app, bool storage)
    {
        this.app = app; Title = storage ? "Model storage" : "Compare local models";
        void ServerChanged() { if (app.Server.GamingMode) _ = Dispatcher.BeginInvoke(() => cancellation?.Cancel()); }
        app.Server.Changed += ServerChanged; Closed += (_, _) => app.Server.Changed -= ServerChanged;
        Width = 820; Height = 720; MinWidth = 540; MinHeight = 460; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "TextBrush"); SetResourceReference(FontFamilyProperty, "UiFontFamily"); FontSize = 14;
        var grid = new Grid(); grid.RowDefinitions.Add(new()); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var footer = new StackPanel { Margin = new(20, 0, 20, 12) }; footer.Children.Add(status);
        var cancel = new Button { Content = "Cancel / close", HorizontalAlignment = HorizontalAlignment.Left }; footer.Children.Add(cancel); Grid.SetRow(footer, 1); grid.Children.Add(footer); Content = grid;
        cancel.Click += async (_, _) => { if (busy) { closing = true; cancellation?.Cancel(); if (ownsTest) await app.Server.StopAsync(); } else Close(); };
        Closing += async (_, e) => { if (busy) { e.Cancel = true; closing = true; cancellation?.Cancel(); if (ownsTest) await app.Server.StopAsync(); } };
        if (storage) BuildStorage(); else BuildComparison();
    }
    private void Text(string value) => panel.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 12) });
    private void Action(string label, Func<CancellationToken, Task> action)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 6, 0, 6) }; panel.Children.Add(button); actions.Add(button);
        button.Click += async (_, _) => {
            if (busy) return; busy = true; cancellation = new(TimeSpan.FromMinutes(30)); foreach (var b in actions) b.IsEnabled = false;
            try { status.Text = "Working..."; await action(cancellation.Token); }
            catch (OperationCanceledException) { status.Text = "Cancelled."; }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or System.Net.Http.HttpRequestException or System.Text.Json.JsonException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or FormatException)
            { status.Text = ex is System.Net.Http.HttpRequestException ? "Local engine connection failed. Check its server and model." : ex.Message; }
            finally { cancellation.Dispose(); cancellation = null; busy = false; foreach (var b in actions) b.IsEnabled = true; if (closing) Close(); }
        };
    }
    private IEnumerable<string> References() => app.Settings.Profiles.Select(p => p.Model).Concat(new[] { app.Server.ActiveProfile?.Model ?? "", app.Settings.Image.Model, app.Settings.Image.Encoder, app.Settings.Image.Vae });
    private void BuildStorage()
    {
        Text("Manage the configured download folder. Only model files directly inside this folder are listed. Profile-referenced files are protected. External engine libraries and nested folders are managed in their host applications.");
        var root = new TextBox { Text = app.Settings.DownloadFolder, IsReadOnly = true }; panel.Children.Add(root);
        var list = new ListBox { MinHeight = 140, MaxHeight = 300 }; panel.Children.Add(list);
        void Refresh() { inventory = ModelStorage.Scan(root.Text, References()); list.ItemsSource = inventory; status.Text = $"{inventory.Count} models | {inventory.Sum(e => e.Bytes) / 1_000_000_000d:0.00} GB. No files are removed automatically."; }
        Action("Refresh storage", _ => { Refresh(); return Task.CompletedTask; });
        Action("Check duplicate content (reads model files)", async token => { inventory = await ModelStorage.FindDuplicatesAsync(root.Text, inventory, token); list.ItemsSource = inventory; status.Text = "Duplicate check complete. Only SHA-256 matches are labeled; no files were deleted."; });
        Action("Delete selected unreferenced model", _ => {
            if (app.Server.IsBusy || app.Server.ImageBusy) throw new InvalidOperationException("Wait for model startup or image generation before deleting files.");
            if (list.SelectedItem is not StoredModel entry) throw new ArgumentException("Select a model first.");
            if (entry.Referenced) throw new IOException("Remove this model's profile references before deleting it.");
            if (MessageBox.Show(this, "Permanently delete this model file?\n" + entry.Path + "\nIt will need downloading again.", "Delete model", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                ModelStorage.DeleteUnreferenced(root.Text, entry, References());
            Refresh(); return Task.CompletedTask;
        });
        Action("Discard retained model downloads", _ => {
            var folder = ModelStorage.ValidateRoot(root.Text);
            if (!Directory.Exists(folder)) return Task.CompletedTask;
            if (Directory.EnumerateFiles(folder, "*.download.lock").Any()) throw new IOException("A model download is active. Finish or cancel it first.");
            if (MessageBox.Show(this, "Discard retained model download parts in this folder? Finished models remain installed.", "Discard downloads", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return Task.CompletedTask;
            foreach (var file in Directory.EnumerateFiles(folder, "*.partial"))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 || !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(file), @"\.(gguf|safetensors)\.[a-f0-9]{16,32}\.partial$")) continue;
                using (var handle = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                var journal = file + ".resume.json"; if (File.Exists(journal) && (File.GetAttributes(journal) & FileAttributes.ReparsePoint) == 0) File.Delete(journal);
            }
            status.Text = "Retained model downloads discarded."; return Task.CompletedTask;
        });
        try { Refresh(); } catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { status.Text = ex.Message; }
    }
    private sealed record Target(string Label, ModelProfile? Managed, LocalEngineProfile? External) { public override string ToString() => Label; }
    private void BuildComparison()
    {
        Text("Run the same prompt sequentially on two local chat models. This stops RustyLlama's managed model before testing and leaves it stopped afterward. Other host services stay under your control; unload unused models there to avoid memory pressure. Results stay in this window/session and never call a cloud API. Use the same host context settings for a fair comparison.");
        var targets = app.Settings.Profiles.Select(p => new Target(p.Name + " (managed)", p, null)).Concat(new LocalEngineStore(app.Store.LocalFolder).Load().Select(p => new Target(p.Label, null, p))).ToList();
        var a = new ComboBox { ItemsSource = targets, SelectedIndex = targets.Count > 0 ? 0 : -1 }; var b = new ComboBox { ItemsSource = targets, SelectedIndex = targets.Count > 1 ? 1 : -1 }; panel.Children.Add(a); panel.Children.Add(b);
        var prompt = new TextBox { Text = "Write a C# function that adds two integers. Include one usage example.", AcceptsReturn = true, MinHeight = 80, MaxLength = 4000, TextWrapping = TextWrapping.Wrap }; panel.Children.Add(prompt);
        var results = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 160, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Action("Run comparison", async token => {
            if (app.Server.GamingMode || app.Server.IsBusy || app.Server.ImageBusy) throw new InvalidOperationException("Turn off Gaming mode and wait for active work before comparing models.");
            if (a.SelectedItem is not Target first || b.SelectedItem is not Target second || first == second || string.IsNullOrWhiteSpace(prompt.Text)) throw new ArgumentException("Choose two different models and enter a prompt.");
            if (MessageBox.Show(this, "Run this prompt on both models and stop RustyLlama's managed model? External services will not be unloaded.", "Compare models", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            var input = prompt.Text; results.Clear(); await app.Server.StopAsync();
            foreach (var target in new[] { first, second })
            {
                token.ThrowIfCancellationRequested(); status.Text = "Testing " + target.Label; EngineMeasurement? measurement = null; var clock = Stopwatch.StartNew();
                try
                {
                    IChatBackend backend;
                    if (target.Managed is ModelProfile profile) { ownsTest = true; await app.Server.StartAsync(profile); token.ThrowIfCancellationRequested(); backend = new LocalChatBackend(app.Server); }
                    else backend = new ExternalChatBackend(target.External!, measured: m => measurement = m);
                    clock.Restart(); var reply = await backend.StreamAsync("Answer the user's request concisely.", [new("user", input)], new(), new Progress<string>(_ => {}), token);
                    var sample = reply.Text[..Math.Min(reply.Text.Length, 2000)];
                    var native = target.Managed is not null ? app.Server.Performance.Entries.LastOrDefault() : null;
                    var rate = measurement?.TokensPerSecond ?? native?.TokensPerSecond;
                    results.AppendText(target.Label + "\n" + (rate is double speed ? $"{speed:0.0} tok/s" + (native?.Sampled == true ? " (observed)" : "") : "Decode speed unavailable") + $" | {clock.Elapsed.TotalSeconds:0.00}s" + (native?.ProcessRamBytes is long ram ? $" | RAM {ram / 1048576d:0} MB" : " | RAM unavailable") + "\n" + (measurement?.Compute ?? native?.Compute) + "\n" + sample + "\n\n");
                }
                finally { if (ownsTest) { await app.Server.StopAsync(); ownsTest = false; } }
            }
            status.Text = "Comparison complete. Review correctness as well as speed. Start your preferred managed model when ready.";
        });
        panel.Children.Add(results);
    }
}
