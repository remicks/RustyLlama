# RustyLlama v0.3.2

- **Formatted replies:** headings, bold and italics, bulleted and numbered lists (including nested ones), tables, quotes, inline code and links now display formatted in chat. Links show their address as text and can't be clicked, and replies still can't run HTML or scripts.
- **Smoother streaming:** long replies from Claude and OpenAI no longer redraw the whole message for every word. Scrolling up while a reply is being written now stays where you put it; the chat only follows new text while you're at the bottom.
- **Drop or paste files:** drag files onto the chat or paste a screenshot into the message box. The same rules as the 📎 button apply: images, PDFs and text or code files, up to 20 MB each and 10 per message. Pasted screenshots get a dated name.
- **Edit, regenerate and continue:** **Edit** puts one of your messages back in the message box, and sending replaces it and the replies after it (Esc keeps the chat as it was). **Regenerate** answers your last message again. When a reply stops at its length limit, every model now says so and offers **Continue**.
- **Reply settings per model:** **Settings > Replies** sets the reply length for each chat model, and the temperature for local models. Automatic keeps the previous behaviour, which is now the same for the managed model, Ollama and other local servers.
- **Unload when idle:** **Settings** can unload the local model after 5 to 60 quiet minutes to free graphics memory. Your next chat message starts it again. Requests from other apps count as use. This is off by default.
- **Keyboard:** Esc stops a reply and Ctrl+N starts a new chat.
- **Test key:** check a saved Claude or OpenAI key without sending a message.
- **Copy diagnostics:** **Logs > Copy diagnostics** copies the app version, Windows and WebView2 versions, GPUs, the model's runtime settings and recent errors for a bug report. Keys, chats, e-mail addresses, your user name and profile folder are left out.
- **Docs:** personal setup details were removed from the public project notes.

Validation: automated checks cover reply length and temperature limits, length-limit detection, the streaming throttle, dropped-file rules and safe names, and diagnostics redaction. An isolated UI test covers formatted replies, edit and resend, regenerate, continue, drop and paste, idle unload and restart, reply settings, Esc and Ctrl+N. The Windows build and test suite run in CI; the GPU integration test needs a real model on Windows.
