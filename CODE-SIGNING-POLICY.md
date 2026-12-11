# Code signing policy

**Status: programs are not code-signed; update checksums are signed.**

RustyLlama's programs don't carry a Windows code signing certificate, so Windows may show "Unknown publisher" or a SmartScreen warning. A certificate costs money every year, and the free SignPath Foundation program isn't available to these projects, so there are no plans to code-sign for now.

## Signed update checksums

- Every release publishes `SHA256SUMS.txt`, the SHA-256 of each release file, and `SHA256SUMS.txt.sig`, an ECDSA P-256 signature of that list.
- The private signing key is kept offline on the maintainer's PC, encrypted for the maintainer's Windows account. It is never uploaded to GitHub, its secrets or its workflows.
- The signed text names this repository (`remicks/RustyLlama`) and the release tag, so a signature can't be reused for another release.
- RustyLlama's Install update checks the signature with the public key built into the app (`RustyLlama.Core/UpdateSignature.cs`) before downloading the update, then checks the download against the signed list. A release with a missing or wrong signature is never downloaded or installed in-app.
- So someone who took over the GitHub account or the release workflow could publish files, but couldn't get them installed through the in-app updater.

## Checking a download yourself

1. Download the file and `SHA256SUMS.txt` from the same release.
2. In PowerShell, run `Get-FileHash .\<file>` and compare the hash with the file's line in `SHA256SUMS.txt`.

## How releases are built

- The source is public, licensed under [GPL-3.0](LICENSE).
- Every release is built by GitHub Actions ([release.yml](.github/workflows/release.yml)) from a commit on `main`, on a GitHub-hosted Windows runner, and runs the automated checks.
- The workflow creates the release as a draft. The maintainer then runs [Sign-Release.ps1](Sign-Release.ps1) on their own PC. It checks that the draft was built from the current `main` commit and that every file matches `SHA256SUMS.txt`. Then it signs the list, uploads the signature, publishes the release and checks the public signature again. Publishing sends the Discord announcement.
- Third-party files keep their own publishers' signatures. llama.cpp, stable-diffusion.cpp, the WebView2 Runtime and model weights aren't included in RustyLlama releases; you choose and download them separately.

## Team roles

| Role | Members |
|---|---|
| Committers and reviewers | [remicks](https://github.com/remicks) |
| Approvers | [remicks](https://github.com/remicks) |

Everyone with one of these roles uses two-factor authentication on GitHub.

## Privacy policy

RustyLlama has no telemetry, analytics or advertising. Local models run on your PC, and their server listens only on 127.0.0.1 with a per-session key. RustyLlama connects to other systems only in these cases:

- **Update checks:** at startup, at most once every 20 hours, RustyLlama reads the public release list from GitHub's API. This is on by default and can be turned off in Settings or the setup wizard. You can also check by hand.
- **Downloads you start:** RustyLlama updates and the llama.cpp and stable-diffusion.cpp runtimes from their GitHub releases, and models from Hugging Face.
- **Cloud chat (optional):** only after you add your own Anthropic or OpenAI API key, and only for chats that use those models. Your messages, and web searches when you turn on the Web toggle, go to that provider under your account and its terms. API keys are stored encrypted for your Windows account.

Chats, settings, keys and logs stay on your PC unless you share them yourself.

## Reporting a problem

If you think a RustyLlama file or release was tampered with or is malicious, open an issue at [github.com/remicks/RustyLlama/issues](https://github.com/remicks/RustyLlama/issues). Don't attach the suspicious file itself; give its name, version and SHA-256 hash.
