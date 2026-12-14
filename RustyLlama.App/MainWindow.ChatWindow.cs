namespace RustyLlama;

/// <summary>Moving the chat panel into its own window and back. The panel (and its WebView) is moved, not rebuilt, so a
/// reply in progress, the draft and the scroll position carry over.</summary>
public partial class MainWindow
{
    private ChatWindow? chatWindow;
    internal bool ChatDetached => chatWindow is not null;
    /// <summary>The window the chat is in is showing, so the chat page should be loaded.</summary>
    private bool ChatHostVisible => chatWindow?.IsVisible ?? IsVisible;
    /// <summary>The chat is on screen: in its own window, or on the main window's Chat page.</summary>
    private bool ChatOnScreen => chatWindow is not null ? chatWindow.IsVisible : IsVisible && currentPage == "Chat";

    private void DetachChatClick(object sender, RoutedEventArgs e) { if (ChatDetached) AttachChat(); else DetachChat(); }
    private void AttachChatClick(object sender, RoutedEventArgs e) => AttachChat();
    private void ShowChatWindowClick(object sender, RoutedEventArgs e) => ShowChatWindow();

    internal void DetachChat()
    {
        if (chatWindow is not null) { ShowChatWindow(); return; }
        // One docked panel at a time: the main window leaves Sidebar mode when the chat goes out on its own.
        if (SidebarActive) SetSidebar(false);
        var window = new ChatWindow(app, status => Dispatcher.BeginInvoke(() => SidebarStatus.Text = status));
        window.AttachRequested += AttachChat;
        window.StartButton.Click += (_, _) => StartButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        window.StopButton.Click += (_, _) => StopButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        window.IsVisibleChanged += (_, _) => { if (window.IsVisible && ChatAvailable) _ = EnsureChatAsync(); };
        chatWindow = window;
        PageHost.Children.Remove(ChatPage);
        ChatPage.Visibility = Visibility.Visible;
        window.Host.Children.Add(ChatPage);
        app.Settings.ChatDetached = true; app.Save();
        ApplyChatLayout(); UpdateState();
        window.Show(); window.Activate();
        if (ChatAvailable) _ = EnsureChatAsync();
    }
    internal void ShowChatWindow()
    {
        if (chatWindow is null) return;
        chatWindow.Show(); if (chatWindow.WindowState == WindowState.Minimized) chatWindow.WindowState = WindowState.Normal;
        chatWindow.Activate();
    }
    internal void AttachChat()
    {
        if (chatWindow is not { } window) return;
        chatWindow = null;
        window.Host.Children.Remove(ChatPage);
        PageHost.Children.Add(ChatPage);
        ChatPage.Visibility = currentPage == "Chat" ? Visibility.Visible : Visibility.Collapsed;
        window.Releasing = true; if (!window.IsClosing) window.Close();
        app.Settings.ChatDetached = false; app.Save();
        ApplyChatLayout();
        if (!IsVisible || currentPage != "Chat") { if (!IsVisible) Reveal(); _ = NavigateAsync("Chat"); }
        else if (ChatAvailable) _ = EnsureChatAsync();
    }
    /// <summary>On exit the chat window closes with the app instead of asking for the chat back.</summary>
    private void CloseChatWindow() { if (chatWindow is { IsClosing: false } window) { window.Releasing = true; window.Close(); } }
}
