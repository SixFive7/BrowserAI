<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Reference

# Limits

This page lists what BrowserAI cannot do or refuses, and every time after which it stops waiting.

## What it runs on

- 64-bit Windows 11 on an Intel or AMD processor. It was not tried on Windows 10 or on Arm.
- For each Windows user on their own. Two users of one PC each have their own BrowserAI.
- It was tried with Claude Code, Codex and DeepSeek Harness, and with no other AI app.

## Browsers

- **Chromium and Firefox only.** There is no Safari and no WebKit, also not when a session [acts as an iPhone](../guide/phones.md#it-is-not-a-real-phone).
- **BrowserAI brings its own.** It does not use the Chrome, Edge or Firefox that you have, or their logins. A newer browser, with its security repairs, comes only with an update of BrowserAI.
- **A session keeps its browser** for good.

### Sites that may not work

- **Copy-protected video**, as Netflix and many film and sports services have. The Chromium here is Chrome for Testing, which comes without Google's Widevine, the part that plays it. Firefox gave no answer when a page asked it for Widevine, so do not count on it there either.
- **Sites that insist on Google Chrome itself**, such as some company sign-ins.
- **Sites that stop automated browsers.** A search on Google met a puzzle in every way it was tried. BrowserAI sets the browser up so that a site sees what it sees of an ordinary one: your screen, theme, language and time zone, and a Chrome name without the word *Headless*. It does not get round a site's defences.

## Folders it refuses

- **A network drive or a network path**, for a session and for BrowserAI's own data. A session's record is a database that is known to be safe only on a local disk, and one share that does not answer would hold up every session on it.
- **A Windows profile that is kept on a network drive**, as some organisations do. BrowserAI then does not start and says so.
- **An install or data folder outside your own Windows profile.** Two users who shared one would end each other's browsers at an update.
- **BrowserAI's own folders**, for a new session: the program folder `%LocalAppData%\BrowserAI.app`, and `browsers` and `instances` in `%LocalAppData%\BrowserAI`. BrowserAI empties these by itself. A session that is there already still opens: close it, and [move its folder out](../guide/sessions.md#move-it-but-do-not-copy-it) once the conversation that used it has ended.
- **A relative path**, such as `sessions\test`. There is no folder it would be relative to.

There is no setting that lifts these.

## Sessions

- One conversation uses a session at a time. All chats of DeepSeek Harness count as one.
- Two folders whose names differ only in capitals, such as `Test` and `test`, count as one session. Windows allows that only in folders that were set up for it.
- There is no limit to how many sessions there are, or to how large one gets. BrowserAI deletes none by itself.
- A page that answered a form does not come back as it was when a session is opened again. Chromium shows an error page, and Firefox asks for it again without what was filled in.
- A session made by a version before 1.0.0, with a file `browserai.json` in its folder, cannot be opened any more.

## Pages and pictures

| Limit | Value |
|---|---|
| Size of the page, `viewport` | 200 to 4096 on each side |
| A screenshot in Chromium | At most 16,384 pixels on a side. A taller page is refused, because Chromium can repeat a part of it and report no fault |
| A picture of a whole page in Firefox | At most 32,767 pixels |
| The answer of one call | At most 128 MiB. A longer one is thrown away, and the call ends with an error that says how long it was. The session goes on |
| `file:` addresses | Not opened |
| Files a browser tool can read or write | Only in the session's `output` folder. `browser_run_code_unsafe` is outside this once you [switched it on](settings.md#settings-on-browserais-page): its code can reach what your account can reach |
| Folder links (*junctions* and *symbolic links*) that were made without administrator rights | A session's browser does not follow one, also not when you save or open a file in its window. Choose the folder that the link leads to. A session's folder may lie behind such a link. On a Windows without this protection the browser follows such links, and [BrowserAI's log](files.md#the-data) has a warning. A session is not opened when one of the folders that BrowserAI makes in it is a link itself |
| Names of files on another computer, such as `\\server\share\x.png` | Refused, because Windows would sign in to that computer with your account to look |
| Parts of a page that hide themselves from scripts (a *closed shadow root*) | Missing from the snapshot. The agent sees them in a screenshot and can click by coordinates |
| Pop-ups that nobody clicked for | Stopped, and no answer says so |

## Times

| What | How long |
|---|---|
| A hidden browser that nobody uses closes after | 10 minutes, usually |
| One with a window | 60 minutes, usually |
| A quiet conversation holds back an update for | 10 minutes |
| A call that takes longer answers with [`still_running`](../guide/slow-calls.md) after | 45 seconds, and on a very busy PC at most 10 seconds later |
| The result of such a call is kept for | 1 hour after it is ready, and can be fetched once |
| An action on a page, such as a click, a text or a screenshot, may take | 30 seconds |
| A page may take to open | 75 seconds |
| A tool that a web page offers may take | 20 seconds |
| A browser that is closed gets for writing its data | Up to 1 minute |
| A session that is made or resumed waits for a browser server that does not answer | Up to 5 minutes |
| A destroy waits for a program that has the session's record open | Up to 30 seconds |
| A browser download that writes nothing is stopped after | 10 minutes |
| After a download that failed, the next is not before | 5 minutes |
| An agent hears that BrowserAI does not run or answer | Within 55 seconds |
| BrowserAI looks for an update | At most every 10 minutes |
| An update that failed is tried again after | 10, 20, 40, 80 minutes and so on, at most 8 hours |
| An update that another program is in the way of is looked at again every | 10 minutes |
| A file of BrowserAI's log goes after | 30 days |

---

Previous: [Files and folders](files.md) | [All pages](../README.md)
