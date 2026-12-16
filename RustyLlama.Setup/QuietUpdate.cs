using System.Diagnostics;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RustyLlama;

internal static class QuietUpdate
{
    private const string Mode = "--quiet-update-only";
    private const string DirectoryArg = "--expected-install-dir";
    private const string VersionArg = "--expected-installed-version";
    private const string Executable = "RustyLlama.exe";
    private const int Failure = 1603, Busy = 1618;

    internal static bool IsRequested(string[] args) => args.Any(a =>
        new[] { Mode, DirectoryArg, VersionArg }.Any(marker =>
            a.Equals(marker, StringComparison.OrdinalIgnoreCase) || a.StartsWith(marker + "=", StringComparison.OrdinalIgnoreCase)));

    private static Version? Stable(string? value) =>
        value is not null && Regex.IsMatch(value, @"\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z") &&
        Version.TryParse(value, out var v) ? v : null;

    private static Version? BinaryVersion(string file)
    {
        var info = FileVersionInfo.GetVersionInfo(file);
        Require(info.ProductName == Installation.ProductName);
        return Stable(info.ProductVersion?.Split('+')[0]);
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Quiet update validation failed.");
    }

    internal static Mutex NewSetupMutex(bool owned, out bool created) =>
        new(owned, @"Local\RustyLlama-Setup-" + WindowsIdentity.GetCurrent().User!.Value, out created);

    internal static int Run(string[] args)
    {
        string? work = null;
        try
        {
            Require(args.Length == 5 && args[0] == Mode && args[1] == DirectoryArg && args[3] == VersionArg);
            var expected = Stable(args[4]);
            Require(expected is not null && expected < AppVersion.Current);
            var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[2]));
            Require(Installation.IsSafeTarget(args[2]) && Installation.InsideUserProfile(target) &&
                string.Equals(target, Path.TrimEndingDirectorySeparator(args[2]), StringComparison.OrdinalIgnoreCase));
            for (var node = new DirectoryInfo(target); node is not null; node = node.Parent)
                Require(node.Exists && (node.Attributes & FileAttributes.ReparsePoint) == 0);
            using var setupLock = NewSetupMutex(true, out var setupCreated);
            if (!setupCreated) return Busy;
            using var appLock = new Mutex(true, @"Local\RustyLlama-" + WindowsIdentity.GetCurrent().User!.Value, out var appCreated);
            if (!appCreated || HasRunningCopy(target)) return Busy;

            var installation = new Installation();
            using var key = Registry.CurrentUser.OpenSubKey(installation.UninstallKey);
            var exe = Path.Combine(target, Executable);
            var uninstall = "\"" + exe + "\" --uninstall";
            var registeredVersion = key?.GetValue("DisplayVersion", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            var prior = Stable(registeredVersion);
            void CheckRegistration(RegistryKey? registration)
            {
                Require(registration is not null && registration.GetValue("DisplayName") as string == Installation.ProductName &&
                    registration.GetValue("Publisher") as string == Installation.Publisher &&
                    string.Equals(registration.GetValue("InstallLocation", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string, target, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(registration.GetValue("UninstallString") as string, uninstall, StringComparison.OrdinalIgnoreCase) &&
                    registration.GetValue("DisplayVersion") as string == registeredVersion && prior is not null && prior <= expected);
            }
            void CheckIdentity()
            {
                using var freshRegistration = Registry.CurrentUser.OpenSubKey(installation.UninstallKey);
                CheckRegistration(freshRegistration);
                Require(!PortableLayout.IsPortable(target) && File.Exists(exe) && BinaryVersion(exe) == expected);
            }

            var owned = ReadTree(target, CheckIdentity);
            work = Path.Combine(Path.GetTempPath(), "RustyLlama-quiet-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            using (var payload = typeof(SetupWindow).Assembly.GetManifestResourceStream("RustyLlama-app.zip"))
            using (var output = File.Open(Path.Combine(work, "app.zip"), FileMode.CreateNew))
                (payload ?? throw new InvalidOperationException("Missing Setup payload.")).CopyTo(output);
            var staged = UpdateInstaller.Extract(Path.Combine(work, "app.zip"), Path.Combine(work, "incoming"));
            Require(BinaryVersion(Path.Combine(staged, Executable)) == AppVersion.Current);
            var files = Directory.GetFiles(staged, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(staged, f)).ToArray();
            foreach (var file in files)
            {
                Require(!file.Equals(Installation.ManifestName, StringComparison.OrdinalIgnoreCase));
                var destination = Path.Combine(target, file);
                Require(!Directory.Exists(destination) && (!File.Exists(destination) || owned.Contains(file)));
            }
            Installation.RecordProgramFiles(staged, owned.Concat(files));
            var current = ReadTree(target, CheckIdentity);
            Require(current.SetEquals(owned));
            if (HasRunningCopy(target)) return Busy;
            UpdateInstaller.Apply(staged, target, expected!, AppVersion.Current, () =>
            {
                Require(BinaryVersion(exe) == AppVersion.Current);
                using var currentRegistration = Registry.CurrentUser.OpenSubKey(installation.UninstallKey, writable: true);
                CheckRegistration(currentRegistration);
                currentRegistration!.SetValue("DisplayVersion", AppVersion.Current.ToString(), RegistryValueKind.String);
            });
            return 0;
        }
        catch (Exception) { return Failure; }
        finally
        {
            if (work is not null)
                try { Directory.Delete(work, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }
    }

    private static bool HasRunningCopy(string target)
    {
        var prefix = target + Path.DirectorySeparatorChar;
        var running = false;
        foreach (var process in Process.GetProcessesByName("RustyLlama"))
            using (process)
            {
                try { running |= process.MainModule?.FileName is not { } path || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase); }
                catch (System.ComponentModel.Win32Exception) { running = true; }
                catch (InvalidOperationException) { /* The process exited. */ }
            }
        return running;
    }

    private static HashSet<string> ReadTree(string target, Action checkIdentity)
    {
        for (var node = new DirectoryInfo(target); node is not null; node = node.Parent)
            Require(node.Exists && (node.Attributes & FileAttributes.ReparsePoint) == 0);
        var pending = new Stack<string>();
        pending.Push(target);
        var count = 0;
        while (pending.TryPop(out var folder))
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                var attributes = File.GetAttributes(path);
                Require(++count <= 20000 && (attributes & FileAttributes.ReparsePoint) == 0);
                if ((attributes & FileAttributes.Directory) != 0) pending.Push(path);
            }
        checkIdentity();
        var manifest = new FileInfo(Path.Combine(target, Installation.ManifestName));
        Require(manifest.Exists && manifest.Length <= 1024 * 1024);
        var list = Installation.ReadProgramFiles(target) ?? throw new InvalidOperationException("Missing Setup file list.");
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in list)
        {
            Require(relative is not null && relative.IndexOfAny([':', '/']) < 0 && !Path.IsPathRooted(relative) &&
                relative.Split('\\').All(p => p.Length > 0 && p != "." && p != ".." && !p.EndsWith('.') && !p.EndsWith(' ')));
            Require(owned.Add(relative!));
        }
        Require(owned.Contains(Executable));
        return owned;
    }
}
