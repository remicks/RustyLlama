using System.Text.Json;
using System.Security.Cryptography;
namespace RustyLlama;

/// <summary>A portable copy is marked by RustyLlama.portable next to the EXE and keeps Data, Models and Runtimes beside it.</summary>
public static class PortableLayout
{
    public const string MarkerName = "RustyLlama.portable";
    public static bool IsPortable(string appFolder) => File.Exists(Path.Combine(appFolder, MarkerName));
    public static string DataFolder(string root) => Path.Combine(root, "Data");
    public static string ModelsFolder(string root) => Path.Combine(root, "Models");
    public static string RuntimesFolder(string root) => Path.Combine(root, "Runtimes");
    /// <summary>".\Models\x.gguf" for paths inside <paramref name="root"/>; anything else unchanged.</summary>
    public static string ToStored(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return path;
        var full = Path.GetFullPath(path); var baseDir = root.TrimEnd('\\') + "\\";
        return full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase) ? ".\\" + full[baseDir.Length..] : string.Equals(full.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? "." : path;
    }
    /// <summary>Resolves a stored relative path against the current location of the portable folder (any drive letter). Escapes are ignored.</summary>
    public static string FromStored(string path, string root)
    {
        if (path is not ("." or "") && !path.StartsWith(".\\", StringComparison.Ordinal) && !path.StartsWith("./", StringComparison.Ordinal)) return path;
        if (path.Length == 0) return path;
        var baseDir = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(baseDir + Path.DirectorySeparatorChar, path));
        return full.Equals(baseDir, StringComparison.OrdinalIgnoreCase) || full.StartsWith(baseDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : "";
    }
}

public enum CopyKind { Portable, Installed }
/// <summary>Where a copy goes: program files, settings/data, models and runtimes.</summary>
public sealed record CopyTarget(CopyKind Kind, string ProgramFolder, string DataFolder, string ModelsFolder, string RuntimesFolder)
{
    public static CopyTarget Portable(string folder) { var f = Path.GetFullPath(folder).TrimEnd('\\'); return new(CopyKind.Portable, f, PortableLayout.DataFolder(f), PortableLayout.ModelsFolder(f), PortableLayout.RuntimesFolder(f)); }
    public static CopyTarget Installed(Installation? install = null) => new(CopyKind.Installed, (install ?? new Installation()).ExistingFolder() ?? Installation.DefaultFolder, ProfileStore.DefaultLocalFolder,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RustyLlama", "Models"), RuntimeInstaller.DefaultRoot);
}
/// <summary>A model file or runtime folder that can be included in a copy.</summary>
public sealed record CopyItem(string Kind, string Label, string Source, long Bytes)
{
    public bool IsFolder => Kind == "runtime";
    public override string ToString() => $"{Label} · {AppCopy.Size(Bytes)}";
}

public static class AppCopy
{
    private static readonly string[] SkippedTopFolders = ["Data", "Models", "Runtimes", UpdateInstaller.BackupFolderName, UpdateInstaller.TrashFolderName, UpdateInstaller.RecoveryFolderName];
    public static string Size(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1_000_000_000d:0.0} GB" : $"{bytes / 1_000_000d:0} MB";
    private static long FolderBytes(string folder) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
    /// <summary>Program files of the running app, without per-copy data, models, runtimes or update leftovers.</summary>
    public static IEnumerable<string> ProgramFiles(string appFolder) => Directory.EnumerateFiles(appFolder, "*", SearchOption.AllDirectories).Where(f =>
    {
        var rel = Path.GetRelativePath(appFolder, f); var top = rel.Split(Path.DirectorySeparatorChar)[0];
        return !(rel.Contains(Path.DirectorySeparatorChar) && SkippedTopFolders.Contains(top, StringComparer.OrdinalIgnoreCase)) && !rel.Equals(PortableLayout.MarkerName, StringComparison.OrdinalIgnoreCase) && !rel.Equals(Installation.ManifestName, StringComparison.OrdinalIgnoreCase);
    });
    public static long ProgramBytes(string appFolder) => ProgramFiles(appFolder).Sum(f => new FileInfo(f).Length);

    /// <summary>Everything the user can choose to bring along: model files in use and the runtime folders their profiles and the image studio use.</summary>
    public static IReadOnlyList<CopyItem> Candidates(Preferences p, string runtimeRoot)
    {
        var items = new List<CopyItem>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void File_(string kind, string label, string? path) { if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) && seen.Add(Path.GetFullPath(path))) items.Add(new(kind, label, Path.GetFullPath(path), new FileInfo(path).Length)); }
        foreach (var profile in p.Profiles) File_("model", profile.Name, profile.Model);
        File_("image", "Image model · " + Path.GetFileName(p.Image.Model), p.Image.Model);
        File_("image", "Image text encoder · " + Path.GetFileName(p.Image.Encoder), p.Image.Encoder);
        File_("image", "Image VAE · " + Path.GetFileName(p.Image.Vae), p.Image.Vae);
        void Runtime(string label, string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
            var full = Path.GetFullPath(folder).TrimEnd('\\');
            // A runtime folder must hold the runtime, not a whole models directory.
            if (!seen.Add(full) || Directory.EnumerateFiles(full, "*.gguf", SearchOption.AllDirectories).Any()) return;
            items.Add(new("runtime", label, full, FolderBytes(full)));
        }
        foreach (var r in RuntimeInstaller.Installed(runtimeRoot)) Runtime("Runtime · " + (RuntimeCatalog.Offers.FirstOrDefault(o => o.Id == r.Id)?.Title ?? r.Id), r.Folder);
        foreach (var exe in p.Profiles.Select(x => x.Executable).Append(p.TextRuntime).Where(File.Exists)) Runtime("Runtime · " + Path.GetFileName(Path.GetDirectoryName(exe)), Path.GetDirectoryName(exe));
        if (File.Exists(p.Image.Executable)) Runtime("Image runtime · " + Path.GetFileName(Path.GetDirectoryName(p.Image.Executable)), Path.GetDirectoryName(p.Image.Executable));
        return items;
    }

    /// <summary>Refuses targets that would copy the app into itself, a drive root, a system folder, or over unrelated files.</summary>
    public static void Validate(string appFolder, CopyTarget target)
    {
        var app = Path.GetFullPath(appFolder).TrimEnd('\\'); var dest = target.ProgramFolder.TrimEnd('\\');
        if (!Installation.IsSafeTarget(dest)) throw new InvalidOperationException("Choose a folder for RustyLlama, for example E:\\RustyLlama, not a drive root or system folder.");
        if (dest.Equals(app, StringComparison.OrdinalIgnoreCase) || dest.StartsWith(app + "\\", StringComparison.OrdinalIgnoreCase) || app.StartsWith(dest + "\\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The destination can't be this copy's own folder or inside it.");
        if (Directory.Exists(dest) && Directory.EnumerateFileSystemEntries(dest).Any() && !File.Exists(Path.Combine(dest, "RustyLlama.exe")))
            throw new InvalidOperationException("That folder already has other files in it. Choose an empty folder or an existing RustyLlama folder.");
    }

    /// <summary>Copies the app, the chosen items and the settings (rewritten for the new locations). Returns the settings written to the target.
    /// On failure or cancellation, files created by this copy are removed.</summary>
    public static async Task<Preferences> CopyAsync(string appFolder, Preferences current, CopyTarget target, IReadOnlyList<CopyItem> items, IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        Validate(appFolder, target);
        var program = ProgramFiles(appFolder).ToList();
        long total = program.Sum(f => new FileInfo(f).Length) + items.Sum(i => i.Bytes);
        // Free space per destination drive (program, models and runtimes can be on different drives for installs).
        var needs = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        void Need(string folder, long bytes) { var root = Path.GetPathRoot(Path.GetFullPath(folder))!; needs[root] = needs.GetValueOrDefault(root) + bytes; }
        Need(target.ProgramFolder, program.Sum(f => new FileInfo(f).Length) + 1_000_000);
        foreach (var i in items) Need(i.IsFolder ? target.RuntimesFolder : target.ModelsFolder, i.Bytes);
        foreach (var (root, bytes) in needs)
            if (new DriveInfo(root).AvailableFreeSpace < bytes + 64_000_000) throw new IOException($"Not enough free space on {root}: {Size(bytes)} needed, {Size(new DriveInfo(root).AvailableFreeSpace)} free.");

        var created = new List<string>(); var createdDirs = new List<string>(); long done = 0;
        var backups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // old file or folder -> new
        void Dir(string folder) { if (!Directory.Exists(folder)) { Directory.CreateDirectory(folder); createdDirs.Add(folder); } }
        void Backup(string path)
        {
            if (!File.Exists(path)) { created.Add(path); return; }
            if (backups.ContainsKey(path)) return;
            var backup = path + ".rustyllama-copy-" + Guid.NewGuid().ToString("N");
            File.Move(path, backup); backups.Add(path, backup);
        }
        async Task Copy(string source, string destination)
        {
            Dir(Path.GetDirectoryName(destination)!);
            var partial = destination + ".rustyllama-copy-" + Guid.NewGuid().ToString("N") + ".partial";
            created.Add(partial);
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, true))
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, true))
            {
                var buffer = new byte[1 << 20]; int read; long reportAt = 0;
                while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false); done += read;
                    if (Environment.TickCount64 - reportAt > 200) { reportAt = Environment.TickCount64; progress?.Report(new(done, total, "Copying " + Path.GetFileName(source))); }
                }
            }
            if (new FileInfo(partial).Length != new FileInfo(source).Length) throw new IOException("Copy check failed for " + Path.GetFileName(source) + ".");
            token.ThrowIfCancellationRequested();
            Backup(destination);
            File.Move(partial, destination);
        }
        try
        {
            Dir(target.ProgramFolder);
            foreach (var file in program) await Copy(file, Path.Combine(target.ProgramFolder, Path.GetRelativePath(appFolder, file)));
            if (target.Kind == CopyKind.Installed)
            {
                var manifest = Path.Combine(target.ProgramFolder, Installation.ManifestName); Backup(manifest);
                Installation.RecordProgramFiles(target.ProgramFolder, program.Select(f => Path.GetRelativePath(appFolder, f)));
            }
            if (target.Kind == CopyKind.Portable) { var marker = Path.Combine(target.ProgramFolder, PortableLayout.MarkerName); Backup(marker); File.WriteAllText(marker, "This RustyLlama copy keeps its settings, models and runtimes in this folder.\r\n"); }
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string Unique(string folder, string name)
            {
                var candidate = name; int n = 2;
                while (File.Exists(Path.Combine(folder, candidate)) || Directory.Exists(Path.Combine(folder, candidate)) || !usedNames.Add(Path.Combine(folder, candidate))) candidate = Path.GetFileNameWithoutExtension(name) + $" ({n++})" + Path.GetExtension(name);
                return Path.Combine(folder, candidate);
            }
            foreach (var item in items.Where(i => i.IsFolder))
            {
                var dest = Unique(target.RuntimesFolder, Path.GetFileName(item.Source));
                foreach (var file in Directory.EnumerateFiles(item.Source, "*", SearchOption.AllDirectories)) await Copy(file, Path.Combine(dest, Path.GetRelativePath(item.Source, file)));
                map[item.Source] = dest;
            }
            foreach (var item in items.Where(i => !i.IsFolder))
            {
                var existing = Path.Combine(target.ModelsFolder, Path.GetFileName(item.Source));
                bool same = false;
                if (File.Exists(existing) && new FileInfo(existing).Length == new FileInfo(item.Source).Length)
                {
                    progress?.Report(new(done, total, "Verifying " + Path.GetFileName(item.Source)));
                    await using var source = File.OpenRead(item.Source);
                    await using var destination = File.OpenRead(existing);
                    var sourceHash = await SHA256.HashDataAsync(source, token);
                    var destinationHash = await SHA256.HashDataAsync(destination, token);
                    same = CryptographicOperations.FixedTimeEquals(sourceHash, destinationHash);
                }
                var dest = same ? existing : Unique(target.ModelsFolder, Path.GetFileName(item.Source));
                if (!same) await Copy(item.Source, dest);
                else done += item.Bytes;
                map[item.Source] = dest;
            }
            var settings = Rewrite(current, map, target);
            Dir(target.DataFolder);
            var settingsPath = Path.Combine(target.DataFolder, "settings.json");
            token.ThrowIfCancellationRequested();
            Backup(settingsPath);
            ProfileStore.WriteAtomic(settingsPath, ProfileStore.Serialize(settings, target.Kind == CopyKind.Portable ? target.ProgramFolder : null));
            progress?.Report(new(total, total, "Done"));
            foreach (var backup in backups.Values) try { File.Delete(backup); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return settings;
        }
        catch (Exception failure)
        {
            foreach (var file in created) try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            // Restore every replaced file before cleaning new directories. Keep a backup if restoration fails.
            var errors = new List<Exception>();
            foreach (var (original, backup) in backups)
                try { File.Move(backup, original, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(ex); }
            if (errors.Count > 0) throw new AggregateException("Copy failed and some files could not be restored. Original files remain in their .rustyllama-copy-* backups.", new[] { failure }.Concat(errors));
            foreach (var dir in createdDirs.OrderByDescending(d => d.Length)) try { Directory.Delete(dir, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Settings for the new copy: profiles only for models that came along, every path pointed at its copied location.</summary>
    internal static Preferences Rewrite(Preferences current, IReadOnlyDictionary<string, string> map, CopyTarget target)
    {
        var p = JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(current, ProfileStore.Json), ProfileStore.Json)!;
        string Map(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return "";
            var full = Path.GetFullPath(path);
            if (map.TryGetValue(full, out var file)) return file;
            foreach (var (from, to) in map) if (full.StartsWith(from.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return Path.Combine(to, full[(from.TrimEnd('\\').Length + 1)..]);
            return ""; // not copied: would not exist on the next PC
        }
        var firstText = map.Values.Select(v => Directory.Exists(v) ? Directory.EnumerateFiles(v, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault() : null).FirstOrDefault(x => x is not null) ?? "";
        p.Profiles = p.Profiles.Where(x => Map(x.Model).Length > 0).ToList();
        foreach (var profile in p.Profiles) { profile.Model = Map(profile.Model); profile.Executable = Map(profile.Executable) is { Length: > 0 } exe ? exe : firstText; }
        if (!p.Profiles.Any(x => x.Id == p.SelectedId)) p.SelectedId = p.Profiles.FirstOrDefault()?.Id ?? "";
        p.TextRuntime = Map(p.TextRuntime) is { Length: > 0 } t ? t : firstText;
        p.Image.Executable = Map(p.Image.Executable); p.Image.Model = Map(p.Image.Model); p.Image.Encoder = Map(p.Image.Encoder); p.Image.Vae = Map(p.Image.Vae);
        p.DownloadFolder = target.ModelsFolder;
        return p;
    }
}
