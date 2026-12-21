namespace RustyLlama;

internal sealed record PromptSnapshot(string System, string? ProjectName, string ProjectInstructions, IReadOnlyList<ProjectReference> References, IReadOnlyList<MemoryItem> Memory, bool MemoryEnabled, TaskPreset Preset);
internal sealed class RemoteContextSelection
{
    public HashSet<ContextAttachment> Attachments { get; } = new(ReferenceEqualityComparer.Instance);
    public HashSet<int> References { get; } = [];
    public HashSet<int> Memory { get; } = [];
    public bool ShareProjectInstructions { get; set; }
}
internal sealed record OutgoingContext(string Model, bool Cloud, bool External, PromptSnapshot Prompt, IReadOnlyList<ContextTurn> Candidates, ContextSelection Plan, ReplySettings Reply, ChatUsage? PreviousUsage);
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
        var candidates = history.Take(cut).Select(m => new ContextTurn(m.Role, m.Content, m.Role == "user" ? Meta(m).AttachmentCandidates() : null)).ToList();
        candidates.Add(new("user", text, regenerate ? Meta(history[cut]).AttachmentCandidates() : files.Select(ContextAttachment.FromMemory).ToArray()));
        var plan = ContextPlanner.Select(prompt.System, candidates, context, output, cloud);
        var previous = history.LastOrDefault(m => m.Role == "assistant" && Meta(m).Model == ChatModelLabel);
        return new(ChatModelLabel, cloud, ExternalSelected, prompt, candidates, plan, reply, previous is null ? null : Meta(previous).Usage);
    }
    private static OutgoingContext SelectReviewedContext(OutgoingContext reviewed, RemoteContextSelection selection)
    {
        var original = reviewed.Prompt;
        var references = original.References.Where((f, i) => f.ExcludedReason is null && selection.References.Contains(i)).ToArray();
        var memory = original.Memory.Where((_, i) => selection.Memory.Contains(i)).ToArray();
        var instructions = selection.ShareProjectInstructions ? original.ProjectInstructions : "";
        var project = original.ProjectName is not null && (selection.ShareProjectInstructions || references.Length > 0)
            ? new Project { Name = original.ProjectName, Instructions = instructions } : null;
        var system = SystemPrompt.Build(project, references.Select(f => (f.Name, f.Text)).ToArray(), memory) + "\n\nTask preference: " + original.Preset.Instructions;
        var prompt = original with { System = system, ProjectName = project?.Name, ProjectInstructions = instructions, References = references, Memory = memory, MemoryEnabled = memory.Length > 0 };
        var plan = ContextPlanner.FilterReviewed(reviewed.Plan, reviewed.Candidates, prompt.System, selection.Attachments, reviewed.Cloud);
        return reviewed with { Prompt = prompt, Plan = plan };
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
                    await ShowPageNoticeAsync("Your next send will let you choose which eligible files and saved context to share. Nothing has been sent.", "Context preview");
                }
            }
            else if (preview.Notice is { } notice) await ShowPageNoticeAsync(notice, "Context preview");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.Text.Json.JsonException) { Dialogs.Problem(this, "Couldn't prepare the context preview. " + ex.Message, "Context preview"); }
    }
}
