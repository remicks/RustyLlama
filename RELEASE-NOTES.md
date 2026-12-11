# RustyLlama v0.3.6

Fixes from a full code review. No new features.

**Chats**
- **Delete all chats really deletes them.** If a chat was open, it used to be saved again at the next message. Now the open chat is cleared as well, and Delete all waits until no reply is running.
- **Long chats keep all their messages.** Saved chats used to lose their oldest messages after about 200 messages or 1 MB of text. Now only the request to the model leaves older messages out, and the saved chat stays complete.
- **Images and PDFs aren't re-sent forever.** Earlier images and PDFs used to go with every message, so a chat with a few large PDFs failed every time once it passed the provider's size limit. Now earlier files are re-sent only while they fit in 20 MB per request; older ones are replaced by a short note. A single message whose images and PDFs total more than 20 MB is refused, and your draft is kept.
- **Continue no longer replaces a message you're editing.** It's hidden while you edit, and it never sends files that are waiting in the message box.
- **Long local replies finish.** A local reply used to fail after about 8,000 tokens, and any reply taking over 5 minutes was cut off. Now a reply stops only if the model sends nothing for 5 minutes, and that shows as a time-out rather than "Generation stopped".
- **An empty reply no longer breaks the chat.** Claude rejected every later message in a chat that had an empty reply.
- **Stop works while a model that was unloaded for being idle is starting again.**
- **Opening a saved chat** switches to its model only if that model is available now, and says so.
- **Quick chat** names where your question goes when a cloud model or another local app is selected.

**Reliability**
- **Partial downloads survive dropped connections.** A dropped connection or a 60-second stall used to delete a large partial model download. Now the parts that finished are kept, and the next try resumes them. Only data that fails its checks is thrown away.
- **Another program reading `connection.json` can't stop a model from starting.** The status file is retried and logged instead of failing the start.
- **Restore previous version survives a crash during an update.** The update journal is now written safely and records each file before it's moved.
- **A damaged `local-engines.json` no longer blocks connections.** Bad entries are skipped and the file is copied aside as `.invalid`.
- **Setup no longer says "could not be installed"** when only an optional runtime failed.
- Very deeply nested quotes in a reply can no longer break the chat page.

**Release security**
- The release workflow's write token is now given only to the step that uploads the draft. The build, tests and package restore can't see it.
- Checkout no longer keeps credentials, and GitHub Actions are pinned to exact commits (Dependabot keeps them current).

Validation: all 273 automated checks pass, or 280 with the real GPU test. New checks cover the media allowance, dropped-connection resume, interrupted-update rollback, damaged engine settings and the stream cap for long replies. The app, portable and installer UI tests pass, and the real settings files and startup entry are unchanged.
