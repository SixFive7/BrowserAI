<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-28 -- what a profile keeps when BrowserAI goes back to an older browser

Establishes
[What a step back to an older browser does to a profile](../../kb/chromium/profiles.md#what-a-step-back-to-an-older-browser-does-to-a-profile----measured-2026-12-28).
Evidence: [`internals/evidence/2026-12-28-step-back/`](../../evidence/2026-12-28-step-back/README.md).

**Why it exists.** 2.1.0 moves Chromium from 155 to 160 and Firefox from 156 to 162, and a session's
profile is then opened by the new browser. The question was what is left of a person's logins when
BrowserAI goes back to 2.0.0, and which change to BrowserAI would keep them. The rig starts the browsers
themselves, without BrowserAI, Playwright or Node, so that an arm can add a switch, a variable or the
removal of one file and nothing else.

## What is here

| File | What it does |
|---|---|
| `run.py` | The arms: one new profile an arm, opened by the old and the new browser in turns, with the arguments, preferences and environment BrowserAI and Playwright give them. One line of JSON per event |
| `server.py` | The four sites the browsers visit, on `127.0.0.1` and `::1`, port 47613. They set two cookies, local storage, IndexedDB and, two of them, the Cache API, and report what they find |
| `read.py` | One line per browser start out of those files, the form the evidence is in |
| `desk.py` | A window station and a desktop of the rig's own, without a screen; a kill-on-close job; the start of a process on that desktop inside that job, with the two pipes a browser is steered over |
| `hush.py` | Keeps a message box of a started browser silent: `MessageBeep` returns at once, in that one process's memory |
| `station.py`, `proof.py`, `box.py`, `meter.ps1` | The checks to run first: that the station has no screen, that a harmless message box is found there and never on the visible desktop, and that Windows played no sound for it |

## The arms

`<arm>:<repeat>`; the repeat is a name for the run and changes nothing.

| Arm | What it adds |
|---|---|
| `F1`, `F1h` | Firefox as it is, hidden and with a window |
| `F2` | `MOZ_ALLOW_DOWNGRADE=1` for the old one |
| `F3`, `F3quiet` | `compatibility.ini` removed after the new one; in `F3quiet` the old one leaves two sites alone |
| `F3again`, `F3cache` | The new one once more after the removal; each site's `cache` folder removed as well |
| `F3up`, `F3up2`, `F3late` | The removal while the new one is up, which is then killed: at once, with a second start of the old one after it, and 25 s later |
| `C5`, `C5pipe`, `C5h` | Chromium as it is, steered over a port, over the pipe and with a window |
| `C7before`, `C7after`, `C7both`, `C7h`, `C7up` | `Last Version` removed before the new one, after it, both, both with a window, and while it is up and is then killed |
| `C7switch`, `C9pipe`, `C9h`, `C9kill` | `--user-data-migrated` for the new one: over a port, over the pipe, with a window, and killed |
| `C8none`, `C8before`, `C8switch`, `C8both`, `C8snap`, `C9snap` | An older copy of the profile in it already: with nothing, with `Last Version` removed before, with the switch, with both removals, and with the folder `Snapshots` removed as well |

## Running it

```
uv run --no-project python proof.py <an empty folder>
uv run --no-project python run.py --browsers <folder> --bundles <folder> --out <a new folder> F1:1 F2:1 C5:1 C7switch:1
uv run --no-project python read.py <that folder>/raw
```

- `--browsers` holds copies of the four builds under the names Playwright gives them, `firefox-1553`,
  `firefox-1588`, `chromium-1247` and `chromium-1259`, each Chromium with the `browserai-user-agent.txt`
  BrowserAI writes beside it. **Copies, and never the browsers folder of an install.**
- `--bundles` holds `playwright-core` of both versions unpacked from npm, as `<version>/package/`. The rig
  reads Playwright's switches out of `coreBundle.js` as text and runs nothing of it.
- For another pair of builds, change `EXE`, the two versions in `chromium_switches` and what
  `chromium_args` adds for each.
- An arm takes one to three minutes on a busy machine.

⚠️ **The rig as it stands here was not run against a browser.** The runs of 2026-12-28 had the paths as constants
and the last arms in a second file. After that was changed, its command lines for both Chromiums were compared with the
ones that ran, argument by argument, and `read.py` made the same list from the same files.

⚠️ **`C5` answers for a managed PC only.** Chromium counts a PC as managed when it belongs to a domain or to Entra ID, and also when a work
account is added to Windows, which `dsregcmd /status` shows as `WorkplaceJoined : YES`. On another PC it makes no
copy, and `C5` should come out as `C7switch` does.

## What it starts and what it leaves

- **Everything is served from this machine**, and no page asks for anything else.
- **No window reaches the screen, and no box makes a sound.** ⚠️ A message box plays Windows' error sound also from a desktop
  nobody sees, which the first try of `proof.py` did three times; `hush.py` is the answer to that, and
  `meter.ps1` read no sound with it.
- **It selects no process by its image name.** It ends what is in its own job, or a pid it started. A
  search of its nine files for the spellings `ProcessSelection` keys on found none, with line 152 of
  `observe.ps1` as the control.
- **The profiles stay** in `--out`, with the logs. Those hold paths of the machine.
- ⚠️ **Firefox leaves lines in the registry** under `HKCU\Software\Mozilla\Firefox` that name the folder of each copy, as every
  Firefox does at its first start; 18 were left by the runs of 2026-12-28.
- ⚠️ **Whoever runs it holds the suite lock**, because it starts browsers; no script here takes it.
