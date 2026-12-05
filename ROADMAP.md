# RustyLlama roadmap

Delivered: managed llama.cpp/llamafile text models, stable-diffusion.cpp images, guided Ollama/GGUF/LM Studio/local API setup, cloud chat, verified resumable downloads, comparisons, storage tools, projects/memory, reply controls, richer chat actions and idle unload.

Approved sequence:
1. **v0.3.3:** engine dashboard and hardware-aware text model advisor (published).
2. **v0.3.4:** context usage and inclusion preview with shared request budgeting, bounded project-reference reads and explicit estimates versus past backend-reported counts (implemented and validated; publication follows CI).

Recommended later work (not yet authorized for implementation): download manager and saved benchmark reports; selective backup/restore and chat export; persistent image gallery/batch jobs; project reference search/retrieval.

Security boundaries: loopback-only local endpoints, no inference during dashboard availability checks, no external service termination, explicit provider selection, encrypted per-PC credentials and publisher-pinned downloads. Hardware estimates never replace an explicit runtime test.
