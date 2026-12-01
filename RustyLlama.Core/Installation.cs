using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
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
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "RustyLlama");
    public string UninstallKey { get; init; } = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\RustyLlama";
    public string RunKey { get; init; } = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public string StartMenuFolder { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
    public string DesktopFolder { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public string StartMenuShortcut => Path.Combine(StartMenuFolder, "RustyLlama.lnk");
    public string DesktopShortcut => Path.Combine(DesktopFolder, "RustyLlama.lnk");

    /// <summary>Folder of an existing per-user install, from its uninstall entry.</summary>
    public string? ExistingFolder()
    {
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
        return key?.GetValue("InstallLocation") is string folder && File.Exists(Path.Combine(folder, "RustyLlama.exe")) ? folder : null;
    }
    public static bool IsSafeTarget(string folder)
    {
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        var full = Path.GetFullPath(folder).TrimEnd('\\');
        // Never install into a drive root or a shared system folder that holds other things.
        string[] forbidden = [Path.GetPathRoot(full)!.TrimEnd('\\'), Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")];
        return !forbidden.Any(f => f.Length > 0 && string.Equals(f.TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Installs the portable ZIP into <paramref name="folder"/>. Over an existing install, files are swapped with a backup like an in-app update.</summary>
    public static void InstallFiles(string zipPath, string folder, string workFolder)
    {
        if (!IsSafeTarget(folder)) throw new InvalidOperationException("Choose a dedicated folder for RustyLlama, not " + folder + ".");
        UpdateService.InspectPackage(zipPath);
        var staged = UpdateInstaller.Extract(zipPath, Path.Combine(workFolder, "app-" + Guid.NewGuid().ToString("N")));
        try
        {
            Directory.CreateDirectory(folder);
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
    public void SetStartWithWindows(string folder, bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue("RustyLlama", "\"" + Path.Combine(folder, "RustyLlama.exe") + "\" --tray"); else key.DeleteValue("RustyLlama", false);
    }
    public void CreateShortcuts(string folder, bool startMenu, bool desktop)
    {
        var exe = Path.Combine(folder, "RustyLlama.exe");
        if (startMenu) Shortcut.Create(StartMenuShortcut, exe, folder, "Run local AI models on this PC"); else File.Delete(StartMenuShortcut);
        if (desktop) Shortcut.Create(DesktopShortcut, exe, folder, "Run local AI models on this PC"); else File.Delete(DesktopShortcut);
    }

    /// <summary>Removes shortcuts, registry entries and program files of the install in <paramref name="folder"/>.
    /// Program files (including the running EXE, which Windows lets us rename) are moved into <paramref name="trash"/> on the same drive.</summary>
    public void Uninstall(string folder, string trash)
    {
        folder = Path.GetFullPath(folder);
        if (!IsSafeTarget(folder) || !File.Exists(Path.Combine(folder, "RustyLlama.exe"))) throw new InvalidOperationException("This does not look like a RustyLlama install folder: " + folder);
        foreach (var link in new[] { StartMenuShortcut, DesktopShortcut })
            if (File.Exists(link) && Shortcut.TargetOf(link) is { } target && target.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) File.Delete(link);
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true))
            if (run?.GetValue("RustyLlama") is string command && command.Contains(folder, StringComparison.OrdinalIgnoreCase)) run.DeleteValue("RustyLlama", false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList())
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use (the running uninstaller itself): Windows allows renaming it out of the folder on the same drive.
                var target = Path.Combine(trash, Path.GetRelativePath(folder, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(file, target, true);
            }
        }
        foreach (var dir in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length)) try { Directory.Delete(dir); } catch (IOException) { }
        try { Directory.Delete(folder); } catch (IOException) { }
    }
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
    public static string? TargetOf(string path)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var buffer = new char[1024]; link.GetPath(buffer, buffer.Length, IntPtr.Zero, 0);
            var text = new string(buffer).TrimEnd('\0'); return text.Length > 0 ? text : null;
        }
        catch (COMException) { return null; }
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
