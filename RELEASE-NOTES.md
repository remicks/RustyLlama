# RustyLlama v0.1.15

- Save settings stays visible below the scrollable Settings page, with confirmation after saving.
- Sidebar mode now sits in the navigation footer, matching Rusty's PC Toolkit v0.14.16.
- Check for updates is available directly above Exit in the tray menu and opens Updates to run a check.

The fixed settings footer works at normal and compact widths. Sidebar and overlay sections retain their own Apply controls. The tray command shares the existing update check and still requires confirmation before installing an update.

Validation: 157 application checks passed locally with registry tests explicitly skipped in the restricted environment. Dark and light settings layouts were rendered at normal and compact widths, at both scroll extremes. GitHub Actions repeats the full application suite and announcement checks before publishing. Local dependency vulnerability scanning remains blocked by environment permissions.
