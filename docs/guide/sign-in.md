<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# Sign in to a site

This page shows how to let an AI agent work on a website that needs your login, without typing your password in the chat.

## The steps

**Take a new, empty folder for a session you sign in to**, and one inside your own user folder when other people use your PC too. The login stays in that folder, and [elsewhere they may be able to read it](privacy.md#what-a-session-folder-holds).

You sign in yourself, in a window on your screen. The agent goes on after that, with the window gone.

```mermaid
sequenceDiagram
    actor You
    participant Agent
    participant BrowserAI
    You->>Agent: Open a window on portal.example.com so I can sign in
    Agent->>BrowserAI: open the session, headed: true,<br>and go to the sign-in page
    BrowserAI-->>You: a browser window opens on your screen
    You->>BrowserAI: you sign in, with your second step
    You->>Agent: I am signed in, go on
    Agent->>BrowserAI: resume the session, headed: false
    Note over BrowserAI: the window closes,<br>the login stays
    Agent->>BrowserAI: the work, in a hidden browser
```

1. **Ask for a window.** For example: *Use BrowserAI to open a window on portal.example.com so I can sign in.* A Chromium window comes to the front and takes the keyboard, so stop typing elsewhere for a moment. A Firefox window can open behind your other windows.
2. **Sign in yourself**, in that window, with the code from your phone if the site asks for one. Do not type your password in the chat: what you type there goes to the AI app.
3. **Tell the agent to go on.** It opens the same session again with `headed: false`. The window closes, the browser comes back hidden, and the login and the open tabs come with it. Leave the closing to the agent: when you close the window yourself, Chromium loses the logins that were meant to last until the browser closes, and Firefox brings back only the first tab.
4. **Have the login deleted when the work is done**: *Destroy the session.* That deletes the session's folder, with the login and everything else in it.

If the agent goes on in the window after you signed in, say: *Go on without the window.* BrowserAI reminds it too: while a window is visible, nearly every answer about that session ends with a line that says how to go on without it.

## How long the login stays

The login lives in the session's folder. It stays when the browser closes, when you sign out or restart the PC and when BrowserAI updates itself, until the site itself ends it or somebody deletes the session.

It belongs to that one session. Another session has to sign in for itself. To use a login again, tell the agent which session to go on with, or let it look:

> Go on with the session in `C:\Work\bookkeeping\sessions\supplier-invoices`.

> List the BrowserAI sessions under `C:\Work` and use the one for the supplier's site.

## What to know

- **The agent can do everything you can do there**: read, order, send, delete. Say what it may not do, and ask it to stop before a step that cannot be undone.
- **Any program that runs under your Windows account can read the login**, because it is a file in your folder, as it is with your own browser.
- **Some files an agent can make hold passwords or logins in plain text**: a transcript, a network recording, a trace, a saved login. None is made unless the agent asks for it. [Privacy and safety](privacy.md#what-can-hold-a-password-or-a-login) lists them.
- **Copying a session folder copies its logins.** Move it, or have the agent destroy it.
- **Some sites do not let an automated browser in**, or ask for a puzzle again and again. A window in which you solve it yourself often helps; it does not always.

## Signing in again

When a site has ended the login, the agent lands on its sign-in page. It can bring the window back itself, by resuming the session with `headed: true`, and ask you. The session keeps its folder, its files and its tabs.

---

Previous: [Your first session](first-session.md) | Next: [Sessions](sessions.md) | [All pages](../README.md)
