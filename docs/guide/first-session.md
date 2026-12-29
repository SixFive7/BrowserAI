<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# Your first session

This page takes you from a fresh install of BrowserAI to an AI agent that has used a browser for you, and shows you what it left behind.

## Ask for something

Start a **new** conversation in Claude Code, Codex or DeepSeek Harness, and ask in your own words:

> Use BrowserAI to open example.com, take a screenshot and put it in my Downloads folder.

The agent does five things. You see each in your app, most of them as a tool call:

1. `browserai_init` makes a **session**: a new folder for this piece of work, with a line that says what it is for.
2. `browser_navigate` opens the page.
3. `browser_take_screenshot` takes the picture, which lands in the session's folder.
4. The agent copies the picture to where you asked for it, with your AI app's own tools for files.
5. `browserai_destroy` deletes the session's folder when the work is done, if the agent thinks nobody needs it any more.

You can say where the folder goes, and what happens to it afterwards:

> Use BrowserAI with a session in `C:\Work\webshop\sessions\checkout`. Keep the session when you are done.

**In a project under git, put the folder of the sessions in `.gitignore` first**, here with the line `sessions/`. A session's files can hold logins and passwords, and a commit would take them along.

## The first time takes longer

BrowserAI uses browsers of its own and downloads each one when a session first needs it:

| Browser | Download | On disk |
|---|---|---|
| Chromium, the usual one | 331.1 MB | 685 MiB |
| Firefox, when you ask for it | 136.4 MB | 362 MiB |

Chromium took about 21 seconds on the PC it was measured on. On a line of 10 megabits a second the download alone takes about four and a half minutes. A call that needs it waits for the download. When that takes longer than 45 seconds the agent gets the answer `still_running` and fetches the result later, as with [every call that takes long](slow-calls.md).

An update of BrowserAI can bring a newer browser. That one is downloaded when a session next needs it, and BrowserAI removes the old copy.

## Hidden or visible

A session's browser is hidden unless the agent opens it with a window. Ask for a window when you want to watch, or when you have to do something yourself:

> Open it in a window, so I can see it.

A Chromium window comes to the front when it opens and takes the keyboard. A Firefox window can open behind your other windows. [Sign in to a site](sign-in.md) shows how you and the agent take turns.

## When it stops

A browser that nobody uses closes by itself: after 10 minutes when it is hidden, and after 60 when it has a window. Those are the usual times, and the agent sets them. The session stays. When the agent opens it again, its tabs come back and its logins are still there.

BrowserAI's page shows all of it while it happens: open **BrowserAI** from the Start Menu and choose *See the conversations and browsers*.

## What to ask for next

- *Open it as an iPhone 15.* See [Phones and tablets](phones.md).
- *Use Firefox for this.* A session keeps the browser it was made with.
- *Record a video of what you do.* The file lands in the session's `output` folder.
- *Save the page as a PDF.*
- *Fill in this form with the data from this file, and stop before you send it.*

---

Previous: [Install](install.md) | Next: [Sign in to a site](sign-in.md) | [All pages](../README.md)
