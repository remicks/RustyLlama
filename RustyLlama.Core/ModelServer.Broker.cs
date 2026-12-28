using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

namespace RustyLlama;
public sealed partial class ModelServer
{
    private static void ValidateBytePinFiles(ModelProfile profile, ManagedJobRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var file = new FileInfo(profile.Model);
        if (file.Length != request.ModelFileSize || file.LastWriteTimeUtc.Ticks != request.ModelLastWriteTicks ||
            file.Attributes.HasFlag(FileAttributes.ReparsePoint) || File.GetAttributes(profile.Executable).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("Byte pin file identity changed.");
        using var runtime = File.OpenRead(profile.Executable);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(runtime)), request.RuntimeSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Byte runtime hash changed.");
        token.ThrowIfCancellationRequested();
    }
    internal object BrokerStatus()
    {
        var s = Jobs.Snapshot;
        var p = ActiveProfile ?? idleProfile;
        return new { mode = "managed", profileId = p?.Id, profileName = p?.Name, context = p?.Context,
            compute = Compute, state = State, gamingMode = GamingMode, active = s.Active, queued = s.Queued,
            idleWake = idleProfile is not null, imageDispatch=ImageDispatchStatus(), startControl=StartControlStatus(), lifecycleControl=ReadyLifecycleStatus(),
            lifecycle=LifecycleDiagnostics() };
    }
    internal async Task<ManagedJobResponse> RunBrokerByteAsync(ManagedJobRequest request, CancellationToken token)
    {
        if (!ManagedJobs || GamingMode) return new(1, "rejected", "MANAGED_MODE_OR_GAMING");
        if (request.ProfileId is not { Length: 32 } id || !Guid.TryParseExact(id, "N", out _) ||
            request.MaxTokens is not (>= 256 and <= 2200) || request.Reasoning is not ("low" or "medium") ||
            request.TimeoutSeconds is not (>= 15 and <= 180) || request.ExpectedModelBytes is not > 0 || request.ExpectedModelType != "MXFP4 MoE" || request.RuntimeSha256 is not { Length: 64 } || !request.RuntimeSha256.All(Uri.IsHexDigit) ||
            request.ModelFileSize is not > 0 || request.ModelLastWriteTicks is not > 0 ||
            request.Messages is not [{ Role: "system", Content: not null }, { Role: "user", Content: not null }] messages ||
            messages.Any(m => string.IsNullOrWhiteSpace(m.Content)) || messages.Sum(m => m.Content.Length) > 60000)
            return new(1, "rejected", "INVALID_BYTE_REQUEST");
        using var lease = await Jobs.EnterAsync("Byte", token).ConfigureAwait(false);
        lease.Token.ThrowIfCancellationRequested();
        // Resolve only the exact existing active or idle-unloaded profile. No external executable/path input.
        ModelProfile profile; try { profile=await EnsureBrokerProfileAsync(id,request,lease.Token).ConfigureAwait(false); } catch(OperationCanceledException) { RecordByteFailure(request,"BYTE_CANCELLED","profile_preflight",false); throw; } catch { RecordByteFailure(request,"BYTE_PROFILE_PREFLIGHT_FAILED","profile_preflight",false); return new(1,"rejected","BYTE_PROFILE_PREFLIGHT_FAILED"); }
        var identity = ProfileIdentity(profile); var owner = process; var endpoint = Endpoint; var key = apiKey;
        if (profile.Runtime != "llama.cpp" || profile.Acceleration != "Vulkan" || profile.Context != 8192)
            return new(1, "rejected", "BYTE_REQUIRES_EXPLICIT_VULKAN");
        void CheckIdentity()
        {
            lease.Token.ThrowIfCancellationRequested();
            var prefs = store.Load();
            if (endpoint != $"http://127.0.0.1:{profile.Port}" || prefs.GamingMode || prefs.SelectedId != id || owner is not { HasExited: false } || !OwnedLoopbackListener.IsExclusive(profile.Port, owner.Id) || GamingMode || !ReferenceEquals(owner, process) || !IsReady || Endpoint != endpoint || apiKey != key ||
                ActiveProfile is not { } active || ProfileIdentity(active) != identity ||
                prefs.Profiles.Count(p => p.Id == id && ProfileIdentity(p) == identity) != 1)
                throw new InvalidOperationException("Byte profile identity changed.");
        }
        async Task<JsonDocument> Send(string route, object? body = null)
        {
            CheckIdentity();
            using var req = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, endpoint + route);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            if (body is not null) req.Content = new StringContent(JsonSerializer.Serialize(body, ManagedJobPipe.Wire), Encoding.UTF8, "application/json");
            using var reply = await http.SendAsync(req, lease.Token).ConfigureAwait(false);
            reply.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await reply.Content.ReadAsByteArrayAsync(lease.Token).ConfigureAwait(false));
        }
        LastUsedUtc = DateTime.UtcNow;
        bool dispatched = false;
        string phase="runtime_preflight";
        ManagedJobResponse Reject(string error) { RecordByteFailure(request,error,phase,dispatched); return new(1,"rejected",error); }
        try
        {
            using var health = await Send("/health");
            using var models = await Send("/v1/models");
            using var slots = await Send("/slots");
            var list = models.RootElement.GetProperty("data");
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength()!=1)
                return Reject("BYTE_RUNTIME_IDENTITY_OR_SLOT");
            var model = list[0]; var meta = model.GetProperty("meta");
            if (health.RootElement.GetProperty("status").GetString() != "ok" ||
                !string.Equals(model.GetProperty("id").GetString(), profile.Model, StringComparison.OrdinalIgnoreCase) ||
                meta.GetProperty("n_ctx").GetInt32() != profile.Context || meta.GetProperty("size").GetInt64() != request.ExpectedModelBytes ||
                meta.GetProperty("ftype").GetString() != request.ExpectedModelType || slots.RootElement.GetArrayLength() != 1 ||
                slots.RootElement[0].GetProperty("is_processing").ValueKind != JsonValueKind.False ||
                slots.RootElement[0].GetProperty("n_ctx").GetInt32() != profile.Context)
                return Reject("BYTE_RUNTIME_IDENTITY_OR_SLOT");
            phase="template_tokenization";
            var kwargs = new { reasoning_effort = request.Reasoning };
            using var template = await Send("/apply-template", new { messages, chat_template_kwargs = kwargs });
            var prompt = template.RootElement.GetProperty("prompt").GetString();
            if (string.IsNullOrEmpty(prompt) || Encoding.UTF8.GetByteCount(prompt) > 131072) throw new JsonException();
            using var tok = await Send("/tokenize", new { content = prompt, add_special = false, parse_special = true });
            var tokens = tok.RootElement.GetProperty("tokens");
            if (tokens.ValueKind != JsonValueKind.Array || tokens.EnumerateArray().Any(v => !v.TryGetInt32(out _))) throw new JsonException();
            int n = tokens.GetArrayLength(), limit = request.MaxTokens.Value;
            if (n <= 0 || (long)n + limit + 128 > profile.Context) return Reject("TOKEN_BUDGET");
            CheckIdentity(); ValidateBytePinFiles(profile, request, lease.Token); dispatched = true; phase="generation_transport";
            using var generated = await Send("/v1/chat/completions", new { model = profile.Model, messages, temperature = 0.1,
                seed = 42, reasoning_effort = request.Reasoning, chat_template_kwargs = kwargs, max_tokens = limit, stream = false, cache_prompt = false });
            phase="generation_identity"; CheckIdentity(); ValidateBytePinFiles(profile, request, lease.Token);
            phase="response_validation"; var r = generated.RootElement; var choices = r.GetProperty("choices");
            if (choices.GetArrayLength() != 1 || choices[0].GetProperty("finish_reason").GetString() != "stop")
                throw new JsonException("Incomplete generation.");
            var message = choices[0].GetProperty("message");
            if (message.GetProperty("role").GetString() != "assistant" || message.TryGetProperty("tool_calls", out _)) throw new JsonException();
            var output = message.GetProperty("content").GetString();
            var usage = r.GetProperty("usage"); int input = usage.GetProperty("prompt_tokens").GetInt32(), completion = usage.GetProperty("completion_tokens").GetInt32();
            if (string.IsNullOrWhiteSpace(output) || Encoding.UTF8.GetByteCount(output) > 65536 || output.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) ||
                input <= 0 || Math.Abs((long)input - n) > 16 || completion < 1 || completion > limit || (long)input + completion > profile.Context) throw new JsonException();
            double? rate = null;
            if (r.TryGetProperty("timings", out var timings) && timings.TryGetProperty("predicted_per_second", out var speed) &&
                speed.TryGetDouble(out var v) && double.IsFinite(v) && v > 0) rate = v;
            return new(1, "draft_unverified", Text: output, PromptTokens: input, CompletionTokens: completion, TokensPerSecond: rate);
        }
        catch(Exception ex)
        {
            // Once generation may have been dispatched its termination is uncertain; kill our
            // own process under the lease, never hand the GPU to the next job early.
            if (dispatched) await QuarantineFailedJobAsync(request.RequestId).ConfigureAwait(false);
            string error=ex is OperationCanceledException?"BYTE_CANCELLED":phase switch { "runtime_preflight"=>"BYTE_RUNTIME_PREFLIGHT_FAILED", "template_tokenization"=>"BYTE_TOKENIZATION_FAILED", "generation_transport"=>"BYTE_GENERATION_TRANSPORT_FAILED", "generation_identity"=>"BYTE_GENERATION_IDENTITY_FAILED", _=>"BYTE_RESPONSE_VALIDATION_FAILED" };
            RecordByteFailure(request,error,phase,dispatched);
            if(ex is OperationCanceledException)throw;
            return new(1,"rejected",error);
        }
        finally { LastUsedUtc = DateTime.UtcNow; }
    }
}
