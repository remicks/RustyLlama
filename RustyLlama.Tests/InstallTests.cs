using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using RustyLlama;
internal static class InstallTests
{
    public static void Run(string root, Action<bool, string> check)
    {
        // Registry and shortcut locations are redirected to throwaway places so the real Windows entries are never touched.
        var id = Guid.NewGuid().ToString("N");
        var install = new Installation
        {
            UninstallKey = @"Software\RustyLlama-Tests\" + id + @"\Uninstall", RunKey = @"Software\RustyLlama-Tests\" + id + @"\Run",
            StartMenuFolder = Path.Combine(root, "start"), DesktopFolder = Path.Combine(root, "desktop"),
        };
        try
        {
            var zip = Path.Combine(root, "app.zip");
            Directory.CreateDirectory(root);
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                foreach (var name in new[] { "RustyLlama.exe", "RustyLlama.dll", "Chat/chat.js" }) { using var w = new StreamWriter(archive.CreateEntry(name).Open()); w.Write("v1 " + name); }
            var fresh = Installation.DefaultFolderUnder(root);
            check(fresh == Path.Combine(root, "Degenerate Apps", "RustyLlama")
                && Installation.IsSafeTarget(fresh) && !Installation.IsSafeTarget(Path.GetDirectoryName(fresh)!),
                "A fresh install uses its own suite child; the suite itself is not a setup target");
            var folder = Path.Combine(root, "Programs", "RustyLlama"); // a preexisting location from an earlier installer
            check(!Installation.IsSafeTarget(@"C:\") && !Installation.IsSafeTarget(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)) && Installation.IsSafeTarget(folder) && !Installation.IsSafeTarget(@"\\server\share\x"),
                  "The installer refuses drive roots, shared system folders and network paths");
            Installation.InstallFiles(zip, folder, Path.Combine(root, "work"));
            var installedExe = Path.Combine(folder, "RustyLlama.exe");
            var unrelatedExe = Path.Combine(root, "other", "RustyLlama.exe");
            var peerShortcut = Path.Combine(install.StartMenuFolder, Installation.SuiteFolderName, "OtherApp.lnk");
            Shortcut.Create(peerShortcut, unrelatedExe, root, "Peer link");
            Shortcut.Create(install.LegacyStartMenuShortcut, installedExe, folder, "Legacy RustyLlama link");
            install.Register(folder, 1_000_000);
            install.CreateShortcuts(folder, true, true);
            check(!File.Exists(install.LegacyStartMenuShortcut) && File.Exists(peerShortcut)
                && CopyTarget.Installed(install).ProgramFolder == folder,
                "Setup verifies the new group link, retires the old owned link, and keeps this registered install in place");
            Shortcut.Create(install.LegacyStartMenuShortcut, unrelatedExe, root, "Unrelated same-name link");
            File.Delete(install.StartMenuShortcut);
            Shortcut.Create(install.StartMenuShortcut, unrelatedExe, root, "Unrelated grouped link");
            bool conflict = false;
            try { install.CreateShortcuts(folder, true, true); } catch (InvalidOperationException) { conflict = true; }
            check(conflict && Shortcut.TargetOf(install.StartMenuShortcut) == unrelatedExe
                && Shortcut.TargetOf(install.LegacyStartMenuShortcut) == unrelatedExe,
                "An unrelated grouped link is not overwritten and an unrelated flat link is never retired");
            File.Delete(install.StartMenuShortcut); install.CreateShortcuts(folder, true, true);
            install.SetStartWithWindows(folder, true);
            check(install.StartsWithWindows(folder) && !install.StartupOwnedByAnotherCopy(folder) && install.StartupOwnedByAnotherCopy(Path.Combine(root, "portable-copy")),
                "The new sign-in entry belongs to the installed executable, and other copies see it as another copy's");
            using (var run = Registry.CurrentUser.OpenSubKey(install.RunKey, true))
                run!.SetValue("RustyLlama", "\"" + unrelatedExe + "\" --tray");
            install.SetStartWithWindows(folder, false);
            bool foreignRefused = false;
            try { install.SetStartWithWindows(folder, true); } catch (InvalidOperationException) { foreignRefused = true; }
            using (var run = Registry.CurrentUser.OpenSubKey(install.RunKey))
                check(foreignRefused && !install.StartsWithWindows(folder) && install.StartupOwnedByAnotherCopy(folder) && run?.GetValue("RustyLlama") is string cmd && cmd.Contains(unrelatedExe, StringComparison.Ordinal),
                    "Setup neither overwrites nor unregisters an unrelated sign-in command");
            using (var run = Registry.CurrentUser.OpenSubKey(install.RunKey, true)) run!.DeleteValue("RustyLlama");
            install.SetStartWithWindows(folder, true);
            using (var key = Registry.CurrentUser.OpenSubKey(install.UninstallKey))
                check(File.ReadAllText(Path.Combine(folder, "Chat", "chat.js")) == "v1 Chat/chat.js" && key?.GetValue("UninstallString") is string u && u.Contains("--uninstall") && install.ExistingFolder() == folder,
                      "Installing copies the app and registers an uninstall entry");
            check(Shortcut.TargetOf(install.StartMenuShortcut) is { } t && t.Equals(Path.Combine(folder, "RustyLlama.exe"), StringComparison.OrdinalIgnoreCase) && File.Exists(install.DesktopShortcut),
                  "Start menu and desktop shortcuts point at the installed app");
            check(Installation.ReadProgramFiles(folder) is { } listed && listed.Contains("RustyLlama.exe") && listed.Contains(Path.Combine("Chat", "chat.js")),
                  "Setup records the program files it installs");
            var profileDrive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))!;
            check(Installation.InsideUserProfile(Installation.DefaultFolder) && !Installation.InsideUserProfile(Path.Combine(profileDrive, "RustyLlama")),
                  "Install folders outside the user profile are recognised");
            var restricted = Path.Combine(root, "restricted"); Directory.CreateDirectory(restricted);
            Installation.RestrictToCurrentUser(restricted);
            var acl = new DirectoryInfo(restricted).GetAccessControl();
            var allowed = new[] { WindowsIdentity.GetCurrent().User!.Value, "S-1-5-18", "S-1-5-32-544" };
            check(acl.AreAccessRulesProtected && acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().All(r => allowed.Contains(r.IdentityReference.Value)),
                  "A custom install folder is limited to this user, SYSTEM and Administrators");
            var crowded = Path.Combine(root, "crowded"); Directory.CreateDirectory(crowded); File.WriteAllText(Path.Combine(crowded, "family-photos.txt"), "mine");
            bool crowdedRefused = false; try { Installation.InstallFiles(zip, crowded, Path.Combine(root, "work")); } catch (InvalidOperationException) { crowdedRefused = true; }
            check(crowdedRefused && !File.Exists(Path.Combine(crowded, "RustyLlama.exe")) && !Installation.IsEmptyOrExistingInstall(crowded) && Installation.IsEmptyOrExistingInstall(folder),
                  "Setup refuses a folder that already holds unrelated files");
            File.WriteAllText(Path.Combine(folder, "my-notes.txt"), "keep");
            Directory.CreateDirectory(Path.Combine(folder, "Models")); File.WriteAllText(Path.Combine(folder, "Models", "mine.gguf"), "GGUF");
            var other = Path.Combine(install.DesktopFolder, "Other.lnk"); Shortcut.Create(other, Path.Combine(root, "elsewhere.exe"), root, "not ours");
            var outsideData = Path.Combine(root, "profile-data"); Directory.CreateDirectory(outsideData);
            var settingsFile = Path.Combine(outsideData, "settings.json"); File.WriteAllText(settingsFile, "prior profile bytes");
            var transactionFolder = Path.Combine(root, "quiet-rollback");
            var transactionStage = Path.Combine(root, "quiet-stage");
            Directory.CreateDirectory(transactionFolder);
            Directory.CreateDirectory(transactionStage);
            File.WriteAllText(Path.Combine(transactionFolder, "RustyLlama.exe"), "old binary");
            File.WriteAllText(Path.Combine(transactionFolder, "unrelated.txt"), "keep");
            Installation.RecordProgramFiles(transactionFolder, ["RustyLlama.exe"]);
            var manifestBefore = File.ReadAllBytes(Path.Combine(transactionFolder, Installation.ManifestName));
            File.WriteAllText(Path.Combine(transactionStage, "RustyLlama.exe"), "new binary");
            File.WriteAllText(Path.Combine(transactionStage, "new.dll"), "new file");
            Installation.RecordProgramFiles(transactionStage, ["RustyLlama.exe", "new.dll"]);
            bool postCheckRefused = false;
            try { UpdateInstaller.Apply(transactionStage, transactionFolder, new Version(1, 0, 2), new Version(1, 0, 3),
                () => throw new InvalidOperationException("Synthetic failure before registration")); }
            catch (InvalidOperationException) { postCheckRefused = true; }
            check(postCheckRefused && File.ReadAllText(Path.Combine(transactionFolder, "RustyLlama.exe")) == "old binary" &&
                !File.Exists(Path.Combine(transactionFolder, "new.dll")) &&
                File.ReadAllText(Path.Combine(transactionFolder, "unrelated.txt")) == "keep" &&
                File.ReadAllBytes(Path.Combine(transactionFolder, Installation.ManifestName)).SequenceEqual(manifestBefore),
                "Quiet transaction restores prior binary and manifest, removes new files, and preserves unowned data on failed verification");
            var upgradeZip = Path.Combine(root, "app-v2.zip");
            using (var archive = ZipFile.Open(upgradeZip, ZipArchiveMode.Create))
                foreach (var name in new[] { "RustyLlama.exe", "RustyLlama.dll", "Chat/chat.js" }) { using var w = new StreamWriter(archive.CreateEntry(name).Open()); w.Write("v2 " + name); }
            Installation.InstallFiles(upgradeZip, install.ExistingFolder()!, Path.Combine(root, "work"));
            check(install.ExistingFolder() == folder && install.StartsWithWindows(folder)
                  && File.ReadAllText(Path.Combine(folder, "Chat", "chat.js")) == "v2 Chat/chat.js"
                  && File.ReadAllText(Path.Combine(folder, "my-notes.txt")) == "keep"
                  && File.ReadAllText(Path.Combine(folder, "Models", "mine.gguf")) == "GGUF"
                  && File.ReadAllText(settingsFile) == "prior profile bytes",
                  "The installer upgrades the old path in place and preserves model, profile, startup and unrelated bytes");
            var portable = Path.Combine(root, "portable");
            Directory.CreateDirectory(portable); File.WriteAllText(Path.Combine(portable, "RustyLlama.exe"), "portable exe");
            File.WriteAllText(Path.Combine(portable, PortableLayout.MarkerName), "portable marker");
            bool portableRefused = false;
            try { Installation.InstallFiles(upgradeZip, portable, Path.Combine(root, "work")); } catch (InvalidOperationException) { portableRefused = true; }
            check(portableRefused && File.ReadAllText(Path.Combine(portable, "RustyLlama.exe")) == "portable exe"
                  && PortableLayout.IsPortable(portable), "Setup never overwrites a marked portable folder");
            using (var locked = new FileStream(Path.Combine(folder, "RustyLlama.exe"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                install.Uninstall(folder, Path.Combine(root, "trash"));
            using (var run = Registry.CurrentUser.OpenSubKey(install.RunKey))
                check(!File.Exists(Path.Combine(folder, "RustyLlama.exe")) && !File.Exists(Path.Combine(folder, "RustyLlama.dll")) && !Directory.Exists(Path.Combine(folder, "Chat")) &&
                      !File.Exists(Path.Combine(folder, Installation.ManifestName)) &&
                      File.ReadAllText(Path.Combine(folder, "my-notes.txt")) == "keep" && File.Exists(Path.Combine(folder, "Models", "mine.gguf")) &&
                      !File.Exists(install.StartMenuShortcut) && !File.Exists(install.DesktopShortcut) && File.Exists(other)
                      && File.Exists(peerShortcut) && File.Exists(install.LegacyStartMenuShortcut) &&
                      Registry.CurrentUser.OpenSubKey(install.UninstallKey) is null && run?.GetValue("RustyLlama") is null,
                      "Uninstalling removes the app (even while running), its shortcuts, sign-in entry and uninstall entry, and keeps the user's own files");
            check(string.Equals(Path.GetPathRoot(Installation.TrashFolderFor(folder)), Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase),
                  "Uninstall moves in-use files within the install folder's own drive");
            bool refused = false; try { install.Uninstall(Path.Combine(root, "desktop"), Path.Combine(root, "trash2")); } catch (InvalidOperationException) { refused = true; }
            check(refused, "Uninstall refuses a folder that is not a RustyLlama install");
            bool suiteRefused = false; try { Installation.InstallFiles(zip, Path.GetDirectoryName(fresh)!, Path.Combine(root, "work")); } catch (InvalidOperationException) { suiteRefused = true; }
            Installation.InstallFiles(zip, fresh, Path.Combine(root, "work"));
            install.Register(fresh, 1_000_000);
            install.CreateShortcuts(fresh, true, false);
            install.Uninstall(fresh, Path.Combine(root, "trash-fresh"));
            check(suiteRefused && Directory.Exists(Path.GetDirectoryName(fresh)) && !Directory.Exists(fresh) && File.Exists(peerShortcut),
                "The install/uninstall entry point handles a suite child without deleting the suite or peer shortcut");
            var data = Path.Combine(root, "data"); var exe = Path.Combine(root, "rt.exe"); File.WriteAllText(exe, "");
            new SetupHandoff(exe, "Vulkan", Path.Combine(root, "gone.exe"), "Vulkan").Write(data);
            var prefs = new Preferences { Profiles = [new ModelProfile { Executable = Path.Combine(root, "missing.exe") }] };
            var handoff = SetupHandoff.Take(data);
            check(handoff is { ImageRuntime: null } && handoff.ApplyTo(prefs) && prefs.TextRuntime == exe && prefs.Profiles[0].Executable == exe && SetupHandoff.Take(data) is null,
                  "Runtimes chosen in the installer are applied once, only where no working runtime is set");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\RustyLlama-Tests\" + id, false);
            bool empty; using (var parent = Registry.CurrentUser.OpenSubKey(@"Software\RustyLlama-Tests")) empty = parent is { SubKeyCount: 0, ValueCount: 0 };
            if (empty) Registry.CurrentUser.DeleteSubKey(@"Software\RustyLlama-Tests", false);
        }
    }
}
