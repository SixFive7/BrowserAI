<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-28 - re-verification rows 114, 115 and 218 on the desktop in use

**One run of [the rig](../../probes/2026-12-28-desktop-rows/README.md)**, from 00:50:44 to 00:52:33Z on
2026-12-28, with the go of the person at the machine and nobody at the keyboard. Windows
**10.0.26300.10253**, Chrome for Testing **160.0.8195.19** (`chromium-1259`), Playwright's Firefox **162.0**
(`firefox-1588`), and a copy of the installed Firefox **162.0.2** with a new profile.

Cited by [re-verification rows 114, 115 and 218](../../../kb/re-verification.md), their answers in
[`upstream-review.json`](../../../upstream-review.json),
[the kb on a console child's window](../../../kb/windows/processes.md#redirecting-a-childs-streams-does-not-suppress-its-console-window----measured-2026-08-23),
[on the show value](../../../kb/windows/processes.md#sw_shownoactivate-keeps-a-headed-chromium-off-the-foreground-and-firefox-never-takes-it----measured-2026-08-24)
and [on the folder link](../../../kb/windows/loopback-page.md#a-folder-link-comes-to-the-front-when-the-process-the-link-starts-opens-it----measured-2026-10-11).

## What is here

| File | What it is |
|---|---|
| `result.txt` | The run's own log: the versions, every reading of rows 114 and 218, one line per arm of row 115, and what was put back |
| `row-114/windows.txt` | Every new visible window around each of the four starts, with its class and owner |
| `row-115/` | One file per browser and show value: about every 300 ms the window in front, whether it is the browser's, and how many visible windows the browser had; and the foreground lock's time-out |
| `row-218/steps.json` | Each click, whether Firefox was in front before it, and what stood in front 3.8 s after it |
| `row-218/handle-<link>-<pid>.jsonl` | What each process the link started did and was answered |
| `row-218/standin.jsonl` | What the stand-in for the background was asked and did |
| `row-218/observe.jsonl` | Every change of the window in front, and every window of the probe that came and went |

A time from the start of a process to its window in front is the first `foreground` line of
`observe.jsonl` that names the window, less the `start` line of that `handle` file.

## What was changed and what was left out

- `<rig>` and `<run>` stand for the folders the run worked in, and `<install hash>` for the name Firefox
  gave its copy's key.
- Taken out: when the person last touched the keyboard or the mouse, and when they signed in, which the
  probe reads beside each start.
- Not kept: the browser profiles, the lists of windows and of registry names from before the run, the page
  server's log, and the report the probe makes out of the files that are here.
- The title of a window that is not the rig's own was never written down.
- `originals.sha256` holds the digest of each file as the run wrote it.
