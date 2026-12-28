# RustyLlama v1.0.12

- Adds the verified gpt-oss-20b MXFP4 catalog model, pinned publisher revision and checksum, current runtime preference, and conservative GPU fit defaults.
- Adds opt-in managed local jobs, serialized native text/image ownership, bounded typed SDXL dispatch, and explicit Start/Stop/Restart on the exact selected owned Vulkan runtime.
- Strengthens local named-pipe identity, reviewed operation proposals, cancellation, Gaming Mode priority, no automatic retries and safe port recovery after verified cleanup. A busy or unclassifiable port still fails closed.
- Fixes title-bar exit and prevents display/telemetry observer failures from obstructing owned process shutdown.
- Requires verified private ACLs for native session key files, managed discovery and managed image prompts; refuses unsafe storage before writing private data. No private integrations, profiles, model weights or credentials ship with the app.

Managed operations are optional and disabled by default. Only cooperating same-user local clients are supported; this is not isolation from hostile same-user software. Actual GPU performance and model compatibility depend on the selected hardware and runtime.
