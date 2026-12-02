# RustyLlama local-model roadmap

Agreed delivery sequence:

1. **v0.2.3 — Ollama and guided GGUF setup:** per-PC loopback connections, installed-model discovery, explicit library pulls, trusted Hugging Face GGUF discovery pinned to publisher revision/size/SHA-256, local GGUF metadata inspection, verified runtime installation, configurable compute/context and a chat test before saving.
2. **v0.2.4 — LM Studio and custom local servers:** OpenAI-compatible local endpoint discovery, optional per-PC encrypted credentials, model tests, connection management and explicit capability/ownership boundaries.
3. **v0.3.0 — Model workflow:** resumable verified downloads, model comparisons, task presets and safe model storage management.

The managed llama.cpp/Vulkan path remains available throughout. External engine processes belong to their host applications; RustyLlama never terminates them. Cloud and local targets remain explicitly labeled. Automated tests use simulated servers; each user's GPU/runtime combination still requires an actual setup test.

Delivered in three source increments: guided Ollama/GGUF setup (v0.2.3), LM Studio/custom local APIs (v0.2.4), then the combined workflow release (v0.3.0). Follow-up development is paused after publishing v0.3.0 at the user's request.
