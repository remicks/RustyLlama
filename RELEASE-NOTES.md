# RustyLlama v0.3.9

Stability, speed and release-safety fixes from a full code review.

**Installer**
- **No more silent crashes.** Setup shows a message for any error instead of closing, and an optional part that fails can't stop the install.
- **Timeouts are reported as timeouts.** A slow runtime download no longer says "Setup was cancelled".
- **Fits small and high-scale screens.** The setup window fits the screen, can be resized and scrolls. Enter means Next and Esc means Cancel.
- **Custom install folders are protected.** A folder outside your user profile is limited to you, SYSTEM and Administrators.
- **Follows Windows' light or dark setting.**

**Chat**
- **Faster history search.** Search runs in the background on a cached index, so typing doesn't freeze the window as your history grows.
- **Smoother streaming.** Long replies redraw only their newest part.
- **Saved chats open faster.** Attached files load only when you need them.

**Updates**
- **Preview releases are now opt-in.** Turn on Settings > Include preview releases to get them. Regular releases arrive as before.

**Smaller and safer releases**
- **About 7-8 MB smaller.** Release builds drop the UI test harness, ship each font once and use a smaller logo.
- **Safer release pipeline.** Only a short publish step can write to GitHub, and published releases can never have their files replaced.
- **Encrypted signing-key backups.** The release signing key's backup is now protected with a passphrase.

Validation: see the release run. The app, portable and installer checks must all pass before this release is signed.
