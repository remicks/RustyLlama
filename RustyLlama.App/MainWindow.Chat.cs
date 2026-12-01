using System.Runtime.CompilerServices;
using Microsoft.Web.WebView2.Core;
namespace RustyLlama;

public partial class MainWindow
{
    private Task? activeChatTask;
    internal static readonly (string Key, string Label)[] ChatStyles =
        [("bubbles", "Bubbles (text message)"), ("discord", "Discord"), ("classic", "Classic (document)"), ("compact", "Compact (IRC / terminal)")];
    // Send times live beside the history (by reference) so ChatMessage stays exactly what the model API receives.
    private readonly ConditionalWeakTable<ChatMessage, StrongBox<DateTime>> chatTimes = new();
    private ChatMessage Stamp(ChatMessage message) { chatTimes.AddOrUpdate(message, new StrongBox<DateTime>(DateTime.Now)); return message; }
    private void ReadChatView()
    {
        app.Settings.ChatStyle = ChatStyles[Math.Max(0, ChatStylePicker.SelectedIndex)].Key;
        app.Settings.ChatDensity = ChatDensityPicker.SelectedIndex == 1 ? "compact" : "comfortable";
        app.Settings.ChatTimestamps = ChatTimestampsSwitch.IsChecked == true;
        app.Settings.ChatAvatars = ChatAvatarsSwitch.IsChecked == true;
    }
    private Task SendChatViewAsync(Preferences? look = null) => SendChatViewCoreAsync(look ?? app.Settings);
    private Task SendChatViewCoreAsync(Preferences s) => ScriptAsync("applyChatView", new
    {
        style = s.ChatStyle, timestamps = s.ChatTimestamps, avatars = s.ChatAvatars, density = s.ChatDensity,
        assistantName = app.Server.ActiveProfile?.Name is { Length: > 0 } name ? name : "Local assistant",
    });
    private async void ChatMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!ReferenceEquals(sender, web?.CoreWebView2) || !e.Source.StartsWith("https://rustyllama.local/", StringComparison.Ordinal)) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return;
            var command = type.GetString();
            if (command == "cancel") { generation?.Cancel(); return; }
            if (command == "clear") { if (!chatBusy) { history.Clear(); partialResponse = ""; await RestoreChatAsync(); } return; }
            if (!doc.RootElement.TryGetProperty("text", out var input) || input.ValueKind != JsonValueKind.String) return;
            var text = input.GetString() ?? "";
            if (command == "imagePrompt")
            {
                if (text.Length > 4000) { await ScriptAsync("showNotice", "This reply is too long for an image prompt. Copy and shorten the part you want."); return; }
                ImagePromptBox.Text = text; await NavigateAsync("Images"); return;
            }
            if (command == "draft") { if (text.Length <= 24000) draftText = text; return; }
            if (command == "copy")
            {
                if (text.Length > 1_048_576) return;
                try { Clipboard.SetText(text); await ScriptAsync("showNotice", "Copied."); }
                catch (System.Runtime.InteropServices.COMException) { await ScriptAsync("showNotice", "Clipboard is busy. Try again."); }
                return;
            }
            if (command == "send" && !chatBusy) { activeChatTask = SubmitChatAsync(text.Trim()); await activeChatTask; }
        }
        catch (JsonException) { }
    }
    private async Task SubmitChatAsync(string text)
    {
        if (chatBusy) return;
        if (!app.Server.IsReady || app.Server.GamingMode)
        { await ScriptAsync("showNotice", "Turn off Gaming mode and start a model before sending."); await ScriptAsync("setBusy", false); return; }
        int context = app.Server.ActiveProfile?.Context ?? 8192;
        int output = Math.Clamp(context / 4, 128, 2048);
        int budget = Math.Clamp((context - output - 256) * 2, 256, 100000);
        if (text.Length == 0 || text.Length > 24000 || text.Length > budget)
        { await ScriptAsync("showNotice", "This message is too long for the selected context. Your draft has been kept; shorten it or increase context in Models."); await ScriptAsync("setBusy", false); return; }
        chatBusy = true; partialResponse = "";
        var session = chatSession;
        var requestCancellation = new CancellationTokenSource(); generation = requestCancellation;
        bool finished = false;
        if (draftText.Trim() == text) draftText = "";
        await ScriptAsync("acceptDraft", text);
        history.Add(Stamp(new ChatMessage("user", text)));
        TrimHistory();
        await RestoreChatAsync();
        var started = DateTime.UtcNow;
        var progress = new Progress<string>(value => {
            if (finished || session != chatSession) return;
            partialResponse = value;
            if (IsVisible) { _ = ScriptAsync("updateAssistant", value); _ = ScriptAsync("setActivity", DescribeActivity(started)); }
        });
        string? notice = null;
        var activity = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        activity.Tick += (_, _) => { if (!finished && session == chatSession) _ = ScriptAsync("setActivity", DescribeActivity(started)); };
        activity.Start(); _ = ScriptAsync("setActivity", DescribeActivity(started));
        try
        {
            var recent = history.TakeLast(20).ToList();
            while (recent.Count > 1 && recent.Sum(m => m.Content.Length) > budget) recent.RemoveAt(0);
            while (recent.Count > 1 && recent[0].Role != "user") recent.RemoveAt(0);
            var messages = new[] { new ChatMessage("system", "You are a helpful local coding assistant. Give accurate, concise explanations and code. State uncertainty clearly. Use fenced code blocks for code.") }.Concat(recent).ToArray();
            var answer = await app.Server.ChatStreamAsync(messages, progress, requestCancellation.Token);
            if (session == chatSession) history.Add(Stamp(new ChatMessage("assistant", answer)));
        }
        catch (OperationCanceledException) { notice = "Generation stopped. Any received text has been kept."; KeepPartial(); }
        catch (Exception ex) { notice = ex.Message; KeepPartial(); }
        finally
        {
            finished = true; activity.Stop(); await ScriptAsync("setActivity", (object?)null!); requestCancellation.Dispose();
            if (ReferenceEquals(generation, requestCancellation)) generation = null;
            chatBusy = false;
            if (session == chatSession) { partialResponse = ""; TrimHistory(); }
            await RestoreChatAsync();
            if (notice is not null && session == chatSession) await ScriptAsync("showNotice", notice);
        }
        void KeepPartial() { if (session == chatSession && partialResponse.Length > 0) history.Add(Stamp(new ChatMessage("assistant", partialResponse))); }
    }
    /// <summary>What the model is doing right now, for the animated status line under the chat.</summary>
    private object DescribeActivity(DateTime started)
    {
        var tokens = app.Server.Tokens;
        var elapsed = DateTime.UtcNow - started;
        var time = elapsed.TotalMinutes >= 1 ? $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds:00}s" : $"{elapsed.Seconds}s";
        string phase, label;
        if (partialResponse.Length > 0) (phase, label) = ("writing", "Writing");
        else if (tokens.Phase == "Processing prompt") (phase, label) = ("reading", "Reading your message");
        else (phase, label) = ("thinking", "Thinking");
        var detail = partialResponse.Length > 0 && tokens.Rate is double rate ? $"{rate:0} tok/s · {tokens.Tokens} tokens" : partialResponse.Length > 0 && tokens.Tokens > 0 ? $"{tokens.Tokens} tokens" : "";
        return new { phase, label, detail, elapsed = time };
    }
    private void TrimHistory()
    {
        while (history.Count > 80 || history.Sum(m => m.Content.Length) > 160000)
        {
            if (history.Count <= 1) break;
            history.RemoveRange(0, Math.Min(2, history.Count - 1));
        }
    }
}
