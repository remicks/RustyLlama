using RustyLlama;
internal static class ModelWorkflowTests
{
    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        Directory.CreateDirectory(root); var first = Path.Combine(root, "first.gguf"); var copy = Path.Combine(root, "copy.gguf"); var other = Path.Combine(root, "other.gguf");
        await File.WriteAllTextAsync(first, "GGUFsamecontent"); File.Copy(first, copy); await File.WriteAllTextAsync(other, "GGUFdifferentcontent");
        var entries = ModelStorage.Scan(root, new[] { first });
        check(entries.Count == 3 && entries.Single(e => e.Path == first).Referenced, "Storage inventory marks existing profile references");
        var duplicates = await ModelStorage.FindDuplicatesAsync(root, entries, default);
        check(duplicates.Count(e => e.DuplicateOf is not null) == 1, "Storage duplicate labels require matching file SHA-256 content");
        bool rejected = false;
        try { ModelStorage.DeleteUnreferenced(root, entries.Single(e => e.Path == first), []); } catch (IOException) { rejected = true; }
        check(rejected && File.Exists(first), "Storage refuses deletion of a referenced model");
        rejected = false; try { ModelStorage.DeleteUnreferenced(root, entries.Single(e => e.Path == copy), new[] { copy }); } catch (IOException) { rejected = true; }
        check(rejected && File.Exists(copy), "Storage rechecks current profile references at deletion time");
        rejected = false; try { ModelStorage.DeleteUnreferenced(root, new StoredModel(Path.Combine(root, "..", "outside.gguf"), 0, false), []); } catch (IOException) { rejected = true; }
        check(rejected, "Storage rejects files outside its direct model folder");
        ModelStorage.DeleteUnreferenced(root, entries.Single(e => e.Path == copy), []);
        check(!File.Exists(copy) && File.Exists(first), "Explicit unreferenced model removal preserves other models");
        check(TaskPresets.Find("missing").Id == "balanced" && TaskPresets.Find("coding").Instructions.Contains("secure") && TaskPresets.All.Count == 3, "Task presets have a safe fallback and clear coding instructions");
        // Custom presets and /shortcuts.
        var prefs = new Preferences();
        var mine = new CustomPreset { Name = "Release notes", Shortcut = "notes", Instructions = "Write short, plain release notes." };
        check(TaskPresets.Problem(mine, []) is null && TaskPresets.Problem(new CustomPreset { Name = "Coding", Instructions = "x" }, []) is not null &&
              TaskPresets.Problem(new CustomPreset { Name = "A", Shortcut = "code", Instructions = "x" }, []) is not null && TaskPresets.Problem(new CustomPreset { Name = "A", Shortcut = "two words", Instructions = "x" }, []) is not null &&
              TaskPresets.Problem(new CustomPreset { Name = "A", Instructions = "" }, []) is not null && TaskPresets.Problem(new CustomPreset { Name = "B", Shortcut = "NOTES", Instructions = "x" }, [mine]) is not null,
              "Custom presets need a unique name, instructions and a simple unique shortcut");
        prefs.CustomPresets.Add(mine); prefs.CustomPresets.Add(new CustomPreset { Name = "", Instructions = "broken" });
        var all = TaskPresets.For(prefs);
        check(all.Count == 4 && all[3].Custom && all[3].Shortcut == "notes" && TaskPresets.Find(all[3].Id, prefs).Instructions.StartsWith("Write short") && TaskPresets.Find("custom:gone", prefs).Id == "balanced",
              "Custom presets follow the built-in ones; invalid or missing ones fall back to Balanced chat");
        check(TaskPresets.ParseShortcut("/code fix this", all) is { Preset.Id: "coding", Text: "fix this" } && TaskPresets.ParseShortcut("/NOTES", all) is { Preset.Custom: true, Text: "" } &&
              TaskPresets.ParseShortcut("/etc/hosts is broken", all) is { Preset: null, Text: "/etc/hosts is broken" } && TaskPresets.ParseShortcut("/nothing here", all).Preset is null &&
              TaskPresets.ParseShortcut("use /code later", all).Preset is null && TaskPresets.ParseShortcut("/code\nline two", all) is { Preset.Id: "coding", Text: "line two" },
              "/shortcuts at the start of a message pick a preset; paths and unknown words are sent unchanged");
        var resolved = TaskPresets.ResolveDraft("  /NOTES /code keep literally  ", prefs);
        check(resolved is { Text: "/code keep literally", ShortcutPreset.Custom: true } && prefs.TaskPreset == "balanced" &&
              TaskPresets.ResolveDraft("/unknown test", prefs) is { Text: "/unknown test", ShortcutPreset: null },
              "Draft resolution applies one shortcut without changing saved settings or stripping unknown commands");
        var shortcutOnly = TaskPresets.ResolveDraft("/code ", prefs);
        check(shortcutOnly is { Text: "", ShortcutPreset.Id: "coding" } && shortcutOnly.ChangesPresetOnly(0) && !shortcutOnly.ChangesPresetOnly(1),
              "A bare shortcut selects a preset without sending unless a file is attached");
        var quick = QuickActions.Build("translate", "  Bonjour  ", "English");
        var big = QuickActions.Build("summarize", new string('a', 9000), "English");
        bool unknownAction = false; try { QuickActions.Build("delete", "x", "English"); } catch (ArgumentException) { unknownAction = true; }
        check(quick.StartsWith("Translate this into English.") && quick.EndsWith("\"\"\"\nBonjour\n\"\"\"") && big.Length < 7300 && big.Contains("first 7,000 characters") && unknownAction,
              "Clipboard quick actions quote the text, cap its length and only allow known actions");
        var vulkanOffer = RuntimeCatalog.Get("llama-vulkan");
        var cpuOffer = RuntimeCatalog.Get("llama-cpu");
        var exec = Path.Combine(root, "llama-server.exe"); await File.WriteAllTextAsync(exec, "fixture executable");
        var legacy = new ModelProfile { Acceleration = "Vulkan", Device = "Vulkan1", Port = 8090, Executable = "legacy.exe", Context = 8192 };
        var currentRuntime = new InstalledRuntime(vulkanOffer.Id, vulkanOffer.Version, root, exec);
        var byteDraft = ModelCatalog.NewGptOss20BProfile(first, legacy, vulkanOffer, currentRuntime);
        byteDraft.Validate();
        var argv = ModelServer.BuildStartInfo(byteDraft, "fixture-only", Path.Combine(root, "fixture-key")).ArgumentList;
        check(byteDraft.Executable == exec && byteDraft.Context == 4096 && byteDraft.GpuLayers == "auto" && byteDraft.Port == 8090 &&
            byteDraft.Device == "Vulkan1" && argv.Contains("--device") && argv.Contains("Vulkan1") && argv.Contains("auto") &&
            argv.Contains("127.0.0.1") && argv.Contains("--api-key-file") && legacy.Context == 8192 && legacy.Executable == "legacy.exe",
            "New pinned gpt-oss profile uses the current Vulkan runtime, explicit GPU fit and loopback auth without modifying existing profiles");
        var missing = ModelCatalog.NewGptOss20BProfile(first, legacy, vulkanOffer, currentRuntime with { Version = "old" });
        check(missing.Executable == "" && missing.Acceleration == "Vulkan", "Missing or stale pinned runtime cannot silently inherit or run a legacy executable");
        var cpu = ModelCatalog.NewGptOss20BProfile(first, legacy, cpuOffer, new(cpuOffer.Id, cpuOffer.Version, root, exec));
        check(cpu.Acceleration == "CPU" && cpu.Device == "" && cpu.GpuLayers == "all", "CPU draft stays explicit and does not inherit the GPU device");
        int reads = 0;
        string current = "previous synthetic clipboard value";
        string ReadClipboard() { reads++; return current; }
        var fakeCloudKey = "fixture-only";
        IChatBackend[] notOwned = [
            new AnthropicChatBackend(fakeCloudKey, CloudCatalog.Claude[0]),
            new OpenAIChatBackend(fakeCloudKey, CloudCatalog.OpenAIKnown[0]),
            new ExternalChatBackend(new LocalEngineProfile())
        ];
        check(notOwned.All(backend => QuickActions.BuildForOwnedModel(backend, "explain", ReadClipboard, "English") is null)
            && QuickActions.BuildForOwnedModel(null, "explain", ReadClipboard, "English") is null && reads == 0,
            "Cloud, external and unavailable clipboard actions do not read clipboard text");
        await using var server = new ModelServer(new ProfileStore(Path.Combine(root, "clipboard-fixture")));
        var owned = new LocalChatBackend(server);
        current = "current synthetic clipboard value";
        var fresh = QuickActions.BuildForOwnedModel(owned, "explain", ReadClipboard, "English");
        check(reads == 1 && fresh?.Contains(current) == true && !fresh.Contains("previous synthetic"),
            "Owned clipboard action reads exactly once at invocation, not a previous value");
        current = "  ";
        check(QuickActions.BuildForOwnedModel(owned, "explain", ReadClipboard, "English") is null && reads == 2,
            "An empty current clipboard cannot produce a local request");
    }
}
