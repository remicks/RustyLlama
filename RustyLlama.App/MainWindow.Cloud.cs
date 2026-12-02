using System.Net.Http;
namespace RustyLlama;

public partial class MainWindow
{
    private sealed record ChatModelChoice(string Key, string Label) { public override string ToString() => Label; }
    private const string AddCloudKey = "add-cloud";
    private bool loadingChatModels;
    /// <summary>Local model first, then cloud models for providers with a saved key, then "Add a cloud model…".</summary>
    internal void RefreshChatModels()
    {
        loadingChatModels = true;
        try
        {
            var choices = new List<ChatModelChoice> { new("local", "🖥 Local · " + (app.Server.ActiveProfile?.Name ?? Selected?.Name ?? "no model yet")) };
            var keys = CloudKeys;
            if (keys.Has(CloudProvider.Anthropic)) choices.AddRange(CloudCatalog.Claude.Select(m => new ChatModelChoice(m.Key, m.ToString())));
            if (keys.Has(CloudProvider.OpenAI))
            {
                var listed = OpenAIModelsFromSettings().ToList();
                choices.AddRange((listed.Count > 0 ? listed : CloudCatalog.OpenAIKnown.ToList()).Select(m => new ChatModelChoice(m.Key, m.ToString())));
            }
            choices.Add(new(AddCloudKey, "＋ Add a cloud model…"));
            ChatModelPicker.ItemsSource = choices;
            ChatModelPicker.SelectedItem = choices.FirstOrDefault(c => c.Key.Equals(app.Settings.ChatModelKey, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
        }
        finally { loadingChatModels = false; }
        UpdateChatPrivacy(); RefreshWebSearchToggle();
    }
    private void UpdateChatPrivacy()
    {
        var cloud = SelectedCloudModel;
        ChatPrivacyText.Text = cloud is null ? "🔒 Stays on this PC" : "☁ Sent to " + (cloud.Provider == CloudProvider.Anthropic ? "Anthropic" : "OpenAI") + " with your API key";
        ChatPrivacyText.SetResourceReference(TextBlock.ForegroundProperty, cloud is null ? "MutedBrush" : "AccentTextBrush");
    }
    private async void ChatModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingChatModels || ChatModelPicker.SelectedItem is not ChatModelChoice choice) return;
        if (choice.Key == AddCloudKey) { RefreshChatModels(); await NavigateAsync("Settings"); CloudSection.BringIntoView(); return; }
        if (chatBusy) { RefreshChatModels(); return; }
        SelectChatModel(choice.Key);
        await ChatModelSwitchedAsync();
    }
    /// <summary>Makes <paramref name="key"/> the chat model (saved), without UI side effects beyond the picker.</summary>
    internal void SelectChatModel(string key)
    {
        app.Settings.ChatModelKey = key; app.Save();
        RefreshChatModels();
    }
    private async Task ChatModelSwitchedAsync()
    {
        UpdateModelPrompt(); await SendChatViewAsync(); await NotifyChatStateAsync();
        if (IsVisible && currentPage == "Chat" && ChatAvailable) await EnsureChatAsync();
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
    internal void RefreshHistoryList()
    {
        if (HistoryPane.Visibility != Visibility.Visible) return;
        loadingHistory = true;
        try
        {
            HistoryList.ItemsSource = Conversations.Search(HistorySearch.Text.Trim());
            HistoryList.SelectedItem = HistoryList.Items.OfType<ConversationSummary>().FirstOrDefault(c => c.Id == conversation?.Id);
        }
        finally { loadingHistory = false; }
    }
    private void HistorySearchChanged(object sender, TextChangedEventArgs e) => RefreshHistoryList();
    private async void HistorySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingHistory || HistoryList.SelectedItem is not ConversationSummary picked || picked.Id == conversation?.Id) return;
        if (chatBusy) { RefreshHistoryList(); return; }
        await OpenConversationAsync(picked.Id);
        await ChatModelSwitchedAsync();
    }
    private async void NewChatClick(object sender, RoutedEventArgs e) => await NewChatAsync();
    private async void DeleteChatClick(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is not ConversationSummary picked || chatBusy) return;
        if (MessageBox.Show(this, "Delete \"" + picked.Title + "\" and its attached files from this PC? This can't be undone.", "Delete chat", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        bool current = picked.Id == conversation?.Id;
        Conversations.Delete(picked.Id);
        if (current) { conversation = null; history.Clear(); partialResponse = ""; await RestoreChatAsync(); }
        RefreshHistoryList();
    }

    // ---- Settings > Cloud models -----------------------------------------------------------------
    internal void LoadCloudSettings()
    {
        var keys = CloudKeys;
        string State(CloudProvider p) => keys.Get(p) is { } k ? "Key saved (ends in …" + k[^4..] + ")" : "No key saved";
        AnthropicKeyStatus.Text = State(CloudProvider.Anthropic); OpenAIKeyStatus.Text = State(CloudProvider.OpenAI);
        SaveHistorySwitch.IsChecked = app.Settings.SaveChatHistory;
        RefreshChatModels(); RefreshChatProjects();
    }
    private void SaveAnthropicKeyClick(object sender, RoutedEventArgs e) => SaveKey(CloudProvider.Anthropic, AnthropicKeyBox);
    private async void SaveOpenAIKeyClick(object sender, RoutedEventArgs e) { if (SaveKey(CloudProvider.OpenAI, OpenAIKeyBox)) await RefreshOpenAIModelsAsync(); }
    private bool SaveKey(CloudProvider provider, PasswordBox box)
    {
        try { CloudKeys.Set(provider, box.Password); box.Clear(); LoadCloudSettings(); CloudStatus.Text = (provider == CloudProvider.Anthropic ? "Claude" : "OpenAI") + " key saved and encrypted for your Windows account."; return true; }
        catch (Exception ex) when (ex is ArgumentException or IOException or System.Security.Cryptography.CryptographicException) { CloudStatus.Text = ex.Message; return false; }
    }
    private async void RemoveAnthropicKeyClick(object sender, RoutedEventArgs e) => await RemoveKeyAsync(CloudProvider.Anthropic);
    private async void RemoveOpenAIKeyClick(object sender, RoutedEventArgs e) => await RemoveKeyAsync(CloudProvider.OpenAI);
    private async Task RemoveKeyAsync(CloudProvider provider)
    {
        CloudKeys.Remove(provider);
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
            CloudStatus.Text = models.Count + " OpenAI chat models available."; RefreshChatModels();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or HttpRequestException) { CloudStatus.Text = ex is OperationCanceledException ? "OpenAI didn't answer in time." : ex.Message; }
    }
    private void CopyAnthropicConsoleClick(object sender, RoutedEventArgs e) => CopyLink("https://console.anthropic.com/settings/keys");
    private void CopyOpenAIConsoleClick(object sender, RoutedEventArgs e) => CopyLink("https://platform.openai.com/api-keys");
    private void SaveHistoryClick(object sender, RoutedEventArgs e) { app.Settings.SaveChatHistory = SaveHistorySwitch.IsChecked == true; app.Save(); }
    private void DeleteAllChatsClick(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Delete all saved chats and their attached files from this PC? This can't be undone.", "Delete all chats", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var count = Conversations.DeleteAll(); conversation = null; RefreshHistoryList();
        CloudStatus.Text = count + " saved chats deleted.";
    }
}
