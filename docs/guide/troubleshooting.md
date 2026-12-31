<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# If something goes wrong

This page lists what can go wrong with BrowserAI, how you recognise it, and what to do.

| What you see | Go to |
|---|---|
| The agent says it has no BrowserAI tools | [The agent does not see BrowserAI](#the-agent-does-not-see-browserai) |
| The agent says that BrowserAI is not running or does not answer | [BrowserAI is not running](#browserai-is-not-running) |
| BrowserAI's page says that an app could not be set up | [An app was not set up](#an-app-was-not-set-up) |
| The app still asks before each call, or stopped asking | [Your AI apps](ai-apps.md#let-it-ask-you-first) |
| A browser does not start, or a video does not record | [A browser is broken](#a-browser-is-broken) |
| A site refuses the agent | [A site does not let the agent in](#a-site-does-not-let-the-agent-in) |
| A session is "in use" | [A session is in use](#a-session-is-in-use) |
| The message that an update failed, or that another program is in the way | [Updates](updates.md#when-another-program-is-in-the-way) |
| BrowserAI has disappeared | [BrowserAI is gone](#browserai-is-gone) |

## The agent does not see BrowserAI

1. Start a **new conversation**. An app looks for new tools when a conversation starts.
2. If BrowserAI was updated while the conversation was open, see [After an update](updates.md#after-an-update).
3. Open **BrowserAI** from the Start Menu and look at **Your AI apps**. The app's card has to say *Set up for all your projects*. If it does not, it says what is wrong. Press its button when the entry is missing or needs repair. When the app itself has switched BrowserAI off, or a rule of yours refuses it, change that in the app.
4. If the app was not found on your PC, see [where BrowserAI looks](ai-apps.md#where-browserai-looks-for-the-apps).

## BrowserAI is not running

Open **BrowserAI** from the Start Menu. That starts it when it is not running. When it runs and gives no sign of life for two and a half minutes, it is ended and started anew, which closes every browser it drives. A box tells you so meanwhile. After one sign of life it is not ended, however long its page takes, and its browsers stay open. When no page opens, a box says why, and what to do.

An agent cannot start it: only you can, or Windows at your next sign-in, with the task that the installer made in the Task Scheduler. After an update BrowserAI starts by itself, which can take some minutes on a busy PC.

- **The task is disabled.** The agent's answer and the box say so and name the task. Enable it in Task Scheduler, under *Task Scheduler Library*, and open BrowserAI again.
- **The task is missing.** Opening BrowserAI from the Start Menu puts it back when BrowserAI is not running. When you delete the task while it runs, it does not start at your next sign-in, and opening it from the Start Menu then puts the task back.
- **The answer names another Windows account.** A program of that account has taken a name that BrowserAI needs, and BrowserAI tells it nothing. End that program or restart the PC, and open BrowserAI again.
- **It crashed.** The answer names the log. Open BrowserAI, and please [report it](#report-it) with that log.

## An app was not set up

The app's card on **Your AI apps** says why, and `%LocalAppData%\BrowserAI\mcp-registration.json` says the same. When the app or your PC was too slow at a start of BrowserAI or after you turned a switch, or another program had BrowserAI's settings open at a start, BrowserAI looks at your apps again by itself after ten minutes, and then after longer pauses. It does not repeat a switch that it could not save, nor the button on the card: look at the page, and turn the switch or press the button again when it is still needed. If it fails again, [set the app up by hand](ai-apps.md#set-up-an-app-by-hand): the card shows the exact line for your PC where the app has a command for it.

If the page says that BrowserAI's settings could not be read, press **Reset to defaults** there. The old file is kept. BrowserAI then goes back to what a new install has: it is set up in every app it finds, also one you had switched off, and those apps may use its tools without asking.

## A browser is broken

Read the answer first: for some faults in the list below a new download does not help. For a browser that is there and broken, tell the agent: *Reinstall BrowserAI's Chromium*, or *Firefox*. It calls `browserai_reinstall_browser`, which deletes that browser and downloads it again. All sessions have to be closed for that, also those of the other browser. Closing is enough: they keep their logins.

- **A video does not record** in Firefox: ask for a reinstall of `shared`. That is the small video program that both browsers use.
- **A download that failed** is answered with the reason, such as a full disk. BrowserAI waits five minutes before the next try.
- **A download that writes nothing for ten minutes** is stopped. A slow one goes on.
- **A company's proxy or certificate** needs nothing from you when it is set in Windows: the download uses it, and the browsers do too. Only a SOCKS proxy does not work for the download.
- **A proxy that asks for a name and password** stops the download. Set the environment variable `HTTPS_PROXY` of your Windows account to `http://name:password@host:port`, and sign out of Windows and in again. In the name and the password, write `#` as `%23`, `/` as `%2F`, `?` as `%3F`, `\` as `%5C`, `@` as `%40`, `:` as `%3A` and `%` as `%25`.
- **The answer says that BrowserAI refused the download**: the network or its proxy did not let BrowserAI through to the site, and answered in its place. BrowserAI takes a browser only from the sites of Playwright. Use another network, or ask whoever manages the proxy.
- **The answer names a folder in a policy**, `UserDataDir`: an administrator has set one profile folder for every Chrome for Testing on the PC. All sessions would then share one set of logins, so BrowserAI refuses to work with such a browser. Only whoever manages the PC can change it. Firefox is not affected.
- **The answer says that the session's profile folder cannot be used**: it has what Windows said about that folder. Give your account its rights back, or use a new session.

## A site does not let the agent in

- **It asks for a login**: [sign in yourself](sign-in.md) in a visible window.
- **It shows a puzzle, or refuses the browser**: ask for a visible window and solve the puzzle yourself. Some sites refuse every automated browser, and BrowserAI has no way round that.
- **It says that you need Google Chrome, or a film does not play**: the browser is [Chrome for Testing](../reference/limits.md#sites-that-may-not-work), which does not play copy-protected video. Use your own browser for that site.
- **It is one of your own test sites, with a certificate of its own**: ask the agent to open the session with `ignoreHTTPSErrors` on.
- **It behaves differently with network capture on**: capture blocks the site's service workers. Resume the session without it.

## A session is in use

One conversation uses a session at a time. The answer names the app that has it, and **Conversations and browsers** shows which conversation. End that conversation, or give the agent a session of its own. The chats of DeepSeek Harness count as one conversation, which ends when the app does. A session whose conversation has ended is free at the next call. When the answer names another Windows account, somebody else on your PC has that same folder open in a BrowserAI of their own.

## BrowserAI is gone

If no app can start BrowserAI after an update, and `%LocalAppData%\BrowserAI.app\current` is missing, **run the installer again**: download [`BrowserAI.exe`](https://github.com/SixFive7/BrowserAI/releases/latest/download/BrowserAI.exe) and run it, with `--silent` if you want no window. When BrowserAI does still run, that ends it and every browser it has open.

It puts the program back. Your sessions, browsers and settings stay, because they are in another folder. Anything you put inside `%LocalAppData%\BrowserAI.app` yourself is deleted. Until you have run it, an uninstall fails as well.

This can happen when another program, such as a virus scanner or a backup, holds a file of the new version for more than about 30 seconds at the wrong moment. The fault is in Velopack, the program BrowserAI updates itself with. It is [reported there](https://github.com/velopack/velopack/issues/1086), with [a repair](https://github.com/velopack/velopack/pull/1087).

## It refuses to start on this PC

BrowserAI refuses to run when its folders would be on a network drive, which is the case with some company profiles, or outside your own Windows profile. The answer names the folder. [Limits](../reference/limits.md#folders-it-refuses) says why, and no setting changes it.

## Report it

Write to [GitHub issues](https://github.com/SixFive7/BrowserAI/issues), which everybody can read. **Did you find a way to somebody's logins or files? Do not write it there**, but report it [in private](../../SECURITY.md). Helpful to add:

- the version, from **This install** on BrowserAI's page;
- the lines around the fault from the log, in `%LocalAppData%\BrowserAI\logs`. [Its days and times](../reference/files.md#the-data) are in UTC and not in the time of your clock. **Read them before you post them.** They hold your folder names and session names. BrowserAI takes typed text, sign-in headers and all but the site's name of an address out of them, by their usual shapes, and can miss one in another shape;
- for a fault inside BrowserAI that comes back: ask the agent to open the session with `debug` on and do it again. The log then has many more lines about that session, so read them too before you post them. Leave `debug` off otherwise.

---

Previous: [Privacy and safety](privacy.md) | Next: [Remove it](remove.md) | [All pages](../README.md)
