# RustyLlama v0.1.16

- The quick chat bar has a RustyLlama header beside the llama icon.
- Its "Ask your local model…" placeholder now lines up exactly with where typing starts.
- When no model is running, a model picker sits next to Start model so you can choose which one to load.

Choosing a model in the quick chat bar selects it the same way as the main model picker, then starts it. The picker only appears when no model is running, Gaming mode is off and at least one model is set up.

Validation: all application checks and the isolated WPF/WebView UI tests passed locally, including a check that the placeholder sits within 1 px of the caret and that the model picker appears with no model running. GitHub Actions repeats the complete checks before publishing this release.
