# RustyLlama

## Purpose

Build a lightweight Windows system-tray app for managing local LLMs, with an integrated chat window and a visual design consistent with Rusty's PC Toolkit (RMPCS).

## Tray and model management

- Provide tray controls to start, stop, restart, open chat, and exit.
- Support both llamafile and native Windows llama.cpp runtimes.
- Start with the existing Qwen2.5-Coder-14B-Instruct Q4_K_M model and the working native llama.cpp Vulkan configuration.
- Allow additional models through profiles that specify the executable, GGUF model file, GPU settings, context size, and port.
- Run one model at a time by default to avoid exhausting GPU memory.
- Show stopped, loading, ready, and failed states, plus verified GPU or CPU information.
- Include an optional setting to start the tray app with Windows. Load a model only when requested by default.
- Treat model downloading and automatic updates as later features.

## Integrated chat

- House the local chat interface inside RustyLlama using Microsoft Edge WebView2.
- Open chat in an app window from the tray, without opening the default browser.
- Create the chat window only when needed to keep idle resource use low.
- Closing the chat window returns to the tray and leaves the model running; provide an explicit Stop Model action to release its memory.
- Include a model selector and loading/error status in the app.
- Match the embedded chat to the selected app theme, with separate chat customization where necessary.

## Background process handling

- Launch model servers as hidden background processes.
- Do not show separate Command Prompt or PowerShell windows.
- Capture server output in an in-app Logs panel.
- Handle start, stop, restart, status, and errors inside RustyLlama.
- Define explicit app-exit behavior so managed model processes are not accidentally left running.

## RMPCS visual consistency

- Pull the current RMPCS source when implementation begins.
- Reuse its actual styling resources rather than approximating them from screenshots.
- Match its themes, fonts, colors, sidebar styling, buttons, and toggles.
- Make RustyLlama feel like a companion app to Rusty's PC Toolkit.
- Keep theme and font selection consistent across RustyLlama's controls and embedded chat wherever practical.

## Platform and security

- Target Windows with C#/.NET; choose the final UI framework after inspecting current RMPCS styling resources.
- Run without administrator access.
- Bind model servers to loopback/local host only.
- Keep the tray app lightweight and avoid loading models until needed.
- Preserve the working GPU configuration and verify actual layer offloading before reporting GPU acceleration.
- Keep any Vulkan overlay workarounds scoped to the app's child processes, without changing system-wide settings.

## Reference GPU path

- The native llama.cpp Vulkan build is the established working path. A 14B Q4_K_M coding model (Qwen2.5-Coder-14B-Instruct) has been verified with every layer offloaded to a 16 GB GPU at 8K context.
- llamafile 0.10.6 has crashed during Vulkan device detection on some systems; keep native llama.cpp as the default.
- Default server settings: an 8192-token context, one parallel slot, loopback binding and a dynamically selected port.

## Coding workflow integration

- Provide a consistent local status/discovery mechanism so coding assistants can discover the current model endpoint and check readiness.
- Before coding tasks, check whether the local model is reachable; if unavailable, prompt the user to launch it unless the user explicitly requests work without the local LLM.
- Use the local model for suitable routine subtasks such as boilerplate, documentation, test suggestions, build-log summaries, and small isolated change proposals.
- Review local model output before applying changes, especially for security-sensitive work and releases.
- Local offloading does not replace ChatGPT's own planning/review usage or guarantee subscription-usage savings.

## Delivery scope

These are agreed design requirements, not a claim that the tray application has already been implemented. Build the first version around the existing working model, with additional model profiles supported from the beginning.
