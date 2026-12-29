using System.Security.Cryptography;
using System.Text.Json;
using RustyLlama;

internal static class ManagedStatusProofTests
{
    private sealed class Source
    {
        internal byte[] Content = Enumerable.Range(0,190000).Select(i=>(byte)(i%251)).ToArray();
        internal StatusRuntimeProofs.Stamp Stamp = new(190000,123,456);
        internal int Opens,Closed,Checks,Bytes;
        internal Action? OnRead,OnCheck;
        internal StatusRuntimeProofs NewScope(CancellationToken token=default) => new(token,Open,Recheck);
        private (Stream,StatusRuntimeProofs.Stamp) Open(string path)
        {
            Interlocked.Increment(ref Opens);
            return(new CountingStream(Content.ToArray(),this),Stamp);
        }
        private StatusRuntimeProofs.Stamp Recheck(string path,Stream stream)
        { Interlocked.Increment(ref Checks);OnCheck?.Invoke();return Stamp; }
        private sealed class CountingStream(byte[] data,Source owner) : MemoryStream(data,false)
        {
            private bool disposed;
            public override int Read(byte[] buffer,int offset,int count)
            { int n=base.Read(buffer,offset,count);Interlocked.Add(ref owner.Bytes,n);owner.OnRead?.Invoke();return n; }
            protected override void Dispose(bool disposing)
            { if(disposing&&!disposed){disposed=true;Interlocked.Increment(ref owner.Closed);}base.Dispose(disposing); }
        }
    }
    private static string Serialize(object value)=>JsonSerializer.Serialize(value);
    private static string Reference(Source source)=>Serialize(new {length=source.Stamp.Length,writeTicks=source.Stamp.WriteTicks,
        sha256=Convert.ToHexString(SHA256.HashData(source.Content)).ToLowerInvariant()});
    private static bool Reject<T>(Action action) where T:Exception {try{action();return false;}catch(T){return true;}}

    internal static async Task RunAsync(Action<bool,string> check)
    {
        var source=new Source();string before=Reference(source);
        using(var scope=source.NewScope())
        {
            check(Serialize(scope.Identity("text.exe"))==before,"Status SHA and exact serialized length/writeTicks/sha256 shape match fresh SHA256.HashData");
            for(int i=0;i<2;i++)check(Serialize(scope.Identity("text.exe"))==before,"Repeated text capability has byte-identical proof #"+i);
            check(source.Opens==1&&source.Bytes==source.Content.Length&&source.Checks==3,"Three text proof requests hash once and recheck each use");
            check(source.Closed==0,"Verified handle held across status capabilities");
            check(Serialize(scope.Identity("image.exe"))==before&&source.Opens==2,"Distinct executable paths cannot alias one proof even with identical bytes");
            check(source.Bytes==2*source.Content.Length,"Image and text each read exactly once");
        }
        check(source.Closed==2,"All verified handles released at response end");
        source.Content[0]^=0xFF;
        using(var next=source.NewScope())check(Serialize(next.Identity("text.exe"))==Reference(source)&&Reference(source)!=before&&source.Opens==3,
            "Next response rehashes even same-size and same-stamp content replacement");
        check(source.Closed==3,"Second status scope closes its distinct handle");
        var changed=new Source();using(var scope=changed.NewScope())
        {
            _=scope.Identity("text.exe");changed.Stamp=changed.Stamp with{CreatedTicks=457};
            check(Reject<IOException>(()=>scope.Identity("text.exe"))&&changed.Opens==1,"Creation stamp mismatch refuses reuse without a second or stale hash");
        }
        check(changed.Closed==1,"Refused reuse still closes held handle");
        changed=new Source();changed.OnRead=()=>changed.Stamp=changed.Stamp with{WriteTicks=124};
        using(var scope=changed.NewScope())check(Reject<IOException>(()=>scope.Identity("text.exe"))&&changed.Closed==1,"Metadata change during hash fails closed and releases handle");
        changed=new Source();using(var scope=changed.NewScope())
        {
            _=scope.Identity("text.exe");changed.OnCheck=()=>throw new IOException("synthetic path changed");
            check(Reject<IOException>(()=>scope.Identity("text.exe")),"Path/handle revalidation failure refuses cached status hint");
        }
        check(changed.Closed==1,"Refused path recheck releases handle at scope end");
        using(var cancelled=new CancellationTokenSource())
        {
            cancelled.Cancel();source=new Source();using var scope=source.NewScope(cancelled.Token);
            check(Reject<OperationCanceledException>(()=>scope.Identity("text.exe"))&&source.Opens==0,"Pre-cancelled status never opens a runtime");
        }
        using(var cancelled=new CancellationTokenSource())
        {
            source=new Source{OnRead=cancelled.Cancel};using var scope=source.NewScope(cancelled.Token);
            check(Reject<OperationCanceledException>(()=>scope.Identity("text.exe"))&&source.Bytes>0&&source.Bytes<source.Content.Length&&source.Closed==1,
                "Cancellation during streaming SHA stops before reading whole runtime and closes handle");
        }
        using(var cancelled=new CancellationTokenSource())
        {
            source=new Source{OnCheck=cancelled.Cancel};using var scope=source.NewScope(cancelled.Token);
            check(Reject<OperationCanceledException>(()=>scope.Identity("text.exe"))&&source.Closed==1,"Cancellation after hash but before proof publication discards and closes it");
        }
        using(var cancelled=new CancellationTokenSource())
        {
            source=new Source();using var scope=source.NewScope(cancelled.Token);_=scope.Identity("text.exe");cancelled.Cancel();
            int prior=source.Checks;check(Reject<OperationCanceledException>(()=>scope.Identity("text.exe"))&&source.Checks==prior,"Cancelled reuse exits before metadata recheck");
        }
        source=new Source();var parallelSource=source;var start=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls=Enumerable.Range(0,8).Select(async i=>
        {
            await start.Task;
            using var scope=parallelSource.NewScope();
            string a=Serialize(scope.Identity("text.exe"));string b=Serialize(scope.Identity("image.exe"));
            string c=Serialize(scope.Identity("text.exe"));return a==b&&b==c&&c==Reference(parallelSource);
        }).ToArray();start.SetResult();
        check((await Task.WhenAll(calls)).All(x=>x),"Eight concurrent independent status scopes return compatible exact proofs");
        check(source.Opens==16&&source.Closed==16&&source.Bytes==16*source.Content.Length&&source.Checks==24,
            "Eight status workers: 16 full hashes, not 24 (Ready) or 32 (Stopped); no cross-request cache or leaked handles");
        using(var cancelled=new CancellationTokenSource())
        {
            source=new Source();var unaffected=source;var other=new Source{OnRead=cancelled.Cancel};
            var task=Task.Run(()=>{using var s=unaffected.NewScope();return Serialize(s.Identity("text.exe"))==Reference(unaffected);});
            using var declined=other.NewScope(cancelled.Token);
            check(Reject<OperationCanceledException>(()=>declined.Identity("text.exe"))&&await task&&other.Closed==1&&source.Closed==1,
                "Cancellation of one request never cancels or corrupts its parallel neighbor");
        }
        var closed=new Source().NewScope();closed.Dispose();closed.Dispose();
        check(Reject<ObjectDisposedException>(()=>closed.Identity("text.exe")),"Disposed status proof cannot be reused or resurrected");
    }
}
