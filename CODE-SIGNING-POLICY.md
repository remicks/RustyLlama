# Code signing policy

**Status: not signed yet.** RustyLlama is applying to the [SignPath Foundation](https://signpath.org) free code signing program for open-source projects. Until signing starts, releases are unsigned and Windows may show "Unknown publisher". When signed releases start, this page will say:

> Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

## What gets signed

Only files built from this repository:

- `RustyLlama-Setup-<version>-x64.exe`
- RustyLlama's own executables, in the installer and in `RustyLlama-<version>-win-x64.zip`

Third-party files are never signed with the RustyLlama certificate. llama.cpp, stable-diffusion.cpp, the WebView2 Runtime and model weights are not included in RustyLlama releases. Users choose and download them separately, and they keep their own publishers' signatures and licenses.

## How releases are built

- The source is public, licensed under [GPL-3.0](LICENSE).
- Every release is built by GitHub Actions ([release.yml](.github/workflows/release.yml)) from a commit on `main`, on a GitHub-hosted Windows runner, and published with a `SHA256SUMS.txt` list. Local builds are for testing only.
- Once signing is set up, the signing step will run inside the release workflow, and each signing request will need manual approval before the signed files are published.

## Team roles

| Role | Members |
|---|---|
| Committers and reviewers | [remicks](https://github.com/remicks) |
| Approvers | [remicks](https://github.com/remicks) |

Everyone with one of these roles uses two-factor authentication on GitHub and SignPath.

## Privacy policy

RustyLlama has no telemetry, analytics or advertising. Local models run on your PC, and their server listens only on 127.0.0.1 with a per-session key. RustyLlama connects to other systems only in these cases:

- **Update checks:** at startup, at most once every 20 hours, RustyLlama reads the public release list from GitHub's API. This is on by default and can be turned off in Settings or the setup wizard. You can also check by hand.
- **Downloads you start:** RustyLlama updates and the llama.cpp and stable-diffusion.cpp runtimes from their GitHub releases, and models from Hugging Face.
- **Cloud chat (optional):** only after you add your own Anthropic or OpenAI API key, and only for chats that use those models. Your messages, and web searches when you turn on the Web toggle, go to that provider under your account and its terms. API keys are stored encrypted for your Windows account.

Chats, settings, keys and logs stay on your PC unless you share them yourself.

## Reporting a problem

If you think a signed RustyLlama file was misused or is malicious, open an issue at [github.com/remicks/RustyLlama/issues](https://github.com/remicks/RustyLlama/issues). Don't attach the suspicious file itself; give its name, version and SHA-256 hash. Confirmed misuse will be reported to SignPath so the signature can be revoked.
