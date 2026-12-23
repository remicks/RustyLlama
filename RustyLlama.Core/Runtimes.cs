using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
namespace RustyLlama;

public sealed record RuntimeArchive(string FileName, Uri Download, long Bytes, string Sha256);
public sealed record RuntimeOffer(string Id, string Kind, string Backend, string Version, string Title, string Description,
    string Executable, string Source, RuntimeArchive[] Archives)
{
    public long Bytes => Archives.Sum(a => a.Bytes);
    public string Folder => Id + "-" + Version;
    public override string ToString() => Title;
}

/// <summary>Pinned inference runtimes from their official GitHub releases. Update the pins (version, size, SHA-256) deliberately, never automatically.</summary>
public static class RuntimeCatalog
{
    private const string Llama = "b12870", LlamaRepo = "ggml-org/llama.cpp";
    private const string Sd = "master-1163-0915ceb", SdRepo = "leejet/stable-diffusion.cpp";
    private static RuntimeArchive Asset(string repo, string tag, string name, long bytes, string sha) => new(name, new Uri($"https://github.com/{repo}/releases/download/{tag}/{name}"), bytes, sha);
    public static readonly RuntimeOffer[] Offers =
    [
        new("llama-vulkan", "text", "Vulkan", Llama, "Text · Vulkan GPU (recommended)", "llama.cpp for AMD, NVIDIA and Intel GPUs through Vulkan. Small download, works on most PCs.", "llama-server.exe", "https://github.com/" + LlamaRepo,
            [Asset(LlamaRepo, Llama, "llama-b12870-bin-win-vulkan-x64.zip", 39466617, "7f24623bb33948e04ca9310343cb9da4bc7c4a46e3993a58ff011d02ff201ed0")]),
        new("llama-cuda", "text", "CUDA", Llama, "Text · NVIDIA CUDA 12.4", "llama.cpp built for NVIDIA GPUs, including the CUDA runtime DLLs. Often faster on NVIDIA; large download.", "llama-server.exe", "https://github.com/" + LlamaRepo,
            [Asset(LlamaRepo, Llama, "llama-b12870-bin-win-cuda-12.4-x64.zip", 371683528, "6e10f9c3f24e74c0d768f1a96f03daabcb01fd73b919c9475dd920deab7fb4f8"),
             Asset(LlamaRepo, Llama, "cudart-llama-bin-win-cuda-12.4-x64.zip", 391443627, "8c79a9b226de4b3cacfd1f83d24f962d0773be79f1e7b75c6af4ded7e32ae1d6")]),
        new("llama-rocm", "text", "ROCm", Llama, "Text · AMD ROCm (HIP)", "llama.cpp built for supported AMD Radeon GPUs through ROCm. Vulkan is usually simpler on AMD.", "llama-server.exe", "https://github.com/" + LlamaRepo,
            [Asset(LlamaRepo, Llama, "llama-b12870-bin-win-rocm-10.0-x64.zip", 298645222, "9e36e023e899a73e9b1349b1a39f37a096ffaba94c59fd1c442927010a1215b5")]),
        new("llama-cpu", "text", "CPU", Llama, "Text · CPU only", "llama.cpp without GPU acceleration. Works everywhere; much slower for larger models.", "llama-server.exe", "https://github.com/" + LlamaRepo,
            [Asset(LlamaRepo, Llama, "llama-b12870-bin-win-cpu-x64.zip", 25420815, "438a0cd2fb300cc5c98ca9297b7be1f28a9325580ba4aed303b26ee3dc7c1332")]),
        new("sd-vulkan", "image", "Vulkan", Sd, "Images · Vulkan GPU", "stable-diffusion.cpp for the image studio on AMD, NVIDIA and Intel GPUs.", "sd-cli.exe", "https://github.com/" + SdRepo,
            [Asset(SdRepo, Sd, "sd-master-0915ceb-bin-win-vulkan-x64.zip", 31201602, "d80bee487de133f62f8fff672030791cca8b8c8a8cc9e2dfc18c956a5e0f0512")]),
        new("sd-cpu", "image", "CPU", Sd, "Images · CPU only", "stable-diffusion.cpp without GPU acceleration (slow).", "sd-cli.exe", "https://github.com/" + SdRepo,
            [Asset(SdRepo, Sd, "sd-master-0915ceb-bin-win-cpu-x64.zip", 19177692, "d614a3e70b6f4bce6a8d0232deb1b4dee63b2e77601dfb2c8882eecfa3bdc3e7")]),
    ];
    public static RuntimeOffer Get(string id) => Offers.Single(o => o.Id == id);

    /// <summary>Picks the default text runtime for the detected GPUs. Vulkan is the default everywhere; CPU only when no GPU is found.</summary>
    public static string RecommendedText(IReadOnlyList<string> gpus) => gpus.Any(g => GpuVendor(g) != "Other") ? "llama-vulkan" : "llama-cpu";
    public static string RecommendedImage(IReadOnlyList<string> gpus) => gpus.Any(g => GpuVendor(g) != "Other") ? "sd-vulkan" : "sd-cpu";
    public static string GpuVendor(string name) =>
        Regex.IsMatch(name, "NVIDIA|GeForce|RTX|Quadro", RegexOptions.IgnoreCase) ? "NVIDIA" :
        Regex.IsMatch(name, @"\bAMD\b|Radeon", RegexOptions.IgnoreCase) ? "AMD" :
        Regex.IsMatch(name, @"Intel.*(Arc|Iris|UHD|HD Graphics)", RegexOptions.IgnoreCase) ? "Intel" : "Other";

    /// <summary>Display adapters from the registry (no WMI dependency). Skips Microsoft's basic/remote adapters.</summary>
    public static IReadOnlyList<string> DetectGpus()
    {
        var names = new List<string>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var sub in key?.GetSubKeyNames() ?? [])
            {
                if (!Regex.IsMatch(sub, @"^\d{4}$")) continue;
                using var adapter = key!.OpenSubKey(sub);
                if (adapter?.GetValue("DriverDesc") is string desc && desc.Length > 0 && !desc.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) && !names.Contains(desc)) names.Add(desc);
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return names;
    }
}

public sealed record InstalledRuntime(string Id, string Version, string Folder, string Executable);

/// <summary>Downloads pinned runtime archives, verifies size and SHA-256, and extracts them safely into a per-user folder.</summary>
public sealed class RuntimeInstaller : IDisposable
{
    private const string MarkerName = ".rustyllama-runtime.json";
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RustyLlama", "Runtimes");
    private readonly HttpClient http;
    public RuntimeInstaller(HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RustyLlama/" + AppVersion.Current);
    }
    public static bool TrustedAddress(Uri uri) => SafeDownload.IsPlainHttps(uri) &&
        (uri.Host == "github.com" && (uri.AbsolutePath.StartsWith("/ggml-org/llama.cpp/releases/download/", StringComparison.Ordinal) || uri.AbsolutePath.StartsWith("/leejet/stable-diffusion.cpp/releases/download/", StringComparison.Ordinal)) ||
         uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com");
    private static void Validate(RuntimeOffer offer)
    {
        if (!Regex.IsMatch(offer.Id, "^[a-z0-9-]+$") || !Regex.IsMatch(offer.Version, "^[A-Za-z0-9._-]+$") || !Regex.IsMatch(offer.Executable, @"^[A-Za-z0-9._-]+\.exe$") || offer.Archives.Length == 0)
            throw new ArgumentException("Invalid runtime metadata.");
        foreach (var a in offer.Archives)
            if (!Regex.IsMatch(a.FileName, @"^[A-Za-z0-9._-]+\.zip$") || !Regex.IsMatch(a.Sha256, "^[a-f0-9]{64}$") || a.Bytes < 22 || !TrustedAddress(a.Download))
                throw new ArgumentException("Invalid runtime archive metadata.");
    }

    public static IReadOnlyList<InstalledRuntime> Installed(string root)
    {
        var list = new List<InstalledRuntime>();
        if (!Directory.Exists(root)) return list;
        foreach (var folder in Directory.GetDirectories(root))
        {
            try
            {
                ModelStorage.ValidateRoot(folder);
                var markerPath = Path.Combine(folder, MarkerName);
                if (!File.Exists(markerPath) || (File.GetAttributes(markerPath) & FileAttributes.ReparsePoint) != 0 || new FileInfo(markerPath).Length > 8192) continue;
                var marker = JsonSerializer.Deserialize<InstalledRuntime>(File.ReadAllText(markerPath));
                if (marker is null || string.IsNullOrEmpty(marker.Id) || string.IsNullOrEmpty(marker.Version) || string.IsNullOrEmpty(marker.Executable) ||
                    Path.IsPathRooted(marker.Executable) || !Regex.IsMatch(marker.Id, "^[a-z0-9-]+$") || !Regex.IsMatch(marker.Version, "^[A-Za-z0-9._-]+$") ||
                    !Path.GetFileName(folder).Equals(marker.Id + "-" + marker.Version, StringComparison.OrdinalIgnoreCase)) continue;
                var exe = Path.GetFullPath(Path.Combine(folder, marker.Executable));
                var inside = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!exe.StartsWith(inside, StringComparison.OrdinalIgnoreCase) || !File.Exists(exe) || (File.GetAttributes(exe) & FileAttributes.ReparsePoint) != 0) continue;
                ModelStorage.ValidateRoot(Path.GetDirectoryName(exe)!);
                list.Add(marker with { Folder = folder, Executable = exe });
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        return list;
    }
    public static InstalledRuntime? Find(string root, RuntimeOffer offer) => Installed(root).FirstOrDefault(r => r.Id == offer.Id && r.Version == offer.Version && Path.GetFileName(r.Executable).Equals(offer.Executable, StringComparison.OrdinalIgnoreCase));

    /// <summary>Installs <paramref name="offer"/> under <paramref name="root"/> and returns it. An existing matching install is reused.</summary>
    public async Task<InstalledRuntime> InstallAsync(RuntimeOffer offer, string root, IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        Validate(offer);
        root = ModelStorage.ValidateRoot(root);
        if (Find(root, offer) is { } existing) { progress?.Report(new(offer.Bytes, offer.Bytes, "Already installed")); return existing; }
        var target = Path.Combine(root, offer.Folder);
        if (ModelStorage.AttributesIfPresent(target) is not null) throw new IOException("A runtime folder already exists but does not match the selected installer. Its files were left untouched. Choose another runtime folder or inspect it manually.");
        Directory.CreateDirectory(root);
        var drive = new DriveInfo(Path.GetPathRoot(root)!);
        if (drive.AvailableFreeSpace < offer.Bytes * 3 + 268_435_456) throw new IOException("There is not enough free space to download and unpack " + offer.Title + ".");
        var work = Path.Combine(root, ".work-" + Guid.NewGuid().ToString("N"));
        var staging = Path.Combine(work, "files");
        Directory.CreateDirectory(staging);
        try
        {
            long done = 0;
            foreach (var archive in offer.Archives)
            {
                var zip = Path.Combine(work, archive.FileName);
                await DownloadAsync(archive, zip, new Progress<long>(n => progress?.Report(new(done + n, offer.Bytes, "Downloading " + offer.Title))), token).ConfigureAwait(false);
                done += archive.Bytes;
                progress?.Report(new(done, offer.Bytes, "Unpacking " + archive.FileName));
                SafeZip.ExtractTo(zip, staging);
                File.Delete(zip);
            }
            var exe = Directory.EnumerateFiles(staging, offer.Executable, SearchOption.AllDirectories).OrderBy(p => p.Length).FirstOrDefault()
                ?? throw new IOException(offer.Title + " did not contain " + offer.Executable + ".");
            var relative = Path.GetRelativePath(staging, exe);
            var marker = new InstalledRuntime(offer.Id, offer.Version, "", relative);
            File.WriteAllText(Path.Combine(staging, MarkerName), JsonSerializer.Serialize(marker));
            token.ThrowIfCancellationRequested();
            ModelStorage.ValidateRoot(root);
            // A different installer may have finished while we downloaded. Never delete or overwrite its files.
            Directory.Move(staging, target);
            progress?.Report(new(offer.Bytes, offer.Bytes, "Installed"));
            return marker with { Folder = target, Executable = Path.Combine(target, relative) };
        }
        finally { try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    private async Task DownloadAsync(RuntimeArchive archive, string path, IProgress<long> progress, CancellationToken token)
    {
        var response = await SafeDownload.OpenAsync(http, archive.Download, TrustedAddress,
            () => new IOException("The runtime download redirected outside the trusted GitHub release hosts."), "runtime", token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) { var code = (int)response.StatusCode; response.Dispose(); throw new IOException("Runtime download returned HTTP " + code + "."); }
        using (response)
        {
            if (response.Content.Headers.ContentLength is long size && size != archive.Bytes) throw new IOException("The server returned an unexpected runtime size.");
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[131072]; long received = 0; var reportAt = 0L;
            while (true)
            {
                int count = await SafeDownload.ReadAsync(input, buffer, token).ConfigureAwait(false);
                if (count == 0) break;
                received += count;
                if (received > archive.Bytes) throw new IOException("The runtime download exceeded its expected size.");
                sha.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                if (Environment.TickCount64 - reportAt > 250) { reportAt = Environment.TickCount64; progress.Report(received); }
            }
            if (received != archive.Bytes) throw new IOException("The runtime download was incomplete.");
            if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(archive.Sha256, StringComparison.OrdinalIgnoreCase)) throw new IOException("Runtime SHA-256 verification failed. Nothing was installed.");
            progress.Report(received);
        }
    }
    public void Dispose() => http.Dispose();
}

/// <summary>Zip extraction that refuses traversal, absolute paths, links, duplicates and oversized archives.</summary>
public static class SafeZip
{
    public static void ExtractTo(string zipPath, string destination, int maxEntries = 4000, long maxBytes = 4_294_967_296)
    {
        Directory.CreateDirectory(destination);
        var root = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count is < 1 || zip.Entries.Count > maxEntries) throw new IOException("Invalid archive entry count.");
        long total = 0; var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            var name = e.FullName.Replace('\\', '/'); total += e.Length;
            if (name.Length > 512 || name.StartsWith('/') || name.Contains(':') || name.Split('/').Any(x => x == "..") || (e.ExternalAttributes >> 16 & 0xf000) == 0xa000 || total > maxBytes)
                throw new IOException("Unsafe or oversized archive.");
            if (name.EndsWith('/')) continue;
            if (!names.Add(name)) throw new IOException("Archive contains duplicate files.");
            var target = Path.GetFullPath(Path.Combine(root, name));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("Unsafe archive path.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            e.ExtractToFile(target, true); // a later archive of the same package (e.g. CUDA DLLs) may supply the same file
        }
    }
}

/// <summary>Microsoft Edge WebView2 Runtime: detection, and installation through Microsoft's signed bootstrapper.</summary>
public static class WebView2Runtime
{
    private const string ClientKey = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
    public static readonly Uri Bootstrapper = new("https://go.microsoft.com/fwlink/p/?LinkId=2124703");
    public static string? InstalledVersion()
    {
        foreach (var (hive, path) in new[] { (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\" + ClientKey), (Registry.LocalMachine, @"SOFTWARE\" + ClientKey), (Registry.CurrentUser, @"Software\" + ClientKey) })
        {
            try { using var key = hive.OpenSubKey(path); if (key?.GetValue("pv") is string v && v.Length > 0 && v != "0.0.0.0") return v; }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return null;
    }
    private static bool TrustedHost(Uri uri) => SafeDownload.IsPlainHttps(uri) && (uri.Host is "go.microsoft.com" || uri.Host.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".msedge.net", StringComparison.OrdinalIgnoreCase));
    /// <summary>Downloads the bootstrapper, requires a valid Microsoft Authenticode signature, then runs it silently (per-user when not elevated).</summary>
    public static async Task InstallAsync(string workFolder, IProgress<string>? progress, CancellationToken token)
    {
        if (InstalledVersion() is not null) return;
        Directory.CreateDirectory(workFolder);
        var path = Path.Combine(workFolder, "MicrosoftEdgeWebview2Setup-" + Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            progress?.Report("Downloading the Microsoft WebView2 installer…");
            using (var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("RustyLlama/" + AppVersion.Current);
                using var reply = await SafeDownload.OpenAsync(http, Bootstrapper, TrustedHost, () => new IOException("The WebView2 download left Microsoft's servers."), "WebView2", token).ConfigureAwait(false);
                if (!reply.IsSuccessStatusCode) throw new IOException("The WebView2 download returned HTTP " + (int)reply.StatusCode + ".");
                if (reply.Content.Headers.ContentLength > 50_000_000) throw new IOException("Unexpected WebView2 installer size.");
                await using var output = File.Create(path);
                await using var input = await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                // Bounded even when the server sends no Content-Length.
                var buffer = new byte[131072]; long total = 0; int read;
                while ((read = await SafeDownload.ReadAsync(input, buffer, token).ConfigureAwait(false)) > 0)
                {
                    total += read; if (total > 50_000_000) throw new IOException("Unexpected WebView2 installer size.");
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                }
            }
            progress?.Report("Checking Microsoft's signature…");
            Signatures.RequireMicrosoftSigned(path);
            progress?.Report("Installing Microsoft WebView2 Runtime…");
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "/silent", "/install" } })
                ?? throw new IOException("The WebView2 installer did not start.");
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            if (process.ExitCode != 0 && InstalledVersion() is null) throw new IOException("The WebView2 installer reported error " + process.ExitCode + ".");
        }
        finally { try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }
}

public static class Signatures
{
    /// <summary>Requires Windows to trust the file's Authenticode signature (WinVerifyTrust) and the signer to be Microsoft Corporation.</summary>
    public static void RequireMicrosoftSigned(string path)
    {
        if (!WinVerifyTrust(path)) throw new IOException("The downloaded installer does not have a valid Windows signature.");
#pragma warning disable SYSLIB0057 // reading the signer of a signed PE file
        using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
        if (!SignedByMicrosoft(signer.SubjectName)) throw new IOException("The installer is not signed by Microsoft.");
    }
    /// <summary>The certificate's organization (O) is exactly "Microsoft Corporation", not merely a name containing it.</summary>
    internal static bool SignedByMicrosoft(X500DistinguishedName subject) =>
        subject.EnumerateRelativeDistinguishedNames().Any(rdn => !rdn.HasMultipleElements && rdn.GetSingleElementType().Value == "2.5.4.10" && rdn.GetSingleElementValue() == "Microsoft Corporation");
    private static bool WinVerifyTrust(string path)
    {
        var fileInfo = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), pcwszFilePath = path };
        var filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        bool marshalled = false;
        try
        {
            Marshal.StructureToPtr(fileInfo, filePtr, false); marshalled = true;
            var data = new WinTrustData { cbStruct = (uint)Marshal.SizeOf<WinTrustData>(), dwUIChoice = 2 /* none */, fdwRevocationChecks = 1 /* whole chain */, dwUnionChoice = 1 /* file */, pFile = filePtr, dwStateAction = 0, dwProvFlags = 0x80 /* revocation check chain */ };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            return WinVerifyTrustNative(IntPtr.Zero, ref action, ref data) == 0;
        }
        finally
        {
            // StructureToPtr allocated a native copy of the path string; free it before the block that holds it.
            if (marshalled) Marshal.DestroyStructure<WinTrustFileInfo>(filePtr);
            Marshal.FreeHGlobal(filePtr);
        }
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WinTrustFileInfo { public uint cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WinTrustData
    {
        public uint cbStruct; public IntPtr pPolicyCallbackData, pSIPClientData; public uint dwUIChoice, fdwRevocationChecks, dwUnionChoice; public IntPtr pFile;
        public uint dwStateAction; public IntPtr hWVTStateData; public IntPtr pwszURLReference; public uint dwProvFlags, dwUIContext; public IntPtr pSignatureSettings;
    }
    [DllImport("wintrust.dll", EntryPoint = "WinVerifyTrust", CharSet = CharSet.Unicode)] private static extern int WinVerifyTrustNative(IntPtr hwnd, ref Guid action, ref WinTrustData data);
}
