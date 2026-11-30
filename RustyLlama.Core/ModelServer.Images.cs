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
        if (GamingMode) throw new InvalidOperationException("Turn off Gaming mode before generating images.");
        if (Interlocked.CompareExchange(ref imageBusy, 1, 0) != 0) throw new InvalidOperationException("An image is already being generated.");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token); imageCancellation = cancellation;
        try { starting?.Cancel(); } catch (ObjectDisposedException) { }
        bool entered = false;
        try
        {
            Changed?.Invoke(); await gate.WaitAsync(cancellation.Token); entered = true;
            await StopInternalAsync();
            if (GamingMode) throw new OperationCanceledException("Gaming mode enabled.");
            Compute = profile.Backend + " image engine";
            SetState("Imaging", "Text model unloaded. Generating an image; model starts are paused.");
            return await new ImageGenerator().GenerateAsync(profile, request, Path.Combine(store.Folder, "Images"), cancellation.Token);
        }
        finally
        {
            imageCancellation = null; Interlocked.Exchange(ref imageBusy, 0);
            if (entered) { try { Compute = "Not running"; SetState("Stopped", "Image task finished. Press Start to return to text chat."); } finally { gate.Release(); } }
            else Changed?.Invoke();
        }
    }
}
