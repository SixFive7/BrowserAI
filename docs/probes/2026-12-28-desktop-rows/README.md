<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-28 -- the three re-verification rows that need a person's desktop, in one run

Re-establishes rows 114, 115 and 218 of [the index](../../../kb/re-verification.md): whether
`CREATE_NO_WINDOW` keeps
[a console child's window off the screen](../../../kb/windows/processes.md#redirecting-a-childs-streams-does-not-suppress-its-console-window----measured-2026-08-23),
which browser
[takes the foreground when it starts](../../../kb/windows/processes.md#sw_shownoactivate-keeps-a-headed-chromium-off-the-foreground-and-firefox-never-takes-it----measured-2026-08-24),
and what
[comes to the front when a folder link is clicked](../../../kb/windows/loopback-page.md#a-folder-link-comes-to-the-front-when-the-process-the-link-starts-opens-it----measured-2026-10-11).
Evidence: [`docs/evidence/2026-12-28-desktop-rows/`](../../evidence/2026-12-28-desktop-rows/README.md).

**Why it exists.** A reading settles none of the three, a hidden desktop answers none of them, and
each puts windows in front of whoever is at the machine. So they are one command that runs by
itself, takes under two minutes and puts everything back.

⚠️ **It puts windows on the screen**: a small one of its own, two terminals, four browsers and five folder
windows or pickers. It runs only while the person at the machine has agreed, and without `-Go`
`slot.ps1` starts none of them. It makes no keyboard and no mouse input.

## What is here

| File | What it does |
|---|---|
| `slot.ps1` | The run, and with `-Check` what is missing and with `-Restore` the putting back alone. It writes `run-<UTC>\result.txt` with every log beside it |
| `console.c` | Row 114: a parent that has called `FreeConsole` starts a console child with and without `CREATE_NO_WINDOW`, two rounds, and records every new visible window whatever its class, with the program that owns it. The run of 2026-12-28 had it as `con.c`, a name Windows reserves and git on Windows cannot add |
| `arm115.ps1`, `Fg.cs` | Row 115, one browser at a time: started by `CreateProcessW` with the show value or without it, while a window of `slot.ps1` is in front; the foreground and the browser's visible windows read about every 300 ms for five seconds. `Fg.cs` is the one of [2026-10-03](../../evidence/2026-10-03-reverify-0.0.83/README.md) |
| `r218/part218.ps1`, `r218/driver.mjs`, `r218/window.ps1`, `r218/package.json`, `r218/package-lock.json` | Row 218: a copy of the installed Firefox with a new profile, driven over WebDriver BiDi, five clicks inside the page, and after each which window is in front |
| `prepare.ps1` | Once before the run: copies the installed Firefox, and builds the link probe of [2026-10-11](../2026-10-11-link-start/README.md) with its list of browsers read from a file |
| `Win.cs` | The window and process calls of `slot.ps1` and `window.ps1` |

## Running it

Copy this folder and `2026-10-11-link-start` beside each other into scratch, because everything is
written beside the scripts. Then, from the copy of this one:

1. In a Visual Studio x64 prompt, `cl /nologo /W3 /O1 console.c user32.lib /Fe:console.exe`.
2. In `r218`, `npm ci`.
3. `pwsh -NoProfile -NonInteractive -File prepare.ps1`, which shows nothing.
4. `pwsh -NoProfile -NonInteractive -File slot.ps1 -Check`. The browser revisions stand near the top of
   the script, and node and the installed Firefox are looked for where their installers put them.
5. With the person's go, and the machine not locked, `-Go` in place of `-Check`.

## What keeps it off the rest of the machine

- **Every part runs in a kill-on-close job** with a time limit of its own, and what is ended is ended by
  its pid with its path read first.
- **The installed Firefox is never started.** The copy has its updates and its default-browser agent
  switched off by a policy file.
- **The registry**: the scheme `browserai-probe` is there for the minutes of row 218 and removed only while
  its command names this probe. The names under `Software\Mozilla` are listed before and after.
- **No title of a window that is not the rig's own is written down.**
- ⚠️ **The run of 2026-12-28 left five values and one empty key of the copied Firefox behind**, because it
  looked for values named after a file in the copy's folder, and those five are named after the folder
  itself with a bar behind it, under `Default Browser Agent`; the key is `Installer\<install hash>`. They
  were removed by hand, and the names were then those of before the run. `Restore-All` knows both forms
  since. **That repair has not been run**: its test of a name was tried on names alone.
- An attempt at 00:50:04Z on that day ended after a second on two faults in `slot.ps1`, both repaired in
  what is here. It measured nothing.
