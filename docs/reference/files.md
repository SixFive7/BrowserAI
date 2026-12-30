<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Reference

# Files and folders

This page goes through every file and folder that BrowserAI makes on your PC, and says which you can delete.

`%LocalAppData%` stands for `C:\Users\<you>\AppData\Local`. Type it in the address bar of Explorer as it is written here.

## The program

| Path | What it is |
|---|---|
| `%LocalAppData%\BrowserAI.app\current\BrowserAI.exe` | The program. Your AI apps and the Start Menu start this one file |
| `%LocalAppData%\BrowserAI.app\current\payload` | Its own copies of Node, of Playwright's browser server and of RegisterAI, which writes the entries in your AI apps |
| `%LocalAppData%\BrowserAI.app\packages` | Downloaded updates |
| `%LocalAppData%\BrowserAI.app\Update.exe` | The updater and uninstaller |
| `%LocalAppData%\velopack\velopack_BrowserAI.app.log` | The log of the installer and the updater |

Do not put anything of your own in `BrowserAI.app`: a repair deletes it.

## The data

Everything here stays over an update and a new install. An uninstall asks whether to delete it.

**Look for sessions before you delete a folder from this table.** An agent can have made one in any of them, and it goes with the folder. A folder that holds a file `browserai.data`, or `browserai.json` from before 1.0.0, is a session: move it out first.

| Path in `%LocalAppData%\BrowserAI` | What it is | Can you delete it? |
|---|---|---|
| `browsers\` | The downloaded Chromium and Firefox | Let [a reinstall](../guide/troubleshooting.md#a-browser-is-broken) do it, which deletes no session. To delete it yourself, close every session first. The next session downloads what it needs |
| `index\` | The list of where the session folders are, for the Storage page | Better not. Every session is then missing from the Storage page until an agent opens it again |
| `logs\` | BrowserAI's log, one file or more for each day and 128 MB a day at most. A file goes by itself after 30 days | Yes |
| `settings.json` | What you chose on the page Your AI apps | Yes. BrowserAI is then set up again in every app, also one you had switched off, with the approval |
| `own-code.txt` | Whether agents may run [their own code on this PC](settings.md#settings-on-browserais-page): `on` or `off` | Yes. It is then off |
| `mcp-registration.json` | What BrowserAI did last in each AI app, and why a set-up failed | Yes |
| `tool-lists\` | The list of tools each app was last given | Yes |
| `instances\`, `background\` | What the running BrowserAI keeps about itself and its sessions | No |
| `last-update-check.txt`, `update-*.txt`, `page-listener.txt` | Small notes: the last look for an update, tries that failed, notifications, the page's address | They come back by themselves |

**To find a moment in the log**, go by the names of the files. In `browserai-20270304-001.log` stand the year, the month and the day, and a number that begins at `000` and goes up when a file is full. The day and the times are in UTC, which can be hours away from your own clock, so look in the file of the day before or after too. Old files go when BrowserAI starts, 30 days after their last line.

## Other places on your PC

| Place | What is there |
|---|---|
| Task Scheduler | A task named `BrowserAI.app sign-in` and a code, which starts BrowserAI when you sign in |
| Your user's PATH | `%LocalAppData%\BrowserAI.app\current` |
| The settings of each AI app | One entry named `browserai`, and the [approval of its tools](../guide/ai-apps.md#let-it-ask-you-first) |
| The Start Menu, and *Installed apps* in Windows Settings | **BrowserAI** |
| Your user's part of the registry | The link type `browserai:` and the notifications |

BrowserAI writes nothing for other users of the PC and nothing that needs administrator rights.

## A session's folder

An agent chooses where it is. Inside it:

| Path | What it is |
|---|---|
| `browserai.data` | The session's record: its purpose, its settings and the log of every call. A SQLite database, with `browserai.data-wal` and `browserai.data-shm` beside it while it is open |
| `browserai.lock` | Says who has the session open |
| `profile\` | The browser's profile: logins, cookies, site data, open tabs. Other accounts on the PC cannot open one that BrowserAI made here. One that [was there already](../guide/privacy.md#what-a-session-folder-holds) keeps the permissions it had |
| `output\` | Everything a browser tool writes, and every downloaded file. The browser tools read files only from here, but for `browser_run_code_unsafe`, which is off until you switch it on |
| `downloads\` | A download that is still on its way |
| `temp\` | The browser's temporary files |

A file in `output` keeps the name the agent gave it, and a name used twice overwrites. These have names of their own:

| Name in `output` | What it is |
|---|---|
| `page-<time>.png`, `.jpeg` or `.webp` | A screenshot without a name |
| `console-<time>.log` | What a tab's page wrote to its console, made by itself |
| `session-<time>\session.md` | The transcript of one run, with `transcript` on |
| a file ending in `.har` | The network recording of one run, with `captureNetwork` on |
| `traces\` | Recordings for Playwright's trace viewer |

You can delete a session's folder in Explorer once its browser is closed and the conversation that used it has ended. BrowserAI holds it until then. Move out any other session that lies inside it first: Explorer deletes that one too. [Privacy and safety](../guide/privacy.md#what-can-hold-a-password-or-a-login) says which files can hold a password.

---

Previous: [Phones and tablets by name](devices.md) | Next: [Limits](limits.md) | [All pages](../README.md)
