namespace RustyLlama;

public sealed partial class ModelServer
{
    private int imageBusy;
    private CancellationTokenSource? imageCancellation;
    public bool ImageBusy => Volatile.Read(ref imageBusy) != 0;
    public void CancelImage() { try { imageCancellation?.Cancel(); } catch (ObjectDisposedException) { } }
    public async Task<GeneratedImage> GenerateImageAsync(ImageProfile profile, ImageRequest request, CancellationToken token)
    {
        profile.Validate(); request.Validate();
        if (ManagedJobs) profile = System.Text.Json.JsonSerializer.Deserialize<ImageProfile>(System.Text.Json.JsonSerializer.Serialize(profile))!;
        using var lease = ManagedJobs ? await Jobs.EnterAsync("Image", token) : null;
        token = lease?.Token ?? token;
        token.ThrowIfCancellationRequested();
        if (ManagedJobs && quarantined) throw new InvalidOperationException("Managed runtime termination was not verified.");
        if (GamingMode) throw new InvalidOperationException("Turn off Gaming mode before generating images.");
        var outputFolder = Path.Combine(store.Folder, "Images");
        if (ManagedJobs)
        {
            ProfileStore.RequirePrivateFolder(store.Folder, requireProtected:false);
            Directory.CreateDirectory(outputFolder);
            ProfileStore.RequirePrivateFolder(outputFolder, requireProtected:false);
        }
        if(ManagedJobs) InvalidateDesiredState();
        if (ManagedJobs && quarantined) throw new InvalidOperationException("Managed runtime termination was not verified.");
        idleProfile = null;
        if (GamingMode) throw new InvalidOperationException("Turn off Gaming mode before generating images.");
        if (Interlocked.CompareExchange(ref imageBusy, 1, 0) != 0) throw new InvalidOperationException("An image is already being generated.");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token); imageCancellation = cancellation;
        try { starting?.Cancel(); } catch (ObjectDisposedException) { }
        bool entered = false;
        try
        {
            NotifyObservers(Changed); await gate.WaitAsync(cancellation.Token); entered = true;
            var priorId=ActiveProfile?.Id; await StopInternalAsync(); if(priorId is not null)RecordStop("native_image_swap",priorId,null);
            if (ManagedJobs && quarantined) throw new InvalidOperationException("Managed runtime termination was not verified.");
            if (GamingMode) throw new OperationCanceledException("Gaming mode enabled.");
            Compute = profile.Backend + " image engine";
            SetState("Imaging", "Text model unloaded. Generating an image; model starts are paused.");
            try { return await new ImageGenerator().GenerateAsync(profile, request, outputFolder, cancellation.Token, privatePrompt:ManagedJobs); }
            catch (ImageTerminationUnverifiedException) { if (ManagedJobs) QuarantineManagedRuntime(); throw; }
        }
        finally
        {
            imageCancellation = null; Interlocked.Exchange(ref imageBusy, 0);
            if (entered) { try { Compute = "Not running"; if (ManagedJobs && quarantined) SetState("Failed", "Image runtime exit not verified; managed jobs blocked."); else SetState("Stopped", "Image task finished. Press Start to return to text chat."); } finally { gate.Release(); } }
            else NotifyObservers(Changed);
        }
    }
}
