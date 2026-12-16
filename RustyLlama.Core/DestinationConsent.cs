using System.Security.Cryptography;
using System.Text.Json;
namespace RustyLlama;

/// <summary>Where a chat request goes. <see cref="Identity"/> names the destination without any secret, so project rules can keep it;
/// <see cref="Credential"/> only tells when the saved key or credential changed, and stays in memory: never use raw configuration values in logs or persist consent.</summary>
public sealed record ChatDestination(string Kind, string Identity, string Display, string Credential = "")
{
    /// <summary>Marks identities that hold no key or credential. Rules saved before this format are migrated once (see <see cref="ProjectDestinationPolicy"/>).</summary>
    public const string StablePrefix = "v2:";
    public bool IsRemote => Kind != "managed";
    public static ChatDestination Managed { get; } = new("managed", "", "the managed local model");
    /// <summary>A destination identity from non-secret parts only (provider or engine, its id, endpoint and model).</summary>
    public static string StableIdentity(params string?[] parts) => StablePrefix + Hash(parts);
    /// <summary>The identity format of RustyLlama 1.0.0 and earlier, which also hashed the API key or the encrypted credential. Only used to recognise old project rules.</summary>
    public static string LegacyIdentity(params string?[] parts) => Hash(parts);
    private static string Hash(string?[] parts) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)));
}

public sealed class DestinationConsent
{
    private ChatDestination? sentTo;
    public bool RequiresConsent(ChatDestination destination) => destination.IsRemote &&
        (sentTo is null || sentTo.Kind != destination.Kind || sentTo.Identity != destination.Identity || sentTo.Credential != destination.Credential);
    public static bool AllowsSavedContext(bool remote, bool explicitlyShared) => !remote || explicitlyShared;
    public void Record(ChatDestination destination) => sentTo = destination;
    public void Reset() => sentTo = null;
}
