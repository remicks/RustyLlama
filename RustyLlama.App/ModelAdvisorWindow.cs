using Microsoft.Win32;
namespace RustyLlama;

internal sealed class ModelAdvisorWindow : Window
{
    private readonly ComboBox models = new(), adapters = new(), contexts = new();
    private readonly TextBlock hardwareText = new() { Text = "Reading Windows hardware capacities...", TextWrapping = TextWrapping.Wrap }, advice = new() { TextWrapping = TextWrapping.Wrap }, localText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CancellationTokenSource lifetime = new();
    private readonly Button browse = new() { Content = "Inspect a local GGUF", HorizontalAlignment = HorizontalAlignment.Left };
    private HardwareSnapshot hardware = new(null, null, []);
    private GgufInfo? local;
    private bool ready;
    internal ModelAdvisorWindow(App app, ModelOffer? selected = null)
    {
        Title = "Hardware-aware text model advisor"; Width = 780; Height = 710; MinWidth = 520; MinHeight = 460; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "TextBrush"); SetResourceReference(FontFamilyProperty, "UiFontFamily"); FontSize = 14;
        System.Windows.Automation.AutomationProperties.SetName(models, "Catalog text model and quantization");
        System.Windows.Automation.AutomationProperties.SetName(adapters, "GPU dedicated capacity to consider");
        System.Windows.Automation.AutomationProperties.SetName(contexts, "Context length to estimate");
        var layout = new Grid { Margin = new(22) }; layout.RowDefinitions.Add(new()); layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var panel = new StackPanel(); layout.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        void Text(string value) => panel.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 8) });
        Text("Choose a text model before spending time on a large download"); panel.Children.Add(hardwareText);
        Text("GPU capacity to consider (selection does not change runtime settings)"); panel.Children.Add(adapters);
        Text("Catalog model / quantization"); models.ItemsSource = ModelCatalog.Offers.Where(m => m.Kind == "Text").Concat(selected?.Kind == "Text" ? new[] { selected } : []).Distinct().ToArray(); models.SelectedItem = selected?.Kind == "Text" ? selected : models.Items.Cast<ModelOffer>().FirstOrDefault(); panel.Children.Add(models);
        panel.Children.Add(browse); panel.Children.Add(localText);
        var catalog = new Button { Content = "Use catalog selection", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 8, 0, 0) }; panel.Children.Add(catalog);
        Text("Context to estimate"); contexts.ItemsSource = new[] { 1024, 2048, 4096, 8192, 16384, 32768 }; contexts.SelectedItem = 4096; panel.Children.Add(contexts);
        panel.Children.Add(advice); advice.Margin = new(0, 14, 8, 16);
        Text("These are deliberately approximate text-model estimates, not a GPU compatibility test or an image-pipeline estimate. No model is loaded, downloaded or changed. Select a smaller file/quantization in the catalog or guided setup if capacity is tight; run its explicit setup test before relying on the profile.");
        var done = new Button { Content = "Close advisor", HorizontalAlignment = HorizontalAlignment.Left }; done.Click += (_, _) => Close(); Grid.SetRow(done, 1); layout.Children.Add(done); Content = layout;
        adapters.SelectionChanged += (_, _) => Refresh(); contexts.SelectionChanged += (_, _) => Refresh(); models.SelectionChanged += (_, _) => { local = null; localText.Text = ""; Refresh(); };
        catalog.Click += (_, _) => { local = null; models.IsEnabled = true; localText.Text = ""; Refresh(); };
        browse.Click += async (_, _) => {
            var picker = new OpenFileDialog { Filter = "GGUF text models|*.gguf", CheckFileExists = true };
            if (picker.ShowDialog(this) != true) return;
            browse.IsEnabled = false;
            try { local = await GgufInspector.ReadAsync(picker.FileName, lifetime.Token); if (lifetime.IsCancellationRequested) return; localText.Text = local.ToString(); models.IsEnabled = false; Refresh(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { advice.Text = "Could not inspect that GGUF. " + ex.Message; }
            finally { browse.IsEnabled = true; }
        };
        Loaded += async (_, _) => {
            try { hardware = await Task.Run(HardwareInfo.Capture, lifetime.Token); if (lifetime.IsCancellationRequested) return;
                hardwareText.Text = $"System RAM: {Size(hardware.TotalRamBytes)} total; {Size(hardware.AvailableRamBytes)} currently available. GPU figures are dedicated capacity, not unused memory.";
                adapters.ItemsSource = hardware.Gpus; adapters.SelectedIndex = hardware.Gpus.Count > 0 ? 0 : -1; ready = true; Refresh();
            } catch (OperationCanceledException) { }
        };
        Closed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
    }
    private static string Size(long? bytes) => bytes is > 0 ? $"{bytes / 1073741824d:0.#} GiB" : "unavailable";
    private void Refresh()
    {
        if (!ready || contexts.SelectedItem is not int context || models.SelectedItem is not ModelOffer model) return;
        var result = ModelAdvisor.Assess(local?.Bytes ?? model.Bytes, hardware, adapters.SelectedItem as GpuCapacity, context);
        if (local?.TrainedContext is >= 512 and <= 131072) result = result with { RecommendedContext = Math.Min(result.RecommendedContext, (int)local.TrainedContext.Value) };
        advice.Text = (local?.Name ?? model.Name) + "\n" + result.Summary;
        if (local?.TrainedContext is long trained && context > trained) advice.Text += "\nThe selected estimate exceeds the model's trained context. Use a lower context unless the runtime explicitly supports an appropriate extension.";
    }
}
