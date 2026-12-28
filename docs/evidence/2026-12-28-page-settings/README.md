<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-28 - the screen, the theme and the pop-ups of a page, and a session that acts as a phone

**Six runs of [the rig](../../probes/2026-12-28-page-settings/README.md) and three of a script of their
own**, between 02:42 and 04:14Z on 2026-12-28, on a desktop nobody sees. Windows **10.0.26300.10253**
with Windows' apps in the dark theme and a main monitor of 3840x2160 at 100 %; `@playwright/mcp`
**0.0.88** with `playwright-core` **1.67.0-alpha-2026-12-17**, Chrome for Testing **160.0.8195.19**
(`chromium-1259`) and Playwright's Firefox **162.0** (`firefox-1588`). The payload's own child was started
with a config BrowserAI had written, and an arm added its keys to it. BrowserAI itself was not in these
runs.

Cited by
[the kb on the screen, the theme and the pop-ups](../../../kb/chromium/fingerprinting.md#the-screen-the-theme-and-the-pop-ups-of-a-session----measured-2026-12-28)
and [the kb on the tabs of a phone](../../../kb/playwright/provisioning-and-timings.md#a-chromium-session-that-acts-as-a-phone-loses-a-tab-at-every-restart-and-how-it-keeps-them----measured-2026-12-28).

## What is here

| File | What it is |
|---|---|
| `s1/` | Chromium hidden and with a window, as BrowserAI started it before (`now`) and with the main monitor as its screen, the dark theme and its own pop-up blocker (`dark`) |
| `s2/` | The same two arms of Firefox, hidden and with a window, and the hidden Chromium's `dark` arm again |
| `d1/` | Three tabs over two restarts: a hidden Chromium as it is (`tabs`), as a Pixel 7 and as an iPhone 15, the Pixel over four restarts with Playwright's blank page put back (`pixel-blank`), and a hidden Firefox as both phones |
| `d2/` | The Pixel with `--app=about:blank` as its first page |
| `k1/`, `k2/` | The way that keeps the tabs, an app window's page first and Chromium's own setting "Continue where you left off": seven sessions, hidden (`kept` twice, `late`, `crash`, `last`) and with a window (`kept`, `late`); beside them an ordinary session whose last tab is closed (`last`) and a Firefox with a window as both phones |
| `chromium-alone/` | The same way in Chromium without Playwright: `exp.mjs.txt` with its runner `exp.py.txt`, what the three runs were given (`plan-*.json`), what they printed (`x3.txt`, `x4.txt`, `x5.txt`, `x5.stderr.txt`), and `read.py.txt`, which counts the lists that miss a tab |
| `parity-before-after.txt` | What the parity rig read of a session before and with the settings |
| `runs.jsonl` | Each run's start, exit code and length, and what the watch over both desktops saw: `leaked` is a window on the visible desktop, and it is `false` nine times |
| `originals.sha256` | The digest of every file as its run wrote it, under the name it has here without `.trimmed` |

In an arm's file each answer and each report stands on a line of its own. `when` is `start` for a page's
first script and `later` for one second after it.

## The screen, the theme and the pop-ups

- **What moved between `now` and `dark`** in the reports of the first tab, of a second one and of one in an
  isolated context is the screen, its free part and the theme. Beside them one reading differed, whether
  the user had just acted, in the first tab of a Firefox with a window. In Chromium the screen
  went from 1920x1080 to 3840x2160 and in a hidden Firefox from 1366x768, of which 1366x720 was free. A
  Firefox with a window read 3840x2160 in both arms, and the free part went from 3840x2112 to all of it:
  the key makes it worse there, and BrowserAI does not set it.
- ⚠️ **Firefox's window is 40 px taller in two later readings of `dark`**: the outer height of the page a
  click opened is 1205 against 1165 in the hidden arm and 1213 against 1173 in the one with a window, and
  after a resize it is 925 against 885 and 933 against 893. By then windows had been stopped, for which Firefox shows a bar of its
  own. Whether that bar is the cause was not looked at.
- **A window the page opens by itself**, from `s2`: while the page is read and 7 s after it loaded, opened in
  `now` and stopped in `dark`; 0.3 s after it loaded, opened in both, with `navigator.userActivation` active
  though nobody had clicked.
- **What a call opens**, the same in all five `dark` arms: a click on a button and on a link, a window
  1.5 s after a click, `browser_evaluate` and `browser_run_code_unsafe` twice. Stopped: the second window
  of one click, one 7 s after the click, and one from a `browser_evaluate` that waits 7 s first. In the
  four `now` arms every one of them opened.
- **The request header of the theme** in a Chromium `now` arm: `dark` in the first page's second request, in an
  isolated context, after `browser_emulate_media` had put the theme back and in the tab a restart
  brought back; `light` in the second tab. In `dark` it was `dark` in each of them.
- ⚠️ **A reopened tab of a hidden Chromium can read a screen of 800x600 in its first script**, in a page of
  784x505. One tab did in `s1`'s `now` arm, in `s2`'s `dark` arm and in one of the two restarts of
  `tabs`; none did in `s1`'s `dark` arm and in the two restarts of `chromium-hidden-last`. The arms of
  `s1` and `s2` kept the first script of one of their two tabs.

## The parity rig before and after

[The parity rig](../../probes/2026-12-25-browser-parity/README.md) was run over two published builds between
04:03 and 04:57Z: `65fa11ba` as it stood, and the same with the three settings and the change to the priorities of
that day. Two rounds of each arm, of the hidden Chromium four without them and five with them, and the same build of each browser
started plainly beside them. [`parity-before-after.txt`](parity-before-after.txt) holds every reading that differs.

- **What the settings moved, of 266 to 297 readings an arm**: the screen and its free part, whether the window and the page
  fit it, the theme and its header, and a pop-up without a click. In a Firefox with a window the theme
  and the pop-up alone.
- **What else differs is no part of them**: how many frames and ticks a page got in a second or in five, which is the machine's
  load, and the picture hash of a Firefox, which is another one at every start, the plain one's included.
- **A third-party frame gave no answer within 5 s** in rounds of both kinds: 3 of 5 with the settings and 1 of 4
  without them in a hidden Chromium, 2 of 4 and 2 of 4 in Firefox. Every round in which it answered gave the same
  answer. One round with the settings had no answer from a worker and from WebRTC either. The machine was busy
  with other work.
- ⚠️ **A page that asked for a window as it loaded got it once in 11 rounds**, in a hidden Chromium, because Playwright's
  own call had just reached it.
- **Against the plain Firefox the theme and the pop-up differ since then.** Playwright's build sets both in its own
  `playwright.cfg`, light and allowed. A person's own Firefox has neither
  ([evidence](../2026-12-28-own-browsers/README.md)).
- The run with the settings ended with exit code 1: the second round of the plain Chromium did not finish, so that arm has one
  round.

## The phone and the tablet

- **What a page read** as a Pixel 7 in Chromium: a screen of 412x915, a page of 412x839, a sharpness of 2.625, one
  touch point, a coarse pointer, the phone's user agent, and `navigator.platform` still `Win32`. As an
  iPhone 15: 393x852, 393x659 and 3, with client hints that say `"iOS"`. In Firefox the screen is the
  page's size and `navigator.maxTouchPoints` is 0. A page without a viewport tag is laid out 980 px wide;
  its `innerWidth` is 981 for the Pixel in Chromium and 980 for the others.
- **Without the way that keeps them, Chromium lost a tab.** Of three tabs the Pixel 7 had two after the first
  restart and one after the second. With Playwright's blank page put back it had two, one, none and
  none. The iPhone 15 lost one at the first restart and none at the second. `--app=about:blank` was not
  taken as an app window: two, then one. The ordinary session beside them had all three both times.
- **With it no tab was lost in 17 restarts**, 12 hidden and 5 with a window, two of them after a crash of the
  browser. Each tab came back with its history, and with what its page had put in `sessionStorage`.
  One blank page more was left at every restart, because the rig closes none. The run that sets the
  setting took 3.0 to 13.9 s.
- ⚠️ **The first request of a reopened tab says two things**: the phone in its user agent, and `?0` and
  `"Windows"` in its client hints, 49 of 49. The page's own script said the phone from its first line on.
  A tab opened by a call said `?1` and `"Android"`. The hidden arms gave the browser a desktop's user
  agent on its command line; the arms with a window did not, and their requests were the same.
- **After the last tab was closed and one opened, a restart brought that one back** and none of the old ones,
  with the setting and without it.
- **Firefox kept all three tabs in all eight restarts**, hidden and with a window, and named the phone from
  the first request on.
- **In Chromium alone**, 48 restarts: `x3` lost one tab of three in one session, at its first restart, and that
  session's second restart had the two that were left; its session after a crash lost none. `x4` lost
  none in 20 and `x5` none in 22, 12 of which are of a session without the way. Why `x3` lost one was not
  found. In `x3` the setting was also written into the profile's file by hand, and Chromium did not
  take it: that session came back empty both times.

## What to know when reading it

- **`s1` was taken with an earlier state of the rig.** It gave a hidden Chromium no user agent, so those two
  arms say `HeadlessChrome` and their window is 1920x1170, where `s2` and every later run have 1936x1214;
  and its page opened one window by itself, once it had loaded, where the page of `s2` tries three.
- **`x5` ended with exit code 1 before its last five sessions.** `x5.stderr.txt` holds the error: the script
  looks for the app window's page one second after the start, and it was not in the list yet. That is
  a fault of the script; what it had read by then stands.
- The lines `files []` in `x3` to `x5` say nothing. The script lists the profile's session files there and
  found none in any of its 73 tries, also in a session whose tabs came back.
- **One reading of most arms**, and a machine that was busy with other work.

## What was changed and what was left out

- Each `.trimmed.json` names in `_trimmed` what was cut from it and the digest of the original: the answer of
  `browser_get_config`, the answers that repeat the tab list or a snapshot's path, and the language and the
  time zone of the machine, on which no reading here rests.
- The scripts are stored with `.txt` behind their name. `<user>` stands for the name in a path, `<rig>` for
  the folder the script ran in and `<tree>` for the repository's.
- Not kept: each run's own log of every call, its page server's log, the children's standard error, the lists of
  processes and windows of the watch, the config files and the profiles.
- Not kept: the arm `pixel-app` of `d2` and its two repeats, which ended in an empty browser because
  that way needs the setting as well, and the first two runs of the script without Playwright.
