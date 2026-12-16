namespace RustyLlama;

public partial class MainWindow
{
    private bool gamingChanging;
    private CancellationTokenSource? benchmarkCancellation;

    private async void ManagedBenchmarkClick(object sender, RoutedEventArgs e)
    {
        if (app.IsUiTest || chatBusy || app.ChatBar?.Busy == true || localWorkflowOpen ||
            app.Server.GamingMode || !app.Server.IsReady || app.Server.IsBusy ||
            app.Server.Tokens.Phase is "Generating" or "Processing prompt")
        { BenchmarkStatus.Text = "Start a managed model yourself and wait for it to become idle. No model was started."; return; }
        if (Dialogs.Show(this, "Run one short synthetic prompt on the already-running RustyLlama-managed model? It uses no chat history, saved context, or cloud connection.", "Run managed local benchmark",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await (activeChatTask = RunManagedBenchmarkAsync());
    }

    private async Task RunManagedBenchmarkAsync()
    {
        if (chatBusy || app.ChatBar?.Busy == true || localWorkflowOpen || !app.Server.IsReady || app.Server.GamingMode || app.Server.IsBusy) return;
        using var cancellation = new CancellationTokenSource();
        benchmarkCancellation = generation = cancellation;
        chatBusy = true;
        ManagedBenchmarkButton.IsEnabled = OfflineBenchmarkButton.IsEnabled = false;
        CancelBenchmarkButton.Visibility = Visibility.Visible;
        BenchmarkStatus.Text = "Measuring the running managed model with a synthetic prompt.";
        // The chat can't send meanwhile: show it as busy, with the reason, instead of ignoring a send.
        await ScriptAsync("setBusy", true); await ScriptAsync("setActivity", new { phase = "thinking", label = "Running benchmark", detail = "", elapsed = "" });
        try
        {
            var result = await app.Server.BenchmarkRunningModelAsync(cancellation.Token);
            string first = result.FirstChunkMs is double ms ? $"{ms:N1} ms" : "unavailable (buffered response or no text)";
            string rate = result.RuntimeTokensPerSecond is double tps && result.Tokens is int tokens ?
                $"{tps:N1} tokens/s reported by runtime ({tokens} tokens)" :
                result.CharactersPerSecond is double cps ? $"{cps:N1} characters/s after first chunk ({result.Chunks} chunks)" :
                $"decode rate unavailable ({result.Characters} characters)";
            var render = await MeasureSyntheticRenderAsync("**Synthetic rendering sample**\n\n1. Oak — lobed leaves.\n2. Maple — palmate leaves.");
            BenchmarkStatus.Text = $"Managed model (already running). First streamed text: {first}. Decode: {rate}. Total: {result.TotalMs:N1} ms. Independent synthetic render: {render}. Model startup: not measured.";
        }
        catch (OperationCanceledException) { BenchmarkStatus.Text = "Benchmark stopped or reached its time limit."; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or System.Net.Http.HttpRequestException or JsonException)
        { BenchmarkStatus.Text = "The managed runtime could not complete the benchmark."; }
        finally
        {
            if (ReferenceEquals(generation, cancellation)) generation = null;
            benchmarkCancellation = null; chatBusy = false;
            ManagedBenchmarkButton.IsEnabled = OfflineBenchmarkButton.IsEnabled = true;
            CancelBenchmarkButton.Visibility = Visibility.Collapsed;
            await ScriptAsync("setActivity", (object?)null!); await ScriptAsync("setBusy", false);
        }
    }
    private void CancelBenchmarkClick(object sender, RoutedEventArgs e) => benchmarkCancellation?.Cancel();
    private async void OfflineBenchmarkClick(object sender, RoutedEventArgs e)
    {
        if (app.Server.GamingMode) { BenchmarkStatus.Text = "Turn off Gaming mode before running a benchmark."; return; }
        ManagedBenchmarkButton.IsEnabled = OfflineBenchmarkButton.IsEnabled = false;
        BenchmarkStatus.Text = "Running a short synthetic stream. No model or chat data is used.";
        try
        {
            var result = await OfflineBenchmark.RunAsync();
            var render = await MeasureSyntheticRenderAsync(result.Text);
            BenchmarkStatus.Text = $"Synthetic provider only (not model throughput). Setup: {result.Setup.TotalMilliseconds:N2} ms. " +
                $"First chunk: {result.FirstChunk.TotalMilliseconds:N1} ms. Decode after first chunk: {result.Decode.TotalMilliseconds:N1} ms for {result.Chunks - 1} paced synthetic chunks. Client parsing: {result.Parsing.TotalMilliseconds:N2} ms. " +
                "Render: " + render + ". Real model startup: not measured.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        { BenchmarkStatus.Text = "The synthetic benchmark did not complete."; }
        finally { ManagedBenchmarkButton.IsEnabled = OfflineBenchmarkButton.IsEnabled = true; }
    }

    private async Task<string> MeasureSyntheticRenderAsync(string text)
    {
        if (web?.CoreWebView2 is { } core)
        {
            try
            {
                var raw = await core.ExecuteScriptAsync("benchmarkSyntheticRender(" + JsonSerializer.Serialize(text) + ");");
                if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ms))
                    return $"{ms:N2} ms (WebView markup, off-screen)";
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException) { }
        }
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14 };
        block.Measure(new Size(640, 10000)); block.Arrange(new Rect(block.DesiredSize));
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(640, Math.Max(1, (int)Math.Ceiling(block.DesiredSize.Height)), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(block);
        return $"{timer.Elapsed.TotalMilliseconds:N2} ms (native off-screen fallback)";
    }
    private sealed record PerformanceRow(string Title, string Detail, string Metrics);
    private async void PerformanceClick(object sender, RoutedEventArgs e) => await NavigateAsync("Performance");
    private void ClearPerformanceClick(object sender, RoutedEventArgs e) => app.Server.Performance.Clear();
    private void PerformanceChanged() => Dispatcher.BeginInvoke(RefreshPerformance);
    private void RefreshPerformance()
    {
        var entries = app.Server.Performance.Entries;
        PerformanceEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PerformanceRows.ItemsSource = entries.Reverse().Select(p => new PerformanceRow(
            p.Model + " · " + p.Outcome,
            $"{p.CompletedUtc.ToLocalTime():g} · {p.Runtime} · {p.Compute} · Context {p.Context:N0}",
            $"{(p.Tokens is int tokens ? tokens.ToString("N0") : "—")} tokens  |  {(p.TokensPerSecond is double speed ? speed.ToString("0.0") + " tok/s" + (p.Sampled ? " (observed)" : "") : "Speed unavailable")}\n" +
            $"First token: {(p.FirstTokenMs is double first ? (first / 1000).ToString("0.00") + " s" : "unavailable")}  |  Total: {p.ElapsedMs / 1000:0.00} s  |  Process RAM: {(p.ProcessRamBytes is long bytes ? (bytes / 1048576d).ToString("N0") + " MB" : "unavailable")}"));
    }
    private async void GamingClick(object sender, RoutedEventArgs e) => await ToggleGamingModeAsync();
    internal async Task ToggleGamingModeAsync(bool confirm = true)
    {
        if (gamingChanging) return;
        bool enable = !app.Server.GamingMode;
        if (enable && confirm && (app.Server.ImageBusy || app.Server.State is "Ready" or "Starting") && Dialogs.Show(this,
            "Gaming mode stops this app's model, cancels active requests, and blocks model starts until you turn it off. Continue?",
            "Gaming mode", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        gamingChanging = true; GamingButton.IsEnabled = false;
        try
        {
            app.Settings.GamingMode = enable; app.Save();
            if (enable) { generation?.Cancel(); chatSession++; partialResponse = ""; }
            await app.Server.SetGamingModeAsync(enable);
        }
        catch (Exception ex) { Dialogs.Problem(this, ex.Message, "Gaming mode"); }
        finally { gamingChanging = false; GamingButton.IsEnabled = true; UpdateState(); }
    }
}
