using System.Net;
using System.Net.Sockets;
namespace RustyLlama;

public partial class MainWindow
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SendMessage(nint hwnd, int message, IntPtr wParam, IntPtr lParam);
    private async Task RunChatUiTestsAsync()
    {
        if (!app.IsUiTest) throw new InvalidOperationException("Isolated UI tests only.");
        var exe = Path.Combine(app.Store.Folder, "test-runtime", "RustyLlama.Tests.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("UI tests require the simulated test runtime in the isolated data directory.");
        var model = Path.Combine(app.Store.Folder, "fake.gguf"); File.WriteAllText(model, "test fixture");
        using var port = new TcpListener(IPAddress.Loopback, 0); port.Start();
        int number = ((IPEndPoint)port.LocalEndpoint).Port; port.Stop();
        async Task Wait(Func<Task<bool>> condition, string name)
        {
            var end = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < end) { if (await condition()) return; await Task.Delay(25); }
            throw new InvalidOperationException("UI test timed out: " + name + ". " + ChatError.Text);
        }
        async Task<bool> Js(string expression) => web?.CoreWebView2 is { } core && await core.ExecuteScriptAsync(expression) == "true";
        try
        {
            await app.Server.StartAsync(new() { Name = "Simulated UI test", Executable = exe, Model = model, Acceleration = "CPU", Port = number });
            await NavigateAsync("Chat"); await EnsureChatAsync();
            await Wait(() => Js("typeof submit==='function' && ready"), "embedded chat load");
            await web!.CoreWebView2.ExecuteScriptAsync("promptBox.value='x'.repeat(20000);promptBox.dispatchEvent(new Event('input'));send.click();");
            await Wait(() => Js("!busy && promptBox.value.length===20000 && document.getElementById('notice').textContent.includes('kept')"), "rejected draft preservation");
            if (history.Count != 0) throw new InvalidOperationException("Rejected input was added to chat history.");
            await web!.CoreWebView2.ExecuteScriptAsync("promptBox.value='background stream';promptBox.dispatchEvent(new Event('input'));send.click();");
            await Wait(() => Task.FromResult(chatBusy && partialResponse.Length > 0), "partial stream visible");
            await Wait(() => Js("!activity.hidden && activity.dataset.phase==='writing' && activity.querySelector('.activity-label').textContent==='Writing' && /\\d+s$/.test(activity.querySelector('.activity-time').textContent)"), "animated working status while streaming");
            var cancellation = generation!;
            HideToTray();
            if (cancellation.IsCancellationRequested) throw new InvalidOperationException("Hiding cancelled the request.");
            await Wait(() => Task.FromResult(!chatBusy && history.LastOrDefault()?.Content == "Simulated streamed response."), "hidden chat completion");
            Reveal(); await EnsureChatAsync();
            await Wait(() => Js("document.querySelector('.assistant .bubble')?.textContent==='Simulated streamed response.' && !busy"), "reopened stream restoration");
            await Wait(() => Js("activity.hidden"), "working status hidden after the reply");
            await ScriptAsync("restoreMessages", new[] { new { role = "assistant", content = "```html\n<img src=x onerror=alert(1)>\n```\n<script>alert(2)</script>" } });
            if (!await Js("document.querySelectorAll('#messages .bubble img,#messages script').length===0 && document.querySelectorAll('#messages .avatar img').length===1 && document.querySelector('code').textContent.includes('<img') && document.querySelector('.code-bar button').textContent==='Copy code'")) throw new InvalidOperationException("Code rendering is not inert or copy controls are missing.");
            await RestoreChatAsync();
            if (!await Js("document.querySelectorAll('.message').length===2 && document.querySelectorAll('.message .actions .action').length===5 && document.querySelector('.message.user time').textContent.length>0"))
                throw new InvalidOperationException("Messages are missing copy buttons or times.");
            foreach (var (key, _) in ChatStyles)
            {
                app.Settings.ChatStyle = key; await SendChatViewAsync();
                if (!await Js($"document.body.dataset.style==='{key}' && getComputedStyle(document.querySelector('.message.user .bubble')).display!=='none'")) throw new InvalidOperationException("Chat style did not apply: " + key);
            }
            if (!await Js("document.querySelector('.message.user .name').textContent==='<you>' && /^\\[.+\\]$/.test(document.querySelector('.message.user time').textContent)")) throw new InvalidOperationException("Compact style header failed.");
            app.Settings.ChatStyle = "bubbles"; app.Settings.ChatTimestamps = false; app.Settings.ChatAvatars = false; await SendChatViewAsync();
            if (!await Js("getComputedStyle(document.querySelector('time')).display==='none' && getComputedStyle(document.querySelector('.avatar')).display==='none' && document.querySelector('.message.assistant .name').textContent==='Simulated UI test'"))
                throw new InvalidOperationException("Chat time/avatar options or assistant name failed.");
            app.Settings.ChatTimestamps = true; app.Settings.ChatAvatars = true; await SendChatViewAsync();
            Clipboard.Clear();
            await web!.CoreWebView2.ExecuteScriptAsync("document.querySelector('.message.assistant .action').click()");
            await Wait(() => Task.FromResult(Clipboard.ContainsText() && Clipboard.GetText() == "Simulated streamed response."), "per-message copy");
            // v0.2.0 chat: model picker with cloud models once a key exists (a fake key; nothing is sent to any cloud API here).
            RefreshChatModels();
            if (ChatModelPicker.Items.Count != 4 || CloudSelected || ((ChatModelChoice)ChatModelPicker.Items[0]).Label != "ON THIS PC" || !((ChatModelChoice)ChatModelPicker.Items[0]).IsHeader) throw new InvalidOperationException("Without keys the picker should offer On this PC, the local model, a Cloud header and Connect a cloud model.");
            CloudKeys.Set(CloudProvider.Anthropic, "sk-ant-api03-UITESTUITESTUITESTUITEST");
            RefreshChatModels(); SelectChatModel("anthropic:claude-sonnet-5-5"); await ChatModelSwitchedAsync();
            if (!CloudSelected || CurrentBackend(out _) is not AnthropicChatBackend || !ChatPrivacyText.Text.Contains("Anthropic") || ChatModelPicker.Items.Count != 7 || ChatModelLabel != "Claude Sonnet 5.5" || ((ChatModelChoice)ChatModelPicker.Items[2]).Label != "☁ CLOUD · CLAUDE (sent to Anthropic)"
                || CloudChatBadge.Visibility != Visibility.Visible || !CloudChatText.Text.Contains("Claude Sonnet 5.5 · cloud") || !StatusText.Text.StartsWith("Local model: "))
                throw new InvalidOperationException($"Choosing a Claude model did not apply: {ChatPrivacyText.Text} | items {ChatModelPicker.Items.Count} | label {ChatModelLabel} | header {ChatModelPicker.Items[2]} | badge {CloudChatBadge.Visibility} {CloudChatText.Text} | status {StatusText.Text}");
            await Wait(() => Js("document.body.dataset.style.length>0 && ready"), "chat ready with a cloud model");
            await Wait(() => Js("promptBox.placeholder.includes('Claude Sonnet 5.5') && !document.body.textContent.includes('only to your local model')"), "chat page names the cloud destination");
            SaveUiSnapshot("chat-cloud.png");
            SelectChatModel("local"); await ChatModelSwitchedAsync(); CloudKeys.Remove(CloudProvider.Anthropic); RefreshChatModels();
            if (CloudSelected || !ChatPrivacyText.Text.Contains("Stays on this PC")) throw new InvalidOperationException("Switching back to the local model failed.");
            await Wait(() => Js("promptBox.placeholder.includes('local model')"), "chat page says local again");
            // Attachments: a text file goes to the local model; an image is refused with a pointer to cloud models.
            await AddAttachmentsAsync([new ChatAttachment("notes.md", "text/plain", System.Text.Encoding.UTF8.GetBytes("remember the milk"))]);
            await Wait(() => Js("!document.getElementById('attachments').hidden && document.querySelectorAll('#attachments .file').length===1"), "attachment chip");
            await AddAttachmentsAsync([new ChatAttachment("pic.png", "image/png", [0x89, 0x50])]);
            await Wait(() => Js("document.getElementById('notice').textContent.includes('text and code files only')"), "local model refuses images");
            pendingAttachments.RemoveAll(a => a.IsImage); await SendAttachmentsAsync();
            int beforeSend = history.Count;
            await web!.CoreWebView2.ExecuteScriptAsync("promptBox.value='summarise the file';promptBox.dispatchEvent(new Event('input'));send.click();");
            await Wait(() => Task.FromResult(!chatBusy && history.Count == beforeSend + 2), "send with attachment");
            if (Meta(history[^2]).Attachments.SingleOrDefault()?.Name != "notes.md" || pendingAttachments.Count != 0) throw new InvalidOperationException("The attachment was not sent with the message.");
            await Wait(() => Js("[...document.querySelectorAll('.message.user .file')].some(f=>f.textContent.includes('notes.md')) && document.getElementById('attachments').hidden"), "sent message shows its file");
            // Saved chats: saved automatically, a new chat starts empty, and the saved one reopens with its files.
            var saved = Conversations.List();
            if (saved.Count != 1 || saved[0].Messages != history.Count) throw new InvalidOperationException("The chat was not saved: " + saved.Count);
            int savedCount = history.Count; var savedId = saved[0].Id;
            await NewChatAsync();
            if (history.Count != 0) throw new InvalidOperationException("New chat did not start empty.");
            ShowHistory(true); await Task.Delay(50);
            if (HistoryList.Items.Count != 1) throw new InvalidOperationException("Saved chats list is empty.");
            await OpenConversationAsync(savedId);
            if (history.Count != savedCount || Meta(history.First(m => m.Content == "summarise the file")).Attachments.SingleOrDefault()?.Text != "remember the milk") throw new InvalidOperationException("Reopening the saved chat lost messages or files.");
            SaveUiSnapshot("chat-v020.png");
            ShowHistory(false);
            // Projects: a chat in a project gets its instructions and files; the chat remembers its project.
            await NavigateAsync("Projects");
            NewProjectClick(this, new RoutedEventArgs());
            ProjectNameBox.Text = "UI project"; ProjectInstructionsBox.Text = "Always answer like a pirate.";
            SaveProjectClick(this, new RoutedEventArgs());
            var uiProject = Projects.List().Single(p => p.Name == "UI project");
            Projects.AddFile(uiProject, new ChatAttachment("glossary.md", "text/plain", System.Text.Encoding.UTF8.GetBytes("Arr means yes.")));
            ShowProject(Projects.Get(uiProject.Id));
            if (ProjectFilesList.Items.Count != 1) throw new InvalidOperationException("Project file not listed.");
            SaveUiSnapshot("projects-page.png");
            ChatInProjectClick(this, new RoutedEventArgs()); await Task.Delay(100);
            var localBackend = new LocalChatBackend(app.Server);
            if (currentPage != "Chat" || (ChatProjectPicker.SelectedItem as ProjectChoice)?.Id != uiProject.Id || !BuildSystemPrompt(localBackend).Contains("pirate") || !BuildSystemPrompt(localBackend).Contains("Arr means yes"))
                throw new InvalidOperationException("New chat in a project did not apply its instructions and files.");
            int beforeProjectChat = history.Count;
            await web!.CoreWebView2.ExecuteScriptAsync("promptBox.value='ahoy';promptBox.dispatchEvent(new Event('input'));send.click();");
            await Wait(() => Task.FromResult(!chatBusy && history.Count == beforeProjectChat + 2), "project chat reply");
            if (Conversations.Load(conversation!.Id)?.ProjectId != uiProject.Id) throw new InvalidOperationException("The chat did not remember its project.");
            // Memory: off by default; once on, remembered facts reach the system prompt. Remember on a message pre-fills Memory.
            if (BuildSystemPrompt(localBackend).Contains("loves tea")) throw new InvalidOperationException("Memory leaked while off.");
            await web!.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('.message.user .action')].find(b=>b.textContent==='Remember').click()");
            await Wait(() => Task.FromResult(currentPage == "Memory" && NewMemoryBox.Text == "ahoy"), "Remember opens Memory with the message");
            NewMemoryBox.Text = "The user loves tea."; AddMemoryClick(this, new RoutedEventArgs());
            MemoryEnabledSwitch.IsChecked = true; MemoryEnabledClick(this, new RoutedEventArgs());
            if (MemoryList.Items.Count != 1 || !BuildSystemPrompt(localBackend).Contains("loves tea") || !app.Store.Load().MemoryEnabled) throw new InvalidOperationException("Memory did not reach the prompt.");
            SaveUiSnapshot("memory-page.png");
            MemoryEnabledSwitch.IsChecked = false; MemoryEnabledClick(this, new RoutedEventArgs());
            // Web search is a cloud feature: the toggle is off and disabled for the local model.
            await NavigateAsync("Chat"); RefreshWebSearchToggle();
            if (WebSearchToggle.IsEnabled || WebSearchToggle.IsChecked == true) throw new InvalidOperationException("Web search toggle should be unavailable for the local model.");
            CloudKeys.Set(CloudProvider.OpenAI, "sk-proj-UITESTUITESTUITESTUITEST"); RefreshChatModels(); SelectChatModel("openai:gpt-5.4-mini");
            if (!WebSearchToggle.IsEnabled) throw new InvalidOperationException("Web search toggle should be available for a cloud model.");
            SelectChatModel("local"); CloudKeys.Remove(CloudProvider.OpenAI); RefreshChatModels();
            activeProjectId = null; await NewChatAsync();
            // Quick chat bar: asks the running model, then hands the exchange to the main chat.
            app.OpenChatBar(); var bar = app.ChatBar!;
            if (!bar.IsVisible) throw new InvalidOperationException("Chat bar did not open.");
            bar.SetInputForTest("quick question"); await bar.AskAsync();
            if (bar.AnswerText != "Simulated streamed response." || bar.Busy) throw new InvalidOperationException("Chat bar did not get an answer: " + bar.AnswerText);
            int before = history.Count;
            if (!ImportConversation([new ChatMessage("user", "quick question"), new ChatMessage("assistant", bar.AnswerText)]) || history.Count != before + 2 || history[^2].Content != "quick question")
                throw new InvalidOperationException("Open in chat did not add the conversation.");
            SaveUiSnapshot("chat-bar.png", (FrameworkElement)bar.Content); bar.Hide();
            // Usage overlay: no focus, no Alt+Tab entry, click-through only when chosen, live model text.
            app.ToggleOverlay(); var overlay = app.Overlay!; await Task.Delay(100);
            if (!overlay.IsVisible || (overlay.ExtendedStyle & 0x08000080L) != 0x08000080L || (overlay.ExtendedStyle & 0x20L) != 0 || overlay.IsActive)
                throw new InvalidOperationException("Overlay window styles are wrong: " + overlay.ExtendedStyle.ToString("X"));
            app.Settings.OverlayClickThrough = true; overlay.Configure();
            if ((overlay.ExtendedStyle & 0x20L) == 0) throw new InvalidOperationException("Click-through was not applied.");
            app.Settings.OverlayClickThrough = false; overlay.Configure();
            var work = SystemParameters.WorkArea;
            if (Math.Abs(overlay.Left + overlay.ActualWidth - (work.Right - 16)) > 2 || Math.Abs(overlay.Top - (work.Top + 16)) > 2) throw new InvalidOperationException($"Overlay not in the top-right corner: {overlay.Left},{overlay.Top}");
            SaveUiSnapshot("overlay.png", (FrameworkElement)overlay.Content);
            app.ToggleOverlay(); if (overlay.IsVisible) throw new InvalidOperationException("Overlay did not hide.");
            // Global shortcuts: a registered shortcut runs its action when Windows reports it.
            using (var keys = new HotkeyManager())
            {
                bool fired = false;
                var problem = keys.Set(77, "Ctrl+Shift+F12", () => fired = true);
                if (problem is null) { SendMessage(keys.Handle, 0x0312, new IntPtr(77), IntPtr.Zero); if (!fired) throw new InvalidOperationException("Shortcut did not run its action."); }
                if (keys.Set(78, "Shift+A", () => { }) is null) throw new InvalidOperationException("An unsafe shortcut was accepted.");
            }
            await NavigateAsync("Performance");
            if (PerformanceRows.Items.Count != 4) throw new InvalidOperationException("Streaming performance records (three main chat replies and the quick chat bar) were not displayed: " + PerformanceRows.Items.Count);
            await ToggleGamingModeAsync(false);
            if (!app.Server.GamingMode || app.Server.IsReady || StartButton.IsEnabled || !app.Store.Load().GamingMode) throw new InvalidOperationException("Gaming mode UI/persistence failed.");
            await ToggleGamingModeAsync(false);
            if (app.Server.IsReady) throw new InvalidOperationException("Disabling Gaming mode started a model.");
            // While stopped, the chat's local entry names the model selected in the status card, not the last one that ran.
            RefreshChatModels();
            if (LocalModelName != Selected?.Name || ((ChatModelChoice)ChatModelPicker.Items[1]).Label != "🖥 " + Selected?.Name) throw new InvalidOperationException("The stopped local model entry does not follow the selected model: " + ((ChatModelChoice)ChatModelPicker.Items[1]).Label);
            if (CloudChatBadge.Visibility == Visibility.Visible || StatusText.Text.StartsWith("Local model")) throw new InvalidOperationException("The cloud badge showed for the local model.");
            // Default window size: the nav list fits without scrolling and the chat toolbar is one row with a one-line privacy note.
            await NavigateAsync("Chat"); WindowState = WindowState.Normal; Width = 1120; Height = 780; UpdateLayout(); await Task.Delay(100); UpdateLayout();
            if (NavScroll.ScrollableHeight > 0.5) throw new InvalidOperationException("The navigation list overflows at the default window size: " + NavScroll.ScrollableHeight);
            if (ChatToolbar.ActualHeight > 50 || ChatPrivacyText.ActualHeight > 24 || Math.Abs(HistoryToggle.ActualHeight - ChatModelPicker.ActualHeight) > 1)
                throw new InvalidOperationException($"Chat toolbar layout is off: row {ChatToolbar.ActualHeight}, note {ChatPrivacyText.ActualHeight}, button {HistoryToggle.ActualHeight} vs picker {ChatModelPicker.ActualHeight}");
            SaveUiSnapshot("chat-toolbar.png");
            await OpenAddModelsAsync(cloud: false);
            if (PageTitle.Text != "Add models" || CloudTabShown || LocalModelsPanel.Visibility != Visibility.Visible) throw new InvalidOperationException("Add models did not open on the local downloads tab.");
            SaveUiSnapshot("add-models-local.png");
            await NavigateAsync("Chat"); ChatModelPicker.SelectedItem = ChatModelPicker.Items.OfType<ChatModelChoice>().Single(c => c.Key == AddCloudKey); await Task.Delay(100);
            if (currentPage != "Downloads" || !CloudTabShown || CloudSelected || !CloudModelsAvailable.Text.StartsWith("None connected")) throw new InvalidOperationException("Connect a cloud model did not open the cloud tab.");
            SaveUiSnapshot("add-models-cloud.png");
            CloudModelsTabClick(this, new RoutedEventArgs()); LocalModelsTabClick(this, new RoutedEventArgs());
            CatalogFilter.SelectedIndex = 1;
            if (CatalogPicker.Items.Count < 4 || CatalogLicense.IsChecked == true) throw new InvalidOperationException("Image catalog filter or license acknowledgement failed.");
            await NavigateAsync("Images");
            ImageRuntimeBox.Text = ""; ImageBackendPicker.SelectedItem = "Vulkan";
            if (ImageRuntimeBanner.Visibility != Visibility.Visible || !((string)InstallImageRuntimeButton.Content).Contains("Vulkan")) throw new InvalidOperationException("Missing image runtime banner not shown.");
            ImageBackendPicker.SelectedItem = "CPU";
            if (!((string)InstallImageRuntimeButton.Content).Contains("CPU, 19 MB")) throw new InvalidOperationException("Install button does not follow the chosen compute: " + InstallImageRuntimeButton.Content);
            SaveUiSnapshot("images-runtime-banner.png", (FrameworkElement)ImagesPage.Content);
            ImageRuntimeBox.Text = exe; ImageModelBox.Text = model; ImageBackendPicker.SelectedItem = "CPU"; ImageFamilyPicker.SelectedItem = "SDXL";
            if (ImageRuntimeBanner.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Image runtime banner stayed visible with a runtime set.");
            ImagePromptBox.Text = "UI fixture image"; ImageStepsBox.Text = "1";
            await GenerateImageUiAsync();
            if (ImagePreview.Source is null || gallery.Count != 1 || !SaveImageButton.IsEnabled || app.Server.ImageBusy) throw new InvalidOperationException("Image preview/gallery or cleanup failed: " + ImageStatus.Text);
            await NavigateAsync("Updates");
            if (StageUpdateButton.IsEnabled || !UpdateStatus.Text.Contains(UpdateService.Current.ToString())) throw new InvalidOperationException("Update framework initial state failed.");
        }
        finally { await app.Server.StopAsync(); ReleaseChat(); }
    }
}
