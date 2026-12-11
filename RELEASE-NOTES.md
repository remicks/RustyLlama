# RustyLlama v0.3.5

- **Signed updates.** Every release's checksum list (`SHA256SUMS.txt`) is now signed with a RustyLlama release key that's kept offline on the maintainer's PC and is never stored on GitHub. The signature is published next to it as `SHA256SUMS.txt.sig`.
- **Install update checks the signature first.** Before downloading anything, RustyLlama checks the signature with the public key built into the app. If a release isn't signed, or its signature doesn't match, Install update won't download it and the Updates page says to use the release page instead.
- **Why it matters.** Before, the updater trusted whatever checksum list was published with the release. Now, even someone who took over the GitHub account or the release workflow couldn't push a fake update through RustyLlama.
- **What hasn't changed.** RustyLlama's programs still aren't code-signed, so Windows may still show "Unknown publisher". Restore previous version works as before.
- **Updating to 0.3.5** works the same as before. From 0.3.5 on, Install update only accepts signed releases.

Validation: update tests cover signed and unsigned releases, signatures for another tag, another key or a changed list, malformed signatures, the built-in key and the signing script's format.
