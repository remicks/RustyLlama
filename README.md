# RustyLlama

A lightweight Windows tray manager for local language models. Version **0.1.3**.

## Features

- Starts, stops, and restarts one local model at a time.
- Supports native llama.cpp and llamafile executables with external GGUF models.
- Includes embedded chat using Microsoft Edge WebView2; no default browser or terminal windows.
- Reuses Rusty's PC Toolkit's WPF controls, 19 accent presets, light/dark/system modes, custom accent colors, and 13 bundled font families.
- Provides model profiles, runtime logs, GPU offload verification, and optional sign-in startup.
- Keeps model servers on 127.0.0.1, authenticates the API, and confines chat content to local resources.
- Stops its managed model on exit. A Windows job object also cleans up model processes if the app crashes.
- Custom llama application icon and theme-aware tray icon with model-state colors.
- Single-click tray show/hide; configurable startup, start in tray, minimize/close to tray, model autostart, notifications, exit confirmation, and window-size memory.
- Consistent themed backgrounds, text, controls, progress bars, and embedded chat.
- Official Qwen model catalog with cancellable downloads, pinned publisher revisions, exact sizes, GGUF checks, and SHA-256 verification before adding a profile.
- In-app and tray-hover generation speed, current token count, activity phase, and the last response's speed for both embedded chat and external coding clients.
- Streaming embedded chat with inert fenced code blocks, basic syntax highlighting, and copy-code buttons. Hiding to tray preserves drafts and lets an active response finish.
- Persistent Gaming mode stops only this app's owned runtime and blocks all model starts until explicitly disabled. Disabling it does not automatically load a model.
- Session-only performance history for the last 200 in-app requests, including model/runtime/context, outcome, token speed, time to first token, total elapsed time, and process RAM at completion. Clear it at any time; no prompts or replies are recorded in these measurements.

## Run

Extract the entire portable ZIP to a permanent folder and run **RustyLlama.exe**. Single-click the tray icon to show or hide the window; right-click for commands. **Settings** controls startup and tray behavior. Closing hides to tray by default; disabling that setting makes closing exit the app and stop its managed model.

The first profile automatically looks for the existing Qwen setup under Documents\ChatGPT\Llama. If your installation is elsewhere, open **Models**, choose the runtime .exe and .gguf, save, and press **Start**.

Select the runtime's GPU device name (for example Vulkan0) in Models. Vulkan requires verified GPU layer offloading; it never silently switches the Vulkan profile to CPU. Select CPU or Auto explicitly if desired. Do not run the old command launcher at the same time: stop that instance first.

The model runtime and model weights are not bundled. This app does not download or execute new model runtimes automatically.

Requires Windows 10/11 x64 and the Microsoft Edge WebView2 Evergreen Runtime. The self-contained portable build includes .NET; the framework-dependent build requires .NET 10 Desktop Runtime. Use **Stop** or **Exit and stop model** to release model resources. Automatic model startup is off by default.

**Gaming mode** is available in the sidebar and tray menu. Enabling it asks before interrupting a running model, releases its resources, and persists the pause across app restarts. It cannot stop independently launched servers. Turn it off, then press Start when you want the model again. This is a model-resource control; it does not detect games or change game/system settings.

The **Performance** page compares your in-app request measurements across model switches. First-token latency includes prompt/queue time; buffered runtimes show it as unavailable. Process RAM is not dedicated GPU VRAM and is measured at completion, not as a peak. Sampled/observed rates are labeled. External coding clients continue to update the live token display but are not included in request history. History and chat drafts stay in memory and clear on app exit.

## Get models

The **Get models** page includes official publisher links (with a copy button) and downloads these Q4_K_M GGUF files:

| Model | Download | Intended use |
| --- | --- | --- |
| [Qwen2.5-Coder 7B](https://huggingface.co/Qwen/Qwen2.5-Coder-7B-Instruct-GGUF) | 4.68 GB | Lighter coding option |
| [Qwen2.5-Coder 14B](https://huggingface.co/Qwen/Qwen2.5-Coder-14B-Instruct-GGUF) | 8.99 GB | Existing coding setup |
| [Qwen3 8B](https://huggingface.co/Qwen/Qwen3-8B-GGUF) | 5.03 GB | General chat and reasoning |

These are capacity-based recommendations for a Ryzen 7 9800X3D, Radeon RX 9070 XT with 16 GB VRAM, and 32 GB RAM at an 8192-token context. Only the existing 14B setup has been tested locally on the GPU. Driver/runtime support and actual memory use determine compatibility; the other catalog models have not been benchmarked on this PC. CPU mode is available but slower. Model licenses are Apache-2.0; review each publisher's model card.

Choose the download folder in Settings and save it before downloading. Downloads use trusted Hugging Face HTTPS hosts, verify publisher-pinned content, preserve existing files, and never start a model automatically. A native llama.cpp executable is reused from an existing profile when available; otherwise select one in Models. Other local GGUF files can still be added manually. Downloads currently restart after cancellation rather than resume.

## Local coding tools

### Token speed display

The status panel and tray hover show Idle, Processing prompt, Generating, or Speed unavailable. While generating, `tok/s (sampled)` is the change in generated tokens between approximately one-second observations, excluding initial prompt processing. The first observation establishes a baseline. `Last` uses the runtime's completed generation timing; if that is unavailable but a live rate was observed, the retained reading is explicitly marked sampled. Token counts use runtime tokens, not words or character estimates.

Monitoring covers all clients using this app's owned model server, including coding tools, without sending extra inference requests. It uses authenticated loopback GET /slots requests, a two-second timeout, bounded 64 KB responses, and cancellation on stop/restart. Numeric runtime timing lines are recognized without retaining verbose runtime output. Missing/unsupported telemetry is shown honestly; short requests may finish between samples and older runtimes may provide only final timing. Data resets when the managed model stops. Other standalone servers are not monitored. The display does not identify which external client submitted a request.

The implementation follows the [official llama.cpp server API](https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md). Runtime versions differ. Streaming is validated against the existing local Qwen/native Vulkan setup and simulated runtimes. Buffered JSON responses remain supported when a runtime ignores streaming; no duplicate request is sent automatically.

While RustyLlama is running, its current state is available at **%LOCALAPPDATA%\RustyLlama\connection.json**.

When state is Ready, this includes the loopback endpoint, a Windows DPAPI-encrypted per-session API key in protectedApiKey, model name, process ID, and verified compute mode. Check /health before using the API. Decode the base64 protectedApiKey and unprotect it using Windows ProtectedData with CurrentUser scope, then send an Authorization: Bearer header containing the result. Directory permissions are hardened to the current Windows user and SYSTEM where the filesystem permits; DPAPI also protects the key at rest. Do not commit connection metadata or log the decrypted key. Stop or app exit clears the protected key from the discovery file. After abnormal termination the file can be stale; always verify the live endpoint. This is readiness discovery, not an unattended agent or a remote control service.

Chat history is retained in app memory for the session, cleared on model restart, and not intentionally saved to disk. Runtime logs capture startup and lifecycle details, excluding verbose request/token output after readiness so private chat text is not copied into those logs. WebView2 maintains its normal local browser data directory. Replies are rendered as plain text to prevent generated HTML from executing. Messages and model output never execute commands or modify files.

## Build and check

Run these commands in PowerShell:

    dotnet restore RustyLlama.App/RustyLlama.App.csproj
    dotnet build RustyLlama.App/RustyLlama.App.csproj -c Release
    dotnet run --project RustyLlama.Tests -c Release
    .\Build-Release.ps1

Add -- --integration to the test command for a real GPU/model lifecycle and authenticated-chat check against the existing Qwen installation.

## Limitations

- Streaming includes cancellation and fenced code blocks. Full Markdown, attachments, and automatic code execution are not provided; model text and HTML remain inert.
- Other compatible external GGUF models can be added as profiles. Only the existing Qwen/native Vulkan setup has been integration-tested for this initial build.
- No API key can protect against malicious software already running as the same Windows user.
- Theme/font resources are shared from RMPCS; changes are independent settings in RustyLlama.
- Local task offloading does not replace ChatGPT's planning/review usage or guarantee subscription savings.
