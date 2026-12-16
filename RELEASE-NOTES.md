# RustyLlama v1.0.1

- A project's permission for a cloud model now keeps working after you change or re-save the API key, or switch to another account's key for the same provider. A connected server's permission survives a re-saved credential, but not a new endpoint or model. Project files no longer store anything derived from a key; older rules move over the first time they are used with the current key.
- When project instructions, files or memory are held back from a cloud or connected server, the chat now says so once per chat and explains how to share them.
- A send stopped because the destination changed now puts the message, files and chat back as they were, so nothing is saved that wasn't sent.
- Quick Chat stays on screen while its destination review is open, so the reply no longer streams into a hidden window.
- **Start with Windows** in a portable or development copy can no longer remove or take over the installed copy's sign-in entry. The switch shows as unavailable while another copy owns it.
- Screen readers hear when a reply changes phase, with a reminder every 30 seconds, instead of the elapsed time twice a second. The remove-attachment button and pinned saved chats have clearer names.
- Project and preset saves report failures instead of claiming success. Cloud keys are decrypted once per send.

RustyLlama's installer and app binaries are not Authenticode-signed, so Windows may show an unknown publisher. The release checksums are signed separately. The in-app updater still verifies the checksum signature and the ZIP hash before installing an update. See the [code-signing policy](CODE-SIGNING-POLICY.md).
