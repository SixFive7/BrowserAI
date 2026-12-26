<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 -- whether a browser closes a replaced tab that a person's start opened

**What it re-establishes.** What Chromium does with `window.close()` in a tab that an
address on the browser's own command line opened, with the page left alone and with one of
its links followed first. Windows hands a person's start to a browser as an address on a
command line, so this is as near as a browser without a window comes to the tab a Start
Menu click opens. Cited by
[the kb](../../../kb/windows/loopback-page.md#the-page-in-two-real-browsers----measured-2026-10-03),
by its row in [the re-verification index](../../../kb/re-verification.md) and by the check
of the browser tab in [`TODO.md`](../../../TODO.md).

**Two rigs.** `replaced.mjs` measures the tab the start itself opened, in a headless
Chromium. `handover.py` with `handover.mjs`, added 2026-12-26, measures the tab a second
start hands to a browser that is already running, in Chromium and in Firefox, with windows
on a desktop nobody sees. Evidence of the second:
[`2026-12-26-replaced-tab`](../../evidence/2026-12-26-replaced-tab/README.md).

**What they do not show.** Windows' own step from a click to the command it has registered
for the default browser. *Corrected 2026-12-26 (previously "The hand-over of a second start
to a browser that is already up", with "which only a person's click shows"), when
`handover.py` measured the hand-over.* `replaced.mjs` cannot: a second headless start on
the same profile opened nothing in the first, in every one of the five rounds that tried
it, so its newer tab is made over the debugging port.

**What they touch.** Each listens on one port of `127.0.0.1` while it runs, with a page of
its own and nothing of BrowserAI's. `replaced.mjs` starts the browser it is given,
headless, once a round, each time with a new profile in the folder it is given, and ends
that process by its own handle. `handover.py` starts one browser with a new profile in the
folder it is given and one more start of the same program for each tab, all of them in a
job that ends with the rig. The desktop, the job and the watch over the screen are those of
[`2026-12-25-browser-parity`](../2026-12-25-browser-parity/README.md): a window on the
visible desktop ends the run. A started Firefox writes values named after its program's
path under `HKCU\Software\Mozilla\Firefox`; the ones that were not there before are taken
out again, and the output counts the ones that changed. ⚠️ **Never give it a browser
a person uses**, and hold the suite lock while it runs.

## Run it: `replaced.mjs`

Node, no package:

```
node replaced.mjs <chrome.exe> <profile folder, new> <rounds>
```

It writes one line a round: whether the first page's link was followed, the length of that
tab's history, how many tabs were open before, whether the first tab closed when its page
was told that a newer one replaced it, what the page says when it stayed, and how many
tabs were open after. On 2026-12-26, six rounds in each of Chrome for Testing 160.0.8195.19
and 155.0.8059.12 took under a minute together.

## Run it: `handover.py`

Python 3.12 or later and the `node.exe` of a payload, no package:

```
python -I handover.py <chromium|firefox> <chrome.exe or firefox.exe> <node.exe> <folder, new> --rounds 6
```

The browser is started with no address and shows its own new tab. Each tab after that comes
from a second start on the same profile, and the tab before it is told that a newer one
replaced it. Tabs alternate between one left alone and one whose link was followed first,
`--rounds` of each. No debugging port is open and nothing drives the browser: a page says
once a second that it is there, and says when it leaves. It writes one line a tab:

| Field | What it says |
|---|---|
| `followed`, `history` | Whether the tab's link was followed, and the tab's `history.length` |
| `outcome` | Over the 4.5 s after the page was told. `closed`: it said it was leaving, and nothing was heard from it after the first second. `kept`: it said no such thing and was heard on. Anything else is `unclear` |
| `second` | The exit code of the second start that opened the newer tab, and after how many milliseconds it ended |

After the tabs it writes which of them are still heard, `openAtTheEnd`; which processes
owned a browser's window, with every title such a window had, which is the second view of
the hand-over; and how the run ended. Six rounds of each kind take about 85 seconds.

**What differs from the start Windows makes.** The commands registered on a Windows 11 with
Chrome and Firefox installed, read 2026-12-26 under `HKCR\ChromeHTML\shell\open\command`
and `HKCR\FirefoxURL-<id>\shell\open\command`, are:

```
"<program>\chrome.exe" --single-argument %1
"<program>\firefox.exe" -osint -url "%1"
```

- The rig adds the profile, `--user-data-dir=<folder>` or `-profile <folder>`, because it
  must not be a person's own.
- It leaves out Firefox's `-osint`. Firefox ends at once when that flag comes with anything
  but `-url` or `-private-window` and one argument. Read 2026-12-26 on the main branch of
  Firefox's source, not in the source of the build measured: `EnsureCommandlineSafe` in
  `toolkit/xre/CmdLineAndEnvUtils.h` makes that check, and in
  `browser/components/BrowserContentHandler.sys.mjs` the flag decides one telemetry record
  and nothing about the tab.
- The program is Chrome for Testing or Playwright's Firefox, not the Chrome, Edge or Firefox
  a person installed.
- The starter is `node.exe`, not Explorer or BrowserAI, and the desktop is one nobody sees.
- The page is the rig's own. It is opened through a redirect, told of its replacement by an
  event and closes itself with `window.close()`, as BrowserAI's is. BrowserAI's script calls
  nothing that adds an entry to a tab's history, by a search of `src/BrowserAI.App/Page` on
  2026-12-26 that found its `window.close()`; a followed link is what adds one.
