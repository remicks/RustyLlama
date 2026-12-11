using System.Text;
namespace RustyLlama;

public sealed record ContextPlan(IReadOnlyList<ChatTurn> Turns, IReadOnlyList<int> IncludedIndexes, int CandidateCount, int EstimatedInputTokens, int ReservedOutputTokens, int? ContextLimit, int InputBudget, bool HasUncountedMedia, string? BlockReason, int OmittedMediaCount = 0)
{
    public int OmittedCount => CandidateCount - IncludedIndexes.Count;
    public bool CanSend => BlockReason is null;
    public int? EstimatedRemaining => ContextLimit is int limit ? Math.Max(0, limit - ReservedOutputTokens - 256 - EstimatedInputTokens) : null;
}
/// <summary>One deterministic estimate/selection policy shared by preview and Send. Does not tokenize or invoke any model.</summary>
public static class ContextPlanner
{
    public const int SafetyTokens = 256;
    public const int DraftMaxChars = 24000;
    /// <summary>Images and PDFs sent in one request (about 27 MB as base64), below the cloud providers' request size limits.</summary>
    public const long MediaBudgetBytes = ChatAttachment.MaxBytes;
    public static int EstimateText(string text) => (int)Math.Min(int.MaxValue, ((long)Encoding.UTF8.GetByteCount(text) + 1) / 2);
    private static long Cost(ChatTurn turn)
    {
        long bytes = Encoding.UTF8.GetByteCount(turn.Content);
        foreach (var file in turn.Attachments ?? []) if (file.IsText) bytes += file.Data.LongLength + Encoding.UTF8.GetByteCount(file.Name) + 64;
        return (bytes + 1) / 2 + 16; // Approximate template framing; not a tokenizer count.
    }
    public static ContextPlan Create(string system, IReadOnlyList<ChatTurn> candidates, int? context, int output, bool cloud)
    {
        if (candidates.Count is < 1 or > 10000 || context is < 512 or > 131072 || output < 0 || candidates.Any(t => t.Role is not ("user" or "assistant")) || candidates[^1].Role != "user") throw new ArgumentException("Invalid context plan input.");
        int budget = context is int limit ? Math.Max(0, limit - output - SafetyTokens) : 300000;
        var costs = candidates.Select(Cost).ToArray();
        long systemCost = EstimateText(system) + 16;
        int start = Math.Max(0, candidates.Count - (cloud ? 60 : 20));
        while (start < candidates.Count - 1 && candidates[start].Role != "user") start++;
        long total = systemCost + costs.Skip(start).Sum();
        while (total > budget && start < candidates.Count - 1)
        {
            total -= costs[start++];
            while (start < candidates.Count - 1 && candidates[start].Role != "user") total -= costs[start++];
        }
        string? block = systemCost >= budget ? "Project instructions, reference files, memory and task instructions fill the context allowance. Reduce those sources or increase the local context setting."
            : total > budget ? "The newest message and its text attachments exceed the remaining context allowance. Your draft has been kept; shorten them or increase context." : null;
        var indexes = Enumerable.Range(start, candidates.Count - start).ToArray();
        bool media = indexes.Any(i => candidates[i].Attachments?.Any(a => !a.IsText) == true);
        var turns = indexes.Select(i => candidates[i]).ToArray();
        int omittedMedia = OmitOlderMedia(turns, ref block);
        if (candidates[^1].Content.Length > DraftMaxChars) block = "This message exceeds the app's 24,000-character limit. Your draft has been kept; shorten it before sending.";
        if (!cloud && media) block = "The local chat integration accepts text/code files only. Remove image/PDF attachments or explicitly choose a compatible cloud model.";
        return new(turns, indexes, candidates.Count, (int)Math.Min(total, int.MaxValue), output, context, budget, media, block, omittedMedia);
    }
    /// <summary>Earlier images and PDFs are re-sent newest first while they fit <see cref="MediaBudgetBytes"/>; older ones become a short
    /// text note in that turn (the saved chat keeps them). Blocks the send when the newest message's own media is over the budget.</summary>
    private static int OmitOlderMedia(ChatTurn[] turns, ref string? block)
    {
        int omitted = 0; long used = 0;
        for (int t = turns.Length - 1; t >= 0; t--)
        {
            if (turns[t].Attachments is not { } files || files.All(f => f.IsText)) continue;
            long size = files.Where(f => !f.IsText).Sum(f => f.Data.LongLength);
            if (t == turns.Length - 1)
            {
                used = size;
                if (size > MediaBudgetBytes) block ??= "Images and PDFs in one message can total at most 20 MB. Your draft has been kept; remove some files and send them in another message.";
                continue;
            }
            if (used + size <= MediaBudgetBytes) { used += size; continue; }
            var dropped = files.Where(f => !f.IsText).ToArray(); omitted += dropped.Length;
            turns[t] = turns[t] with { Content = turns[t].Content + "\n\n[Earlier attachment not re-sent: " + string.Join(", ", dropped.Select(f => f.Name)) + "]", Attachments = files.Where(f => f.IsText).ToArray() };
        }
        return omitted;
    }
}
public sealed record ProjectReference(string Name, string Text, bool Truncated, string? ExcludedReason);
