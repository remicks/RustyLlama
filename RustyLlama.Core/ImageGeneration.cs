using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
namespace RustyLlama;

public sealed class ImageProfile
{
    public string Executable { get; set; } = "";
    public string Family { get; set; } = "SDXL";
    public string Model { get; set; } = "";
    public string Encoder { get; set; } = "";
    public string Vae { get; set; } = "";
    public string Backend { get; set; } = "Vulkan";
    public void Validate()
    {
        if (!Path.IsPathFullyQualified(Executable) || !File.Exists(Executable) || !Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Select a trusted stable-diffusion.cpp sd-cli.exe runtime.");
        if (Family is not ("SDXL" or "FLUX.2 Klein 4B")) throw new ArgumentException("Choose a supported image model family.");
        if (Backend is not ("Vulkan" or "CPU")) throw new ArgumentException("Choose Vulkan or CPU for images.");
        Weight(Model);
        if (Family == "FLUX.2 Klein 4B") { Weight(Encoder); Weight(Vae); }
    }
    private static void Weight(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) || !(path.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Select an existing GGUF or safetensors model/component file.");
    }
}
public sealed record ImageRequest(string Prompt, int Width = 512, int Height = 512, int Steps = 20, int Seed = -1)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Prompt) || Prompt.Length > 4000) throw new ArgumentException("Enter an image prompt of 1–4000 characters.");
        if (Width < 256 || Height < 256 || Width > 1536 || Height > 1536 || Width % 64 != 0 || Height % 64 != 0) throw new ArgumentException("Image dimensions must be multiples of 64 between 256 and 1536.");
        if (Steps is < 1 or > 60 || Seed < -1) throw new ArgumentException("Choose 1–60 steps and a seed of -1 or a non-negative integer.");
    }
}
public sealed record GeneratedImage(string Path, int Seed, double Seconds, string Family);

public sealed class ImageGenerator
{
    public static ProcessStartInfo BuildStartInfo(ImageProfile profile, ImageRequest request, string promptFile, string output)
    {
        profile.Validate(); request.Validate();
        var info = new ProcessStartInfo(profile.Executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = Path.GetDirectoryName(profile.Executable)! };
        void Add(params string[] args) { foreach (var a in args) info.ArgumentList.Add(a); }
        Add(profile.Family == "SDXL" ? "-m" : "--diffusion-model", profile.Model,
            "--prompt-file", promptFile, "--width", request.Width.ToString(CultureInfo.InvariantCulture), "--height", request.Height.ToString(CultureInfo.InvariantCulture),
            "--steps", request.Steps.ToString(CultureInfo.InvariantCulture), "--seed", request.Seed.ToString(CultureInfo.InvariantCulture), "--output", output,
            "--backend", profile.Backend == "CPU" ? "cpu" : "diffusion=vulkan0,te=cpu,vae=cpu", "--offload-to-cpu", "--disable-image-metadata");
        if (profile.Family != "SDXL") Add("--llm", profile.Encoder, "--vae", profile.Vae, "--cfg-scale", "1.0", "--sampling-method", "euler");
        info.Environment["VK_LOADER_LAYERS_DISABLE"] = "~implicit~";
        return info;
    }
    public static void ValidatePng(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is < 24 or > 67_108_864) throw new IOException("The image output has an invalid size.");
        Span<byte> header = stackalloc byte[24]; file.ReadExactly(header);
        if (!header[..8].SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 }) || !header.Slice(12,4).SequenceEqual("IHDR"u8)) throw new IOException("The runtime did not produce a PNG.");
        uint w = BinaryPrimitives.ReadUInt32BigEndian(header[16..20]), h = BinaryPrimitives.ReadUInt32BigEndian(header[20..24]);
        if (w == 0 || h == 0 || w > 4096 || h > 4096 || (ulong)w * h > 4_194_304) throw new IOException("The image dimensions exceed the preview limit.");
    }
    public async Task<GeneratedImage> GenerateAsync(ImageProfile profile, ImageRequest request, string folder, CancellationToken token)
    {
        profile.Validate(); request.Validate(); token.ThrowIfCancellationRequested();
        if (request.Seed == -1) request = request with { Seed = RandomNumberGenerator.GetInt32(int.MaxValue) };
        var run = System.IO.Path.Combine(folder, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(run);
        var prompt = System.IO.Path.Combine(run, "prompt.txt"); var output = System.IO.Path.Combine(run, "image.png");
        var clock = Stopwatch.StartNew(); bool success = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromMinutes(30));
        using var process = new Process { StartInfo = BuildStartInfo(profile, request, prompt, output) };
        using var job = new ProcessJob();
        try
        {
            await File.WriteAllTextAsync(prompt, request.Prompt, timeout.Token);
            if (!process.Start()) throw new IOException("Unable to start the image runtime.");
            try { job.Add(process); } catch { process.Kill(true); throw; }
            process.StandardInput.Close();
            // Drain without persisting or parsing runtime output, which can include private prompts.
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token); await Task.WhenAll(stdout, stderr); }
            finally
            {
                if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); }
                try { await Task.WhenAll(stdout, stderr); } catch (OperationCanceledException) { }
            }
            timeout.Token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException($"Image runtime exited with code {process.ExitCode}. Check the selected runtime version, model components and available memory.");
            ValidatePng(output); success = true;
            return new(output, request.Seed, clock.Elapsed.TotalSeconds, profile.Family);
        }
        finally
        {
            try { if (File.Exists(prompt)) File.Delete(prompt); if (!success && File.Exists(output)) File.Delete(output); } catch (IOException) { }
        }
    }
}
