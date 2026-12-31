<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# Remove BrowserAI

This page takes BrowserAI off your PC, and says what stays behind and how to delete that.

## Before you remove it

**Close your sessions first.** The uninstaller ends BrowserAI at once, so a browser that is still open is not closed properly, and a login of the last half minute can be lost. Ask your agents to close their sessions. The page **Conversations and browsers** shows which are still open.

**The session folders stay where the agents made them, and they can hold logins.** Two kinds do not stay. A session inside `%LocalAppData%\BrowserAI` goes with that folder when you answer *Yes* in step 3 below. One inside `%LocalAppData%\BrowserAI.app`, where only versions up to 2.1.0 made any, goes in every case, so move it out first. BrowserAI's **Storage** page lists every one it knows, with a button that opens it. Go through that list first, because the page is gone afterwards. You can delete a folder in Explorer once its browser is closed and the conversation that used it has ended. A copy you made of a session folder is not on the list until an agent has opened it.

## Remove it

1. Open Windows **Settings**, then **Apps**, then **Installed apps**.
2. Find **BrowserAI**, and choose **Uninstall**.
3. Answer the question whether to delete `%LocalAppData%\BrowserAI` too. That folder has the downloaded browsers, the list of your sessions, the settings and the log. **If an agent made a session inside it, that session is deleted with it.** The question waits about half a minute. Without an answer the folder stays, and it also stays without a question when the steps before it took too long.

BrowserAI takes its entry and its approval out of every AI app, and removes its program, its task in Task Scheduler and its place on your PATH. What it could not remove is in the table below. If an app still lists `browserai` afterwards, take it out in that app's settings. For Claude Code it cleans one settings folder: the one that the variable `CLAUDE_CONFIG_DIR` names for the uninstaller, and without it `.claude` in your user folder. When you use more of them, clean the others yourself: take out the entry `browserai` under `mcpServers` in `.claude.json`, and the rule `mcp__browserai__*` under `permissions.allow` in `settings.json`. Both files are in the folder that the variable names. Without the variable, `.claude.json` is in your user folder itself and `settings.json` in the folder `.claude` there.

To remove it without a window, run `%LocalAppData%\BrowserAI.app\Update.exe --uninstall --silent`. That asks nothing and keeps `%LocalAppData%\BrowserAI`. The folder `%LocalAppData%\BrowserAI.app` goes a few seconds after that command has ended. A script that installs BrowserAI again waits for that, but not longer than a minute: when another program has `Update.exe` open, the folder stays. Let the script stop then and name the folder. The table below says what to do with it.

## What stays

| What | Where | What to do |
|---|---|---|
| Session folders | Where the agents made them | Delete them in Explorer |
| Browsers, settings and log, when you kept them | `%LocalAppData%\BrowserAI` | Delete the folder |
| Data that could not be deleted, because a program had it open or the time ran out | `%LocalAppData%\BrowserAI`, or a folder beside it whose name is `BrowserAI.deleting-` and then exactly 32 digits and letters | Delete the folder. When you install BrowserAI again, it deletes the second one itself. A folder with a longer name, such as one that ends in `- Copy`, is not made by BrowserAI: look what is in it first |
| A folder with only `Update.exe` in it, when another program had that file open at the end | `%LocalAppData%\BrowserAI.app` | Close that program and delete the folder. BrowserAI can be installed again after that |
| Its place on your PATH, when Windows gave no safe way to change that | The entry that ends in `\BrowserAI.app\current` | In Windows, open **Edit environment variables for your account**, choose **Path** and delete that entry |
| A project file of yours that names BrowserAI | `.mcp.json` or `.codex\config.toml` in the project | [Take the entry out by hand](ai-apps.md#project-files-that-name-browserai) |
| The log of the installer and the updater | `%LocalAppData%\velopack\velopack_BrowserAI.app.log` | Delete it if you want |

## Only stop it for a while

- **Keep it out of one app**: switch that app off on the page [Your AI apps](ai-apps.md#change-it-on-browserais-page). An entry in [a project's own file](ai-apps.md#project-files-that-name-browserai) stays.
- **Stop it until you sign in again**: open Task Scheduler and end the task whose name begins with `BrowserAI.app sign-in`. Every browser it opened closes. **BrowserAI** in the Start Menu starts it again.
- **Keep it from starting at all**: disable that task. It then does not start from the Start Menu either, until you enable the task again. An update leaves the task as you set it.

---

Previous: [If something goes wrong](troubleshooting.md) | Next: [For an AI agent](../reference/for-agents.md) | [All pages](../README.md)
