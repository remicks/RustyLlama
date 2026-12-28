#if UI_TESTS
using System.Net;
using System.Net.Sockets;
namespace RustyLlama;

public partial class MainWindow
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SendMessage(nint hwnd, int message, IntPtr wParam, IntPtr lParam);
    private async Task TestPinnedGptOssCatalogAsync()
    {
        await OpenAddModelsAsync(cloud: false);
        if (PageTitle.Text != "Add models" || CloudTabShown || LocalModelsPanel.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Add models did not open on the local downloads tab.");
        CatalogFilter.SelectedIndex = 0;
        var pinned = CatalogPicker.Items.OfType<ModelOffer>().Single(ModelCatalog.IsPinnedGptOss20B);
        int profileCount = app.Settings.Profiles.Count;
        CatalogPicker.SelectedItem = pinned;
        if (!CatalogSummary.Text.Contains("MXFP4") || PublisherUrl.Text != pinned.Source.AbsoluteUri ||
            CatalogLicense.IsChecked == true || app.Settings.Profiles.Count != profileCount)
            throw new InvalidOperationException("Pinned model catalog visibility, license gate or draft isolation failed.");
        SaveUiSnapshot("add-models-gpt-oss.png");
        CatalogLicense.IsChecked = true;
        CatalogPicker.SelectedItem = CatalogPicker.Items.OfType<ModelOffer>().First(o => !ModelCatalog.IsPinnedGptOss20B(o));
        CatalogPicker.SelectedItem = pinned;
        if (CatalogLicense.IsChecked == true || app.Settings.Profiles.Count != profileCount)
            throw new InvalidOperationException("Changing model selection retained license approval or changed a profile.");
    }
    private async Task RunChatUiTestsAsync()
    {
        if (!app.IsUiTest) throw new InvalidOperationException("Isolated UI tests only.");
        var exe = Path.Combine(app.Store.Folder, "test-runtime", "RustyLlama.Tests.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("UI tests require the simulated test runtime in the isolated data directory.");
        var model = Path.Combine(app.Store.Folder, "fake.gguf"); File.WriteAllText(model, "test fixture");
        await RunProfileEditorTestAsync(exe, model);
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
            // Formatted replies are built from DOM nodes only: headings, emphasis, inline code, links as text, lists, tables, quotes; never raw HTML.
            await ScriptAsync("restoreMessages", new[] { new { role = "assistant", content = "# Title\n**bold** _it_ `code` [site](https://example.test)\n\n- one\n- two\n  - nested\n\n1. first\n\n| A | B |\n|---|---|\n| 1 | 2 |\n\n> quoted\n\n---\n**<img src=x onerror=alert(1)>** learn C#" } });
            if (!await Js("(()=>{const b=document.querySelector('.assistant .bubble');return b.querySelector('h3').textContent==='Title'&&b.querySelector('strong').textContent==='bold'&&b.querySelector('em').textContent==='it'&&b.querySelector('code.inline').textContent==='code'&&b.querySelector('.link').textContent==='site (https://example.test)'&&b.querySelectorAll('ul li').length===3&&b.querySelector('ol li').textContent==='first'&&b.querySelectorAll('td').length===2&&b.querySelector('blockquote').textContent==='quoted'&&!!b.querySelector('hr')&&!b.querySelector('a,img,script')&&b.textContent.includes('learn C#')})()"))
                throw new InvalidOperationException("A formatted reply did not render safely.");
            await SaveChatSnapshotAsync("chat-markdown.png");
            // With a model running the status card is one line and the options are folded, so the conversation gets the room.
            // Both open and fold again on demand; the options choice is remembered.
            {
                double oldWidth = Width, oldHeight = Height;
                Width = 1120; Height = 780; await Task.Delay(300); UpdateLayout();
                void Press(Button b) { b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); UpdateLayout(); }
                var folded = web?.ActualHeight ?? 0;
                if (PageHeader.IsVisible || !StatusCard.IsVisible || StatusDetails.IsVisible || OptionsBody.IsVisible || !OptionsHeader.IsVisible || !ChatPrivacyText.IsVisible || OptionsSummary.Text.Length == 0 || folded < 520)
                    throw new InvalidOperationException($"Chat did not start with its controls folded: chat {folded:0}px, summary '{OptionsSummary.Text}'.");
                await SaveChatSnapshotAsync("chat-folded.png"); SaveUiSnapshot("chat-folded-window.png");
                Press(StatusToggle); Press(OptionsToggle); await Task.Delay(150); UpdateLayout();
                var open = web?.ActualHeight ?? 0;
                if (!StatusDetails.IsVisible || !OptionsBody.IsVisible || !app.Store.Load().ChatOptionsExpanded || OptionsSummary.Text.Length != 0 || open > folded - 120)
                    throw new InvalidOperationException($"Opening the status and options failed: chat {folded:0} -> {open:0}px.");
                SaveUiSnapshot("chat-open-window.png");
                Press(StatusToggle); Press(OptionsToggle); await Task.Delay(150); UpdateLayout();
                if (StatusDetails.IsVisible || OptionsBody.IsVisible || app.Store.Load().ChatOptionsExpanded || Math.Abs((web?.ActualHeight ?? 0) - folded) > 1)
                    throw new InvalidOperationException("Folding the status and options again did not restore the chat height.");
                Width = oldWidth; Height = oldHeight; await Task.Delay(150);
            }
            // Pop out: the same chat (same WebView, same messages, same draft) moves into its own window, docks to the
            // screen edge and comes back.
            {
                await ScriptAsync("setDraft", "draft survives");
                var view = web; var messagesBefore = await web!.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('.message').length");
                DetachChat(); await Task.Delay(400);
                if (chatWindow is not { IsVisible: true } popped || ChatPage.Parent != popped.Host || !ReferenceEquals(web, view) || !ChatDetachedNotice.IsVisible || app.Store.Load().ChatDetached != true)
                    throw new InvalidOperationException("The chat did not move into its own window.");
                if (await web!.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('.message').length") != messagesBefore || !await Js("document.getElementById('prompt').value==='draft survives'"))
                    throw new InvalidOperationException("The chat lost its messages or draft when it moved.");
                if (popped.Status.Text != StatusText.Text || popped.StopButton.IsVisible != StopButton.IsEnabled || popped.StartButton.IsVisible != StartButton.IsEnabled) throw new InvalidOperationException("The chat window does not show the model status.");
                ToggleFromTray();
                if (IsVisible || !popped.IsVisible) throw new InvalidOperationException("A tray click affected the independently visible pop-out chat.");
                ToggleFromTray();
                if (!IsVisible || !popped.IsVisible) throw new InvalidOperationException("A tray click did not restore the main window with the pop-out chat still open.");
                SaveUiSnapshot("chat-popped-out.png", (FrameworkElement)popped.Content);
                popped.SetDocked(true); await Task.Delay(500);
                if (!popped.Topmost || popped.ActualWidth > app.Settings.SidebarWidth + 40 || !app.Store.Load().ChatWindowDocked) throw new InvalidOperationException($"The chat window did not dock: {popped.ActualWidth:0}px, topmost {popped.Topmost}.");
                popped.SetDocked(false); await Task.Delay(300);
                if (popped.Topmost || app.Store.Load().ChatWindowDocked) throw new InvalidOperationException("The chat window did not undock.");
                popped.Close(); await Task.Delay(400);
                if (chatWindow is not null || ChatPage.Parent != PageHost || !ReferenceEquals(web, view) || ChatDetachedNotice.IsVisible || app.Store.Load().ChatDetached || popped.IsVisible)
                    throw new InvalidOperationException("Closing the chat window did not bring the chat back.");
                if (!await Js("document.getElementById('prompt').value==='draft survives'")) throw new InvalidOperationException("The chat lost its draft coming back.");
                await ScriptAsync("setDraft", "");
            }
            // Your own presets: saved from the presets window, listed under Task, and picked with a /shortcut that is not sent.
            {
                var presetsWindow = new PresetsWindow(this, app); presetsWindow.Show();
                presetsWindow.FillForTest("Code", "x y", "Bad shortcut"); var refused = !presetsWindow.Save();
                presetsWindow.FillForTest("Release notes", "/notes", "Write short, plain release notes.");
                if (!refused || !presetsWindow.Save() || app.Store.Load().CustomPresets.SingleOrDefault() is not { Shortcut: "notes" }) throw new InvalidOperationException("The presets window did not validate and save a preset.");
                SaveUiSnapshot("presets-window.png", (FrameworkElement)presetsWindow.Content); presetsWindow.Close(); RefreshTaskPresets();
                var selectedBefore = app.Settings.TaskPreset;
                var preview = PrepareDraftPreview("/notes short update", []).Context;
                if (preview is null || preview.Prompt.Preset.Id != TaskPresets.CustomPrefix + app.Settings.CustomPresets[0].Id ||
                    !preview.Prompt.System.Contains("Write short, plain release notes.") || preview.Candidates[^1].Content != "short update" ||
                    app.Settings.TaskPreset != selectedBefore || PrepareDraftPreview("/notes", []) is not { Context: null, Notice: not null })
                    throw new InvalidOperationException("Context preview did not resolve the shortcut without changing the selected preset.");
                var sent = history.Count;
                await SubmitChatAsync("/notes");
                if (app.Settings.TaskPreset != TaskPresets.CustomPrefix + app.Settings.CustomPresets[0].Id || TaskPresetPicker.Items.Count != 4 || history.Count != sent || !OptionsSummary.Text.Contains("Release notes"))
                    throw new InvalidOperationException("Typing /notes did not switch to the custom preset (or it sent a message).");
                TaskPresetPicker.SelectedItem = TaskPresetPicker.Items[0];
                app.Settings.CustomPresets.Clear(); app.Save(); RefreshTaskPresets();
            }
            // Rename and pin the open chat: the new name and pin survive the next save of the conversation.
            {
                var keptConversation = conversation; var keptHistory = history.ToList();
                var pinTest = new Conversation { Title = "Pin me" }; pinTest.Messages.Add(new StoredMessage { Role = "user", Content = "hello" }); Conversations.Save(pinTest);
                await OpenConversationAsync(pinTest.Id);
                RenameChat(pinTest.Id, "Renamed chat"); PinChat(pinTest.Id, true); SaveConversation();
                if (Conversations.Load(pinTest.Id) is not { Title: "Renamed chat", Pinned: true } || Conversations.List()[0].Id != pinTest.Id) throw new InvalidOperationException("Rename or pin was lost when the chat was pinTest again.");
                await NewChatAsync(); Conversations.Delete(pinTest.Id); // New chat saves the open one first
                conversation = keptConversation; history.AddRange(keptHistory);
            }
            await RestoreChatAsync();
            if (!await Js("document.querySelectorAll('.message').length===2 && [...document.querySelectorAll('.message.user .actions .action')].map(x=>x.textContent).join('|')==='Copy|Fork|Edit|Remember' && [...document.querySelectorAll('.message.assistant .actions .action')].map(x=>x.textContent).join('|')==='Copy|Fork|Regenerate|Remember|Use as image prompt' && document.querySelector('.message.user time').textContent.length>0"))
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
            if (Environment.GetEnvironmentVariable("RUSTYLLAMA_UI_SKIP_CLIPBOARD") != "1")
            {
                Clipboard.Clear();
                await web!.CoreWebView2.ExecuteScriptAsync("document.querySelector('.message.assistant .action').click()");
                await Wait(() => Task.FromResult(Clipboard.ContainsText() && Clipboard.GetText() == "Simulated streamed response."), "per-message copy");
            }
            else File.WriteAllText(Path.Combine(app.Store.Folder, "ui-limitations.txt"), "OS clipboard copy verification explicitly skipped in this restricted test environment. Synthetic drop/paste events are still tested.");
            // Regenerate answers the last message again in place of its reply.
            int perf = app.Server.Performance.Entries.Count;
            await web!.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('.message.assistant .action')].find(b=>b.textContent==='Regenerate').click()");
            await Wait(() => Task.FromResult(!chatBusy && app.Server.Performance.Entries.Count == perf + 1 && history.Count == 2 && history[1].Content == "Simulated streamed response."), "regenerate");
            // Edit: the message goes back to the composer; Esc keeps the chat; sending replaces it and the replies after it.
            await web!.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('.message.user .action')].find(b=>b.textContent==='Edit').click()");
            await Wait(() => Js("document.body.classList.contains('editing-mode') && promptBox.value==='background stream' && document.querySelector('.message.user').classList.contains('editing')"), "edit mode");
            await SaveChatSnapshotAsync("chat-edit.png");
            await web!.CoreWebView2.ExecuteScriptAsync("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape'}))");
            await Wait(() => Js("!document.body.classList.contains('editing-mode') && !document.querySelector('.message.editing')"), "Esc leaves edit mode");
            if (editIndex is not null || history.Count != 2) throw new InvalidOperationException("Leaving edit mode changed the chat.");
            await web!.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('.message.user .action')].find(b=>b.textContent==='Edit').click()");
            await Wait(() => Task.FromResult(editIndex == 0), "edit again");
            perf = app.Server.Performance.Entries.Count;
            await web!.CoreWebView2.ExecuteScriptAsync("promptBox.value='edited question';promptBox.dispatchEvent(new Event('input'));send.click();");
            await Wait(() => Task.FromResult(!chatBusy && app.Server.Performance.Entries.Count == perf + 1 && history.Count == 2 && history[0].Content == "edited question" && editIndex is null), "edit and resend");
            // Continue appears on a reply cut at its length limit and asks the model to carry on.
            Meta(history[^1]).Truncated = true; await RestoreChatAsync();
            perf = app.Server.Performance.Entries.Count;
            await web!.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('.message.assistant .action')].find(b=>b.textContent==='Continue').click()");
            await Wait(() => Task.FromResult(!chatBusy && app.Server.Performance.Entries.Count == perf + 1 && history.Count == 4 && history[2].Content == ContinuePrompt), "continue a cut-off reply");
            // Drop a file and paste a screenshot: same rules as the 📎 picker; a pasted image gets a dated name.
            await web!.CoreWebView2.ExecuteScriptAsync("(()=>{const drop=new DataTransfer();drop.items.add(new File(['dropped text'],'dropped.md',{type:'text/markdown'}));document.dispatchEvent(new DragEvent('drop',{dataTransfer:drop,bubbles:true,cancelable:true}));" +
                "const paste=new DataTransfer();paste.items.add(new File([new Uint8Array([137,80,78,71])],'image.png',{type:'image/png'}));promptBox.dispatchEvent(new ClipboardEvent('paste',{clipboardData:paste,bubbles:true,cancelable:true}));})()");
            await Wait(() => Task.FromResult(pendingAttachments.Any(a => a.Name == "dropped.md" && a.Text == "dropped text") && pendingAttachments.Any(a => a.IsImage && a.Name.StartsWith("Screenshot ", StringComparison.Ordinal))), "drop and paste files");
            await Wait(() => Js("document.querySelectorAll('#attachments .file').length===2"), "dropped file chips");
            pendingAttachments.Clear(); await SendAttachmentsAsync(); await ScriptAsync("showNotice", "");
            // Unload when idle: the model stops after the quiet time, the chat stays usable, and the next message starts it again.
            if (IdleExpired(0, DateTime.UtcNow.AddHours(-5), DateTime.UtcNow) || !IdleExpired(5, DateTime.UtcNow.AddMinutes(-6), DateTime.UtcNow) || IdleExpired(5, DateTime.UtcNow.AddMinutes(-4), DateTime.UtcNow))
                throw new InvalidOperationException("Idle timing is wrong.");
            var running = app.Server.ActiveProfile!; app.Settings.Profiles.Add(running); app.Settings.UnloadIdleMinutes = 5;
            await UnloadIfIdleAsync(DateTime.UtcNow.AddMinutes(1));
            if (!app.Server.IsReady) throw new InvalidOperationException("The model was unloaded before its quiet time.");
            await UnloadIfIdleAsync(DateTime.UtcNow.AddMinutes(6));
            if (app.Server.IsReady || !ChatAvailable || !DetailText.Text.StartsWith("Unloaded while idle", StringComparison.Ordinal)) throw new InvalidOperationException("Idle unload failed: " + DetailText.Text);
            await Wait(() => Js("ready && !busy"), "chat stays ready after an idle unload");
            perf = app.Server.Performance.Entries.Count;
            await web!.CoreWebView2.ExecuteScriptAsync("promptBox.value='wake up';promptBox.dispatchEvent(new Event('input'));send.click();");
            await Wait(() => Task.FromResult(!chatBusy && app.Server.IsReady && app.Server.Performance.Entries.Count == perf + 1 && history[^2].Content == "wake up" && history[^1].Content == "Simulated streamed response."), "the next message starts an idle-unloaded model");
            // Reply settings per model: saved for the chosen model and used by the chat.
            await NavigateAsync("Settings");
            if ((ReplyModelPicker.SelectedItem as ChatModelChoice)?.Key != "profile:" + running.Id || ReplyLengthPicker.SelectedIndex != 0 || !ReplyTemperaturePicker.IsEnabled)
                throw new InvalidOperationException("Reply settings did not open on the chat model.");
            ReplyLengthPicker.SelectedIndex = 1; ReplyTemperaturePicker.SelectedIndex = 3;
            if (!await SaveSettingsAsync()) throw new InvalidOperationException("Saving reply settings failed: " + SettingsSaveStatus.Text);
            ReplyStatus.BringIntoView(); UpdateLayout(); await Task.Delay(50); SaveUiSnapshot("settings-replies.png");
            if (CurrentReplySettings is not { MaxTokens: 512, Temperature: 0.7 } || app.Store.Load().Replies?.GetValueOrDefault("profile:" + running.Id)?.MaxTokens != 512)
                throw new InvalidOperationException("Reply settings were not saved.");
            ReplyLengthPicker.SelectedIndex = 0; ReplyTemperaturePicker.SelectedIndex = 0; await SaveSettingsAsync();
            if (app.Settings.Replies is not { Count: 0 }) throw new InvalidOperationException("Resetting reply settings left an entry.");
            app.Settings.Profiles.Remove(running); app.Settings.UnloadIdleMinutes = 0;
            // Diagnostics: useful facts, nothing personal.
            var diagnostics = BuildDiagnostics();
            if (!diagnostics.StartsWith("RustyLlama diagnostics", StringComparison.Ordinal) || !diagnostics.Contains(UpdateService.Current.ToString()) || !diagnostics.Contains("Simulated UI test") ||
                diagnostics.Contains(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Diagnostics are incomplete or not redacted.");
            await NavigateAsync("Logs"); SaveUiSnapshot("logs-diagnostics.png");
            await NavigateAsync("Chat");
            // v0.2.0 chat: model picker with cloud models once a key exists (a fake key; nothing is sent to any cloud API here).
            RefreshChatModels();
            if (ChatModelPicker.Items.Count != 4 || CloudSelected || ((ChatModelChoice)ChatModelPicker.Items[0]).Label != "ON THIS PC" || !((ChatModelChoice)ChatModelPicker.Items[0]).IsHeader) throw new InvalidOperationException("Without keys the picker should offer On this PC, the local model, a Cloud header and Connect a cloud model.");
            CloudKeys.Set(CloudProvider.Anthropic, "sk-ant-api03-UITESTUITESTUITESTUITEST");
            RefreshChatModels(); SelectChatModel("anthropic:claude-sonnet-5-5"); await ChatModelSwitchedAsync();
            if (!CloudSelected || CurrentBackend(out _) is not AnthropicChatBackend || !ChatPrivacyText.Text.Contains("Anthropic") || ChatModelPicker.Items.Count != 7 || ChatModelLabel != "Claude Sonnet 5.5" || ((ChatModelChoice)ChatModelPicker.Items[2]).Label != "CLOUD · CLAUDE (sent to Anthropic)" || ((ChatModelChoice)ChatModelPicker.Items[3]).Icon != CloudIcon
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
            ShowHistory(true);
            await Wait(() => Task.FromResult(HistoryList.Items.Count == 1), "saved chats list shows the chat");
            await OpenConversationAsync(savedId);
            // Saved attachments intentionally stay metadata-only until an approved request loads them.
            // Read the explicitly synthetic fixture through the bounded candidate loader, not the live attachment list.
            var reopenedFile = Meta(history.First(m => m.Content == "summarise the file")).AttachmentCandidates().SingleOrDefault();
            if (history.Count != savedCount || reopenedFile is not { Name: "notes.md", Size: 17 } ||
                reopenedFile.Load().Text != "remember the milk") throw new InvalidOperationException("Reopening the saved chat lost messages or files.");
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
            if (currentPage != "Chat" || (ChatProjectPicker.SelectedItem as ProjectChoice)?.Id != uiProject.Id || !BuildPromptSnapshot(false).System.Contains("pirate") || !BuildPromptSnapshot(false).System.Contains("Arr means yes"))
                throw new InvalidOperationException("New chat in a project did not apply its instructions and files.");
            int beforeProjectChat = history.Count;
            await web!.CoreWebView2.ExecuteScriptAsync("promptBox.value='ahoy';promptBox.dispatchEvent(new Event('input'));send.click();");
            await Wait(() => Task.FromResult(!chatBusy && history.Count == beforeProjectChat + 2), "project chat reply");
            if (Conversations.Load(conversation!.Id)?.ProjectId != uiProject.Id) throw new InvalidOperationException("The chat did not remember its project.");
            // Memory: off by default; once on, remembered facts reach the system prompt. Remember on a message pre-fills Memory.
            if (BuildPromptSnapshot(false).System.Contains("loves tea")) throw new InvalidOperationException("Memory leaked while off.");
            await web!.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('.message.user .action')].find(b=>b.textContent==='Remember').click()");
            await Wait(() => Task.FromResult(currentPage == "Memory" && NewMemoryBox.Text == "ahoy"), "Remember opens Memory with the message");
            NewMemoryBox.Text = "The user loves tea."; AddMemoryClick(this, new RoutedEventArgs());
            MemoryEnabledSwitch.IsChecked = true; MemoryEnabledClick(this, new RoutedEventArgs());
            if (MemoryList.Items.Count != 1 || !BuildPromptSnapshot(false).System.Contains("loves tea") || !app.Store.Load().MemoryEnabled) throw new InvalidOperationException("Memory did not reach the prompt.");
            var contextFixture = PrepareOutgoingContext("preview fixture", [new("fixture.cs", "text/plain", "// fixture"u8.ToArray())]);
            if (!contextFixture.Prompt.System.Contains("Arr means yes") || contextFixture.Prompt.Memory.Count != 1 || contextFixture.Plan.Turns[^1].Attachments?.Single().Name != "fixture.cs") throw new InvalidOperationException("Context preview sources differ from the outgoing request plan.");
            int beforePreview = app.Server.Performance.Entries.Count;
            var contextWindow = new ContextPreviewWindow(contextFixture) { Owner = this }; contextWindow.Show(); await Task.Delay(50);
            SaveUiSnapshot("context-project-memory.png", (FrameworkElement)contextWindow.Content); contextWindow.Close();
            if (app.Server.Performance.Entries.Count != beforePreview) throw new InvalidOperationException("Context preview must not generate a model reply.");
            SaveUiSnapshot("memory-page.png");
            MemoryEnabledSwitch.IsChecked = false; MemoryEnabledClick(this, new RoutedEventArgs());
            // Web search is a cloud feature: the toggle is off and disabled for the local model.
            await NavigateAsync("Chat"); RefreshWebSearchToggle();
            if (WebSearchToggle.IsEnabled || WebSearchToggle.IsChecked == true) throw new InvalidOperationException("Web search toggle should be unavailable for the local model.");
            CloudKeys.Set(CloudProvider.OpenAI, "sk-proj-UITESTUITESTUITESTUITEST"); RefreshChatModels(); SelectChatModel("openai:gpt-5.4-mini");
            if (!WebSearchToggle.IsEnabled) throw new InvalidOperationException("Web search toggle should be available for a cloud model.");
            SelectChatModel("local"); CloudKeys.Remove(CloudProvider.OpenAI); RefreshChatModels();
            activeProjectId = null;
            await web!.CoreWebView2.ExecuteScriptAsync("document.dispatchEvent(new KeyboardEvent('keydown',{key:'n',ctrlKey:true,bubbles:true,cancelable:true}))");
            await Wait(() => Task.FromResult(history.Count == 0 && !chatBusy), "Ctrl+N starts a new chat");
            // Quick chat bar: asks the running model, then hands the exchange to the main chat.
            app.OpenChatBar(); var bar = app.ChatBar!;
            if (!bar.IsVisible) throw new InvalidOperationException("Chat bar did not open.");
            bar.SetInputForTest("quick question"); await bar.AskAsync();
            if (bar.AnswerText != "Simulated streamed response." || bar.Busy) throw new InvalidOperationException("Chat bar did not get an answer: " + bar.AnswerText);
            int before = history.Count;
            if (!ImportConversation([new ChatMessage("user", "quick question"), new ChatMessage("assistant", bar.AnswerText)], CurrentProjectId) || history.Count != before + 2 || history[^2].Content != "quick question")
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
            if (PerformanceRows.Items.Count != 8) throw new InvalidOperationException("Streaming performance records (seven main chat replies and the quick chat bar) were not displayed: " + PerformanceRows.Items.Count);
            await ToggleGamingModeAsync(false);
            if (!app.Server.GamingMode || app.Server.IsReady || StartButton.IsEnabled || !app.Store.Load().GamingMode) throw new InvalidOperationException("Gaming mode UI/persistence failed.");
            await ToggleGamingModeAsync(false);
            if (app.Server.IsReady) throw new InvalidOperationException("Disabling Gaming mode started a model.");
            // While stopped, the chat's local entry names the model selected in the status card, not the last one that ran.
            RefreshChatModels();
            if (LocalModelName != Selected?.Name || ((ChatModelChoice)ChatModelPicker.Items[1]).Label != Selected?.Name || ((ChatModelChoice)ChatModelPicker.Items[1]).Icon != PcIcon) throw new InvalidOperationException("The stopped local model entry does not follow the selected model: " + ((ChatModelChoice)ChatModelPicker.Items[1]).Label);
            if (CloudChatBadge.Visibility == Visibility.Visible || StatusText.Text.StartsWith("Local model")) throw new InvalidOperationException("The cloud badge showed for the local model.");
            // Default window size: the nav list fits without scrolling and the chat toolbar is one row with a one-line privacy note.
            await NavigateAsync("Chat"); WindowState = WindowState.Normal; Width = 1120; Height = 780; UpdateLayout(); await Task.Delay(100); UpdateLayout();
            if (NavScroll.ScrollableHeight > 0.5) throw new InvalidOperationException("The navigation list overflows at the default window size: " + NavScroll.ScrollableHeight);
            // The navigation is never narrower than its longest label, in every bundled font; it can be dragged wider and reset.
            var userFont = app.Settings.UiFont;
            foreach (var font in FontCatalog.Names)
            {
                app.Settings.UiFont = font; ThemeManager.Apply(app.Settings); await Task.Delay(60); UpdateLayout(); FitNav(); UpdateLayout();
                NavPane.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (NavPane.DesiredSize.Width > NavColumn.ActualWidth + 0.5) throw new InvalidOperationException($"The navigation cuts off labels in {font}: needs {NavPane.DesiredSize.Width:0}px, has {NavColumn.ActualWidth:0}px.");
                if (font == "Montserrat") SaveUiSnapshot("nav-montserrat.png");
            }
            app.Settings.UiFont = userFont; ThemeManager.Apply(app.Settings); await Task.Delay(60); UpdateLayout();
            {
                var fit = NavColumn.MinWidth;
                app.Settings.NavWidth = fit + 80; FitNav(); UpdateLayout();
                if (Math.Abs(NavColumn.ActualWidth - (fit + 80)) > 1) throw new InvalidOperationException("A dragged navigation width was not applied.");
                app.Settings.NavWidth = 10; FitNav(); UpdateLayout();
                if (NavColumn.ActualWidth < fit - 0.5) throw new InvalidOperationException("The navigation got narrower than its labels.");
                NavSplitterDoubleClick(NavSplitter, null!); UpdateLayout();
                if (app.Store.Load().NavWidth != 0 || Math.Abs(NavColumn.ActualWidth - fit) > 1) throw new InvalidOperationException("Double-clicking the navigation edge did not reset its width.");
            }
            app.Settings.ChatOptionsExpanded = true; ApplyChatLayout(); UpdateLayout();
            if (ChatToolbar.ActualHeight > 50 || ChatPrivacyText.ActualHeight > 24 || Math.Abs(HistoryToggle.ActualHeight - ChatModelPicker.ActualHeight) > 1)
                throw new InvalidOperationException($"Chat toolbar layout is off: row {ChatToolbar.ActualHeight}, note {ChatPrivacyText.ActualHeight}, button {HistoryToggle.ActualHeight} vs picker {ChatModelPicker.ActualHeight}; width {ChatToolbar.ActualWidth:0}: " + string.Join(", ", ChatToolbar.Children.OfType<FrameworkElement>().Select(c => c.ActualWidth.ToString("0"))));
            SaveUiSnapshot("chat-toolbar.png");
            app.Settings.ChatOptionsExpanded = false; ApplyChatLayout(); UpdateLayout();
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
#endif
