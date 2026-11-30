# RustyLlama

A lightweight Windows tray manager for local language models. Version **0.1.0**.

## First build

- Starts, stops, and restarts one local model at a time.
- Supports native llama.cpp and llamafile executables with external GGUF models.
- Includes embedded chat using Microsoft Edge WebView2; no default browser or terminal windows.
- Reuses Rusty's PC Toolkit's WPF controls, 19 accent presets, light/dark/system modes, custom accent colors, and 13 bundled font families.
- Provides model profiles, runtime logs, GPU offload verification, and optional sign-in startup.
- Keeps model servers on 127.0.0.1, authenticates the API, and confines chat content to local resources.
- Stops its managed model on exit. A Windows job object also cleans up model processes if the app crashes.

## Run

Extract the entire portable ZIP to a permanent folder and run **RustyLlama.exe**. A tray icon remains after the window closes. Double-click the tray icon to reopen it.

The first profile automatically looks for the existing Qwen setup under Documents\ChatGPT\Llama. If your installation is elsewhere, open **Models**, choose the runtime .exe and .gguf, save, and press **Start**.

Select the runtime's GPU device name (for example Vulkan0) in Models. Vulkan requires verified GPU layer offloading; it never silently switches the Vulkan profile to CPU. Select CPU or Auto explicitly if desired. Do not run the old command launcher at the same time: stop that instance first.

The model runtime and model weights are not bundled. This app does not download or execute new model runtimes automatically.

Requires Windows 10/11 x64 and the Microsoft Edge WebView2 Evergreen Runtime. The self-contained portable build includes .NET; the framework-dependent build requires .NET 10 Desktop Runtime. Closing the app window does not stop the model; use **Stop** or **Exit and stop model**.

## Local coding tools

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

- Chat responses are delivered when complete, with cancellation available. Token streaming, attachments, rich Markdown rendering, and model downloads are future work.
- Other compatible external GGUF models can be added as profiles. Only the existing Qwen/native Vulkan setup has been integration-tested for this initial build.
- No API key can protect against malicious software already running as the same Windows user.
- Theme/font resources are shared from RMPCS; changes are independent settings in RustyLlama.
- Local task offloading does not replace ChatGPT's planning/review usage or guarantee subscription savings.
