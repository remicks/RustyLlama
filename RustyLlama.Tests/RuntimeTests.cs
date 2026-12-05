using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using RustyLlama;
internal static class RuntimeTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request)); }
    private static byte[] Zip(params string[] names)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            foreach (var name in names) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write("fixture " + name); }
        return bytes.ToArray();
    }
    private static RuntimeOffer Offer(byte[] zip, string? sha = null, string exe = "llama-server.exe") => new("test-runtime", "text", "CPU", "1", "Test runtime", "", exe, "",
        [new RuntimeArchive("test.zip", new("https://github.com/ggml-org/llama.cpp/releases/download/b1/test.zip"), zip.Length, sha ?? Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant())]);
    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        check(Signatures.SignedByMicrosoft(new System.Security.Cryptography.X509Certificates.X500DistinguishedName("CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US")) &&
              !Signatures.SignedByMicrosoft(new System.Security.Cryptography.X509Certificates.X500DistinguishedName("CN=Updater, O=Microsoft Corporation Look-Alike Ltd, C=US")),
              "The WebView2 installer signer must be exactly Microsoft Corporation");
        check(RuntimeCatalog.Offers.All(o => o.Archives.All(a => Regex.IsMatch(a.Sha256, "^[a-f0-9]{64}$") && a.Bytes > 1_000_000 && RuntimeInstaller.TrustedAddress(a.Download))) &&
              RuntimeCatalog.Offers.Select(o => o.Id).Distinct().Count() == RuntimeCatalog.Offers.Length, "Every catalog runtime is pinned to a trusted GitHub release asset, size and SHA-256");
        check(RuntimeCatalog.GpuVendor("AMD Radeon RX 9070 XT") == "AMD" && RuntimeCatalog.GpuVendor("NVIDIA GeForce RTX 4070") == "NVIDIA" && RuntimeCatalog.GpuVendor("Intel(R) Arc(TM) A770") == "Intel" &&
              RuntimeCatalog.RecommendedText(["NVIDIA GeForce RTX 4070"]) == "llama-vulkan" && RuntimeCatalog.RecommendedText([]) == "llama-cpu" && RuntimeCatalog.RecommendedImage(["Parsec Virtual Display"]) == "sd-cpu",
              "GPU detection picks Vulkan for real GPUs and CPU otherwise");
        check(!RuntimeInstaller.TrustedAddress(new("https://github.com/attacker/llama.cpp/releases/download/b1/x.zip")) && !RuntimeInstaller.TrustedAddress(new("http://github.com/ggml-org/llama.cpp/releases/download/b1/x.zip")),
              "Runtime downloads are limited to the official llama.cpp and stable-diffusion.cpp releases over HTTPS");

        var good = Zip("bin/llama-server.exe", "bin/ggml-vulkan.dll");
        using (var installer = new RuntimeInstaller(new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(good) })))
        {
            var first = await installer.InstallAsync(Offer(good), root, null, default);
            check(File.Exists(first.Executable) && first.Executable.EndsWith(Path.Combine("bin", "llama-server.exe")) && RuntimeInstaller.Installed(root).Count == 1 && !Directory.GetDirectories(root, ".work-*").Any(),
                  "A verified runtime installs into its own folder and is listed as installed");
        }
        int calls = 0;
        using (var installer = new RuntimeInstaller(new Handler(_ => { calls++; return new(HttpStatusCode.OK) { Content = new ByteArrayContent(good) }; })))
        { await installer.InstallAsync(Offer(good), root, null, default); check(calls == 0, "An installed runtime is reused without downloading again"); }

        var badRoot = Path.Combine(root, "bad");
        using (var installer = new RuntimeInstaller(new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(good) })))
        {
            bool rejected = false; try { await installer.InstallAsync(Offer(good, new string('0', 64)), badRoot, null, default); } catch (IOException ex) { rejected = ex.Message.Contains("SHA-256"); }
            check(rejected && RuntimeInstaller.Installed(badRoot).Count == 0 && !Directory.EnumerateFileSystemEntries(badRoot).Any(), "A runtime with the wrong hash is rejected and nothing is left behind");
        }
        using (var installer = new RuntimeInstaller(new Handler(_ => { var r = new HttpResponseMessage(HttpStatusCode.Found); r.Headers.Location = new("https://evil.example/x.zip"); return r; })))
        {
            bool rejected = false; try { await installer.InstallAsync(Offer(good), Path.Combine(root, "redirect"), null, default); } catch (IOException ex) { rejected = ex.Message.Contains("trusted"); }
            check(rejected, "A runtime download redirected to another host is refused");
        }
        var evil = Zip("../escape.exe", "llama-server.exe");
        using (var installer = new RuntimeInstaller(new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(evil) })))
        {
            bool rejected = false; try { await installer.InstallAsync(Offer(evil), Path.Combine(root, "evil"), null, default); } catch (IOException) { rejected = true; }
            check(rejected && !File.Exists(Path.Combine(root, "escape.exe")), "Runtime archives cannot write outside their folder");
        }
        var missing = Zip("readme.txt");
        using (var installer = new RuntimeInstaller(new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(missing) })))
        {
            bool rejected = false; try { await installer.InstallAsync(Offer(missing), Path.Combine(root, "missing"), null, default); } catch (IOException ex) { rejected = ex.Message.Contains("did not contain"); }
            check(rejected, "A runtime archive without its executable is rejected");
        }
    }
}
