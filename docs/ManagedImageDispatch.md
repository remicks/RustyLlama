# Managed image dispatch

This is an optional local workflow in **Managed local jobs** mode. It does not change the native Images page's existing
manual behavior. Typed dispatch and native Images while managed mode is enabled require verified private local storage and exact protected temporary prompt handles; insecure storage refuses before generation. Legacy-direct native Images behavior is unchanged. The managed operation uses the existing saved SDXL Base 1.0/stable-diffusion.cpp Vulkan profile and the selected
managed llama.cpp Vulkan text profile. It never accepts an executable path, model path, output path, command line, URL,
cloud destination, automatic download or arbitrary runtime argument from a pipe client.

## Job and restoration policy

A single broker FIFO lease spans admission, old text-owner termination, image generation, exact PNG verification,
runtime cleanup, and any text restoration. If text was Ready when the lease began and was the exact selected saved
profile with verified local listener ownership, the broker may restore that exact Vulkan profile after successful
generation or ordinary render failure **only** if cleanup and the desired state are still confirmed.

Saved profile changes (including A→B→A), explicit start/stop, Gaming Mode and shutdown invalidate the monotonic
desired-state epoch. An observed external settings file change invalidates conservatively even if its visible contents
returned to the same configuration. Unrelated successful in-app settings saves with unchanged desired configuration
do not invalidate. The opaque text identity includes this epoch, preventing an old reviewed proposal from becoming
valid again after a visible profile returns. This is cooperation under the current Windows user, not a sandbox against
hostile software with the same identity that deliberately hides file changes.

- Previously stopped text stays stopped. Previously idle-unloaded exact text preserves its idle metadata, not a hidden start.
- Gaming Mode, explicit Stop, shutdown, cancellation, timeout or client disconnect never trigger a new restore after
  cancellation is observed. If cancellation interrupts a swap, text remains stopped; a later explicit start is needed.
  If a stop arrives while restoration is starting, the newly launched owned process is terminated and drained before
  releasing the lease. A caller losing a connection near completion must check actual status rather than retry.
- A valid image with failed/suppressed restoration is an incomplete workflow, not full success. No automatic CPU
  fallback, cloud fallback, raw API fallback, replay or retry.
- Unverified owned-runtime termination permanently poisons queue admission and invalidates queued work. The current owner
  retains its lease through cleanup; restart and process inspection are required, not admission of a newer GPU job.
  Managed cleanup retains the actual Windows Job Object handle through termination and queries ActiveProcesses=0,
  then verifies the owned root exited. A post-Start job attachment failure is treated as unverified. The trusted
  local executable is started before assignment to its job; a malicious runtime deliberately spawning a child during
  that pre-attachment interval is outside this trusted-runtime/current-user boundary.

The queue and named pipe retain the current-user SID-only ACL, kernel remote rejection, bounded strict JSON framing,
first-instance reservation, host PID/version proof and host-instance/request-ID replay protection. Maximum image
request lifetime is 30–600 seconds including queue, render and recovery; the native lease remains bounded to 15 minutes.

## Presets

| Preset ID | Dimensions | Steps |
|---|---:|---:|
| sdxl-draft-512 | 512×512 | 12 |
| sdxl-square-1024 | 1024×1024 | 20 |

An explicit nonnegative 32-bit seed and 1–4000 UTF-16-unit prompt are required. The prompt is inert local text passed via
a temporary prompt file, not a shell command. Runtime output is drained privately, metadata is disabled, and prompt
cleanup is checked. The saved profile must specify SDXL, Vulkan, sd-cli.exe and sd_xl_base_1.0.safetensors with no
alternate encoder/VAE components. Opaque identity fingerprints bind the exact saved profile, runtime executable hash
and model file size/mtime; they do not claim complete DLL-chain attestation or rehash all model weights per request.

## Wire contract (protocol 1, app host v1.0.8)

Use authenticated local status first, verifying exact trusted host/version/path/PID. The status response runtime object
contains imageDispatch:

    {"available":true,"selectedProfileId":"<32hex>","textIdentity":"<opaque 64hex>","imageIdentity":"<opaque 64hex>",
     "presets":[{"id":"sdxl-draft-512","width":512,"height":512,"steps":12},{"id":"sdxl-square-1024","width":1024,"height":1024,"steps":20}]}

Only dispatch an explicitly reviewed proposal bound to that current identity and the status-file host instance:

    {"protocol":1,"operation":"image","timeoutSeconds":120,"hostInstance":"<32hex>","requestId":"<fresh reviewed 32hex>",
     "image":{"presetId":"sdxl-draft-512","prompt":"A synthetic test scene","seed":42,
     "expectedSelectedProfileId":"<selected ID>","expectedTextIdentity":"<opaque hash>","expectedImageIdentity":"<opaque hash>"}}

All managed-text fields must be absent/null; unknown or duplicate JSON keys reject. The
ManagedJobClient supports image proposals with caller-supplied reviewed requestId/hostInstance, explicit
-ExpectedHostVersion 1.0.8 and -ExpectedHostSha256 (approved exact host executable hash). Set client timeout at
least five seconds longer than the requested lifetime, no more than 610 seconds. The client checks peer ownership
before transmitting and does not auto-retry.

### Result

- **image_completed:** valid verified PNG and restoration restored (exact prior Ready text profile) or not_needed
  (no prior Ready owner). Error null.
- **image_incomplete:** valid PNG but restoration suppressed, failed or quarantined; corresponding bounded
  error IMAGE_RESTORE_SUPPRESSED, IMAGE_RESTORE_FAILED, or IMAGE_RUNTIME_QUARANTINED. Do not claim full workflow.
- **rejected / cancelled:** no published output path/hash/size/dimensions. Optional safe image receipt may report
  cleanup/restoration state; absence means unknown/no final receipt, not success. No automatic retry.

The nested image receipt contains requestId, hostInstance, presetId, imageIdentity, outputId, outputRelativePath,
sha256, byteLength, width, height, seed, elapsedSeconds, priorTextProfileId, restoredTextProfileId, restoration.
The relative output path is exactly ManagedImages/<32lowerhex>/image.png, relative to the connection.json
folder (per-PC protected data). No absolute model/runtime path, endpoint, credential, prompt, raw runtime output,
or raw exception is returned. Full success with prior Ready requires prior/restored IDs equal to the expected
selected text profile. No prior Ready yields null prior/restored IDs and restoration not_needed.

Output must be an ordinary single-link file under the app-owned run directory; the verifier checks final Windows
handle path, PNG signature/chunks/CRC, allowed metadata-free format, exact dimensions, bounded complete unique
zlib scanlines and filters, full WPF pixel decode, size ≤16MiB and SHA-256. It repeats verification after recovery
before publishing the relative path. Independently verify the returned path, byte count, digest and PNG before
using or copying it. No output is automatically sent to third parties.

## Compatibility and stage gate

The managed has explicit allowlisted host versions. Recheck the trusted host executable hash and version after updates.
Use only explicitly approved local image jobs, and verify the returned ordinary PNG before use. Synthetic tests use
inert fake text/image executables; actual hardware, model fit and render compatibility require separate validation.


## Optional SDXL reference input (1.0.13)

Only the exact reviewed `master-1163-0915ceb` Vulkan runtime bundle (20 executable/DLL files and reviewed metadata/license/script files) is enabled for reference jobs. The capability exposes `referenceInput` only when the managed local reference inbox and saved SDXL profile are verified. Other image runtimes keep text-to-image support. The complete local runtime bundle (including executable, DLL, manifest, license and script files) is hash-pinned and held read-only through each reference run before text swap; unknown files and directories are refused. OS, Vulkan driver, and model weights are outside that PE manifest, and the existing model-profile identity checks remain.

The cooperating client stages an explicitly approved SHA-256-pinned ordinary PNG at `ManagedImageReferences/<sha256>.png` below the authenticated host's private local folder. The host creates the inbox; remote paths, URLs, linked/reparse files and untrusted ACLs are not accepted. Reference requests use `image.mode=img2img`, `referenceSha256`, `referenceByteLength`, and integer `strengthPercent` 20–60; legacy text requests omit these. Existing fixed presets and reviewed identity/request semantics are unchanged. Input limit: 16 MiB, 4096 per axis, 4,194,304 pixels; 8-bit RGB/RGBA noninterlaced PNG, CRC, exact zlib stream and full decoded pixels verified; arbitrary metadata is rejected. The broker snapshots approved bytes after obtaining the lease and before stopping the text owner, then copies them to a private run file, verifies its exact SHA again and holds it read-locked until owned process termination.

The runtime receives only an app-owned input filename via `--init-img` and bounded `--strength`, no raw controls. Successful receipts include the exact input SHA/length/strength and output SHA. The broker never deletes the client-approved inbox input. Private transient run duplicates are deleted through the verified same-file-ID handle after verified cleanup; uncertain termination retains the runtime and reference read handles for the host lifetime and quarantines managed work. No auto retry or hidden wake; Stop/Gaming/changed selection override restoration. This is ordinary SDXL img2img, not guaranteed face/style/identity preservation or arbitrary reference conditioning.
