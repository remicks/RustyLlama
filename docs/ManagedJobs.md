# Managed local jobs

This is an optional mode for the RustyLlama-owned local model and native image runtime. It is **off by default**.
In Settings → Model behavior, turn on **Managed local jobs (restart app to apply)**, Save, exit RustyLlama using its tray menu,
and reopen. Start the selected model normally. Close/reopen is mandatory in either direction so the previous raw key and
process are retired and a fresh session key is created.

## Managed versus legacy

- **Managed:** local native chat, benchmark, managed text jobs and native image generation acquire one FIFO owner.
  A manual text start/restart or idle unload is refused if a job owns or awaits the resource. Explicit Stop and Gaming
  Mode cancel the owning job, reject pending work, wait for owner cleanup, then stop the runtime. There is no automatic replay.
  An uncertain dispatched text cancellation terminates the app-owned runtime before admitting a later job.
  If termination cannot be verified within bounded cleanup time, managed work is blocked until app restart and process inspection.
- **Legacy direct:** compatible with existing authenticated localhost API clients.
  Discovery continues publishing its DPAPI-protected token. Other direct clients do **not** participate in the application job queue.
- Managed discovery publishes no endpoint or API token, but the backend is still loopback-only and authenticated.
  Managed discovery requires private local Windows ACLs; an unverifiable ACL refuses the host or blocks subsequent work. This is coordination for cooperating authenticated local applications, not a sandbox against hostile software already running
  with the same Windows identity. Do not expose the pipe or backend to another machine. Windows rejects remote pipe clients;
  the named pipe DACL allows only the current user SID. The typed client checks the connected handle owner against the actual current User SID (not the token default Owner), then verifies the expected server PID and process identity before writing any request. A runtime pin checks the executable file hash and model size/mtime, not a complete DLL-chain attestation. The client also checks its peer process ID against the trusted app path.
- Gaming Mode rejects work, rather than keeping hidden jobs queued until gaming ends. No automatic CPU fallback is introduced.
- Idle unload retains an exact saved profile snapshot. A subsequent supervised job may wake only that exact currently selected
  Vulkan llama.cpp profile; it may not start an arbitrary stopped, edited or different model. Native chat's idle wake also
  checks its exact snapshot. Native image work deliberately leaves text stopped when finished; start text again explicitly.
- Jobs are in memory only, with no persistent prompt queue. At most eight pipe connections, 16 job waiters and 15 minutes
  maximum native queue/active lease time. A managed text request has a caller-specified total deadline of 15–180 seconds, including
  waiting and preflight. Every completed managed text response is an unverified draft until its caller reviews it.

## PowerShell 7 client

Dot-source `scripts\ManagedJobClient.ps1` and call `Invoke-RustyLlamaManagedJob` with an in-memory request and
the trusted **exact executable path** of RustyLlama v1.0.14 and the exact per-user connection.json path. The following is
a status-only example (no model generation):

```powershell
. .\ManagedJobClient.ps1
Invoke-RustyLlamaManagedJob -Request @{protocol=1; operation='status'} `
  -ExpectedHostExecutable "$env:LOCALAPPDATA\Programs\RustyLlama\RustyLlama.exe" `
  -StatusPath "$env:LOCALAPPDATA\RustyLlama\connection.json"
```

The managed mode status/discovery may be inspected with `Get-LocalModelStatus.ps1`; the old -IncludeApiKey option
does not expose a managed backend key. A restricted Windows executor token may be denied by the SID-only pipe ACL even
under the same account. Use an appropriately authorized ordinary-user local process, not a broader pipe ACL or TCP proxy.

## Wire protocol 1

Local Windows named pipe path: `\\.\pipe\<brokerPipe>` from the managed discovery file. Same-user-only, no remote clients.
Client verifies actual server process ID and trusted executable before sending any private data.

Each connection accepts one request and returns one response, each framed as a four-byte unsigned little-endian payload
length (1–262144), followed by exactly that many bytes of strict UTF-8 JSON. No duplicate case-insensitive field keys,
unknown fields, route strings, arbitrary file paths, execution commands or follow-up request on the same pipe connection.
Incomplete request must finish within five seconds. Closing the pipe cancels the queued or active job.

- Status: `{"protocol":1,"operation":"status"}`.
- Managed text (stable wire operation `byte`): protocol=1, operation=byte, profileId (exact 32-character GUID of the selected gpt-oss MXFP4, llama.cpp Vulkan, 8K-context profile), messages (one system and one user),
  maxTokens 256–2200, reasoning low/medium, timeoutSeconds 15–180, expectedModelBytes and expectedModelType
  (`MXFP4 MoE`), runtimeSha256 (pinned SHA256), modelFileSize, modelLastWriteTicks, hostInstance (from discovery),
  requestId (fresh GUID). The PowerShell adapter generates hostInstance/requestId itself and refuses user-supplied IDs.
  The server rejects repeated admitted request IDs, up to 4096 per app session (restart needed when full),
  and rejects stale host instance IDs even when the same profile ID is restored.
- Response: protocol=1, status=ok/draft_unverified/rejected/cancelled, optional error code, optional runtime metadata
  or draft text/promptTokens/completionTokens/tokensPerSecond. No endpoint, authentication token or private exception dump.
  The client must not automatically retry a failure.
- A failed managed text response may expose an optional fixed `runtime.lifecycle.lastByteFailure.responseDetail`
  on a later authenticated status request. It is omitted for failures outside response interpretation. `FinishLength`
  means the runtime supplied a `length` finish reason; `FinishNotStop` means another non-stop reason. Other bounded
  labels identify the first failed shape, role, tool call, content, usage, accounting or timings check. `MalformedJson`
  denotes a completion body that could not be parsed, retaining the existing generation transport error and phase.
  The existing reason, phase, dispatch and cleanup fields are unchanged. No raw response, prompt, token counts,
  exception text or runtime-supplied labels are stored in this diagnostic. It is in-memory, session-local evidence,
  not a reason to relax validation, transfer a lease early, restart a runtime or retry a failed request.

Native tests use only simulated backend and public synthetic prompts. A real GPU/model test is a separate gate.
For the optional managed image operation, see ManagedImageDispatch.md. Host version gating is explicit; no automatic migration/fallback.
