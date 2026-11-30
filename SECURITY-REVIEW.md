# RustyLlama 0.1.3 review

Reviewed 2026-11-30. This is an implementation review and focused regression check, not an independent security certification.

## Changes and safeguards

- Streaming uses authenticated loopback requests with a five-minute deadline and cancellation. SSE input is bounded to 4 MB per response, 64 KB per line and 256 KB per event; generated text is capped at 1 MB. Fragmented UTF-8, CRLF, multiline events and end markers are handled. Truncated streams fail visibly. A buffered JSON response remains supported without an automatic retry that would duplicate inference.
- Code blocks and basic highlighting use DOM text nodes only. Generated HTML, scripts and language labels cannot execute; there is no Markdown HTML parser or remote script/CDN. Copy code requires a user click and a validated local WebView bridge message. Navigation, permissions, downloads and external resources remain blocked.
- Hiding to tray releases the WebView without cancelling the request. Draft and partial response state stay in memory and are restored on reopen. Rejected context/length checks preserve drafts. Request session checks prevent an old generation from modifying a restarted conversation.
- Gaming mode persists in settings, blocks starts at both UI and core boundaries, interrupts startup or active requests, and stops only the runtime owned by this app. Disabling it does not autostart a model. Enabling it while a model runs asks before interrupting work. It does not affect independently launched servers or game/system settings.
- Performance history is a session-only queue capped at 200 in-app requests. It records model/runtime/context, outcome and numeric timings/memory only, with a Clear action. It never stores prompts, replies, API keys or error bodies. Process working-set RAM is measured at completion and clearly distinguished from VRAM; unavailable measurements are not invented. External clients retain live speed monitoring but are not added to request history.
- Existing safeguards remain: loopback-only servers, random per-session authentication, DPAPI-protected discovery keys, restrictive directory permissions where supported, structured hidden process arguments and job-object cleanup of owned processes. Verbose runtime output is excluded from logs after startup; keys are redacted and log lines/history are bounded.
- Downloads remain pinned to official publisher revisions and SHA-256/size/GGUF checks, with per-redirect HTTPS host validation, timeouts, cancellation and no overwrite of existing files. Downloaded models never start automatically.

## Validation

- 71 automated checks cover streaming, malformed/truncated/oversized events, cancellation, bounded performance history, Gaming mode persistence/start blocking/startup interruption, lifecycle/authentication, telemetry, settings/DPAPI and verified downloads.
- Isolated WPF/WebView checks passed across all 19 palettes in light and dark modes, including tray/window behavior, rejected drafts, streamed completion while hidden, restore on reopen, inert HTML/code rendering, code-copy controls, performance rows and Gaming mode. This uses a simulated backend and does not load a model.
- Live streaming through the existing Qwen 14B/native Vulkan server passed with 172 SSE events, approximately 64 generated tokens/second, and approximately 0.33 seconds to first token. The existing server was preserved; a second GPU model was not loaded.
- Windows Release build/publish completed without compiler warnings or errors. Repository changes are checked for whitespace errors before packaging.

## Remaining limits

- Live metrics vary by workload and runtime version. Performance RAM is neither GPU VRAM nor peak memory; request history covers in-app requests only. History and drafts clear on app exit.
- Only the existing Qwen/native Vulkan setup has hardware evidence. Other catalog models are capacity estimates, not hardware benchmarks. Live multi-GB CDN downloads were not repeated; controlled transfer tests cover integrity/failure cases. Cancelled downloads restart next time.
- The restricted test environment cannot fully validate normal-user NTFS permission hardening. DPAPI behavior was tested; malware running as the same Windows user remains outside this protection boundary.
- A fresh comprehensive dependency vulnerability-feed check and independent penetration test were not performed. Keep WebView2, Windows, GPU drivers and the selected runtime updated.
- Binaries are unsigned. The app trusts the executable the user selects and does not sandbox that runtime. The app never executes generated commands or changes source files on a model's behalf.
