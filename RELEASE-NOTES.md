# RustyLlama v0.3.8

A maintenance release for how releases are built. The app itself is the same as v0.3.7.

**Release workflow**
- **No more failed run after publishing.** Publishing a signed draft creates its version tag, and that tag started the release workflow again, which then failed because the release was already published. A short check now skips that run.
- **GitHub Actions updated:** checkout 7.0.1, setup-dotnet 6.1.0 and upload-artifact 7.0.2. Each is still pinned to the exact commit of its release tag, and none of their breaking changes affect these workflows.

Validation: all 273 automated checks pass, or 280 with the real GPU test. The app, portable and installer UI tests pass, and the real settings files and startup entry are unchanged.
