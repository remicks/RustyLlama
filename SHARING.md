# Sharing RustyLlama

Share the **setup EXE** or the **versioned portable ZIP** from the releases page, not your working folder or app-data directory. Both include the app, .NET, fonts/licenses, documentation and local-status helper. Neither includes models, inference runtimes, settings, connection keys, chats or generated images.

Friends need Windows 10/11 x64. The installer and the first-run setup wizard download the official llama.cpp and stable-diffusion.cpp runtimes (pinned SHA-256) and, if missing, Microsoft WebView2 (Microsoft-signed), so nothing has to be fetched by hand. Runtime DLLs and driver prerequisites vary by GPU; if a runtime fails to start, try the Vulkan or CPU build, or follow the runtime's official instructions. No GitHub/Hugging Face password or shared access token should be embedded in this app or a distribution.

Each Windows user receives separate LocalAppData settings and keys; model downloads default to that user's Documents/RustyLlama/Models. Start with a small text model at 4K context and 512×512 images. Test each friend's GPU/driver support; developer hardware benchmarks are not compatibility guarantees. CPU mode is available explicitly. Only the inference processes owned by that app instance are stopped on exit, cancellation, Gaming mode or model switching.

Read model cards/licenses before use or redistribution. Community GGUF conversions identify a distributor distinct from the original model creator. SDXL's license differs from Apache/MIT models. Model weights and third-party runtime binaries are deliberately not redistributed in the portable ZIP or setup EXE; they are downloaded from their publishers on request.

Releases are published on the public GitHub repository, so anyone with the portable ZIP can check for and install updates from the Updates page. Installs verify each ZIP against its release checksum and keep the previous version for rollback. Releases are not publisher-signed; SHA-256 checksums do not replace publisher signatures.

Before broader distribution: review the current security notes, test on clean Windows installations and multiple GPUs, audit/update runtime dependencies, establish publisher signing, and keep clear license notices. These are release-readiness tasks, not features claimed to be complete by this build.
