<p align="center"><img src="docs/media/cover.png" alt="RustyLlama — local AI, under your control. Bad Decisions. Great AI management." width="100%"></p>

<p align="center">
  <a href="https://github.com/remicks/RustyLlama/releases/latest"><strong>Download latest</strong></a> ·
  <a href="#meet-your-local-ai-workbench">Features</a> ·
  <a href="#first-run">Getting started</a> ·
  <a href="#security-and-privacy">Security</a> ·
  <a href="https://github.com/remicks/DegenHub">DegenHub</a>
</p>
<p align="center">
  <a href="https://github.com/remicks/RustyLlama/actions/workflows/build.yml"><img src="https://github.com/remicks/RustyLlama/actions/workflows/build.yml/badge.svg" alt="Build status"></a>
  <a href="LICENSE">GPL-3.0</a> · Windows x64 · Self-contained .NET
</p>

# RustyLlama

**Your local AI workbench, with room for the occasional bad decision.** Manage trusted model runtimes, chat with local models, explore image generation, and keep control of what is running on your machine. Cloud and external connections are optional, not a fallback for managed local work.

## Download

Current release: **[v1.0.14](https://github.com/remicks/RustyLlama/releases/tag/v1.0.14)**.

| Pick your package | What you get |
| --- | --- |
| [Setup EXE](https://github.com/remicks/RustyLlama/releases/download/v1.0.14/RustyLlama-Setup-1.0.14-x64.exe) | Per-user install, no administrator rights; optional runtime setup |
| [Portable ZIP](https://github.com/remicks/RustyLlama/releases/download/v1.0.14/RustyLlama-1.0.14-win-x64.zip) | Extract the whole package to a permanent folder and run RustyLlama.exe |

The portable package includes .NET; Microsoft Edge WebView2 Evergreen Runtime is required for chat. Model weights and private settings, prompts, images, logs, and credentials are not included. Verify [SHA256SUMS.txt](https://github.com/remicks/RustyLlama/releases/download/v1.0.14/SHA256SUMS.txt) and its [signature](https://github.com/remicks/RustyLlama/releases/download/v1.0.14/SHA256SUMS.txt.sig). The published program files are not Authenticode-signed; the signed checksum policy authenticates supported releases and in-app updates.

Setup installs to the current Windows user's Degenerate Apps folder, with a Start menu shortcut, optional desktop shortcut and uninstall entry. Don't extract a portable edition over your model weights, settings or saved chats. Use the documented update mechanisms rather than changing program files individually.

## Meet your local AI workbench

| Area | What it offers |
| --- | --- |
| **Chat & projects** | Streamed responses, code tools, saved chats, project instructions, context preview and quick chat |
| **Models & runtimes** | Guided setup, reviewed model catalog, GGUF files and trusted llama.cpp runtimes; optional external local APIs |
| **Image studio** | Local text-to-image with supported stable-diffusion.cpp runtime and compatible model; optional managed SDXL image-to-image job |
| **Performance** | Available runtime measurements, model-fit guidance and explicit benchmarks; no fabricated throughput |
| **Tray & appearance** | Single-click show/hide, model controls, configurable startup, Gaming Mode and app-suite themes |


## Appearance preview

Real 460×230 detached WPF appearance preview cards using generic sample text. These are theme previews, not the complete app window.

| Grandaddy Purple · Dark | Arctic Day · Light |
| --- | --- |
| ![Dark appearance fixture](docs/media/RustyLlama-Grandaddy-Purple-Dark-Inter.png) | ![Light appearance fixture](docs/media/RustyLlama-Arctic-Day-Light-Inter.png) |

## What's new in v1.0.14

- Optional reviewed SDXL managed image-to-image dispatch using a private SHA-256-pinned PNG reference, fixed presets and bounded strength.
- Exact output receipts and text restoration remain protected; unsupported, modified or foreign inputs are rejected before swapping runtime.
- Each managed status request refreshes runtime proof without caching trust across requests.
- Managed response validation adds optional fixed diagnostic labels without logging private content or introducing automatic retries.

[Read the full release notes](https://github.com/remicks/RustyLlama/releases/tag/v1.0.14).

## First run

1. Open RustyLlama and use the guided setup wizard. Select a theme and trusted runtime; nothing is saved until Finish.
2. Pick an approved catalog model or add a supported local GGUF, review its publisher, model license, size and checksum.
3. Choose CPU, Auto, or a supported Vulkan device and complete the explicit setup test before saving.
4. Start the selected model to chat. For image generation, install the supported image runtime and select a compatible model.
5. Turn on Gaming Mode if you want RustyLlama to stop owned inference and prevent new starts while playing. Turning Gaming Mode off does not load a model by itself.

Model file size is not total memory demand. Hardware, context size, architecture and runtime affect compatibility and speed. See the [detailed usage guide](README-GUIDE.md) for model tools, image studio, context preview, optional external connections, setup and updates.

## Security and privacy

- Managed local jobs are optional and disabled by default. They serialize owned text/image work and use a typed, local same-user broker. There is no automatic cloud fallback or replay.
- Private managed files require verified ACLs. Same-user malicious processes and user-selected native runtimes are **not** sandboxed or isolated by RustyLlama.
- Default legacy-direct discovery uses a local loopback endpoint and a DPAPI-protected per-session key; discovery can become stale after abnormal termination. Managed mode hides raw endpoint/session token from discovery.
- External and cloud connections are deliberate selections. Verify their host privacy and model-provider settings before sending anything private.
- Release packages exclude model weights, profiles and credentials. The signed update flow checks archive shape, signature and checksum, preserves unrelated files and supports rollback.

Read [the security review](SECURITY-REVIEW.md), [sharing guide](SHARING.md), [managed local jobs](docs/ManagedJobs.md), [managed image dispatch](docs/ManagedImageDispatch.md), [lifecycle control](docs/ManagedLifecycleControl.md), [explicit Start](docs/ManagedExplicitStart.md), [port recovery](docs/ManagedPortRecovery.md), and the [code-signing policy](CODE-SIGNING-POLICY.md).

## Build & explore

```powershell
dotnet restore RustyLlama.App/RustyLlama.App.csproj
dotnet build RustyLlama.App/RustyLlama.App.csproj -c Release
dotnet run --project RustyLlama.Tests -c Release
.\Build-Release.ps1
```

Default tests simulate processes and HTTP responses. Integration tests require an intentionally prepared local model/runtime environment; they are not proof of universal model or GPU compatibility.

[Full usage guide](README-GUIDE.md) · [Release notes](RELEASE-NOTES.md) · [Roadmap](ROADMAP.md) · [Third-party notices](THIRD-PARTY-NOTICES.md) · [Release presentation template](docs/RELEASE-PRESENTATION.md)

## License

Copyright © 2026 remicks (Degenerates Inc.). Licensed under the [GNU GPL v3.0](LICENSE), without warranty. Distributed code modifications must make corresponding source available under GPL-3.0. Bundled fonts and libraries, user-provided runtimes and model weights retain their individual licenses; see [third-party notices](THIRD-PARTY-NOTICES.md). The license covers the code, not project names and artwork.
