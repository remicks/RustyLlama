using System.Security.Cryptography;
using System.Text;
namespace RustyLlama;

/// <summary>
/// Signed update checksums. Each release's SHA256SUMS.txt is signed offline on the maintainer's PC with an ECDSA P-256
/// key that never goes to GitHub (see Sign-Release.ps1), and the signature is published as SHA256SUMS.txt.sig.
/// The updater refuses a release whose checksum list doesn't verify against <see cref="PublicKey"/>, so taking over the
/// GitHub account or the release workflow isn't enough to push an update. The signed text names this repository and
/// the release tag, so a signature can't be reused for another release.
/// </summary>
public static class UpdateSignature
{
    public const string FileName = "SHA256SUMS.txt.sig";
    public const int MaximumBytes = 1024, MaximumSumsBytes = 65536;
    public const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEyfPxZrtkZyf7PgOlybAO8G3moCtp1hs4pZmQsUylaWNB+gJASTUB/yspQlXeTNOr1XAu1OSfHOSGh2P0jAlZdQ==";

    /// <summary>Must match Get-Payload in Sign-Release.ps1.</summary>
    public static byte[] Payload(string tag, byte[] sums) =>
        [.. Encoding.UTF8.GetBytes(UpdateService.Repository + " update signature v1\n" + tag + "\n"), .. sums];

    public static bool Verify(string tag, byte[] sums, string signature, string publicKey = PublicKey)
    {
        if (string.IsNullOrWhiteSpace(signature) || signature.Length > MaximumBytes || sums.Length > MaximumSumsBytes) return false;
        byte[] raw;
        try { raw = Convert.FromBase64String(signature.Trim()); }
        catch (FormatException) { return false; }
        if (raw.Length != 64) return false;
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        return key.KeySize == 256 && key.VerifyData(Payload(tag, sums), raw, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }
}
