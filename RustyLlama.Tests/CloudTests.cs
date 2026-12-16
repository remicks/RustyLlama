using System.Text;
using Anthropic.Models.Beta.Messages;
using RustyLlama;
internal static class CloudTests
{
    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        var consent = new DestinationConsent();
        var cloud = new ChatDestination("cloud", "provider/account/model-A", "Provider");
        var host = new ChatDestination("connected", "http://localhost:1234/model", "Connected server");
        check(!consent.RequiresConsent(ChatDestination.Managed) && consent.RequiresConsent(cloud) && consent.RequiresConsent(host),
            "New chats require destination approval before using any non-managed backend");
        consent.Record(host);
        check(!consent.RequiresConsent(host with { Display = "Renamed" }) &&
              consent.RequiresConsent(host with { Identity = "http://localhost:5678/model" }) && consent.RequiresConsent(cloud),
              "Consent binds to route identity, not display labels; switching servers or providers requires review");
        consent.Record(ChatDestination.Managed);
        check(consent.RequiresConsent(host), "Sending locally invalidates an old remote consent");
        check(DestinationConsent.AllowsSavedContext(false, false) && !DestinationConsent.AllowsSavedContext(true, false) &&
              DestinationConsent.AllowsSavedContext(true, true), "Saved memory and project context require explicit remote sharing");
        consent.Record(cloud); consent.Reset();
        check(consent.RequiresConsent(cloud), "Starting or reopening a conversation resets remote consent");

        Directory.CreateDirectory(root);
        // Keys: DPAPI-encrypted, never stored in plain text, validated by shape.
        var keys = new CloudKeyStore(Path.Combine(root, "local"));
        const string fakeClaude = "sk-ant-api03-TESTKEYTESTKEYTESTKEY", fakeOpenAI = "sk-proj-TESTKEYTESTKEYTESTKEY";
        keys.Set(CloudProvider.Anthropic, fakeClaude); keys.Set(CloudProvider.OpenAI, " " + fakeOpenAI + " ");
        var raw = File.ReadAllBytes(Path.Combine(root, "local", "cloud-keys.dat"));
        check(keys.Get(CloudProvider.Anthropic) == fakeClaude && keys.Get(CloudProvider.OpenAI) == fakeOpenAI && !Encoding.UTF8.GetString(raw).Contains("TESTKEY") && !Encoding.Unicode.GetString(raw).Contains("TESTKEY"),
              "Cloud API keys are encrypted for this Windows user and read back");
        bool rejected = false; try { keys.Set(CloudProvider.Anthropic, "sk-proj-not-an-anthropic-key-123"); } catch (ArgumentException) { rejected = true; }
        keys.Remove(CloudProvider.OpenAI);
        check(rejected && !keys.Has(CloudProvider.OpenAI) && keys.Has(CloudProvider.Anthropic), "Keys of the wrong shape are refused and keys can be removed");
        check(keys.Saved() == (true, false) && keys.Revision().Length > 0 && !keys.Revision().Contains("TESTKEY") && new CloudKeyStore(Path.Combine(root, "no-keys")).Revision() == "",
              "Which providers have keys is read in one pass, and the key revision stamp holds no key");
        var keyFile = Path.Combine(root, "local", "cloud-keys.dat"); bool blocked = false;
        using (new FileStream(keyFile, FileMode.Open, FileAccess.Read, FileShare.None))
            try { keys.Set(CloudProvider.OpenAI, fakeOpenAI); } catch (IOException) { blocked = true; }
        check(blocked && keys.Get(CloudProvider.Anthropic) == fakeClaude && !keys.Has(CloudProvider.OpenAI), "A key file that can't be read right now is never overwritten, so other saved keys survive");
        File.WriteAllBytes(keyFile, [1, 2, 3]);
        keys.Set(CloudProvider.OpenAI, fakeOpenAI);
        check(keys.Get(CloudProvider.OpenAI) == fakeOpenAI && Directory.GetFiles(Path.Combine(root, "local"), "cloud-keys.dat.*.unreadable").Length == 1, "A damaged key file is kept aside before new keys are saved");
        keys.Remove(CloudProvider.OpenAI); keys.Set(CloudProvider.Anthropic, fakeClaude);
        check(ChatText.Friendly(new Exception("401 invalid x-api-key sk-ant-api03-SECRETSECRETSECRET"), "Claude").Contains("rejected the API key") &&
              !ChatText.Friendly(new Exception("weird failure with sk-proj-SECRETSECRETSECRET123"), "OpenAI").Contains("SECRETSECRET"),
              "Cloud errors become short messages and never show an API key");

        // Catalog: current Claude models, OpenAI listing filtered to chat models, prices only where known.
        var listed = CloudCatalog.OpenAIFromListing(["gpt-6.2-sol", "gpt-image-2", "text-embedding-3-large", "gpt-5.4-mini", "gpt-realtime", "whisper-1", "o3", "gpt-6.2-sol-2026-09-01"]);
        check(CloudCatalog.Claude.Select(m => m.Id).SequenceEqual(["claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5"]) &&
              listed.Select(m => m.Id).SequenceEqual(["gpt-5.4-mini", "gpt-6.2-sol", "o3"]) && listed.Single(m => m.Id == "o3").InputPerMillion is null &&
              CloudCatalog.Claude[1].Cost(1_000_000, 100_000) == 3.00m && CloudCatalog.Find("openai:o3")?.Id == "o3",
              "Cloud model list: current Claude models, OpenAI chat models only, and cost estimates");

        // Dropped or pasted files: same type and size rules as picked files, and only a plain file name is kept.
        var dropped = ChatAttachment.FromBytes(@"..\..\evil\notes.md", Encoding.UTF8.GetBytes("hi"));
        bool refusedExe = false, refusedBig = false, refusedEmpty = false;
        try { ChatAttachment.FromBytes("tool.exe", [1]); } catch (NotSupportedException) { refusedExe = true; }
        try { ChatAttachment.FromBytes("big.png", new byte[ChatAttachment.MaxBytes + 1]); } catch (IOException) { refusedBig = true; }
        try { ChatAttachment.FromBytes("empty.txt", []); } catch (IOException) { refusedEmpty = true; }
        check(dropped.Name == "notes.md" && dropped.IsText && ChatAttachment.FromBytes("Screenshot 2026-12-04.png", [0x89]).IsImage && refusedExe && refusedBig && refusedEmpty &&
              ChatAttachment.SafeName("a\u0001b<>.txt") == "ab.txt" && ChatAttachment.SafeName("...") == "file",
              "Dropped and pasted files keep the attachment rules and a safe file name");
        // Attachments.
        var png = Path.Combine(root, "pic.png"); File.WriteAllBytes(png, [0x89, 0x50, 0x4E, 0x47]);
        var code = Path.Combine(root, "main.cs"); File.WriteAllText(code, "class A {}");
        var exe = Path.Combine(root, "tool.exe"); File.WriteAllText(exe, "MZ");
        var a1 = ChatAttachment.FromFile(png); var a2 = ChatAttachment.FromFile(code);
        bool exeRefused = false; try { ChatAttachment.FromFile(exe); } catch (NotSupportedException) { exeRefused = true; }
        check(a1.IsImage && a1.MediaType == "image/png" && a2.IsText && exeRefused, "Attachments accept images, PDFs and text/code files and refuse others");
        var turn = new ChatTurn("user", "What is this?", [a1, a2]);
        var blocks = AnthropicChatBackend.UserContent(turn);
        check(blocks.Count == 3 && blocks[0].Value is BetaImageBlockParam && blocks[1].Value is BetaRequestDocumentBlock && blocks[2].Value is BetaTextBlockParam t && t.Text == "What is this?",
              "Claude requests carry images, documents and the message text");
        check(ChatText.WithTextAttachments(turn).Contains("Attached file main.cs") && ChatText.WithTextAttachments(turn).Contains("class A {}"), "Text attachments are inlined for text-only models");
        bool localRefused = false;
        try { await new LocalChatBackend(new ModelServer(new ProfileStore(Path.Combine(root, "srv")), false)).StreamAsync("s", [turn], new(), new Progress<string>(), default); }
        catch (NotSupportedException ex) { localRefused = ex.Message.Contains("cloud model"); }
        check(localRefused, "Local models explain that images and PDFs need a cloud model");

        // Saved conversations with attachments.
        var chats = new ConversationStore(Path.Combine(root, "Chats"));
        var c = new Conversation { Title = Conversation.TitleFrom("  How do I   reverse a linked list in C# without recursion, step by step please?  "), ModelKey = "anthropic:claude-sonnet-5-5" };
        var stored = chats.SaveAttachment(c.Id, a1);
        c.Messages.Add(new StoredMessage { Role = "user", Content = "reverse a list", Attachments = [stored] });
        c.Messages.Add(new StoredMessage { Role = "assistant", Content = "Use three pointers.", Model = "Claude Sonnet 5.5", InputTokens = 10, OutputTokens = 5, Cost = 0.0001m });
        chats.Save(c);
        var back = chats.Load(c.Id)!;
        check(c.Title.Length <= 60 && c.Title.EndsWith("…") && back.Messages.Count == 2 && back.Messages[1].Cost == 0.0001m && chats.LoadAttachment(c.Id, back.Messages[0].Attachments[0])?.Data.Length == 4,
              "Chats are saved with their attachments, models and costs");
        check(chats.Search("three pointers").Count == 1 && chats.Search("nothing like this").Count == 0 && chats.List().Single().Messages == 2, "Saved chats can be listed and searched");
        c.Messages.Add(new StoredMessage { Role = "user", Content = "and a doubly linked one?" }); chats.Save(c);
        var sameFile = Path.Combine(root, "Chats", c.Id + ".json");
        var edited = File.ReadAllText(sameFile).Replace("Use three pointers.", "Use two pointers instead.");
        File.WriteAllText(sameFile, edited); File.SetLastWriteTimeUtc(sameFile, DateTime.UtcNow.AddMinutes(1));
        check(new ConversationStore(Path.Combine(root, "Chats")).List().Single().Messages == 3 && chats.Search("doubly linked").Count == 1 &&
              chats.Search("two pointers instead").Count == 1 && chats.Search("three pointers").Count == 0,
              "Chat search sees new messages and files changed on disk (the remembered index never goes stale)");
        // Rename, pin and export.
        var older = new Conversation { Title = "Older chat" }; older.Messages.Add(new StoredMessage { Role = "user", Content = "hi" }); chats.Save(older);
        older.Updated = DateTime.Now.AddDays(-3); chats.Save(older, touch: false);
        var keptDate = chats.Load(older.Id)!.Updated;
        check(chats.List()[0].Id == c.Id && chats.SetPinned(older.Id, true) && chats.List()[0].Id == older.Id && chats.List()[0].Pinned && chats.Search("hi")[0].Id == older.Id &&
              chats.Load(older.Id)!.Updated == keptDate, "Pinned chats stay on top, in search too, without changing their date");
        check(chats.Rename(older.Id, "   Plan   the\n release  ") == "Plan the release" && chats.Rename(older.Id, "   ") == "Plan the release" && chats.Rename(older.Id, new string('x', 300))!.Length == 120 &&
              chats.Rename("0123456789abcdef0123456789abcdef", "gone") is null, "Renaming tidies spaces, ignores blank names, caps the length and skips missing chats");
        chats.Delete(older.Id);
        var md = ChatExport.ToMarkdown(chats.Load(c.Id)!); var json = ChatExport.ToJson(chats.Load(c.Id)!);
        check(md.StartsWith("# " + c.Title + "\n") && md.Contains("**You** · ") && md.Contains("**Claude Sonnet 5.5** · ") && md.Contains("Attached: " + a1.Name + " (") && md.Contains("Use two pointers instead.") && !md.Contains("\r"),
              "Markdown export has the title, who said what, attachment names and the text");
        using (var doc = System.Text.Json.JsonDocument.Parse(json))
            check(doc.RootElement.GetProperty("format").GetString() == "rustyllama-chat" && doc.RootElement.GetProperty("messages").GetArrayLength() == 3 &&
                  !json.Contains("\"data\"", StringComparison.OrdinalIgnoreCase) && doc.RootElement.GetProperty("messages")[0].GetProperty("attachments")[0].GetProperty("name").GetString() == a1.Name,
                  "JSON export has every message and lists attachments without their contents");
        var unsafeName = ChatExport.FileName(new Conversation { Title = "a/b:c*?\"<>|" }, "md");
        check(unsafeName.StartsWith("a-b-c") && unsafeName.EndsWith(".md") && unsafeName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0, "Export file names are safe on Windows");
        check(ChatExport.FileName(new Conversation { Title = "..." }, "json") == "chat.json", "An export of an untitled chat gets a plain name");
        bool badId = false; try { chats.Load("../../escape"); } catch (ArgumentException) { badId = true; }
        chats.Delete(c.Id);
        check(badId && chats.List().Count == 0 && !Directory.Exists(Path.Combine(root, "Chats", c.Id)), "Deleting a chat removes its files; ids cannot point outside the folder");

        // Projects and memory (framework for step 2) feed the system prompt.
        var projects = new ProjectStore(Path.Combine(root, "Projects"));
        var project = new Project { Name = "RustyLlama", Instructions = "Answer in British English." }; projects.Save(project);
        projects.AddFile(project, new ChatAttachment("notes.md", "text/plain", Encoding.UTF8.GetBytes("Release on Fridays.")));
        var memory = new MemoryStore(Path.Combine(root, "mem")); memory.Add("My GPU is a Radeon RX 9070 XT.");
        var prompt = SystemPrompt.Build(projects.Get(project.Id), projects.ReadFiles(project, 10_000), memory.Load());
        check(prompt.StartsWith(SystemPrompt.Base) && prompt.Contains("Radeon RX 9070 XT") && prompt.Contains("British English") && prompt.Contains("Release on Fridays") && projects.ReadFiles(project, 7).Single().Text == "Release",
              "Projects and memory build the system prompt, with reference files capped for small contexts");
        projects.RemoveFile(project, "notes.md");
        check(projects.Get(project.Id)!.Files.Count == 0 && projects.ReadFiles(project, 10_000).Count == 0 && !File.Exists(Path.Combine(root, "Projects", project.Id, "notes.md")), "Removing a project file deletes it");
        projects.AddFile(project, new ChatAttachment("project.json", "text/plain", Encoding.UTF8.GetBytes("{\"Name\":\"hijacked\"}")));
        check(projects.Get(project.Id) is { Name: "RustyLlama" } kept && kept.Files.SequenceEqual(["file-project.json"]), "A reference file named project.json can't overwrite the project itself");
        projects.RemoveFile(project, "file-project.json");
        bool binaryRefused = false; try { projects.AddFile(project, a1); } catch (NotSupportedException) { binaryRefused = true; }
        check(binaryRefused, "Project reference files must be text or code");

        // Web search results: sources are listed once each, after the answer, and searches are counted for billing.
        var withSources = ChatText.WithSources("The answer.  ", [new WebSource("Docs", "https://example.com/a"), new WebSource("", "https://example.com/b"), new WebSource("Docs again", "https://example.com/a")]);
        check(withSources == "The answer.\n\nSources:\n• Docs — https://example.com/a\n• https://example.com/b" && ChatText.WithSources("Plain.", []) == "Plain." && new ChatUsage(1, 2, null, 3).WebSearches == 3,
              "Web search sources are listed once after the answer and searches are counted");
        check(new AnthropicChatBackend("k", CloudCatalog.Claude[0]).SupportsWebSearch && new OpenAIChatBackend("k", CloudCatalog.OpenAIKnown[1]).SupportsWebSearch && !new LocalChatBackend(new ModelServer(new ProfileStore(Path.Combine(root, "srv2")), false)).SupportsWebSearch,
              "Web search is offered for Claude and OpenAI models, not the local model");
    }
}
