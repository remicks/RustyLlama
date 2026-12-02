# RustyLlama v0.2.0

- **Cloud models:** chat with Claude (Opus 5.5, Sonnet 5.5, Haiku 5.5) and OpenAI models using your own API key, alongside your local model. Pick the model in the chat toolbar; ☁ models are clearly labelled as leaving your PC.
- **Attachments:** a 📎 button adds images and PDFs for cloud models, and text or code files for every model.
- **Saved chats:** conversations are saved on your PC with their attachments, with a searchable Chats list to reopen or delete them. Restarting the local model no longer clears the conversation.

Each reply shows which model wrote it, its tokens and an estimated cost. API keys are encrypted for your Windows account on this PC, never travel on a portable copy and never appear in logs. API use is billed by Anthropic or OpenAI separately from any Claude or ChatGPT subscription. The quick chat bar uses the same model as the main chat. Projects, memory and web search are built into the chat engine but have no screens yet; they arrive in a later release.

Validation: all application checks and the isolated WPF/WebView UI tests passed locally, including encrypted key storage, model switching, attachments, saving and reopening chats, and how Claude requests are built. The tests use a fake key and do not call any cloud API, so live Claude and OpenAI replies were not exercised. GitHub Actions repeats the complete checks before publishing this release.
