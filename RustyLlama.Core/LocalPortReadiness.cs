using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace RustyLlama;

internal sealed class LocalPortUnavailableException(int port,bool cooldownExpired) : InvalidOperationException(
    cooldownExpired?$"Port {port} did not clear its previous local connection cooldown. Start again explicitly when available.":$"Port {port} is already in use. Choose a different port in Models.")
{ internal string Code=>cooldownExpired?"PORT_COOLDOWN_TIMEOUT":"PORT_UNAVAILABLE"; }

internal static class LocalPortReadiness
{
    internal static readonly TimeSpan CooldownLimit=TimeSpan.FromSeconds(240);
    internal enum PortTableState { UnknownOrBusy, Clear, TimeWaitOnly }
    internal static PortTableState Inspect(int port)
    {
        try
        {
            var ip=IPGlobalProperties.GetIPGlobalProperties();
            // Both address families. Never wait for a live listener or another connection state;
            // if the table is inaccessible/ambiguous, refuse. No owner adoption or OS setting change.
            if(ip.GetActiveTcpListeners().Any(e=>e.Port==port))return PortTableState.UnknownOrBusy;
            var connections=ip.GetActiveTcpConnections().Where(c=>c.LocalEndPoint.Port==port).ToArray();
            return connections.Length==0?PortTableState.Clear:connections.All(c=>c.State==TcpState.TimeWait)?PortTableState.TimeWaitOnly:PortTableState.UnknownOrBusy;
        }
        catch{return PortTableState.UnknownOrBusy;}
    }
    internal static bool NoListener(int port)
    {
        try{return !IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e=>e.Port==port);}catch{return false;}
    }
    internal static SocketError? NormalBind(int port)
    {
        var listener=new TcpListener(IPAddress.Loopback,port);
        try{listener.Start();return null;}
        catch(SocketException e){return e.SocketErrorCode;}
        finally{listener.Stop();}
    }
    // Tests use this same production loop with short deadlines. Polls only a non-mutating bind
    // before any runtime launch. A successful normal bind is mandatory; there is no socket reuse.
    internal static Task WaitAsync(int port,bool verifiedPreviousOwner,CancellationToken token,TimeSpan limit,Action? waiting=null) =>
        WaitCoreAsync(port,verifiedPreviousOwner,token,limit,NormalBind,Inspect,waiting);
    internal static async Task WaitCoreAsync(int port,bool verifiedPreviousOwner,CancellationToken token,TimeSpan limit,Func<int,SocketError?> bind,Func<int,PortTableState> inspect,Action? waiting=null)
    {
        var clock=Stopwatch.StartNew();bool announced=false;
        while(true)
        {
            token.ThrowIfCancellationRequested();
            if(!NoListener(port))throw new LocalPortUnavailableException(port,false);
            var error=bind(port);
            if(error is null)return;
            if(!verifiedPreviousOwner || error is not (SocketError.AddressAlreadyInUse or SocketError.AccessDenied))
                throw new LocalPortUnavailableException(port,false);
            var state=inspect(port);
            if(state==PortTableState.Clear && announced && bind(port) is null)return;
            if(state!=PortTableState.TimeWaitOnly)throw new LocalPortUnavailableException(port,false);
            if(clock.Elapsed>=limit)throw new LocalPortUnavailableException(port,true);
            if(!announced){waiting?.Invoke();announced=true;}
            var remaining=limit-clock.Elapsed;
            if(remaining<=TimeSpan.Zero)throw new LocalPortUnavailableException(port,true);
            await Task.Delay(remaining<TimeSpan.FromMilliseconds(250)?remaining:TimeSpan.FromMilliseconds(250),token).ConfigureAwait(false);
        }
    }
}
