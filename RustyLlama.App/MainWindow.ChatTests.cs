using System.Net;
using System.Net.Sockets;
namespace RustyLlama;

public partial class MainWindow
{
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
            var cancellation = generation!;
            HideToTray();
            if (cancellation.IsCancellationRequested) throw new InvalidOperationException("Hiding cancelled the request.");
            await Wait(() => Task.FromResult(!chatBusy && history.LastOrDefault()?.Content == "Simulated streamed response."), "hidden chat completion");
            Reveal(); await EnsureChatAsync();
            await Wait(() => Js("document.querySelector('.assistant .bubble')?.textContent==='Simulated streamed response.' && !busy"), "reopened stream restoration");
            await ScriptAsync("restoreMessages", new[] { new { role = "assistant", content = "```html\n<img src=x onerror=alert(1)>\n```\n<script>alert(2)</script>" } });
            if (!await Js("document.querySelectorAll('#messages img,#messages script').length===0 && document.querySelector('code').textContent.includes('<img') && document.querySelector('.code-bar button').textContent==='Copy code'")) throw new InvalidOperationException("Code rendering is not inert or copy controls are missing.");
            await RestoreChatAsync();
            await NavigateAsync("Performance");
            if (PerformanceRows.Items.Count != 1) throw new InvalidOperationException("Streaming performance record was not displayed.");
            await ToggleGamingModeAsync(false);
            if (!app.Server.GamingMode || app.Server.IsReady || StartButton.IsEnabled || !app.Store.Load().GamingMode) throw new InvalidOperationException("Gaming mode UI/persistence failed.");
            await ToggleGamingModeAsync(false);
            if (app.Server.IsReady) throw new InvalidOperationException("Disabling Gaming mode started a model.");
            await NavigateAsync("Downloads"); CatalogFilter.SelectedIndex = 1;
            if (CatalogPicker.Items.Count < 4 || CatalogLicense.IsChecked == true) throw new InvalidOperationException("Image catalog filter or license acknowledgement failed.");
            await NavigateAsync("Images");
            ImageRuntimeBox.Text = exe; ImageModelBox.Text = model; ImageBackendPicker.SelectedItem = "CPU"; ImageFamilyPicker.SelectedItem = "SDXL";
            ImagePromptBox.Text = "UI fixture image"; ImageStepsBox.Text = "1";
            await GenerateImageUiAsync();
            if (ImagePreview.Source is null || gallery.Count != 1 || !SaveImageButton.IsEnabled || app.Server.ImageBusy) throw new InvalidOperationException("Image preview/gallery or cleanup failed: " + ImageStatus.Text);
            await NavigateAsync("Updates");
            if (StageUpdateButton.IsEnabled || !UpdateStatus.Text.Contains(UpdateService.Current.ToString())) throw new InvalidOperationException("Update framework initial state failed.");
        }
        finally { await app.Server.StopAsync(); ReleaseChat(); }
    }
}
