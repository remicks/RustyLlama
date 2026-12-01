# RustyLlama v0.1.14

- The Images page now shows when no image runtime is installed and installs it in one click: Install image runtime downloads the official stable-diffusion.cpp build (Vulkan 31 MB, or CPU 19 MB) and sets it up.
- Pressing Generate image without a runtime offers to install it first instead of stopping with an error.
- After downloading an image model from Get models, RustyLlama points you to Install image runtime when one is still needed.

Previously, image models could be downloaded but there was no in-app way to get the runtime that generates images except the setup wizard. The runtime is checked against a pinned SHA-256 hash before use and installed per user; an Install / repair button next to the runtime path reinstalls it for the chosen compute.

Validation: all application checks and the isolated WPF/WebView UI tests passed locally, including the new image runtime prompts. GitHub Actions repeats the complete checks before publishing this release.
