using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace RustyLlama;

public enum CloudProvider { Anthropic, OpenAI }

/// <summary>A cloud chat model. Prices are US$ per million tokens and are estimates; null when unknown.</summary>
public sealed record CloudModel(CloudProvider Provider, string Id, string Label, decimal? InputPerMillion = null, decimal? OutputPerMillion = null)
{
    public string Key => (Provider == CloudProvider.Anthropic ? "anthropic:" : "openai:") + Id;
    public string ProviderName => Provider == CloudProvider.Anthropic ? "Claude" : "OpenAI";
    public decimal? Cost(long input, long output) => InputPerMillion is { } i && OutputPerMillion is { } o ? (input * i + output * o) / 1_000_000m : null;
    public override string ToString() => "☁ " + Label;
}

/// <summary>Known models. Claude IDs and prices from Anthropic's current model list; OpenAI prices from its public pricing page (Dec 2026).
/// OpenAI also lists whatever models the user's key can use, without prices.</summary>
public static class CloudCatalog
{
    public static readonly CloudModel[] Claude =
    [
        new(CloudProvider.Anthropic, "claude-opus-5-5", "Claude Opus 5.5", 4.00m, 20.00m),
        new(CloudProvider.Anthropic, "claude-sonnet-5-5", "Claude Sonnet 5.5", 2.00m, 10.00m),
        new(CloudProvider.Anthropic, "claude-haiku-5-5", "Claude Haiku 5.5", 0.10m, 0.50m),
    ];
    public static readonly CloudModel[] OpenAIKnown =
    [
        new(CloudProvider.OpenAI, "gpt-6.2-astra", "OpenAI GPT-6.2 Astra", 8.00m, 40.00m),
        new(CloudProvider.OpenAI, "gpt-6.2-sol", "OpenAI GPT-6.2 Sol", 2.00m, 10.00m),
        new(CloudProvider.OpenAI, "gpt-5.4-mini", "OpenAI GPT-5.4 mini", 0.75m, 4.50m),
        new(CloudProvider.OpenAI, "gpt-5-nano", "OpenAI GPT-5 nano", 0.05m, 0.40m),
    ];
    /// <summary>Chat-capable IDs from an OpenAI model listing (drops audio, image, embedding, moderation and similar models).</summary>
    public static IReadOnlyList<CloudModel> OpenAIFromListing(IEnumerable<string> ids) => ids
        .Where(id => Regex.IsMatch(id, @"^(gpt-|o\d|chatgpt-)", RegexOptions.IgnoreCase) && !Regex.IsMatch(id, "audio|realtime|tts|transcribe|image|embedding|moderation|search|instruct|codex|-\\d{4}-\\d{2}-\\d{2}$", RegexOptions.IgnoreCase))
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
        .Select(id => OpenAIKnown.FirstOrDefault(k => k.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? new CloudModel(CloudProvider.OpenAI, id, "OpenAI " + id)).ToList();
    public static CloudModel? Find(string key, IEnumerable<CloudModel>? extra = null) =>
        Claude.Concat(OpenAIKnown).Concat(extra ?? []).FirstOrDefault(m => m.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) ??
        (key.StartsWith("openai:", StringComparison.OrdinalIgnoreCase) && key.Length > 7 ? new CloudModel(CloudProvider.OpenAI, key[7..], "OpenAI " + key[7..]) : null);
}

/// <summary>API keys encrypted with Windows DPAPI for the current user on this PC. Kept in the per-PC folder, so they never travel on a portable copy.</summary>
public sealed class CloudKeyStore(string folder)
{
    private string FilePath => Path.Combine(folder, "cloud-keys.dat");
    /// <summary>Reads the saved keys. Only a missing file means "no keys": any other failure throws, so a save never overwrites keys it could not read.</summary>
    private Dictionary<string, string> ReadForChange()
    {
        if (!File.Exists(FilePath)) return [];
        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? [];
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            // Unreadable for good (another Windows account or a damaged file): keep it aside instead of silently replacing it.
            File.Move(FilePath, FilePath + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + ".unreadable", true);
            return [];
        }
    }
    /// <summary>For display and use: an unreadable file reads as "no key" without touching it.</summary>
    private Dictionary<string, string> ReadOrEmpty()
    {
        try
        {
            if (!File.Exists(FilePath)) return [];
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? [];
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException or UnauthorizedAccessException) { return []; }
    }
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RustyLlama cloud keys v1");
    private void Write(Dictionary<string, string> keys)
    {
        Directory.CreateDirectory(folder);
        var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(keys), Entropy, DataProtectionScope.CurrentUser);
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temp, data); File.Move(temp, FilePath, true);
    }
    private static string Name(CloudProvider p) => p == CloudProvider.Anthropic ? "anthropic" : "openai";
    public bool Has(CloudProvider provider) => ReadOrEmpty().ContainsKey(Name(provider));
    public string? Get(CloudProvider provider) => ReadOrEmpty().TryGetValue(Name(provider), out var key) ? key : null;
    /// <summary>Saves a key. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the saved keys can't be read right now, leaving them untouched.</summary>
    public void Set(CloudProvider provider, string key)
    {
        key = key.Trim();
        if (!LooksValid(provider, key)) throw new ArgumentException(provider == CloudProvider.Anthropic ? "That doesn't look like an Anthropic API key (it should start with sk-ant-)." : "That doesn't look like an OpenAI API key (it should start with sk-).");
        var keys = ReadForChange(); keys[Name(provider)] = key; Write(keys);
    }
    public void Remove(CloudProvider provider) { var keys = ReadForChange(); if (keys.Remove(Name(provider))) Write(keys); }
    public static bool LooksValid(CloudProvider provider, string key) =>
        key.Length is >= 20 and <= 400 && !key.Any(char.IsWhiteSpace) && (provider == CloudProvider.Anthropic ? key.StartsWith("sk-ant-", StringComparison.Ordinal) : key.StartsWith("sk-", StringComparison.Ordinal));
}

/// <summary>A file the user attached to a message.</summary>
public sealed record ChatAttachment(string Name, string MediaType, byte[] Data)
{
    public static readonly string[] ImageTypes = ["image/png", "image/jpeg", "image/gif", "image/webp"];
    public bool IsImage => ImageTypes.Contains(MediaType);
    public bool IsPdf => MediaType == "application/pdf";
    public bool IsText => !IsImage && !IsPdf;
    public const long MaxBytes = 20_000_000;
    public string Text => Encoding.UTF8.GetString(Data);
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp", [".pdf"] = "application/pdf",
    };
    public static readonly string[] TextExtensions = [".txt", ".md", ".csv", ".json", ".xml", ".yaml", ".yml", ".log", ".ini", ".cs", ".xaml", ".js", ".ts", ".py", ".ps1", ".html", ".css", ".sql", ".java", ".c", ".cpp", ".h", ".go", ".rs", ".sh", ".bat", ".toml"];
    /// <summary>Reads a file the user picked. Images, PDFs and common text/code files only; others are refused.</summary>
    public static ChatAttachment FromFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("The file no longer exists.", path);
        if (info.Length > MaxBytes) throw new IOException(info.Name + " is larger than 20 MB.");
        var ext = info.Extension;
        if (Types.TryGetValue(ext, out var type)) return new(info.Name, type, File.ReadAllBytes(path));
        if (TextExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) return new(info.Name, "text/plain", File.ReadAllBytes(path));
        throw new NotSupportedException(info.Name + " isn't a supported file. Attach images (PNG, JPEG, GIF, WebP), PDFs or text and code files.");
    }
}

public sealed record ChatTurn(string Role, string Content, IReadOnlyList<ChatAttachment>? Attachments = null);
/// <summary>Token use, estimated token cost, and how many web searches the provider ran (billed separately per search).</summary>
public sealed record ChatUsage(long InputTokens, long OutputTokens, decimal? Cost, int WebSearches = 0);
public sealed record WebSource(string Title, string Url);
public sealed record ChatReply(string Text, ChatUsage? Usage, string? Note = null, IReadOnlyList<WebSource>? Sources = null);
/// <summary>Per-request options. Status receives short phase updates such as "Searching the web".</summary>
public sealed record ChatOptions(bool WebSearch = false, IProgress<string>? Status = null);

/// <summary>One way of chatting: the local model, Claude or OpenAI.</summary>
public interface IChatBackend
{
    string Label { get; }
    bool IsCloud { get; }
    bool SupportsImages { get; }
    bool SupportsPdfs { get; }
    bool SupportsWebSearch { get; }
    Task<ChatReply> StreamAsync(string system, IReadOnlyList<ChatTurn> turns, ChatOptions options, IProgress<string> progress, CancellationToken token);
}

/// <summary>The local model through the app's own llama.cpp server. Text files are inlined; images and PDFs need a cloud model.</summary>
public sealed class LocalChatBackend(ModelServer server) : IChatBackend
{
    public string Label => server.ActiveProfile?.Name ?? "Local model";
    public bool IsCloud => false;
    public bool SupportsImages => false;
    public bool SupportsPdfs => false;
    public bool SupportsWebSearch => false;
    public async Task<ChatReply> StreamAsync(string system, IReadOnlyList<ChatTurn> turns, ChatOptions options, IProgress<string> progress, CancellationToken token)
    {
        if (turns.Any(t => t.Attachments?.Any(a => !a.IsText) == true)) throw new NotSupportedException("Local models can read attached text and code files only. Choose a cloud model in the chat model picker for images and PDFs.");
        var messages = new List<ChatMessage> { new("system", system) };
        messages.AddRange(turns.Select(t => new ChatMessage(t.Role, ChatText.WithTextAttachments(t))));
        return new ChatReply(await server.ChatStreamAsync(messages, progress, token).ConfigureAwait(false), null);
    }
}

public static class ChatText
{
    /// <summary>Appends a plain-text source list (the chat renders text only, so links are shown, not clickable).</summary>
    public static string WithSources(string text, IReadOnlyList<WebSource>? sources)
    {
        if (sources is not { Count: > 0 }) return text;
        var sb = new StringBuilder(text.TrimEnd()).Append("\n\nSources:");
        foreach (var s in sources.DistinctBy(s => s.Url).Take(12)) sb.Append("\n• ").Append(s.Title.Length > 0 ? s.Title + " — " : "").Append(s.Url);
        return sb.ToString();
    }
    /// <summary>The message text with attached text files appended as fenced blocks (for models that only take text).</summary>
    public static string WithTextAttachments(ChatTurn turn)
    {
        if (turn.Attachments is not { Count: > 0 } files) return turn.Content;
        var sb = new StringBuilder(turn.Content);
        foreach (var f in files.Where(f => f.IsText)) sb.Append("\n\n").Append("Attached file ").Append(f.Name).Append(":\n```\n").Append(f.Text).Append("\n```");
        return sb.ToString();
    }
    /// <summary>Turns cloud API errors into short messages; never includes the key.</summary>
    public static string Friendly(Exception ex, string provider)
    {
        var text = ex.Message;
        if (Regex.IsMatch(text, @"\b401\b|unauthori[sz]ed|invalid.*api.?key|authentication", RegexOptions.IgnoreCase)) return provider + " rejected the API key. Check it in Settings > Cloud models.";
        if (Regex.IsMatch(text, @"\b429\b|rate.?limit", RegexOptions.IgnoreCase)) return provider + " is rate-limiting requests. Wait a moment and try again.";
        if (Regex.IsMatch(text, @"credit|billing|quota|insufficient", RegexOptions.IgnoreCase)) return provider + " says the account has no credit or quota left. Check billing in its console.";
        if (Regex.IsMatch(text, @"\b5\d\d\b|overloaded", RegexOptions.IgnoreCase)) return provider + " is temporarily unavailable. Try again shortly.";
        if (ex is HttpRequestException) return "Couldn't reach " + provider + ". Check your internet connection.";
        return provider + " error: " + Regex.Replace(text, @"sk-[A-Za-z0-9_\-]{8,}", "sk-…");
    }
}
