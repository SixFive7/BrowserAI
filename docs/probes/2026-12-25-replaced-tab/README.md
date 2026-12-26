<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 -- whether Chromium closes a tab an address on its command line opened

**What it re-establishes.** What Chromium does with `window.close()` in a tab that an
address on the browser's own command line opened, with the page left alone and with one of
its links followed first. Windows hands a person's start to a browser as an address on a
command line, so this is as near as a browser without a window comes to the tab a Start
Menu click opens. Cited by
[the kb](../../../kb/windows/loopback-page.md#the-page-in-two-real-browsers----measured-2026-10-03),
by its row in [the re-verification index](../../../kb/re-verification.md) and by the check
of the browser tab in [`TODO.md`](../../../TODO.md).

**What it does not show.** The hand-over of a second start to a browser that is already
up: a second headless start on the same profile opened nothing in the first, in every one
of the five rounds that tried it. So the tab measured is the one the start itself opened,
and the newer one is made over the debugging port. A browser with a window may treat a tab
that another program had it open in another way, which only a person's click shows.

**What it touches.** It starts the browser it is given, headless, once a round, each time
with a new profile in the folder it is given, and ends that process by its own handle. It
listens on one port of `127.0.0.1` while it runs, with a page of its own and nothing of
BrowserAI's.

## Run it

Node, no package:

```
node replaced.mjs <chrome.exe> <profile folder, new> <rounds>
```

It writes one line a round: whether the first page's link was followed, the length of that
tab's history, how many tabs were open before, whether the first tab closed when its page
was told that a newer one replaced it, what the page says when it stayed, and how many
tabs were open after. On 2026-12-26, six rounds in each of Chrome for Testing 160.0.8195.19
and 155.0.8059.12 took under a minute together.
