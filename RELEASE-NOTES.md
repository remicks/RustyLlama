# RustyLlama v0.3.7

Makes the app look and behave the same everywhere, and fixes one bug from v0.3.6.

**Fixed**
- **Waking a model that was unloaded for being idle works again.** In v0.3.6 your next message stopped the model again while it was starting. This only affected **Unload the local model when it's idle**, which is off by default.

**Settings**
- **One Save for the whole page.** The separate Apply buttons for sidebar, replies and overlay are gone, and "Run when I sign in" and "Save chats" no longer save the moment you click them. **Save settings** saves every section; **Discard changes** puts the page back.
- **Leaving Settings with unsaved changes asks** whether to save them, instead of quietly losing them.
- The page is now in clear sections: **Setup and runtime** (with the model download folder), **Startup and tray**, then Sidebar mode, Replies, Cloud models and saved chats, Portable and USB, Usage overlay and Quick chat bar.

**Dialogs**
- Guided local setup, Engine dashboard, Model advisor, Context preview, Model storage, Compare models and the copy/install windows now share one layout: a heading, labelled fields, a dark title bar in dark mode, and the buttons at the bottom right with **Close** last. **Esc** closes them, or cancels the work that's running.
- The main action in each dialog is highlighted, for example **Test and add model** and **Run comparison**.
- Guided local setup shows a test result in the window instead of a separate message box.

**Names, titles and wording**
- Each page's title is now the same as its name in the navigation, and pages no longer repeat their title as a heading.
- Each tool has one name everywhere: Model advisor, Engine dashboard, Guided local setup, Model storage, Compare models and Context preview. Buttons that open a window end in "…".
- Separators are now consistently "·", and labels like "Show / hide" and "Cancel / close" were reworded.
- The Updates page now describes the signed checksums correctly; it still said releases weren't signed.

**Main window**
- The model status card shows only on Chat and Your models, and the local model picker in it is now labelled **Local model**. Page messages such as "Settings saved." appear on their own page.
- Your models has an **Edit profile** heading, and **Delete profile** sits next to **Save profile**, away from the tool buttons. Engine dashboard is listed once, under Your models.
- Status lines use neutral text. Problems show in a red error colour that suits the theme, and the usage overlay's status dot uses the same colours.
- Busy notices (for example, "Finish the active reply first") now appear on the page instead of as a message box. Delete prompts default to **No**.

**Chat and setup**
- The chat page's **Clear chat** button is gone; it did the same as **New chat** (Ctrl+N still works). The attach button uses a Windows icon instead of an emoji, and screen readers no longer read out the whole conversation as it updates.
- The setup wizard no longer claims that nothing ever leaves your PC; it explains that cloud models are optional. **Choose a GGUF file…** is now a button rather than the last item in the list, so arrowing through the list no longer opens a file dialog. **Next** on the Runtimes step installs the runtime you chose (it says **Install and continue**), so it can't be skipped by accident.
- Consent checkboxes are plain checkboxes, and settings are switches.

**Accessibility**
- Navigation buttons, tabs and fields now have screen-reader names, and labels are linked to their fields in the dialogs.

Validation: all 273 automated checks pass, or 280 with the real GPU test. The app, portable and installer UI tests pass, and the real settings files and startup entry are unchanged. The UI test now exits with an error code when it fails. That's how the v0.3.6 wake bug turned up: the earlier test script only looked at the exit code, which was always 0.
