# Managed explicit Start

The optional current-user local broker can start only the exact selected saved Vulkan text profile after explicit review. No implicit Start or fallback. Current packaged wrapper binds the approved 1.0.14 host and SHA-256. See ManagedPortRecovery.md for the bounded cooldown and explicit recovery behavior.

## Contract

Authenticated protocol 1 `status` returns `runtime.startControl {available,selectedProfileId,textIdentity}`. Availability requires the host managed mode, Stopped with no live text owner/active profile, exact saved selected llama.cpp Vulkan profile, no Gaming/shutdown/quarantine/image busy/active or queued jobs. An existing idle-unloaded snapshot must still match that exact profile. No executable/model paths, commands or credential are returned. The identity binds desired state epoch, saved profile, ordinary runtime executable hash and model metadata. Same Windows user is the trust boundary; this does not attest all DLLs or hash huge weights on every request.

The `start` request contains ONLY protocol, operation, timeoutSeconds (30–600 including startup), exact current hostInstance, new reviewed requestId GUID, and `start:{expectedSelectedProfileId,expectedTextIdentity}`. Other operation fields must be absent/null. ID replay/stale host, changed profile or epoch (including observed A→B→A), changed file identity, unsupported acceleration/runtime, Gaming, quarantine, non-Stopped or busy state refuse. Start uses the same exclusive owner gate, never queues behind another job, does not alter preferences or launch another RustyLlama instance. The exact owned runtime starts under lease with explicit Vulkan device; no CPU/raw/cloud fallback or inference. Cancellation/disconnect/Gaming/explicit Stop/desired state changes during start drain only the new owned process before lease transfer. A final guarded commit linearizes the receipt; a later explicit Stop is subsequent user intent, lost delivery is unknown and no automatic replay. Unverified cleanup blocks further managed jobs until restart/process inspection.

`start_completed` includes runtime `{requestId,hostInstance,profileId,state:"Ready",context,compute}`. Rejected/cancelled carry bounded safe code only. A fresh authenticated read-only status independently verifies readiness. Use a new proposal only after explicitly approved new intent, never retry uncertain delivery.

## Client workflow

In the public package, `scripts/Invoke-ManagedStart.ps1` requires exact installed 1.0.14 host SHA and expected executable/status paths; uses the same verified current-user pipe PID, host version/hash/path/start-time proof, no arbitrary raw API. Capture only when stopped. Explicit Start needs matching reviewed exact proposal SHA and creates exclusive durable attempt marker before dispatch. A completed/failed result is metadata only. Attempt without receipt is unknown/no retry; read authenticated status. Use a unique local proposal filename in an ordinary authorized directory, not an existing file. No settings change.

```powershell
$common = @{ ExpectedHostExecutable='<exact installed 1.0.14 exe>'; ExpectedHostSha256='<reviewed exact 64hex>'; StatusPath='<current connection.json>'; ProposalFile='<new local proposal.json>' }
& .\scripts\Invoke-ManagedStart.ps1 @common -Mode Capture
# Review profile and proposal digest; only after explicit approval:
& .\scripts\Invoke-ManagedStart.ps1 @common -Mode Start -ConfirmProposalSha256 '<reviewed proposal SHA256>'
```

## Metadata-only diagnostics

`runtime.lifecycle` and managed `connection.json.lifecycle` retain at most the latest stop origin, stop intent and managed-text failure record for this host session. A later runtime restart retains history in this session; no unbounded event log, no durable cross-host audit claim. Reasons include explicit_stop, gaming, shutdown, runtime_exit, idle_unload, explicit_restart, image_swap/native_image_swap, managed_byte_failed_after_dispatch, managed_chat_failed, start_cancelled/start_failed or managed_start_suppressed. Stop intent is separate from actual cleanup caller so explicit Stop racing a managed-text cancellation is not misrepresented. Stop metadata: reason/profile ID/optional managed request ID/UTC/cleanup verified or unverified. Failure: request ID/phase/code/dispatched flag/UTC/cleanup. No prompt, answer, key, endpoint, raw exception, command line, username or file path. Identity/preflight and budget refusal before dispatch keep a healthy owner. Post-dispatch transport, identity and response validation errors retain existing conservative terminate/drain, including an incomplete/truncated completion; no auto-replay or successful receipt. Successful later managed text work does not erase the last failed diagnostic. runtime output after readiness is intentionally suppressed for privacy.

## Compatibility and limits

The typed client checks the explicitly approved host executable path, version, SHA-256 and peer PID. Revalidate after
updates. No automatic replay, raw fallback, private profile files or third-party remote agent authorization are provided.
Synthetic tests use inert fixtures; real GPU startup and model compatibility require separate explicit testing.
