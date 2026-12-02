# RustyLlama v0.2.3

- Guided Ollama setup: official install link, loopback discovery, installed model selection, explicit library downloads and a short test before adding a chat target.
- Guided GGUF setup: inspect local metadata or discover single-file GGUFs from approved Hugging Face publishers; downloads pin revision, size and SHA-256. Select runtime, compute and context, then test before saving.
- External local chat shares saved conversations, text attachments, quick chat, performance history, tray and overlay telemetry. Token speed is shown when the engine supplies reliable completion metrics.
- Connections remain per-PC. Redirects, non-loopback endpoints and Ollama cloud aliases are rejected. External services stay user-managed. GPU compatibility is confirmed by the setup test rather than assumed.

Validation: simulated protocol, cloud-routing rejection, malformed/oversized/truncated responses, metadata pinning and GGUF parsing checks; application build. Real hardware setup still requires the explicit in-app test. NuGet audit could not refresh in the sandbox; CI repeats validation.
