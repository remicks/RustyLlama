using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
namespace RustyLlama;

public sealed partial class ModelServer
{
    private readonly TokenTelemetry telemetry = new();
    private CancellationTokenSource? monitoring;
    private Task? monitorTask;
    public TokenSnapshot Tokens => telemetry.Snapshot;
    public event Action? TelemetryChanged;
    // A presentation observer is never a lifecycle participant. One failing observer must not
    // terminate monitor polling, block another observer, or prevent owned process cleanup.
    private static void NotifyObservers(Action? handlers)
    {
        if (handlers is null) return;
        foreach (Action observer in handlers.GetInvocationList())
            try { observer(); } catch { /* UI observation is best effort; never log observer exception text. */ }
    }
    private async Task MonitorAsync(string endpoint, string key, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint + "/slots");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    telemetry.Unavailable(); NotifyObservers(TelemetryChanged);
                    if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) return;
                }
                else
                {
                    await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                    using var bytes = new MemoryStream();
                    var buffer = new byte[4096];
                    int count;
                    while ((count = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                    {
                        if (bytes.Length + count > 65536) throw new JsonException("Oversized telemetry.");
                        bytes.Write(buffer, 0, count);
                    }
                    telemetry.ObserveSlots(Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length), Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
                    if (telemetry.Snapshot.Phase is "Generating" or "Processing prompt") LastUsedUtc = DateTime.UtcNow; // other apps' requests count as use
                    NotifyObservers(TelemetryChanged);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException)
            {
                if (token.IsCancellationRequested) return;
                telemetry.Unavailable(); NotifyObservers(TelemetryChanged);
            }
            try { await Task.Delay(1000, token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    }
    private async Task StopMonitoringAsync()
    {
        var cancellation = monitoring; var task = monitorTask;
        monitoring = null; monitorTask = null;
        try
        {
            try { cancellation?.Cancel(); } catch { /* Observer/cancellation failure must not prevent owner cleanup. */ }
            if (task is not null)
                try { await task.ConfigureAwait(false); } catch { /* A faulted optional monitor cannot obstruct Stop. */ }
        }
        finally { cancellation?.Dispose(); }
    }
}
