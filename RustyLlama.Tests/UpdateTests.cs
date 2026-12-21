using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using RustyLlama;
internal static class UpdateTests
{
    private static void VerifyUpdateGate(Action<bool, string> check)
    {
        var gate = new UpdateMutationGate();
        check(gate.TryBegin(cancellable: true) && gate.CanCancel && !gate.TryBegin(cancellable: false),
            "Staging is cancellable and blocks a competing restore");
        gate.BeginCommit();
        check(gate.Busy && !gate.CanCancel && !gate.TryBegin(cancellable: false),
            "Commit disables Cancel while still blocking restore");
        gate.End();
        check(gate.TryBegin(cancellable: false) && !gate.CanCancel && !gate.TryBegin(cancellable: true),
            "Restore is exclusive and non-cancellable");
        gate.End();
        check(!gate.Busy && !gate.CanCancel, "Finished update releases the mutation gate");
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request)); }
    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            foreach (var (name, text) in files) { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(text); }
        return bytes.ToArray();
    }
    private static byte[] Zip(string name) => Zip((name, "test fixture"));
    private static string Asset(string tag, string name) => $"https://github.com/remicks/RustyLlama/releases/download/{tag}/{name}";
    private static string Release(string tag, bool prerelease, bool draft = false, bool assets = true, bool signed = true) =>
        $$"""{"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(prerelease ? "true" : "false")}},"assets":[{{(assets ? $$"""{"name":"RustyLlama-{{tag.TrimStart('v')}}-win-x64.zip","browser_download_url":"{{Asset(tag, $"RustyLlama-{tag.TrimStart('v')}-win-x64.zip")}}"},{"name":"SHA256SUMS.txt","browser_download_url":"{{Asset(tag, "SHA256SUMS.txt")}}"}""" + (signed ? $$""",{"name":"SHA256SUMS.txt.sig","browser_download_url":"{{Asset(tag, "SHA256SUMS.txt.sig")}}"}""" : "") : "")}}]}""";
    // Throwaway signing key for tests; the real private key never appears here.
    private static readonly ECDsa TestKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static string TestPublicKey => Convert.ToBase64String(TestKey.ExportSubjectPublicKeyInfo());
    private static string Sign(string tag, byte[] sums) => Convert.ToBase64String(TestKey.SignData(UpdateSignature.Payload(tag, sums), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    // Serves a checksum list (signed for tagToSign), its signature and the package.
    private static UpdateService Serving(string sums, byte[] package, string tagToSign = "v0.1.5", string? signature = null) => new(new Handler(r =>
    {
        var path = r.RequestUri!.AbsolutePath; var list = Encoding.UTF8.GetBytes(sums);
        return new(HttpStatusCode.OK) { Content = new ByteArrayContent(path.EndsWith("SHA256SUMS.txt") ? list : path.EndsWith(".sig") ? Encoding.ASCII.GetBytes(signature ?? Sign(tagToSign, list)) : package) };
    })) { SigningKey = TestPublicKey };
    private static UpdateService Api(string json) => new(new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent(json) }));
    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        VerifyUpdateGate(check);
        Directory.CreateDirectory(root);
        check(AppVersion.Normalize(new Version(0, 1, 5, 0)) == new Version(0, 1, 5) && UpdateService.Current.Revision == -1, "App version is compared as three parts (0.1.5.0 equals 0.1.5)");
        check(UpdateService.TrustedAsset(new(Asset("v0.1.5", "RustyLlama-0.1.5-win-x64.zip"))) &&
            !UpdateService.TrustedAsset(new("https://github.com/attacker/Other/releases/download/v1/a.zip")) && !UpdateService.TrustedAsset(new("http://127.0.0.1/a.zip")), "Update assets are confined to the configured repository and HTTPS CDN");
        using (var updates = new UpdateService(new Handler(_ => new(HttpStatusCode.NotFound))))
        {
            bool rejected = false; try { await updates.CheckAsync(default); } catch (IOException ex) { rejected = ex.Message.Contains("could not be reached"); }
            check(rejected, "An unreachable release channel fails with a clear message");
        }
        var next = new Version(UpdateService.Current.Major, UpdateService.Current.Minor, UpdateService.Current.Build + 1);
        var later = new Version(next.Major, next.Minor, next.Build + 1);
        using (var updates = Api("[" + Release("v" + next, false) + "," + Release("v" + later, true) + "," + Release("v9.9.9", false, draft: true) + "," + Release("nightly", false) + "]"))
        {
            var stable = await updates.CheckAsync(default);
            check(stable is { Prerelease: false } && stable.Version == next, "Previews are not offered unless the user includes them; drafts and odd tags are ignored");
            var found = await updates.CheckAsync(default, includePreviews: true);
            check(found is { Prerelease: true } && found.Version == later && found.Package.AbsolutePath.EndsWith($"RustyLlama-{later}-win-x64.zip"), "With previews included, the newest release is offered, including previews");
            check(found?.Signature?.AbsolutePath.EndsWith("SHA256SUMS.txt.sig") == true, "A signed release offers its signature for checking");
        }
        using (var updates = Api("[{\"tag_name\":\"v" + next + "\",\"draft\":false,\"prerelease\":false},{\"tag_name\":\"v" + later + "\",\"draft\":false,\"prerelease\":false,\"assets\":\"odd\"}]"))
        { bool reported = false; try { await updates.CheckAsync(default); } catch (IOException ex) { reported = ex.Message.Contains("missing"); } check(reported, "Unusual release metadata is reported as a missing package, not an unexpected error"); }
        using (var updates = Api("[" + Release("v" + next, false, signed: false) + "]"))
            check(await updates.CheckAsync(default) is { Signature: null }, "An unsigned release is still reported, without a signature");
        using (var updates = Api("[" + Release("v" + UpdateService.Current, false) + ",{\"tag_name\":\"v0.0.1\",\"draft\":false,\"prerelease\":false,\"assets\":[]}]"))
            check(await updates.CheckAsync(default) is null, "No update is offered when the current version is the newest");
        using (var updates = Api("[" + Release("v" + next, false, assets: false) + "]"))
        { bool rejected = false; try { await updates.CheckAsync(default); } catch (IOException ex) { rejected = ex.Message.Contains("missing"); } check(rejected, "A release without its ZIP and checksum is rejected"); }

        var good = Zip("RustyLlama.exe"); var hash = Convert.ToHexString(SHA256.HashData(good));
        var release = new AvailableUpdate(new(0, 1, 5), new(UpdateService.ReleasesPage), new(Asset("v0.1.5", "RustyLlama-0.1.5-win-x64.zip")), new(Asset("v0.1.5", "SHA256SUMS.txt")), Signature: new(Asset("v0.1.5", "SHA256SUMS.txt.sig")));
        string goodSums = hash + "  RustyLlama-0.1.5-win-x64.zip\n";
        using (var updates = Serving(goodSums, good))
        { var path = await updates.StageAsync(release, root, default); check(File.Exists(path) && !Directory.GetFiles(root, "*.exe").Any(), "Verified update ZIPs download without extracting or executing binaries"); }
        async Task Refused(UpdateService updates, AvailableUpdate offer, string folder, string label)
        {
            bool rejected = false; try { await updates.StageAsync(offer, Path.Combine(root, folder), default); } catch (IOException) { rejected = true; }
            check(rejected && (!Directory.Exists(Path.Combine(root, folder)) || !Directory.GetFiles(Path.Combine(root, folder)).Any()), label);
        }
        using (var updates = Serving(goodSums, good)) await Refused(updates, release with { Signature = null }, "unsigned", "A release without SHA256SUMS.txt.sig is never downloaded");
        using (var updates = Serving(goodSums, good, tagToSign: "v0.1.4")) await Refused(updates, release, "other-tag", "A signature made for another release tag is refused");
        using (var updates = Serving(goodSums, good, signature: "not base64!")) await Refused(updates, release, "malformed-sig", "A malformed signature is refused");
        using (var updates = new UpdateService(new Handler(r => new(HttpStatusCode.OK) { Content = new ByteArrayContent(r.RequestUri!.AbsolutePath.EndsWith(".sig") ? Encoding.ASCII.GetBytes(Sign("v0.1.5", Encoding.UTF8.GetBytes(goodSums))) : r.RequestUri.AbsolutePath.EndsWith("SHA256SUMS.txt") ? Encoding.UTF8.GetBytes(goodSums) : good) })))
            await Refused(updates, release, "real-key", "Throwaway test signatures don't verify against the real release key");
        using (var other = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            check(!UpdateSignature.Verify("v0.1.5", Encoding.UTF8.GetBytes(goodSums), Sign("v0.1.5", Encoding.UTF8.GetBytes(goodSums)), Convert.ToBase64String(other.ExportSubjectPublicKeyInfo())), "A signature from another key fails");
        check(!UpdateSignature.Verify("v0.1.5", Encoding.UTF8.GetBytes(goodSums.Replace('a', 'b').Replace('0', '1')), Sign("v0.1.5", Encoding.UTF8.GetBytes(goodSums)), TestPublicKey), "A changed checksum list fails the signature");
        using (var real = ECDsa.Create())
        { real.ImportSubjectPublicKeyInfo(Convert.FromBase64String(UpdateSignature.PublicKey), out _); check(real.KeySize == 256, "The built-in release key is a P-256 public key"); }
        check(Encoding.UTF8.GetString(UpdateSignature.Payload("v0.1.5", [])) == "remicks/RustyLlama update signature v1\nv0.1.5\n", "The signed text names this repository and the release tag");
        string? script = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null && script is null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Sign-Release.ps1"))) script = File.ReadAllText(Path.Combine(dir.FullName, "Sign-Release.ps1"));
        check(script is not null && script.Contains("$Repo = 'remicks/RustyLlama'") && script.Contains("\"$Repo update signature v1`n$Tag`n\"") && !script.Contains("BEGIN " + "PRIVATE KEY"), "The signing script signs the same text RustyLlama checks and holds no key material");
        check(script is not null && script.Contains("ExportEncryptedPkcs8PrivateKeyPem") && !script.Contains(".ExportPkcs8PrivateKeyPem("), "The signing script writes its key backup encrypted with a passphrase, never in plain text");
        foreach (var name in new[] { "../escape.exe", "C:/evil.exe", "folder/../../escape.exe", "_previous-version/RustyLlama.exe" })
        {
            var file = Path.Combine(root, "unsafe.zip"); await File.WriteAllBytesAsync(file, Zip(("RustyLlama.exe", "x"), (name, "x")));
            bool rejected = false; try { UpdateService.InspectPackage(file); } catch (IOException) { rejected = true; }
            check(rejected, "Unsafe update archive path is rejected: " + name);
        }
        using (var updates = Serving(new string('0',64) + "  RustyLlama-0.1.5-win-x64.zip\n", good))
        { bool rejected = false; try { await updates.StageAsync(release, Path.Combine(root, "bad-hash"), default); } catch (IOException) { rejected = true; } check(rejected && !Directory.GetFiles(Path.Combine(root, "bad-hash")).Any(), "Mismatched update hashes are rejected and temporary packages removed"); }

        // Installer: replace program files, keep user files, roll back.
        var app = Path.Combine(root, "portable app");
        Directory.CreateDirectory(Path.Combine(app, "Chat")); Directory.CreateDirectory(Path.Combine(app, "models"));
        File.WriteAllText(Path.Combine(app, "RustyLlama.exe"), "old exe"); File.WriteAllText(Path.Combine(app, "Chat", "chat.js"), "old js");
        File.WriteAllText(Path.Combine(app, "only-old.dll"), "old only"); File.WriteAllText(Path.Combine(app, "models", "coder.gguf"), "weights");
        UpdateInstaller.EnsureInstallable(app);
        bool devRefused = false; try { UpdateInstaller.EnsureInstallable(Path.Combine(root, "bin", "Debug", "net10.0-windows")); } catch (InvalidOperationException) { devRefused = true; }
        check(devRefused, "Updates refuse to install over development build output");
        var zipPath = Path.Combine(root, "new.zip"); await File.WriteAllBytesAsync(zipPath, Zip(("RustyLlama.exe", "new exe"), ("Chat/chat.js", "new js"), ("Chat/new.css", "new css")));
        var extracted = UpdateInstaller.Extract(zipPath, Path.Combine(root, "extracted"));
        using (var locked = new FileStream(Path.Combine(app, "Chat", "chat.js"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            UpdateInstaller.Apply(extracted, app, new(0, 1, 4), new(0, 1, 5)); // an open-with-delete-share file models a loaded DLL, which Windows lets us rename
        check(File.ReadAllText(Path.Combine(app, "RustyLlama.exe")) == "new exe" && File.ReadAllText(Path.Combine(app, "Chat", "chat.js")) == "new js" && File.Exists(Path.Combine(app, "Chat", "new.css")),
            "Installing replaces program files, including ones currently open");
        check(File.ReadAllText(Path.Combine(app, "models", "coder.gguf")) == "weights" && File.Exists(Path.Combine(app, "only-old.dll")), "Installing leaves models and files outside the package untouched");
        check(UpdateInstaller.HasBackup(app) && UpdateInstaller.ReadJournal(app) is { FromVersion: "0.1.4", ToVersion: "0.1.5" }, "The replaced version is kept for rollback");
        var restored = UpdateInstaller.RestorePrevious(app);
        UpdateInstaller.CleanTrash(app);
        check(restored == "0.1.4" && File.ReadAllText(Path.Combine(app, "RustyLlama.exe")) == "old exe" && File.ReadAllText(Path.Combine(app, "Chat", "chat.js")) == "old js" &&
            !File.Exists(Path.Combine(app, "Chat", "new.css")) && !UpdateInstaller.HasBackup(app) && !Directory.Exists(Path.Combine(app, UpdateInstaller.TrashFolderName)),
            "Restoring the previous version puts back old files and removes added ones");

        // A failure part-way through (a file that cannot be renamed) restores everything.
        bool failed = false;
        using (var blocked = new FileStream(Path.Combine(app, "Chat", "chat.js"), FileMode.Open, FileAccess.Read, FileShare.Read))
            try { UpdateInstaller.Apply(extracted, app, new(0, 1, 4), new(0, 1, 5)); } catch (IOException) { failed = true; }
        UpdateInstaller.CleanTrash(app);
        check(failed && File.ReadAllText(Path.Combine(app, "RustyLlama.exe")) == "old exe" && File.ReadAllText(Path.Combine(app, "Chat", "chat.js")) == "old js" &&
            !File.Exists(Path.Combine(app, "Chat", "new.css")) && !UpdateInstaller.HasBackup(app), "A failed install rolls back to the original files");

        // An update interrupted after recording a file but before moving it: rollback must leave the file in place (it is still the original).
        var backup = Path.Combine(app, UpdateInstaller.BackupFolderName); Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(backup, "update-journal.json"), System.Text.Json.JsonSerializer.Serialize(new UpdateInstaller.Journal { FromVersion = "0.1.4", ToVersion = "0.1.5", Replaced = ["RustyLlama.exe"] }));
        UpdateInstaller.RestorePrevious(app); UpdateInstaller.CleanTrash(app);
        check(File.ReadAllText(Path.Combine(app, "RustyLlama.exe")) == "old exe" && !UpdateInstaller.HasBackup(app), "Rolling back an interrupted update never removes a file whose backup was not made yet");
        VerifyRollbackChain(root, check);
    }

    internal static void VerifyRollbackChain(string root, Action<bool, string> check)
    {
        var app = Path.Combine(root, "chain-install");
        var second = Path.Combine(root, "chain-v2");
        var third = Path.Combine(root, "chain-v3");
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(second);
        Directory.CreateDirectory(third);
        var exe = "RustyLlama.exe";
        File.WriteAllText(Path.Combine(app, exe), "v1");
        Installation.RecordProgramFiles(app, [exe]);
        File.WriteAllText(Path.Combine(second, exe), "v2");
        File.WriteAllText(Path.Combine(third, exe), "v3");
        File.WriteAllText(Path.Combine(third, "third.dll"), "v3 only");
        UpdateInstaller.Apply(second, app, new(1, 0, 0), new(1, 0, 1));
        var manifest = File.ReadAllBytes(Path.Combine(app, Installation.ManifestName));
        bool restartFailed = false;
        try { UpdateInstaller.Apply(third, app, new(1, 0, 1), new(1, 0, 2), () => throw new IOException("Synthetic restart error"), recordInstalledManifest: true); }
        catch (IOException ex) { restartFailed = ex.Message == "Synthetic restart error"; }
        UpdateInstaller.CleanTrash(app);
        check(restartFailed && File.ReadAllText(Path.Combine(app, exe)) == "v2" &&
            !File.Exists(Path.Combine(app, "third.dll")) &&
            File.ReadAllBytes(Path.Combine(app, Installation.ManifestName)).SequenceEqual(manifest) &&
            UpdateInstaller.ReadJournal(app) is { FromVersion: "1.0.0", ToVersion: "1.0.1" },
            "A restart failure restores the current version, its inventory, and the older rollback even after cleanup");
        Directory.CreateDirectory(Path.Combine(app, "third.dll")); // physically prevents the copy without touching real executables
        bool copyFailed = false;
        try { UpdateInstaller.Apply(third, app, new(1, 0, 1), new(1, 0, 2)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { copyFailed = ex is not UpdateRecoveryException; }
        check(copyFailed && File.ReadAllText(Path.Combine(app, exe)) == "v2" && UpdateInstaller.ReadJournal(app)?.FromVersion == "1.0.0",
            "A copy failure preserves the current version and the older rollback without a restart hook");
        check(UpdateInstaller.RestorePrevious(app) == "1.0.0" && File.ReadAllText(Path.Combine(app, exe)) == "v1",
            "The previous backup remains usable after both failures");

        var interrupted = Path.Combine(root, "chain-recovery-failure");
        Directory.CreateDirectory(interrupted);
        File.WriteAllText(Path.Combine(interrupted, exe), "v1");
        UpdateInstaller.Apply(second, interrupted, new(1, 0, 0), new(1, 0, 1));
        bool recoveryFailure = false;
        try
        {
            UpdateInstaller.Apply(third, interrupted, new(1, 0, 1), new(1, 0, 2), () =>
            {
                File.Move(Path.Combine(interrupted, exe), Path.Combine(interrupted, "synthetic-blocked-update"));
                Directory.CreateDirectory(Path.Combine(interrupted, exe));
                throw new IOException("Synthetic failed restart and file restoration");
            });
        }
        catch (UpdateRecoveryException ex) { recoveryFailure = ex.InnerException is AggregateException; }
        UpdateInstaller.CleanTrash(interrupted);
        var retained = Directory.EnumerateDirectories(Path.Combine(interrupted, UpdateInstaller.RecoveryFolderName)).Single();
        check(recoveryFailure && File.ReadAllText(Path.Combine(retained, exe)) == "v1" &&
            File.ReadAllText(Path.Combine(interrupted, UpdateInstaller.BackupFolderName, exe)) == "v2",
            "Unverified recovery reports failure and leaves both backup generations outside trash cleanup");
    }
}
