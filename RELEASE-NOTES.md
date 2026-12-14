# RustyLlama v0.5.0

More room for the conversation, a chat you can pop out and dock on its own, your own task presets, and llama.cpp tuning per model.

**Chat layout**
- **No page title on Chat.** The navigation already shows where you are.
- **The model status folds to one line while a model runs:** the status, Restart and Stop, and a chevron. It opens again when the model stops, so **Start** is always in reach, and the chevron opens or folds it at any time.
- **Options:** the chat's controls (Chats, New chat, Model, Web, Project, Task, Image workflow, Context preview) now sit under a folded **Options** header, which shows the model, task and project in one line. Your choice to keep it open or folded is remembered.

**Chat in its own window**
- **Pop out** (top right of the chat) moves the chat into its own window. The same conversation moves with it, including a reply that's still being written and your unsent draft. The window shows the model status with Start or Stop.
- **Dock to side** pins that window to the edge of the screen, using the Sidebar mode settings (edge, monitor, width and reserved space).
- **Back to main window**, or closing the window, puts the chat back. If you leave it popped out, it opens that way next time.
- Turning on Sidebar mode for the main window brings the chat back first, so only one panel is docked at a time.

**Navigation**
- **Nothing is cut off.** The left navigation is as wide as its longest label in your chosen font.
- **Drag its right edge** to make it wider. Double-click the edge to go back to the narrowest width.

**Saved chats**
- **Rename, Pin, Export and Delete** buttons under the saved chats list.
- **Pinned chats stay at the top**, in search too, and pinning doesn't change their date.
- **Export** saves a chat as Markdown or JSON. Attached files are listed by name and size only.

**Task presets and shortcuts**
- **Presets…** next to Task: write your own presets with a name, instructions and an optional shortcut (up to 30).
- **Start a message with a /shortcut** to switch to that preset and send the rest; the shortcut on its own just switches. Built-in shortcuts: /chat, /code and /reason.
- A message that starts with a path, such as /etc/hosts, is sent unchanged.

**Quick chat bar**
- **Explain, Summarize, Fix and Translate** buttons ask about the text on your clipboard in one click. Translate uses your Windows display language.
- The clipboard is read only when the bar opens, and at most 7,000 characters are sent.

**Advanced llama.cpp options**
- **New in Your models › Edit profile:** a folded **Advanced llama.cpp options** section with:
  - **GPU layers:** all layers on the GPU (the default), **Automatic fit** to free VRAM so a model too large for the GPU can still start, or a custom number.
  - **Flash attention:** Automatic, On or Off.
  - **KV cache:** f16, or q8_0 / q4_0 to roughly halve or quarter the memory a long context needs.
  - **CPU threads**, and **MoE layers on the CPU**, which keeps a Mixture-of-Experts model's expert weights for that many layers in system RAM so it fits on a smaller GPU.
  - **Extra arguments** for other tuning flags.
- **Nothing changes until you change it.** The defaults add nothing, so existing profiles start exactly as before.
- **Extra arguments are limited to tuning flags** with plain values. Anything that could change the listening address, API key, model file, downloads or logging is refused.
- **Starts as** shows the exact command line the model starts with. The session key only appears as a placeholder.
- The options are for llama.cpp profiles; for llamafile they are disabled.
- **The Model advisor** now points to these options when a model is a tight fit for your GPU.

**Sidebar mode**
- **Every page fits** at 360 and 400 px: button rows wrap instead of being cut off, Projects shows its list above the editor, and drop-downs keep their text on one line.
- **Text boxes are the right height everywhere.** Their padding was applied twice, making every field almost 70 px tall and hiding much of a file path.
- The chat model picker sizes itself to the space, and the RustyLlama wordmark makes room for the page picker at 360 px.

**Other**
- Model lists use PC and cloud icons instead of emoji.
- The app's dialogs are now checked automatically for cut-off controls, like the main pages.
- The Anthropic client library is updated to 13.20.0.

Validation: all automated checks pass. Every allowed llama.cpp flag was checked against the real llama.cpp runtime. The app, portable and installer UI tests pass, and the real settings files and startup entry are unchanged.
