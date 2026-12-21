namespace RustyLlama;

internal sealed class ContextPreviewWindow : DialogWindow
{
    internal RemoteContextSelection ReviewSelection { get; } = new();
    internal ContextPreviewWindow(OutgoingContext data, bool canRequestRemoteReview = false, bool reviewForSend = false) : base("Context preview", 840, 730)
    {
        var grid = new Grid { Margin = new(22) }; grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new()); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new StackPanel { Margin = new(0, 0, 0, 12) }; grid.Children.Add(header);
        header.Children.Add(Heading("Context preview"));
        AddText(header, data.Model + (data.Cloud ? " · cloud request" : data.External ? " · external local host" : " · managed local model"));
        AddText(header, $"Estimated input: {data.Plan.EstimatedInputTokens:N0} tokens · Reply allowance: {(data.Plan.ReservedOutputTokens > 0 ? data.Plan.ReservedOutputTokens.ToString("N0") : "provider default")} · {data.Plan.Turns.Count}/{data.Plan.CandidateCount} loaded messages included (last is the draft).");
        AddText(header, data.Plan.ContextLimit is int context ? $"Configured context: {context:N0}; {ContextPlanner.SafetyTokens} tokens reserved for safety. Estimated remaining: {data.Plan.EstimatedRemaining:N0}." : $"Provider context limit is not verified. This app's text allowance is {data.Plan.InputBudget:N0} estimated tokens; images/PDFs can require additional tokens.");
        if (data.External) AddText(header, "External context is the saved app allowance; the host's actual loaded context has not been verified.");
        var track = new Grid { Height = 10, Margin = new(0, 10, 0, 8), ClipToBounds = true }; track.SetResourceReference(BackgroundProperty, "RaisedBrush");
        var fill = new Border { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new(5) }; fill.SetResourceReference(Border.BackgroundProperty, "AccentBrush"); track.Children.Add(fill);
        double ratio = data.Plan.ContextLimit is int cap ? (data.Plan.EstimatedInputTokens + (double)data.Plan.ReservedOutputTokens + ContextPlanner.SafetyTokens) / cap : data.Plan.EstimatedInputTokens / (double)data.Plan.InputBudget;
        track.SizeChanged += (_, _) => fill.Width = Math.Clamp(ratio, 0, 1) * track.ActualWidth; header.Children.Add(track);
        System.Windows.Automation.AutomationProperties.SetName(track, "Estimated context usage; not an exact tokenizer measurement");
        AddText(header, data.Plan.BlockReason ?? "Estimated text budget is within the app allowance. The provider/runtime may count tokens differently.");
        var tabs = new TabControl(); Grid.SetRow(tabs, 1); grid.Children.Add(tabs);
        if (reviewForSend) AddReviewOptions(tabs, data);
        var sources = new StackPanel { Margin = new(12) }; AddTab(tabs, "Sources", sources);
        AddText(sources, "Task preference: " + data.Prompt.Preset.Label + "\n" + data.Prompt.Preset.Instructions);
        AddText(sources, "Project: " + (data.Prompt.ProjectName ?? "none"));
        if (data.Prompt.ProjectInstructions.Length > 0) AddSection(sources, "Included project instructions", data.Prompt.ProjectInstructions);
        AddText(sources, "Project reference allowance: " + (data.Cloud ? "400,000" : "6,000") + " characters. This allowance is separate from total context capacity.");
        foreach (var file in data.Prompt.References) AddSection(sources, file.Name + " · " + (file.ExcludedReason ?? (file.Truncated ? $"shortened to {file.Text.Length:N0} characters" : $"included ({file.Text.Length:N0} characters)")), file.ExcludedReason ?? file.Text);
        AddText(sources, data.Prompt.MemoryEnabled ? $"Saved memory included in this preview: {data.Prompt.Memory.Count} items." : "No saved memory items are included in this preview.");
        if (data.Cloud || data.External) AddText(sources, "Saved memory and project context are excluded from remote requests unless you explicitly approve sharing them.");
        if (data.Prompt.Memory.Count > 0) AddSection(sources, "Included saved memory", string.Join("\n", data.Prompt.Memory.Select(m => m.Text)));
        if (canRequestRemoteReview)
        {
            var review = new Button { Content = "Choose sources on next send", HorizontalAlignment = HorizontalAlignment.Left };
            review.Click += (_, _) => DialogResult = true;
            sources.Children.Add(review);
        }
        var turns = new StackPanel { Margin = new(12) }; AddTab(tabs, "Conversation", turns);
        AddText(turns, $"{data.Plan.OmittedCount} older loaded messages excluded from this request. They remain in chat/history. No summarization, provider switch or deletion occurs.");
        if (data.Plan.OmittedMediaCount > 0) AddText(turns, $"{data.Plan.OmittedMediaCount} earlier image/PDF attachments will not be re-sent (over the 20 MB per-request media allowance). They stay in the saved chat.");
        var included = data.Plan.IncludedIndexes.ToHashSet();
        for (int i = 0; i < data.Candidates.Count; i++)
        {
            var turn = data.Candidates[i]; bool retained = included.Contains(i);
            string label = (i == data.Candidates.Count - 1 ? "Draft" : "Loaded message " + (i + 1)) + " (" + turn.Role + ") · " + (retained ? "included" : "omitted");
            var attachments = turn.Attachments ?? [];
            string files = attachments.Count == 0 ? "" : "\nAttachments: " + string.Join(", ", attachments.Select(a => $"{a.Name} ({a.Size:N0} bytes, {(a.IsText ? "inline text" : "media tokens not counted")})"));
            AddSection(turns, label, turn.Content + files);
        }
        var system = new StackPanel { Margin = new(12) }; AddTab(tabs, "System prompt", system); AddText(system, "This is the composed system text used by the shared request plan. Runtime chat templates can add framing. Text shown here is inert."); system.Children.Add(ReadOnly(data.Prompt.System));
        AddText(sources, "Current values are UTF-8 text estimates, not measured token counts. Media and provider/tool overhead are not fully counted. Preview sends no network request and loads no model. Send recomputes the plan from the current draft and settings.");
        if (data.PreviousUsage is { InputTokens: > 0 } usage) AddText(sources, $"Separate previous completed request: {usage.InputTokens:N0} input / {usage.OutputTokens:N0} output tokens reported by its backend. These are not the current draft's counts.");
        else AddText(sources, "No usable backend-reported input count is available for the previous response.");
        Button[] actions = [];
        if (reviewForSend)
        {
            CloseButton.Content = "Cancel";
            var accept = new Button { Content = "Review selected sources" };
            accept.Click += (_, _) => DialogResult = true;
            actions = [accept];
        }
        var footer = Footer(Muted(reviewForSend
            ? "Selections apply to this send only. Nothing has been sent."
            : "Estimates only. Nothing is sent by this preview; Send recomputes the plan.", 0), actions);
        Grid.SetRow(footer, 2); grid.Children.Add(footer); Content = grid;
    }
    private void AddReviewOptions(TabControl tabs, OutgoingContext data)
    {
        var panel = new StackPanel { Margin = new(12) };
        AddTab(tabs, "Choose what to send", panel);
        AddText(panel, "Uncheck attachments to leave them out. Saved context below starts unchecked. This does not edit your chat, files or settings.");
        void AddChoice(string title, bool initial, Action<bool> set)
        {
            var choice = new CheckBox { Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap },
                IsChecked = initial, Margin = new(0, 5, 0, 5) };
            choice.Checked += (_, _) => set(true);
            choice.Unchecked += (_, _) => set(false);
            set(initial);
            panel.Children.Add(choice);
        }
        AddText(panel, "Conversation attachments");
        foreach (var (turn, index) in data.Plan.Turns.Select((turn, i) => (turn, i)))
            foreach (var file in turn.Attachments ?? [])
            {
                var prefix = index == data.Plan.Turns.Count - 1 ? "Draft: " : $"Message {data.Plan.IncludedIndexes[index] + 1}: ";
                AddChoice($"{prefix}{file.Name} ({file.Size:N0} bytes)", true,
                    include => { if (include) ReviewSelection.Attachments.Add(file); else ReviewSelection.Attachments.Remove(file); });
            }
        AddText(panel, "Saved project and memory");
        if (data.Prompt.ProjectName is not null)
        {
            AddText(panel, "Selecting project context also shares the project name.");
            if (!string.IsNullOrWhiteSpace(data.Prompt.ProjectInstructions))
                AddChoice("Project instructions", false, include => ReviewSelection.ShareProjectInstructions = include);
            foreach (var (file, index) in data.Prompt.References.Select((file, i) => (file, i)))
                if (file.ExcludedReason is null) AddChoice("Project file: " + file.Name, false,
                    include => { if (include) ReviewSelection.References.Add(index); else ReviewSelection.References.Remove(index); });
        }
        foreach (var (item, index) in data.Prompt.Memory.Select((item, i) => (item, i)))
            AddChoice("Memory: " + (item.Text.Length <= 160 ? item.Text : item.Text[..159] + "… (full text in Sources)"), false,
                include => { if (include) ReviewSelection.Memory.Add(index); else ReviewSelection.Memory.Remove(index); });
    }
    private static void AddTab(TabControl tabs, string label, Panel panel) => tabs.Items.Add(new TabItem { Header = label, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
    private static void AddText(Panel panel, string text, int size = 14) => panel.Children.Add(new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 8) });
    private static TextBox ReadOnly(string text) => new() { Text = text.Length > 30000 ? text[..30000] + "\n[Display shortened at 30,000 characters; the request still uses the planned content.]" : text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(0, 4, 0, 12) };
    private static void AddSection(Panel panel, string label, string text)
    {
        var section = new Expander { Header = label, Content = ReadOnly(text), Margin = new(0, 5, 0, 10) }; section.SetResourceReference(ForegroundProperty, "TextBrush"); panel.Children.Add(section);
    }
}
