using System.Runtime.CompilerServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
namespace RustyLlama;

public partial class MainWindow
{
    private Task? activeChatTask;
    internal static readonly (string Key, string Label)[] ChatStyles =
        [("bubbles", "Bubbles (text message)"), ("discord", "Discord"), ("classic", "Classic (document)"), ("compact", "Compact (IRC / terminal)")];
    /// <summary>Details kept beside each history message (by reference), so ChatMessage stays exactly what a model API receives.</summary>
    private sealed class ChatMeta
    {
        public DateTime Time = DateTime.Now;
        private List<ChatAttachment>? attachments;
        /// <summary>Stored attachment metadata carries a bounded deferred reader, never a disk read during preview.</summary>
        public Func<StoredAttachment, ChatAttachment?>? ReadStored;
        public List<ChatAttachment> Attachments { get => attachments ??= []; set => attachments = value; }
        public IReadOnlyList<ContextAttachment> AttachmentCandidates() => attachments is not null
            ? attachments.Select(ContextAttachment.FromMemory).ToArray()
            : Stored is { } stored ? stored.Select(a => new ContextAttachment(a.Name, a.MediaType, a.Size, () => ReadStored?.Invoke(a))).ToArray() : [];
        /// <summary>Name and kind of each file for the chat page, without reading any file.</summary>
        public IEnumerable<(string Name, string Kind)> FileChips => attachments is null && Stored is { } stored
            ? stored.Select(a => (a.Name, ChatAttachment.KindOf(a.MediaType)))
            : Attachments.Select(a => (a.Name, a.IsImage ? "image" : a.IsPdf ? "pdf" : "text"));
        public List<StoredAttachment>? Stored;
        public string? Model;
        public ChatUsage? Usage;
        /// <summary>The reply stopped at its length limit (this session only), so the page offers Continue.</summary>
        public bool Truncated;
    }
    private readonly ConditionalWeakTable<ChatMessage, ChatMeta> chatMeta = new();
    private readonly List<ChatAttachment> pendingAttachments = [];
    private string? cloudStatus;
    private Conversation? conversation;
    internal ConversationStore Conversations => new(Path.Combine(app.Store.Folder, "Chats"));
    internal CloudKeyStore CloudKeys => new(app.Store.LocalFolder);
    internal ProjectStore Projects => new(Path.Combine(app.Store.Folder, "Projects"));
    internal MemoryStore Memory => new(app.Store.Folder);
    private ChatMeta Meta(ChatMessage m) => chatMeta.GetValue(m, _ => new ChatMeta());
    private ChatMessage Stamp(ChatMessage message, IEnumerable<ChatAttachment>? files = null, string? model = null, ChatUsage? usage = null)
    {
        var meta = new ChatMeta { Attachments = files?.ToList() ?? [], Model = model, Usage = usage };
        chatMeta.AddOrUpdate(message, meta); return message;
    }
    private Task SendChatViewAsync(Preferences? look = null) => SendChatViewCoreAsync(look ?? app.Settings);
    private Task SendChatViewCoreAsync(Preferences s) => ScriptAsync("applyChatView", new
    {
        style = s.ChatStyle, timestamps = s.ChatTimestamps, avatars = s.ChatAvatars, density = s.ChatDensity,
        assistantName = ChatModelLabel,
        privacy = ChatPrivacy(s),
    });
    /// <summary>What the chat page tells the user about where messages go and whether the chat is saved.</summary>
    private object ChatPrivacy(Preferences s)
    {
        if (ExternalSelected) return new { destination = "server", provider = SelectedExternalModel?.Endpoint ?? "", model = ChatModelLabel, saveHistory = s.SaveChatHistory };
        if (SelectedCloudModel is { } cloud) return new { destination = "cloud", provider = cloud.Provider == CloudProvider.Anthropic ? "Anthropic" : "OpenAI", model = cloud.Label, saveHistory = s.SaveChatHistory };
        return new { destination = "local", provider = "", model = ChatModelLabel, saveHistory = s.SaveChatHistory };
    }

    // ---- Which model answers -------------------------------------------------------------------
    internal bool ExternalSelected => app.Settings.ChatModelKey.StartsWith("server:", StringComparison.Ordinal);
    internal bool CloudSelected => !ExternalSelected && !app.Settings.ChatModelKey.Equals("local", StringComparison.OrdinalIgnoreCase);
    internal CloudModel? SelectedCloudModel => CloudSelected ? CloudCatalog.Find(app.Settings.ChatModelKey, OpenAIModelsFromSettings()) : null;
    private IEnumerable<CloudModel> OpenAIModelsFromSettings() => CloudCatalog.OpenAIFromListing(app.Settings.OpenAIModels);
    internal string ChatModelLabel => SelectedExternalModel?.Label ?? SelectedCloudModel?.Label ?? (LocalModelName is { Length: > 0 } name ? name : "Local assistant");
    /// <summary>The backend for the chosen model, or null with a reason the chat can't send yet.</summary>
    internal IChatBackend? CurrentBackend(out string problem)
    {
        problem = "";
        if (localWorkflowOpen) { problem = "Finish local model setup or model tools before sending another chat request."; return null; }
        if (ExternalSelected)
        {
            if (app.Server.GamingMode || app.Server.ImageBusy || app.Server.State is "Starting" or "Ready") { problem = "Stop the managed model and turn off Gaming mode before using another local engine."; return null; }
            if (SelectedExternalModel is not { } external) { problem = "Reconnect this local engine from Add models > Guided local setup."; return null; }
            return ExternalBackend(external);
        }
        if (!CloudSelected)
        {
            if (app.Server.GamingMode) { problem = "Turn off Gaming mode before using the local model, or pick a cloud model."; return null; }
            if (!app.Server.IsReady) { problem = "Start a local model, or pick a cloud model in the chat model list."; return null; }
            return new LocalChatBackend(app.Server);
        }
        var model = SelectedCloudModel;
        if (model is null) { problem = "The selected cloud model is no longer available. Pick another model."; return null; }
        var key = CloudKeys.Get(model.Provider);
        if (key is null) { problem = "Add your " + model.ProviderName + " API key in Settings > Cloud models to use " + model.Label + "."; return null; }
        return model.Provider == CloudProvider.Anthropic ? new AnthropicChatBackend(key, model) : new OpenAIChatBackend(key, model);
    }
    internal bool ChatAvailable => CurrentBackend(out _) is not null || CanWakeLocal;

    private async void ChatMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!ReferenceEquals(sender, web?.CoreWebView2) || !e.Source.StartsWith("https://rustyllama.local/", StringComparison.Ordinal)) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return;
            var command = type.GetString();
            if (command == "cancel") { generation?.Cancel(); return; }
            if (await HandleChatActionAsync(command, doc.RootElement)) return;
            if (command == "clear") { if (!chatBusy) { await NewChatAsync(); } return; }
            if (command == "attach") { await PickAttachmentsAsync(); return; }
            if (command == "removeAttachment" && doc.RootElement.TryGetProperty("index", out var idx) && idx.TryGetInt32(out var i) && i >= 0 && i < pendingAttachments.Count)
            { pendingAttachments.RemoveAt(i); await SendAttachmentsAsync(); return; }
            if (!doc.RootElement.TryGetProperty("text", out var input) || input.ValueKind != JsonValueKind.String) return;
            var text = input.GetString() ?? "";
            if (command == "imagePrompt")
            {
                if (text.Length > 4000) { await ScriptAsync("showNotice", "This reply is too long for an image prompt. Copy and shorten the part you want."); return; }
                ImagePromptBox.Text = text; await NavigateAsync("Images"); return;
            }
            if (command == "draft") { if (text.Length <= 24000) draftText = text; return; }
            if (command == "remember") { await RememberFromChatAsync(text); return; }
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            app.Server.Log("Chat action failed: " + ex.GetType().Name);
            await ScriptAsync("showNotice", "That didn't work: " + ex.Message); await ScriptAsync("setBusy", chatBusy);
        }
    }

    // ---- Attachments -----------------------------------------------------------------------------
    private async Task PickAttachmentsAsync()
    {
        var picker = new OpenFileDialog
        {
            Multiselect = true, CheckFileExists = true, Title = "Attach files",
            Filter = "Images, PDFs and text files|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.pdf;" + string.Join(";", ChatAttachment.TextExtensions.Select(x => "*" + x)) + "|All files|*.*",
        };
        if (picker.ShowDialog(this) != true) return;
        var problems = new List<string>();
        foreach (var path in picker.FileNames)
        {
            if (pendingAttachments.Count >= 10) { problems.Add("Up to 10 files can be attached to one message."); break; }
            try { pendingAttachments.Add(ChatAttachment.FromFile(path)); }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException) { problems.Add(ex.Message); }
        }
        await AddAttachmentsAsync([], problems);
    }
    internal async Task AddAttachmentsAsync(IEnumerable<ChatAttachment> files, List<string>? problems = null)
    {
        pendingAttachments.AddRange(files);
        problems ??= [];
        var backend = CurrentBackend(out _);
        if (backend is { SupportsImages: false } && pendingAttachments.Any(a => !a.IsText)) problems.Add("The local model can read text and code files only. Pick a Claude or OpenAI model for images and PDFs.");
        await SendAttachmentsAsync();
        if (problems.Count > 0) await ScriptAsync("showNotice", string.Join("\n", problems.Distinct()));
    }
    private Task SendAttachmentsAsync() => ScriptAsync("setAttachments", pendingAttachments.Select(a => new { name = a.Name, kind = a.IsImage ? "image" : a.IsPdf ? "pdf" : "text", size = a.Data.LongLength }).ToArray());

    // ---- Sending ---------------------------------------------------------------------------------
    private void SelectTaskPreset(TaskPreset preset) =>
        TaskPresetPicker.SelectedItem = TaskPresetPicker.Items.OfType<TaskPreset>().FirstOrDefault(p => p.Id == preset.Id);
    /// <summary>Sends a message. With regenerate, the last user message is answered again in place of the replies after it.</summary>
    private async Task SubmitChatAsync(string text, bool regenerate = false)
    {
        if (chatBusy) return;
        if (app.ChatBar?.Busy == true) { await ScriptAsync("showNotice", "Finish the quick chat request first."); await ScriptAsync("setBusy", false); return; }
        var typedText = text;
        // "/code …" switches the task preset and sends the rest; "/code" alone only switches.
        var draft = regenerate ? null : TaskPresets.ResolveDraft(text, app.Settings);
        if (draft?.ShortcutPreset is { } chosen)
        {
            if (draftText.Trim() == text) draftText = draft.Text;
            if (draft.ChangesPresetOnly(pendingAttachments.Count)) { SelectTaskPreset(chosen); await ScriptAsync("setDraft", ""); await ScriptAsync("showNotice", "Task: " + chosen.Label + "."); await ScriptAsync("setBusy", false); return; }
        }
        if (draft is not null) text = draft.Text;
        if (CanWakeLocal)
        {
            chatBusy = true;
            using var waking = new CancellationTokenSource(); generation = waking; wakingLocal = true;
            try { if (!await WakeLocalModelAsync(waking.Token)) { await ScriptAsync("setBusy", false); return; } }
            finally { chatBusy = false; wakingLocal = false; if (ReferenceEquals(generation, waking)) generation = null; }
        }
        var backend = CurrentBackend(out var problem);
        if (backend is null) { await ScriptAsync("showNotice", problem); await ScriptAsync("setBusy", false); return; }
        int resendIndex = regenerate ? history.FindLastIndex(m => m.Role == "user") : -1;
        if (regenerate && resendIndex < 0) { await ScriptAsync("setBusy", false); return; }
        if (regenerate) text = history[resendIndex].Content;
        List<ChatAttachment> files = regenerate ? [] : pendingAttachments.ToList();
        if (text.Length == 0 && (regenerate ? Meta(history[resendIndex]).AttachmentCandidates().Count : files.Count) == 0) { await ScriptAsync("setBusy", false); return; }
        if (!backend.SupportsImages && files.Any(f => !f.IsText))
        { await ScriptAsync("showNotice", "The local model can read text and code files only. Remove images/PDFs or pick a cloud model."); await ScriptAsync("setBusy", false); return; }
        var destination = CurrentDestination();
        var project = CurrentProjectId;
        if (!ProjectDestinationAllowed(project, destination))
        {
            await ScriptAsync("showNotice", ProjectDestinationProblem(project, destination));
            await ScriptAsync("setBusy", false); return;
        }
        OutgoingContext? approvedContext = null;
        bool requestedSavedReview = reviewSavedContextFor == destination;
        reviewSavedContextFor = null;
        if (chatDestination.RequiresConsent(destination) || requestedSavedReview)
        {
            var preview = PrepareOutgoingContext(text, files, regenerate, draft?.ShortcutPreset, shareSavedContext: true);
            var choice = ReviewRemoteSend(destination, preview, out var selectedContext);
            if (choice == RemoteSendChoice.StartFresh)
            {
                await NewChatAsync();
                // Keep any "/shortcut" the user typed, since its task was not selected.
                draftText = regenerate ? text : typedText;
                await ScriptAsync("setDraft", draftText);
                await ScriptAsync("showNotice", "New chat started. Review your draft and attach files again if you want to send them.");
                return;
            }
            if (choice == RemoteSendChoice.Cancel || selectedContext is null || destination != CurrentDestination() || CurrentProjectId != project)
            { await ScriptAsync("setBusy", false); return; }
            approvedContext = SelectReviewedContext(preview, selectedContext);
        }
        var prepared = approvedContext ?? PrepareOutgoingContext(text, files, regenerate, draft?.ShortcutPreset);
        var plan = prepared.Plan; var system = prepared.Prompt.System; var replySettings = prepared.Reply;
        int output = plan.ReservedOutputTokens;
        if (!plan.CanSend)
        { await ScriptAsync("showNotice", plan.BlockReason ?? "This message is too long. Your draft has been kept; shorten it before sending."); await ScriptAsync("setBusy", false); return; }
        IReadOnlyList<ChatTurn> turns;
        try { turns = plan.Load(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            await ScriptAsync("showNotice", "A selected attachment could not be read. Nothing was sent. Reattach the file and try again.");
            await ScriptAsync("setBusy", false); return;
        }
        if (string.IsNullOrWhiteSpace(text) && (turns[^1].Attachments?.Count ?? 0) == 0)
        { await ScriptAsync("showNotice", "The selected sources leave the newest message empty. Nothing was sent."); await ScriptAsync("setBusy", false); return; }
        // A "/shortcut" changes the selected task only once its message is cleared to send (this request already uses it).
        if (draft?.ShortcutPreset is { } shortcut) SelectTaskPreset(shortcut);
        var heldBack = HeldBackContextNotice(destination, prepared);
        chatBusy = true; partialResponse = "";
        var session = chatSession;
        var requestCancellation = new CancellationTokenSource(); generation = requestCancellation;
        bool finished = false;
        bool appendOnly = !regenerate && editIndex is null;
        // Kept so a send stopped before anything leaves can be undone completely.
        var historyBefore = history.ToList(); var editBefore = editIndex; bool rolledBack = false;
        if (regenerate) history.RemoveRange(resendIndex + 1, history.Count - resendIndex - 1);
        else
        {
            if (draftText.Trim() == text)
            {
                draftText = "";
                await ScriptAsync("setDraft", draftText);
            }
            else await ScriptAsync("acceptDraft", text);
            pendingAttachments.Clear(); await SendAttachmentsAsync();
            if (editIndex is int cut && cut >= 0 && cut < history.Count) history.RemoveRange(cut, history.Count - cut);
            history.Add(Stamp(new ChatMessage("user", text), files));
        }
        if (editIndex is not null) { editIndex = null; await ScriptAsync("setEditing", -1); }
        bool appendedUser = appendOnly && await AppendChatTurnAsync(history.Count - 1);
        if (!appendedUser) await RestoreChatAsync();
        else await ScriptAsync("setBusy", true);
        var started = DateTime.UtcNow; cloudStatus = null;
        var status = new Progress<string>(phase => { if (!finished && session == chatSession) { cloudStatus = phase; if (ChatHostVisible) _ = ScriptAsync("setActivity", DescribeActivity(started, backend)); } });
        long shownAt = 0; var shown = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<string>(value => {
            if (finished || session != chatSession) return;
            partialResponse = value;
            // Long replies update a little less often (60 ms, growing to 400 ms); the page redraws only their unfinished end.
            // The final text is always restored when the reply ends.
            if (!ChatHostVisible || shown.ElapsedMilliseconds - shownAt < Math.Min(400, 60 + value.Length / 100) && shownAt > 0) return;
            shownAt = Math.Max(1, shown.ElapsedMilliseconds);
            _ = ScriptAsync("updateAssistant", value); _ = ScriptAsync("setActivity", DescribeActivity(started, backend));
        });
        string? notice = null;
        var activity = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        activity.Tick += (_, _) => { if (!finished && session == chatSession) _ = ScriptAsync("setActivity", DescribeActivity(started, backend)); };
        activity.Start(); _ = ScriptAsync("setActivity", DescribeActivity(started, backend));
        try
        {
            var options = new ChatOptions(WebSearch: app.Settings.WebSearchEnabled && backend.SupportsWebSearch, Status: status,
                MaxTokens: replySettings.MaxTokens > 0 ? (backend.IsCloud ? replySettings.MaxTokens : output) : null, Temperature: backend.IsCloud ? null : replySettings.Temperature);
            if (destination != CurrentDestination() || session != chatSession || project != CurrentProjectId || !ProjectDestinationAllowed(project, destination))
            {
                // Nothing left this PC: put the chat, the draft and its files back as they were, so the notice is true.
                if (session == chatSession)
                {
                    history.Clear(); history.AddRange(historyBefore); editIndex = editBefore; rolledBack = true;
                    if (!regenerate)
                    {
                        draftText = string.IsNullOrWhiteSpace(draftText) ? text : text + "\n" + draftText;
                        pendingAttachments.InsertRange(0, files); await SendAttachmentsAsync();
                    }
                }
                notice = "The chat destination changed before sending. Nothing was sent" + (regenerate ? "." : "; your message is back in the message box.");
                return;
            }
            chatDestination.Record(destination);
            var reply = await backend.StreamAsync(system, turns, options, progress, requestCancellation.Token);
            if (session == chatSession)
            {
                var answer = Stamp(new ChatMessage("assistant", reply.Text.Length > 0 ? reply.Text : "(No reply text.)"), model: backend.Label, usage: reply.Usage);
                Meta(answer).Truncated = reply.Truncated; history.Add(answer);
            }
            var omissions = plan.OmittedCount > 0 ? $"{plan.OmittedCount} older messages were left out of this request to fit the context; they are still saved in this chat. See Context preview." : null;
            if (plan.OmittedMediaCount > 0) omissions = (omissions is null ? "" : omissions + " ") + $"{plan.OmittedMediaCount} earlier image/PDF attachments were not re-sent, to keep the request within the provider's size limit.";
            if (prepared.Prompt.References.Any(f => f.ExcludedReason is not null || f.Truncated)) omissions = (omissions is null ? "" : omissions + " ") + "Some project references were shortened or excluded; see Context preview.";
            if (heldBack is not null) { omissions = (omissions is null ? "" : omissions + " ") + heldBack; heldBackNoticeFor = destination; }
            notice = string.Join(" ", new[] { reply.Note, omissions }.Where(n => !string.IsNullOrWhiteSpace(n)));
        }
        catch (OperationCanceledException) when (requestCancellation.IsCancellationRequested) { notice = "Generation stopped. Any received text has been kept."; KeepPartial(); }
        catch (OperationCanceledException) { notice = "The model took too long to answer. Any received text has been kept."; KeepPartial(); }
        catch (Exception ex) { notice = ex.Message; KeepPartial(); }
        finally
        {
            finished = true; activity.Stop(); await ScriptAsync("setActivity", (object?)null!); requestCancellation.Dispose();
            if (ReferenceEquals(generation, requestCancellation)) generation = null;
            chatBusy = false;
            if (session == chatSession) { partialResponse = ""; SaveConversation(); }
            if (rolledBack || !appendedUser || session != chatSession || history.LastOrDefault()?.Role != "assistant" ||
                !await AppendChatTurnAsync(history.Count - 1)) await RestoreChatAsync();
            else await ScriptAsync("setBusy", chatBusy);
            if (notice is not null && session == chatSession) await ScriptAsync("showNotice", notice);
        }
        void KeepPartial() { if (session == chatSession && partialResponse.Length > 0) history.Add(Stamp(new ChatMessage("assistant", partialResponse), model: backend.Label)); }
    }
    /// <summary>What the model is doing right now, for the animated status line under the chat.</summary>
    private object DescribeActivity(DateTime started, IChatBackend backend)
    {
        var elapsed = DateTime.UtcNow - started;
        var time = elapsed.TotalMinutes >= 1 ? $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds:00}s" : $"{elapsed.Seconds}s";
        // Provider phases (e.g. "Searching the web") show until the reply text starts.
        if (backend.IsCloud && cloudStatus is { } phaseText && partialResponse.Length == 0)
            return new { phase = "reading", label = phaseText, detail = backend.Label, elapsed = time };
        if (backend.IsCloud)
            return partialResponse.Length > 0 ? new { phase = "writing", label = "Writing", detail = backend.Label, elapsed = time } : new { phase = "thinking", label = "Thinking", detail = backend.Label, elapsed = time };
        var tokens = ExternalSelected ? ExternalTokens : app.Server.Tokens;
        string phase, label;
        if (partialResponse.Length > 0) (phase, label) = ("writing", "Writing");
        else if (tokens.Phase == "Processing prompt") (phase, label) = ("reading", "Reading your message");
        else (phase, label) = ("thinking", "Thinking");
        var detail = partialResponse.Length > 0 && tokens.Rate is double rate ? $"{rate:0} tok/s · {tokens.Tokens} tokens" : partialResponse.Length > 0 && tokens.Tokens > 0 ? $"{tokens.Tokens} tokens" : "";
        return new { phase, label, detail, elapsed = time };
    }

    // ---- Saved conversations ---------------------------------------------------------------------
    /// <summary>Saves the current chat (when history saving is on). Attachments are written once, beside the chat.</summary>
    internal void SaveConversation()
    {
        if (!app.Settings.SaveChatHistory || history.Count == 0) return;
        try
        {
            var store = Conversations;
            conversation ??= new Conversation { Title = Conversation.TitleFrom(history.First(m => m.Role == "user").Content), ModelKey = app.Settings.ChatModelKey, ProjectId = activeProjectId };
            conversation.ModelKey = app.Settings.ChatModelKey;
            conversation.Messages = history.Select(m =>
            {
                var meta = Meta(m);
                meta.Stored ??= meta.Attachments.Select(a => store.SaveAttachment(conversation.Id, a)).ToList();
                return new StoredMessage { Role = m.Role, Content = m.Content, Time = meta.Time, Attachments = meta.Stored, Model = meta.Model,
                    InputTokens = meta.Usage?.InputTokens, OutputTokens = meta.Usage?.OutputTokens, Cost = meta.Usage?.Cost };
            }).ToList();
            store.Save(conversation);
            RefreshHistoryList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { app.Server.Log("Chat could not be saved: " + ex.Message); }
    }
    private async Task ForkChatAsync(int index)
    {
        if (chatBusy || app.ChatBar?.Busy == true || index < 0 || index >= history.Count) return;
        if (!app.Settings.SaveChatHistory || conversation is null)
        { await ScriptAsync("showNotice", "Forking requires a locally saved chat. Enable saved chats first."); return; }
        if (!string.IsNullOrWhiteSpace(draftText) || pendingAttachments.Count != 0 || editIndex is not null)
        { await ScriptAsync("showNotice", "Save or clear the current draft and attachments before forking."); return; }
        try
        {
            var source = conversation.Id;
            var store = Conversations;
            var project = CurrentProjectId;
            var tip = history[index];
            // No inference and no writes to the original chat or its attachment folder.
            chatBusy = true; await ScriptAsync("setBusy", true);
            Conversation fork;
            try { fork = await Task.Run(() => store.Fork(source, index, project, tip)); }
            finally { chatBusy = false; await ScriptAsync("setBusy", false); }
            await OpenConversationAsync(fork.Id, saveCurrent: false);
            await ScriptAsync("showNotice", "Fork created locally. The original chat is unchanged.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { await ScriptAsync("showNotice", "Could not create the fork. The original chat was not changed."); }
    }

    internal async Task NewChatAsync()
    {
        if (chatBusy) return;
        SaveConversation(); ResetEdit(); ResetDestinationReview();
        activeProjectId = CurrentProjectId;
        conversation = null; history.Clear(); partialResponse = ""; draftText = ""; pendingAttachments.Clear();
        await SendAttachmentsAsync(); await RestoreChatAsync(); RefreshHistoryList(); RefreshChatProjects();
    }
    internal async Task OpenConversationAsync(string id, bool saveCurrent = true)
    {
        if (chatBusy) return;
        var store = Conversations;
        if (store.Load(id) is not { } loaded) return;
        if (loaded.ProjectId != CurrentProjectId && (pendingAttachments.Count != 0 || !string.IsNullOrWhiteSpace(draftText)))
        { await ScriptAsync("showNotice", "Clear or send the current draft before opening a chat in another project."); return; }
        if (saveCurrent) SaveConversation();
        ResetEdit(); ResetDestinationReview();
        conversation = loaded; history.Clear(); partialResponse = "";
        foreach (var m in loaded.Messages)
        {
            var message = new ChatMessage(m.Role, m.Content);
            chatMeta.AddOrUpdate(message, new ChatMeta
            {
                Time = m.Time, Model = m.Model, Stored = m.Attachments,
                ReadStored = a => store.LoadAttachment(loaded.Id, a),
                Usage = m.InputTokens is { } i && m.OutputTokens is { } o ? new ChatUsage(i, o, m.Cost) : null,
            });
            history.Add(message);
        }
        bool switched = false;
        if (!loaded.ModelKey.Equals(app.Settings.ChatModelKey, StringComparison.OrdinalIgnoreCase) &&
            (ChatModelPicker.ItemsSource as IEnumerable<ChatModelChoice>)?.Any(c => !c.IsHeader && c.Key != AddCloudKey && c.Key.Equals(loaded.ModelKey, StringComparison.OrdinalIgnoreCase)) == true)
        { SelectChatModel(loaded.ModelKey); switched = true; }
        activeProjectId = loaded.ProjectId; RefreshChatProjects();
        await SendChatViewAsync(); await RestoreChatAsync(); RefreshHistoryList();
        if (switched) { UpdateModelPrompt(); await NotifyChatStateAsync(); await ScriptAsync("showNotice", "Switched to " + ChatModelLabel + ", the model this chat used."); }
    }
}
