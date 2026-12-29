using System.Net;
using System.Net.Sockets;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RustyLlama;
internal static class ImageTests
{
    public static async Task FakeImageAsync(string[] args)
    {
        string Value(string key) => args[Array.IndexOf(args, key) + 1];
        var prompt = await File.ReadAllTextAsync(Value("--prompt-file"));
        if(!prompt.StartsWith("reference-fixture:",StringComparison.Ordinal)&&string.Equals(Path.GetFileName(Environment.ProcessPath),"sd-cli.exe",StringComparison.OrdinalIgnoreCase))
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"fixture-image-pid.txt"),Environment.ProcessId.ToString());
        Console.Error.WriteLine("PRIVATE_IMAGE_PROMPT_MUST_NOT_BE_LOGGED " + prompt);
        if(prompt.StartsWith("reference-fixture:",StringComparison.Ordinal))
        {
            if(Environment.GetEnvironmentVariable("VK_ICD_FILENAMES") is not null||Environment.GetEnvironmentVariable("GGML_BACKEND_PATH") is not null)throw new IOException("Synthetic runtime override leaked to reference runtime.");
            var parts=prompt.Split(':');
            var input=Value("--init-img");var outDir=Path.GetDirectoryName(Value("--output"))!;
            if(parts.Length!=4||Path.GetFileName(input)!="reference.png"||Path.GetDirectoryName(input)!=outDir||
                Value("--strength")!=parts[2]||Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(input))).ToLowerInvariant()!=parts[1])
                throw new IOException("Synthetic reference arguments or exact bytes mismatch.");
            bool writeBlocked=false;
            try{using var forbidden=new FileStream(input,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);}
            catch(IOException){writeBlocked=true;}
            if(!writeBlocked)throw new IOException("Synthetic staged reference was writable during inference.");
            bool sidecarBlocked=false;
            try{using var forbidden=new FileStream(Path.Combine(AppContext.BaseDirectory,"RustyLlama.Core.dll"),FileMode.Open,FileAccess.Write,FileShare.ReadWrite);}
            catch(IOException){sidecarBlocked=true;}
            if(!sidecarBlocked)throw new IOException("Synthetic reviewed runtime sidecar was writable during inference.");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!,"fixture-reference-validated.txt"),Environment.ProcessId.ToString());
            prompt=parts[3];
        }
        else if(args.Contains("--init-img")||args.Contains("--strength"))throw new IOException("Unexpected reference flags on text-only fixture.");

        if (prompt == "slow-image") await Task.Delay(30000);
        if(prompt == "short-image") await Task.Delay(1800);
        if(prompt=="child-image")
        {
            // Parent is in the app's job by this point. This child has independent stdio, so closing
            // the root's redirected output cannot itself prove that the GPU owner tree is drained.
            await Task.Delay(500);
            string marker=Path.Combine(AppContext.BaseDirectory,"fixture-descendant-pid.txt");
            var start=new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"RustyLlama.Tests.exe"))
            {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true};
            start.ArgumentList.Add("--sleep-fixture");start.ArgumentList.Add(marker);
            using var child=System.Diagnostics.Process.Start(start)??throw new IOException("Synthetic child failed to start.");
            var until=DateTime.UtcNow.AddSeconds(3);
            while(!File.Exists(marker)&&DateTime.UtcNow<until)await Task.Delay(25);
            if(!File.Exists(marker))throw new IOException("Synthetic child did not report identity.");
        }
        if (prompt == "bad-image") { await File.WriteAllTextAsync(Value("--output"), "invalid PNG"); return; }
        int w=int.Parse(Value("--width")),h=int.Parse(Value("--height"));
        if(prompt=="wrong-size-image")w-=64;
        var bitmap = BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,new byte[w*h*4],w*4);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        string output=Value("--output");
        using(var file=File.Create(output))png.Save(file);
        if(prompt=="trailing-image")await File.AppendAllTextAsync(output,"junk");
        if(prompt=="unexpected-file-image")File.WriteAllText(Path.Combine(Path.GetDirectoryName(output)!,"unexpected.txt"),"synthetic unexpected artifact");
        if(prompt=="truncated-image"){using var f=File.Open(output,FileMode.Open,FileAccess.Write);f.SetLength(f.Length-3);}
        if(prompt=="crc-image"){var bytes=File.ReadAllBytes(output);bytes[^1]^=1;File.WriteAllBytes(output,bytes);}
        if(prompt=="invalid-deflate-image")
        {
            var bytes=File.ReadAllBytes(output);int at=8;
            while(at+12<bytes.Length)
            {
                int n=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(at,4));
                if(System.Text.Encoding.ASCII.GetString(bytes,at+4,4)=="IDAT")
                {
                    Array.Fill(bytes,(byte)0xff,at+8,n);
                    uint crc=0xffffffffU;
                    foreach(byte b in bytes.AsSpan(at+4,n+4).ToArray()){crc^=b;for(int k=0;k<8;k++)crc=(crc&1)!=0?0xedb88320U^(crc>>1):crc>>1;}
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at+8+n,4),crc^0xffffffffU);break;
                }
                at+=n+12;
            }
            File.WriteAllBytes(output,bytes);
        }
        if(prompt=="trailing-deflate-image" || prompt=="invalid-filter-image" || prompt=="text-metadata-image")
        {
            var bytes=File.ReadAllBytes(output);
            if(prompt=="invalid-filter-image")
            {
                var raw=new byte[(w*4+1)*h];raw[0]=5;
                using var compressed=new MemoryStream();
                using(var z=new System.IO.Compression.ZLibStream(compressed,System.IO.Compression.CompressionLevel.Fastest,true))z.Write(raw);
                File.WriteAllBytes(output,[..bytes.AsSpan(0,33).ToArray(),..Chunk("IDAT",compressed.ToArray()),..Chunk("IEND",[])]);
            }
            else if(prompt=="text-metadata-image")
                File.WriteAllBytes(output,[..bytes.AsSpan(0,33).ToArray(),..Chunk("tEXt",System.Text.Encoding.ASCII.GetBytes("note\0synthetic")) ,..bytes.AsSpan(33).ToArray()]);
            else
            {
                int at=8,last=-1,length=0;
                while(at+12<=bytes.Length)
                {
                    int n=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(at,4));
                    if(System.Text.Encoding.ASCII.GetString(bytes,at+4,4)=="IDAT"){last=at;length=n;}
                    at+=n+12;
                }
                if(last<0||length<4)throw new IOException("PNG fixture lacks checksum bytes.");
                byte[] data=[..bytes.AsSpan(last+8,length).ToArray(),..bytes.AsSpan(last+8+length-4,4).ToArray()];
                File.WriteAllBytes(output,[..bytes.AsSpan(0,last).ToArray(),..Chunk("IDAT",data),..bytes.AsSpan(last+length+12).ToArray()]);
            }
        }
    }
    private static uint ChunkCrc(ReadOnlySpan<byte> data)
    {
        uint crc=0xffffffffU;
        foreach(byte b in data){crc^=b;for(int k=0;k<8;k++)crc=(crc&1)!=0?0xedb88320U^(crc>>1):crc>>1;}
        return crc^0xffffffffU;
    }
    private static byte[] Chunk(string type,byte[] data)
    {
        byte[] result=new byte[data.Length+12];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(0,4),data.Length);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(result,4);data.CopyTo(result,8);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(data.Length+8,4),ChunkCrc(result.AsSpan(4,data.Length+4)));
        return result;
    }
    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        Directory.CreateDirectory(root);
        var empty = ProfileStore.InitialSetup(Path.Combine(root, "new-user-documents"));
        check(empty.Profiles.Count == 0 && empty.TextRuntime.Length == 0 && empty.DownloadFolder.EndsWith(Path.Combine("RustyLlama", "Models")), "New users start without developer paths or broken model profiles");
        var devDocuments = Path.Combine(root, "dev-documents"); var devRuntime = Path.Combine(devDocuments, "ChatGPT", "Llama", "llama-cpp-b12855-vulkan", "bin");
        Directory.CreateDirectory(devRuntime); File.WriteAllText(Path.Combine(devRuntime, "llama-server.exe"), "fixture"); File.WriteAllText(Path.Combine(devDocuments, "ChatGPT", "Llama", "coder.gguf"), "fixture");
        var dev = ProfileStore.InitialSetup(devDocuments);
        check(dev.Profiles.Count == 0 && dev.TextRuntime.Length == 0, "First run never builds a profile from the maintainer's own model folders");
        var model = Path.Combine(root, "image model.gguf"); File.WriteAllText(model, "fixture");
        var exe = Path.Combine(AppContext.BaseDirectory, "RustyLlama.Tests.exe");
        var profile = new ImageProfile { Executable = exe, Model = model, Backend = "CPU" };
        var info = ImageGenerator.BuildStartInfo(profile, new("private prompt with shell metacharacters &|>"), "prompt with spaces.txt", "output.png");
        check(!info.UseShellExecute && info.CreateNoWindow && !info.ArgumentList.Any(x => x.Contains("private prompt")) && info.ArgumentList.Contains("--disable-image-metadata"), "Image runtime is hidden, uses structured arguments and a prompt file, and disables metadata");
        bool rejected = false; try { new ImageRequest("test", 99999).Validate(); } catch (ArgumentException) { rejected = true; }
        check(rejected, "Oversized image requests are rejected before runtime launch");
        var flux = new ImageProfile { Executable = exe, Model = model, Encoder = model, Vae = model, Family = "FLUX.2 Klein 4B" };
        info = ImageGenerator.BuildStartInfo(flux, new("test", Steps: 4), "prompt.txt", "output.png");
        check(info.ArgumentList.Contains("--diffusion-model") && info.ArgumentList.Contains("--llm") && info.ArgumentList.Contains("--vae") && info.ArgumentList.Contains("diffusion=vulkan0,te=cpu,vae=cpu"), "Klein components and explicit Vulkan/CPU assignments use supported CLI flags");
        var store = new ProfileStore(Path.Combine(root, "profile")); await using var server = new ModelServer(store);
        int Port() { using var p = new TcpListener(IPAddress.Loopback, 0); p.Start(); return ((IPEndPoint)p.LocalEndpoint).Port; }
        var text = new ModelProfile { Executable = exe, Model = model, Port = Port(), Acceleration = "CPU" };
        await server.StartAsync(text);
        var image = await server.GenerateImageAsync(profile, new("test private image"), default);
        check(File.Exists(image.Path) && server.State == "Stopped" && !server.IsReady && !server.ImageBusy && server.Endpoint.Length == 0, "Image generation unloads the owned text model and releases image inference afterward");
        check(!Directory.GetFiles(Path.GetDirectoryName(image.Path)!, "*.txt").Any() && !server.LogText.Contains("PRIVATE_IMAGE_PROMPT"), "Image prompts and runtime output are not retained in app logs or temporary prompt files");
        var generating = server.GenerateImageAsync(profile, new("slow-image"), default);
        var deadline = DateTime.UtcNow.AddSeconds(5); while (server.State != "Imaging" && DateTime.UtcNow < deadline) await Task.Delay(10);
        rejected = false; try { await server.StartAsync(text); } catch (InvalidOperationException) { rejected = true; }
        check(rejected && server.ImageBusy, "Text starts are blocked during image generation");
        await server.SetGamingModeAsync(true);
        bool cancelled = false; try { await generating; } catch (OperationCanceledException) { cancelled = true; }
        check(cancelled && !server.ImageBusy && server.State == "Stopped", "Gaming mode cancels and cleans up an owned image task");
        await server.SetGamingModeAsync(false);
        bool bad = false; try { await server.GenerateImageAsync(profile, new("bad-image"), default); } catch (IOException) { bad = true; }
        check(bad && !server.ImageBusy, "Invalid image output fails without leaving inference locked");
    }
}
