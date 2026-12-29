<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# Install BrowserAI

This page puts BrowserAI, the program that gives an AI app a web browser of its own, on your Windows PC.

## What you need

- **64-bit Windows 11, on an Intel or AMD processor.** BrowserAI was not tried on Windows 10 or on Arm.
- **An AI app that can use it.** Claude Code, Codex and DeepSeek Harness are set up by the installer. [Another app](ai-apps.md#set-up-another-app) that can start a local MCP server can be set up by hand.
- **A user profile on this PC itself.** A profile that your organisation keeps on a network drive is [refused](../reference/limits.md#folders-it-refuses).
- **An internet connection and about 1.1 GB of free disk space** for BrowserAI's own Chromium, which is downloaded [when a session first needs it](first-session.md#the-first-time-takes-longer).

You need nothing else: no Node, no .NET, no Chrome and no administrator rights.

Decide first whether you accept these six things:

- BrowserAI runs in the background from the moment you sign in to Windows, and installs its own updates.
- Your AI apps may use every BrowserAI tool without asking you first, until you [take that approval back](ai-apps.md#let-it-ask-you-first). DeepSeek Harness never asks. One tool can do on your PC what any program of yours can, because it runs code of the agent's own. It is off until you [switch it on](ai-apps.md#change-it-on-browserais-page).
- What the agent reads in the browser goes to the AI app you use, as everything else it reads does.
- A page in BrowserAI's Chromium can read and replace what is on your clipboard. [Privacy and safety](privacy.md#what-a-web-page-may-do) has the rest of what a page may do.
- The browser is Chrome for Testing, Google's Chrome for automated work, and not the Google Chrome you know. Copy-protected video, such as Netflix, does not play in it, and a site that insists on Google Chrome may refuse it. [Limits](../reference/limits.md#sites-that-may-not-work) has more.
- Session folders hold logins. [Privacy and safety](privacy.md) says who can read them.

## Install it in three steps

1. **Download [`BrowserAI.exe`](https://github.com/SixFive7/BrowserAI/releases/latest/download/BrowserAI.exe)** from [the latest release](https://github.com/SixFive7/BrowserAI/releases/latest). It is about 69 MB. It is not signed: it has no certificate that tells Windows who made it.
2. **Run it, if you trust the download.** Windows may say that it protected your PC. Choose *More info* and then *Run anyway*.
3. **Wait for BrowserAI's page.** It opens in your own browser when the install is done. Look there at **Your AI apps**: each app's card says whether BrowserAI is set up in it. **BrowserAI** in the Start Menu opens the page again at any time.

Then **start a new conversation in your AI app**. An app looks for new tools when a conversation starts, so one that was already open does not see BrowserAI yet:

| App | What to do |
|---|---|
| Claude Code | Start a new conversation, or close the one you have and open it again |
| Codex | Start a new conversation |
| DeepSeek Harness | Start a new conversation. An app that is running finds BrowserAI within seconds |

[Your first session](first-session.md) goes on from here.

### If Windows does not let you run it

Smart App Control, a part of Windows 11, can block an unsigned program without offering *Run anyway*. So can the rules of the organisation that manages your PC. BrowserAI cannot change either. Ask whoever manages the PC.

## What the installer does

It installs for you alone and not for other users of the PC. It sets BrowserAI up in each AI app it finds: one entry in that app's own settings, for all your projects, and the approval to use the tools without asking. An app you do not have is skipped. [Your AI apps](ai-apps.md) explains both.

This is all it puts on your PC:

| What | Where |
|---|---|
| The program, with its own copy of Node and of Playwright's browser server | `%LocalAppData%\BrowserAI.app` |
| The browsers, the list of session folders, the settings and the log | `%LocalAppData%\BrowserAI` |
| The start at sign-in | A task in Task Scheduler, named `BrowserAI.app sign-in` and a code |
| A place on your PATH, so that an app can find the program by its name | `%LocalAppData%\BrowserAI.app\current`, for your user only |
| **BrowserAI** in the Start Menu and under *Installed apps* | Your user's part of Windows |
| A link type of its own, `browserai:`, and its notifications | Your user's part of the registry |
| One entry, and the approval of its tools | The settings of each AI app |
| The log of the installer and the updater | `%LocalAppData%\velopack\velopack_BrowserAI.app.log` |
| The session folders | Wherever the agents make them |

[Files and folders](../reference/files.md) goes through each of them.

## Install it again, or install another version

Run the installer again when BrowserAI is damaged or gone. A box says that BrowserAI is already installed and offers *Repair* for the same version, *Update* from an older one or *Downgrade* from a newer one.

**When you choose that, the installer ends the running BrowserAI and every browser it has open.** Let your agents finish first. The session folders stay, and an agent opens each one again.

*Repair* and *Update* keep the logins in them. *Downgrade* can cost logins, because an older browser cannot always read what a newer one wrote: read [Go back to an older version](updates.md#go-back-to-an-older-version) first.

An install over another one keeps your data in `%LocalAppData%\BrowserAI`. It deletes anything you put inside `%LocalAppData%\BrowserAI.app` yourself.

`BrowserAI.exe --silent` installs with no window and no question, also over a BrowserAI that is there. Its page does not open at the end: open **BrowserAI** from the Start Menu.

---

Next: [Your first session](first-session.md) | [All pages](../README.md)
