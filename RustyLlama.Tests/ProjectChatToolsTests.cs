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
        // Rules are tied to the destination, not the key: an old rule made with today's key moves to the stable identity once.
        var oldRule = ChatDestination.LegacyIdentity("Anthropic", "claude-fixture", "sk-ant-api03-OLDKEYOLDKEYOLDKEY");
        var stable = new ChatDestination("cloud", ChatDestination.StableIdentity("Anthropic", "claude-fixture"), "Anthropic (Fixture)", "revision-1");
        var legacyProject = new Project { Name = "Legacy rules", Destinations = [new("cloud", oldRule, "Anthropic (Fixture)"), new("connected", ChatDestination.LegacyIdentity("LMStudio", "engine", "http://127.0.0.1:1234", "model", "blob"), "Other kind")] };
        check(stable.Identity.StartsWith(ChatDestination.StablePrefix, StringComparison.Ordinal) && stable.Identity == ChatDestination.StableIdentity("Anthropic", "claude-fixture") &&
              !ProjectDestinationPolicy.Allows(legacyProject.Id, legacyProject, stable) && ProjectDestinationPolicy.HasLegacyRule(legacyProject, "cloud") &&
              !ProjectDestinationPolicy.MigrateLegacy(legacyProject, stable, ChatDestination.LegacyIdentity("Anthropic", "claude-fixture", "sk-ant-api03-NEWKEYNEWKEYNEWKEY")) &&
              !ProjectDestinationPolicy.MigrateLegacy(legacyProject, cloud, oldRule),
              "An old key-bound rule is recognised and is not migrated for a different key or a non-stable destination");
        projects.Save(legacyProject);
        check(ProjectDestinationPolicy.MigrateLegacy(legacyProject, stable, oldRule) && ProjectDestinationPolicy.Allows(legacyProject.Id, legacyProject, stable) &&
              ProjectDestinationPolicy.Allows(legacyProject.Id, legacyProject, stable with { Credential = "revision-2" }) &&
              !ProjectDestinationPolicy.HasLegacyRule(legacyProject, "cloud") && ProjectDestinationPolicy.HasLegacyRule(legacyProject, "connected") &&
              legacyProject.Destinations!.Count == 2 && legacyProject.Destinations![0].Label == "Anthropic (Fixture)",
              "Migrating keeps the rule's place and label, and later key changes keep the project's permission");
        projects.Save(legacyProject);
        check(!File.ReadAllText(Path.Combine(projects.Folder, legacyProject.Id, "project.json")).Contains(oldRule, StringComparison.Ordinal) &&
              ProjectDestinationPolicy.Allows(legacyProject.Id, projects.Get(legacyProject.Id), stable), "A migrated project no longer stores the key-bound hash and reloads with the stable rule");
        var consent = new DestinationConsent(); consent.Record(stable);
        check(!consent.RequiresConsent(stable) && consent.RequiresConsent(stable with { Credential = "revision-2" }),
              "A re-saved key or credential still asks for review in the open chat, without touching project rules");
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
