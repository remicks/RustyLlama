# RustyLlama roadmap

Delivered: managed llama.cpp/llamafile text models, stable-diffusion.cpp images, guided Ollama/GGUF/LM Studio/local API setup, cloud chat, verified resumable downloads, comparisons, storage tools, projects/memory, reply controls, richer chat actions and idle unload.

Approved sequence:
1. **v0.3.3:** engine dashboard and hardware-aware text model advisor (published).
2. **v0.3.4:** context usage and inclusion preview with shared request budgeting, bounded project-reference reads and explicit estimates versus past backend-reported counts (published).
3. **v0.3.5:** signed update checksums: releases are built as drafts, signed offline with the RustyLlama release key and published; Install update refuses releases whose signature is missing or wrong (published).
4. **v0.3.6:** review fixes: chat data-loss and send bugs, resumable downloads, status-file and update-journal robustness, least-privilege release workflows (published).
5. **v0.3.7:** UI consistency: shared dialog layout, one Save for Settings, matching names and page titles, status colours, accessibility names, clearer setup wizard; fixes waking an idle-unloaded model (published).
6. **v0.3.8:** release workflow skips the extra run that publishing a draft starts; GitHub Actions updated to checkout 7.0.1, setup-dotnet 6.1.0 and upload-artifact 7.0.2 (published).
7. **v0.3.9:** review fixes: installer stability, faster chat search and streaming, opt-in preview updates, smaller releases, locked-down publishing (published).
8. **v0.5.0:** chat layout (folding model status and Options), pop-out chat window that docks to the screen edge, resizable navigation that never cuts off labels, rename/pin/export saved chats, custom task presets with /shortcuts, clipboard actions in the quick chat bar, Fluent icons in model lists, dialog fit checks; advanced llama.cpp options per model profile (GPU layers and automatic fit, flash attention, KV cache type, threads, MoE layers on the CPU, allowlisted extra arguments); every page fits sidebar mode; collapsible chat controls (published).

Recommended later work (not yet authorized for implementation): download manager and saved benchmark reports; selective backup/restore; persistent image gallery/batch jobs; project reference search/retrieval.

Security boundaries: loopback-only local endpoints, no inference during dashboard availability checks, no external service termination, explicit provider selection, encrypted per-PC credentials and publisher-pinned downloads. Hardware estimates never replace an explicit runtime test.
