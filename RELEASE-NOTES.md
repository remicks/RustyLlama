# RustyLlama v1.0.5

- Runtime installation now refuses to overwrite an existing or newly appeared destination rather than recursively removing unrecognized files.
- Model downloads only resume or clean up recognized matching partial-download state, reject linked paths, and require identity encoding for sequential transfers.
- Installed runtime discovery now checks that the marker, directory identity, and executable agree and rejects linked paths.
- Guided-model metadata reads now have a bounded per-read timeout to stop stalled responses.
- Added acquisition safety regression tests. Existing model profiles and download sources are unchanged.
