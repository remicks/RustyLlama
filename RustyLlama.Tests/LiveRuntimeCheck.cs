using RustyLlama;
// Manual network check: dotnet run --project RustyLlama.Tests -- --live-runtimes
// Downloads the real CPU runtimes into a temp folder, verifies pins and executables, and checks the
// WebView2 bootstrapper's Microsoft signature without running it.
internal static class LiveRuntimeCheck
{
    public static async Task RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "RustyLlama-live-" + Guid.NewGuid().ToString("N"));
        try
        {
            Console.WriteLine("GPUs: " + string.Join(" | ", RuntimeCatalog.DetectGpus()) + " -> " + RuntimeCatalog.RecommendedText(RuntimeCatalog.DetectGpus()));
            Console.WriteLine("WebView2 installed: " + (WebView2Runtime.InstalledVersion() ?? "no"));
            using var installer = new RuntimeInstaller();
            foreach (var id in new[] { "llama-cpu", "sd-cpu" })
            {
                var r = await installer.InstallAsync(RuntimeCatalog.Get(id), root, null, default);
                Console.WriteLine($"PASS live: {id} installed, executable {Path.GetRelativePath(root, r.Executable)}");
            }
            var exe = Path.Combine(root, "MicrosoftEdgeWebview2Setup.exe");
            using (var http = new HttpClient()) await File.WriteAllBytesAsync(exe, await http.GetByteArrayAsync(WebView2Runtime.Bootstrapper));
            Signatures.RequireMicrosoftSigned(exe);
            Console.WriteLine("PASS live: WebView2 bootstrapper has a valid Microsoft signature (not run)");
            var tampered = Path.Combine(root, "tampered.exe"); var bytes = File.ReadAllBytes(exe); bytes[bytes.Length / 2] ^= 0xFF; File.WriteAllBytes(tampered, bytes);
            try { Signatures.RequireMicrosoftSigned(tampered); Console.WriteLine("FAIL live: tampered installer accepted"); }
            catch (IOException) { Console.WriteLine("PASS live: tampered installer rejected"); }
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
