using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
namespace RustyLlama;

internal sealed class PrivateSessionStorageException(Exception? inner = null) : IOException("Private local session storage is unavailable. Managed work requires a private Windows ACL.", inner);

public sealed class ModelProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New model";
    public string Runtime { get; set; } = "llama.cpp";
    public string Executable { get; set; } = "";
    public string Model { get; set; } = "";
    public string Acceleration { get; set; } = "Auto";
    public string Device { get; set; } = "";
    public int Context { get; set; } = 4096;
    public int Port { get; set; } = 8088;
    public bool ExcludeOverlays { get; set; } = true;
    // Advanced llama.cpp options (see LlamaOptions). Defaults add no arguments.
    /// <summary>"all" (every layer, the long-standing default), "auto" (llama.cpp fits layers to free VRAM) or a layer count.</summary>
    public string GpuLayers { get; set; } = "all";
    public string FlashAttention { get; set; } = "auto";
    public string KvCacheType { get; set; } = "f16";
    /// <summary>0 = llama.cpp's automatic choice.</summary>
    public int Threads { get; set; }
    /// <summary>Mixture-of-Experts models: keep the expert weights of this many layers in system RAM. 0 = none.</summary>
    public int CpuMoeLayers { get; set; }
    public string ExtraArguments { get; set; } = "";
    public override string ToString() => Name;
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 100) throw new ArgumentException("Enter a model name of 1–100 characters.");
        if (Runtime is not ("llama.cpp" or "llamafile")) throw new ArgumentException("Choose llama.cpp or llamafile.");
        if (!Path.IsPathFullyQualified(Executable) || !File.Exists(Executable) || !Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select an existing runtime .exe file.");
        if (!Path.IsPathFullyQualified(Model) || !File.Exists(Model) || !Model.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select an existing GGUF model file.");
        if (Acceleration is not ("Vulkan" or "Auto" or "CPU")) throw new ArgumentException("Choose Vulkan, Auto, or CPU.");
        if (Context < 512 || Context > 131072) throw new ArgumentException("Context must be between 512 and 131072.");
        if (Port < 1024 || Port > 65535) throw new ArgumentException("Port must be between 1024 and 65535.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(Device, @"^(Vulkan|CUDA|ROCm|HIP)\d+$") && Device != "")
            throw new ArgumentException("Device must be a name such as Vulkan0, or blank for automatic selection.");
        LlamaOptions.Validate(this);
    }
}

public sealed class Preferences
{
    // A staged page edit replaces selected scalar properties and copies the reply dictionary.
    // Shared collections stay read-only throughout the edit.
    public Preferences StageSettingsEdit()
    {
        var copy = (Preferences)MemberwiseClone();
        copy.Replies = Replies is null ? [] : new(Replies);
        return copy;
    }

    public List<ModelProfile> Profiles { get; set; } = [];
    public string SelectedId { get; set; } = "";
    public string ThemeMode { get; set; } = "Dark";
    public string AccentName { get; set; } = "Midnight Purple";
    public string CustomAccent { get; set; } = "#D58AFF";
    public string UiFont { get; set; } = "Barlow";
    public bool StartInTray { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool AutoStartModel { get; set; }
    public bool GamingMode { get; set; }
    public bool ManagedJobs { get; set; }
    public string TextRuntime { get; set; } = "";
    public ImageProfile Image { get; set; } = new();
    public bool ConfirmExit { get; set; } = true;
    public bool TrayNotifications { get; set; }
    public bool CheckUpdatesOnStart { get; set; } = true;
    /// <summary>Offer preview (GitHub pre-release) versions too. Off by default: previews are opt-in.</summary>
    public bool IncludePreviewReleases { get; set; }
    public bool ShowInTaskbar { get; set; } = true;
    public string ChatStyle { get; set; } = "bubbles";
    public bool ChatTimestamps { get; set; } = true;
    public bool ChatAvatars { get; set; } = true;
    public string ChatDensity { get; set; } = "comfortable";
    public bool SidebarEnabled { get; set; }
    /// <summary>Chat page: the options section (model, task, project, tools) is folded unless the user opens it.</summary>
    public bool ChatOptionsExpanded { get; set; }
    /// <summary>Navigation width the user dragged to, in device-independent pixels; 0 means "just wide enough for the labels".</summary>
    public double NavWidth { get; set; }
    /// <summary>The chat is in its own window (restored on the next start), its size, and whether it is docked to the screen edge.</summary>
    public bool ChatDetached { get; set; }
    public double ChatWindowWidth { get; set; } = 520;
    public double ChatWindowHeight { get; set; } = 760;
    public bool ChatWindowDocked { get; set; }
    public bool SidebarReserveSpace { get; set; }
    public string SidebarEdge { get; set; } = "Right";
    public string SidebarMonitor { get; set; } = "Current";
    public int SidebarWidth { get; set; } = 400;
    /// <summary>"Pending" (new user), "Later", "Skipped" or "Done". Existing installs default to Done so upgrades are not interrupted.</summary>
    public string SetupWizard { get; set; } = "Done";
    // Chat (v0.2.0): which model answers in chat ("local" or a cloud key such as "anthropic:claude-sonnet-5-5"), saved history,
    // and the framework switches for memory and web search.
    public string ChatModelKey { get; set; } = "local";
    public string TaskPreset { get; set; } = "balanced";
    /// <summary>Task presets the user wrote (Chat › Options › Task › Manage presets).</summary>
    public List<CustomPreset> CustomPresets { get; set; } = [];
    public bool SaveChatHistory { get; set; } = true;
    public bool MemoryEnabled { get; set; }
    public bool WebSearchEnabled { get; set; }
    public List<string> OpenAIModels { get; set; } = [];
    // v0.3.2: unload the managed model after this many quiet minutes (0 = never; it starts again on the next chat message),
    // and reply length / temperature per chat model ("profile:<id>", "server:<id>" or a cloud key).
    public int UnloadIdleMinutes { get; set; }
    public Dictionary<string, ReplySettings>? Replies { get; set; } = [];
    // Usage overlay
    public bool OverlayOnStart { get; set; }
    public string OverlayCorner { get; set; } = "Top right";
    public double? OverlayLeft { get; set; }
    public double? OverlayTop { get; set; }
    public int OverlayOpacity { get; set; } = 90;
    public int OverlayTextSize { get; set; } = 13;
    public bool OverlayLocked { get; set; }
    public bool OverlayClickThrough { get; set; }
    public string OverlayHotkey { get; set; } = "Ctrl+Alt+L";
    // Quick chat bar
    public bool ChatBarEnabled { get; set; } = true;
    public string ChatBarHotkey { get; set; } = "Ctrl+Alt+Space";
    public DateTime LastUpdateCheck { get; set; }
    public bool RememberWindowSize { get; set; } = true;
    public double WindowWidth { get; set; } = 1120;
    public double WindowHeight { get; set; } = 780;
    public string DownloadFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RustyLlama", "Models");
}

public sealed class ProfileStore
{
    /// <summary>Settings, profiles, images and logs. In portable mode this is &lt;app&gt;\Data and travels with the app.</summary>
    public string Folder { get; }
    /// <summary>This PC's own data: the connection file coding tools read, the WebView2 cache and update staging. Never on the USB stick.</summary>
    public string LocalFolder { get; }
    /// <summary>The portable app folder, or null for a normal per-user copy. Paths inside it are stored relative so a USB stick works under any drive letter.</summary>
    public string? PortableRoot { get; }
    public string SettingsPath => Path.Combine(Folder, "settings.json");
    public string StatusPath => Path.Combine(LocalFolder, "connection.json");
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public static string DefaultLocalFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RustyLlama");
    public ProfileStore(string? folder = null, string? portableRoot = null, string? localFolder = null)
    {
        PortableRoot = portableRoot is null ? null : Path.GetFullPath(portableRoot).TrimEnd('\\');
        LocalFolder = localFolder ?? folder ?? DefaultLocalFolder;
        Folder = folder ?? (PortableRoot is not null ? PortableLayout.DataFolder(PortableRoot) : LocalFolder);
        Protect(LocalFolder);
        // Portable data keeps normal permissions: locking it to this Windows account would block it on the next PC.
        if (Folder != LocalFolder) Directory.CreateDirectory(Folder);
    }
    private static void Protect(string folder)
    {
        Directory.CreateDirectory(folder);
        // Connection metadata includes a short-lived local API key. Restrict this directory to this user and SYSTEM.
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { WindowsIdentity.GetCurrent().User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        try { new DirectoryInfo(folder).SetAccessControl(security); }
        catch (Exception ex) when (ex is PlatformNotSupportedException or UnauthorizedAccessException or InvalidOperationException or IOException) { } // e.g. FAT/exFAT drives have no permissions
    }
    internal static bool PrivateAcl(FileSystemSecurity acl, bool requireProtected = true)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("Current Windows identity is unavailable.");
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        if (requireProtected && !acl.AreAccessRulesProtected) return false;
        var owner = acl.GetOwner(typeof(SecurityIdentifier));
        // An elevated Windows token may assign the built-in Administrators group as owner.
        // Administrators/SYSTEM can already take ownership or bypass DACLs; this does not grant
        // an additional access ACE. Never accept an unrelated ordinary account as owner.
        var administratorOwner = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        if (owner != user && owner != system && owner != administratorOwner) return false;
        bool userAllowed = false;
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow) return false;
            if (rule.IdentityReference != user && rule.IdentityReference != system) return false;
            if (rule.IdentityReference == user && (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl)
                userAllowed = true;
        }
        return userAllowed;
    }

    /// <summary>Require a local ordinary directory restricted to the current user and SYSTEM.
    /// For child directories, inherited user/SYSTEM-only rules are allowed.</summary>
    internal static string RequirePrivateFolder(string folder, bool requireProtected = true)
    {
        try
        {
            var full = ModelStorage.ValidateRoot(folder);
            if (!Directory.Exists(full) || !PrivateAcl(new DirectoryInfo(full).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner), requireProtected))
                throw new PrivateSessionStorageException();
            return full;
        }
        catch (PrivateSessionStorageException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or System.Security.SecurityException or ArgumentException or InvalidOperationException)
        { throw new PrivateSessionStorageException(ex); }
    }

    // Create-new and explicit protected ACL are applied by Windows before any content is written.
    // Verify the actual handle, not merely the pathname. An unproven path is never deleted.
    internal static FileStream CreatePrivateFile(string path, FileOptions options = FileOptions.None)
    {
        FileStream? file = null; bool exactOwned = false;
        try
        {
            if (!Path.IsPathFullyQualified(path)) throw new PrivateSessionStorageException();
            var full = Path.GetFullPath(path);
            var parent = RequirePrivateFolder(Path.GetDirectoryName(full)!, requireProtected: false);
            if (!string.Equals(Path.Combine(parent, Path.GetFileName(full)), full, StringComparison.OrdinalIgnoreCase))
                throw new PrivateSessionStorageException();
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User ?? throw new InvalidOperationException("Current Windows identity is unavailable.");
            var security = new FileSecurity();
            security.SetOwner(user);
            security.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { user, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
                security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
            file = new FileInfo(full).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, options, security);
            ManagedPngVerifier.CheckFinalHandle(file.SafeFileHandle, full);
            ManagedPngVerifier.CheckSingleLink(file.SafeFileHandle);
            exactOwned = true;
            if (!PrivateAcl(file.GetAccessControl())) throw new PrivateSessionStorageException();
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or System.Security.SecurityException or ArgumentException or InvalidOperationException)
        {
            file?.Dispose();
            if (exactOwned) try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw new PrivateSessionStorageException(ex);
        }
    }

    /// <summary>Creates a new ACL-protected native session key before writing plaintext. If the directory
    /// or file cannot be verified private, no model process is launched and no plaintext is written.</summary>
    internal string CreatePrivateSessionKey(string key)
    {
        string? path = null; bool created = false;
        try
        {
            var folder = RequirePrivateFolder(LocalFolder);
            path = Path.Combine(folder, "server-key-" + Guid.NewGuid().ToString("N") + ".txt");
            using (var file = CreatePrivateFile(path))
            {
                created = true;
                var buffer = System.Text.Encoding.UTF8.GetBytes(key);
                try { file.Write(buffer); file.Flush(true); }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(buffer); }
            }
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or System.Security.SecurityException or ArgumentException or InvalidOperationException)
        {
            if (created && path is not null) try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw new InvalidOperationException("The native model cannot start because its session key cannot be stored privately on this PC. No raw-key fallback is allowed.", ex);
        }
    }

    // Managed discovery contains identity and capability metadata. Atomic replacement uses a new
    // protected file, so a later inherited ACL change cannot expose an existing managed status.
    internal void WriteManagedStatus(string text)
    {
        var folder = RequirePrivateFolder(LocalFolder);
        var target = Path.Combine(folder, "connection.json");
        if (!string.Equals(Path.GetFullPath(StatusPath), target, StringComparison.OrdinalIgnoreCase))
            throw new PrivateSessionStorageException();
        void CheckTarget()
        {
            if (ModelStorage.AttributesIfPresent(target) is FileAttributes attrs &&
                (attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new PrivateSessionStorageException();
        }
        CheckTarget();
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var file = CreatePrivateFile(temporary))
            {
                created = true;
                var bytes = System.Text.Encoding.UTF8.GetBytes(text);
                file.Write(bytes); file.Flush(true);
            }
            RequirePrivateFolder(folder);
            CheckTarget();
            File.Move(temporary, target, true);
        }
        finally
        {
            if (created && File.Exists(temporary))
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Every path setting, so portable mode can store them relative to the app folder.</summary>
    private static void MapPaths(Preferences p, Func<string, string> map)
    {
        foreach (var profile in p.Profiles) { profile.Executable = map(profile.Executable); profile.Model = map(profile.Model); }
        p.TextRuntime = map(p.TextRuntime); p.DownloadFolder = map(p.DownloadFolder);
        p.Image.Executable = map(p.Image.Executable); p.Image.Model = map(p.Image.Model); p.Image.Encoder = map(p.Image.Encoder); p.Image.Vae = map(p.Image.Vae);
    }
    public Preferences Load()
    {
        if (File.Exists(SettingsPath))
        {
            try
            {
                var settings = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(SettingsPath), Json) ?? throw new InvalidDataException("Empty settings.");
                settings.Profiles ??= [];
                settings.Image ??= new();
                if (settings.Profiles.Count > 100 || settings.Profiles.Any(p => p is null || !Guid.TryParse(p.Id, out _)))
                    throw new InvalidDataException("Invalid model profiles.");
                if (settings.Profiles.Select(p => p.Id).Distinct().Count() != settings.Profiles.Count) throw new InvalidDataException("Duplicate profile identifiers.");
                if (PortableRoot is { } root) MapPaths(settings, path => PortableLayout.FromStored(path, root));
                return settings;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                File.Copy(SettingsPath, SettingsPath + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + ".invalid", true);
            }
        }
        // A fresh portable copy keeps its models next to the app instead of in this PC's Documents.
        if (PortableRoot is { } fresh) return new Preferences { DownloadFolder = PortableLayout.ModelsFolder(fresh), SetupWizard = "Pending" };
        return InitialSetup(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
    }
    /// <summary>First-run defaults: no profiles yet (the setup wizard and Add models create them), models saved under Documents\RustyLlama\Models.</summary>
    public static Preferences InitialSetup(string documents) =>
        new() { DownloadFolder = Path.Combine(documents, "RustyLlama", "Models"), SetupWizard = "Pending" };
    public void Save(Preferences settings)
    {
        WriteAtomic(SettingsPath, Serialize(settings, PortableRoot));
    }
    /// <summary>Settings JSON; with a portable root, paths inside it are written relative so the folder works under any drive letter.</summary>
    public static string Serialize(Preferences settings, string? portableRoot)
    {
        if (portableRoot is not { } root) return JsonSerializer.Serialize(settings, Json);
        // Store a copy with paths inside the portable folder written relative to it; the live settings keep full paths.
        var stored = JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(settings, Json), Json)!;
        MapPaths(stored, path => PortableLayout.ToStored(path, root));
        return JsonSerializer.Serialize(stored, Json);
    }
    public static void WriteAtomic(string path, string text) => WriteAtomic(path, temp => File.WriteAllText(temp, text));
    public static void WriteAtomic(string path, byte[] data) => WriteAtomic(path, temp => File.WriteAllBytes(temp, data));
    /// <summary>Writes a temporary file next to <paramref name="path"/> and swaps it in; the temporary file never outlives a failure.</summary>
    private static void WriteAtomic(string path, Action<string> write)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { write(temp); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
