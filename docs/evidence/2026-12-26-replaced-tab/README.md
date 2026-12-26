<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-26 -- a replaced tab that a second start handed to a running browser

**What this is.** The output of `handover.py` of
[the rig](../../probes/2026-12-25-replaced-tab/README.md), three runs of 2026-12-26, from
07:38Z, 07:47Z and 08:09Z, each with one browser after the other: Chrome for Testing
160.0.8195.19 (`chromium-1259`), Chrome for Testing 155.0.8059.12 (`chromium-1247`) and
Playwright's Firefox 162.0 (`firefox-1588`), on Windows 11 Pro 10.0.26300, with the node of
the payload. Each browser had a new scratch profile and its windows on a desktop nobody
sees.

## Cited by

| Record | What it takes from here |
|---|---|
| [kb: the page over loopback](../../../kb/windows/loopback-page.md#the-page-in-two-real-browsers----measured-2026-10-03) | Every figure of the entry on a tab a second start hands over |
| [kb: re-verification](../../../kb/re-verification.md) | The row on a tab that an address on Chromium's own command line opened |
| [`TODO.md`](../../../TODO.md) | The close of the browser tab's item |

## Files

One file a browser in `run-1`, `run-2` and `run-3`, as the rig printed it. The rig's README says what
each field means.

| Lines | What they hold |
|---|---|
| The first | Whether the first tab that was handed over loaded, and how that second start ended |
| One a tab | Twelve in each Chromium and six in Firefox, and in `run-3` four in each: `followed`, `history` and `outcome` are the measurement |
| The last three | Which tabs were still heard, which processes owned a browser's window with its titles in turn, and how the run ended |

**What the three runs hold together.** Every tab left alone read `history` 1 and `closed`,
14 in each Chromium and 8 in Firefox. Every tab whose link was followed read 2 and `kept`,
as often. None is `unclear`. All 81 second starts ended with exit code 0, 80 of them after
85 to 239 ms and one, in `run-3`, after 2,940 ms. In each of the nine files one process
owned the one browser window, whose titles name every tab.

**What differs between the runs.** `run-1` was made before the rig was filed. That form
could start the browser again when the first tab did not load, which it never had to do
(`starts` is 1), and it did not print the line about the windows, which was read
afterwards from the same census by the same function and put in its place.
`runningStill` reads false in its Firefox file because Firefox's first process is a
launcher that ends once the browser is up; the later runs say `firstProcess` in its place.
`run-3` is the rig as it is filed: it passes node's `windowsHide: true` with every start,
which the suite asks of every launch in this repository, and the two runs before it passed
`false`. The tabs read the same either way.

**What is not here.** The process list, the window census itself and the profiles: the
first two hold this machine's paths, and the profiles were deleted. A title's dash is a
question mark, because the rig prints ASCII. `changedOurs` counts two values that a
started Firefox keeps for its own program's path under
`HKCU\Software\Mozilla\Firefox`, which were there before and changed.
