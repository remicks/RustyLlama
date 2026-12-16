using System.Windows.Input;
using System.Windows.Media.Effects;
namespace RustyLlama;

/// <summary>Spotlight-style floating bar for quick questions to the local model. Opened by a global shortcut; Esc hides it.</summary>
internal sealed class ChatBarWindow : Window
{
    private readonly App app;
    private readonly TextBox input = new() { FontSize = 17, BorderThickness = new(0), Background = Brushes.Transparent, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 120, Padding = new(0), MinHeight = 36, VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox modelPicker = new() { MinWidth = 240, Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Model to start" };
    private readonly TextBlock hint = new() { Text = "Ask your local model…", FontSize = 17, IsHitTestVisible = false, Margin = new(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock status = new() { FontSize = 12, Margin = new(2, 8, 0, 0) };
    private readonly TextBox answer = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Background = Brushes.Transparent, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14, Margin = new(0, 10, 0, 0) };
    private readonly Button send = new() { Content = "Ask", Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }, stop = new() { Content = "Stop", Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }, start = new() { Content = "Start model" };
    private readonly Button copy = new() { Content = "Copy" }, openInChat = new() { Content = "Open in chat" }, clear = new() { Content = "New question" };
    private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, Margin = new(0, 10, 0, 0) };
    /// <summary>Explicit, managed-local-only clipboard actions.</summary>
    private readonly WrapPanel clipActions = new() { Margin = new(0, 10, 0, 0) };
    private bool clipboardReply;
    private readonly List<ChatMessage> conversation = [];
    private readonly System.Windows.Documents.Run brandModel = new() { FontSize = 12 };
    private CancellationTokenSource? generation;
    /// <summary>The destination review dialog is open. Opening it deactivates the bar, which must not hide it then.</summary>
    private bool reviewing;
    internal bool Busy => generation is not null;
    internal string AnswerText => answer.Text;

    internal ChatBarWindow(App app)
    {
        this.app = app;
        Title = "RustyLlama quick chat"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; Topmost = true; Width = 720; SizeToContent = SizeToContent.Height;
        SetResourceReference(FontFamilyProperty, "UiFontFamily"); SetResourceReference(ForegroundProperty, "TextBrush");
        input.SetResourceReference(ForegroundProperty, "TextBrush"); input.SetResourceReference(TextBox.CaretBrushProperty, "TextBrush");
        answer.SetResourceReference(ForegroundProperty, "TextBrush");
        hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); status.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        send.Style = start.Style = (Style)Application.Current.Resources["PrimaryButton"];
        var frame = new Border { CornerRadius = new(14), Padding = new(16, 12, 14, 14), BorderThickness = new(1), Margin = new(18), Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.45 } };
        frame.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); frame.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        // Brand header: llama icon, "Rusty" in the accent colour, "Llama", then a muted "quick chat" label.
        var logo = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/RustyLlama;component/Assets/RustyLlama-ui.png")), Width = 26, Height = 26, Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var brand = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 15 };
        var rusty = new System.Windows.Documents.Run("Rusty") { FontWeight = FontWeights.Bold }; rusty.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "AccentTextBrush");
        var llama = new System.Windows.Documents.Run("Llama") { FontWeight = FontWeights.SemiBold };
        var tag = new System.Windows.Documents.Run("  ·  quick chat") { FontSize = 12 }; tag.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "MutedBrush");
        brand.Inlines.Add(rusty); brand.Inlines.Add(llama); brand.Inlines.Add(tag); brand.Inlines.Add(brandModel); brandModel.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "MutedBrush"); brand.SetResourceReference(TextBlock.FontFamilyProperty, "HeadingFontFamily");
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 8) }; header.Children.Add(logo); header.Children.Add(brand);
        var field = new Grid { VerticalAlignment = VerticalAlignment.Center }; field.Children.Add(hint); field.Children.Add(input);
        var row = new DockPanel(); DockPanel.SetDock(stop, Dock.Right); DockPanel.SetDock(send, Dock.Right);
        row.Children.Add(stop); row.Children.Add(send); row.Children.Add(field);
        foreach (var b in new UIElement[] { copy, openInChat, clear, modelPicker, start }) actions.Children.Add(b);
        var help = new TextBlock { Text = "Enter to ask · Shift+Enter for a new line · Esc to hide", FontSize = 11, Margin = new(2, 8, 0, 0) }; help.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var clipLabel = new TextBlock { Text = "Clipboard (local only):", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new(2, 0, 8, 4) }; clipLabel.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        clipActions.Children.Add(clipLabel);
        foreach (var (key, label) in QuickActions.All)
        {
            var b = new Button { Content = label, Margin = new(0, 0, 6, 4), Padding = new(12, 4, 12, 4), FontSize = 12.5, Tag = key, ToolTip = label + " the current clipboard text using your managed local model only" };
            b.SetResourceReference(StyleProperty, "QuietButton");
            b.Click += async (_, _) => await AskAboutClipboardAsync(key);
            clipActions.Children.Add(b);
        }
        var stack = new StackPanel(); stack.Children.Add(header); stack.Children.Add(row); stack.Children.Add(clipActions); stack.Children.Add(status); stack.Children.Add(answer); stack.Children.Add(actions); stack.Children.Add(help);
        frame.Child = stack; Content = frame;
        input.TextChanged += (_, _) => { hint.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; UpdateClipActions(); };
        input.PreviewKeyDown += async (_, e) => { if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { e.Handled = true; await AskAsync(); } };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Hide(); } };
        Deactivated += (_, _) => { if (!Busy && !reviewing && IsVisible) Hide(); };
        send.Click += async (_, _) => await AskAsync(); stop.Click += (_, _) => generation?.Cancel();
        start.Click += async (_, _) => { if (modelPicker.SelectedItem is ModelProfile chosen) app.Window.SelectProfile(chosen.Id); await app.Window.StartSelectedAsync(); Refresh(); };
        copy.Click += (_, _) => { try { Clipboard.SetText(answer.Text); status.Text = "Copied."; } catch (System.Runtime.InteropServices.COMException) { status.Text = "Clipboard is busy. Try again."; } };
        openInChat.Click += (_, _) => { if (clipboardReply) return; if (app.Window.ImportConversation(conversation, quickProjectId)) { Hide(); conversation.Clear(); quickDestination.Reset(); answer.Text = ""; Refresh(); } else { status.Text = "Open the original project in Main Chat and wait for any active reply before importing."; status.Visibility = Visibility.Visible; } };
        clear.Click += (_, _) => { clipboardReply = false; conversation.Clear(); quickDestination.Reset(); answer.Text = ""; input.Clear(); Refresh(); input.Focus(); };
        app.Server.Changed += ServerChanged; Closed += (_, _) => app.Server.Changed -= ServerChanged;
        Refresh();
    }
    private void ServerChanged() => Dispatcher.BeginInvoke(Refresh);
    internal void Toggle() { if (IsVisible && IsActive) Hide(); else Open(); }
    internal void Open()
    {
        var work = SystemParameters.WorkArea;
        Left = work.Left + (work.Width - Width) / 2; Top = work.Top + work.Height * 0.18;
        Refresh(); Show(); Activate(); input.Focus(); input.SelectAll();
    }
    private void UpdateClipActions() =>
        clipActions.Visibility = !app.Window.CloudSelected && !app.Window.ExternalSelected && input.Text.Length == 0 && answer.Text.Length == 0 && !Busy
            ? Visibility.Visible : Visibility.Collapsed;
    private void ShowClipboardStatus(string message)
    {
        status.Text = message;
        status.Visibility = Visibility.Visible;
    }
    internal async Task AskAboutClipboardAsync(string key)
    {
        if (Busy || app.Window.MainChatBusy || input.Text.Length != 0 || answer.Text.Length != 0) return;
        // Pin a trusted backend before reading. External compatible servers are not a local privacy boundary.
        if (app.Window.CloudSelected || app.Window.ExternalSelected || app.Window.CurrentBackend(out _) is not LocalChatBackend local)
        {
            ShowClipboardStatus("Start and select the RustyLlama-managed local model to use clipboard actions.");
            return;
        }
        var language = System.Globalization.CultureInfo.CurrentUICulture is { IsNeutralCulture: false, Parent.EnglishName: { Length: > 0 } parent } ? parent : System.Globalization.CultureInfo.CurrentUICulture.EnglishName;
        string? prompt;
        try { prompt = QuickActions.BuildForOwnedModel(local, key, () => Clipboard.GetText(TextDataFormat.UnicodeText), language); }
        catch (System.Runtime.InteropServices.COMException) { ShowClipboardStatus("Clipboard is busy. Try again."); return; }
        if (prompt is null) { ShowClipboardStatus("Copy some text first."); return; }
        await SendAsync(prompt, local, clipboardOnly: true);
    }
    internal bool ClipActionsShownForTest => clipActions.IsVisible;
    private void Refresh()
    {
        var s = app.Server; bool hasAnswer = answer.Text.Length > 0;
        if (s.GamingMode && app.Window.ExternalSelected) generation?.Cancel();
        answer.Visibility = hasAnswer ? Visibility.Visible : Visibility.Collapsed;
        copy.Visibility = clear.Visibility = hasAnswer && !Busy ? Visibility.Visible : Visibility.Collapsed;
        openInChat.Visibility = hasAnswer && !Busy && !clipboardReply ? Visibility.Visible : Visibility.Collapsed;
        // While answering, the backend is fixed; looking it up again would read and decrypt a cloud key on every streamed update.
        string problem = "";
        var backend = Busy ? null : app.Window.CurrentBackend(out problem);
        start.Visibility = !app.Window.CloudSelected && !app.Window.ExternalSelected && !s.IsReady && !s.GamingMode && !s.IsBusy ? Visibility.Visible : Visibility.Collapsed;
        // With no model running, pick which one to start; shown only when there is something to choose.
        modelPicker.Visibility = start.Visibility == Visibility.Visible && app.Settings.Profiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (modelPicker.Visibility == Visibility.Visible && !ReferenceEquals(modelPicker.ItemsSource, app.Settings.Profiles) || modelPicker.Items.Count != app.Settings.Profiles.Count)
        { modelPicker.ItemsSource = null; modelPicker.ItemsSource = app.Settings.Profiles; }
        if (modelPicker.SelectedItem is null) modelPicker.SelectedItem = app.Settings.Profiles.FirstOrDefault(p => p.Id == app.Settings.SelectedId) ?? app.Settings.Profiles.FirstOrDefault();
        actions.Visibility = actions.Children.OfType<Button>().Any(b => b.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
        send.Visibility = Busy ? Visibility.Collapsed : Visibility.Visible; stop.Visibility = Busy ? Visibility.Visible : Visibility.Collapsed;
        send.IsEnabled = backend is not null;
        if (!Busy) status.Text = backend is not null ? "" : app.Window.CloudSelected ? problem : s.GamingMode ? "Gaming mode is on — turn it off to ask questions." : s.State == "Starting" ? "Loading the model…" : "The model isn't running.";
        brandModel.Text = "  ·  " + app.Window.ChatModelLabel;
        // Name where the question goes: the main chat's model can be a cloud model or another local app.
        hint.Text = app.Window.SelectedCloudModel is { } cloud ? "Ask " + cloud.Label + " (sent to " + (cloud.Provider == CloudProvider.Anthropic ? "Anthropic" : "OpenAI") + ")…"
            : app.Window.ExternalSelected ? "Ask " + app.Window.ChatModelLabel + "…" : "Ask your local model…";
        status.Visibility = status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateClipActions();
    }
    private readonly DestinationConsent quickDestination = new();
    private string? quickProjectId;
    internal async Task AskAsync()
    {
        var text = input.Text.Trim();
        if (text.Length == 0 || Busy || reviewing || app.Window.MainChatBusy || text.Length > 8000 || app.Window.CurrentBackend(out _) is not { } approvedBackend) return;
        var project = app.Window.CurrentProjectId;
        if (conversation.Count != 0 && quickProjectId != project)
        {
            status.Text = "Quick Chat has turns from another project. Choose New question before sending here.";
            status.Visibility = Visibility.Visible; return;
        }
        var destination = app.Window.CurrentDestination();
        if (!app.Window.ProjectDestinationAllowed(project, destination))
        {
            status.Text = app.Window.ProjectDestinationProblem(project, destination);
            status.Visibility = Visibility.Visible; return;
        }
        if (quickDestination.RequiresConsent(destination))
        {
            MessageBoxResult result;
            reviewing = true;
            try { result = Dialogs.Show(this, "Send to " + destination.Display + "?\n\nYes sends your draft and eligible recent Quick Chat turns. No clears previous turns and keeps this draft unsent. Cancel changes nothing.", "Review Quick Chat destination", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel); }
            finally { reviewing = false; }
            // The dialog took focus: bring the bar back so the answer streams where the user can see it.
            if (IsVisible) { Activate(); input.Focus(); }
            if (result == MessageBoxResult.No)
            { conversation.Clear(); quickDestination.Reset(); answer.Text = ""; Refresh(); return; }
            if (result != MessageBoxResult.Yes || destination != app.Window.CurrentDestination() || app.Window.MainChatBusy) return;
            // Settings may have changed while the dialog was open.
            if (app.Window.CurrentBackend(out _) is not { } reviewedBackend) return;
            approvedBackend = reviewedBackend;
        }
        if (destination != app.Window.CurrentDestination() || project != app.Window.CurrentProjectId || !app.Window.ProjectDestinationAllowed(project, destination)) return;
        quickProjectId = project;
        quickDestination.Record(destination);
        await SendAsync(text, approvedBackend, clipboardOnly: false);
    }
    private async Task SendAsync(string text, IChatBackend backend, bool clipboardOnly)
    {
        if (clipboardOnly && backend is not LocalChatBackend) return;
        var active = generation = new CancellationTokenSource();
        var started = DateTime.UtcNow;
        clipboardReply = clipboardOnly;
        // Private clipboard work is one-shot: never make its input or output part of later turns or imports.
        if (!clipboardOnly) conversation.Add(new ChatMessage("user", text));
        input.Clear(); answer.Text = ""; status.Text = "Thinking…"; Refresh(); status.Visibility = Visibility.Visible;
        var progress = new Progress<string>(value =>
        {
            if (!ReferenceEquals(generation, active)) return;
            answer.Text = value; answer.ScrollToEnd();
            var t = app.Window.ExternalSelected ? app.Window.ExternalTokens : app.Server.Tokens; var secs = (int)(DateTime.UtcNow - started).TotalSeconds;
            status.Text = "Writing" + (!backend.IsCloud && t.Rate is double r ? $" · {r:0} tok/s" : "") + $" · {secs}s"; Refresh(); status.Visibility = Visibility.Visible;
        });
        try
        {
            IReadOnlyList<ChatTurn> turns = clipboardOnly ? [new ChatTurn("user", text)]
                : conversation.TakeLast(6).SkipWhile(m => m.Role != "user").Select(m => new ChatTurn(m.Role, m.Content)).ToList();
            var result = await backend.StreamAsync("You are a helpful assistant answering quick questions. Be concise. Use fenced code blocks for code. " + TaskPresets.Find(app.Settings.TaskPreset, app.Settings).Instructions, turns, new ChatOptions(), progress, active.Token);
            var reply = result.Text;
            answer.Text = reply; if (!clipboardOnly) conversation.Add(new ChatMessage("assistant", reply)); status.Text = result.Note ?? (result.Usage?.Cost is { } cost ? $"{result.Usage.InputTokens + result.Usage.OutputTokens:N0} tokens · ${cost:0.0000}" : "");
        }
        catch (OperationCanceledException) { status.Text = "Stopped."; if (!clipboardOnly && answer.Text.Length > 0) conversation.Add(new ChatMessage("assistant", answer.Text)); }
        catch (Exception ex) { Status.Problem(status, clipboardOnly ? "The local clipboard action failed." : ex.Message); }
        finally { active.Dispose(); generation = null; var resultStatus = status.Text; Refresh(); status.Text = resultStatus; if (status.Text.Length > 0) status.Visibility = Visibility.Visible; if (IsVisible) input.Focus(); }
    }
    internal void SetInputForTest(string text) => input.Text = text;
    /// <summary>UI tests: horizontal and vertical gap (px) between the placeholder text and where typed text starts.</summary>
    internal (double X, double Y) HintOffsetForTest()
    {
        // Measure an actual glyph: an unfocused empty WPF TextBox can report a zero-height caret.
        var previous = input.Text; input.Text = "x"; hint.Visibility = Visibility.Visible;
        UpdateLayout();
        var caret = input.GetRectFromCharacterIndex(0);
        var caretInField = input.TranslatePoint(caret.TopLeft, (UIElement)hint.Parent);
        var hintInField = hint.TranslatePoint(new Point(0, 0), (UIElement)hint.Parent);
        input.Text = previous;
        return (Math.Abs(caretInField.X - hintInField.X), Math.Abs(caretInField.Y + caret.Height / 2 - (hintInField.Y + hint.ActualHeight / 2)));
    }
    internal bool ModelPickerShownForTest => modelPicker.IsVisible && modelPicker.SelectedItem is ModelProfile;
}
