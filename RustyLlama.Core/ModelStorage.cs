using System.Security.Cryptography;
namespace RustyLlama;

public sealed record StoredModel(string Path, long Bytes, bool Referenced, string? DuplicateOf = null)
{
    public override string ToString() => $"{System.IO.Path.GetFileName(Path)} | {Bytes / 1_000_000_000d:0.00} GB" + (Referenced ? " | referenced by a profile" : " | unreferenced") + (DuplicateOf is null ? "" : " | same content as " + System.IO.Path.GetFileName(DuplicateOf));
}
public static class ModelStorage
{
    // File.Exists/Directory.Exists can suppress errors or report false for unusual paths.
    // GetAttributes identifies reparse points, including dangling links, before writes.
    internal static FileAttributes? AttributesIfPresent(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    public static string ValidateRoot(string root)
    {
        if (!System.IO.Path.IsPathFullyQualified(root) || root.StartsWith(@"\\")) throw new ArgumentException("Choose a model folder on a local drive.");
        var full = System.IO.Path.GetFullPath(root);
        for (DirectoryInfo? dir = new(full); dir is not null; dir = dir.Parent)
            if (AttributesIfPresent(dir.FullName) is FileAttributes attributes && ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0))
                throw new IOException("Linked or non-directory model folders are not supported.");
        return full;
    }
    private static string CheckedFile(string root, string file)
    {
        root = ValidateRoot(root); var path = System.IO.Path.GetFullPath(file);
        if (!string.Equals(System.IO.Path.GetDirectoryName(path), root.TrimEnd(System.IO.Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
            !new[] { ".gguf", ".safetensors" }.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) throw new IOException("Select a model directly inside the chosen storage folder.");
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked model files are not supported.");
        return path;
    }
    public static IReadOnlyList<StoredModel> Scan(string root, IEnumerable<string> references)
    {
        root = ValidateRoot(root); if (!Directory.Exists(root)) return [];
        var used = references.Where(System.IO.Path.IsPathFullyQualified).Select(System.IO.Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Directory.EnumerateFiles(root).Where(p => new[] { ".gguf", ".safetensors" }.Contains(System.IO.Path.GetExtension(p), StringComparer.OrdinalIgnoreCase))
            .Where(p => (File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0).Take(2000)
            .Select(p => new StoredModel(p, new FileInfo(p).Length, used.Contains(p))).OrderBy(p => p.Path).ToList();
    }
    public static async Task<IReadOnlyList<StoredModel>> FindDuplicatesAsync(string root, IReadOnlyList<StoredModel> entries, CancellationToken token)
    {
        var output = entries.ToList(); var hashes = new Dictionary<string, string>();
        foreach (var entry in entries.Where(e => entries.Count(other => other.Bytes == e.Bytes) > 1))
        {
            var path = CheckedFile(root, entry.Path);
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
            if (hashes.TryGetValue(hash, out var original)) output[output.IndexOf(entry)] = entry with { DuplicateOf = original };
            else hashes.Add(hash, path);
        }
        return output;
    }
    public static void DeleteUnreferenced(string root, StoredModel entry, IEnumerable<string> currentReferences)
    {
        var path = CheckedFile(root, entry.Path);
        if (entry.Referenced || currentReferences.Where(System.IO.Path.IsPathFullyQualified).Any(r => string.Equals(System.IO.Path.GetFullPath(r), path, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Remove all profile references before deleting this model.");
        if (new FileInfo(path).Length != entry.Bytes) throw new IOException("The file changed. Refresh storage before deleting.");
        // Exclusive access also prevents deletion while a runtime holds the model open.
        using var handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 1, FileOptions.DeleteOnClose);
    }
}
