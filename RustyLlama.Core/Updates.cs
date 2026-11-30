using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace RustyLlama;

public sealed record AvailableUpdate(Version Version, Uri Page, Uri Package, Uri Checksums);
public sealed class UpdateService : IDisposable
{
    public const string Repository = "remicks/RustyLlama";
    public static readonly Version Current = new(0, 1, 4);
    public const string ReleasesPage = "https://github.com/remicks/RustyLlama/releases";
    public bool AutomaticInstallSupported => false; // Requires a configured publisher-signing key and rollback installer.
    private readonly HttpClient http;
    public UpdateService(HttpMessageHandler? handler = null)
    {
        http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RustyLlama/0.1.4");
    }
    public static bool TrustedAsset(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) &&
        (uri.Host == "github.com" && uri.AbsolutePath.StartsWith("/" + Repository + "/releases/download/", StringComparison.Ordinal) || uri.Host == "release-assets.githubusercontent.com");
    private async Task<HttpResponseMessage> OpenAssetAsync(Uri address, CancellationToken token)
    {
        for (int i = 0; i <= 5; i++)
        {
            if (!TrustedAsset(address)) throw new IOException("Update asset host is not trusted.");
            var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            { var next = response.Headers.Location; response.Dispose(); if (next is null) throw new IOException("Invalid update redirect."); address = next.IsAbsoluteUri ? next : new Uri(address, next); continue; }
            if (!response.IsSuccessStatusCode) { response.Dispose(); throw new IOException("The update download is unavailable. Private release assets require an authorized download path."); }
            return response;
        }
        throw new IOException("Too many update redirects.");
    }
    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, long maximum, CancellationToken token)
    {
        await using var input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var bytes = new MemoryStream(); var buffer = new byte[16384]; int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        { if (bytes.Length + count > maximum) throw new IOException("Update response exceeded its size limit."); bytes.Write(buffer, 0, count); }
        return bytes.ToArray();
    }
    public async Task<AvailableUpdate?> CheckAsync(CancellationToken token)
    {
        using var response = await http.GetAsync("https://api.github.com/repos/" + Repository + "/releases/latest", HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new IOException("Release checks are unavailable. This repository may be private, or GitHub may be rate-limiting requests. No credentials are embedded; use the copied releases link with your own GitHub access.");
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await ReadBoundedAsync(response.Content, 2_097_152, token)); var root = doc.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Regex.IsMatch(tag, @"^v?\d+\.\d+\.\d+$") || !Version.TryParse(tag.TrimStart('v'), out var version)) throw new IOException("Release version metadata is invalid.");
        if (version <= Current) return null;
        Uri Asset(string name)
        {
            var asset = root.GetProperty("assets").EnumerateArray().SingleOrDefault(x => x.GetProperty("name").GetString() == name);
            if (asset.ValueKind == JsonValueKind.Undefined || !Uri.TryCreate(asset.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var uri) ||
                uri.Host != "github.com" || !TrustedAsset(uri)) throw new IOException("The release is missing a trusted portable package or checksum.");
            return uri;
        }
        return new(version, new Uri(ReleasesPage + "/tag/" + tag), Asset($"RustyLlama-{version}-win-x64.zip"), Asset("SHA256SUMS.txt"));
    }
    public static void InspectPackage(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        if (zip.Entries.Count is < 1 or > 4000) throw new IOException("Invalid update archive entry count.");
        long size = 0; var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            var name = e.FullName.Replace('\\', '/'); size += e.Length;
            if (name.Length > 512 || name.StartsWith('/') || name.Contains(':') || name.Split('/').Any(x => x == "..") || !names.Add(name) ||
                (e.ExternalAttributes >> 16 & 0xf000) == 0xa000 || e.Length > 536_870_912 || size > 2_147_483_648)
                throw new IOException("Unsafe or oversized update archive.");
        }
        if (!names.Contains("RustyLlama.exe")) throw new IOException("This package does not contain RustyLlama.exe.");
    }
    public async Task<string> StageAsync(AvailableUpdate release, string folder, CancellationToken token)
    {
        var fileName = $"RustyLlama-{release.Version}-win-x64.zip";
        using var sums = await OpenAssetAsync(release.Checksums, token);
        var checksum = System.Text.Encoding.UTF8.GetString(await ReadBoundedAsync(sums.Content, 65536, token));
        var match = Regex.Match(checksum, @"(?m)^([a-fA-F0-9]{64})\s+\*?" + Regex.Escape(fileName) + @"\r?$");
        if (!match.Success) throw new IOException("The release checksum entry is missing.");
        Directory.CreateDirectory(folder); var partial = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            using var response = await OpenAssetAsync(release.Package, token);
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
            {
                var buffer = new byte[131072]; long total = 0; int count;
                while ((count = await input.ReadAsync(buffer, token)) > 0)
                { total += count; if (total > 536_870_912) throw new IOException("Update ZIP exceeds the size limit."); await output.WriteAsync(buffer.AsMemory(0, count), token); }
            }
            await using (var input = File.OpenRead(partial))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(input, token)).Equals(match.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) throw new IOException("Update checksum verification failed.");
            InspectPackage(partial); token.ThrowIfCancellationRequested();
            var target = Path.Combine(folder, fileName); File.Move(partial, target, true); return target;
        }
        finally { if (File.Exists(partial)) File.Delete(partial); }
    }
    public void Dispose() => http.Dispose();
}
