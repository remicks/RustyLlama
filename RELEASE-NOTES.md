# RustyLlama v0.3.3

- **Engine dashboard:** managed profiles and external local connections in one place, with metadata-only availability checks, saved model and endpoint details, chat target selection, reconnect actions and safe connection removal. External hosts retain ownership of their services, model loading and GPU settings.
- **Hardware-aware text model advisor:** read Windows RAM and per-adapter dedicated VRAM, compare model/quantization and context estimates, and inspect local GGUFs before downloading. Estimates include broad overhead/headroom and are clearly provisional; no automatic downloads, settings changes, inference or CPU fallback.
- **Discoverability and accessibility:** dashboard/advisor entry points under Your models, Add models and guided setup; themed, scrollable dialogs with fixed close/cancel actions and named selectors.
- **Documentation:** reconcile stale version, resume and saved-chat descriptions. Context usage and inclusion preview is the next update.

Validation: simulated connection checks cover missing/remote/redirected/malformed servers and cancellation without generation calls. Advisor checks cover unknown capacities, large models, context growth and low available RAM. Windows hardware enumeration, Release build and isolated WPF/WebView UI validation are performed separately from real model/GPU compatibility tests.
