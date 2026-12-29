using System.Security.Cryptography;

namespace RustyLlama;

/// <summary>One status response, never a mutation authorization or a cache across requests.
/// Hash each exact executable path once, holding its ordinary verified read handle with
/// FileShare.Read until the response is assembled. Recheck path, handle and metadata before
/// reuse. All mutation preflights still take their own fresh full file identities.</summary>
internal sealed class StatusRuntimeProofs : IDisposable
{
    internal readonly record struct Stamp(long Length,long WriteTicks,long CreatedTicks);
    private sealed record Proof(Stream Input,Stamp FileStamp,string Sha256);
    private readonly Dictionary<string,Proof> proofs = new(StringComparer.Ordinal);
    private readonly Func<string,(Stream Input,Stamp FileStamp)> open;
    private readonly Func<string,Stream,Stamp> recheck;
    private bool disposed;
    internal CancellationToken Cancellation { get; }

    internal StatusRuntimeProofs(CancellationToken cancellation) : this(cancellation,OpenVerified,RecheckVerified) { }
    // Internal deterministic test seam. Production always uses the checked file handles below.
    internal StatusRuntimeProofs(CancellationToken cancellation,Func<string,(Stream Input,Stamp FileStamp)> open,
        Func<string,Stream,Stamp> recheck)
    { Cancellation=cancellation;this.open=open;this.recheck=recheck; }

    internal object Identity(string path)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        Cancellation.ThrowIfCancellationRequested();
        if(!proofs.TryGetValue(path,out var proof))
        {
            var (input,stamp)=open(path);
            try
            {
                Cancellation.ThrowIfCancellationRequested();
                var hash=Hash(input,Cancellation);
                if(recheck(path,input)!=stamp)throw new IOException("Runtime changed during status proof.");
                Cancellation.ThrowIfCancellationRequested();
                proof=new(input,stamp,hash);
                proofs.Add(path,proof);
            }
            catch { input.Dispose();throw; }
        }
        else if(recheck(path,proof.Input)!=proof.FileStamp)
            throw new IOException("Runtime changed during status proof.");
        Cancellation.ThrowIfCancellationRequested();
        // Preserve the exact serialized file-identity shape and digest used by mutation paths.
        return new { length=proof.FileStamp.Length,writeTicks=proof.FileStamp.WriteTicks,sha256=proof.Sha256 };
    }

    private static string Hash(Stream input,CancellationToken token)
    {
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[64*1024];
        while(true)
        {
            token.ThrowIfCancellationRequested();
            int n=input.Read(buffer,0,buffer.Length);
            token.ThrowIfCancellationRequested();
            if(n==0)break;
            digest.AppendData(buffer,0,n);
        }
        return Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
    }

    private static Stamp ReadStamp(string path)
    {
        var info=ManagedPngVerifier.CheckOrdinaryFile(path);
        return new(info.Length,info.LastWriteTimeUtc.Ticks,info.CreationTimeUtc.Ticks);
    }
    private static (Stream,Stamp) OpenVerified(string path)
    {
        var stamp=ReadStamp(path);
        var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            if(RecheckVerified(path,input)!=stamp)throw new IOException("Runtime changed before status proof.");
            return(input,stamp);
        }
        catch { input.Dispose();throw; }
    }
    private static Stamp RecheckVerified(string path,Stream input)
    {
        if(input is not FileStream file)throw new IOException("Runtime handle unavailable.");
        ManagedPngVerifier.CheckFinalHandle(file.SafeFileHandle,path);
        var stamp=ReadStamp(path);
        if(file.Length!=stamp.Length)throw new IOException("Runtime handle length changed.");
        return stamp;
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        foreach(var proof in proofs.Values)proof.Input.Dispose();
        proofs.Clear();
    }
}
