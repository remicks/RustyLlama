using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace RustyLlama;

public sealed class StoredAttachment
{
    public string Name { get; set; } = "";
    public string MediaType { get; set; } = "";
    public long Size { get; set; }
    /// <summary>File name inside the conversation's folder.</summary>
    public string File { get; set; } = "";
}
public sealed class StoredMessage
{
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
    public List<StoredAttachment> Attachments { get; set; } = [];
    /// <summary>Which model wrote an assistant reply, e.g. "Claude Sonnet 5.5" or the local profile name.</summary>
    public string? Model { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public decimal? Cost { get; set; }
}
public sealed class Conversation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "New chat";
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime Updated { get; set; } = DateTime.Now;
    /// <summary>"local" or a cloud model key such as "anthropic:claude-sonnet-5-5".</summary>
    public string ModelKey { get; set; } = "local";
    /// <summary>Framework for projects (step 2): the project whose instructions and files apply.</summary>
    public string? ProjectId { get; set; }
    public List<StoredMessage> Messages { get; set; } = [];
    public static string TitleFrom(string text)
    {
        var line = Regex.Replace(text.Trim(), @"\s+", " ");
        return line.Length == 0 ? "New chat" : line.Length <= 60 ? line : line[..57].TrimEnd() + "…";
    }
}
public sealed record ConversationSummary(string Id, string Title, DateTime Updated, int Messages, string ModelKey)
{
    public override string ToString() => Title;
}

/// <summary>Saved chats as one JSON file each, with attached files in a folder beside it. Everything stays on this PC (or in the portable folder).
/// Safe to use from a background thread.</summary>
public sealed class ConversationStore(string folder)
{
    public string Folder { get; } = folder;
    private static bool ValidId(string id) => Regex.IsMatch(id, "^[a-f0-9]{32}$");
    private string FileFor(string id) => ValidId(id) ? Path.Combine(Folder, id + ".json") : throw new ArgumentException("Invalid conversation id.");
    private string FilesFor(string id) => ValidId(id) ? Path.Combine(Folder, id) : throw new ArgumentException("Invalid conversation id.");
    /// <summary>What List and Search need from one saved chat (its summary and message text), kept until the file changes,
    /// so refreshing or searching the history panel reads each chat once instead of every chat on every keystroke.</summary>
    private sealed record ChatIndex(DateTime Written, long Length, ConversationSummary? Summary, string Text);
    private static readonly ConcurrentDictionary<string, ChatIndex> index = new(StringComparer.OrdinalIgnoreCase);
    private static ChatIndex Describe(FileInfo file, Conversation c) =>
        new(file.LastWriteTimeUtc, file.Length, new(c.Id, c.Title, c.Updated, c.Messages.Count, c.ModelKey), string.Join('\0', c.Messages.Select(m => m.Content)));
    private static ChatIndex? ReadIndexed(string path)
    {
        var file = new FileInfo(path);
        if (index.TryGetValue(path, out var known) && known.Written == file.LastWriteTimeUtc && known.Length == file.Length) return known;
        try
        {
            var c = JsonSerializer.Deserialize<Conversation>(File.ReadAllText(path), ProfileStore.Json);
            var entry = c is not null && ValidId(c.Id) ? Describe(file, c) : new ChatIndex(file.LastWriteTimeUtc, file.Length, null, "");
            index[path] = entry; return entry;
        }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; } // not remembered: read again next time
    }
    private List<ChatIndex> ReadAll()
    {
        if (!Directory.Exists(Folder)) return [];
        var list = new List<ChatIndex>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(Folder, "*.json"))
        {
            seen.Add(file);
            if (ReadIndexed(file) is { Summary: not null } entry) list.Add(entry);
        }
        // Forget chats deleted outside the app.
        var prefix = Path.GetFullPath(Folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var stale in index.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !seen.Contains(k)).ToList()) index.TryRemove(stale, out _);
        return list;
    }
    public IReadOnlyList<ConversationSummary> List() => ReadAll().Select(e => e.Summary!).OrderByDescending(c => c.Updated).ToList();
    public Conversation? Load(string id)
    {
        try { return File.Exists(FileFor(id)) ? JsonSerializer.Deserialize<Conversation>(File.ReadAllText(FileFor(id)), ProfileStore.Json) : null; }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }
    public void Save(Conversation conversation)
    {
        Directory.CreateDirectory(Folder);
        conversation.Updated = DateTime.Now;
        var path = FileFor(conversation.Id);
        ProfileStore.WriteAtomic(path, JsonSerializer.Serialize(conversation, ProfileStore.Json));
        try { index[path] = Describe(new FileInfo(path), conversation); } catch (IOException) { index.TryRemove(path, out _); }
    }
    public void Delete(string id)
    {
        index.TryRemove(FileFor(id), out _);
        if (File.Exists(FileFor(id))) File.Delete(FileFor(id));
        if (Directory.Exists(FilesFor(id))) Directory.Delete(FilesFor(id), true);
    }
    public int DeleteAll() { var all = List(); foreach (var c in all) Delete(c.Id); return all.Count; }
    /// <summary>Conversations whose title or text contains <paramref name="text"/>.</summary>
    public IReadOnlyList<ConversationSummary> Search(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return List();
        return ReadAll().Where(e => e.Summary!.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || e.Text.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Summary!).OrderByDescending(c => c.Updated).ToList();
    }
    public StoredAttachment SaveAttachment(string conversationId, ChatAttachment file)
    {
        var dir = FilesFor(conversationId); Directory.CreateDirectory(dir);
        var safe = Regex.Replace(Path.GetFileName(file.Name), @"[^\w.\- ]", "_");
        var name = Guid.NewGuid().ToString("N")[..8] + "-" + (safe.Length > 80 ? safe[^80..] : safe);
        File.WriteAllBytes(Path.Combine(dir, name), file.Data);
        return new StoredAttachment { Name = file.Name, MediaType = file.MediaType, Size = file.Data.LongLength, File = name };
    }
    public ChatAttachment? LoadAttachment(string conversationId, StoredAttachment stored)
    {
        var path = Path.GetFullPath(Path.Combine(FilesFor(conversationId), stored.File));
        if (!path.StartsWith(Path.GetFullPath(FilesFor(conversationId)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
        return new ChatAttachment(stored.Name, stored.MediaType, File.ReadAllBytes(path));
    }
}
