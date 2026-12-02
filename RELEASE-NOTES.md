# RustyLlama v0.3.0

- **Guided local engines:** Ollama, LM Studio and custom local OpenAI-compatible chat servers join the managed llama.cpp/llamafile path. Discover installed models, test chat before adding a target, and remove connections without stopping their host services. Optional tokens use per-PC Windows encryption.
- **Guided GGUF import:** inspect local metadata or discover single-file GGUFs from approved Hugging Face publishers. Downloads pin revision, size and SHA-256. Choose runtime, compute and context and run a test before saving a profile.
- **Resumable model downloads:** completed parallel chunks can survive cancellation. Retry the same model to rehash/reuse intact parts; every finished model still requires the full publisher SHA-256. Cross-instance locks prevent competing writers. Small files and servers without range support restart normally.
- **Model comparisons:** run the same prompt sequentially on two local models and compare response samples, time, reported token speed and available process RAM. External host GPU/context settings remain under your control.
- **Task presets:** balanced chat, coding and reasoning instructions apply to new chat requests; the image workflow opens the existing image studio. Presets never silently change providers or load an image model as a chat model.
- **Model storage:** inventory downloaded weights, check duplicates by content hash, delete explicitly selected unreferenced files, and discard retained downloads. Linked folders/files and files outside the managed folder are rejected.
- **Consistent UI and telemetry:** themed setup tabs, shared chat targets, quick chat, tray/overlay state and session performance measurements. Unsupported compute/decode metrics are marked unavailable.

Security boundaries: local connections are restricted to HTTP 127.0.0.1 with no redirects, URL credentials or LAN endpoints. Ollama cloud aliases are rejected before sending chat. Other local hosts can themselves proxy requests, so their privacy settings must be checked. External services are never terminated or unloaded by RustyLlama. New engine support is text/code chat; image generation continues through stable-diffusion.cpp.

Validation: simulated local protocols, bounded streaming, cloud-alias rejection, encrypted credential handling, pinned model metadata, GGUF parsing, download resume/corruption/locking, storage reference/path checks, build and UI validation. Tests never use a real model or a billed cloud API. Actual GPU compatibility is confirmed by the user's explicit setup test.
