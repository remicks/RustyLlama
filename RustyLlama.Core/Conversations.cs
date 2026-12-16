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
    /// <summary>Pinned chats stay at the top of the saved-chats list.</summary>
    public bool Pinned { get; set; }
    public List<StoredMessage> Messages { get; set; } = [];
    public static string TitleFrom(string text)
    {
        var line = Regex.Replace(text.Trim(), @"\s+", " ");
        return line.Length == 0 ? "New chat" : line.Length <= 60 ? line : line[..57].TrimEnd() + "…";
    }
}
public sealed record ConversationSummary(string Id, string Title, DateTime Updated, int Messages, string ModelKey, bool Pinned = false)
{
    public override string ToString() => Title;
    /// <summary>Pinned first, then newest first.</summary>
    internal static IReadOnlyList<ConversationSummary> Order(IEnumerable<ConversationSummary> list) => list.OrderByDescending(c => c.Pinned).ThenByDescending(c => c.Updated).ToList();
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
        new(file.LastWriteTimeUtc, file.Length, new(c.Id, c.Title, c.Updated, c.Messages.Count, c.ModelKey, c.Pinned), string.Join('\0', c.Messages.Select(m => m.Content)));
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
    public IReadOnlyList<ConversationSummary> List() => ConversationSummary.Order(ReadAll().Select(e => e.Summary!));
    public Conversation? Load(string id)
    {
        try { return File.Exists(FileFor(id)) ? JsonSerializer.Deserialize<Conversation>(File.ReadAllText(FileFor(id)), ProfileStore.Json) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }
    /// <param name="touch">False for changes that aren't new messages (rename, pin), so the chat keeps its place by date.</param>
    public void Save(Conversation conversation, bool touch = true)
    {
        Directory.CreateDirectory(Folder);
        if (touch) conversation.Updated = DateTime.Now;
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
    /// <summary>Renames a saved chat; a blank name is ignored. Returns the saved title, or null if the chat is gone.</summary>
    public string? Rename(string id, string title)
    {
        if (Load(id) is not { } c) return null;
        var name = Regex.Replace(title.Trim(), @"\s+", " ");
        if (name.Length == 0) return c.Title;
        c.Title = name.Length <= 120 ? name : name[..119].TrimEnd() + "…";
        Save(c, touch: false); return c.Title;
    }
    public bool SetPinned(string id, bool pinned)
    {
        if (Load(id) is not { } c) return false;
        c.Pinned = pinned; Save(c, touch: false); return true;
    }
    public int DeleteAll() { var all = List(); foreach (var c in all) Delete(c.Id); return all.Count; }
    /// <summary>Conversations whose title or text contains <paramref name="text"/>.</summary>
    public IReadOnlyList<ConversationSummary> Search(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return List();
        return ConversationSummary.Order(ReadAll().Where(e => e.Summary!.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || e.Text.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Summary!));
    }
    public Conversation Fork(string sourceId, int index, string? expectedProjectId, ChatMessage? expectedTip = null)
    {
        var source = Load(sourceId);
        if (source is null || source.Id != sourceId || source.ProjectId != expectedProjectId ||
            source.Messages is null || index < 0 || index >= source.Messages.Count || source.Messages[0]?.Role != "user" || source.Messages[index] is null ||
            (expectedTip is not null && (source.Messages[index].Role != expectedTip.Role || source.Messages[index].Content != expectedTip.Content)))
            throw new InvalidDataException("The requested saved chat prefix is unavailable.");
        var fork = new Conversation
        {
            Title = "Fork: " + source.Title[..Math.Min(source.Title.Length, 72)],
            ProjectId = source.ProjectId,
            ModelKey = source.ModelKey
        };
        try
        {
            foreach (var message in source.Messages.Take(index + 1))
            {
                if (message is null || message.Attachments is null) throw new InvalidDataException("A saved turn is unavailable.");
                var copy = new StoredMessage { Role = message.Role, Content = message.Content, Time = message.Time,
                    Model = message.Model, InputTokens = message.InputTokens, OutputTokens = message.OutputTokens, Cost = message.Cost };
                foreach (var stored in message.Attachments)
                {
                    var file = ReadForkAttachment(source.Id, stored);
                    copy.Attachments.Add(SaveAttachment(fork.Id, file));
                }
                fork.Messages.Add(copy);
            }
            Save(fork);
            return fork;
        }
        catch
        {
            try { Delete(fork.Id); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private ChatAttachment ReadForkAttachment(string sourceId, StoredAttachment stored)
    {
        if (stored is null || string.IsNullOrWhiteSpace(stored.File) || Path.GetFileName(stored.File) != stored.File ||
            stored.File.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || stored.File is "." or "..")
            throw new InvalidDataException("A saved attachment name is invalid.");
        var folder = FilesFor(sourceId);
        var path = Path.Combine(folder, stored.File);
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("A saved attachment cannot be a linked file.");
        using var stream = File.OpenRead(path);
        if (stream.Length != stored.Size || stream.Length > ChatAttachment.MaxBytes || stream.Length <= 0)
            throw new InvalidDataException("A saved attachment size does not match.");
        var data = new byte[(int)stream.Length];
        stream.ReadExactly(data);
        return new ChatAttachment(stored.Name, stored.MediaType, data);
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

/// <summary>Saved chats as files you can keep or share: Markdown for reading, JSON for tools. Attached files are listed by
/// name and size only; their contents stay on this PC.</summary>
public static class ChatExport
{
    public static string ToMarkdown(Conversation c)
    {
        var md = new System.Text.StringBuilder();
        void Line(string text = "") => md.Append(text).Append('\n');
        Line("# " + c.Title); Line();
        Line($"_Exported from RustyLlama on {c.Updated:yyyy-MM-dd HH:mm}_"); Line();
        foreach (var m in c.Messages)
        {
            Line("---"); Line();
            Line($"**{(m.Role == "user" ? "You" : m.Model ?? "Assistant")}** · {m.Time:yyyy-MM-dd HH:mm}"); Line();
            if (m.Attachments.Count > 0) { Line("Attached: " + string.Join(", ", m.Attachments.Select(a => $"{a.Name} ({Size(a.Size)})"))); Line(); }
            Line(m.Content.Trim()); Line();
        }
        return md.ToString();
    }
    public static string ToJson(Conversation c) => JsonSerializer.Serialize(new
    {
        format = "rustyllama-chat", version = 1, c.Title, c.Created, c.Updated, Model = c.ModelKey,
        Messages = c.Messages.Select(m => new { m.Role, m.Time, m.Model, m.Content, Attachments = m.Attachments.Select(a => new { a.Name, a.MediaType, a.Size }) }),
    }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    /// <summary>A file name made from the chat title, safe on Windows.</summary>
    public static string FileName(Conversation c, string extension)
    {
        var name = new string(c.Title.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) || char.IsControl(ch) ? '-' : ch).ToArray()).Trim(' ', '.', '-');
        if (name.Length > 60) name = name[..60].Trim();
        return (name.Length == 0 ? "chat" : name) + "." + extension;
    }
    private static string Size(long bytes) => bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0} KB" : $"{bytes / 1048576.0:0.0} MB";
}
