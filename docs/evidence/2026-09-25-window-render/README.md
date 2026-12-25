<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-09-25 -- the configuration window, drawn in every state on a desktop nobody sees (Q303)

**What this is.** BrowserAI's configuration window, the Windows task dialog that
managed registration and updates until 2026-10-03, started in 21 states of the
published program and 4 built by a stand-in, each on a private desktop, drawn
with `PrintWindow` and closed again. Taken between 2026-09-24T23:08Z and
23:15Z, and state 14 once more at 2026-09-25T00:00Z, at **BrowserAI
1.1.1-alpha.0.127** (state 18 at 1.1.1-alpha.0.130), **codex-cli
0.155.0-alpha.9.2** and Velopack 1.2.158, at 96 dpi. **102 files beside this
README, 1,051,675 bytes as committed.** The rig is a probe record at
[`docs/probes/2026-09-25-window-render`](../../probes/2026-09-25-window-render/README.md).

⚠️ **The window is gone.** `9a98fc2b` deleted it on 2026-10-03, when the browser
tab took registration over, so this batch is what it looked like and not how
BrowserAI looks. It is what the maintainer's answers to Q307 to Q310 were given
against, which stand in [`DECISIONS.md`](../../../DECISIONS.md).

## Cited by

| Record | What it takes from here |
|---|---|
| [kb: detection](../../../kb/windows/detection.md#a-window-on-a-desktop-nobody-sees-is-drawn-in-full-and-a-task-dialog-too-tall-for-its-screen-scrolls-its-buttons-away----measured-2026-09-25) | The drawing on a private desktop and the overflowing dialog |
| [kb: velopack](../../../kb/packaging/velopack.md#what-a-check-offers-one-feed-at-a-time----measured-2026-12-25) | The older version offered, and the folder without a manifest that reads as up to date, both seen here first |

## What it showed

| State | Command links | Frame, px | What it holds |
|---|--:|---|---|
| `01` nothing registered | 8 | 542x776 | |
| `02` Claude Code registered, Codex not | 9 | 542x863 | |
| `03` both registered | 10 | 542x950 | |
| `04` Claude Code in a project only | 9 | 542x908 | The heading reads *not registered* for a project's own entry |
| `05` both, and both in the project it was started in | 12 | 542x1199 | The tallest page the product could make; a long path is cut off at the right edge of a link's note, `zoom/05-codex-project-note-right.png` |
| `06` both entries stale | 8 | 542x866 | *Register again to repair* in the text, *Repair* on the link |
| `07` another install's entry, and a Codex file Codex cannot read | 6 | 542x707 | |
| `08` a Claude Code file that is not JSON | 8 | 542x851 | The parser's own message, byte position included |
| `09` first run | 10 | 542x995 | |
| `10` after an update | 10 | 542x950 | |
| `11` a feed with 1.2.0 | 10 | 542x995 | *BrowserAI 1.2.0 is available.* |
| `12` a feed with this version | 10 | 542x980 | |
| `13` a feed address that refuses | 10 | 542x995 | *The update check did not finish: No connection could be made because the target machine actively refused it. (127.0.0.1:1)* |
| `13b` a folder with no `releases.win.json` | 10 | 542x980 | ⚠️ *BrowserAI 1.1.1-alpha.0.127 is up to date.* |
| `14` a feed with 1.0.0 | 10 | 542x995 | ⚠️ *BrowserAI 1.0.0 is available.* and *Install BrowserAI 1.0.0 now*, worded as state 11 is |
| `15` a feed that accepts and never answers | 10 | 542x980 | *Checking for updates...*, 3 s after the click |
| `16` a newer package staged | 10 | 542x965 | The page says nothing of it. The process was still running 12 s after its window closed, and was ended with its job |
| `17` a build that is not installed | 7 | 542x749 | |
| `18` the repository's publish folder | 1 | 542x422 | |
| `19` the two folder pickers, opened and cancelled | 8 | 542x776 | The window after both, `images/19c-after-pickers-cancelled.png` |
| `20` one click on *Register for all my Codex projects* | 10 | 542x1025 | The real Codex wrote the entry into the scratch home |
| `21` Codex not found, stand-in | 6 | 542x677 | |
| `22` no client found, stand-in | 2 | 542x419 | |
| `23` a click that failed, stand-in | 10 | 542x995 | |
| `24` forty links, stand-in | 40 | 488x2105 | The dialog scrolls, and *Close* and the footer are below its lower edge |

The counts and sizes are `reports/summary.json`'s; `19`'s links are counted in
its picture and `24`'s in its log, which the summary does not dump. Every picture came from `PrintWindow` with
`PW_RENDERFULLCONTENT` at the first try, every desktop was gone after its run,
and no log names a render desktop left behind.

## What is here

| Path | What it is |
|---|---|
| `images/` | The 25 pictures that are kept, named after the state |
| `zoom/` | Two right-hand edges, magnified |
| `logs/<state>.log` | What the tool did: the program and its folder, the dialog, its DPI, the picture's size, every child window with its text and rectangle, the close, the exit code and the desktop's end |
| `logs/rep-<state>.log`, `reports/<state>.trimmed.json` | The same state through the program's own `--report`, with no window |
| `reports/summary.json` | Links, sizes and labels of every state, and whether each sentence of the report stands in the window |
| `logs/13b-velopack-excerpt.trimmed.txt` | Velopack's own log of the check in state 13b |
| `logs/codex-probe.txt`, `logs/07-codex-stderr.txt` | The Codex the states used, and its error for the file of state 07 |
| `process-logs/13.log`, `16.log` | BrowserAI's own log of two states: 13's coordinator stops when the window closes, and 16's, which holds a staged package, has no such line |
| `originals.sha256`, `left-out.sha256` | What was changed and what was left out whole, with digests |

State 13b was the first state 13: its log names the picture `13-update-check-failed.png`,
which was renamed when the state was taken again against a refused address.
State 14 was taken twice, and the second picture and log are the ones here; the
first is in `batch1.txt`, left out, with the same frame.

## What was cut, and what was left out

- **The profile path** is `%USERPROFILE%` in 21 reports and one log, and painted
  over in grey in the picture of state 07, under `.trimmed.` names.
- **The profile folder's display name**, which the folder picker reads into a
  hidden field, is cut twice from the log of state 19.
- **A Velopack staging id** is cut from the excerpt of 13b.
- **Line ends.** The tool and the runner wrote their logs and the summary with
  CRLF, and git keeps them with LF. Nothing else in a file that is not named
  `.trimmed.` differs.
- **`images/19a` and `19b`**, the two folder pickers, show the names of the
  maintainer's Desktop folders. Their logs are here.
- **A listing of the real Codex home**, taken before and after to compare. The
  two differ in a log database's write-ahead file, a model cache and the parent
  folder's time; `config.toml` has the same size and time in both.
- **The runner's console, the build logs, the 32 scratch client configurations
  and the three feeds** the runner writes, and BrowserAI's own log of the other
  18 states that ran it.
- **The programs**: a 29 MB copy of the install, one more with a staged package
  and one that is not installed, the built tool and stand-in, and the assemblies
  the stand-in loaded. They have no digest here. No release was made of either
  version; `17b079b7` is the commit that stands 127 after `v1.1.0` today, and
  `2758d0db` the one that stands 130 after it.

## What it does not show

- **Any scale but 96 dpi.** Each desktop had the DPI of the session, and no
  setting of the machine was changed to get another.
- **Why the dialog of state 24 stopped at 2,105 px.** No log carries the size of
  the screen or its work area.
- **The Windows build.** No file here names it; the Firefox batch of the same
  night was taken on Windows 11 Pro 26200.

## Privacy

Every picture here was looked at, one by one, on 2026-12-25: the only paths they
show are the repository's own scratch folders, and state 07's painted line. The
text files were scanned for the user name, the host name, a home path, an e-mail
address, an id and a token, with a planted control for each, and nothing is left.
