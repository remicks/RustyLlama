using System.Net;
using System.Net.Sockets;
using RustyLlama;

/// <summary>Native protocol/client integration host. Only synthetic model files and copied test apphosts.</summary>
internal static class ManagedImageClientFixture
{
    internal static async Task RunAsync(string root,bool start=true,bool blocked=false)
    {
        var store=new ProfileStore(root);
        var exe=Path.Combine(AppContext.BaseDirectory,"RustyLlama.Tests.exe");
        var runtime=Path.Combine(root,"fake-runtime");Directory.CreateDirectory(runtime);
        foreach(var f in Directory.EnumerateFiles(AppContext.BaseDirectory))File.Copy(f,Path.Combine(runtime,Path.GetFileName(f)));
        var sdcli=Path.Combine(runtime,"sd-cli.exe");File.Copy(exe,sdcli);
        var model=Path.Combine(root,"broker.gguf");File.WriteAllText(model,"synthetic text");
        var image=Path.Combine(root,"sd_xl_base_1.0.safetensors");File.WriteAllText(image,"synthetic image");
        using var port=new TcpListener(IPAddress.Loopback,0);port.Start();int n=((IPEndPoint)port.LocalEndpoint).Port;if(!blocked)port.Stop();
        var profile=new ModelProfile{Name="Synthetic managed text",Executable=exe,Model=model,Context=8192,Port=n,Runtime="llama.cpp",Acceleration="Vulkan"};
        var prefs=store.Load();prefs.ManagedJobs=true;prefs.Profiles.Add(profile);prefs.SelectedId=profile.Id;
        prefs.Image=new(){Executable=sdcli,Model=image,Family="SDXL",Backend="Vulkan"};store.Save(prefs);
        var pin=Directory.EnumerateFiles(runtime).ToDictionary(p=>Path.GetFileName(p),p=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant(),StringComparer.OrdinalIgnoreCase);
        await using var server=new ModelServer(store,false,true,pin);
        if(start)await server.StartAsync(profile);
        var deadline=DateTime.UtcNow.AddSeconds(90);
        while(!File.Exists(Path.Combine(root,"finish.flag"))&&DateTime.UtcNow<deadline){if(blocked&&File.Exists(Path.Combine(root,"release-port.flag"))){port.Stop();blocked=false;}await Task.Delay(100);}
    }
}
