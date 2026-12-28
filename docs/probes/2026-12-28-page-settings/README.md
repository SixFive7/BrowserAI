<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-28 -- what a page reads as its screen, its theme and its pop-ups, and which tabs a phone gets back

Establishes
[The screen, the theme and the pop-ups of a session](../../../kb/chromium/fingerprinting.md#the-screen-the-theme-and-the-pop-ups-of-a-session----measured-2026-12-28)
and
[A Chromium session that acts as a phone loses a tab at every restart, and how it keeps them](../../../kb/playwright/provisioning-and-timings.md#a-chromium-session-that-acts-as-a-phone-loses-a-tab-at-every-restart-and-how-it-keeps-them----measured-2026-12-28).
Evidence: [`docs/evidence/2026-12-28-page-settings/`](../../evidence/2026-12-28-page-settings/README.md).

**Why it exists.** Two of the maintainer's choices of that day, 253 a and 241 a, hang on what Playwright
does with a few keys of its config: whether they move what a site reads and nothing beside it, and
whether a session that acts as a phone comes back with its tabs. The rig asks the payload's own
`@playwright/mcp` and not BrowserAI, so that an arm can carry a key BrowserAI does not write.

## What is here

| File | What it does |
|---|---|
| `settings.mjs` | A site on `127.0.0.1` whose page reports what it reads, and the arms, one browser at a time: a new profile, the payload's own child with the config given, the arm's keys added to it, every answer kept |
| `run.py` | Runs `settings.mjs` in a kill-on-close job, on a desktop nobody sees, through `desk.py` of [2026-12-25](../2026-12-25-browser-parity/README.md) |

`McpClient`, the log and the argument reader come from `lib.mjs` of
[2026-10-13](../2026-10-13-restore-stall/README.md).

## The arms

Each is `<chromium|firefox>-<hidden|window>-<arm>`; `:2` behind it takes it twice.

| Arm | What it adds |
|---|---|
| `now` | Nothing: the config as it is given |
| `dark`, `light`, `system` | `--screen` as the page's screen, that theme or the one of Windows, and the browser's own pop-up blocker |
| `tabs` | Nothing. Three tabs with a history and a `sessionStorage` value, closed, and started again twice |
| `pixel`, `iphone` | The same with `--device "Pixel 7"` or `"iPhone 15"` |
| `pixel-blank` | The Pixel with Playwright's blank page put back, four restarts |
| `pixel-app`, `pixel-appblank` | The Pixel with an app window's page first, `data:text/html,` or `about:blank` |
| `pixel-kept` | `pixel-app`, and before the first restart a run that sets "Continue where you left off" in the profile, through Chromium's own settings page. Three restarts |
| `pixel-crash` | The same, with the browser crashed by a DevTools call in place of each close of the session but the last |
| `pixel-late` | The same, for a session that was no phone before |
| `pixel-last`, `last` | Every tab closed and one opened, after the first restart: with the setting, and in an ordinary session |

`now` to `system` read the page in five places: the first tab, a second one, one in an isolated context,
a window it opened, and the second tab again after a restart. In between they open a window in each way a
call can, and the page tries three times by itself.

⚠️ **Not every arm was run**: `light` and `system` nowhere, and the others where
[the evidence](../../evidence/2026-12-28-page-settings/README.md) has a file of them. The app page and the
setting are Chromium's, so the arms that use them mean nothing for Firefox.

## Running it

```
uv run --no-project python -I run.py --payload <the payload folder> --browsers <a folder with copies of the pinned browsers> \
    --configs <a folder with chromium.json and firefox.json> --scratch <an empty folder> --out <a new folder> \
    --screen 3840x2160 --user-agent "<what BrowserAI gives a hidden Chromium>" --arms chromium-hidden-now,chromium-hidden-dark
```

The two config files are what BrowserAI wrote for a session of each family, copied out of the session's
folder; the rig puts a profile, an output folder and a downloads folder of its own in their place. ⚠️ **Give it a
config from before 2026-12-28 for `now`**: one written since carries the three settings already. An arm of
`now` to `system` takes about a minute to a minute and a half, one of the others 25 to 75 seconds.
`--debug pw:protocol` puts Playwright's protocol in the children's error files.

## What it starts and what it leaves

- **Everything is served from `127.0.0.1`**, and no page asks for anything else.
- **No window reaches the screen.** `run.py` has no way to run an arm on the visible desktop: a browser with a
  window is started on the hidden one too, and a window on the visible desktop ends the job at once and
  makes the exit code 3.
- **It selects no process by its image name.** Neither file starts, lists or ends a process but through the
  job and through the child it holds: the payload's Node, which starts the browser. The job ends what
  is left. A search of both for the spellings `ProcessSelection` keys on found none, with line 152 of
  `observe.ps1` as the control.
- **A profile is removed when its arm is over.** `--out` keeps the readings, every call and answer, and the
  lists of processes and windows of the watch, which hold paths of the machine.
- It touches no installed BrowserAI, no registry and no file outside the folders it is given.
- ⚠️ **Whoever runs it holds the suite lock**, because it starts browsers; no script here takes it.
