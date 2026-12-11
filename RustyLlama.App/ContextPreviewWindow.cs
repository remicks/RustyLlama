namespace RustyLlama;

internal sealed class ContextPreviewWindow : Window
{
    internal ContextPreviewWindow(OutgoingContext data)
    {
        Title = "Context usage and inclusion preview"; Width = 840; Height = 730; MinWidth = 530; MinHeight = 470; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBrush"); SetResourceReference(ForegroundProperty, "TextBrush"); SetResourceReference(FontFamilyProperty, "UiFontFamily"); FontSize = 14;
        var grid = new Grid { Margin = new(22) }; grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new()); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new StackPanel { Margin = new(0, 0, 0, 12) }; grid.Children.Add(header);
        AddText(header, data.Model + (data.Cloud ? " - cloud request" : data.External ? " - external local host" : " - managed local model"), 20);
        AddText(header, $"Estimated input: {data.Plan.EstimatedInputTokens:N0} tokens | Reply allowance: {(data.Plan.ReservedOutputTokens > 0 ? data.Plan.ReservedOutputTokens.ToString("N0") : "provider default")} | {data.Plan.Turns.Count}/{data.Plan.CandidateCount} loaded messages included (last is the draft).");
        AddText(header, data.Plan.ContextLimit is int context ? $"Configured context: {context:N0}; {ContextPlanner.SafetyTokens} tokens reserved for safety. Estimated remaining: {data.Plan.EstimatedRemaining:N0}." : $"Provider context limit is not verified. This app's text allowance is {data.Plan.InputBudget:N0} estimated tokens; images/PDFs can require additional tokens.");
        if (data.External) AddText(header, "External context is the saved app allowance; the host's actual loaded context has not been verified.");
        var track = new Grid { Height = 10, Margin = new(0, 10, 0, 8), ClipToBounds = true }; track.SetResourceReference(BackgroundProperty, "RaisedBrush");
        var fill = new Border { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new(5) }; fill.SetResourceReference(Border.BackgroundProperty, "AccentBrush"); track.Children.Add(fill);
        double ratio = data.Plan.ContextLimit is int cap ? (data.Plan.EstimatedInputTokens + (double)data.Plan.ReservedOutputTokens + ContextPlanner.SafetyTokens) / cap : data.Plan.EstimatedInputTokens / (double)data.Plan.InputBudget;
        track.SizeChanged += (_, _) => fill.Width = Math.Clamp(ratio, 0, 1) * track.ActualWidth; header.Children.Add(track);
        System.Windows.Automation.AutomationProperties.SetName(track, "Estimated context usage; not an exact tokenizer measurement");
        AddText(header, data.Plan.BlockReason ?? "Estimated text budget is within the app allowance. The provider/runtime may count tokens differently.");
        var tabs = new TabControl(); Grid.SetRow(tabs, 1); grid.Children.Add(tabs);
        var sources = new StackPanel { Margin = new(12) }; AddTab(tabs, "Sources", sources);
        AddText(sources, "Task preference: " + data.Prompt.Preset.Label + "\n" + data.Prompt.Preset.Instructions);
        AddText(sources, "Project: " + (data.Prompt.ProjectName ?? "none"));
        if (data.Prompt.ProjectInstructions.Length > 0) AddSection(sources, "Included project instructions", data.Prompt.ProjectInstructions);
        AddText(sources, "Project reference allowance: " + (data.Cloud ? "400,000" : "6,000") + " characters. This allowance is separate from total context capacity.");
        foreach (var file in data.Prompt.References) AddSection(sources, file.Name + " - " + (file.ExcludedReason ?? (file.Truncated ? $"shortened to {file.Text.Length:N0} characters" : $"included ({file.Text.Length:N0} characters)")), file.ExcludedReason ?? file.Text);
        AddText(sources, data.Prompt.MemoryEnabled ? $"Memory enabled: {data.Prompt.Memory.Count} items included. These are also sent to a cloud provider when a cloud model is selected." : "Memory is off; no saved memory items are included.");
        if (data.Prompt.Memory.Count > 0) AddSection(sources, "Included saved memory", string.Join("\n", data.Prompt.Memory.Select(m => m.Text)));
        var turns = new StackPanel { Margin = new(12) }; AddTab(tabs, "Conversation", turns);
        AddText(turns, $"{data.Plan.OmittedCount} older loaded messages excluded from this request. They remain in chat/history. No summarization, provider switch or deletion occurs.");
        if (data.Plan.OmittedMediaCount > 0) AddText(turns, $"{data.Plan.OmittedMediaCount} earlier image/PDF attachments will not be re-sent (over the 20 MB per-request media allowance). They stay in the saved chat.");
        var included = data.Plan.IncludedIndexes.ToHashSet();
        for (int i = 0; i < data.Candidates.Count; i++)
        {
            var turn = data.Candidates[i]; bool retained = included.Contains(i);
            string label = (i == data.Candidates.Count - 1 ? "Draft" : "Loaded message " + (i + 1)) + " (" + turn.Role + ") - " + (retained ? "included" : "omitted");
            var attachments = turn.Attachments ?? [];
            string files = attachments.Count == 0 ? "" : "\nAttachments: " + string.Join(", ", attachments.Select(a => $"{a.Name} ({a.Data.LongLength:N0} bytes, {(a.IsText ? "inline text" : "media tokens not counted")})"));
            AddSection(turns, label, turn.Content + files);
        }
        var system = new StackPanel { Margin = new(12) }; AddTab(tabs, "System prompt", system); AddText(system, "This is the composed system text used by the shared request plan. Runtime chat templates can add framing. Text shown here is inert."); system.Children.Add(ReadOnly(data.Prompt.System));
        var footer = new StackPanel { Margin = new(0, 10, 0, 0) }; Grid.SetRow(footer, 2); grid.Children.Add(footer);
        AddText(sources, "Current values are UTF-8 text estimates, not measured token counts. Media and provider/tool overhead are not fully counted. Preview sends no network request and loads no model. Send recomputes the plan from the current draft and settings.");
        if (data.PreviousUsage is { InputTokens: > 0 } usage) AddText(sources, $"Separate previous completed request: {usage.InputTokens:N0} input / {usage.OutputTokens:N0} output tokens reported by its backend. These are not the current draft's counts.");
        else AddText(sources, "No usable backend-reported input count is available for the previous response.");
        AddText(footer, "Estimates only. Nothing is sent by this preview; Send recomputes the plan.");
        var close = new Button { Content = "Close preview", HorizontalAlignment = HorizontalAlignment.Left }; close.Click += (_, _) => Close(); footer.Children.Add(close); Content = grid;
    }
    private static void AddTab(TabControl tabs, string label, Panel panel) => tabs.Items.Add(new TabItem { Header = label, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
    private static void AddText(Panel panel, string text, int size = 14) => panel.Children.Add(new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 8) });
    private static TextBox ReadOnly(string text) => new() { Text = text.Length > 30000 ? text[..30000] + "\n[Display shortened at 30,000 characters; the request still uses the planned content.]" : text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(0, 4, 0, 12) };
    private static void AddSection(Panel panel, string label, string text)
    {
        var section = new Expander { Header = label, Content = ReadOnly(text), Margin = new(0, 5, 0, 10) }; section.SetResourceReference(ForegroundProperty, "TextBrush"); panel.Children.Add(section);
    }
}
