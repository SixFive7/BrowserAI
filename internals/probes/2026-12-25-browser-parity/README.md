<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 -- what a server and a page can tell between BrowserAI's browser and a plainly started one

Establishes
[What a server and a page can tell between BrowserAI's browser and the same browser started plainly](../../kb/chromium/fingerprinting.md#what-a-server-and-a-page-can-tell-between-browserais-browser-and-the-same-browser-started-plainly----measured-2026-12-25),
and takes [re-verification row 152](../../kb/re-verification.md) again. Evidence:
[`internals/evidence/2026-12-25-browser-parity/`](../../evidence/2026-12-25-browser-parity/README.md), and, for
`own.mjs` and `visible.py` on a person's screen,
[`internals/evidence/2026-12-28-own-browsers/`](../../evidence/2026-12-28-own-browsers/README.md).

**Why it exists.** The maintainer's requirement is *"I would like the web servers to not see the
difference."*, and nobody had measured what the difference is. This rig measures it and changes
nothing: one page and three listeners of its own on `127.0.0.1` read every channel out of each
browser in turn, and the comparison says per reading whether two browsers answered alike.

## What is here

| File | What it does |
|---|---|
| `site.mjs` | The listeners: the page with its request headers in the order they came, a socket that reads one TLS ClientHello and refuses it, so that any browser gives its hello without a certificate, and an HTTP/2 server whose opening frames are read by a browser that accepts its certificate. JA3 and JA4 are computed here |
| `collect.js` | The page. It computes every reading itself and posts it back, so a browser nobody drives is read the same way as one that is driven |
| `parity.mjs` | The arms, one browser at a time: a plain start of the same program with a new profile, a session through the published BrowserAI with a window and without, and the payload's own child with one switch taken out. Each arm is read whole, then closed and started again on the same profile |
| `run.py` | Runs `parity.mjs` in a kill-on-close job, on a desktop nobody sees unless `--visible` is given; takes out again what the rig's own Firefox copies added to Firefox's registry key |
| `compare.py` | Two arms side by side, per channel: the same, different and how, or varying between two rounds of one arm. `--counts-only` names what differs and gives no value |
| `row152.py` | Row 152's page and arms, `fp.mjs` of the 2026-10-03 evidence, pointed at the tree and browser given, with and without `--enable-automation`, compared pair by pair and against 2026-10-04 |
| `visible.py` | The part that needs a screen, as one command: it opens and closes its browser windows by itself, one at a time |
| `own.mjs` | The same page for a browser a person opens themselves. It starts no browser and shows no window |
| `desk.py`, `desk_probe.py` | The desktop nobody sees, the job and the window census over both desktops; and a harmless window that shows the census can see one |

## What keeps it off the rest of the machine

- **Everything is served from `127.0.0.1`**, and no page of the rig asks for anything else. A
  browser started plainly does what any first start does: it contacts its own vendor.
- **No window reaches the screen** without `--visible`: the census runs four times a second and
  ends the job at the first window on the visible desktop.
- **It ends what it started and nothing else.** A plainly started browser is asked to close by its
  pid, and the job ends whatever is left.
- ⚠️ **Whoever runs it holds the suite lock**, because it starts browsers; no script here takes it.
- ⚠️ **An installed browser is never started.** `firefox-installed` runs a copy of an installed
  Firefox's program folder, with updates switched off by a policy file in the copy, `-no-remote`
  and a new profile. Firefox writes values named after its program's path under
  `HKCU\Software\Mozilla\Firefox`; `run.py` removes the ones named after its copies and leaves every
  other as it was. There is no such arm for Chrome, because a Chrome started from anywhere writes
  under the registry key the person's own Chrome keeps its preference checksums in.
- ⚠️ **What `own.mjs` writes describes a person's own browser.** It belongs in scratch, and only
  what `compare.py --counts-only` says about it belongs in a record. The page takes its storage,
  cookie, cache, database and service worker out of the browser again. **What stays behind is a few
  lines in that browser's history**, all addresses of this page on `localhost` and `127.0.0.1`,
  because a page cannot remove those; the 400 address changes, which could each become such a line,
  are not asked of a person's browser. The page says so when it is done.
- **A reading that stops half way is kept, since 2026-12-28.** The step that leaves the page and comes back
  to it did not end within four minutes in a plain Chromium on the desktop nobody sees, in one trial of
  that day, with every other group read. The page it leaves for opens the first one again after 15 s, and
  `own.mjs` writes what a browser read once it has sent nothing for 45 s, with `whole` false: tried with a
  Chromium that read it whole and a Firefox cut off on purpose, both without a window.

## Running it

From Git Bash, with Python 3.12 or later and a published BrowserAI. `<scratch root>` is under the
user's profile and holds `browsers\` with copies of the pinned browsers:

```
python -I run.py --exe <publish>\BrowserAI.exe --data-root <scratch root> --scratch <scratch> \
    --out <new folder> \
    --arms chromium-plain:3,chromium-window:3,chromium-hidden:3,firefox-plain:3,firefox-window:3,firefox-hidden:3
python -I compare.py <out> --pairs chromium-plain:chromium-window,chromium-plain:chromium-hidden
python -I row152.py --repo <tree> --browsers <scratch root>\browsers --out <new folder>
```

**With a person at the machine**, the visible part and then their own browsers:

```
python -I visible.py --exe <...> --repo <tree> --data-root <...> --scratch <...> --out <new folder>
node own.mjs --out <new folder in scratch>      then http://localhost:47825/ in each browser, one after the other
```

On the hidden desktop `visible.py` took 167 to 262 s on 2026-12-26, four runs, and its two time limits keep it under
ten minutes whatever goes wrong. A person's page takes under a minute in each browser.

**A plain Chromium's page can take minutes instead of seconds**, when Chromium counts it as hidden:
`outcome.page` says so, and `times` how old the page was, in milliseconds, when each group arrived.

**Keep one hold of the lock short.** Give each run a few arms; `compare.py` reads any number of
folders together.

**The canvas digests of the evidence are of another drawing, but for its folder `par6/`**: one emoji of
it was changed on 2026-12-26 between the two, so a digest is compared inside one set of runs and never with them.

**`chromium-window-tabs` and `firefox-window-tabs`** open twenty-one pages in one session, by
address and by a click in turn, and read the language of each twice; `compare.py` leaves them out,
and their counts are in `outcome.tabs`. **A plain Chrome for Testing loads no page at its first start
in a new profile on the machine this was written on**, so a plain arm that is asked for nothing in
15 s is closed and started again, up to five times, and `outcome.starts` says how often.

**A tab a resume brings back is another reading.** The browser runs its page again, from its cache and
with no request, under the name of the first one, so every load says a number of its own and what
such a page reads is kept in `restored`. Until 2026-12-26 the rig wrote it over the first page's
readings. `chromium-window-resumes`, `chromium-window-resumes-lang` and `firefox-window-resumes`
close and resume one session, or restart the payload's own child on one profile, fifteen times or
eight, with a language and a zone of their own, and `outcome.restored` holds what the first script of
the page read each time. `-asked` does it over a page the browser may not keep, so that the tab asks
for it again, and `outcome.asked` holds the `Accept-Language` of each request, the first page's first.
The switches `-lang` and `-accept` add are the rig's. *Corrected 2026-12-26 (previously "and no session
carries them")*: every Chromium session carries `--accept-lang` with its own locale since that day, and `--lang` is still the
rig's alone.

**Two rounds of one arm come first.** A reading that differs between them cannot tell two arms
apart, and `compare.py` counts it as varying by itself. Extension order in Chromium's hello is one
such reading: it is new for every connection, so JA3 is too, and JA4, which sorts them, is not.
