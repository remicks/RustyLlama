# Managed local lifecycle control

The optional current-user broker supports typed status, Start, managed text, image, Stop and Restart. The packaged wrapper binds the exact reviewed 1.0.14 executable and hash. User/manual controls and Gaming Mode retain priority. Same-user local IPC is not a security boundary against hostile software running as the same Windows identity. No arbitrary process control or model path is accepted.

## Current capability matrix

- `status`: authenticated local metadata, no inference.
- `start`: explicitly reviewed exact Stopped/idle-snapshot selected Vulkan profile, uses the explicit Start contract.
- `byte`: typed managed text on the supported exact profile. `image`: typed bounded SDXL Vulkan with exact previous profile restoration; existing gates unchanged.
- `stop` / `restart`: new typed exact Ready owned Vulkan runtime, no hidden queue, no direct process kill from client. Uses the existing RustyLlama native host-controlled stop operation (which terminates and verifies only its owned Windows Job Object/runtime as required by existing lifecycle policy). Stop leaves it Stopped; Restart stops and starts exact same selected profile under one exclusive lease. No automatic retry, replay, fallback, or settings changes. This does not stop another user's process or an arbitrary external runtime.
- Gaming/owner manual Stop: takes priority, cancels pending restart/Start, holds lease until cleanup; no auto-resume. Existing hardware/Vulkan, port ownership and quarantine guards unchanged; no automatic CPU fallback and no inferred GPU headroom guarantee.
- App Exit: deliberately remains native user UI/tray maintenance only, not routine managed text control. A future separately authorized maintenance shutdown action would require its own app-level drain and approval policy. No broad host shutdown API exists.

## Protocol

Authenticated protocol 1 status `runtime.lifecycleControl={available,selectedProfileId,ownerIdentity,operations:["stop","restart"]}`. Availability needs idle managed Ready exact saved/current Vulkan llama.cpp owner, no Gaming, shutdown, image activity, active/queued jobs, invalid profile, or quarantine. The opaque identity incorporates saved profile, desired-state epoch, ordinary runtime executable hash/model metadata, and actual current owned process instance (PID/start-time digest). An idle unload/wake ABA invalidates old Ready owner proposals even if desired settings are unchanged. No PID or process timestamp is returned here. Status is only a snapshot, rechecked under the exclusive lease.

Typed request exactly:

```
{"protocol":1,"operation":"stop","hostInstance":"<authenticated 32hex>","requestId":"<new reviewed 32hex>","timeoutSeconds":300,
 "control":{"expectedSelectedProfileId":"<selected 32hex>","expectedOwnerIdentity":"<opaque 64hex>"}}
```

Use `operation:"restart"` only for explicitly authorized Restart. Other operation payloads must be absent/null; malformed, stale, duplicate, busy and path/exec/unknown keys are rejected. `TryEnter` refuses rather than queuing or interrupting unrelated managed jobs; existing owner manual controls have cancellation priority. The request consumes a new desired epoch before executing. Actual prior owned runtime must be confirmed drained before optional restart. Cancel/timeout/disconnect, Gaming or owner change suppress restart; if new runtime already launched, its exact cleanup is verified before lease release, or admission permanently quarantined. No auto-replay. At final receipt commit the owner, epoch, cancellation and current config are rechecked. A subsequent user action is separate, lost response is unknown; recheck status, never blindly retry.

`stop_completed` contains runtime `{requestId,hostInstance,profileId,state:"Stopped",cleanup:"verified"}`. `restart_completed` contains same binding/state Ready plus context and GPU compute. A safe rejected/cancelled enum is not proof of final state; authenticated status is required. Lifecycle diagnostics contain metadata-only prior stop reason `managed_explicit_stop` or `managed_explicit_restart`, exact request correlation, cleanup outcome, separate stop intent, and existing failure diagnostics; no prompt/path/credential/raw exception. Native Stop intent can override an in-flight managed restart and is recorded separately; a failed transport does not write a success receipt.

## Explicit client workflow (only after reviewed future install)

The package's `Invoke-ManagedLifecycle.ps1` accepts Capture or Execute and `-Action stop|restart`; it pins exact current host 1.0.14 SHA, process/pipe identity, ordinary local proposal directory and a single reviewed immutable proposal digest. Capture is read-only. Execute demands exact proposal SHA and fresh unchanged authenticated capability, writes exclusive attempt marker before dispatch. An attempt without receipt remains unknown/no retry; inspect fresh status. Use only a specifically authorized action; no standing permission is implied. The client cannot launch an absent host or execute arbitrary commands. Start remains `Invoke-ManagedStart.ps1`.

```powershell
$common=@{ExpectedHostExecutable='<exact approved installed exe>';ExpectedHostSha256='<approved 1.0.14 SHA>';StatusPath='<connection.json>';ProposalFile='<new ordinary local proposal.json>'}
& .\Invoke-ManagedLifecycle.ps1 @common -Mode Capture -Action restart
# After specific approval of the captured action/identity (not a generic implicit approval):
& .\Invoke-ManagedLifecycle.ps1 @common -Mode Execute -Action restart -ConfirmProposalSha256 '<reviewed proposal SHA>'
```

Use `-Action stop` in both commands to stop. Re-check authenticated status after result or uncertainty. A fresh new proposal requires explicit new intent; attempts are never replayed.

## QA and compatibility

Synthetic fixtures use isolated inert apphosts and fake model files with actual Windows same-user IPC and Job Objects.
Real hardware lifecycle and inference must be validated separately under explicit user authorization. Revalidate client
host identity after updates, keep user-specific integration files private, and never retry an uncertain delivery.
