using System.Text;
using RustyLlama;

internal static class ProjectChatToolsTests
{
    internal static async Task RunAsync(string root, Action<bool, string> check)
    {
        var cloud = new ChatDestination("cloud", "provider/account/model", "Synthetic cloud");
        var projects = new ProjectStore(Path.Combine(root, "projects"));
        var project = new Project { Name = "Fixture" };
        projects.Save(project);
        check(ProjectDestinationPolicy.Allows(project.Id, projects.Get(project.Id), ChatDestination.Managed) &&
              !ProjectDestinationPolicy.Allows(project.Id, projects.Get(project.Id), cloud), "Project destinations default to managed-local");
        File.WriteAllText(Path.Combine(projects.Folder, project.Id, "project.json"),
            System.Text.Json.JsonSerializer.Serialize(new { id = project.Id, name = "Old project" }));
        check(!ProjectDestinationPolicy.Allows(project.Id, projects.Get(project.Id), cloud), "Legacy project without an allowlist denies remote routes");
        project.Destinations = [new(cloud.Kind, cloud.Identity, cloud.Display)];
        projects.Save(project);
        check(ProjectDestinationPolicy.Allows(project.Id, projects.Get(project.Id), cloud) &&
              !ProjectDestinationPolicy.Allows(project.Id, projects.Get(project.Id), cloud with { Identity = "provider/otherAccount/model" }) &&
              !ProjectDestinationPolicy.Allows(project.Id, projects.Get(project.Id), cloud with { Kind = "connected" }) &&
              !ProjectDestinationPolicy.Allows(project.Id, null, cloud),
              "Persisted policy matches exact destination and denies changed account, kind and missing project");
        var store = new ConversationStore(Path.Combine(root, "chats"));
        var original = new Conversation { Title = "Original", ProjectId = project.Id };
        var file = ChatAttachment.FromBytes("sample.txt", Encoding.UTF8.GetBytes("synthetic attachment"));
        original.Messages.Add(new() { Role = "user", Content = "fixture", Attachments = [store.SaveAttachment(original.Id, file)] });
        original.Messages.Add(new() { Role = "assistant", Content = "only in original" });
        store.Save(original);
        var before = File.ReadAllBytes(Path.Combine(store.Folder, original.Id + ".json"));
        var fork = store.Fork(original.Id, 0, project.Id);
        var stored = store.Load(fork.Id)!;
        check(fork.Id != original.Id && stored.ProjectId == project.Id && stored.Title == "Fork: Original" &&
            stored.Messages.Count == 1 && before.SequenceEqual(File.ReadAllBytes(Path.Combine(store.Folder, original.Id + ".json"))),
            "Fork saves only the selected prefix, preserves project, and does not rewrite the original");
        check(store.LoadAttachment(fork.Id, stored.Messages[0].Attachments[0])?.Data.SequenceEqual(file.Data) == true,
            "Fork owns a separate durable attachment copy");
        bool rejected = false;
        try { store.Fork(original.Id, 0, "different project"); } catch (InvalidDataException) { rejected = true; }
        check(rejected, "Fork rejects a mismatched project scope");
        var bad = new Conversation { ProjectId = project.Id };
        bad.Messages.Add(new() { Role = "user", Content = "broken", Attachments = [
            store.SaveAttachment(bad.Id, file), new StoredAttachment { File = "missing.txt", Name = "missing.txt", Size = 9 }] });
        store.Save(bad);
        var filesBefore = Directory.EnumerateFileSystemEntries(store.Folder).Order().ToArray();
        bool unavailable = false;
        try { store.Fork(bad.Id, 0, project.Id); } catch (IOException) { unavailable = true; }
        check(unavailable && filesBefore.SequenceEqual(Directory.EnumerateFileSystemEntries(store.Folder).Order()),
            "Fork with a missing attachment leaves no partial chat or copied files");
        File.WriteAllText(Path.Combine(projects.Folder, project.Id, "project.json"), "broken JSON");
        check(!ProjectDestinationPolicy.Allows(project.Id, projects.Get(project.Id), cloud), "Malformed project policy fails closed");
        var bench = await OfflineBenchmark.RunAsync();
        check(bench.Chunks == 16 && bench.FirstChunk > TimeSpan.Zero && bench.Decode > TimeSpan.Zero &&
            bench.Text.StartsWith("**Demo 1**:") && bench.Text.Contains("**Demo 16**:"), "Offline benchmark measures a bounded synthetic stream");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        bool stopped = false;
        try { await OfflineBenchmark.RunAsync(cancellation.Token); } catch (OperationCanceledException) { stopped = true; }
        check(stopped, "Offline benchmark honors cancellation");
    }
}
