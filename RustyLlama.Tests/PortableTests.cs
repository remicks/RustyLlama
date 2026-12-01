using RustyLlama;
internal static class PortableTests
{
    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        var portable = Path.Combine(root, "Stick A", "RustyLlama");
        check(PortableLayout.ToStored(Path.Combine(portable, "Models", "a.gguf"), portable) == @".\Models\a.gguf" && PortableLayout.ToStored(@"C:\Elsewhere\b.gguf", portable) == @"C:\Elsewhere\b.gguf" &&
              PortableLayout.FromStored(@".\Models\a.gguf", @"F:\RustyLlama") == @"F:\RustyLlama\Models\a.gguf" && PortableLayout.FromStored(@".\..\..\Windows\x.exe", @"F:\RustyLlama") == "",
              "Portable paths are stored relative to the app folder and cannot escape it");
        check(PortableLayout.FromStored(@".\..\RustyLlama-other\x.exe", @"F:\RustyLlama") == "" &&
              PortableLayout.FromStored(@".\..\RustyLlama-other\x.exe", @"F:\RustyLlama\") == "" &&
              PortableLayout.FromStored(".", @"F:\RustyLlama") == @"F:\RustyLlama",
              "Portable paths reject sibling folders sharing the app prefix and preserve the root itself");

        // A portable store keeps data next to the app, relative paths in the file, and full paths in memory.
        var local = Path.Combine(root, "this-pc");
        var store = new ProfileStore(portableRoot: portable, localFolder: local);
        var p = store.Load();
        var model = Path.Combine(portable, "Models", "m.gguf");
        p.Profiles.Add(new ModelProfile { Name = "M", Model = model, Executable = Path.Combine(portable, "Runtimes", "llama", "llama-server.exe") }); store.Save(p);
        var json = File.ReadAllText(store.SettingsPath);
        check(store.Folder == Path.Combine(portable, "Data") && store.StatusPath.StartsWith(local) && json.Contains(@".\\Models\\m.gguf") && !json.Contains(portable.Replace("\\", "\\\\")) && p.DownloadFolder == Path.Combine(portable, "Models"),
              "Portable settings live next to the app with relative paths; the connection file stays on this PC");
        var moved = Path.Combine(root, "Stick B", "RustyLlama");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!); Directory.Move(portable, moved);
        var again = new ProfileStore(portableRoot: moved, localFolder: local).Load();
        check(again.Profiles.Single().Model == Path.Combine(moved, "Models", "m.gguf"), "A portable copy still finds its models after moving to another drive or folder");

        // Copy engine: app files, chosen models and runtimes, settings rewritten for the new place.
        var app = Path.Combine(root, "installed app");
        Directory.CreateDirectory(Path.Combine(app, "Chat")); Directory.CreateDirectory(Path.Combine(app, UpdateInstaller.BackupFolderName));
        File.WriteAllText(Path.Combine(app, "RustyLlama.exe"), "exe"); File.WriteAllText(Path.Combine(app, "Chat", "chat.js"), "js"); File.WriteAllText(Path.Combine(app, UpdateInstaller.BackupFolderName, "old.dll"), "old");
        var models = Path.Combine(root, "Documents", "Models"); Directory.CreateDirectory(models);
        var keep = Path.Combine(models, "keep.gguf"); var skip = Path.Combine(models, "skip.gguf"); File.WriteAllText(keep, new string('k', 5000)); File.WriteAllText(skip, "s");
        var runtime = Path.Combine(root, "llama-vulkan"); Directory.CreateDirectory(runtime);
        var exe = Path.Combine(runtime, "llama-server.exe"); File.WriteAllText(exe, "server"); File.WriteAllText(Path.Combine(runtime, "ggml.dll"), "dll");
        var prefs = new Preferences { TextRuntime = exe, AccentName = "Forest Mist", ChatStyle = "discord",
            Profiles = [new ModelProfile { Name = "Keep", Model = keep, Executable = exe }, new ModelProfile { Name = "Skip", Model = skip, Executable = exe }] };
        prefs.SelectedId = prefs.Profiles[1].Id;
        var candidates = AppCopy.Candidates(prefs, Path.Combine(root, "no-runtimes"));
        check(candidates.Count(c => c.Kind == "model") == 2 && candidates.Single(c => c.Kind == "runtime").Source == runtime, "Copy offers each model and the runtime folder in use");
        var usb = Path.Combine(root, "E", "RustyLlama");
        var written = await AppCopy.CopyAsync(app, prefs, CopyTarget.Portable(usb), candidates.Where(c => c.Label != "Skip").ToList(), null, default);
        var reloaded = new ProfileStore(portableRoot: usb, localFolder: local).Load();
        check(File.Exists(Path.Combine(usb, "RustyLlama.exe")) && File.Exists(Path.Combine(usb, "Chat", "chat.js")) && PortableLayout.IsPortable(usb) &&
              !Directory.Exists(Path.Combine(usb, UpdateInstaller.BackupFolderName)) && File.Exists(Path.Combine(usb, "Models", "keep.gguf")) && !File.Exists(Path.Combine(usb, "Models", "skip.gguf")) &&
              File.Exists(Path.Combine(usb, "Runtimes", "llama-vulkan", "ggml.dll")),
              "A USB copy contains the app, the chosen models and runtimes, and no update leftovers");
        check(reloaded.Profiles.Count == 1 && reloaded.Profiles[0].Model == Path.Combine(usb, "Models", "keep.gguf") && reloaded.Profiles[0].Executable == Path.Combine(usb, "Runtimes", "llama-vulkan", "llama-server.exe") &&
              reloaded.SelectedId == reloaded.Profiles[0].Id && reloaded.TextRuntime.StartsWith(usb) && reloaded.AccentName == "Forest Mist" && reloaded.ChatStyle == "discord" && reloaded.DownloadFolder == Path.Combine(usb, "Models"),
              "The copy's settings keep your preferences and point only at copied models and runtimes");

        bool refused(Action a) { try { a(); return false; } catch (InvalidOperationException) { return true; } }
        var other = Path.Combine(root, "full"); Directory.CreateDirectory(other); File.WriteAllText(Path.Combine(other, "x.txt"), "x");
        check(refused(() => AppCopy.Validate(app, CopyTarget.Portable(app))) && refused(() => AppCopy.Validate(app, CopyTarget.Portable(Path.Combine(app, "sub")))) &&
              refused(() => AppCopy.Validate(app, CopyTarget.Portable(other))) && !refused(() => AppCopy.Validate(app, CopyTarget.Portable(usb))),
              "Copies refuse the app's own folder, folders with other files, and allow updating an existing RustyLlama copy");

        var cancelled = Path.Combine(root, "F", "RustyLlama");
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        bool stopped = false; try { await AppCopy.CopyAsync(app, prefs, CopyTarget.Portable(cancelled), candidates, null, cancel.Token); } catch (OperationCanceledException) { stopped = true; }
        check(stopped && !Directory.Exists(cancelled), "A cancelled copy leaves nothing behind");
        var collision = Path.Combine(usb, "Models", "keep.gguf");
        File.WriteAllText(collision, new string('z', 5000)); // same size, different model
        var copied = await AppCopy.CopyAsync(app, prefs, CopyTarget.Portable(usb), candidates.Where(c => c.Label != "Skip").ToList(), null, default);
        check(File.ReadAllText(collision) == new string('z', 5000) && copied.Profiles.Single().Model != collision && File.ReadAllText(copied.Profiles.Single().Model) == new string('k', 5000),
              "An existing same-size model is verified by hash and a different model is preserved under its own name");
        File.WriteAllText(Path.Combine(usb, "RustyLlama.exe"), "original exe");
        var savedSettings = File.ReadAllText(Path.Combine(usb, "Data", "settings.json"));
        using var duringCopy = new CancellationTokenSource();
        var progress = new StreamingTests.InlineProgress<DownloadProgress>(p => { if (p.Stage == "Copying keep.gguf") duringCopy.Cancel(); });
        stopped = false;
        try { await AppCopy.CopyAsync(app, prefs, CopyTarget.Portable(usb), candidates.Where(c => c.Label != "Skip").ToList(), progress, duringCopy.Token); }
        catch (OperationCanceledException) { stopped = true; }
        check(stopped && File.ReadAllText(Path.Combine(usb, "RustyLlama.exe")) == "original exe" && File.ReadAllText(Path.Combine(usb, "Data", "settings.json")) == savedSettings &&
              !Directory.EnumerateFiles(usb, "*.rustyllama-copy-*", SearchOption.AllDirectories).Any(),
              "Cancellation while updating a copy restores replaced app files and preserves existing settings");
    }
}
