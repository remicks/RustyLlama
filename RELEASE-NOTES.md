# RustyLlama v0.2.1

- **Projects:** group chats under a project with its own instructions and reference files. Pick the project in the chat toolbar, or start a new chat in it from the Projects page.
- **Memory:** keep short facts every model should know about you, on a new Memory page. A Remember button under each chat message copies it there to edit and save.
- **Web search:** a 🌐 Web toggle lets Claude and OpenAI models search the web while answering, with sources listed after the reply and the number of searches shown.

Memory is off until you turn it on, and nothing is remembered without you pressing Remember. Projects, memories and attached files stay on your PC and are sent only as part of a chat with a ☁ cloud model. Web search is billed by Anthropic or OpenAI per search, on top of tokens, and isn't available for local models.

Validation: all application checks and the isolated WPF/WebView UI tests passed locally, including creating projects and chatting in them, saving memories and the Remember action, and the web search toggle. The tests use fake keys and do not call any cloud API, so live web searches were not exercised. GitHub Actions repeats the complete checks before publishing this release.
