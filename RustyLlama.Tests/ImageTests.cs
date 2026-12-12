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
        Console.Error.WriteLine("PRIVATE_IMAGE_PROMPT_MUST_NOT_BE_LOGGED " + prompt);
        if (prompt == "slow-image") await Task.Delay(30000);
        if (prompt == "bad-image") { await File.WriteAllTextAsync(Value("--output"), "invalid PNG"); return; }
        var bitmap = BitmapSource.Create(512, 512, 96, 96, PixelFormats.Bgra32, null, new byte[512 * 512 * 4], 512 * 4);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Value("--output")); png.Save(file);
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
