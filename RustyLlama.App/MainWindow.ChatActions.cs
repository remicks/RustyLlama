using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
namespace RustyLlama;

/// <summary>Chat page actions beyond sending (drop and paste, edit, regenerate, continue), idle unload, reply settings, key tests and diagnostics.</summary>
public partial class MainWindow
{
    internal const string ContinuePrompt = "Continue exactly where your last reply stopped, without repeating what you already wrote.";
    /// <summary>The history index of the user message being edited; the next send replaces it and everything after it.</summary>
    private int? editIndex;

    /// <summary>Handles page messages that don't carry plain text. Returns false for anything else.</summary>
    private async Task<bool> HandleChatActionAsync(string? command, JsonElement root)
    {
        switch (command)
        {
            case "dropFile":
                if (root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String)
                    await AddDroppedFileAsync(name.GetString() ?? "", data.GetString() ?? "");
                return true;
            case "fork":
                if (root.TryGetProperty("index", out var branchAt) && branchAt.TryGetInt32(out var branchIndex)) await ForkChatAsync(branchIndex);
                return true;
            case "edit":
                if (root.TryGetProperty("index", out var at) && at.TryGetInt32(out var index)) await EditMessageAsync(index);
                return true;
            case "cancelEdit":
                if (editIndex is not null) { editIndex = null; await ScriptAsync("setEditing", -1); await ScriptAsync("showNotice", ""); }
                return true;
            case "regenerate":
                if (!chatBusy) { activeChatTask = SubmitChatAsync("", regenerate: true); await activeChatTask; }
                return true;
            case "continue":
                // Continue never replaces an edit in progress or sends the composer's pending files.
                if (!chatBusy && editIndex is null && history.Count > 0 && history[^1].Role == "assistant")
                {
                    var held = pendingAttachments.ToList(); pendingAttachments.Clear();
                    try { activeChatTask = SubmitChatAsync(ContinuePrompt); await activeChatTask; }
                    finally { if (pendingAttachments.Count == 0 && held.Count > 0) { pendingAttachments.AddRange(held); await SendAttachmentsAsync(); } }
                }
                return true;
        }
        return false;
    }

    // ---- Drag and drop, paste ----------------------------------------------------------------------
    /// <summary>A file dropped or pasted into the page arrives as base64. Same types, 20 MB limit and 10-file cap as the 📎 picker.</summary>
    private async Task AddDroppedFileAsync(string name, string base64)
    {
        var problems = new List<string>();
        if (pendingAttachments.Count >= 10) problems.Add("Up to 10 files can be attached to one message.");
        else if (base64.Length > (ChatAttachment.MaxBytes + 2) / 3 * 4) problems.Add(ChatAttachment.SafeName(name) + " is larger than 20 MB.");
        else
        {
            var bytes = new byte[base64.Length / 4 * 3 + 3];
            if (!Convert.TryFromBase64String(base64, bytes, out var written)) problems.Add(ChatAttachment.SafeName(name) + " couldn't be read.");
            else
            {
                try { pendingAttachments.Add(ChatAttachment.FromBytes(name, bytes[..written])); }
                catch (Exception ex) when (ex is IOException or NotSupportedException) { problems.Add(ex.Message); }
            }
        }
        await AddAttachmentsAsync([], problems);
    }

    // ---- Edit, regenerate ----------------------------------------------------------------------------
    private async Task EditMessageAsync(int index)
    {
        if (chatBusy || index < 0 || index >= history.Count || history[index].Role != "user") return;
        var message = history[index];
        editIndex = index; draftText = message.Content;
        pendingAttachments.Clear(); pendingAttachments.AddRange(Meta(message).Attachments.Take(10));
        await SendAttachmentsAsync(); await RestoreChatAsync();
        await ScriptAsync("setEditing", index);
        await ScriptAsync("showNotice", "Editing an earlier message. Sending replaces it and the replies after it. Press Esc to keep the chat as it was.");
    }
    /// <summary>Clears edit mode, e.g. when the chat changes underneath it.</summary>
    private void ResetEdit() { if (editIndex is null) return; editIndex = null; _ = ScriptAsync("setEditing", -1); }

    // ---- Unload when idle ----------------------------------------------------------------------------
    internal static readonly int[] IdleChoices = [0, 5, 10, 15, 30, 60];
    private DispatcherTimer? idleTimer;
    /// <summary>The profile unloaded for being idle; the next chat message starts it again.</summary>
    private string? idleUnloadedId;
    /// <summary>True while a message is starting the idle-unloaded model; the model isn't Ready yet, and that must not cancel the start.</summary>
    private bool wakingLocal;
    private void StartIdleWatch()
    {
        idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        idleTimer.Tick += async (_, _) => { if (!app.IsUiTest) await UnloadIfIdleAsync(DateTime.UtcNow); };
        idleTimer.Start();
    }
    internal static bool IdleExpired(int minutes, DateTime lastUsedUtc, DateTime nowUtc) => minutes > 0 && nowUtc - lastUsedUtc >= TimeSpan.FromMinutes(minutes);
    private async Task UnloadIfIdleAsync(DateTime nowUtc)
    {
        var server = app.Server;
        if (!server.IsReady || server.IsBusy || chatBusy || app.ChatBar?.Busy == true || localWorkflowOpen) return;
        int minutes = Math.Clamp(app.Settings.UnloadIdleMinutes, 0, 1440);
        if (!IdleExpired(minutes, server.LastUsedUtc, nowUtc) || server.ActiveProfile is not { } profile) return;
        server.Log($"Unloading {profile.Name} after {minutes} quiet minutes to free graphics memory. The next chat message starts it again.");
        try
        {
            if (server.ManagedJobs)
            {
                if (!await server.TryUnloadIdleAsync(profile.Id, minutes, nowUtc)) return;
            }
            else await server.StopAsync();
            idleUnloadedId = profile.Id; UpdateState();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { server.Log("Idle unload failed: " + ex.Message); }
    }
    /// <summary>True when the local model was unloaded for being idle and can start again for the next message.</summary>
    private bool CanWakeLocal => idleUnloadedId is { } id && !CloudSelected && !ExternalSelected && !app.Server.GamingMode && !app.Server.IsReady && !app.Server.IsBusy && !localWorkflowOpen
        && app.Settings.Profiles.Any(p => p.Id == id);
    /// <summary>Starts the idle-unloaded model again. Stop (the token) cancels the start and keeps the model asleep.</summary>
    private async Task<bool> WakeLocalModelAsync(CancellationToken token)
    {
        var profile = app.Settings.Profiles.FirstOrDefault(p => p.Id == idleUnloadedId);
        idleUnloadedId = null;
        if (profile is null) return false;
        await ScriptAsync("setActivity", new { phase = "reading", label = "Starting " + profile.Name, detail = "unloaded while idle", elapsed = "" });
        using var stop = token.Register(() => { if (app.Server.ManagedJobs) return; _ = Dispatcher.InvokeAsync(async () => {
            try { await app.Server.StopAsync(); } catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { app.Server.Log("Stopping the start failed: " + ex.Message); }
        }); });
        try
        {
            if (app.Server.ManagedJobs) await app.Server.WakeManagedIdleAsync(profile.Id, token);
            else await app.Server.StartAsync(profile);
            UpdateState(); return app.Server.IsReady && !token.IsCancellationRequested;
        }
        catch (Exception ex) when (token.IsCancellationRequested && ex is InvalidOperationException or OperationCanceledException)
        { idleUnloadedId = profile.Id; UpdateState(); await ScriptAsync("showNotice", "Stopped starting the local model. Your next message starts it again."); return false; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or OperationCanceledException or System.ComponentModel.Win32Exception or ArgumentException)
        { await ScriptAsync("showNotice", "The local model couldn't start again: " + ex.Message); return false; }
        finally { await ScriptAsync("setActivity", (object?)null!); }
    }
    private void LoadIdleSetting()
    {
        IdleUnloadPicker.ItemsSource = IdleChoices.Select(m => m == 0 ? "Never" : $"After {m} minutes").ToArray();
        IdleUnloadPicker.SelectedIndex = Math.Max(0, Array.IndexOf(IdleChoices, app.Settings.UnloadIdleMinutes));
    }

    // ---- Reply length and temperature per model -------------------------------------------------------
    private string ReplyKeyFor(string chatKey) => chatKey == "local" ? "profile:" + (app.Server.ActiveProfile?.Id ?? Selected?.Id ?? "") : chatKey;
    private ReplySettings CurrentReplySettings => (app.Settings.Replies ??= []).GetValueOrDefault(ReplyKeyFor(app.Settings.ChatModelKey)) ?? new();
    private static string TemperatureLabel(double? t) => t switch { null => "Default (0.3)", 0.0 => "0 · most focused", 0.3 => "0.3 · balanced", 0.7 => "0.7 · more varied", _ => "1.0 · most varied" };
    private void LoadReplySettings()
    {
        var choices = app.Settings.Profiles.Select(p => new ChatModelChoice("profile:" + p.Id, p.Name, Icon: PcIcon)).ToList();
        choices.AddRange(EngineProfiles.Select(p => new ChatModelChoice(p.Key, p.Label, Icon: PcIcon)));
        var saved = CloudKeys.Saved();
        if (saved.Anthropic) choices.AddRange(CloudCatalog.Claude.Select(m => new ChatModelChoice(m.Key, m.Label, Icon: CloudIcon)));
        if (saved.OpenAI) { var listed = OpenAIModelsFromSettings().ToList(); choices.AddRange((listed.Count > 0 ? listed : CloudCatalog.OpenAIKnown.ToList()).Select(m => new ChatModelChoice(m.Key, m.Label, Icon: CloudIcon))); }
        ReplyLengthPicker.ItemsSource = ReplyLimits.Lengths.Select(n => n == 0 ? "Automatic" : $"{n:N0} tokens").ToArray();
        ReplyTemperaturePicker.ItemsSource = ReplyLimits.Temperatures.Select(TemperatureLabel).ToArray();
        loadingReplies = true;
        try
        {
            ReplyModelPicker.ItemTemplate ??= (DataTemplate)FindResource("IconLabelTemplate");
            ReplyModelPicker.ItemsSource = choices;
            var current = ReplyKeyFor(app.Settings.ChatModelKey);
            ReplyModelPicker.SelectedItem = choices.FirstOrDefault(c => c.Key == current) ?? choices.FirstOrDefault();
        }
        finally { loadingReplies = false; }
        ShowReplySettings();
    }
    private void ReplyModelChanged(object sender, SelectionChangedEventArgs e)
    {
        // Edits for the model being left stay pending until Save settings (or are dropped by Discard).
        if (!loadingReplies && e.RemovedItems.Count > 0 && e.RemovedItems[0] is ChatModelChoice left && ReplyLengthPicker.SelectedIndex >= 0) pendingReplies[left.Key] = ReplyEdit();
        ShowReplySettings();
    }
    private ReplySettings ReplyEdit() => new()
    {
        MaxTokens = ReplyLimits.Lengths[Math.Max(0, ReplyLengthPicker.SelectedIndex)],
        Temperature = ReplyLimits.Temperatures[Math.Max(0, ReplyTemperaturePicker.SelectedIndex)],
    };
    private void ShowReplySettings()
    {
        var settings = ReplyModelPicker.SelectedItem is ChatModelChoice c ? pendingReplies.GetValueOrDefault(c.Key) ?? (app.Settings.Replies ??= []).GetValueOrDefault(c.Key) ?? new() : new();
        ReplyLengthPicker.SelectedIndex = Math.Max(0, Array.IndexOf(ReplyLimits.Lengths, settings.MaxTokens));
        ReplyTemperaturePicker.SelectedIndex = Math.Max(0, Array.IndexOf(ReplyLimits.Temperatures, settings.Temperature));
        bool cloud = ReplyModelPicker.SelectedItem is ChatModelChoice { Key: var key } && !key.StartsWith("profile:", StringComparison.Ordinal) && !key.StartsWith("server:", StringComparison.Ordinal);
        ReplyTemperaturePicker.IsEnabled = !cloud;
        ReplyStatus.Text = cloud ? "Cloud models use their provider's temperature." : "";
    }
    /// <summary>Copies the reply edits (pending ones and the model shown) into the settings, ready for Save settings.</summary>
    private void ApplyReplyEdits(Preferences target)
    {
        var replies = target.Replies ??= [];
        void Apply(string key, ReplySettings settings)
        {
            if (settings.MaxTokens == 0 && settings.Temperature is null) replies.Remove(key); else replies[key] = settings;
        }
        foreach (var (key, settings) in pendingReplies) Apply(key, settings);
        if (ReplyModelPicker.SelectedItem is ChatModelChoice shown) Apply(shown.Key, ReplyEdit());
        foreach (var stale in replies.Keys.Where(k => k.StartsWith("profile:", StringComparison.Ordinal) && target.Profiles.All(p => "profile:" + p.Id != k)).ToList()) replies.Remove(stale);
    }

    // ---- Cloud key test --------------------------------------------------------------------------------
    private async void TestAnthropicKeyClick(object sender, RoutedEventArgs e) => await TestKeyAsync(CloudProvider.Anthropic);
    private async void TestOpenAIKeyClick(object sender, RoutedEventArgs e) => await TestKeyAsync(CloudProvider.OpenAI);
    private async Task TestKeyAsync(CloudProvider provider)
    {
        var name = provider == CloudProvider.Anthropic ? "Claude" : "OpenAI";
        if (CloudKeys.Get(provider) is not { } key) { CloudStatus.Text = "Save " + (provider == CloudProvider.Anthropic ? "a Claude" : "an OpenAI") + " key first."; return; }
        CloudStatus.Text = "Testing the " + name + " key…";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            if (provider == CloudProvider.Anthropic) await AnthropicChatBackend.TestKeyAsync(key, timeout.Token);
            else await OpenAIChatBackend.ListModelsAsync(key, timeout.Token);
            CloudStatus.Text = "The " + name + " key works.";
        }
        catch (OperationCanceledException) { CloudStatus.Text = name + " didn't answer in time. Check your connection and try again."; }
        catch (Exception ex) when (ex is IOException or System.Net.Http.HttpRequestException) { CloudStatus.Text = name + " key test failed: " + ex.Message; }
    }

    // ---- Diagnostics -------------------------------------------------------------------------------------
    internal string BuildDiagnostics()
    {
        var server = app.Server; var profile = server.ActiveProfile ?? Selected;
        string? webView = null, errors = null;
        try { webView = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or FileNotFoundException) { webView = "not found"; }
        try
        {
            var path = Path.Combine(app.Store.Folder, "rustyllama-errors.log");
            if (File.Exists(path)) { var all = File.ReadAllText(path); errors = all.Length > 4000 ? all[^4000..] : all; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors = "(could not read: " + ex.GetType().Name + ")"; }
        var runtimeFolder = profile is { Executable.Length: > 0 } ? Path.GetFileName(Path.GetDirectoryName(profile.Executable)) : null;
        var facts = new List<(string, string?)>
        {
            ("RustyLlama", UpdateService.Current + (app.Store.PortableRoot is null ? " (installed for this user)" : " (portable)")),
            ("Windows", RuntimeInformation.OSDescription + " · " + RuntimeInformation.OSArchitecture),
            (".NET", Environment.Version.ToString()),
            ("WebView2", webView),
            ("GPUs", string.Join("; ", RuntimeCatalog.DetectGpus())),
            ("Model state", server.State + (server.GamingMode ? " · Gaming mode on" : "") + (idleUnloadedId is not null ? " · unloaded while idle" : "")),
            ("Model", profile is null ? null : $"{profile.Name} · {profile.Runtime} · {profile.Acceleration}{(profile.Device.Length > 0 ? " " + profile.Device : "")} · context {profile.Context:N0}"),
            ("Runtime", runtimeFolder is null ? null : runtimeFolder + "\\" + Path.GetFileName(profile!.Executable)),
            ("Compute", server.IsReady ? server.Compute : null),
            ("Speed", server.Tokens.Display),
            ("Chat model", (ExternalSelected ? "local server · " : CloudSelected ? "cloud · " : "managed · ") + ChatModelLabel),
            ("Unload when idle", app.Settings.UnloadIdleMinutes > 0 ? app.Settings.UnloadIdleMinutes + " minutes" : "never"),
        };
        return Diagnostics.Build(facts, Diagnostics.RecentProblems(server.LogText.Split('\n')), errors);
    }
}
