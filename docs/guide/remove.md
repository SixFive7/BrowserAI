<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# Remove BrowserAI

This page takes BrowserAI off your PC, and says what stays behind and how to delete that.

## Before you remove it

**The session folders stay where the agents made them, and they can hold logins.** One kind does not stay: a session inside `%LocalAppData%\BrowserAI` goes with that folder when you answer *Yes* in step 3 below. BrowserAI's **Storage** page lists every one it knows, with a button that opens it. Go through that list first, because the page is gone afterwards. You can delete a folder in Explorer. A copy you made of a session folder is not on the list until an agent has opened it.

## Remove it

1. Open Windows **Settings**, then **Apps**, then **Installed apps**.
2. Find **BrowserAI**, and choose **Uninstall**.
3. Answer the question whether to delete `%LocalAppData%\BrowserAI` too. That folder has the downloaded browsers, the list of your sessions, the settings and the log. **If an agent made a session inside it, that session is deleted with it.** Session folders anywhere else stay.

BrowserAI closes its browsers, takes its entry and its approval out of every AI app, and removes its program, its task in Task Scheduler and its place on your PATH. If an app still lists `browserai` afterwards, take it out in that app's settings.

To remove it without a window, run `%LocalAppData%\BrowserAI.app\Update.exe --uninstall --silent`. That asks nothing and keeps `%LocalAppData%\BrowserAI`.

## What stays

| What | Where | What to do |
|---|---|---|
| Session folders | Where the agents made them | Delete them in Explorer |
| Browsers, settings and log, when you kept them | `%LocalAppData%\BrowserAI` | Delete the folder |
| A project file of yours that names BrowserAI | `.mcp.json` or `.codex\config.toml` in the project | [Take the entry out by hand](ai-apps.md#project-files-that-name-browserai) |
| The log of the installer and the updater | `%LocalAppData%\velopack\velopack_BrowserAI.app.log` | Delete it if you want |

## Only stop it for a while

- **Keep it out of one app**: switch that app off on the page [Your AI apps](ai-apps.md#change-it-on-browserais-page). An entry in [a project's own file](ai-apps.md#project-files-that-name-browserai) stays.
- **Stop it until you sign in again**: open Task Scheduler and end the task whose name begins with `BrowserAI.app sign-in`. Every browser it opened closes. **BrowserAI** in the Start Menu starts it again.
- **Keep it from starting at all**: disable that task. It then does not start from the Start Menu either, until you enable the task again.

---

Previous: [If something goes wrong](troubleshooting.md) | Next: [For an AI agent](../reference/for-agents.md) | [All pages](../README.md)
