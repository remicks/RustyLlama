#if UI_TESTS
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
namespace RustyLlama;

public partial class MainWindow
{
    internal async Task RunManagedBrokerUiTestAsync()
    {
        if (!app.IsUiTest || !app.Server.ManagedJobs) throw new InvalidOperationException("Managed broker UI requires isolated managed settings.");
        var exe = Path.Combine(app.Store.Folder, "test-runtime", "RustyLlama.Tests.exe");
        var model = Path.Combine(app.Store.Folder, "broker.gguf");
        File.WriteAllText(model, "synthetic fixture");
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start(); int port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var profile = new ModelProfile { Name="Synthetic managed model", Executable=exe, Model=model, Acceleration="Vulkan", Context=8192, Port=port };
        app.Settings.Profiles.Add(profile);
        app.Settings.SelectedId = profile.Id;
        app.Settings.ChatModelKey = "local";
        app.Save(); RefreshModels(profile.Id);
        await app.Server.StartAsync(profile);
        await NavigateAsync("Settings");
        if (!ManagedJobsStatus.Text.StartsWith("Managed: idle") || ManagedJobsSwitch.IsChecked != true)
            throw new InvalidOperationException("Managed job mode/status not visible in Settings.");
        SaveUiSnapshot("managed-idle.png");
        using var doc = JsonDocument.Parse(File.ReadAllText(app.Store.StatusPath));
        string pipeName = doc.RootElement.GetProperty("brokerPipe").GetString()!;
        using var pipe = new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5000);
        using (var identity=System.Security.Principal.WindowsIdentity.GetCurrent())
        {
            if (identity.User is null || pipe.GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier)) != identity.User)
                throw new UnauthorizedAccessException("Fixture pipe owner does not match the current user SID.");
        }
        var request = new ManagedJobRequest(1,"byte",profile.Id,[new("system","fixture"),new("user","DELAY_GENERATION_UI")],256,"low",30,
            1234,"MXFP4 MoE",Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exe))),new FileInfo(model).Length,new FileInfo(model).LastWriteTimeUtc.Ticks,doc.RootElement.GetProperty("brokerInstance").GetString(),Guid.NewGuid().ToString("N"));
        await ManagedJobPipe.WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(request,new JsonSerializerOptions(JsonSerializerDefaults.Web)),default);
        async Task Wait(Func<bool> check, string name)
        {
            var end=DateTime.UtcNow.AddSeconds(15);
            while(DateTime.UtcNow<end){if(check())return;await Task.Delay(25);}
            throw new InvalidOperationException("Managed UI test timed out: "+name+"; state="+app.Server.State+"; active="+app.Server.Jobs.Snapshot.Active+"; chatBusy="+chatBusy+"; last="+history.LastOrDefault()?.Role+":"+history.LastOrDefault()?.Content+"; chat error="+ChatError.Text);
        }
        await Wait(() => ManagedJobsStatus.Text.StartsWith("Managed: text job") && !StartButton.IsEnabled && !RestartButton.IsEnabled,"Byte active status");
        SaveUiSnapshot("managed-busy.png");
        await NavigateAsync("Chat"); await EnsureChatAsync();
        var webDeadline=DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < webDeadline && (web?.CoreWebView2 is not { } core ||
            await core.ExecuteScriptAsync("typeof submit==='function' && ready")!="true")) await Task.Delay(25);
        await web!.CoreWebView2.ExecuteScriptAsync("promptBox.value='queued native chat';promptBox.dispatchEvent(new Event('input'));send.click();");
        await Wait(() => app.Server.Jobs.Snapshot.Queued==1,"native chat queued");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var response = JsonSerializer.Deserialize<ManagedJobResponse>(await ManagedJobPipe.ReadFrameAsync(pipe, deadline.Token), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        pipe.Dispose(); if (response?.Status != "draft_unverified") throw new InvalidOperationException("Synthetic Byte job failed.");
        await Wait(() => !chatBusy && history.LastOrDefault()?.Content=="Simulated streamed response.","native chat after Byte");
        app.Settings.GamingMode = true; app.Save(); await app.Server.SetGamingModeAsync(true); UpdateState();
        if (!app.Server.GamingMode || app.Server.IsReady || app.Server.Jobs.Snapshot.Active is not null)
            throw new InvalidOperationException("Managed Gaming mode did not stop owned runtime.");
        app.Settings.GamingMode = false; app.Save(); await app.Server.SetGamingModeAsync(false); UpdateState();
        if (app.Server.IsReady) throw new InvalidOperationException("Managed Gaming mode replayed work.");
        await NavigateAsync("Settings");
        SaveUiSnapshot("managed-after-gaming.png");
    }
}
#endif
