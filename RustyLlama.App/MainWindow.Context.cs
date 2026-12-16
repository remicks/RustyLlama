namespace RustyLlama;

internal sealed record PromptSnapshot(string System, string? ProjectName, string ProjectInstructions, IReadOnlyList<ProjectReference> References, IReadOnlyList<MemoryItem> Memory, bool MemoryEnabled, TaskPreset Preset);
internal sealed record OutgoingContext(string Model, bool Cloud, bool External, PromptSnapshot Prompt, IReadOnlyList<ChatTurn> Candidates, ContextPlan Plan, ReplySettings Reply, ChatUsage? PreviousUsage);
public partial class MainWindow
{
    private PromptSnapshot BuildPromptSnapshot(bool cloud, TaskPreset? shortcutPreset = null, bool includeSavedContext = true)
    {
        var project = includeSavedContext ? Projects.Get(CurrentProjectId) : null;
        var files = project is null ? [] : Projects.ReadFileDetails(project, cloud ? 400000 : 6000);
        var memory = includeSavedContext && app.Settings.MemoryEnabled ? Memory.Load() : [];
        var preset = shortcutPreset ?? TaskPresets.Find(app.Settings.TaskPreset, app.Settings);
        var system = SystemPrompt.Build(project, files.Where(f => f.ExcludedReason is null).Select(f => (f.Name, f.Text)).ToArray(), memory) + "\n\nTask preference: " + preset.Instructions;
        return new(system, project?.Name, project?.Instructions ?? "", files, memory, includeSavedContext && app.Settings.MemoryEnabled, preset);
    }
    private OutgoingContext PrepareOutgoingContext(string text, IReadOnlyList<ChatAttachment> files, bool regenerate = false, TaskPreset? shortcutPreset = null, bool shareSavedContext = false)
    {
        bool cloud = CloudSelected;
        var prompt = BuildPromptSnapshot(cloud, shortcutPreset, DestinationConsent.AllowsSavedContext(cloud || ExternalSelected, shareSavedContext));
        var selectedReply = CurrentReplySettings;
        var reply = new ReplySettings { MaxTokens = selectedReply.MaxTokens, Temperature = selectedReply.Temperature };
        int? context = cloud ? null : SelectedExternalModel?.Context ?? (app.Server.IsReady ? app.Server.ActiveProfile : Selected)?.Context ?? 8192;
        int output = cloud ? reply.MaxTokens : ReplyLimits.Local(context!.Value, reply.MaxTokens);
        int cut = regenerate ? history.FindLastIndex(m => m.Role == "user") : editIndex ?? history.Count;
        if (cut < 0 || cut > history.Count) cut = history.Count;
        var candidates = history.Take(cut).Select(m => new ChatTurn(m.Role, m.Content, m.Role == "user" ? Meta(m).Attachments : null)).ToList();
        candidates.Add(new("user", text, files));
        var plan = ContextPlanner.Create(prompt.System, candidates, context, output, cloud);
        var previous = history.LastOrDefault(m => m.Role == "assistant" && Meta(m).Model == ChatModelLabel);
        return new(ChatModelLabel, cloud, ExternalSelected, prompt, candidates, plan, reply, previous is null ? null : Meta(previous).Usage);
    }
    /// <summary>Remote destinations get saved memory and project context only when the user shares it for that request, even when the project
    /// allows the destination (allowing a destination never shares context). Say so once per chat and destination instead of leaving it out silently.</summary>
    private string? HeldBackContextNotice(ChatDestination destination, OutgoingContext sending)
    {
        if (!destination.IsRemote || sending.Prompt.ProjectName is not null || sending.Prompt.Memory.Count > 0 || heldBackNoticeFor == destination) return null;
        var project = Projects.Get(CurrentProjectId);
        bool projectContext = project is not null && (project.Instructions.Trim().Length > 0 || project.Files.Count > 0);
        bool memory = app.Settings.MemoryEnabled && Memory.Load().Count > 0;
        if (!projectContext && !memory) return null;
        var what = projectContext && memory ? "Project instructions, reference files and saved memory were" : projectContext ? "Project instructions and reference files were" : "Saved memory was";
        return what + " not sent to " + destination.Display + ". To share them for one request, open Context preview and choose Review saved context on next send.";
    }
    private (OutgoingContext? Context, string? Notice) PrepareDraftPreview(string text, IReadOnlyList<ChatAttachment> files)
    {
        var draft = TaskPresets.ResolveDraft(text, app.Settings);
        if (draft.ChangesPresetOnly(files.Count))
            return (null, $"Sending this shortcut only selects {draft.ShortcutPreset!.Label}; it does not send a request.");
        return (PrepareOutgoingContext(draft.Text, files, shortcutPreset: draft.ShortcutPreset), null);
    }

    private async void ContextPreviewClick(object sender, RoutedEventArgs e)
    {
        if (chatBusy || app.ChatBar?.Busy == true) { await ShowPageNoticeAsync("Finish the active reply before previewing the next request.", "Context preview"); return; }
        try
        {
            var text = draftText;
            if (web?.CoreWebView2 is { } core)
                text = System.Text.Json.JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("promptBox.value")) ?? text;
            if (chatBusy || app.ChatBar?.Busy == true) return;
            var preview = PrepareDraftPreview(text, pendingAttachments.ToArray());
            if (preview.Context is { } context)
            {
                var destination = CurrentDestination();
                if (new ContextPreviewWindow(context, canRequestRemoteReview: destination.IsRemote) { Owner = this }.ShowDialog() == true &&
                    destination == CurrentDestination())
                {
                    reviewSavedContextFor = destination;
                    await ShowPageNoticeAsync("Your next send will ask whether to share saved memory and project context. Nothing has been sent.", "Context preview");
                }
            }
            else if (preview.Notice is { } notice) await ShowPageNoticeAsync(notice, "Context preview");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.Text.Json.JsonException) { Dialogs.Problem(this, "Couldn't prepare the context preview. " + ex.Message, "Context preview"); }
    }
}
