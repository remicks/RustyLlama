using System.Windows.Input;
using System.Windows.Media.Effects;
namespace RustyLlama;

/// <summary>Spotlight-style floating bar for quick questions to the local model. Opened by a global shortcut; Esc hides it.</summary>
internal sealed class ChatBarWindow : Window
{
    private readonly App app;
    private readonly TextBox input = new() { FontSize = 17, BorderThickness = new(0), Background = Brushes.Transparent, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 120, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock hint = new() { Text = "Ask your local model…", FontSize = 17, IsHitTestVisible = false, Margin = new(3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock status = new() { FontSize = 12, Margin = new(2, 8, 0, 0) };
    private readonly TextBox answer = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Background = Brushes.Transparent, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 14, Margin = new(0, 10, 0, 0) };
    private readonly Button send = new() { Content = "Ask", Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }, stop = new() { Content = "Stop", Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }, start = new() { Content = "Start model" };
    private readonly Button copy = new() { Content = "Copy" }, openInChat = new() { Content = "Open in chat" }, clear = new() { Content = "New question" };
    private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, Margin = new(0, 10, 0, 0) };
    private readonly List<ChatMessage> conversation = [];
    private CancellationTokenSource? generation;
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
        hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush"); status.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
        send.Style = start.Style = (Style)Application.Current.Resources["PrimaryButton"];
        var frame = new Border { CornerRadius = new(14), Padding = new(16, 12, 14, 14), BorderThickness = new(1), Margin = new(18), Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.45 } };
        frame.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); frame.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        var logo = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/RustyLlama;component/Assets/RustyLlama.png")), Width = 28, Height = 28, Margin = new(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        var field = new Grid(); field.Children.Add(hint); field.Children.Add(input);
        var row = new DockPanel(); DockPanel.SetDock(logo, Dock.Left); DockPanel.SetDock(stop, Dock.Right); DockPanel.SetDock(send, Dock.Right);
        row.Children.Add(logo); row.Children.Add(stop); row.Children.Add(send); row.Children.Add(field);
        foreach (var b in new[] { copy, openInChat, clear, start }) actions.Children.Add(b);
        var help = new TextBlock { Text = "Enter to ask · Shift+Enter for a new line · Esc to hide", FontSize = 11, Margin = new(2, 8, 0, 0) }; help.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var stack = new StackPanel(); stack.Children.Add(row); stack.Children.Add(status); stack.Children.Add(answer); stack.Children.Add(actions); stack.Children.Add(help);
        frame.Child = stack; Content = frame;
        input.TextChanged += (_, _) => hint.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        input.PreviewKeyDown += async (_, e) => { if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { e.Handled = true; await AskAsync(); } };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Hide(); } };
        Deactivated += (_, _) => { if (!Busy && IsVisible) Hide(); };
        send.Click += async (_, _) => await AskAsync(); stop.Click += (_, _) => generation?.Cancel();
        start.Click += async (_, _) => { await app.Window.StartSelectedAsync(); Refresh(); };
        copy.Click += (_, _) => { try { Clipboard.SetText(answer.Text); status.Text = "Copied."; } catch (System.Runtime.InteropServices.COMException) { status.Text = "Clipboard is busy. Try again."; } };
        openInChat.Click += (_, _) => { if (app.Window.ImportConversation(conversation)) { Hide(); conversation.Clear(); answer.Text = ""; Refresh(); } else status.Text = "The main chat is busy. Try again when its reply finishes."; };
        clear.Click += (_, _) => { conversation.Clear(); answer.Text = ""; input.Clear(); Refresh(); input.Focus(); };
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
    private void Refresh()
    {
        var s = app.Server; bool hasAnswer = answer.Text.Length > 0;
        answer.Visibility = hasAnswer ? Visibility.Visible : Visibility.Collapsed;
        copy.Visibility = openInChat.Visibility = clear.Visibility = hasAnswer && !Busy ? Visibility.Visible : Visibility.Collapsed;
        start.Visibility = !s.IsReady && !s.GamingMode && !s.IsBusy ? Visibility.Visible : Visibility.Collapsed;
        actions.Visibility = actions.Children.OfType<Button>().Any(b => b.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
        send.Visibility = Busy ? Visibility.Collapsed : Visibility.Visible; stop.Visibility = Busy ? Visibility.Visible : Visibility.Collapsed;
        send.IsEnabled = s.IsReady && !s.GamingMode;
        if (!Busy) status.Text = s.GamingMode ? "Gaming mode is on — turn it off to ask questions." : s.State == "Starting" ? "Loading the model…" : !s.IsReady ? "The model isn't running." : "";
        status.Visibility = status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    internal async Task AskAsync()
    {
        var text = input.Text.Trim();
        if (text.Length == 0 || Busy || !app.Server.IsReady || app.Server.GamingMode || text.Length > 8000) return;
        generation = new CancellationTokenSource(); var started = DateTime.UtcNow;
        conversation.Add(new ChatMessage("user", text)); input.Clear(); answer.Text = ""; status.Text = "Thinking…"; Refresh(); status.Visibility = Visibility.Visible;
        var progress = new Progress<string>(value =>
        {
            answer.Text = value; answer.ScrollToEnd();
            var t = app.Server.Tokens; var secs = (int)(DateTime.UtcNow - started).TotalSeconds;
            status.Text = "Writing" + (t.Rate is double r ? $" · {r:0} tok/s" : "") + $" · {secs}s"; Refresh(); status.Visibility = Visibility.Visible;
        });
        try
        {
            var messages = new[] { new ChatMessage("system", "You are a helpful local assistant answering quick questions. Be concise. Use fenced code blocks for code.") }.Concat(conversation.TakeLast(6)).ToArray();
            var reply = await app.Server.ChatStreamAsync(messages, progress, generation.Token);
            answer.Text = reply; conversation.Add(new ChatMessage("assistant", reply)); status.Text = "";
        }
        catch (OperationCanceledException) { status.Text = "Stopped."; if (answer.Text.Length > 0) conversation.Add(new ChatMessage("assistant", answer.Text)); }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { generation.Dispose(); generation = null; Refresh(); if (status.Text.Length > 0) status.Visibility = Visibility.Visible; if (IsVisible) input.Focus(); }
    }
    internal void SetInputForTest(string text) => input.Text = text;
}
