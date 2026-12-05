# RustyLlama v0.3.1

- **Safer uninstall:** setup now refuses folders that already hold other files, and uninstall removes only the program files RustyLlama put there. Your own files and models in that folder are kept, and an uninstall that can't finish keeps its Installed apps entry so you can retry.
- **Honest chat privacy text:** the chat page now says where your messages go (this PC, a connected local server, Anthropic or OpenAI) and whether the chat is saved.
- **Saved cloud keys are protected:** saving or removing one provider's key can no longer wipe the other when the key file can't be read for a moment. A damaged key file is kept aside.
- **Fewer crashes:** an unexpected error is logged and shown instead of closing the app, and a model that is slow to unload no longer leaves RustyLlama stuck on "Stopping".
- **Key off the command line:** llama.cpp now reads its per-session API key from a private file that is deleted once the server is ready.
- **Local context fits:** project files and memory now count toward the local model's context budget, so long project prompts no longer overflow it.
- **Better local engine discovery:** one unusable model ID no longer hides every other model from LM Studio or OpenAI-compatible servers, and IDs with `@` (such as LM Studio quant variants) are accepted.
- **Smaller fixes:** the WebView2 installer download is size-capped even without a Content-Length, its signer must be exactly Microsoft Corporation, and a project file named project.json can no longer overwrite the project.

Release workflow: publishing a version whose release is already out now fails instead of silently replacing its files. Replacing them needs a manual run with `replace_assets`.

Validation: automated checks cover the install manifest and uninstall scope, key-store failures, model listing, the key file argument, the signer check and project file names. The Windows build and test suite run in CI; the GPU integration test needs a real model on Windows.
