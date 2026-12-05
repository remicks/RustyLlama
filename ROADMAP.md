# RustyLlama roadmap

Delivered: managed llama.cpp/llamafile text models, stable-diffusion.cpp images, guided Ollama/GGUF/LM Studio/local API setup, cloud chat, verified resumable downloads, comparisons, storage tools, projects/memory, reply controls, richer chat actions and idle unload.

Approved sequence:
1. **v0.3.3:** engine dashboard and hardware-aware text model advisor (implemented and validated; release publication follows CI).
2. **v0.3.4:** context usage and inclusion preview; share budgeting logic with actual requests and distinguish estimates from measured counts.

Recommended later work (not yet authorized for implementation): download manager and saved benchmark reports; selective backup/restore and chat export; persistent image gallery/batch jobs; project reference search/retrieval.

Security boundaries: loopback-only local endpoints, no inference during dashboard availability checks, no external service termination, explicit provider selection, encrypted per-PC credentials and publisher-pinned downloads. Hardware estimates never replace an explicit runtime test.
