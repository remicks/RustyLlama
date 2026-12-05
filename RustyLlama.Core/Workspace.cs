using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace RustyLlama;

// Projects and memory: storage and system-prompt composition used by chat (screens in MainWindow.Workspace.cs).

/// <summary>A project: custom instructions plus reference files used by every chat in it.</summary>
public sealed class Project
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New project";
    public string Instructions { get; set; } = "";
    /// <summary>Reference file names stored in the project's folder.</summary>
    public List<string> Files { get; set; } = [];
    public DateTime Created { get; set; } = DateTime.Now;
}

public sealed class ProjectStore(string folder)
{
    public string Folder { get; } = folder;
    private static bool ValidId(string id) => Regex.IsMatch(id, "^[a-f0-9]{32}$");
    private string Dir(string id) => ValidId(id) ? Path.Combine(Folder, id) : throw new ArgumentException("Invalid project id.");
    public IReadOnlyList<Project> List()
    {
        if (!Directory.Exists(Folder)) return [];
        var list = new List<Project>();
        foreach (var dir in Directory.EnumerateDirectories(Folder))
        {
            try { if (JsonSerializer.Deserialize<Project>(File.ReadAllText(Path.Combine(dir, "project.json")), ProfileStore.Json) is { } p && ValidId(p.Id)) list.Add(p); }
            catch (Exception ex) when (ex is JsonException or IOException) { }
        }
        return list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
    public Project? Get(string? id) => id is null || !ValidId(id) ? null : List().FirstOrDefault(p => p.Id == id);
    public void Save(Project project) { Directory.CreateDirectory(Dir(project.Id)); ProfileStore.WriteAtomic(Path.Combine(Dir(project.Id), "project.json"), JsonSerializer.Serialize(project, ProfileStore.Json)); }
    public void Delete(string id) { if (Directory.Exists(Dir(id))) Directory.Delete(Dir(id), true); }
    public void AddFile(Project project, ChatAttachment file)
    {
        if (!file.IsText) throw new NotSupportedException("Project reference files must be text or code for now.");
        var name = Regex.Replace(Path.GetFileName(file.Name), @"[^\w.\- ]", "_").Trim();
        // project.json holds the project itself, and dot-only names are not files: give those a safe prefix.
        if (name.Equals("project.json", StringComparison.OrdinalIgnoreCase) || name.Trim('.').Length == 0) name = "file-" + name;
        Directory.CreateDirectory(Dir(project.Id)); File.WriteAllBytes(Path.Combine(Dir(project.Id), name), file.Data);
        if (!project.Files.Contains(name)) project.Files.Add(name);
        Save(project);
    }
    public void RemoveFile(Project project, string name)
    {
        var path = Path.Combine(Dir(project.Id), Path.GetFileName(name));
        if (File.Exists(path)) File.Delete(path);
        project.Files.Remove(name); Save(project);
    }
    /// <summary>Reference files as text, up to <paramref name="maxChars"/> in total (local models have small context windows).</summary>
    public IReadOnlyList<(string Name, string Text)> ReadFiles(Project project, int maxChars)
    {
        var result = new List<(string, string)>(); int used = 0;
        foreach (var name in project.Files)
        {
            var path = Path.Combine(Dir(project.Id), Path.GetFileName(name));
            if (!File.Exists(path)) continue;
            var text = File.ReadAllText(path);
            if (used + text.Length > maxChars) text = text[..Math.Max(0, maxChars - used)];
            if (text.Length == 0) break;
            result.Add((name, text)); used += text.Length;
        }
        return result;
    }
}

public sealed class MemoryItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
}

/// <summary>Things to remember about the user, kept on this PC and shown to every model when memory is on.</summary>
public sealed class MemoryStore(string folder)
{
    private string FilePath => Path.Combine(folder, "memory.json");
    public List<MemoryItem> Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<MemoryItem>>(File.ReadAllText(FilePath), ProfileStore.Json) ?? [] : []; }
        catch (Exception ex) when (ex is JsonException or IOException) { return []; }
    }
    public void Save(List<MemoryItem> items) { Directory.CreateDirectory(folder); ProfileStore.WriteAtomic(FilePath, JsonSerializer.Serialize(items, ProfileStore.Json)); }
    public MemoryItem Add(string text)
    {
        text = text.Trim(); if (text.Length is 0 or > 500) throw new ArgumentException("A memory must be 1–500 characters.");
        var items = Load(); var item = new MemoryItem { Text = text }; items.Add(item); Save(items); return item;
    }
    public void Remove(string id) { var items = Load(); if (items.RemoveAll(i => i.Id == id) > 0) Save(items); }
}

/// <summary>Builds the system prompt from the base instructions, the active project and remembered facts.</summary>
public static class SystemPrompt
{
    public const string Base = "You are a helpful assistant running inside RustyLlama. Give accurate, concise answers and code. State uncertainty clearly. Use fenced code blocks for code.";
    public static string Build(Project? project, IReadOnlyList<(string Name, string Text)> projectFiles, IReadOnlyList<MemoryItem> memory)
    {
        var sb = new StringBuilder(Base);
        if (memory.Count > 0)
        {
            sb.Append("\n\nThings the user has asked you to remember about them:");
            foreach (var m in memory) sb.Append("\n- ").Append(m.Text);
        }
        if (project is not null)
        {
            sb.Append("\n\nThis chat belongs to the project \"").Append(project.Name).Append("\".");
            if (project.Instructions.Trim().Length > 0) sb.Append("\nProject instructions:\n").Append(project.Instructions.Trim());
            foreach (var (name, text) in projectFiles) sb.Append("\n\nProject reference file ").Append(name).Append(":\n```\n").Append(text).Append("\n```");
        }
        return sb.ToString();
    }
}
