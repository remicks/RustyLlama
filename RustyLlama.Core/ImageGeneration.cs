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
public sealed record GeneratedImage(string Path, int Seed, double Seconds, string Family, ManagedPngMetadata? Verification = null);

public sealed class ImageTerminationUnverifiedException() : IOException("Image runtime exit could not be verified.");

public sealed class ImageGenerator
{
    public static ProcessStartInfo BuildStartInfo(ImageProfile profile, ImageRequest request, string promptFile, string output)
        => BuildStartInfo(profile,request,promptFile,output,null,null);

    private static ProcessStartInfo BuildStartInfo(ImageProfile profile, ImageRequest request, string promptFile, string output,
        string? referencePath,int? strengthPercent)
    {
        profile.Validate(); request.Validate();
        if(referencePath is not null && (profile.Family!="SDXL" || profile.Backend!="Vulkan" || strengthPercent is not (>=20 and <=60)))
            throw new InvalidOperationException("Managed reference generation requires reviewed SDXL Vulkan strength.");
        var info = new ProcessStartInfo(profile.Executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = Path.GetDirectoryName(profile.Executable)! };
        void Add(params string[] args) { foreach (var a in args) info.ArgumentList.Add(a); }
        Add(profile.Family == "SDXL" ? "-m" : "--diffusion-model", profile.Model,
            "--prompt-file", promptFile, "--width", request.Width.ToString(CultureInfo.InvariantCulture), "--height", request.Height.ToString(CultureInfo.InvariantCulture),
            "--steps", request.Steps.ToString(CultureInfo.InvariantCulture), "--seed", request.Seed.ToString(CultureInfo.InvariantCulture), "--output", output,
            "--backend", profile.Backend == "CPU" ? "cpu" : "diffusion=vulkan0,te=cpu,vae=cpu", "--offload-to-cpu", "--disable-image-metadata");
        if (profile.Family != "SDXL") Add("--llm", profile.Encoder, "--vae", profile.Vae, "--cfg-scale", "1.0", "--sampling-method", "euler");
        if(referencePath is not null)
        {
            Add("--init-img",referencePath,"--strength",(strengthPercent!.Value/100m).ToString("0.00",CultureInfo.InvariantCulture));
            foreach(var variable in new[]{"VK_ICD_FILENAMES","VK_DRIVER_FILES","VK_ADD_DRIVER_FILES","VK_ADD_LAYER_PATH","VK_LAYER_PATH","VK_INSTANCE_LAYERS","VK_LOADER_LAYERS_ENABLE","VK_LOADER_DRIVERS_SELECT","VK_LOADER_DRIVERS_DISABLE","VK_IMPLICIT_LAYER_PATH","VK_ADD_IMPLICIT_LAYER_PATH","VK_LOADER_LAYERS_ALLOW","VK_LAYER_SETTINGS_PATH","GGML_BACKEND_PATH"})info.Environment.Remove(variable);
        }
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
    private static async Task EnsureTerminatedAsync(Process process, ProcessJob job)
    {
        try
        {
            if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            job.Dispose(); // best effort kill of all attached children
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (Exception verify) when (verify is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { throw new ImageTerminationUnverifiedException(); }
        }
    }
    public Task<GeneratedImage> GenerateAsync(ImageProfile profile, ImageRequest request, string folder, CancellationToken token, bool managed = false, bool privatePrompt = false)
        => GenerateCoreAsync(profile,request,folder,token,managed,privatePrompt,null,null);

    internal Task<GeneratedImage> GenerateManagedReferenceAsync(ImageProfile profile,ImageRequest request,string folder,CancellationToken token,ManagedImageReference reference,ManagedImageRuntimePin runtimePin)
        => GenerateCoreAsync(profile,request,folder,token,true,true,reference,runtimePin);

    private async Task<GeneratedImage> GenerateCoreAsync(ImageProfile profile, ImageRequest request,string folder,CancellationToken token,bool managed,bool privatePrompt,ManagedImageReference? reference,ManagedImageRuntimePin? runtimePin)
    {
        profile.Validate(); request.Validate(); token.ThrowIfCancellationRequested();
        if(reference is not null)runtimePin!.RequireExecutable(profile.Executable);
        if (request.Seed == -1) request = request with { Seed = RandomNumberGenerator.GetInt32(int.MaxValue) };
        bool protectedRun = managed || privatePrompt;
        if (protectedRun)
        {
            ManagedPngVerifier.CheckOrdinaryDirectory(folder);
            ProfileStore.RequirePrivateFolder(folder, requireProtected:false);
        }
        var run = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        if (Directory.Exists(run)) throw new IOException("Image run directory already exists.");
        Directory.CreateDirectory(run);
        if (protectedRun)
        {
            ManagedPngVerifier.CheckOrdinaryDirectory(run);
            ProfileStore.RequirePrivateFolder(run, requireProtected:false);
        }
        var prompt = Path.Combine(run, "prompt.txt"); var output = Path.Combine(run, "image.png");
        string? referencePath=reference is not null?Path.Combine(run,"reference.png"):null;
        FileStream? referenceLock=null;
        var clock = Stopwatch.StartNew(); bool success = false, started = false, attached = false, promptOwned = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromMinutes(30));
        using var process = new Process { StartInfo = BuildStartInfo(profile,request,prompt,output,referencePath,reference?.StrengthPercent) };
        using var job = new ProcessJob();
        Task? stdout=null, stderr=null;
        try
        {
            if(protectedRun)
            {
                await using(var promptFile=ProfileStore.CreatePrivateFile(prompt,FileOptions.Asynchronous))
                {
                    promptOwned=true;
                    var bytes=System.Text.Encoding.UTF8.GetBytes(request.Prompt);
                    try { await promptFile.WriteAsync(bytes,timeout.Token); await promptFile.FlushAsync(timeout.Token); }
                    finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
                }
                if(reference is not null)referenceLock=await reference.StageAsync(referencePath!,timeout.Token).ConfigureAwait(false);
                ManagedPngVerifier.CheckOrdinaryDirectory(run);
                ProfileStore.RequirePrivateFolder(run, requireProtected:false);
                if(Directory.EnumerateFileSystemEntries(run).Any(p=>!string.Equals(p,prompt,StringComparison.OrdinalIgnoreCase)&&!string.Equals(p,referencePath,StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Managed image run directory was not empty apart from approved inputs.");
            }
            else {promptOwned=true;await File.WriteAllTextAsync(prompt,request.Prompt,timeout.Token);}
            timeout.Token.ThrowIfCancellationRequested();
            if (!process.Start()) throw new IOException("Unable to start the image runtime.");
            started = true;
            // Any failure after Start, including job attachment or stream setup, is drained by finally.
            job.Add(process);attached=true;
            process.StandardInput.Close();
            stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            // In managed mode descendants may still hold inherited handles after the root exits.
            // Verify the attached job is empty before waiting for stream EOF or validating output.
            if(managed && (!attached || !await job.TerminateAndWaitEmptyAsync(TimeSpan.FromSeconds(10))))
                throw new ImageTerminationUnverifiedException();
            await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(10), timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException($"Image runtime exited with code {process.ExitCode}. Check the selected runtime version, model components and available memory.");
            ManagedPngMetadata? verification = null;
            if(managed)
            {
                ManagedPngVerifier.CheckOrdinaryDirectory(run);
                if(Directory.EnumerateFileSystemEntries(run).Any(p=>!string.Equals(p,prompt,StringComparison.OrdinalIgnoreCase)&&!string.Equals(p,output,StringComparison.OrdinalIgnoreCase)&&!string.Equals(p,referencePath,StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Managed image runtime produced unexpected files.");
                verification=ManagedPngVerifier.Verify(folder, output, request.Width, request.Height);
            }
            else ValidatePng(output);
            timeout.Token.ThrowIfCancellationRequested();
            success = true;
            return new(output, request.Seed, clock.Elapsed.TotalSeconds, profile.Family, verification);
        }
        finally
        {
            Exception? cleanupFailure = null;
            // For reference jobs, uncertainty is the default until the entire managed cleanup
            // succeeds. Even an unexpected exception cannot bypass the quarantine handoff.
            bool terminationVerified=!started;
            try
            {
            if (started)
            {
                if(managed)
                {
                    // Attachment failure after Start leaves tree ownership uncertain even if root exits.
                    if(!attached || !await job.TerminateAndWaitEmptyAsync(TimeSpan.FromSeconds(10)))
                        cleanupFailure=new ImageTerminationUnverifiedException();
                    try
                    {
                        if(!process.HasExited)
                        {
                            if(!attached || cleanupFailure is not null)process.Kill(true);
                            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                        }
                    }
                    catch(Exception)
                    { cleanupFailure=new ImageTerminationUnverifiedException(); }
                }
                else
                {
                    try { await EnsureTerminatedAsync(process, job); }
                    catch (ImageTerminationUnverifiedException ex) { cleanupFailure=ex; }
                }
                // Keep the job handle until the managed query proved zero, or fail-closed termination was requested.
                try{job.Dispose();}catch{if(managed)cleanupFailure=new ImageTerminationUnverifiedException();else throw;}
                var drains = new[]{stdout,stderr}.Where(t=>t is not null).Cast<Task>().ToArray();
                try { await Task.WhenAll(drains).WaitAsync(TimeSpan.FromSeconds(10)); }
                catch (OperationCanceledException) { }
                catch (TimeoutException) { cleanupFailure=new ImageTerminationUnverifiedException(); }
                catch (IOException) { /* root/job termination was checked; failed output is not published */ }
                catch(Exception){if(managed)cleanupFailure=new ImageTerminationUnverifiedException();else throw;}
            }
            terminationVerified=cleanupFailure is null;
            }
            catch(Exception) when(reference is not null)
            { cleanupFailure=new ImageTerminationUnverifiedException();terminationVerified=false; }
            finally
            {
                if(referenceLock is not null)
                {
                    if(!terminationVerified)runtimePin!.Quarantine();
                    try{ManagedImageReference.CompleteLockedCopy(referenceLock,referencePath!,reference!.Metadata,terminationVerified);}
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {cleanupFailure??=new IOException("Managed image reference cleanup failed.");}
                    finally{referenceLock=null;}
                }
            }
            // Never delete an input/output that an unverified native owner may still use.
            if(reference is not null&&!terminationVerified)throw new ImageTerminationUnverifiedException();
            try
            {
                if (promptOwned && File.Exists(prompt))
                {
                    if (managed) ManagedPngVerifier.CheckOrdinaryFile(prompt);
                    File.Delete(prompt);
                }
                if ((!managed || started) && (!success || cleanupFailure is not null) && File.Exists(output))
                {
                    if (managed) ManagedPngVerifier.CheckOutputPath(folder, output);
                    File.Delete(output);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if(managed && cleanupFailure is null) cleanupFailure=new IOException("Managed image temporary file cleanup failed.");
            }
            if (cleanupFailure is not null) throw cleanupFailure;
        }
    }
}
