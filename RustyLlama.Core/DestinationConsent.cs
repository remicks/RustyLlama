namespace RustyLlama;

// Identity remains in memory only; never use raw configuration values in logs or persist consent.
public sealed record ChatDestination(string Kind, string Identity, string Display)
{
    public bool IsRemote => Kind != "managed";
    public static ChatDestination Managed { get; } = new("managed", "", "the managed local model");
}

public sealed class DestinationConsent
{
    private ChatDestination? sentTo;
    public bool RequiresConsent(ChatDestination destination) => destination.IsRemote &&
        (sentTo is null || sentTo.Kind != destination.Kind || sentTo.Identity != destination.Identity);
    public static bool AllowsSavedContext(bool remote, bool explicitlyShared) => !remote || explicitlyShared;
    public void Record(ChatDestination destination) => sentTo = destination;
    public void Reset() => sentTo = null;
}
