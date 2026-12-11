using Microsoft.Win32;
namespace RustyLlama;

internal sealed class ModelAdvisorWindow : DialogWindow
{
    private readonly ComboBox models = new(), adapters = new(), contexts = new();
    private readonly TextBlock hardwareText = new() { Text = "Reading this PC's hardware…", TextWrapping = TextWrapping.Wrap }, advice = new() { TextWrapping = TextWrapping.Wrap }, localText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CancellationTokenSource lifetime = new();
    private readonly Button browse = new() { Content = "Inspect a GGUF file…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 12, 0, 0) };
    private HardwareSnapshot hardware = new(null, null, []);
    private GgufInfo? local;
    private bool ready;
    internal ModelAdvisorWindow(App app, ModelOffer? selected = null) : base("Model advisor", 780, 710)
    {
        var layout = new Grid { Margin = new(22) }; layout.RowDefinitions.Add(new()); layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var panel = new StackPanel(); layout.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(Heading("Model advisor")); panel.Children.Add(Muted("Check whether a text model fits this PC before a large download.", 8)); panel.Children.Add(hardwareText);
        Labeled(panel, "GPU to consider (doesn't change runtime settings)", adapters);
        models.ItemsSource = ModelCatalog.Offers.Where(m => m.Kind == "Text").Concat(selected?.Kind == "Text" ? new[] { selected } : []).Distinct().ToArray(); models.SelectedItem = selected?.Kind == "Text" ? selected : models.Items.Cast<ModelOffer>().FirstOrDefault(); Labeled(panel, "Catalog model and quantization", models);
        panel.Children.Add(browse); panel.Children.Add(localText);
        var catalog = new Button { Content = "Use catalog selection", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 8, 0, 0) }; panel.Children.Add(catalog);
        contexts.ItemsSource = new[] { 1024, 2048, 4096, 8192, 16384, 32768 }; contexts.SelectedItem = 4096; Labeled(panel, "Context to estimate", contexts);
        panel.Children.Add(advice); advice.Margin = new(0, 14, 8, 16);
        panel.Children.Add(Muted("These are deliberately approximate text-model estimates, not a GPU compatibility test or an image-pipeline estimate. No model is loaded, downloaded or changed. Select a smaller file/quantization in the catalog or guided setup if capacity is tight; run its explicit setup test before relying on the profile."));
        var footer = Footer(null); Grid.SetRow(footer, 1); layout.Children.Add(footer); Content = layout;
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
