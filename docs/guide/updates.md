<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# Updates

This page explains how BrowserAI keeps itself up to date, when it does that, and what you notice of it.

## You do not have to do anything

BrowserAI looks on GitHub for a newer version, at most once every ten minutes, and downloads it. It installs it **when nothing uses BrowserAI**, so that no agent is cut off in its work. For that, each open browser has to have been unused for its own time, usually 10 minutes when it is hidden and 60 when it has a window, and each conversation has to have been quiet for ten minutes.

**Coming from 2.0.0?** If you had removed BrowserAI from an AI app, a newer version sets it up there again. [Switch that app off](#coming-from-version-200) to keep it out.

There is one kind of version for everybody and no beta. BrowserAI only goes forward: it never installs an older version by itself. It has no setting that turns updates off.

While an update waits, a notification counts down to the install, and the **Update** page lists what holds it back.

## Install it now

Press *Install BrowserAI <version> now* on the **Update** page. That does not wait for your agents:

- A call that is still running is cut off.
- Every browser is closed, windows included, and gets up to a minute to write its logins and tabs to disk before BrowserAI ends it. Each session comes back when its agent resumes it.
- BrowserAI installs once every session is closed. That can take longer than the minute when another program has a session's files open. When one is still closing after 15 minutes, BrowserAI installs nothing and the page names that session. Press the button again: it installs once every session is closed.
- Every conversation loses BrowserAI and has to connect again, as below.
- BrowserAI starts again by itself, unless you disabled or deleted its task in the Task Scheduler. A notification says when the update is installed.

## After an update

| App | What to do in a conversation that was open |
|---|---|
| Claude Code in VS Code | Nothing. It connects again by itself |
| Claude Code in a terminal | Type `/mcp`, choose BrowserAI, then *Reconnect* |
| Codex | Start a new conversation |
| DeepSeek Harness | It tries for about two and a half minutes. After that, restart the app |

An update can bring a newer Chromium or Firefox. It is downloaded when a session next needs it, [331 MB or 136 MB](first-session.md#the-first-time-takes-longer), and your sessions keep their logins.

## What can hold an update back

- **A browser that is set never to close.** Close the window, or let its agent close the session.
- **A call that is still running.**
- **An agent that keeps working.** Every call starts the countdown of its session again.
- **A session that an agent opened and does not use.** It counts as one with a browser until its own time is up.

*Install now* goes past all four.

## When another program is in the way

An update replaces BrowserAI's program folder, `%LocalAppData%\BrowserAI.app\current`. That fails while another program has something open in it: an Explorer window, a terminal, an editor, sometimes a virus scanner.

So BrowserAI looks before it closes anything. When it finds such a program, it closes nothing, and the **Update** page names the program and what it has open. BrowserAI looks again every ten minutes. Close the program, or press *Install now* after you closed it. *Install now* looks first too. When BrowserAI could not look at the whole folder it waits as well, and after the third time it installs the update without knowing of such a program.

An update deletes everything in that program folder. So when an agent has made a session inside it, the update waits too, and the **Update** page names the session's folder. Move that folder to another place once its browser is closed and the conversation that used it has ended, or ask the agent to destroy the session. Here BrowserAI never goes on without knowing: it installs no update before it has looked for a session in the whole folder.

## When an update fails

BrowserAI keeps running in the version you have. It tries again after 10 minutes, then after 20, 40 and 80, and so on, up to every eight hours. *Install now* does not wait for that, and neither does a newer version. The home page and the **Update** page say when it failed and what may have stopped it.

Coming from version 2.0.0 it can be Firefox that is in the way: close it once.

If BrowserAI is gone after an update, [run the installer again](troubleshooting.md#browserai-is-gone).

## Go back to an older version

BrowserAI does not do that by itself. You can: download the installer of that version from [the releases](https://github.com/SixFive7/BrowserAI/releases) and run it. That ends the running BrowserAI and every browser it has open. BrowserAI then updates itself again as soon as it can.

**Going back to 2.0.0 from a newer version can cost logins.** The older browsers are downloaded again, and they were tried on folders that the newer ones had used:

- Firefox did not open such a session. It opens again once the newer version is back.
- Chromium was signed out for good, on a PC with a work account added to Windows. By Chromium's source a PC that a company manages does the same, and any other PC does not. Neither was tried, and neither was BrowserAI 2.0.0 itself.

## Coming from version 2.0.0

**Did you once remove BrowserAI from all projects of an app, with the button that 2.0.0 had for it?** The versions after it have a switch for each app in place of that button, and every switch begins as on. So the first start sets BrowserAI up in that app again, and lets the app use its tools without asking. Open **BrowserAI** from the Start Menu, choose **Your AI apps**, and switch the app off to keep BrowserAI out.

---

Previous: [BrowserAI's page](page.md) | Next: [Privacy and safety](privacy.md) | [All pages](../README.md)
