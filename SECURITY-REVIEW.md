# RustyLlama 0.1.2 review

Reviewed 2026-11-30. This is an implementation review and focused regression check, not an independent security certification.

## 0.1.2 telemetry review

Authenticated loopback monitoring adds no listening port, proxy, inference request, or new runtime command-line flag. One cancellable sampler runs per owned model, approximately once per second, with a two-second request deadline and a 64 KB body limit. Sampling stops before process teardown and does not follow redirects. Unsupported telemetry remains unavailable instead of being reported as zero throughput. Runtime timings and chat response timings are numeric only; private stdout/stderr is still excluded from persisted logs after startup. Slot JSON is parsed transiently and never saved or passed to the UI; only phase/count/rate are retained. Some runtime versions include prompt text in this response, so it shares the existing authenticated local API trust boundary.

Regression checks cover both slot formats, task changes, prompt/generation distinction, invalid numeric/JSON values, completed timing precedence, legacy timings, reset, tooltip length, simulated external activity, authenticated embedded chat timings, stop/cleanup and private-log exclusion. Live GPU/runtime validation remains deferred by user instruction. Existing safeguards and limitations below continue to apply.

## Changes and safeguards

- Model downloads require HTTPS on approved Hugging Face hosts, validate every redirect, pin publisher commits, and verify exact size, GGUF magic and SHA-256. One streaming download is allowed at a time, with bounded buffers, network timeouts, free-space checks and cancellation. Unique temporary files are moved into place only after verification; existing files are never overwritten. Cleanup failures are reported.
- Downloaded weights are not executed or automatically loaded. Runtime executables remain explicitly chosen local software. Publisher verification establishes content identity, not freedom from every model/parser vulnerability.
- Existing loopback binding, per-session authentication, Windows DPAPI key protection, restrictive discovery-file permissions where supported, structured process arguments and owned-process cleanup remain in place. No administrator rights are requested.
- Stale callbacks from a previous model process cannot change the new process's state. Concurrent startup cancellation tolerates an already-disposed cancellation source. Settings write failures show an error instead of crashing.
- Chat bridge input validates JSON shape. History, API response buffering and log lines are bounded. Keys are redacted before logging; post-startup verbose runtime output is excluded from application logs. Model responses are displayed as text and do not execute commands.
- Hidden windows and non-log pages stop log polling. Download progress is throttled; hashes are computed while downloading. WebView chat resources are released while hidden. GPU/model autostart remains opt-in.
- Application and chat colors now follow the selected palette, including readable accent text. Tray icon handles are disposed when replaced.

## Validation

- 54 automated checks passed, including token telemetry parsing and simulated external requests, download integrity, trusted-host rejection, cancellation and concurrent downloads, preservation of existing files, settings/DPAPI handling, and simulated server authentication, chat, startup cancellation and process failure.
- Isolated UI-only checks passed for all 19 palettes in light and dark modes, themed headings/backgrounds, settings persistence, app/tray icons, single-click window toggling, minimize behavior and close-to-tray.
- Windows portable publish completed with no compilation warnings or errors.
- No local model was loaded for these update checks. Real inference/GPU tests were deliberately omitted at the user's request to keep gaming resources available.

## Remaining limits

- Only the previously tested Qwen2.5-Coder 14B native Vulkan setup has hardware evidence. Catalog 7B/8B compatibility is a memory-capacity estimate, not a benchmark or a guarantee.
- Download tests use controlled HTTP responses. Live multi-GB CDN transfers were not repeated in this environment. Cancelling requires a fresh transfer next time.
- The restricted test environment cannot fully validate normal-user NTFS permission hardening. DPAPI behavior was tested; malware running as the same Windows user remains outside this protection boundary.
- A fresh comprehensive dependency vulnerability-feed check and third-party penetration test were not performed. Keep WebView2, Windows, GPU drivers and the selected llama runtime updated.
- Bundled app binaries are unsigned. The application trusts the executable the user selects; it does not sandbox that runtime.
