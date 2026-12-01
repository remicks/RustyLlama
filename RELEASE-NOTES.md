# RustyLlama v0.1.11

- Fixed tray token speed and counts for short external local-model requests, including ChatGPT +local tasks.
- Improved portable copy safety: cancellation restores existing app files and settings, and matching-size models are verified by SHA-256 before reuse.
- Hardened portable path validation to prevent relative paths escaping into similarly named sibling folders.

Release announcements now post this short summary to Discord after successful publication, with automatic mentions disabled.

Validation: 142 local automated checks passed with registry/shortcut installation tests explicitly skipped in the restricted environment. Real llama.cpp completion timings were verified. GitHub Actions runs the complete suite before publishing. The local dependency vulnerability query was blocked by environment permissions.
