<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# Privacy and safety

This page says what BrowserAI reads, keeps and sends, what a session can hold about you, and what BrowserAI does not protect you from.

## What leaves your PC

| What | Goes to | When |
|---|---|---|
| The question whether there is a newer version. It names your version and that it is the one for 64-bit Windows | GitHub | At most once every ten minutes |
| The download of an update | GitHub | When there is one |
| The download of a browser | Playwright's download servers, which are Microsoft's and Google's | When a session needs one that is not there |
| Everything the browser itself sends | The websites the agent visits, and whatever those load from others | While it browses |
| What the agent reads in the browser: text, screenshots, answers | Your AI app, and from there usually the company whose model it uses | With each call, as everything else the agent reads |

BrowserAI sends no usage data and no fault reports. It has no account and no server of its own.

## What BrowserAI reads on your PC

- **The settings of your AI apps**, to set itself up there. It changes its own entry and the approval of its own tools.
- **The title of a conversation**, or its last or first message, from the files of Claude Code and Codex. It uses that to name the conversation on its page and in its notifications.
- **Your main screen's size, the light or dark theme, the language and the time zone.** Websites that an agent visits get to see these, as they do in your own browser.

## What a session folder holds

The folder holds the logins made in that session. **Any program that runs under your Windows account can read them**, as it can those of your own browser. BrowserAI puts no password on the folder and does not encrypt it. It stays until somebody deletes it.

**The logins are in the folder `profile`. One that BrowserAI makes can be opened only by your account, Windows itself and the administrators of the PC.** One that was there already keeps the permissions it had: that of a session you copied or that an older version made, and that of a folder which held a `profile` before the session. A drive without permissions, as many USB sticks are, protects none.

Everything else in a session's folder can be read by whoever can read the folder around it. **When other people use your PC too, keep each session in a new, empty folder inside your own user folder.**

The session's log holds which tool was called, when, and the reason the agent gave. Of a call that worked it does not hold what was typed, which address was opened or what came back, unless the agent wrote that in its reason. **Of a call that failed it keeps the error**, and an error can name an address or repeat typed text.

### What can hold a password or a login

Files in the session's `output` folder can hold more than the log does. The first is made by itself, and the others when an agent asks for them:

| File | What can be in it in plain text |
|---|---|
| The console of each tab, `console-<time>.log` | What the site writes there. Some sites write an address with a key in it |
| A transcript, `session.md`, when the agent opens the session with `transcript` on | Every call with everything typed, passwords included, and every answer |
| A network recording, `.har`, when it opens the session with `captureNetwork` on | Every request and answer, with login cookies and keys |
| A saved login, made with `browser_storage_state` | The cookies and `localStorage` that keep you signed in |
| A trace, made with `browser_start_tracing` | The page at each action, and its network traffic |
| Screenshots, page snapshots, PDFs, videos | What was on the page |

`browserai_catch_up` counts these for each session and says what can be in them.

## What an agent may do

- **It may use every BrowserAI tool without asking you**, until you [take that approval back](ai-apps.md#let-it-ask-you-first).
- **On a site where you signed in, it can do what you can do.** BrowserAI does not hold back an order, a message or a delete. Tell your agent where to stop.
- **It can run scripts** in the page. Code outside the page, with `browser_run_code_unsafe`, runs only after you switched on *Let agents run their own code on this PC*, under [Your AI apps](ai-apps.md#change-it-on-browserais-page) on BrowserAI's page. That code can do on your PC what a program of yours can do, also when your AI app keeps its agent in a closed space or asks you before each command, and a web page can mislead an agent into it. The switch holds back an agent that has only BrowserAI's tools, and a page that misleads one. It does not hold back an agent that may also run commands on your PC: that one can change the switch's file itself. A closed space around those commands does not change this when the session's folder lies in it, because a folder link that the agent puts in `output` at the right moment makes BrowserAI write a file outside that space, the switch's file too.
- **It can change what a page shows**, with `browser_route`. The address bar then still names the real site. The tool's description tells the agent to say so to you.
- **It chooses where a session lives**, on any local folder but [those that BrowserAI empties itself](../reference/limits.md#folders-it-refuses). BrowserAI stops it once when the folder already holds files. It does not stop it a second time, also not when that folder is your own browser's, and destroying the session deletes everything in it. Only another session is safe there: a folder that holds one is not destroyed.
- **It can open a session folder that somebody gave you**, with whatever browser profile that person prepared. BrowserAI stops it once [when it can see that](sessions.md#move-it-but-do-not-copy-it).

A web page can hold text that is written to mislead an AI. BrowserAI does not filter that. Treat an agent that visits unknown sites as one that can be misled, and do not leave logins in its session that it does not need.

## What a web page may do

A page in a **Chromium** session may do without asking: read and replace what is on your clipboard, keep the screen on, read motion sensors, sync in the background and offer a payment app. All but reading the clipboard is what an ordinary Chromium allows. Whatever Chromium would ask a person, such as the camera, the microphone, the location and notifications, is refused. A **Firefox** session keeps Firefox's own rules.

Some pages offer tools of their own to an agent. BrowserAI passes one on only through [a tool that marks it as untrusted](../reference/page-tools.md).

## Keep it small

- Let the agent destroy a session that held a login as soon as the work is done.
- Look at the **Storage** page now and then, and delete the folders nobody needs.
- Do not keep session folders in a folder that syncs to the cloud or in a repository that you share.

---

Previous: [Updates](updates.md) | Next: [If something goes wrong](troubleshooting.md) | [All pages](../README.md)
