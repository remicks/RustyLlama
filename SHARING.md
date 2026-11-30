# Sharing RustyLlama

Share the **versioned portable ZIP**, not your working folder or app-data directory. It includes the app, .NET, fonts/licenses, documentation and local-status helper. It does not include models, inference runtimes, settings, connection keys, chats or generated images.

Friends need Windows 10/11 x64, WebView2 Evergreen Runtime for chat, a trusted llama.cpp runtime for text and optionally a current stable-diffusion.cpp runtime for images. They must extract each runtime's complete ZIP and choose the executable in the app. Runtime DLLs and prerequisites vary by release; use official instructions if launching fails. No GitHub/Hugging Face password or shared access token should be embedded in this app or a distribution.

Each Windows user receives separate LocalAppData settings and keys; model downloads default to that user's Documents/RustyLlama/Models. Start with a small text model at 4K context and 512×512 images. Test each friend's GPU/driver support; developer hardware benchmarks are not compatibility guarantees. CPU mode is available explicitly. Only the inference processes owned by that app instance are stopped on exit, cancellation, Gaming mode or model switching.

Read model cards/licenses before use or redistribution. Community GGUF conversions identify a distributor distinct from the original model creator. SDXL's license differs from Apache/MIT models. Model weights and third-party runtime binaries are deliberately not redistributed in the portable ZIP.

The GitHub repository/release channel is private. A friend receiving the ZIP does not gain repository access. Update checks may therefore be unavailable; distribute verified newer ZIPs manually until an accessible signed channel is established. SHA-256 checksums do not replace publisher signatures. In-app staging never runs an update; signed-package verification and rollback are required before automatic installation is enabled.

Before broader distribution: review the current security notes, test on clean Windows installations and multiple GPUs, audit/update runtime dependencies, establish publisher signing and a supported update channel, and keep clear license notices. These are release-readiness tasks, not features claimed to be complete by this build.
