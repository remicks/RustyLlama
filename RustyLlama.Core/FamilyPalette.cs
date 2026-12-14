using System.Text.Json;

namespace RustyLlama;

/// <summary>The only portable palette setting is the accent color. File content never grants access to anything else.</summary>
public static class FamilyPalette
{
    public const int MaxBytes = 4096;
    public const string Extension = ".palette.json";

    public static string Read(Stream stream)
    {
        var bytes = new byte[MaxBytes + 1];
        var count = 0;
        while (count < bytes.Length)
        {
            int read = stream.Read(bytes, count, bytes.Length - count);
            if (read == 0) break;
            count += read;
        }
        if (count > MaxBytes) throw new InvalidDataException("Palette files must be 4,096 bytes or smaller.");
        ReadOnlyMemory<byte> json = bytes.AsMemory(0, count);
        if (json.Span.StartsWith("\uFEFF"u8)) json = json[3..];
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw Invalid();
        var fields = new HashSet<string>(StringComparer.Ordinal);
        string? accent = null;
        foreach (var field in document.RootElement.EnumerateObject())
        {
            if (!fields.Add(field.Name)) throw Invalid();
            switch (field.Name)
            {
                case "format" when field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() == "family-palette": break;
                case "version" when field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out var version) && version == 1: break;
                case "accent" when field.Value.ValueKind == JsonValueKind.String: accent = field.Value.GetString(); break;
                default: throw Invalid();
            }
        }
        if (fields.Count != 3 || !ValidAccent(accent)) throw Invalid();
        return accent!.ToUpperInvariant();
    }

    public static byte[] Write(string accent)
    {
        if (!ValidAccent(accent)) throw Invalid();
        return JsonSerializer.SerializeToUtf8Bytes(new { format = "family-palette", version = 1, accent = accent.ToUpperInvariant() });
    }

    private static bool ValidAccent(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit);

    private static InvalidDataException Invalid() =>
        new("Use a version 1 family palette file with one accent in #RRGGBB format.");
}
