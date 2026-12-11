# RustyLlama project instructions

- Keep updates to the third version component unless explicitly instructed otherwise.
- Releases are signed offline. The release workflow builds a **draft**; then run `./Sign-Release.ps1 -Version <x.y.z>` on the maintainer's PC. It checks the draft against the pushed commit and its checksums, signs `SHA256SUMS.txt` with the key in `%USERPROFILE%\.release-signing`, uploads `SHA256SUMS.txt.sig` and publishes (announce.yml then posts to Discord). Never copy the private key into the repository, GitHub secrets, logs or chat, and never replace the key: every installed copy trusts the public key in `RustyLlama.Core/UpdateSignature.cs`.
- Before coding, check the current local model endpoint and its /health status. Prefer Get-LocalModelStatus.ps1 and the live connection metadata; never assume an old port is still active.
- If the local model is unavailable, prompt the user to open RustyLlama and start the model. Honor explicit instructions to work without the local model.
- Use the reachable local model for suitable routine subtasks; review its output before applying changes. Do not send credentials or secrets to it.
- Preserve the working native llama.cpp Vulkan path. Never silently substitute CPU mode for a Vulkan profile.
- Never launch a terminal or default browser as part of the normal app flow. Keep chat in WebView2 and model processes hidden.
- Model servers must bind to loopback and use per-session API authentication. Never persist decrypted API keys or verbose private chat requests in logs.
- Only stop processes owned by this app. Preserve job-object cleanup on exit and crash.
- Keep RMPCS theme/font resources and their licenses intact.
- For changes to process management, authentication, or chat integration, run the relevant lifecycle/security tests. Use the real GPU integration test when its model/runtime is available.

- After every new version build, place a copy of the versioned portable ZIP in the user's Windows My Documents\RustyLlama folder. Resolve the actual per-user Documents location (including redirection); never hardcode an account name. Keep earlier versions and do not overwrite running installations or model files. Build-Release.ps1 does this for local Windows builds. CI/remote builds cannot write to the user's PC: transfer their ZIP to that folder when access is available, and clearly report when permissions prevent the copy. Never claim a local copy succeeded without checking it.
