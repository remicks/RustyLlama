# RustyLlama v1.0.4

- If an update cannot copy its files or start the replacement process, RustyLlama preserves the earlier rollback until recovery is verified. If recovery cannot be verified, the app says so and retains both backups.
- Context Preview plans from attachment metadata. Sending reads and validates only the files selected for that request.
- Remote context review lets you choose attachments, project files and instructions, and individual saved memories for one request. Saved context is off by default.
- Deleting chats stages their files for retry. Settings can retry cleanup of already-deleted chats without deleting live chats.
- Added a matched local-model benchmark guide in `docs/matched-model-benchmark.md`. No benchmark results are claimed.
