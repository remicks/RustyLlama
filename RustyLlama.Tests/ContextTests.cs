using RustyLlama;
using System.Text;
internal static class ContextTests
{
    public static void Run(string root, Action<bool, string> check)
    {
        var simple = ContextPlanner.Create("system", [new("user", "hello")], 4096, 1024, false);
        check(simple.CanSend && simple.OmittedCount == 0 && simple.ReservedOutputTokens == 1024 && simple.ContextLimit == 4096, "Context plan reserves reply and safety space and retains a small draft");
        var file = new ChatAttachment("large.cs", "text/plain", Encoding.UTF8.GetBytes(new string('x', 20000)));
        var blocked = ContextPlanner.Create("system", [new("user", "small message", [file])], 4096, 1024, false);
        check(!blocked.CanSend && blocked.BlockReason!.Contains("draft has been kept"), "Context budget counts current text attachments and rejects an oversized draft before mutation");
        var candidates = new List<ChatTurn> { new("user", "old", [file]), new("assistant", "old answer"), new("user", "new") };
        var trimmed = ContextPlanner.Create("system", candidates, 4096, 1024, false);
        check(trimmed.CanSend && trimmed.IncludedIndexes.SequenceEqual(new[] { 2 }) && candidates.Count == 3, "Context selection counts historical attachments, omits whole old exchanges and never deletes stored history");
        var many = Enumerable.Range(0, 25).Select(i => new ChatTurn(i % 2 == 0 ? "user" : "assistant", "small")).ToArray();
        var window = ContextPlanner.Create("system", many, 8192, 1024, false);
        check(window.Turns.Count <= 20 && window.Turns[0].Role == "user" && window.Turns[^1] == many[^1], "Context window limits retain the draft and start on a user turn");
        check(!ContextPlanner.Create(new string('s', 9000), [new("user", "new")], 4096, 1024, false).CanSend, "System instructions, memory and project sources share the same input allowance");
        var media = new ChatAttachment("screenshot.png", "image/png", [1,2,3]);
        var cloud = ContextPlanner.Create("system", [new("user", "image", [media])], null, 0, true);
        check(cloud.ContextLimit is null && cloud.EstimatedRemaining is null && cloud.HasUncountedMedia, "Cloud context remains unknown and media is explicitly outside the text-token estimate");
        check(!ContextPlanner.Create("system", [new("user", "image", [media])], 8192, 1024, false).CanSend, "Context preview does not imply that unsupported local image attachments can be sent");
        check(!ContextPlanner.Create("system", [new("user", new string('x', 24001))], null, 0, true).CanSend, "Preview and Send share the same maximum draft length even with unknown cloud context");
        var oldPdf = new ChatAttachment("old.pdf", "application/pdf", new byte[12_000_000]);
        var newImage = new ChatAttachment("new.png", "image/png", new byte[12_000_000]);
        var mediaPlan = ContextPlanner.Create("system", [new("user", "first", [oldPdf]), new("assistant", "ok"), new("user", "second", [newImage])], null, 0, true);
        check(mediaPlan.CanSend && mediaPlan.OmittedMediaCount == 1 && mediaPlan.Turns[0].Attachments!.Count == 0 && mediaPlan.Turns[0].Content.Contains("old.pdf") && mediaPlan.Turns[2].Attachments!.Count == 1,
            "Earlier images/PDFs beyond the per-request media allowance are replaced by a note instead of being re-sent every turn");
        var tooMuch = ContextPlanner.Create("system", [new("user", "two", [oldPdf, newImage])], null, 0, true);
        check(!tooMuch.CanSend && tooMuch.BlockReason!.Contains("20 MB"), "A single message whose images/PDFs exceed the media allowance is refused before sending, keeping the draft");
        check(ContextPlanner.EstimateText("你好世界") > ContextPlanner.EstimateText("abcd"), "Context estimates account for UTF-8 bytes rather than treating multilingual characters as ASCII");
        var store = new ProjectStore(root); var project = new Project { Name = "Context fixture" }; store.Save(project);
        store.AddFile(project, new ChatAttachment("first.txt", "text/plain", Encoding.UTF8.GetBytes("123456789")));
        store.AddFile(project, new ChatAttachment("second.txt", "text/plain", Encoding.UTF8.GetBytes("rest")));
        var details = store.ReadFileDetails(project, 5);
        check(details[0].Text == "12345" && details[0].Truncated && details[1].ExcludedReason!.Contains("allowance"), "Source preview identifies shortened and excluded project references using bounded reads");
        File.Delete(Path.Combine(root, project.Id, "first.txt"));
        check(store.ReadFileDetails(project, 5)[0].ExcludedReason == "File missing", "Unavailable reference files are identified rather than silently shown as included");
    }
}
