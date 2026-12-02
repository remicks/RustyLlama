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
    }
}
