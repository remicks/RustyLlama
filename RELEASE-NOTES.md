# RustyLlama v0.2.2

- **Add models:** the Get models page is now **Add models**, with two tabs: **Download a local model** (the verified catalog, unchanged) and **Connect a cloud model**, where you add, remove and check your Claude and OpenAI API keys and see which models they unlock. Settings keeps a shortcut there, and **Your models** lists the connected cloud models.
- **Clearer cloud models:** the chat Model list is grouped into **On this PC**, **☁ Cloud · Claude** and **☁ Cloud · OpenAI**. When a cloud model is chosen, the status card at the top says which one chat is using and that Start, Restart and Stop are for your local model.
- **Tidier chat toolbar:** Chats, New chat, Model, Web and Project sit in one even row, with the privacy note on its own line underneath instead of wrapping one word per line.
- **Fixes:** the Local entry in the chat Model list now names the model selected at the top while nothing is running, instead of the last model that ran. The left menu fits at the normal window height again, so Performance and Logs are no longer cut off. API key boxes now match the app theme.

Validation: all application checks and the isolated WPF/WebView UI tests passed locally, including the grouped model list, the cloud status badge, the Add models tabs and the toolbar and menu layout at the default window size. The tests use fake keys and do not call any cloud API. GitHub Actions repeats the complete checks before publishing this release.
