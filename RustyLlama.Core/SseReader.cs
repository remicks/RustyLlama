using System.Runtime.CompilerServices;
using System.Text;
namespace RustyLlama;

public static class SseReader
{
    public const long DefaultMaxBytes = 4_194_304;
    /// <param name="maxBytes">Cap on the whole raw stream. Events carrying per-token timings are ~500 bytes each, so long local replies need more than the default.</param>
    public static async IAsyncEnumerable<string> ReadAsync(Stream input, [EnumeratorCancellation] CancellationToken token = default, long maxBytes = DefaultMaxBytes)
    {
        var buffer = new byte[4096];
        using var line = new MemoryStream();
        var data = new StringBuilder();
        long total = 0; int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            total += count;
            if (total > maxBytes) throw new IOException("The streaming response exceeded its limit.");
            for (int i = 0; i < count; i++)
            {
                if (buffer[i] != (byte)'\n')
                {
                    if (line.Length >= 65536) throw new IOException("A streaming event line exceeded its limit.");
                    line.WriteByte(buffer[i]); continue;
                }
                var text = Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r').TrimStart('\uFEFF');
                line.SetLength(0);
                if (text.Length == 0)
                {
                    if (data.Length > 0) { yield return data.ToString().TrimEnd('\n'); data.Clear(); }
                }
                else if (text.StartsWith("data:", StringComparison.Ordinal))
                {
                    var value = text[5..]; if (value.StartsWith(' ')) value = value[1..];
                    data.Append(value).Append('\n');
                    if (data.Length > 262144) throw new IOException("A streaming event exceeded its limit.");
                }
            }
        }
        // A missing final event delimiter is truncated input, not a successful completion.
        if (line.Length != 0 || data.Length != 0) throw new IOException("The streaming response ended mid-event.");
    }
}
