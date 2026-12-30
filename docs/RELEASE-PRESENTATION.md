# Release presentation

- Keep the application binaries, release tag, signed checksums and signature unchanged.
- Use current version-specific cover art under `docs/media/release-<tag>.png`, derived from this project's existing public logo. Artwork is a cover, not a screenshot or evidence of performance.
- Confirm the version and exact artifact names against the published GitHub release before writing links. Keep every technical release note, verification instruction and security limitation.
- Use an immutable commit SHA containing the cover, not mutable main, in the release body:
  `https://raw.githubusercontent.com/remicks/RustyLlama/<commit-sha>/docs/media/release-<tag>.png`.
- A short playful opener is optional. Do not invent features, benchmark results, guarantees or release dates.
- Only use real screenshots taken from a synthetic fixture, with provenance recorded (commit, fixture/harness, environment, no user accounts/private data). Clearly label non-UI artwork. If screenshots are not available, simply omit them.
- Editing visual-only release notes is not a new version or new announcement. Do not republish tags or assets merely to change presentation.
