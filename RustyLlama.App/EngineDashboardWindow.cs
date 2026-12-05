namespace RustyLlama;

internal sealed class EngineDashboardWindow : Window
{
    private readonly App app;
    private readonly ListBox list = new() { MinHeight = 120, MaxHeight = 280 };
    private readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 12) }, status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 8) };
    private readonly List<Button> buttons = [];
    private readonly Dictionary<string, (EngineConnectionStatus State, DateTime Time)> checks = [];
    private CancellationTokenSource? operation;
    private bool working, closing, ownsStart;
    internal bool OpenSetup { get; private set; }
    private sealed record Row(string Key, string Label, ModelProfile? Managed, LocalEngineProfile? External, string State)
    { public override string ToString() => Label + " | " + State; }
    internal EngineDashboardWindow(App app)
    {
        this.app = app; Title = "Local engine dashboard"; Width = 810; Height = 740; MinWidth = 530; MinHeight = 480; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "TextBrush"); SetResourceReference(FontFamilyProperty, "UiFontFamily"); FontSize = 14;
        System.Windows.Automation.AutomationProperties.SetName(list, "Managed profiles and external local connections");
        var layout = new Grid { Margin = new(22) }; layout.RowDefinitions.Add(new()); layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var panel = new StackPanel(); layout.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(new TextBlock { Text = "Managed models and external local connections", FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 14) });
        panel.Children.Add(new TextBlock { Text = "Availability checks read model metadata only and never generate a reply. Results are snapshots, not continuous monitoring. External hosts control their own processes, GPU settings and privacy; a loopback address does not prove the host runs inference locally.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 12) });
        panel.Children.Add(list); panel.Children.Add(detail);
        var actions = new WrapPanel(); panel.Children.Add(actions);
        void Action(string label, Func<CancellationToken, Task> action)
        {
            var button = new Button { Content = label, Margin = new(0, 0, 8, 8) }; buttons.Add(button); actions.Children.Add(button);
            button.Click += async (_, _) => await RunAsync(action);
        }
        Action("Refresh selected", async token => { if (list.SelectedItem is Row row) await CheckAsync(row, token); RefreshRows(); });
        Action("Refresh all", RefreshAllAsync);
        Action("Use for chat", _ => {
            EnsureIdle(); if (list.SelectedItem is not Row row) throw new ArgumentException("Select a model first.");
            if (row.Managed is ModelProfile model) app.Window.SelectProfile(model.Id);
            app.Window.SelectChatModel(row.External?.Key ?? "local"); status.Text = "Selected for chat. This does not start or load a model."; RefreshRows(); return Task.CompletedTask;
        });
        Action("Start managed model", async token => {
            EnsureIdle(); if (list.SelectedItem is not Row { Managed: { } profile }) throw new ArgumentException("Select a RustyLlama-managed profile. Start external servers in their host application.");
            if (app.Server.GamingMode) throw new InvalidOperationException("Turn off Gaming mode before starting a model.");
            if (app.Server.IsReady && app.Server.ActiveProfile?.Id != profile.Id && MessageBox.Show(this, "Stop the current managed model and start this profile?", "Switch managed model", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            ownsStart = true;
            app.Window.SelectProfile(profile.Id);
            using var registration = token.Register(() => Dispatcher.BeginInvoke(async () => { if (ownsStart) await app.Server.StopAsync(); }));
            try { await app.Server.StartAsync(profile); token.ThrowIfCancellationRequested(); status.Text = "Managed model ready: " + app.Server.Compute; }
            finally { ownsStart = false; }
            RefreshRows();
        });
        Action("Stop managed model", async _ => {
            if (app.Server.State is not ("Ready" or "Starting")) { status.Text = "No managed model is running. External host services are unchanged."; return; }
            if (MessageBox.Show(this, "Stop RustyLlama's owned model? Active requests to it will be cancelled. External hosts are unchanged.", "Stop managed model", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            await app.Server.StopAsync(); RefreshRows(); status.Text = "Managed model stopped.";
        });
        Action("Add / reconnect", _ => { EnsureIdle(); OpenSetup = true; DialogResult = true; return Task.CompletedTask; });
        Action("Remove connection", _ => {
            EnsureIdle(); if (list.SelectedItem is not Row { External: { } profile }) throw new ArgumentException("Select an external connection. Managed profiles are edited under Your models.");
            if (MessageBox.Show(this, "Remove this saved connection? Model files and its host service remain installed.", "Remove connection", MessageBoxButton.YesNo) == MessageBoxResult.Yes) {
                new LocalEngineStore(app.Store.LocalFolder).Remove(profile.Id); if (app.Settings.ChatModelKey == profile.Key) app.Window.SelectChatModel("local"); checks.Remove(profile.Key); RefreshRows(); status.Text = "Connection removed.";
            } return Task.CompletedTask;
        });
        var footer = new StackPanel(); footer.Children.Add(status); var close = new Button { Content = "Cancel / close", HorizontalAlignment = HorizontalAlignment.Left }; footer.Children.Add(close); Grid.SetRow(footer, 1); layout.Children.Add(footer); Content = layout;
        close.Click += async (_, _) => { if (working) { closing = true; operation?.Cancel(); if (ownsStart) await app.Server.StopAsync(); } else Close(); };
        Closing += async (_, e) => { if (working) { e.Cancel = true; closing = true; operation?.Cancel(); if (ownsStart) await app.Server.StopAsync(); } };
        list.SelectionChanged += (_, _) => RefreshDetail(); RefreshRows();
        Loaded += async (_, _) => { if (!app.IsUiTest) await RunAsync(RefreshAllAsync); };
    }
    private void EnsureIdle()
    {
        if (app.Window.MainChatBusy || app.ChatBar?.Busy == true || app.Server.ImageBusy || app.Server.IsBusy || app.Server.Tokens.Phase is "Generating" or "Processing prompt")
            throw new InvalidOperationException("Finish active requests or startup/image work before changing the selected model or its connection.");
    }
    private void RefreshRows()
    {
        var key = (list.SelectedItem as Row)?.Key;
        var rows = app.Settings.Profiles.Select(p => new Row("profile:" + p.Id, p.Name + " (managed " + p.Runtime + ")", p, null, app.Server.ActiveProfile?.Id == p.Id ? app.Server.State : File.Exists(p.Executable) && File.Exists(p.Model) ? "Configured; stopped" : "Missing model/runtime file")).ToList();
        rows.AddRange(new LocalEngineStore(app.Store.LocalFolder).Load().Select(p => new Row(p.Key, p.Label, null, p, checks.TryGetValue(p.Key, out var check) ? check.State.State : "Not checked")));
        list.ItemsSource = rows; list.SelectedItem = rows.FirstOrDefault(r => r.Key == key) ?? rows.FirstOrDefault();
        if (rows.Count == 0) detail.Text = "No profiles or connections yet. Use Add / reconnect to get started.";
    }
    private void RefreshDetail()
    {
        if (list.SelectedItem is not Row row) return;
        bool selected = row.External is not null ? app.Settings.ChatModelKey == row.Key : app.Settings.ChatModelKey == "local" && app.Settings.SelectedId == row.Managed?.Id;
        detail.Text = (selected ? "Selected chat target\n" : "") + (row.External is LocalEngineProfile p ? p.Endpoint + "\n" + (checks.TryGetValue(row.Key, out var result) ? result.State.Detail + "\nChecked " + result.Time.ToString("T") : "Use Refresh to check this saved connection. No prompt will be sent.") + "\nLast setup chat test: " + (p.TestedUtc?.ToLocalTime().ToString("g") ?? "not recorded") : "Owned by RustyLlama. Text/code chat; " + row.Managed?.Acceleration + " / context " + row.Managed?.Context + ". Start validates the selected runtime; availability is not a GPU compatibility guarantee.");
    }
    private async Task CheckAsync(Row row, CancellationToken token)
    {
        if (row.External is not { } profile) return;
        using var client = new LocalEngineClient(); var result = await client.CheckConnectionAsync(profile, token); checks[row.Key] = (result, DateTime.Now);
    }
    private async Task RefreshAllAsync(CancellationToken token)
    {
        // Sequential bounded probes avoid bursts against hosts sharing the same GPU/process.
        foreach (var row in list.Items.Cast<Row>().ToArray()) { token.ThrowIfCancellationRequested(); status.Text = "Checking " + row.Label; await CheckAsync(row, token); }
        RefreshRows(); status.Text = "Availability refreshed. No inference requests were sent.";
    }
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (working) return; working = true; operation = new CancellationTokenSource(TimeSpan.FromMinutes(2)); foreach (var b in buttons) b.IsEnabled = false;
        try { await action(operation.Token); }
        catch (OperationCanceledException) { status.Text = "Operation cancelled. External services were not stopped."; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or System.Text.Json.JsonException) { status.Text = ex.Message; }
        finally { operation.Dispose(); operation = null; working = false; foreach (var b in buttons) b.IsEnabled = true; if (closing) Close(); }
    }
}
