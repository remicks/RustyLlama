# RustyLlama v0.1.12

- Faster large-model downloads with four parallel connections, automatic single-connection fallback, and measured speed and estimated time remaining.
- Added the app icon beside the RustyLlama name and the two-line tagline: "Bad Decisions." / "Great AI management."
- Preserved pinned source checks, strict byte-range validation, full SHA-256 verification, safe cancellation, and cleanup of failed transfers.

Large files use parallel transfers when the source supports HTTP byte ranges. Final verification reads the assembled model before adding it. Actual speed gains depend on the source, internet connection and disk; cross-session resume is not implemented.

Validation: 157 local automated checks passed with registry/shortcut tests explicitly skipped in the restricted environment. A small live Qwen download confirmed byte-range support. The header was rendered and checked in dark and light mode. GitHub Actions runs the full suite and Discord announcement checks before publishing. The local dependency vulnerability query remains blocked by environment permissions.
