namespace RustyLlama;

/// <summary>Your models › Edit profile › Advanced llama.cpp options (see <see cref="LlamaOptions"/>).</summary>
public partial class MainWindow
{
    private sealed record OptionChoice(string Label, string Value);
    private static readonly OptionChoice[] GpuLayerChoices =
        [new("All layers on the GPU (default)", "all"), new("Automatic fit to free VRAM", "auto"), new("Custom number of layers", "custom")];
    private static readonly OptionChoice[] FlashAttentionChoices = [new("Automatic (default)", "auto"), new("On", "on"), new("Off", "off")];
    private static readonly OptionChoice[] KvCacheChoices =
        [new("f16 · full precision (default)", "f16"), new("q8_0 · 8-bit, about half the memory", "q8_0"), new("q4_0 · 4-bit, about a quarter", "q4_0")];

    private void InitializeAdvancedEditor()
    {
        GpuLayersPicker.ItemsSource = GpuLayerChoices; FlashAttentionPicker.ItemsSource = FlashAttentionChoices; KvCachePicker.ItemsSource = KvCacheChoices;
        ExtraArgsHelp.Text = string.Join("  ", LlamaOptions.AllowedFlags);
        RuntimePicker.SelectionChanged += (_, _) => UpdateAdvancedAvailability();
    }
    private void LoadAdvanced(ModelProfile p)
    {
        var custom = !LlamaOptions.GpuLayerModes.Contains(p.GpuLayers);
        GpuLayersPicker.SelectedItem = GpuLayerChoices.First(c => c.Value == (custom ? "custom" : p.GpuLayers));
        GpuLayersCount.Text = custom ? p.GpuLayers : "";
        FlashAttentionPicker.SelectedItem = FlashAttentionChoices.FirstOrDefault(c => c.Value == p.FlashAttention) ?? FlashAttentionChoices[0];
        KvCachePicker.SelectedItem = KvCacheChoices.FirstOrDefault(c => c.Value == p.KvCacheType) ?? KvCacheChoices[0];
        ThreadsBox.Text = p.Threads > 0 ? p.Threads.ToString() : "";
        MoeLayersBox.Text = p.CpuMoeLayers > 0 ? p.CpuMoeLayers.ToString() : "";
        ExtraArgsBox.Text = p.ExtraArguments;
        // A profile that already uses advanced options shows them; others keep the section folded.
        SetAdvancedOpen(LlamaOptions.HasAdvanced(p));
        UpdateAdvancedAvailability();
        ArgumentPreview.Text = PreviewArguments(p);
    }
    /// <summary>Copies the advanced fields into <paramref name="p"/>; <see cref="ModelProfile.Validate"/> checks the values.</summary>
    private void ReadAdvanced(ModelProfile p)
    {
        static int Number(string text, string what)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            return int.TryParse(text.Trim(), out var n) ? n : throw new ArgumentException(what + " must be a whole number or blank.");
        }
        var layers = (GpuLayersPicker.SelectedItem as OptionChoice)?.Value ?? "all";
        if (layers == "custom")
        {
            if (!int.TryParse(GpuLayersCount.Text.Trim(), out var count)) throw new ArgumentException("Enter how many layers to put on the GPU (0–999).");
            layers = count.ToString();
        }
        p.GpuLayers = layers;
        p.FlashAttention = (FlashAttentionPicker.SelectedItem as OptionChoice)?.Value ?? "auto";
        p.KvCacheType = (KvCachePicker.SelectedItem as OptionChoice)?.Value ?? "f16";
        p.Threads = Number(ThreadsBox.Text, "CPU threads");
        p.CpuMoeLayers = Number(MoeLayersBox.Text, "MoE layers on the CPU");
        p.ExtraArguments = ExtraArgsBox.Text.Trim();
    }
    private void AdvancedChanged(object sender, SelectionChangedEventArgs e)
    {
        var custom = (GpuLayersPicker.SelectedItem as OptionChoice)?.Value == "custom";
        GpuLayersCount.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (custom && GpuLayersCount.Text.Length == 0) GpuLayersCount.Text = "20";
    }
    private void AdvancedToggleClick(object sender, RoutedEventArgs e) => SetAdvancedOpen(AdvancedPanel.Visibility != Visibility.Visible);
    private void SetAdvancedOpen(bool open)
    {
        AdvancedPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        AdvancedGlyph.Text = open ? "" : "";
        System.Windows.Automation.AutomationProperties.SetName(AdvancedToggle, open ? "Hide advanced llama.cpp options" : "Show advanced llama.cpp options");
    }
    /// <summary>llamafile has its own flags; the options stay visible but can't be edited, so nothing is silently ignored.</summary>
    private void UpdateAdvancedAvailability()
    {
        var llama = RuntimePicker.SelectedItem as string != "llamafile";
        foreach (var control in new Control[] { GpuLayersPicker, GpuLayersCount, FlashAttentionPicker, KvCachePicker, ThreadsBox, MoeLayersBox, ExtraArgsBox }) control.IsEnabled = llama;
        AdvancedNote.Text = llama
            ? "For the llama.cpp runtime. Leave these at their defaults unless a model doesn't fit or runs slowly; defaults add nothing to the command line."
            : "These options need the llama.cpp runtime. llamafile profiles always start with their defaults.";
    }
    /// <summary>The saved profile's command line, with the session key shown only as a placeholder.</summary>
    private static string PreviewArguments(ModelProfile p)
    {
        try
        {
            var info = ModelServer.BuildStartInfo(p, "<session key>", "<session key file>");
            return Path.GetFileName(p.Executable) + " " + string.Join(" ", info.ArgumentList.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));
        }
        catch (ArgumentException ex) { return "Can't build the command line yet: " + ex.Message; }
    }
}

#if UI_TESTS
public partial class MainWindow
{
    /// <summary>UI test: advanced options round-trip through the editor, refuse disallowed arguments and follow the runtime.</summary>
    private async Task RunProfileEditorTestAsync(string exe, string model)
    {
        var previous = Selected?.Id ?? "";
        var profile = new ModelProfile { Name = "Advanced options UI test", Executable = exe, Model = model, Acceleration = "Vulkan" };
        app.Settings.Profiles.Add(profile); RefreshModels(profile.Id);
        await NavigateAsync("Models"); await Task.Delay(50);
        try
        {
            if (AdvancedPanel.IsVisible) throw new InvalidOperationException("Advanced options should start folded for a default profile.");
            AdvancedToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            GpuLayersPicker.SelectedItem = GpuLayerChoices[1]; KvCachePicker.SelectedItem = KvCacheChoices[1]; ThreadsBox.Text = "6"; ExtraArgsBox.Text = "-lm mlock -ub 1024";
            SaveProfileClick(this, new RoutedEventArgs()); await Task.Delay(50);
            var saved = app.Store.Load().Profiles.First(p => p.Id == profile.Id);
            if (saved.GpuLayers != "auto" || saved.KvCacheType != "q8_0" || saved.Threads != 6 || saved.ExtraArguments != "-lm mlock -ub 1024" || !AdvancedPanel.IsVisible
                || !ArgumentPreview.Text.Contains("-ngl auto") || !ArgumentPreview.Text.Contains("-ctk q8_0 -ctv q8_0") || !ArgumentPreview.Text.Contains("<session key file>"))
                throw new InvalidOperationException("Advanced options did not save: " + ProfileStatus.Text + " | " + ArgumentPreview.Text);
            SaveUiSnapshot("profile-advanced.png", AdvancedPanel);
            ExtraArgsBox.Text = "--host 0.0.0.0"; SaveProfileClick(this, new RoutedEventArgs());
            if (!ProfileStatus.Text.Contains("isn't allowed") || app.Store.Load().Profiles.First(p => p.Id == profile.Id).ExtraArguments != "-lm mlock -ub 1024")
                throw new InvalidOperationException("A disallowed extra argument was not refused: " + ProfileStatus.Text);
            GpuLayersPicker.SelectedItem = GpuLayerChoices[2];
            if (!GpuLayersCount.IsVisible) throw new InvalidOperationException("Custom GPU layers did not show the layer count.");
            RuntimePicker.SelectedItem = "llamafile";
            if (ExtraArgsBox.IsEnabled || KvCachePicker.IsEnabled) throw new InvalidOperationException("Advanced options stayed editable for llamafile.");
            RuntimePicker.SelectedItem = "llama.cpp";
        }
        finally
        {
            app.Settings.Profiles.RemoveAll(p => p.Id == profile.Id); app.Save(); RefreshModels(previous);
        }
    }
}
#endif
