# RustyLlama v0.2.4

- Guided LM Studio and custom local OpenAI-compatible connections, model discovery and explicit chat test before saving.
- Optional server credentials encrypted with Windows DPAPI in per-PC connection storage. No cloud key reuse, credentials in URLs, redirects or LAN endpoints.
- Shared streaming chat and token counts; unavailable decode speed and compute are labeled rather than estimated. External hosts own GPU/context configuration and service lifetime.
- Remove saved connections without deleting models or stopping other applications.

Validation: bounded SSE parsing, required completion marker, token usage, loopback credential handling and plaintext serialization prevention checks. Real host privacy/GPU settings remain user-controlled.
