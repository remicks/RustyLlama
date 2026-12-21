using RustyLlama;
internal static class ConversationDeletionTests
{
    public static void Run(string root, Action<bool, string> check)
    {
        var store = new ConversationStore(root);
        var original = new Conversation { Title = "synthetic chat" };
        store.Save(original);
        var file = store.SaveAttachment(original.Id, new("test.txt", "text/plain", [1, 2]));
        check(store.LoadAttachment(original.Id, file)?.Data.Length == 2, "Valid stored attachment can be read after selection");
        file.Size = 10;
        check(store.LoadAttachment(original.Id, file) is null, "Saved attachment size mismatch is refused");
        var conflictStage = Path.Combine(root, ".pending-deletion", original.Id, "attachments");
        Directory.CreateDirectory(conflictStage);
        bool failed = false;
        try { store.Delete(original.Id); } catch (IOException) { failed = true; }
        check(failed && store.Load(original.Id) is not null && Directory.Exists(Path.Combine(root, original.Id)),
            "A conflicting pending deletion leaves live chat and attachments intact");
        Directory.Delete(conflictStage);
        check(store.Delete(original.Id) is { Removed: true, CleanupPending: false } && store.List().Count == 0 &&
            !Directory.Exists(Path.Combine(root, ".pending-deletion")),
            "Successful deletion removes metadata, staged attachments and an empty staging directory");
        var good = new Conversation();
        store.Save(good);
        var retryId = Guid.NewGuid().ToString("N");
        var retryStage = Path.Combine(root, ".pending-deletion", retryId);
        Directory.CreateDirectory(Path.Combine(retryStage, "attachments"));
        File.WriteAllText(Path.Combine(retryStage, "attachments", "fixture.txt"), "fixture");
        File.WriteAllText(Path.Combine(retryStage, "chat.json"), "{}");
        check(store.RetryDeletedFiles() is { Removed: 0, CleanupPending: 0, Failed: 0 } &&
            !Directory.Exists(retryStage) && store.Load(good.Id) is not null,
            "Retry cleans an interrupted confirmed deletion without removing live chats");
        if (OperatingSystem.IsWindows())
        {
            var data = store.SaveAttachment(good.Id, new("locked.txt", "text/plain", [1]));
            using (var locked = new FileStream(Path.Combine(root, good.Id, data.File), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var report = store.DeleteAll();
                check(report.Failed + report.CleanupPending == 1, "A Windows-held attachment is reported as pending or failed, never fully deleted");
            }
            check(store.DeleteAll() is { Failed: 0, CleanupPending: 0 } && store.List().Count == 0,
                "Repeating delete after closing the handle completes it");
        }
    }
}
