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

/// <summary>Saved chats as one JSON file each, with attached files in a folder beside it. Everything stays on this PC (or in the portable folder).</summary>
public sealed class ConversationStore(string folder)
{
    public string Folder { get; } = folder;
    private static bool ValidId(string id) => Regex.IsMatch(id, "^[a-f0-9]{32}$");
    private string FileFor(string id) => ValidId(id) ? Path.Combine(Folder, id + ".json") : throw new ArgumentException("Invalid conversation id.");
    private string FilesFor(string id) => ValidId(id) ? Path.Combine(Folder, id) : throw new ArgumentException("Invalid conversation id.");
    public IReadOnlyList<ConversationSummary> List()
    {
        if (!Directory.Exists(Folder)) return [];
        var list = new List<ConversationSummary>();
        foreach (var file in Directory.EnumerateFiles(Folder, "*.json"))
        {
            try { if (JsonSerializer.Deserialize<Conversation>(File.ReadAllText(file), ProfileStore.Json) is { } c && ValidId(c.Id)) list.Add(new(c.Id, c.Title, c.Updated, c.Messages.Count, c.ModelKey)); }
            catch (Exception ex) when (ex is JsonException or IOException) { }
        }
        return list.OrderByDescending(c => c.Updated).ToList();
    }
    public Conversation? Load(string id)
    {
        try { return File.Exists(FileFor(id)) ? JsonSerializer.Deserialize<Conversation>(File.ReadAllText(FileFor(id)), ProfileStore.Json) : null; }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }
    public void Save(Conversation conversation)
    {
        Directory.CreateDirectory(Folder);
        conversation.Updated = DateTime.Now;
        ProfileStore.WriteAtomic(FileFor(conversation.Id), JsonSerializer.Serialize(conversation, ProfileStore.Json));
    }
    public void Delete(string id)
    {
        if (File.Exists(FileFor(id))) File.Delete(FileFor(id));
        if (Directory.Exists(FilesFor(id))) Directory.Delete(FilesFor(id), true);
    }
    public int DeleteAll() { var all = List(); foreach (var c in all) Delete(c.Id); return all.Count; }
    /// <summary>Conversations whose title or text contains <paramref name="text"/>.</summary>
    public IReadOnlyList<ConversationSummary> Search(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return List();
        return List().Where(s => s.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || Load(s.Id)?.Messages.Any(m => m.Content.Contains(text, StringComparison.OrdinalIgnoreCase)) == true).ToList();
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
