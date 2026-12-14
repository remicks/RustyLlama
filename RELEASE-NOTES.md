# RustyLlama v0.5.1

Quick Chat clipboard privacy fix.

- Clipboard actions read the current clipboard only when you click an action and the RustyLlama-managed local model is selected and ready.
- Cloud models and connected engines cannot use clipboard actions. Opening the bar never captures clipboard text.
- Clipboard prompts and replies stay out of conversation history, follow-ups and Open in chat. You can still copy the reply yourself.
- Typed Quick Chat uses the selected model as before.
