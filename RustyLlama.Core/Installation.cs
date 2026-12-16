using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
namespace RustyLlama;

/// <summary>Runtimes chosen in the installer, picked up by the app on its next start.</summary>
public sealed record SetupHandoff(string? TextRuntime, string? TextBackend, string? ImageRuntime, string? ImageBackend)
{
    public const string FileName = "setup-handoff.json";
    public void Write(string dataFolder) { Directory.CreateDirectory(dataFolder); ProfileStore.WriteAtomic(Path.Combine(dataFolder, FileName), JsonSerializer.Serialize(this)); }
    /// <summary>Reads and deletes the hand-off. Paths that no longer exist are dropped.</summary>
    public static SetupHandoff? Take(string dataFolder)
    {
        var path = Path.Combine(dataFolder, FileName);
        if (!File.Exists(path)) return null;
        try
        {
            var value = JsonSerializer.Deserialize<SetupHandoff>(File.ReadAllText(path));
            return value is null ? null : value with { TextRuntime = File.Exists(value.TextRuntime) ? value.TextRuntime : null, ImageRuntime = File.Exists(value.ImageRuntime) ? value.ImageRuntime : null };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
        finally { try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }
    /// <summary>Applies runtimes to settings only where the user has none working yet.</summary>
    public bool ApplyTo(Preferences p)
    {
        bool changed = false;
        if (TextRuntime is not null && !File.Exists(p.TextRuntime))
        {
            p.TextRuntime = TextRuntime; changed = true;
            foreach (var profile in p.Profiles.Where(x => x.Runtime == "llama.cpp" && !File.Exists(x.Executable))) profile.Executable = TextRuntime;
        }
        if (ImageRuntime is not null && !File.Exists(p.Image.Executable)) { p.Image.Executable = ImageRuntime; p.Image.Backend = ImageBackend == "CPU" ? "CPU" : "Vulkan"; changed = true; }
        return changed;
    }
}

/// <summary>Per-user installation: program files, shortcuts and the Windows "Installed apps" entry. No administrator rights are used.</summary>
public sealed class Installation
{
    public const string ProductName = "RustyLlama", Publisher = "Degenerates Inc.";
    public const string SuiteFolderName = "Degenerate Apps";
    public static string DefaultFolder => DefaultFolderUnder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    public static string DefaultFolderUnder(string localAppData) => Path.Combine(localAppData, SuiteFolderName, ProductName);
    public string UninstallKey { get; init; } = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\RustyLlama";
    public string RunKey { get; init; } = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public string StartMenuFolder { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
    public string DesktopFolder { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public string StartMenuShortcut => Path.Combine(StartMenuFolder, SuiteFolderName, "RustyLlama.lnk");
    public string LegacyStartMenuShortcut => Path.Combine(StartMenuFolder, "RustyLlama.lnk");
    public string DesktopShortcut => Path.Combine(DesktopFolder, "RustyLlama.lnk");

    /// <summary>Folder of an existing per-user install, from its uninstall entry.</summary>
    public string? ExistingFolder()
    {
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
        return key?.GetValue("InstallLocation") is string folder && IsPathToExistingInstalledCopy(folder) ? Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) : null;
    }
    private static bool IsPathToExistingInstalledCopy(string folder)
    {
        try { return IsSafeTarget(folder) && !PortableLayout.IsPortable(folder) && File.Exists(Path.Combine(folder, "RustyLlama.exe")); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
    }
    public static bool IsSafeTarget(string folder)
    {
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Path.GetFileName(full).Equals(SuiteFolderName, StringComparison.OrdinalIgnoreCase)) return false;
        var parent = Path.GetDirectoryName(full);
        if (parent is not null && Path.GetFileName(parent).Equals(SuiteFolderName, StringComparison.OrdinalIgnoreCase)
            && (IsDirectoryLink(parent) || IsDirectoryLink(full))) return false;
        // Never install into a drive root or a shared system folder that holds other things.
        string[] forbidden = [Path.GetPathRoot(full)!.TrimEnd('\\'), Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")];
        return !forbidden.Any(f => f.Length > 0 && string.Equals(f.TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True for a folder inside this user's profile, which other accounts can't write to by default.</summary>
    public static bool InsideUserProfile(string folder)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return profile.Length > 1 && Path.GetFullPath(folder).StartsWith(profile, StringComparison.OrdinalIgnoreCase);
    }
    /// <summary>A new folder outside the profile (such as C:\RustyLlama) inherits "Authenticated Users: Modify", so another account could
    /// replace RustyLlama.exe, which then runs as this user at sign-in. Limits the folder to this user, SYSTEM and Administrators.</summary>
    public static void RestrictToCurrentUser(string folder)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { WindowsIdentity.GetCurrent().User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(folder).SetAccessControl(security);
    }

    /// <summary>True for a folder that does not exist yet, is empty, or already holds RustyLlama. Setup never installs into a folder with unrelated files.</summary>
    public static bool IsEmptyOrExistingInstall(string folder) =>
        !Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any()
        || (!PortableLayout.IsPortable(folder) && File.Exists(Path.Combine(folder, "RustyLlama.exe")));

    /// <summary>Lists the program files RustyLlama put in an install folder, relative to it. Uninstall removes only these.</summary>
    public const string ManifestName = ".rustyllama-files.json";
    public static IReadOnlyList<string>? ReadProgramFiles(string folder)
    {
        try { return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(folder, ManifestName))); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
    /// <summary>Adds <paramref name="relativeFiles"/> to the folder's program-file list (updates only ever add to it).</summary>
    public static void RecordProgramFiles(string folder, IEnumerable<string> relativeFiles)
    {
        var all = new SortedSet<string>(ReadProgramFiles(folder) ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var file in relativeFiles)
        {
            var relative = file.Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar).Any(p => p is "" or "." or "..")) continue;
            all.Add(relative);
        }
        ProfileStore.WriteAtomic(Path.Combine(folder, ManifestName), JsonSerializer.Serialize(all.ToList()));
    }
    /// <summary>Where uninstall moves files that are in use: a folder on the same drive as the install, so the move never turns into a copy.</summary>
    public static string TrashFolderFor(string folder)
    {
        var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        var temp = Path.GetTempPath();
        var name = "RustyLlama-uninstall-" + Guid.NewGuid().ToString("N");
        if (string.Equals(Path.GetPathRoot(temp), Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase)) return Path.Combine(temp, name);
        return Path.Combine(Path.GetDirectoryName(full) ?? Path.GetPathRoot(full)!, "." + name);
    }

    /// <summary>Installs the portable ZIP into <paramref name="folder"/>. Over an existing install, files are swapped with a backup like an in-app update.</summary>
    public static void InstallFiles(string zipPath, string folder, string workFolder)
    {
        if (!IsSafeTarget(folder)) throw new InvalidOperationException("Choose a dedicated folder for RustyLlama, not " + folder + ".");
        if (!IsEmptyOrExistingInstall(folder)) throw new InvalidOperationException("That folder already has other files in it. Choose an empty folder or an existing RustyLlama folder.");
        // Extract inspects the package itself, so it is opened and checked once.
        var staged = UpdateInstaller.Extract(zipPath, Path.Combine(workFolder, "app-" + Guid.NewGuid().ToString("N")));
        try
        {
            Directory.CreateDirectory(folder);
            if (!InsideUserProfile(folder))
            {
                try { RestrictToCurrentUser(folder); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or IOException or PlatformNotSupportedException)
                { throw new InvalidOperationException("RustyLlama couldn't limit who can change " + folder + ", so other accounts on this PC could replace its program files. Choose a folder inside your user profile, such as " + DefaultFolder + ".", ex); }
            }
            var exe = Path.Combine(folder, "RustyLlama.exe");
            if (File.Exists(exe))
            {
                var from = FileVersionInfo.GetVersionInfo(exe) is { ProductVersion: { } v } && Version.TryParse(v.Split('+')[0], out var parsed) ? AppVersion.Normalize(parsed) : new Version(0, 0, 0);
                UpdateInstaller.Apply(staged, folder, from, AppVersion.Current);
                UpdateInstaller.CleanTrash(folder);
            }
            else
                foreach (var file in Directory.EnumerateFiles(staged, "*", SearchOption.AllDirectories))
                {
                    var target = Path.Combine(folder, Path.GetRelativePath(staged, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target, true);
                }
            RecordProgramFiles(folder, Directory.EnumerateFiles(staged, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(staged, f)));
        }
        finally { try { Directory.Delete(staged, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    public void Register(string folder, long bytes)
    {
        var exe = Path.Combine(folder, "RustyLlama.exe");
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", ProductName); key.SetValue("DisplayVersion", AppVersion.Current.ToString()); key.SetValue("Publisher", Publisher);
        key.SetValue("InstallLocation", folder); key.SetValue("DisplayIcon", exe + ",0");
        key.SetValue("UninstallString", "\"" + exe + "\" --uninstall"); key.SetValue("QuietUninstallString", "\"" + exe + "\" --uninstall --quiet");
        key.SetValue("URLInfoAbout", "https://github.com/remicks/RustyLlama"); key.SetValue("NoModify", 1, RegistryValueKind.DWord); key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, bytes / 1024), RegistryValueKind.DWord);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
    }
    private static bool IsOwnedStartup(object? value, string folder)
    {
        if (value is not string command) return false;
        var exe = "\"" + Path.Combine(folder, "RustyLlama.exe") + "\"";
        return string.Equals(command, exe + " --tray", StringComparison.OrdinalIgnoreCase)
            || string.Equals(command, exe + " --launch-to-tray", StringComparison.OrdinalIgnoreCase)
            || string.Equals(command, exe, StringComparison.OrdinalIgnoreCase);
    }
    public bool StartsWithWindows(string folder)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return IsOwnedStartup(key?.GetValue("RustyLlama", null, RegistryValueOptions.DoNotExpandEnvironmentNames), folder);
    }
    /// <summary>True when the sign-in entry exists but starts another copy (another install, a portable copy or a development build), which this copy must leave alone.</summary>
    public bool StartupOwnedByAnotherCopy(string folder)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue("RustyLlama", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is { } value && !IsOwnedStartup(value, folder);
    }
    public void SetStartWithWindows(string folder, bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
        var current = key?.GetValue("RustyLlama", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        var ours = IsOwnedStartup(current, folder);
        if (enabled && current is null)
        {
            using var writable = Registry.CurrentUser.CreateSubKey(RunKey);
            if (writable.GetValue("RustyLlama", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not null)
                throw new InvalidOperationException("Another sign-in entry appeared; it was left unchanged.");
            writable.SetValue("RustyLlama", "\"" + Path.Combine(folder, "RustyLlama.exe") + "\" --tray");
        }
        else if (enabled && !ours) throw new InvalidOperationException("A different RustyLlama sign-in entry was left unchanged.");
        else if (!enabled && ours) key?.DeleteValue("RustyLlama", false);
    }
    private static bool IsDirectoryLink(string path) =>
        Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private bool OrdinarySuiteDirectory()
    {
        var group = Path.GetDirectoryName(StartMenuShortcut)!;
        return !Directory.Exists(group) || (File.GetAttributes(group) & FileAttributes.ReparsePoint) == 0;
    }
    public void CreateShortcuts(string folder, bool startMenu, bool desktop)
    {
        var exe = Path.Combine(folder, "RustyLlama.exe");
        var problems = new List<string>();
        if (!OrdinarySuiteDirectory()) problems.Add("The Start menu group is a redirected folder and was left unchanged.");
        else if (SetAppShortcut(StartMenuShortcut, folder, exe, startMenu))
            RemoveOwnedShortcut(LegacyStartMenuShortcut, exe);
        else problems.Add("An unrelated Start menu shortcut was left unchanged.");
        if (!SetAppShortcut(DesktopShortcut, folder, exe, desktop)) problems.Add("An unrelated desktop shortcut was left unchanged.");
        if (problems.Count > 0) throw new InvalidOperationException(string.Join(" ", problems));
    }
    private static bool SetAppShortcut(string path, string folder, string exe, bool enabled)
    {
        if (!enabled) { RemoveOwnedShortcut(path, exe); return true; }
        if (File.Exists(path)) return Shortcut.IsInstallerLink(path, exe);
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, ".rustyllama-" + Guid.NewGuid().ToString("N") + ".lnk");
        try
        {
            Shortcut.Create(temporary, exe, folder, "Run local AI models on this PC");
            if (!Shortcut.IsInstallerLink(temporary, exe)) throw new IOException("Could not verify the new RustyLlama shortcut.");
            File.Move(temporary, path); // Do not overwrite a link that appeared after the ownership check.
            return true;
        }
        finally { File.Delete(temporary); }
    }
    private static void RemoveOwnedShortcut(string path, string exe)
    {
        if (Shortcut.IsInstallerLink(path, exe)) File.Delete(path);
    }

    /// <summary>Removes the program files of the install in <paramref name="folder"/>, then its shortcuts and registry entries.
    /// Only files RustyLlama put there are removed: the ones in its program-file list, plus update backups. Anything else in the folder is kept.
    /// Program files in use (including the running EXE, which Windows lets us rename) are moved into <paramref name="trash"/>, which must be on the same drive.</summary>
    public void Uninstall(string folder, string trash)
    {
        folder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        if (!IsSafeTarget(folder) || !File.Exists(Path.Combine(folder, "RustyLlama.exe"))) throw new InvalidOperationException("This does not look like a RustyLlama install folder: " + folder);
        var root = folder + Path.DirectorySeparatorChar;
        var listed = ReadProgramFiles(folder);
        IEnumerable<string> ours = listed is not null
            ? listed.Select(r => Path.GetFullPath(Path.Combine(root, r))).Where(f => f.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            // Installs made before v0.3.1 have no list: keep user data, models and runtimes, remove the rest.
            : AppCopy.ProgramFiles(folder).Where(f => !IsModelFile(f));
        var files = ours.Append(Path.Combine(folder, "RustyLlama.exe")).Append(Path.Combine(folder, ManifestName))
            .Concat(new[] { UpdateInstaller.BackupFolderName, UpdateInstaller.TrashFolderName }.Select(d => Path.Combine(folder, d)).Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f.Equals(Path.Combine(folder, "RustyLlama.exe"), StringComparison.OrdinalIgnoreCase)).ToList();
        // Files first: if this fails, the Installed apps entry stays so the user can try again.
        foreach (var file in files.Where(File.Exists))
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var target = Path.Combine(trash, Path.GetRelativePath(folder, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(file, target, true);
            }
        }
        foreach (var dir in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length)) try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch (IOException) { }
        try { if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); } catch (IOException) { }
        var exe = Path.Combine(folder, "RustyLlama.exe");
        if (OrdinarySuiteDirectory()) RemoveOwnedShortcut(StartMenuShortcut, exe);
        RemoveOwnedShortcut(LegacyStartMenuShortcut, exe);
        RemoveOwnedShortcut(DesktopShortcut, exe);
        SetStartWithWindows(folder, false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
    }
    private static bool IsModelFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".gguf" or ".safetensors" or ".partial";
}

/// <summary>.lnk files through the Windows shell link COM object.</summary>
public static class Shortcut
{
    public static void Create(string path, string target, string workingFolder, string description)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(target); link.SetWorkingDirectory(workingFolder); link.SetDescription(description); link.SetIconLocation(target, 0);
            ((IPersistFile)link).Save(path, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }
    public static string? TargetOf(string path) => Read(path).Target;
    public static bool IsInstallerLink(string path, string exe)
    {
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
        var (target, arguments) = Read(path);
        return arguments is "" && string.Equals(target, exe, StringComparison.OrdinalIgnoreCase);
    }
    private static (string? Target, string? Arguments) Read(string path)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var buffer = new char[1024]; link.GetPath(buffer, buffer.Length, IntPtr.Zero, 4); // SLGP_RAWPATH; never resolve or launch the target.
            var text = new string(buffer).TrimEnd('\0');
            var args = new char[1024]; link.GetArguments(args, args.Length);
            return (text.Length > 0 ? text : null, new string(args).TrimEnd('\0'));
        }
        catch (COMException) { return (null, null); }
        finally { Marshal.FinalReleaseComObject(link); }
    }
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] file, int max, IntPtr data, int flags);
        void GetIDList(out IntPtr list); void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] name, int max); void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] dir, int max); void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] args, int max); void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short key); void SetHotkey(short key); void GetShowCmd(out int cmd); void SetShowCmd(int cmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] path, int max, out int index); void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved); void Resolve(IntPtr hwnd, int flags); void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
