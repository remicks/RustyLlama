using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;

namespace RustyLlama;

public sealed record ManagedJobRequest(int Protocol, string Operation, string? ProfileId = null, ChatMessage[]? Messages = null,
    int? MaxTokens = null, string? Reasoning = null, int? TimeoutSeconds = null, long? ExpectedModelBytes = null, string? ExpectedModelType = null, string? RuntimeSha256 = null, long? ModelFileSize = null, long? ModelLastWriteTicks = null, string? HostInstance = null, string? RequestId = null, ManagedImageJobRequest? Image = null, ManagedStartRequest? Start = null, ManagedLifecycleRequest? Control = null);
public sealed record ManagedJobResponse(int Protocol, string Status, string? Error = null, string? Text = null,
    int? PromptTokens = null, int? CompletionTokens = null, double? TokensPerSecond = null, object? Runtime = null, ManagedImageJobReceipt? Image = null);

/// <summary>Fixed typed protocol, one request per app-owned same-user local pipe connection.
/// A disconnected client cancels its queue entry or active job. No arbitrary HTTP route or file access.</summary>
public sealed class ManagedJobPipe : IAsyncDisposable
{
    private const int FrameMax = 262144;
    private readonly ModelServer server;
    private readonly CancellationTokenSource stop = new();
    private readonly Task[] workers;
    public string Name { get; }
    public string Instance { get; } = Guid.NewGuid().ToString("N");
    private readonly HashSet<Guid> admitted = new();
    private bool Admit(ManagedJobRequest request)
    {
        if (request.HostInstance != Instance || !Guid.TryParseExact(request.RequestId,"N",out var id)) return false;
        lock (admitted) return admitted.Count < 4096 && admitted.Add(id);
    }
    internal static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 12 };
    public ManagedJobPipe(ModelServer server, ProfileStore store)
    {
        this.server = server;
        Name = "RustyLlama-Jobs-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(store.LocalFolder).ToUpperInvariant())))[..24];
        // Fixed worker cap bounds pending connections (and queued jobs).
        var first = CreatePipe(true); // Name squatting fails startup rather than trusting someone else's pipe.
        workers = Enumerable.Range(0, 8).Select(i => Task.Run(() => ServeAsync(i == 0 ? first : null))).ToArray();
    }

    // Same-user-only security descriptor (equivalent to PipeOptions.CurrentUserOnly),
    // plus kernel-enforced PIPE_REJECT_REMOTE_CLIENTS which the managed API does not expose.
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Length; public IntPtr Descriptor; public int InheritHandle; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out IntPtr descriptor, out uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipe(string path, uint openMode, uint pipeMode, uint maxInstances,
        uint outBufferSize, uint inBufferSize, uint timeout, ref SecurityAttributes attributes);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr pointer);

    // Windows .NET CurrentUserOnly compares the token's default Owner SID, not its User SID
    // (dotnet/runtime#123903). A connected client checks the actual pipe handle against User
    // before sending any data. The server's explicit owner and SID-only DACL remain unchanged.
    internal static void RequireCurrentUserPipeOwner(PipeStream pipe)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException("Current user SID unavailable.");
        var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        if (owner != user) throw new UnauthorizedAccessException("Pipe owner does not match the current user SID.");
    }

    private NamedPipeServerStream CreatePipe(bool firstInstance = false)
    {
        using var user = WindowsIdentity.GetCurrent();
        var sid = user.User?.Value ?? throw new InvalidOperationException("Missing current user SID.");
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor($"O:{sid}D:P(A;;GA;;;{sid})", 1, out var descriptor, out _))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var attrs = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            const uint duplex = 3, overlapped = 0x40000000, firstFlag = 0x00080000, rejectRemote = 8;
            var handle = CreateNamedPipe(@"\\.\pipe\" + Name, duplex | overlapped | (firstInstance ? firstFlag : 0),
                rejectRemote, 8, 65536, 65536, 0, ref attrs);
            if (handle.IsInvalid) { var error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new System.ComponentModel.Win32Exception(error); }
            try { return new NamedPipeServerStream(PipeDirection.InOut, true, false, handle); }
            catch { handle.Dispose(); throw; }
        }
        finally { LocalFree(descriptor); }
    }
    private async Task ServeAsync(NamedPipeServerStream? initial)
    {
        try
        {
            using var pipe = initial ?? CreatePipe();
            // Reuse each kernel pipe instance; never release/reacquire the name between jobs.
            while (!stop.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                try { await HandleAsync(pipe).ConfigureAwait(false); }
                finally { pipe.Disconnect(); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch
        {
            // A failed listener or reuse is terminal for the broker session. Do not reconnect
            // to a possibly replaced name. The app still has its own secure native queue.
            stop.Cancel();
        }
    }
    private async Task HandleAsync(Stream pipe)
    {
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        connection.CancelAfter(TimeSpan.FromSeconds(5));
        ManagedJobResponse result;
        try
        {
            var bytes = await ReadFrameAsync(pipe, connection.Token).ConfigureAwait(false);
            var strict = new UTF8Encoding(false,true).GetString(bytes);
            using var decoded = JsonDocument.Parse(strict, new JsonDocumentOptions { MaxDepth=12 });
            RejectDuplicateKeys(decoded.RootElement);
            var request = JsonSerializer.Deserialize<ManagedJobRequest>(strict, Wire) ?? throw new JsonException();
            if (request.Protocol != 1) throw new ArgumentException();
            connection.CancelAfter(TimeSpan.FromSeconds(request.Operation is "image" or "start" or "stop" or "restart"?Math.Clamp(request.TimeoutSeconds??120,30,600):Math.Clamp(request.TimeoutSeconds??120,15,180)));
            using var watch = CancellationTokenSource.CreateLinkedTokenSource(connection.Token);
            var disconnect = WatchDisconnectAsync(pipe, connection, watch.Token);
            try
            {
                result = request.Operation switch
                {
                    "status" when request.ProfileId is null && request.Messages is null && request.MaxTokens is null && request.Reasoning is null && request.ExpectedModelBytes is null && request.ExpectedModelType is null && request.RuntimeSha256 is null && request.ModelFileSize is null && request.ModelLastWriteTicks is null && request.HostInstance is null && request.RequestId is null && request.Image is null && request.Start is null && request.Control is null
                        => new(1, "ok", Runtime: server.BrokerStatus(connection.Token)),
                    "byte" when request.Image is null && request.Start is null && request.Control is null && Admit(request) => await server.RunBrokerByteAsync(request, connection.Token).ConfigureAwait(false),
                    "image" when request.Start is null && request.Control is null && Admit(request) => await server.RunBrokerImageAsync(request, connection.Token).ConfigureAwait(false),
                    "start" when request.Image is null && request.Control is null && Admit(request) => await server.RunBrokerStartAsync(request, connection.Token).ConfigureAwait(false),
                    "stop" or "restart" when request.Image is null && request.Start is null && Admit(request) => await server.RunBrokerLifecycleAsync(request,connection.Token).ConfigureAwait(false),
                    _ => new(1, "rejected", "INVALID_OPERATION")
                };
            }
            finally { watch.Cancel(); await disconnect.ConfigureAwait(false); }
            // Image broker already linearizes its final receipt under the lease. A timeout after
            // commit is unknown delivery if the client disappeared; do not overwrite a committed result.
            if(request.Operation is not ("image" or "start" or "stop" or "restart"))connection.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) { result = new(1, "cancelled", "JOB_CANCELLED_OR_TIMEOUT"); }
        catch (Exception)
        { result = new(1, "rejected", "JOB_REJECTED_OR_FAILED"); }
        // Never send raw exceptions, prompts, credentials or output in error receipts.
        try
        {
            using var output = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            output.CancelAfter(TimeSpan.FromSeconds(5));
            await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(result, Wire), output.Token).ConfigureAwait(false);
            // Windows Disconnect discards unread pipe output. Give the client a bounded
            // opportunity to consume the response and close; never reuse before that.
            await pipe.ReadAsync(new byte[1], output.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
    }
    private static void RejectDuplicateKeys(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in element.EnumerateObject())
            {
                if (!names.Add(p.Name)) throw new JsonException("Duplicate field.");
                RejectDuplicateKeys(p.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var value in element.EnumerateArray()) RejectDuplicateKeys(value);
    }
    private static async Task WatchDisconnectAsync(Stream pipe, CancellationTokenSource connection, CancellationToken token)
    {
        try { await pipe.ReadAsync(new byte[1], token).ConfigureAwait(false); connection.Cancel(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (IOException) { connection.Cancel(); }
    }
    public static async Task<byte[]> ReadFrameAsync(Stream input, CancellationToken token)
    {
        byte[] header = new byte[4]; await input.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int n = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (n < 1 || n > FrameMax) throw new IOException("Invalid broker frame length.");
        var bytes = new byte[n]; await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false); return bytes;
    }
    public static async Task WriteFrameAsync(Stream output, byte[] bytes, CancellationToken token)
    {
        if (bytes.Length < 1 || bytes.Length > FrameMax) throw new IOException("Invalid broker frame length.");
        byte[] header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await output.WriteAsync(header, token).ConfigureAwait(false); await output.WriteAsync(bytes, token).ConfigureAwait(false);
        await output.FlushAsync(token).ConfigureAwait(false);
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(45)).ConfigureAwait(false); stop.Dispose(); }
        catch (TimeoutException) { throw new InvalidOperationException("Managed broker did not drain; exit and inspect owned processes."); }
    }
}
