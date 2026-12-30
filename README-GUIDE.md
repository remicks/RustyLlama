<!-- Archived original README; version-specific historical statements and old download links are retained for reference. For current downloads and release information see [README.md](README.md). -->

> **Version note:** The historical material below is preserved from the prior README. See the [current README](README.md) and latest release for current downloads and compatibility.

# RustyLlama

Version **1.0.5** — a Windows x64 tray app for local text models and image generation, with embedded chat and RMPCS themes/fonts. The portable build includes .NET. Microsoft Edge WebView2 Evergreen Runtime is required for chat.

## Install

Each release has two downloads:

- **`RustyLlama-Setup-<version>-x64.exe`** — the installer. It installs for the current Windows user into `%LOCALAPPDATA%\Degenerate Apps\RustyLlama` (no administrator rights). Existing installations update in place. Setup adds a Start menu shortcut under **Degenerate Apps** and an optional desktop shortcut and an entry in **Windows Settings > Apps > Installed apps** for uninstalling, and can download and install the runtimes (below) and Microsoft WebView2 during setup.
- **`RustyLlama-<version>-win-x64.zip`** — the portable app. Extract the **entire** ZIP to a permanent folder and run RustyLlama.exe. This is also what in-app updates install.

## First run and the setup wizard

The first time RustyLlama opens for a new Windows user, a short **setup wizard** walks through: appearance and chat style, **runtimes**, a first model, and startup/window behavior. Nothing is saved until **Finish**; **Later** asks again the next time the main window opens after launch and **Skip setup** stops asking. Existing users upgrading are not interrupted. Reopen it any time from **Settings > Open setup wizard**.

**Runtimes** are the programs that run models. The wizard (and the installer) download the official builds from GitHub, check each against a pinned size and SHA-256, and unpack them safely into `%LOCALAPPDATA%\RustyLlama\Runtimes`:

| Runtime | Use | Download |
| --- | --- | --- |
| llama.cpp b12870 Vulkan | Text on AMD, NVIDIA and Intel GPUs (recommended) | 39 MB |
| llama.cpp b12870 CUDA 12.4 + CUDA runtime | Text on NVIDIA GPUs | 763 MB |
| llama.cpp b12870 ROCm | Text on supported AMD GPUs | 299 MB |
| llama.cpp b12870 CPU | Text without a GPU | 25 MB |
| stable-diffusion.cpp master-1163 Vulkan / CPU | Image studio | 31 / 19 MB |

The detected graphics adapter preselects Vulkan (or CPU when there is no GPU). A runtime you already have keeps working and is never replaced silently. Microsoft Edge WebView2 Runtime is installed only if missing, using Microsoft's bootstrapper, and only after Windows verifies Microsoft's signature on it.

You can still bring your own runtime: select any llama-server.exe in Settings. Under Add models > Download a local model, choose a text model, review its source/license, confirm acknowledgement and download it, or add a local GGUF under Models. Choose Auto, CPU, or Vulkan with a valid device such as Vulkan0. Vulkan profiles require observed GPU offloading; they never silently substitute CPU. Start with 4K context and adjust for your memory.

Fresh users receive empty profiles rather than paths from the developer's machine. Existing settings remain valid; the original Documents/ChatGPT/Llama setup is detected only when its actual executable and weights exist. Settings, protected connection metadata, generated images and WebView data live in the current user's LocalAppData/RustyLlama. Downloaded models default to Documents/RustyLlama/Models and can be relocated in Settings.

## Text and image catalog

Verified text downloads include Qwen2.5-Coder 7B/14B, Qwen3 8B, Microsoft Phi-4 Mini and Phi-4, IBM Granite 3.3 8B, and Mistral NeMo 12B. Official repositories and community conversions identify their actual distributor. Every entry pins a source commit, exact file size, SHA-256 and model-specific license/quantization. Transfers allow approved Hugging Face HTTPS hosts only, validate redirects, stream hashes, preserve existing files and clean up failed/cancelled partials. Completed parallel chunks can be retained on cancellation and rehashed/reused when retrying the same pinned model.

File size is **not** total RAM/VRAM demand. Runtime architecture and chat-template support must be verified on each PC. Model licenses differ; read each card before downloading or redistributing weights. No weights are included in the app ZIP. Models are never started after downloading.

Image downloads include SDXL Base 1.0's single safetensors checkpoint and the three FLUX.2 Klein 4B components: diffusion GGUF, Qwen3 4B encoder GGUF and FLUX.2 VAE. SDXL uses CreativeML Open RAIL++-M; the selected Klein/component distributions declare Apache-2.0. Safetensors files receive header-length checks plus exact size/hash verification; these checks are not a full model-parser security certification.

Large catalog downloads (64 MiB and above) automatically use up to four concurrent byte-range connections when the source supports them. Hosts that ignore the initial range request use a single connection without downloading the response twice. Download status shows measured MB/s and estimated time remaining. All parallel parts must match their requested offsets and the pinned total size; the assembled file receives full SHA-256 and format verification before it is added. That final verification reads the model from disk and may take a little time after transfer reaches 100%. Cancellation retains completed parallel chunks for verified cross-session resume; unfinished chunks restart. Actual speed gains depend on the source, connection and disk.

## Image studio

Images need the stable-diffusion.cpp runtime as well as an image model. If none is set, the Images page shows **Install image runtime**, which downloads the official build for the chosen compute (Vulkan 31 MB or CPU 19 MB), checks it against a pinned SHA-256 hash and sets it up; **Generate image** offers the same install if the runtime is missing, and **Install / repair** next to the runtime path reinstalls it.

Install a current trusted **stable-diffusion.cpp** Windows Vulkan runtime from [official releases](https://github.com/leejet/stable-diffusion.cpp/releases), keeping its accompanying DLLs. Select sd-cli.exe on Images and save setup. The integration was checked against release `master-1163-0915ceb`; older versions may lack required flags.

- **SDXL:** select the complete checkpoint. Extra encoder/VAE fields are not required.
- **FLUX.2 Klein 4B:** download all three catalog components and select the matching family, encoder and VAE. Normally use four steps and start at 512×512. The encoder/VAE run on CPU with diffusion assigned explicitly to Vulkan0; CPU-only mode is available. There is no silent GPU-to-CPU fallback.
- Enter a prompt, dimensions, steps and seed (-1 selects a reproducible random integer), then Generate. Dimensions are multiples of 64 from 256 to 1536; steps are limited to 1–60.
- Generating unloads **only RustyLlama's owned text model**, cancels its active text work after confirmation, and blocks text starts until the image task ends. Independently launched models/GPU apps must be managed separately. The image process exits afterward; press Start to return to text chat.
- Use the running LLM to refine a prompt, or an assistant reply's Use as image prompt button. Neither action generates an image automatically. Review the prompt and click Generate.
- Preview results in the session gallery and use Save PNG to copy one elsewhere. Generated PNGs remain in private app data. Prompt files are temporary, runtime output is discarded, and generation metadata is disabled. The image studio supports text-to-image. The optional managed dispatcher also accepts explicitly reviewed SDXL PNG image-to-image inputs with fixed bounded presets; the ordinary Images page remains text-to-image.

The **Save settings** button stays below the scrollable Settings area and saves every section at once: startup, runtime and downloads, sidebar, replies, saved chats, overlay and chat bar. **Discard changes** puts the page back, and leaving Settings with unsaved changes asks whether to save them.

## Tray, chat and performance

The left navigation is grouped into **Workspace** (Chat, Images, Projects, Memory), **Models** (Your models, Add models), **App** (Settings, Appearance, Updates, Help & About) and **Insights** (Performance, Logs); the RustyLlama name stays in place while the list scrolls. On **Appearance**, theme, accent, font and chat-style changes preview instantly across the whole app and the chat; **Save appearance** keeps them, and **Discard changes** or leaving the page without saving restores the saved look. **Reset theme** previews the default theme mode and accent without changing chat layout or fonts. **Import palette** previews another app's accent and **Export palette** saves only the current preview accent as a `.palette.json` file. The v1 format is `{"format":"family-palette","version":1,"accent":"#D58AFF"}` (up to 4,096 bytes). Import does not save or apply any other settings. When no model or runtime is installed yet, the chat area says so and offers **Get a model**, **Run setup** and **Add a GGUF file**.

While a reply is in progress, an animated status line under the latest message shows what the model is doing — *Reading your message*, *Thinking* or *Writing* — with live tokens per second, token count and elapsed time. It respects Windows' reduced-motion setting.

Single-click the tray icon to show or hide the main window. Right-click for **Open/Hide RustyLlama**, **Settings**, and the model commands. Opt into **Start with Windows** to launch at sign-in (each copy changes only its own sign-in entry, and shows the switch as unavailable while another copy of RustyLlama starts with Windows); **Start in tray** controls whether the app opens hidden, including when you open it manually with Windows startup off. For an on-demand hidden launch, add `--launch-to-tray` after the quoted EXE path in a shortcut's **Target** field. That does not enable Windows sign-in startup. **Check for updates**, immediately above Exit, opens Updates and checks GitHub; installing still requires confirmation. The tray llama shows its normal colours while idle, turns pink while busy (loading, processing, generating or making an image) and red after a failure. Startup, start-in-tray, minimize/close behavior, showing or hiding the taskbar button (when hidden, minimizing always goes to the tray), exit confirmation, notifications and size memory are configurable. Gaming mode persists across app restarts, stops owned inference and blocks starts until disabled; disabling it does not auto-load a model. Hiding to tray preserves drafts and lets streamed chat finish.

Chat supports streamed text, inert fenced code blocks, basic highlighting and copy-code buttons. Every message has a **Copy** button (a reply that is still streaming copies what has arrived so far). In **Appearance > Chat**, choose a conversation style — **Bubbles** (text-message style), **Discord**, **Classic** (full-width document blocks) or **Compact** (IRC/terminal lines) — plus message times, avatars and comfortable or compact spacing.

**Sidebar mode** docks RustyLlama to the left or right edge of a screen as a narrow, full-height, always-on-top panel with a page picker in place of the left navigation. Turn it on with **Sidebar mode** in the navigation footer or from the tray menu, and return with **Full window** (your normal window size and position come back). In **Settings > Sidebar mode** choose the edge, display, width (360–480, scaled for DPI and never more than half the screen) and whether to **reserve desktop space** so maximized apps leave room (off by default; uses the Windows appbar service for this window only, released when hidden or minimized). Ported from Rusty's PC Toolkit.

Generated chat content never executes commands, HTML or scripts. Rejected prompts preserve the draft. Saved conversations and attachments follow the user's chat-history preference. WebView2 maintains normal local browser data. Conversation export is not currently provided.

In-app and tray hover show sampled token speed/count/activity and the last runtime timing, including external coding clients on the owned server. Unsupported telemetry is labeled unavailable. Performance retains the last 200 **in-app** request measurements in memory: model, compute, context, outcome, generation speed, first-token latency, total elapsed time and process working-set RAM at completion. RAM is not GPU VRAM or a peak; missing readings remain unavailable. Clear history at any time.

## Cloud models, attachments and saved chats (v0.2.0)

**Cloud models.** Besides your local model, chat can use **Claude** (Opus 5.5, Sonnet 5.5, Haiku 5.5) and **OpenAI** models with your own API key — useful as a simple, fast chat app when you don't need the full Claude or ChatGPT apps. Connect them on **Add models > Connect a cloud model** (keys come from console.anthropic.com and platform.openai.com; *Copy console link* gives the address). API use is billed per use by each company and is separate from a Claude or ChatGPT subscription; subscription logins can't be used by other apps. After saving an OpenAI key, RustyLlama asks OpenAI which chat models your key can use (**Refresh model list**).

Pick the model in the chat toolbar. The list is grouped into **On this PC** (your local model) and **Cloud · Claude** / **Cloud · OpenAI**; cloud models send your messages and attached files to that company, and the note under the toolbar says so. While a cloud model is chosen, the status card at the top says which one chat is using, and its Start, Restart and Stop buttons still control only your local model. **Your models** lists the connected cloud models too. Each reply shows which model wrote it, its tokens and an estimated cost where the price is known. Claude Opus and Sonnet requests opt into Anthropic's server-side refusal fallbacks. Keys are encrypted with Windows DPAPI for your account on this PC, kept in this PC's app-data folder (never in a portable copy), shown only as their last four characters, and never logged. The quick chat bar uses the same model as the main chat.

**More room for the conversation (v0.5.0).** The Chat page has no page title. While a model runs, the model status folds to one line (status, Restart, Stop and a chevron); it opens again when the model stops, and the chevron opens or folds it at any time. The chat's controls (Chats, New chat, Model, Web, Project, Task, Image workflow, Context preview) sit under a folded **Options** header that shows the model, task and project in one line; whether it's open is remembered. The privacy note always shows.

**Chat in its own window (v0.5.0).** **Pop out** (top right of the chat) moves the chat, with any reply in progress and your draft, into its own window with the model status and Start or Stop. **Dock to side** pins that window to the screen edge using the **Sidebar mode** settings; **Back to main window** or closing it puts the chat back. A popped-out chat opens that way next time. Sidebar mode for the main window brings the chat back first, so only one panel is docked.

**Task presets and shortcuts (v0.5.0).** **Options › Task** applies instructions to new messages. **Presets…** lets you write your own (up to 30), each with an optional shortcut. Start a message with **/shortcut** to switch to that preset and send the rest; the shortcut alone just switches. Built-in: **/chat**, **/code**, **/reason**. Messages that start with a path, like /etc/hosts, are sent unchanged.

**Navigation width (v0.5.0).** The left navigation is as wide as its longest label in your font, so nothing is cut off. Drag its right edge to widen it; double-click the edge to reset.

**Attachments.** The 📎 button, dragging files onto the chat, or pasting a screenshot adds up to 10 files per message: images (PNG, JPEG, GIF, WebP) and PDFs for cloud models, and text or code files for every model (the local model receives them inline as text). Files over 20 MB are refused.

**Saved chats.** Chats are saved on this PC (in your RustyLlama data folder, or the portable `Data` folder) with their attachments, and listed under **Chats** in the toolbar with search, reopen, **Rename**, **Pin** (pinned chats stay at the top), **Export** (Markdown or JSON; attached files are listed by name only) and **Delete**. **New chat** starts a fresh one; restarting or switching the local model no longer clears the conversation. Turn saving off or delete everything in **Settings > Privacy and saved chats**. Select **Fork** on a message in a locally saved chat to make a separate chat ending at that message. It keeps the same project and owns its own copies of the preserved attachments; the original is not changed. Clear or send any pending draft first.

**Projects (v0.2.1).** The **Projects** page holds named projects, each with instructions (how the model should behave) and text or code reference files. Pick a project in the chat toolbar, or use **New chat in this project**; saved chats remember their project. The managed model receives project instructions and up to 6,000 characters of references. Cloud and connected servers receive saved project context only with explicit approval for that request. Projects default to managed-local chat. Select a configured cloud model or connected server in Chat, then add it under **Projects > Allowed chat destinations** to permit that route. A cloud rule covers that provider and model, so it keeps working after you change or re-save the key or switch to another account's key. A connected-server rule keeps working after you re-save its credential, but a different endpoint or model needs a new rule. Existing history cannot be moved to another project with the picker.

**Memory (v0.2.1).** The **Memory** page keeps short facts you want every model to know (your setup, your name, how you like answers). They are added to chats only while **Use memory in chats** is on (off by default). The **Remember** button under any chat message copies it to Memory so you can edit it down before saving. Saved memories are included by default only for the RustyLlama-managed model when memory is on. The first send to a cloud provider or connected server opens a review. Confirm the destination, or start a fresh chat with your draft unsent. You can separately approve saved memory and project context for that request. To review and share saved context again, use **Context preview > Review saved context on next send**. It never submits the draft.

**Web search (v0.2.1).** The **Web** toggle in the chat toolbar lets Claude and OpenAI models search the web while answering (it is unavailable for the local model). The activity line shows *Searching the web*, sources are listed after the answer, and each reply shows how many searches ran. Providers bill searches per search on top of tokens. OpenAI web search uses OpenAI's Responses API.

## Chat tools (v0.3.2)

Replies are formatted: headings, bold and italics, lists, tables, quotes, inline code and links (shown as text, never clickable). Everything is built as plain page elements, so a reply can't run HTML or scripts. While a reply streams, the chat follows new text only when you're at the bottom, so you can scroll up and read.

Under your messages, **Edit** puts the message back in the box: sending replaces it and the replies after it, and **Esc** keeps the chat as it was. Under the last reply, **Regenerate** answers your last message again, and **Continue** appears when a reply stopped at its length limit. **Esc** stops a reply and **Ctrl+N** starts a new chat.

**Settings > Replies** sets the reply length for each chat model (Automatic gives a local model a quarter of its context, up to 2,048 tokens, and a cloud model its provider's maximum) and the temperature for local models. **Unload the local model when it's idle** frees graphics memory after 5 to 60 quiet minutes; the next chat message starts it again, and requests from other apps count as use while the runtime reports them.

**Add models > Connect a cloud model > Test key** checks a saved key by listing models, which is free and sends no messages. **Help & About** explains setup and chat destinations offline. **Preview diagnostics** in Help or Logs shows the report before anything is copied. Read it before sharing; the app never uploads it. The report can contain versions, GPUs, runtime settings and recent errors.

## Overlays and quick chat

The **usage overlay** is a small always-on-top panel showing the model name, a status dot, its state and compute (GPU/CPU), live tokens per second and token count while it writes, and the last reply's speed. It never takes keyboard focus and has no taskbar or Alt+Tab entry. Drag it anywhere (the position is remembered) or right-click it to lock it, make it click-through, pick a corner, opacity or text size, or hide it. Click-through lets clicks reach the windows underneath, so turn it off again from **Settings** or the tray. Toggle the overlay from the tray menu or with **Ctrl+Alt+L**; it can also open with RustyLlama (off by default). All options are under **Settings > Usage overlay** — press **Apply overlay settings**.

The **quick chat bar** opens with **Ctrl+Alt+Space** from anywhere: a floating bar near the top of the main screen. Type and press Enter; the answer streams below with live speed. Shift+Enter adds a line, Esc hides the bar, and clicking elsewhere hides it when it is idle. **Copy**, **Open in chat** (moves the exchange into the main chat), **New question** and **Start model** (when no model is running) are offered as needed. **Explain**, **Summarize**, **Fix** and **Translate** (into your Windows display language) read the current clipboard only when you click an action, and only when the RustyLlama-managed local model is selected and ready. They use up to 7,000 characters and are unavailable for cloud models and connected engines. Clipboard actions are standalone: their text and replies are excluded from chat history, follow-ups, and **Open in chat**. You can still copy a result manually. Typed questions keep their recent messages for follow-ups and use the model selected in the main chat. The first send to a new cloud or connected destination asks whether to include the recent Quick Chat turns or clear them and keep the draft unsent.

Both shortcuts can be changed or set to None in Settings, which tells you if another app already uses one. RustyLlama registers them with Windows' `RegisterHotKey` and never hooks other apps' input; Ctrl+Alt+L avoids Rusty's PC Toolkit's Ctrl+Alt+O.

## Portable copies and USB sticks

**Settings > Portable and USB** shows whether this copy is *installed*, *portable* or *unzipped* (a plain ZIP copy that keeps its settings on this PC), and offers:

- **Copy to USB or folder…** — pick a drive (USB drives are listed first) or folder, then tick which models, image components and runtimes to bring. The dialog shows the total size and free space. The copy contains the app, your settings and the chosen files; on another Windows PC, run `RustyLlama.exe` from that folder.
- **Switch to portable…** — makes the same portable copy and restarts into it. When this copy is installed you can also uninstall it afterwards; downloaded models stay where they are.
- **Install on this PC…** — from a portable or unzipped copy: installs for your account with shortcuts and an Installed apps entry, copies settings and the chosen models and runtimes to this PC, and restarts into the installed copy. Settings already on this PC are replaced.

A portable copy is marked by a `RustyLlama.portable` file next to the EXE. It keeps settings, profiles and generated images in `Data`, models in `Models` and runtimes in `Runtimes`, and stores paths relative to its own folder, so it keeps working when the USB stick gets a different drive letter. Each PC's own files — the connection file coding tools read, the WebView2 cache and update downloads — stay in that PC's `%LOCALAPPDATA%\RustyLlama`. Profiles are only copied for models you include; every copied file is size-checked, and a cancelled or failed copy removes what it created. Portable data folders use normal permissions (not locked to one Windows account), so treat the stick like any other drive with your files on it.

## Updates

RustyLlama checks the public GitHub releases of `remicks/RustyLlama` when you click **Check for updates**, and once a day in the background while **Check for updates in the background** is on in **Updates > Update preferences** (default on). Preview (pre-release) versions are offered only when **Include preview releases** is saved there (default off). The Updates page also shows the current version, selected channel and most recent successful check. These checks and updates apply only to RustyLlama itself, not models or runtimes. Only a standard request carrying the app version is sent; no token, prompts, hardware details or personal data.

**Install update** first checks the release's signature: since v0.3.5 each release's `SHA256SUMS.txt` is signed with a release key kept offline on the maintainer's PC (never on GitHub) and published as `SHA256SUMS.txt.sig`, and a release whose signature is missing or doesn't verify is never downloaded (see [CODE-SIGNING-POLICY.md](CODE-SIGNING-POLICY.md)). It then downloads the portable ZIP, checks it against the signed `SHA256SUMS.txt` entry and for unsafe archive paths, duplicates, symlinks and size limits, stops the owned model, replaces RustyLlama's own program files in its folder and restarts. Files that are not in the package (models, runtimes, anything else kept there) and per-user settings/chats in LocalAppData are not touched. Replaced files go to `_previous-version` in the app folder, and **Restore previous version** on the Updates page swaps them back. Any failure during install restores the original files. The app folder must be writable by your account; development builds (`bin\Debug`, `bin\Release`) refuse to update.

The program files themselves aren't Authenticode-signed. The signed checksum list is what proves an update is the one the maintainer released.

## Local coding clients

The owned text server uses 127.0.0.1 with a random per-session API key. Discovery is in `%LOCALAPPDATA%/RustyLlama/connection.json`. In default legacy-direct mode, check state and /health before use; metadata can be stale after abnormal termination. The `protectedApiKey` is Windows DPAPI CurrentUser data encoded as base64. Decrypt only in memory and send Authorization: Bearer; never commit metadata or print the key. Stop/image switching clears endpoint/key discovery. Get-LocalModelStatus.ps1 performs readiness checks. Gaming mode prevents inference starts.

## Build and validate

    dotnet restore RustyLlama.App/RustyLlama.App.csproj
    dotnet build RustyLlama.App/RustyLlama.App.csproj -c Release
    dotnet run --project RustyLlama.Tests -c Release
    .\Build-Release.ps1

Local Windows builds keep a versioned ZIP in the user's actual Documents/RustyLlama folder; CI keeps artifacts because it cannot write to your PC. Do not package settings, keys, prompts, logs, images or weights. See [SHARING.md](SHARING.md), [SECURITY-REVIEW.md](SECURITY-REVIEW.md) and THIRD-PARTY-NOTICES.md before sharing.
The default tests use simulated processes/HTTP responses. `-- --integration` additionally loads the maintainer's own Qwen GPU setup (found under Documents\ChatGPT\Llama); it is not a portable test for friends' hardware.

The UI and smoke test harness (`--ui-test`, `--smoke-test`, `RUSTYLLAMA_UI_SNAPSHOTS`) is compiled only into Debug builds, or into any build with `-p:UiTests=true` (for example `dotnet build RustyLlama.App/RustyLlama.App.csproj -c Release -p:UiTests=true`). Release builds and published packages don't contain it. Live image/backend evidence and remaining limitations are recorded in SECURITY-REVIEW.md. Native runtime binaries are user-selected, trusted software, not sandboxed by RustyLlama. Malware running as the same Windows user is outside the app's protection boundary.

## License

Copyright (C) 2026 remicks (Degenerates Inc.)

RustyLlama is free, open-source software licensed under the [GNU General Public License v3.0](LICENSE). You may use, study, change and share it. Anyone who distributes a modified version must also make its source available under GPL-3.0. RustyLlama is provided without any warranty; see the license for details.

Bundled fonts, the WebView2, Anthropic and OpenAI libraries, and user-provided runtimes and model weights keep their own licenses; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The license covers the code, not the RustyLlama, RMPCS or Degenerates Inc. names and artwork. How releases will be signed is described in the [code signing policy](CODE-SIGNING-POLICY.md).

## Guided local engines and model tools (v0.3.0)

Open **Add models > Download a local model > Guided local setup and connections**:

- **GGUF / Hugging Face:** pick a local file or enter an approved publisher's `owner/repository`. Review its model card, license, quantization and size, download a pinned single-file GGUF, then choose a trusted llama.cpp runtime, compute and context. A short runtime/chat test is required before saving.
- **Ollama:** copy the official installation link, install/start its local server yourself, detect installed models, optionally pull a reviewed library model, and test/add it. Cloud aliases are excluded. Ollama owns GPU selection, storage and service lifetime.
- **LM Studio / local API:** install LM Studio from its official site, download/load a text model, configure GPU/context and start its Developer server. Select LM Studio or another OpenAI-compatible host, enter a root address such as `http://127.0.0.1:1234` (without `/v1`), discover models, then test/add one. Optional bearer credentials are DPAPI encrypted for this Windows user on this PC. Remove connections in the same tab.

These connections currently support text and code attachments. They use the normal chat model picker, saved chats, quick chat and session performance history. Managed text and image workloads remain serialized; RustyLlama does not unload external applications' models. Local addresses do not prove that a host performs local inference: verify the host's privacy/proxy settings. Exact decode speed and GPU usage are unavailable when a compatible server does not report them.

The chat **Task** selector adds balanced, coding or reasoning instructions to subsequent messages without changing models or overriding host configuration. **Image workflow** opens the existing stable-diffusion.cpp image studio.

Under **Performance > Compare models with the same prompt**, choose two local models and run an explicit sequential comparison. The app stops its managed model before testing and afterward; restart your preferred model when finished. Results include bounded response samples and available speed/time/RAM measurements. Unload unused models in external hosts yourself for comparable memory conditions.

Large verified model downloads retain completed parallel chunks on cancellation. Download the same pinned model again to rehash and reuse intact chunks. The final size/header/publisher SHA-256 checks still apply. Unfinished chunks, small downloads, or hosts without byte ranges restart. **Add models > Manage model storage** lists weights directly inside the configured download folder, checks duplicates using SHA-256 and deletes only explicitly selected unreferenced files. It also discards retained download parts. Linked folders/files and external engine libraries are excluded.

## Engine dashboard and hardware advisor (v0.3.3)

Open **Your models > Engine dashboard** for managed profiles and saved Ollama/LM Studio/compatible connections. Refresh reads metadata only, without generating a reply or starting an external service. Results include the saved model's availability, local endpoint, supported integration, host ownership and the last setup test. Use for chat selects a target without loading it. Start/stop operate only on RustyLlama's managed model; Add/reconnect opens guided setup. Removing a connection preserves its host and weights.

Open **Model advisor** from Your models, the catalog or guided GGUF setup. Windows reports current available system RAM and total dedicated VRAM per adapter through read-only APIs. Choose a text model/quantization and context, or inspect a local GGUF. Estimates intentionally use a broad heuristic and capacity headroom: they are not measured requirements, free VRAM, pooled multi-GPU memory, image-pipeline estimates or compatibility promises. Other applications may already use the GPU. Suggestions never change runtime settings, download weights or load a model; validate architecture/GPU support using the explicit setup test.

**Advanced llama.cpp options (v0.3.10).** In **Your models**, the profile editor's folded **Advanced llama.cpp options** section sets: **GPU layers** (all layers on the GPU, the default; **Automatic fit** to free VRAM; or a custom number), **Flash attention**, the **KV cache** type (f16, or q8_0/q4_0 to roughly halve or quarter the context's memory), **CPU threads**, **MoE layers on the CPU** for Mixture-of-Experts models, and **Extra arguments**. Defaults add nothing to the command line. Extra arguments accept only an allowlist of tuning flags with plain values; anything that could change the listening address, API key, model file, downloads or logging is refused. **Starts as** shows the resulting command line with the session key as a placeholder. The options apply to llama.cpp profiles only. The Model advisor points to them when a model is a tight fit.

## Context usage and inclusion preview (v0.3.4)

**Performance > Run synthetic diagnostic** paces a synthetic response and reports fixture setup, first chunk, simulated decode, client parsing, and off-screen rendering. It uses no chat data, model, credentials, or network. These numbers are not real-model throughput or startup measurements. **Benchmark running managed model** separately sends one fixed public prompt to the already-running idle RustyLlama-managed model after confirmation. It never starts a model, uses cloud inference, reads chats, or saves a transcript. It reports the first streamed text, runtime-reported token rate when available, or client-observed characters per second; rendering is independently measured with synthetic text. Startup is not measured.

**Chat > Context preview** snapshots the current composer without sending a request or loading any model. It shows estimated input usage, reserved reply/safety space, configured local context, and which loaded messages will be retained. The Sources tab identifies included memory, project instructions and reference files, including shortened, missing or allowance-excluded files. Conversation shows retained/omitted messages and attachment names; System prompt shows the composed instructions as inert text.

Preview and Send use the same deterministic plan, counting current and historical text attachments as well as the system prompt. Send recomputes the plan before accepting the draft. Older exchanges omitted for context remain in history; edit/regenerate retain their normal intentional replacement behavior. Earlier images and PDFs are re-sent newest first while they fit a 20 MB per-request allowance; older ones are replaced by a short note in the request (the saved chat keeps them), and one message whose images and PDFs exceed 20 MB is refused with the draft kept. Project files are read only up to their existing allowance plus a character to detect shortening.

Current counts are conservative UTF-8 text estimates, not tokenizer measurements. Images, PDFs, provider tools and chat templates can add tokens. Cloud context limits are not inferred from the app's text allowance, and external host context settings still need checking. A separately labeled previous backend-reported usage count is shown when available; it never substitutes for the current draft estimate. No new token-counting API, cloud request, summarization or provider fallback is performed. Very long display text is shortened in the inspector, with an explicit note; request content follows the shared plan.

### Quiet update-only Setup (for verified release managers)

Use the already verified Setup executable with exactly these arguments, in order:

    --quiet-update-only --expected-install-dir "C:\fully\qualified\RustyLlama" --expected-installed-version 1.0.2

Expect 0 for a verified update, 1618 when RustyLlama/Setup is busy, or 1603 when validation or application fails. The installed executable and its current-user registration must match; the target must be in the Windows user profile and contain no linked paths. A quiet run is never a fresh install or repair. It does not open windows, download runtimes, relaunch the app, or change shortcuts, preferences, or startup settings.

### Managed local jobs (optional)

In Settings, enable **Managed local jobs**, Save, and restart the app. Managed mode hides the raw endpoint/session token
from discovery and coordinates native text, managed text and image tasks via one in-memory job queue. Legacy-direct
mode remains available for existing authenticated API clients but does not enforce shared work ownership.
See [ManagedJobs.md](docs/ManagedJobs.md) for the typed local client, typed local dispatch, cancellation
behavior and security boundaries. No cloud fallback or automatic replay is added.

### Managed image dispatch

See [ManagedImageDispatch.md](docs/ManagedImageDispatch.md) for the bounded SDXL/Vulkan job contract, exact text recovery rules, cancellation and verified local output. No cloud transfer or automatic retries.
