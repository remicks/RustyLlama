# RustyLlama v1.0.0

- Fresh installs now go to `%LOCALAPPDATA%\Degenerate Apps\RustyLlama`. No admin rights are required.
- Existing installations upgrade in place. Settings, chats, models and runtimes stay where they are.
- Setup groups the Start menu shortcut under **Degenerate Apps** and leaves unrelated shortcuts alone.

Existing custom install paths and Windows sign-in settings are kept. The portable ZIP and portable data layout are unchanged.

RustyLlama's installer and app binaries are not Authenticode-signed, so Windows may show an unknown publisher. The release checksums are signed separately. The in-app updater still verifies the checksum signature and the ZIP hash before installing an update. See the [code-signing policy](CODE-SIGNING-POLICY.md).
