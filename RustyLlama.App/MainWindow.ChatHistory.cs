using Microsoft.Win32;
namespace RustyLlama;

/// <summary>Saved chats panel: rename, pin, export and delete the selected chat.</summary>
public partial class MainWindow
{
    private ConversationSummary? PickedChat => HistoryList.SelectedItem as ConversationSummary;
    private void UpdateHistoryButtons()
    {
        var picked = PickedChat;
        foreach (var b in new[] { RenameChatButton, PinChatButton, ExportChatButton, DeleteChatButton }) b.IsEnabled = picked is not null;
        PinChatText.Text = picked?.Pinned == true ? "Unpin" : "Pin";
    }
    private void RenameChatClick(object sender, RoutedEventArgs e)
    {
        if (PickedChat is not { } picked) return;
        var prompt = new TextPromptWindow(Window.GetWindow(HistoryList) ?? this, "Rename chat", "Name", picked.Title, "Rename");
        if (prompt.ShowDialog() != true) return;
        RenameChat(picked.Id, prompt.Value);
    }
    internal void RenameChat(string id, string title)
    {
        try
        {
            var saved = Conversations.Rename(id, title);
            // The open chat is saved again after each message: keep its copy in step so the new name sticks.
            if (saved is not null && conversation?.Id == id) conversation.Title = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ChatError.Text = "The chat could not be renamed: " + ex.Message; }
        RefreshHistoryList();
    }
    private void PinChatClick(object sender, RoutedEventArgs e) { if (PickedChat is { } picked) PinChat(picked.Id, !picked.Pinned); }
    internal void PinChat(string id, bool pinned)
    {
        try
        {
            if (Conversations.SetPinned(id, pinned) && conversation?.Id == id) conversation.Pinned = pinned;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ChatError.Text = "The chat could not be pinned: " + ex.Message; }
        RefreshHistoryList();
    }
    private void ExportChatClick(object sender, RoutedEventArgs e)
    {
        if (PickedChat is not { } picked || Conversations.Load(picked.Id) is not { } chat) return;
        var picker = new SaveFileDialog { Title = "Export chat", Filter = "Markdown|*.md|JSON|*.json", FileName = ChatExport.FileName(chat, "md"), AddExtension = true, OverwritePrompt = true };
        if (picker.ShowDialog(Window.GetWindow(HistoryList) ?? this) != true) return;
        try
        {
            var json = picker.FilterIndex == 2 || picker.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            File.WriteAllText(picker.FileName, json ? ChatExport.ToJson(chat) : ChatExport.ToMarkdown(chat));
            _ = ShowPageNoticeAsync("Chat exported to " + Path.GetFileName(picker.FileName) + ".", "Export chat");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Dialogs.Problem(Window.GetWindow(HistoryList) ?? this, "The chat could not be exported: " + ex.Message, "Export chat"); }
    }
}
