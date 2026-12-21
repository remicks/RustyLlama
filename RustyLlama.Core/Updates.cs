using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace RustyLlama;

public sealed record AvailableUpdate(Version Version, Uri Page, Uri Package, Uri Checksums, bool Prerelease = false, Uri? Signature = null)
{
    public string Tag => "v" + Version;
}
public sealed class UpdateService : IDisposable
{
    public const string Repository = "remicks/RustyLlama";
    public static readonly Version Current = AppVersion.Current;
    public const string ReleasesPage = "https://github.com/remicks/RustyLlama/releases";
    private readonly HttpClient http;
    /// <summary>The public key release checksum lists must be signed with. Tests substitute a throwaway key.</summary>
    public string SigningKey { get; init; } = UpdateSignature.PublicKey;
    public UpdateService(HttpMessageHandler? handler = null)
    {
        // No overall limit: a large update on a slow link keeps going while data arrives (each read has its own idle limit).
        http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RustyLlama/" + Current);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }
    public static bool TrustedAsset(Uri uri) => SafeDownload.IsPlainHttps(uri) &&
        (uri.Host == "github.com" && uri.AbsolutePath.StartsWith("/" + Repository + "/releases/download/", StringComparison.Ordinal) ||
         uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com");
    private async Task<HttpResponseMessage> OpenAssetAsync(Uri address, CancellationToken token)
    {
        var response = await SafeDownload.OpenAsync(http, address, TrustedAsset, () => new IOException("Update asset host is not trusted."), "update", token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) { response.Dispose(); throw new IOException("The update download is unavailable (HTTP " + (int)response.StatusCode + ")."); }
        return response;
    }
    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, long maximum, CancellationToken token)
    {
        await using var input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var bytes = new MemoryStream(); var buffer = new byte[16384]; int count;
        while ((count = await SafeDownload.ReadAsync(input, buffer, token).ConfigureAwait(false)) > 0)
        { if (bytes.Length + count > maximum) throw new IOException("Update response exceeded its size limit."); bytes.Write(buffer, 0, count); }
        return bytes.ToArray();
    }
    /// <summary>Returns the newest published release newer than <see cref="Current"/>. Previews (GitHub pre-releases) count only
    /// with <paramref name="includePreviews"/>, which is the user's opt-in.</summary>
    public async Task<AvailableUpdate?> CheckAsync(CancellationToken token, bool includePreviews = false)
    {
        using var response = await http.GetAsync("https://api.github.com/repos/" + Repository + "/releases?per_page=20", HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized)
            throw new IOException("Release checks are unavailable: the release repository could not be reached publicly.");
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new IOException("GitHub is rate-limiting update checks. Try again later.");
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await ReadBoundedAsync(response.Content, 4_194_304, token));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new IOException("Release metadata is invalid.");
        JsonElement? best = null; Version? bestVersion = null;
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object) continue;
            if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
            if (!includePreviews && release.TryGetProperty("prerelease", out var preview) && preview.ValueKind == JsonValueKind.True) continue;
            var tag = release.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
            if (!Regex.IsMatch(tag, @"^v?\d+\.\d+\.\d+$") || !Version.TryParse(tag.TrimStart('v'), out var version)) continue;
            if (bestVersion is null || version > bestVersion) { best = release; bestVersion = version; }
        }
        if (best is not { } root || bestVersion is null || bestVersion <= Current) return null;
        // Unusual metadata (no assets list, odd types, the same name twice) means "not available", never an unexpected exception.
        static string? Text(JsonElement e, string property) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        Uri? Optional(string name)
        {
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
            var matches = assets.EnumerateArray().Where(x => Text(x, "name") == name).ToList();
            if (matches.Count != 1 || !Uri.TryCreate(Text(matches[0], "browser_download_url"), UriKind.Absolute, out var uri) ||
                uri.Host != "github.com" || !TrustedAsset(uri)) return null;
            return uri;
        }
        Uri Asset(string name) => Optional(name) ?? throw new IOException("Release " + bestVersion + " is missing a trusted portable package or checksum.");
        var tagName = root.GetProperty("tag_name").GetString()!;
        bool prerelease = root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True;
        return new(bestVersion, new Uri(ReleasesPage + "/tag/" + tagName), Asset($"RustyLlama-{bestVersion}-win-x64.zip"), Asset("SHA256SUMS.txt"), prerelease, Optional(UpdateSignature.FileName));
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
            if (name.Split('/')[0].Equals(UpdateInstaller.BackupFolderName, StringComparison.OrdinalIgnoreCase) || name.Split('/')[0].Equals(UpdateInstaller.TrashFolderName, StringComparison.OrdinalIgnoreCase) ||
                name.Split('/')[0].Equals(UpdateInstaller.RecoveryFolderName, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The update archive uses a reserved folder name.");
        }
        if (!names.Contains("RustyLlama.exe")) throw new IOException("This package does not contain RustyLlama.exe.");
    }
    public async Task<string> StageAsync(AvailableUpdate release, string folder, CancellationToken token)
    {
        var fileName = $"RustyLlama-{release.Version}-win-x64.zip";
        if (release.Signature is not { } signatureUri)
            throw new IOException("Release " + release.Version + " isn't signed for in-app updates, so it won't be installed. Download it from the release page instead.");
        byte[] sumBytes, signature;
        using (var sums = await OpenAssetAsync(release.Checksums, token)) sumBytes = await ReadBoundedAsync(sums.Content, UpdateSignature.MaximumSumsBytes, token);
        using (var sig = await OpenAssetAsync(signatureUri, token)) signature = await ReadBoundedAsync(sig.Content, UpdateSignature.MaximumBytes, token);
        if (!UpdateSignature.Verify(release.Tag, sumBytes, System.Text.Encoding.ASCII.GetString(signature), SigningKey))
            throw new IOException("Release " + release.Version + "'s checksum list isn't signed with the RustyLlama release key, so nothing was downloaded. Report this on GitHub.");
        var checksum = System.Text.Encoding.UTF8.GetString(sumBytes);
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
                while ((count = await SafeDownload.ReadAsync(input, buffer, token)) > 0)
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

public static class AppVersion
{
    /// <summary>Three-part version from the assembly (set by the csproj Version property).</summary>
    public static Version Current { get; } = Normalize(typeof(AppVersion).Assembly.GetName().Version ?? new Version(0, 0, 0));
    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}

/// <summary>
/// Installs a verified portable ZIP over the running app folder. Windows allows renaming files that are in use,
/// so each file the update replaces is moved into a backup folder (same volume) and the new file is copied in.
/// Files not in the package (models, runtimes, user files) are never touched. Any failure restores the backup.
/// </summary>
public sealed class UpdateRecoveryException(string message, Exception updateError, Exception recoveryError)
    : IOException(message, new AggregateException(updateError, recoveryError));

public static class UpdateInstaller
{
    public const string BackupFolderName = "_previous-version";
    public const string TrashFolderName = "_update-trash";
    public const string RecoveryFolderName = "_update-recovery";
    private const string JournalName = "update-journal.json";
    public sealed class Journal
    {
        public string FromVersion { get; set; } = "";
        public string ToVersion { get; set; } = "";
        public List<string> Replaced { get; set; } = [];
        public List<string> Added { get; set; } = [];
    }

    /// <summary>Refuses development output folders and folders the current user cannot write.</summary>
    public static void EnsureInstallable(string appDir)
    {
        var full = Path.GetFullPath(appDir);
        if (Regex.IsMatch(full, @"[\\/]bin[\\/](Debug|Release)[\\/]", RegexOptions.IgnoreCase))
            throw new InvalidOperationException("This copy is a development build. Updates install only into a portable RustyLlama folder.");
        if (!File.Exists(Path.Combine(full, "RustyLlama.exe"))) throw new InvalidOperationException("The app folder does not contain RustyLlama.exe.");
        var probe = Path.Combine(full, ".update-probe-" + Guid.NewGuid().ToString("N"));
        try { File.WriteAllText(probe, ""); File.Delete(probe); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new InvalidOperationException("RustyLlama cannot write to its folder (" + full + "). Move the portable folder somewhere your account can write, or update manually.", ex); }
    }

    /// <summary>Extracts a package already checked by <see cref="UpdateService.InspectPackage"/> into an empty folder.</summary>
    public static string Extract(string zipPath, string destination)
    {
        UpdateService.InspectPackage(zipPath);
        if (Directory.Exists(destination)) Directory.Delete(destination, true);
        Directory.CreateDirectory(destination);
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var e in zip.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(root, e.FullName.Replace('\\', '/')));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("Unsafe update archive path.");
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            e.ExtractToFile(target, false);
        }
        return destination;
    }

    private static string Inside(string root, string relative)
    {
        var baseDir = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(baseDir, relative));
        if (!full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase)) throw new IOException("Path escapes the app folder: " + relative);
        return full;
    }
    private static void MoveInto(string source, string destination)
    { Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Move(source, destination, true); }

    public static bool HasBackup(string appDir) => File.Exists(Path.Combine(appDir, BackupFolderName, JournalName));
    public static Journal? ReadJournal(string appDir)
    {
        try { return JsonSerializer.Deserialize<Journal>(File.ReadAllText(Path.Combine(appDir, BackupFolderName, JournalName))); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Deletes leftovers from earlier swaps. Files in use by an exited process are deletable by now; failures are ignored.</summary>
    public static void CleanTrash(string appDir)
    {
        var trash = Path.Combine(appDir, TrashFolderName);
        try { if (Directory.Exists(trash)) Directory.Delete(trash, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Applies the extracted update to <paramref name="appDir"/>. On failure the original files are restored and the exception rethrown.</summary>
    public static void Apply(string extractedDir, string appDir, Version from, Version to, Action? verifyAndCommit = null, bool recordInstalledManifest = false)
    {
        appDir = Path.GetFullPath(appDir);
        var backup = Path.Combine(appDir, BackupFolderName);
        var trash = Path.Combine(appDir, TrashFolderName);
        // Keep the last known-good backup out of normal trash cleanup until this update commits.
        var retainedBackup = Path.Combine(appDir, RecoveryFolderName, "prior-" + Guid.NewGuid().ToString("N"));
        bool retained = false, started = false;
        var journal = new Journal { FromVersion = from.ToString(), ToVersion = to.ToString() };
        var journalPath = Path.Combine(backup, JournalName);
        void Save() => WriteJournal(journalPath, journal);
        try
        {
            if (Directory.Exists(backup)) { MoveDirectory(backup, retainedBackup); retained = true; }
            Directory.CreateDirectory(backup);
            started = true;
            Save();
            var files = Directory.EnumerateFiles(extractedDir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(extractedDir, f))
                // Swap the launcher last so a failure leaves the old executable in place for as long as possible.
                .OrderBy(r => r.Equals("RustyLlama.exe", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var relative in files)
            {
                var target = Inside(appDir, relative);
                // Record each file before touching it, so a crash at any point leaves a journal that can roll back what happened.
                if (File.Exists(target)) { journal.Replaced.Add(relative); Save(); MoveInto(target, Inside(backup, relative)); }
                else { journal.Added.Add(relative); Save(); }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(extractedDir, relative), target, false);
            }
            // Installed copies keep a list of their program files so uninstall removes only those.
            if ((recordInstalledManifest || verifyAndCommit is null) && File.Exists(Path.Combine(appDir, Installation.ManifestName)))
            {
                // The generated uninstall inventory must roll back with the program files.
                var manifest = Installation.ManifestName;
                if (!journal.Replaced.Contains(manifest, StringComparer.OrdinalIgnoreCase) && !journal.Added.Contains(manifest, StringComparer.OrdinalIgnoreCase))
                {
                    journal.Replaced.Add(manifest); Save();
                    var live = Inside(appDir, manifest);
                    var saved = Inside(backup, manifest);
                    MoveInto(live, saved);
                    File.Copy(saved, live, false);
                }
                Installation.RecordProgramFiles(appDir, files);
            }
            verifyAndCommit?.Invoke();
        }
        catch (Exception updateError)
        {
            try
            {
                if (started) Restore(appDir, journal, deleteBackup: true);
                if (retained) MoveDirectory(retainedBackup, backup);
            }
            catch (Exception recoveryError)
            {
                throw new UpdateRecoveryException(
                    "The update failed and recovery could not be verified. Do not run the updated app. The recovery files were left in its folder.",
                    updateError, recoveryError);
            }
            throw;
        }
        // The restart/verification succeeded. A failure to tidy the old backup is not a failed update.
        if (retained)
            try { MoveDirectory(retainedBackup, Path.Combine(trash, Path.GetFileName(retainedBackup))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Restores the version recorded in the backup folder. Returns the restored version.</summary>
    public static string RestorePrevious(string appDir)
    {
        appDir = Path.GetFullPath(appDir);
        var journal = ReadJournal(appDir) ?? throw new InvalidOperationException("No previous version is available to restore.");
        Restore(appDir, journal, deleteBackup: true);
        return journal.FromVersion;
    }

    /// <summary>Writes the journal to a temporary file, flushes it to disk and swaps it in, so a crash never leaves half a journal.</summary>
    private static void WriteJournal(string path, Journal journal)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { JsonSerializer.Serialize(stream, journal); stream.Flush(true); }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void Restore(string appDir, Journal journal, bool deleteBackup)
    {
        var backup = Path.Combine(appDir, BackupFolderName);
        var trash = Path.Combine(appDir, TrashFolderName, "rollback-" + Guid.NewGuid().ToString("N"));
        var errors = new List<string>();
        // A replaced file whose backup is missing was recorded but never moved (interrupted update): the file in place is still the original.
        foreach (var relative in journal.Added.Concat(journal.Replaced.Where(r => File.Exists(Inside(backup, r)))))
        {
            try { var current = Inside(appDir, relative); if (File.Exists(current)) MoveInto(current, Inside(trash, relative)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(relative + ": " + ex.Message); }
        }
        foreach (var relative in journal.Replaced)
        {
            try { var saved = Inside(backup, relative); if (File.Exists(saved)) MoveInto(saved, Inside(appDir, relative)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(relative + ": " + ex.Message); }
        }
        if (deleteBackup && errors.Count == 0) MoveDirectory(backup, Path.Combine(appDir, TrashFolderName, "used-backup-" + Guid.NewGuid().ToString("N")));
        if (errors.Count > 0) throw new IOException("Some files could not be restored. The previous files remain in " + backup + ".\n" + string.Join("\n", errors.Take(5)));
    }

    private static void MoveDirectory(string source, string destination)
    {
        if (!Directory.Exists(source)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        Directory.Move(source, destination);
    }
}
