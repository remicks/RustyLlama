using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using RustyLlama;
internal static class UpdateTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request)); }
    private static byte[] Zip(string name)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true)) { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write("test fixture"); }
        return bytes.ToArray();
    }
    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        Directory.CreateDirectory(root);
        check(UpdateService.TrustedAsset(new("https://github.com/remicks/RustyLlama/releases/download/v0.1.5/RustyLlama-0.1.5-win-x64.zip")) &&
            !UpdateService.TrustedAsset(new("https://github.com/attacker/Other/releases/download/v1/a.zip")) && !UpdateService.TrustedAsset(new("http://127.0.0.1/a.zip")), "Update assets are confined to the configured repository and HTTPS CDN");
        using (var updates = new UpdateService(new Handler(_ => new(HttpStatusCode.NotFound))))
        {
            bool rejected = false; try { await updates.CheckAsync(default); } catch (IOException ex) { rejected = ex.Message.Contains("private"); }
            check(rejected && !updates.AutomaticInstallSupported, "Private update channels fail clearly and automatic installation remains disabled");
        }
        var good = Zip("RustyLlama.exe"); var hash = Convert.ToHexString(SHA256.HashData(good));
        var release = new AvailableUpdate(new(0, 1, 5), new(UpdateService.ReleasesPage), new("https://github.com/remicks/RustyLlama/releases/download/v0.1.5/RustyLlama-0.1.5-win-x64.zip"), new("https://github.com/remicks/RustyLlama/releases/download/v0.1.5/SHA256SUMS.txt"));
        using (var updates = new UpdateService(new Handler(r => new(HttpStatusCode.OK) { Content = new ByteArrayContent(r.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt") ? Encoding.UTF8.GetBytes(hash + "  RustyLlama-0.1.5-win-x64.zip\n") : good) })))
        { var path = await updates.StageAsync(release, root, default); check(File.Exists(path) && !Directory.GetFiles(root, "*.exe").Any(), "Verified update ZIPs stage without extracting or executing binaries"); }
        foreach (var name in new[] { "../escape.exe", "C:/evil.exe", "folder/../../escape.exe" })
        {
            var file = Path.Combine(root, "unsafe.zip"); await File.WriteAllBytesAsync(file, Zip(name));
            bool rejected = false; try { UpdateService.InspectPackage(file); } catch (IOException) { rejected = true; }
            check(rejected, "Update archive traversal is rejected: " + name);
        }
        using (var updates = new UpdateService(new Handler(r => new(HttpStatusCode.OK) { Content = new ByteArrayContent(r.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt") ? Encoding.UTF8.GetBytes(new string('0',64) + "  RustyLlama-0.1.5-win-x64.zip\n") : good) })))
        { bool rejected = false; try { await updates.StageAsync(release, Path.Combine(root, "bad-hash"), default); } catch (IOException) { rejected = true; } check(rejected && !Directory.GetFiles(Path.Combine(root, "bad-hash")).Any(), "Mismatched update hashes are rejected and temporary packages removed"); }
    }
}
