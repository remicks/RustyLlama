using System.Net.Http;
using System.Windows.Data;
namespace RustyLlama;

public partial class MainWindow
{
    /// <summary>An entry in a model list. <paramref name="Icon"/> is a Segoe Fluent Icons glyph: a PC for models on this PC, a cloud for cloud models.</summary>
    private sealed record ChatModelChoice(string Key, string Label, bool IsHeader = false, string Icon = "") { public override string ToString() => Label; }
    private const string PcIcon = "\uE7F4", CloudIcon = "\uE753";
    private const string AddCloudKey = "add-cloud";
    private bool loadingChatModels;
    /// <summary>The local model chat would use: the running one while it runs, otherwise the one selected in the status card.</summary>
    internal string? LocalModelName => (app.Server.State is "Ready" or "Starting" ? app.Server.ActiveProfile : null)?.Name ?? Selected?.Name;
    /// <summary>Grouped list: "On this PC" (the local model), then a cloud section per connected provider, then "Connect a cloud model…".</summary>
    internal void RefreshChatModels()
    {
        loadingChatModels = true;
        try
        {
            var choices = new List<ChatModelChoice> { new("", "ON THIS PC", true), new("local", LocalModelName ?? "No local model yet", Icon: PcIcon) };
            choices.AddRange(EngineProfiles.Select(p => new ChatModelChoice(p.Key, p.Label, Icon: PcIcon)));
            var saved = CloudKeys.Saved();
            if (saved.Anthropic)
            {
                choices.Add(new("", "CLOUD · CLAUDE (sent to Anthropic)", true));
                choices.AddRange(CloudCatalog.Claude.Select(m => new ChatModelChoice(m.Key, m.Label, Icon: CloudIcon)));
            }
            if (saved.OpenAI)
            {
                choices.Add(new("", "CLOUD · OPENAI (sent to OpenAI)", true));
                var listed = OpenAIModelsFromSettings().ToList();
                choices.AddRange((listed.Count > 0 ? listed : CloudCatalog.OpenAIKnown.ToList()).Select(m => new ChatModelChoice(m.Key, m.Label, Icon: CloudIcon)));
            }
            if (!saved.Anthropic && !saved.OpenAI) choices.Add(new("", "CLOUD", true));
            choices.Add(new(AddCloudKey, "＋ Connect a cloud model…"));
            ChatModelPicker.ItemContainerStyle ??= HeaderAwareItemStyle();
            ChatModelPicker.ItemTemplate ??= (DataTemplate)FindResource("IconLabelTemplate");
            ChatModelPicker.ItemsSource = choices;
            ChatModelPicker.SelectedItem = choices.FirstOrDefault(c => !c.IsHeader && c.Key.Equals(app.Settings.ChatModelKey, StringComparison.OrdinalIgnoreCase)) ?? choices[1];
        }
        finally { loadingChatModels = false; }
        UpdateChatPrivacy(); RefreshWebSearchToggle();
    }
    /// <summary>Section headers in the model list are greyed, small and can't be chosen.</summary>
    private Style HeaderAwareItemStyle()
    {
        var style = new Style(typeof(ComboBoxItem), TryFindResource(typeof(ComboBoxItem)) as Style);
        var header = new DataTrigger { Binding = new Binding(nameof(ChatModelChoice.IsHeader)), Value = true };
        header.Setters.Add(new Setter(IsEnabledProperty, false));
        header.Setters.Add(new Setter(FocusableProperty, false));
        header.Setters.Add(new Setter(FontSizeProperty, 11.0));
        header.Setters.Add(new Setter(FontWeightProperty, FontWeights.SemiBold));
        header.Setters.Add(new Setter(ForegroundProperty, new DynamicResourceExtension("MutedBrush")));
        header.Setters.Add(new Setter(PaddingProperty, new Thickness(9, 10, 9, 3)));
        style.Triggers.Add(header);
        return style;
    }
    private void UpdateChatPrivacy()
    {
        var cloud = SelectedCloudModel;
        ChatPrivacyText.Text = ExternalSelected ? "Local service · " + (SelectedExternalModel?.Endpoint ?? "connection unavailable") + ". Its privacy settings apply." : cloud is null ? "🔒 Stays on this PC · " + (LocalModelName ?? "no local model yet")
            : "Cloud model · sent to " + (cloud.Provider == CloudProvider.Anthropic ? "Anthropic" : "OpenAI") + " with your API key";
        ChatPrivacyText.SetResourceReference(TextBlock.ForegroundProperty, cloud is null ? "MutedBrush" : "AccentTextBrush");
        UpdateChatTargetBadge();
    }
    /// <summary>With a cloud model chosen, the status card says chat uses it and that Start/Stop are for the local model.</summary>
    private void UpdateChatTargetBadge()
    {
        var cloud = SelectedCloudModel;
        CloudChatBadge.Visibility = cloud is null && !ExternalSelected ? Visibility.Collapsed : Visibility.Visible;
        if (cloud is not null) CloudChatText.Text = "Chatting with " + cloud.Label + " · cloud (" + (cloud.Provider == CloudProvider.Anthropic ? "Anthropic" : "OpenAI") + "). Start, Restart and Stop below are for your local model.";
        if (ExternalSelected) CloudChatText.Text = "Chat uses " + ChatModelLabel + ". Start/Stop control only the managed model; external services remain under your control.";
        StatusText.Text = (cloud is null ? "" : "Local model: ") + app.Server.State + " · " + app.Server.Compute;
    }
    private async void ChatModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingChatModels || ChatModelPicker.SelectedItem is not ChatModelChoice choice) return;
        if (choice.IsHeader) { RefreshChatModels(); return; }
        if (choice.Key == AddCloudKey) { RefreshChatModels(); await OpenAddModelsAsync(cloud: true); return; }
        if (chatBusy || app.ChatBar?.Busy == true) { RefreshChatModels(); return; }
        SelectChatModel(choice.Key);
        await ChatModelSwitchedAsync();
    }
    // ---- Add models page: local downloads and cloud connections ----------------------------------
    internal async Task OpenAddModelsAsync(bool cloud)
    {
        ShowAddModelsTab(cloud);
        await NavigateAsync("Downloads");
    }
    private void ShowAddModelsTab(bool cloud)
    {
        LocalModelsPanel.Visibility = cloud ? Visibility.Collapsed : Visibility.Visible;
        CloudModelsPanel.Visibility = cloud ? Visibility.Visible : Visibility.Collapsed;
        LocalModelsTab.Style = (Style)FindResource(cloud ? typeof(Button) : "PrimaryButton");
        CloudModelsTab.Style = (Style)FindResource(cloud ? "PrimaryButton" : typeof(Button));
    }
    internal bool CloudTabShown => CloudModelsPanel.Visibility == Visibility.Visible;
    private void LocalModelsTabClick(object sender, RoutedEventArgs e) => ShowAddModelsTab(false);
    private void CloudModelsTabClick(object sender, RoutedEventArgs e) => ShowAddModelsTab(true);
    private async void ConnectCloudClick(object sender, RoutedEventArgs e) => await OpenAddModelsAsync(cloud: true);
    /// <summary>Makes <paramref name="key"/> the chat model (saved), without UI side effects beyond the picker.</summary>
    internal void SelectChatModel(string key)
    {
        app.Settings.ChatModelKey = key; app.Save();
        RefreshChatModels();
    }
    private async Task ChatModelSwitchedAsync()
    {
        ExternalTokens = new("Idle"); app.ExternalTokensChanged();
        UpdateModelPrompt(); await SendChatViewAsync(); await NotifyChatStateAsync();
        if (ChatOnScreen && ChatAvailable) await EnsureChatAsync();
        if (pendingAttachments.Count > 0) await AddAttachmentsAsync([]);
    }

    // ---- Saved chats panel -----------------------------------------------------------------------
    private bool loadingHistory;
    private void HistoryToggleClick(object sender, RoutedEventArgs e) => ShowHistory(HistoryPane.Visibility != Visibility.Visible);
    internal void ShowHistory(bool show)
    {
        HistoryPane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        HistoryColumn.Width = new GridLength(show ? 250 : 0);
        HistoryToggle.Tag = show ? "Selected" : null;
        if (show) RefreshHistoryList();
    }
    private int historyRefresh;
    internal void RefreshHistoryList() => _ = RefreshHistoryListAsync(0);
    /// <summary>Lists or searches saved chats off the UI thread. Typing waits for a short pause, and only the newest request updates the list.</summary>
    private async Task RefreshHistoryListAsync(int pauseMs)
    {
        if (HistoryPane.Visibility != Visibility.Visible) return;
        var request = ++historyRefresh;
        if (pauseMs > 0) await Task.Delay(pauseMs);
        if (request != historyRefresh) return;
        var store = Conversations; var query = HistorySearch.Text.Trim();
        IReadOnlyList<ConversationSummary> found;
        try { found = await Task.Run(() => store.Search(query)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { app.Server.Log("Saved chats could not be listed: " + ex.Message); return; }
        if (request != historyRefresh || HistoryPane.Visibility != Visibility.Visible) return;
        loadingHistory = true;
        try
        {
            HistoryList.ItemsSource = found;
            HistoryList.SelectedItem = found.FirstOrDefault(c => c.Id == conversation?.Id);
        }
        finally { loadingHistory = false; UpdateHistoryButtons(); }
    }
    private void HistorySearchChanged(object sender, TextChangedEventArgs e) => _ = RefreshHistoryListAsync(250);
    private async void HistorySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateHistoryButtons();
        if (loadingHistory || HistoryList.SelectedItem is not ConversationSummary picked || picked.Id == conversation?.Id) return;
        if (chatBusy) { RefreshHistoryList(); return; }
        await OpenConversationAsync(picked.Id);
        await ChatModelSwitchedAsync();
    }
    private async void NewChatClick(object sender, RoutedEventArgs e) => await NewChatAsync();
    private async void DeleteChatClick(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is not ConversationSummary picked || chatBusy) return;
        if (Dialogs.Show(this, "Delete \"" + picked.Title + "\" and its attached files from this PC? This can't be undone.", "Delete chat", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        bool current = picked.Id == conversation?.Id;
        ConversationStore.DeleteResult result;
        try { result = Conversations.Delete(picked.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await ShowPageNoticeAsync("Could not remove the saved chat. Close any program using its files and try again.", "Delete chat");
            return;
        }
        if (current) { ResetEdit(); conversation = null; history.Clear(); partialResponse = ""; await RestoreChatAsync(); }
        RefreshHistoryList();
        if (result.CleanupPending)
            await ShowPageNoticeAsync("The chat was removed from the list. Some files are still pending deletion. Close any program using them, then use Retry deleted-chat cleanup in Settings.", "Delete chat");
    }

    // ---- Settings > Cloud models -----------------------------------------------------------------
    internal void LoadCloudSettings()
    {
        var keys = CloudKeys;
        string State(CloudProvider p) => keys.Get(p) is { } k ? "Key saved (ends in …" + k[^4..] + ")" : "No key saved";
        AnthropicKeyStatus.Text = State(CloudProvider.Anthropic); OpenAIKeyStatus.Text = State(CloudProvider.OpenAI);
        var connected = new List<string>(); var saved = keys.Saved();
        if (saved.Anthropic) connected.AddRange(CloudCatalog.Claude.Select(m => m.Label));
        if (saved.OpenAI) { var listed = OpenAIModelsFromSettings().ToList(); connected.AddRange((listed.Count > 0 ? listed : CloudCatalog.OpenAIKnown.ToList()).Select(m => m.Label)); }
        var summary = connected.Count == 0 ? "None connected yet. Add a Claude or OpenAI API key to use cloud models in chat."
            : connected.Count + " connected: " + string.Join(", ", connected.Take(8)) + (connected.Count > 8 ? " and " + (connected.Count - 8) + " more" : "") + ".";
        CloudModelsAvailable.Text = connected.Count == 0 ? summary : "Available in chat — " + summary;
        YourCloudModelsText.Text = summary;
        RefreshChatModels(); RefreshChatProjects();
    }
    private void SaveAnthropicKeyClick(object sender, RoutedEventArgs e) => SaveKey(CloudProvider.Anthropic, AnthropicKeyBox);
    private async void SaveOpenAIKeyClick(object sender, RoutedEventArgs e) { if (SaveKey(CloudProvider.OpenAI, OpenAIKeyBox)) await RefreshOpenAIModelsAsync(); }
    private bool SaveKey(CloudProvider provider, PasswordBox box)
    {
        try { CloudKeys.Set(provider, box.Password); box.Clear(); LoadCloudSettings(); CloudStatus.Text = (provider == CloudProvider.Anthropic ? "Claude" : "OpenAI") + " key saved and encrypted for your Windows account."; return true; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { CloudStatus.Text = ex.Message; return false; }
    }
    private async void RemoveAnthropicKeyClick(object sender, RoutedEventArgs e) => await RemoveKeyAsync(CloudProvider.Anthropic);
    private async void RemoveOpenAIKeyClick(object sender, RoutedEventArgs e) => await RemoveKeyAsync(CloudProvider.OpenAI);
    private async Task RemoveKeyAsync(CloudProvider provider)
    {
        try { CloudKeys.Remove(provider); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CloudStatus.Text = "The saved keys can't be read right now, so nothing was changed. Try again. " + ex.Message; return; }
        if (SelectedCloudModel?.Provider == provider) { SelectChatModel("local"); await ChatModelSwitchedAsync(); }
        LoadCloudSettings(); CloudStatus.Text = "Key removed from this PC.";
    }
    private async void RefreshOpenAIModelsClick(object sender, RoutedEventArgs e) => await RefreshOpenAIModelsAsync();
    private async Task RefreshOpenAIModelsAsync()
    {
        if (CloudKeys.Get(CloudProvider.OpenAI) is not { } key) { CloudStatus.Text = "Save an OpenAI key first."; return; }
        CloudStatus.Text = "Asking OpenAI which models your key can use…";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var models = await OpenAIChatBackend.ListModelsAsync(key, timeout.Token);
            app.Settings.OpenAIModels = models.Select(m => m.Id).ToList(); app.Save();
            LoadCloudSettings(); CloudStatus.Text = models.Count + " OpenAI chat models available.";
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or HttpRequestException) { CloudStatus.Text = ex is OperationCanceledException ? "OpenAI didn't answer in time." : ex.Message; }
    }
    private void CopyAnthropicConsoleClick(object sender, RoutedEventArgs e) => CopyLink("https://console.anthropic.com/settings/keys");
    private void CopyOpenAIConsoleClick(object sender, RoutedEventArgs e) => CopyLink("https://platform.openai.com/api-keys");
    private async void RetryDeletedFilesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var report = await Task.Run(() => Conversations.RetryDeletedFiles());
            ChatsStatus.Text = report.CleanupPending + report.Failed == 0
                ? "No deleted chats have files pending cleanup."
                : $"{report.CleanupPending + report.Failed} deleted chats still have files pending cleanup. Close anything using them and retry.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { ChatsStatus.Text = "Pending chat cleanup could not be checked."; }
    }

    private async void DeleteAllChatsClick(object sender, RoutedEventArgs e)
    {
        if (chatBusy || app.ChatBar?.Busy == true) { ChatsStatus.Text = "Stop the reply that is running, then delete all chats."; return; }
        if (Dialogs.Show(this, "Delete all saved chats and their attached files from this PC? The open chat is cleared too. This can't be undone.", "Delete all chats", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (chatBusy) return;
        // Clear the open chat first, so nothing in memory can save a deleted chat back to disk.
        ResetEdit(); conversation = null; history.Clear(); partialResponse = ""; pendingAttachments.Clear();
        try
        {
            var report = Conversations.DeleteAll();
            ChatsStatus.Text = $"{report.Removed} saved chats removed from the list." +
                (report.CleanupPending > 0 ? $" {report.CleanupPending} still have files pending deletion." : "") +
                (report.Failed > 0 ? $" {report.Failed} could not be removed." : "") +
                (report.CleanupPending + report.Failed > 0 ? " Close any program using the files and retry." : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ChatsStatus.Text = "Saved chats couldn’t be enumerated for removal. Nothing was confirmed deleted."; }
        await SendAttachmentsAsync(); await RestoreChatAsync(); RefreshHistoryList();
    }
}
