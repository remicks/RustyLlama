namespace RustyLlama;

// All calls are serialized on the window dispatcher; awaited IO may run off that dispatcher.
public sealed class UpdateMutationGate
{
    public bool Busy { get; private set; }
    public bool CanCancel { get; private set; }

    public bool TryBegin(bool cancellable)
    {
        if (Busy) return false;
        Busy = true; CanCancel = cancellable;
        return true;
    }

    public void BeginCommit() => CanCancel = false;
    public void End() { CanCancel = false; Busy = false; }
}
