<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Payload sizes, first-run provisioning and timings

**Versions in force** unless an entry says otherwise: `@playwright/mcp` 0.0.79 · `playwright-core` 1.63.0-alpha-2026-08-05 · Chrome for Testing 152.0.7977.8 (`chromium-1237`) · Firefox 153.0 (`firefox-1539`) · `ffmpeg` revision 1011 · `winldd` revision 1007 · Node v24.19.0 LTS · Windows 11 Pro 26200.

⚠️ **That line is the baseline the OLDEST entries here were taken at, and it is left standing as one -- *added by addition 2026-09-21, the fourth roll since*.** What the tree resolves today, read from [the payload lock](../../build/payload/package-lock.json) and [the committed `browsers.json` snapshot](../../upstream-snapshots/browsers.json), not from memory: `@playwright/mcp` **0.0.82** · `playwright-core` **1.64.0-alpha-1789764292000** (epoch milliseconds and not a date, and nothing here parses it as one) · Chrome for Testing **154.0.8037.0** (`chromium-1246`) · Firefox **156.0** (`firefox-1549`) · `ffmpeg` revision **1011** · `winldd` revision **1007** · Node **v24.21.0** LTS. **Every dated entry below states the versions it was taken at**, which is what makes this a baseline, not a claim about any of them; an entry with no versions of its own was taken at the line above.
Measured on [the reference machine](../README.md#the-reference-machine).

## Component sizes

Measured during the 2026-08-13 research. Every row is a version-specific artifact
size, so every row is `[FLOATS]`.

| Component | Version / revision | Size |
|---|---|---:|
| `node.exe` | v24.19.0 LTS | 88.53 MB |
| `@playwright/mcp` + `playwright-core` tree | 0.0.79 | 18.11 MB |
| `chromium-headless-shell` | rev 1237 | 268.49 MB |
| `ffmpeg` | rev 1011 | 3.35 MB |
| `winldd` | rev 1007 | 0.25 MB |
| full `chromium` | rev 1237 (152.0.7977.8) | 426.88 MB |

**The six rows above total ~806 MB installed, ~239 MB compressed** -- 7z LZMA2
`-mx=5`. That is the figure for a **bundled** build, browsers inside the
installer, and it excludes BrowserAI's own binary. **Nothing ships in that shape
today.** Browsers are [provisioned on first run](#first-run-provisioning), so the
installed payload is what `current\` holds, and it has now been **weighed and not
added up**: an installed `current\` measures **130,434,952 B = 124.39 MiB
across 200 files** (`BrowserAI.exe` 17,853,952 · `payload\` 111,984,018 ·
`BrowserAI.xml` 596,517 · `sq.version` 465) -- **466 B more** than the *packaged*
130,434,486 in [row 85](../re-verification.md), which is not a
discrepancy: 465 of those bytes are `sq.version`, which Velopack writes into
`current\` at install and which the package does not carry. **Disk after first
run was 130,434,952 + 451,389,780 =
581,824,732 B = 554.87 MiB ≈ 582 MB**, and that sum is `[STALE]` since
2026-09-17: **both addends have moved and neither was re-measured into it.**
Chromium's term is `chromium-1237`; the family is at **1245** and weighs
**454,699,952 B across 308 files**, measured 2026-09-17 on the reference
machine -- 3,310,172 B more. The `current\` term is the **one-executable**
layout of 2026-08-17, and since 2026-09-15 an install holds **two** binaries
plus a second XML, so the figure it names is not the directory the sentence
describes. **It is left exactly as it was measured and not adjusted**, which
is what this marker exists instead of: a derived total carries no date of its
own, which is the failure the 2026-08-17 correction below already records
against the previous version of this same sentence -- the same defect, in the
replacement for it.

> ✅ **RE-DERIVED 2026-09-17, hours later, from two addends measured that day and
> nothing else.** The `1.0.0` release cut that afternoon installed itself on the
> reference machine, so `current\` was weighed as the thing the sentence
> describes and not reconstructed: **143,574,278 B across 207 files**
> (`BrowserAI.Server.exe` 19,210,752 · `BrowserAI.exe` 10,412,544 ·
> `payload\` 112,410,768 across 200 files · `BrowserAI.Server.xml` 1,045,834 ·
> `BrowserAI.Core.xml` 386,380 · `BrowserAI.xml` 84,908 ·
> `THIRD-PARTY-NOTICES.txt` 22,610 · `sq.version` 482). With
> `chromium-1245` at 454,699,952 B, **disk after first run is 143,574,278 +
> 454,699,952 = 598,274,230 B = 570.56 MiB ≈ 598 MB.** Both terms were measured
> within hours of each other on one machine, which is the property the stale sum
> lacked; the stamp above is left standing as the record of what the debt was.
> **It will go stale again on the next build**, because the `current\` term moves
> with every publish -- that is a property of a derived total and not a defect in
> this one.

The ~806 MB total is kept
because a bundled build is the fallback if the Chrome-for-Testing redistribution
question is ever resolved favourably -- but it is **not** the figure for disk
after first run, as this file and the charter both once said: it counts
`chrome-headless-shell` (268.49 MB), which is not provisioned at all.

> ⚠️ **Corrected 2026-08-17 (previously "the installed payload is `node.exe` +
> the JS tree + BrowserAI = **116.40 MiB** (88.53 + 18.11 + 9.76), and disk after
> first run is 116.40 + 430.48 = **546.88 MiB ≈ 573 MB**").** The arithmetic was
> right and one of its three terms had gone stale: `9.76` was the **2026-08-15
> spike** binary, taken before the proxy had sessions, artifact routing,
> provisioning, a sweeper, an update lane or a registrar in it, and the number
> outlived the artifact by two days and roughly 7 MiB. **This is the failure the
> floats-and-re-verify convention exists to catch and did not**, because a
> derived total carries no date of its own: the sum read as current while one
> addend was a fortnight old. The replacement is a **weight, not a sum** -- the directory that
> actually ships, measured whole -- so the next stale term cannot hide inside it.
> The old figure is retained above in this note and not deleted, because a
> reader who learned `116.40` needs to find out it was reviewed and replaced.

**BrowserAI's own binary is ~17.0 MiB and it moves on every commit.** Three
publishes present on the machine on **2026-08-17** measured **17,853,952 B**
(the one inside the 0.9.x install above, 17.03 MiB), **17,911,808 B**
(`artifacts/publish-release`) and **17,954,304 B** (the current Release publish)
-- `PublishAot`, win-x64, self-contained, all three. **Do not treat any of them as
*the* size.** The spread across three artifacts of the same product on one day is
the point: this is the most volatile figure in this article, and it floats on
**our own product** and not on an upstream, which is why no marker is stamped
on it -- the checkable figure is the packaged `current\` above, which is a
directory somebody can weigh, and it is carried by
[row 85](../re-verification.md) with the rest of the update lane's
numbers.

> ⚠️ **Corrected 2026-08-17 (previously "**BrowserAI's own binary is 9.76 MiB** --
> 10,233,856 bytes ... measured by [the 2026-08-15 spike](../mcp/sdk.md#driving-the-whole-sdk-aot-passthrough-filters-and-cancellation)").**
> The spike's measurement stays true of the spike and is still recorded there;
> what was wrong was carrying it forward as the product's size. It had already
> been contradicted in this repository without this line being swept -- the
> build order's own step 5 recorded **10,461,696 bytes** the following day --
> which is the same half-done correction the entry it replaced was itself
> written to fix.

The trimmed self-contained fallback at ~70 MB is
still `[UNVERIFIED]`, nothing having been built in that configuration.

> ⚠️ **Where ~380 MB came from, and why it is retired.** The update budget was
> written against a "~380 MB footprint dominated by Chromium", with ~600-700 MB
> transient disk during a swap and a full re-extraction of ~380 MB per update.
> That figure is `806 − 427`: the payload of an intermediate design that had
> dropped full Chromium but still shipped `chrome-headless-shell`. **`current\`
> contains no Chromium of any kind today**, so the number and its "dominated by
> Chromium" description are both dead. Against a ~117 MB payload the swap holds
> old + new `current\` simultaneously, so the transient budget is **~235 MB** and
> a re-extraction is ~117 MB; browsers live outside `current\` and are untouched
> by the swap (verified 2026-08-15,
> [kb: Velopack](../packaging/velopack.md#where-state-may-live----the-finding-the-provisioning-design-rests-on)).
> The **compressed** size of the current payload has never been measured -- the
> ~239 MB above is for the browser-dominated tree, and `node.exe` is now the bulk
> of what is left -- so every full-package download figure remains `[UNVERIFIED]`.

**Verified 2026-08-16 @ Node v24.19.0 / `@playwright/mcp` 0.0.79, by assembling
the payload** ([`build/Build-Payload.ps1`](../../build/Build-Payload.ps1)).
Both rows hold to the byte, and the unit in this table is **MiB** and not MB:
`node.exe` is **92,825,416 B = 88.53 MiB**, and `node_modules` is
**18,993,773 B = 18.11 MiB** -- of which `playwright-core` is 13.18 MiB,
`playwright` 4.85 MiB (the [never-loaded wrapper](tools-and-artifacts.md#the-tool-surface-and-the-package-shape))
and `@playwright/mcp` itself only **0.08 MiB**. Re-establish with
`pwsh -File build/Build-Payload.ps1`, which writes the byte counts into
`payload/payload.json`. `[FLOATS]`

**Node's `LICENSE` is not published beside `node.exe`.** Measured 2026-08-16:
`https://nodejs.org/dist/v24.19.0/win-x64/` lists exactly `node.exe`,
`node.lib`, `node_pdb.7z` and `node_pdb.zip`, and the version root
`https://nodejs.org/dist/v24.19.0/` carries only archives, installers, `docs/`
and the three `SHASUMS256.txt*` files. **There is no standalone `LICENSE` at
either path.** The only route to it is inside an archive:
`node-v24.19.0-win-x64.zip` holds `node-v24.19.0-win-x64/LICENSE` at
**160,552 B** beside the executable. That archive is **37,304,352 B =
35.58 MiB**, so taking the licence route also downloads **~53 MB less** than
fetching the bare `node.exe`. This matters because
[Shipping our own runtime](../../ARCHITECTURE.md#the-runtime-it-ships) requires Node's full
`LICENSE` to ship -- it aggregates the OpenSSL, ICU, V8, zlib and c-ares terms --
and the obvious build, one `GET` of `win-x64/node.exe`, ships no licence at all
and reports nothing. Re-establish by listing both URLs. `[FLOATS]`

**A single `node.exe` drives the full MCP protocol** -- no npm, no `node_modules`
belonging to Node, no `.cmd` shims. Verified by execution, again on 2026-11-17
under v26.13.1 and on 2026-12-21 under v26.15.1, by every raw-child rig of that day. ⚠️ *Corrected 2026-11-17 (previously "Node **v26 is Current and
not LTS and its `node.exe` is 10.62 MiB larger**")*: v26 is the long-term line
now, Lithium, and the payload's Node is v26.13.1, whose `node.exe` is 100,089,160 B
against v24.21.0's 93,580,104 B, read out of the two payloads that day.
*Corrected 2026-12-21 (previously "the payload's Node is v26.13.1, whose `node.exe`
is 100,089,160 B"):* the payload's Node is v26.15.1, whose `node.exe` is
100,523,336 B, read out of the payload that day beside the earlier payload's
100,089,160 B.
The
reading of 2026-09-23 follows as it was written. Node **v26 is Current
and not LTS and its `node.exe` is 10.62 MiB larger** -- measured 2026-09-23:
`nodejs.org/dist/index.json` gives v26.10.0 with `lts: false` and v24.21.0 as
`Krypton`, and `node.exe` read out of each official win-x64 archive without
extracting it is **104,714,056 B against 93,580,104 B**, a delta of 11,133,952 B.
The payload's own `node.exe` is that second figure to the byte and reports
v24.21.0. *Corrected 2026-09-23 (previously "its `node.exe` is 10 MB larger"),
which named no date and no version pair.* `[FLOATS]`

**The vendored JS tree contains zero native binaries** and is portable as-is.
**It also declares no install script**: verified 2026-08-16 across the resolved
`package-lock.json`, the only `hasInstallScript` entry is `fsevents`, which is
`optional` and `darwin`-only and is therefore never installed on Windows. A
vendoring build that runs `npm install` without `--ignore-scripts` -- which is
what `build/Build-Payload.ps1` does deliberately, so an upstream change is not
suppressed -- currently executes nothing. `[FLOATS]`
**`ffmpeg` is required for video capture** -- without it the `video` artifact type
throws. `[FLOATS]`

## First-run provisioning

> **Re-measured 2026-12-21 at chromium 1259 and firefox 1588**, on the
> `@playwright/mcp` 0.0.85 -> 0.0.88 roll (`playwright-core`
> 1.66.0-alpha-2026-11-09 -> 1.67.0-alpha-2026-12-17). Two clean runs per
> family through the same rig, byte-identical within each pair, plus a `HEAD` on
> each of the four archives. **Both browsers are new browsers again**: Chromium
> 158.0.8127.18 -> **160.0.8195.19**, `+113,451,574` B on the wire for its archive
> and `+242,564,860` B in its tree, which gained one file, `chrome_renderer.dll`,
> and Firefox 159.0 -> **162.0**, `+2,380,814` B on the wire and `+5,383,120` B on
> disk at the same 64 files. `ffmpeg` **1013** and `winldd` **1007** did not move,
> which is the control, and each now holds one file fewer: the
> `DEPENDENCIES_VALIDATED` that `playwright-core` 1.67 no longer writes. The rig is
> [`docs/probes/2026-09-16-provisioning`](../../docs/probes/2026-09-16-provisioning/README.md),
> run from a copy whose changes its header names, and the run is
> [`docs/evidence/2026-12-21-adopted-playwright`](../../docs/evidence/2026-12-21-adopted-playwright/README.md),
> its `provisioning/` folder.
>
> ✅ **Re-measured 2026-11-17 at chromium 1254 and firefox 1573**, on the
> `@playwright/mcp` 0.0.83 -> 0.0.85 roll (`playwright-core`
> 1.64.0-alpha-1790635538000 -> 1.66.0-alpha-2026-11-09). Two clean runs per
> family through the same rig, byte-identical within each pair, plus a `HEAD` on
> each of the four archives. **Both browsers are new browsers this time**:
> Chromium 155.0.8059.12 -> **158.0.8127.18**, `+8,536,653` B on the wire for
> its archive and `+13,685,735` B in its tree at the same 307 files, and Firefox
> 156.0 -> **159.0**, `+2,842,008` B on the wire and `+8,490,010` B on disk,
> with **one file more**, `firefox\notification-helper.exe`. **`ffmpeg` moved
> too, for the first roll since this section was written**: 1011 -> **1013**,
> `+251,836` B on the wire and `+507,904` B on disk at the same four files.
> `winldd` **1007** did not move, which is the control. The rig is
> [`docs/probes/2026-09-16-provisioning`](../../docs/probes/2026-09-16-provisioning/README.md)
> and the run is
> [`docs/evidence/2026-11-17-provisioning-1254`](../../docs/evidence/2026-11-17-provisioning-1254/README.md).
>
> ✅ **Re-measured 2026-10-03 at chromium 1247 and firefox 1553**, on the
> `@playwright/mcp` 0.0.82 -> 0.0.83 roll (`playwright-core`
> 1.64.0-alpha-1789764292000 -> 1.64.0-alpha-1790635538000). Two clean runs per
> family through the same rig, byte-identical within each pair, plus a `HEAD` on
> each of the four archives. **Chromium moved this time, for the first roll since
> 1244**: 1247 carries a new `browserVersion`, 154.0.8037.0 -> **155.0.8059.12**,
> and `cftUrl()` is keyed on the version, so the archive is a new archive:
> `+1,549,867` B on the wire, `+3,540,290` B and **one file fewer** in the
> Chromium tree. **Firefox is a rebuild** of the same 156.0: `+1,682` B on the
> wire and `+1,512` B on disk, with the file count unchanged at 63. `ffmpeg`
> **1011** and `winldd` **1007** did not move. The rig is
> [`docs/probes/2026-09-16-provisioning`](../../docs/probes/2026-09-16-provisioning/README.md)
> and the run is
> [`docs/evidence/2026-10-03-provisioning-1247`](../../docs/evidence/2026-10-03-provisioning-1247/README.md).
>
> ✅ **Re-measured 2026-09-21 at chromium 1246 and firefox 1549**, on the
> `@playwright/mcp` 0.0.81 -> 0.0.82 roll that retired the dated
> `playwright-core` override. Two clean runs per family through the same rig,
> byte-identical within each pair, plus a `HEAD` on each of the four archives.
> **Chromium did not move, again and for the same reason**: 1246 carries the same
> `browserVersion` 154.0.8037.0 as 1245 and 1244, `cftUrl()` is keyed on the
> version, so the archive, the tree and the wire total are identical to the byte
> and the file for the third roll running. **Firefox moved properly this time**
> - 155.0 -> **156.0** is a new Firefox and not a rebuild - `+1,431,551` B on
> the wire and `+3,458,122` B on disk, and **two files more** instead of the
> same 61. `ffmpeg` **1011** and `winldd` **1007** did not move. The rig is
> [`docs/probes/2026-09-16-provisioning`](../../docs/probes/2026-09-16-provisioning/README.md)
> and the run is
> [`docs/evidence/2026-09-21-provisioning-1246`](../../docs/evidence/2026-09-21-provisioning-1246/README.md).
>
> ✅ **Re-measured 2026-09-17 at chromium 1245 and firefox 1548, and the
> `[STALE]` this section carried for a day is cleared.** The figures below are
> what those revisions produce. **Chromium did not move at all**, and this is
> why: `playwright-core` builds Chromium's URL with `cftUrl()`,
> keyed on `browserVersion` and not on the revision, and 1245 carries the
> **same** `browserVersion` 154.0.8037.0 as 1244 -- so the archive fetched is the
> same archive, the tree is the same tree to the byte and the file, and the only
> thing that changed is the directory it lands in. **Firefox moved by 902 bytes
> on disk and 327 on the wire.** `ffmpeg` **1011** and `winldd` **1007** did not
> move. The rig is
> [`docs/probes/2026-09-16-provisioning`](../../docs/probes/2026-09-16-provisioning/README.md)
> and the run is
> [`docs/evidence/2026-09-17-provisioning-1245`](../../docs/evidence/2026-09-17-provisioning-1245/README.md).

**Re-measured 2026-12-21 by exact `content-length` from the CDN: 331.1 MB
down.** `chrome-win64.zip` 329,271,858 B + `ffmpeg-win64.zip` 1,663,577 B +
`winldd-win64.zip` 128,684 B = **331,064,119 B**, at chromium **1259** /
160.0.8195.19, ffmpeg **1013**, winldd **1007**, under `playwright-core`
1.67.0-alpha-2026-12-17 and `@playwright/mcp` 0.0.88. *Corrected 2026-12-21
@ chromium 1259 (previously "Re-measured 2026-11-17 ... 217.6 MB down ...
`chrome-win64.zip` 215,820,284 B ... = 217,612,545 B, at chromium 1254 /
158.0.8127.18"): the browser moved, `+113,451,574` B, an archive last modified
2026-12-08; `ffmpeg-win64.zip` and `winldd-win64.zip` are byte-identical, which
is the control.* Arithmetic for slower links, re-derived from that total:
**4 m 25 s at 10 Mbps, 44 m 9 s at 1 Mbps** *(previously 2 m 54 s and 29 m 1 s)*.

*The 2026-11-17 reading, kept as it was written:* `chrome-win64.zip`
215,820,284 B + `ffmpeg-win64.zip` 1,663,577 B + `winldd-win64.zip` 128,684 B
= 217,612,545 B, at chromium 1254 / 158.0.8127.18, ffmpeg 1013, winldd 1007,
under `playwright-core` 1.66.0-alpha-2026-11-09 and `@playwright/mcp` 0.0.85.
*Corrected 2026-11-17 @ chromium 1254 (previously "Re-measured 2026-10-03 ...
208.8 MB down ... `chrome-win64.zip` 207,283,631 B + `ffmpeg-win64.zip`
1,411,741 B ... = 208,824,056 B, at chromium 1247 / 155.0.8059.12, ffmpeg
1011"): the browser and ffmpeg both moved, `+8,536,653` B and `+251,836` B;
`winldd-win64.zip` is byte-identical, which is the control.* Arithmetic for
slower links, re-derived from that total: **2 m 54 s at 10 Mbps, 29 m 1 s at
1 Mbps** *(previously 2 m 47 s and 27 m 51 s)*.

*The 2026-10-03 reading, kept as it was written:* `chrome-win64.zip`
207,283,631 B + `ffmpeg-win64.zip` 1,411,741 B + `winldd-win64.zip` 128,684 B
= 208,824,056 B, at chromium 1247 / 155.0.8059.12, ffmpeg 1011, winldd 1007,
under `playwright-core` 1.64.0-alpha-1790635538000 and `@playwright/mcp`
0.0.83. *Corrected 2026-10-03
@ chromium 1247 (previously "Re-measured 2026-09-21 ... 207.3 MB down ...
`chrome-win64.zip` 205,733,764 B ... = 207,274,189 B, at chromium 1246 /
154.0.8037.0"): the version moved, so the archive did, `+1,549,867` B; the two
shared archives are byte-identical, which is the control for the one that
moved.* Arithmetic for slower links, re-derived from that total: **2 m 47 s at
10 Mbps, 27 m 51 s at 1 Mbps** *(previously 2 m 46 s and 27 m 38 s)*.

*The 2026-09-21 reading, kept as it was written:* `chrome-win64.zip`
205,733,764 B + `ffmpeg-win64.zip` 1,411,741 B + `winldd-win64.zip` 128,684 B
= 207,274,189 B, at chromium 1246 / 154.0.8037.0, under `playwright-core`
1.64.0-alpha-1789764292000 and `@playwright/mcp` 0.0.82. *Verified 2026-09-21 @
chromium 1246 -- **every byte of it is unchanged from the 2026-09-17 reading at
1245 and the 2026-09-16 one at 1244**, because all three archives are the same
archives: the revision moved and `browserVersion` did not, and Chromium's URL is
keyed on the version. Three rolls have now moved this revision and none has moved
this number, which is the pattern and not a coincidence.* *Corrected
2026-09-21 (previously "Re-measured 2026-09-17 ... at chromium **1245** ... under
`playwright-core` 1.64.0-alpha-2026-09-17 and `@playwright/mcp` 0.0.81"): every
figure in the sentence is unchanged and the versions it was taken at are not.* Arithmetic for slower
links: **2 m 46 s at 10 Mbps, 27 m 38 s at 1 Mbps**.

Peak disk during provisioning is **~640 MiB**, while the archive and the
extracted tree coexist. ***Relabelled 2026-08-18: that is arithmetic, not a
measurement*** -- nobody has sampled free space across a provisioning run, and the
sum did not land where the number does (207,274,189 B is 197.67 MiB, plus the
437.24 MiB extracted tree, is ~635 MiB; 640 is 5 × 128 MiB, a round number the
arithmetic does not give). *Re-derived 2026-10-03 @ chromium 1247: 208,824,056 B
is 199.15 MiB, plus the 440.61 MiB tree measured below, is 639.76 MiB, so at this
revision the sum does land on the round number. It is still arithmetic.* It also assumes an ordering nobody observed: that the
archive is fully present before extraction begins and is removed afterwards.
⚠️ **It gates nothing any more, and the `[UNVERIFIED]` ask it carried is closed
as moot.** *Corrected 2026-09-17 (previously "**It matters because it ships as a
refusal** -- `SessionManager.RequiredFreeBytes` is `640L * 1024 * 1024` and a
session is declined against it. ⚠️ **The margin is still in the safe direction
and is now ~5 MiB rather than ~15 MiB** -- the arithmetic peak moved 625 →
635 MiB with the 1237 → 1244 roll, and two more rolls of that size would cross
it. **The constant is left alone here**, because moving a shipped refusal
threshold is a decision rather than a re-measurement; it is raised where
decisions are raised. ... Settle it by sampling free space every 250 ms across the
run already timed twice at 10.81 s and 10.60 s.")* The maintainer removed the
check outright on 2026-09-17, in his words: *"Remove the free space check.
Checking for free space is out of scope and makes our project more complicated.
I do not want to check for that at all."* `SessionManager.RequiredFreeBytes`,
the `init` refusal it drove and `SessionErrors.InsufficientDisk` are gone, and
`HouseRuleTests.NothingAsksAVolumeHowMuchRoomItHas` holds the absence.
**The ~635 MiB arithmetic stays here as arithmetic** -- it is what a reader
budgeting a machine wants and it is still the honest sum -- but no threshold is
derived from it, so the open ask to sample free space every 250 ms across a run
has nothing left to settle and is withdrawn, not answered. **This file is
where that number lives** -- the rest of the repository cites it instead of
restating it. The component byte counts above **are** measured; re-establish
those with a `HEAD` on the three URLs below. `[FLOATS]` for the components, and
the peak is arithmetic that nothing acts on.

> ⚠️ `Corrected 2026-09-16 @ chromium 1244 / 154.0.8037.0 · playwright-core
> 1.64.0-alpha-2026-09-14 · @playwright/mcp 0.0.81 (previously "**Settled
> 2026-08-15 and re-measured 2026-08-16 by exact `content-length` from the CDN:
> 203.8 MB down.** `chrome-win64.zip` 202,283,919 B + `ffmpeg-win64.zip`
> 1,411,741 B + `winldd-win64.zip` 128,684 B = **203,824,344 B** ... at chromium
> **1237** / 152.0.7977.8 ... **2 m 43 s at 10 Mbps, 27 m 11 s at 1 Mbps**")`.
> **Chromium's archive is the only component that moved**: 202,283,919 →
> 205,733,764 B, `+3,449,845`. `ffmpeg-win64.zip` and `winldd-win64.zip` are
> byte-identical at the same revisions, which is what a revision that did not
> move looks like and is the control for the two that did.
>
> ⚠️ **The re-establish sentence below was wrong for Chromium and is corrected
> with it.** Chromium does **not** resolve under
> `builds/chromium/<revision>/`: `playwright-core` builds its URL with
> `cftUrl()`, which is `builds/cft/<browserVersion>/win64/chrome-win64.zip`
> **keyed on the browser version and not on the revision**, off the bare
> `https://cdn.playwright.dev` mirror and not the `/dbazure/download/playwright`
> one the other three use. Confirmed against upstream's own output and not
> derived: the installer prints the URL it fetched, and it is that string to the
> byte. The three revision-keyed archives are unaffected.

`Corrected 2026-12-21 @ chromium 1259 (previously "**On disk it is now 454.15
MiB: 476,209,864 B across 315 files**", the reading at 1254)`. **On disk it is now
685.48 MiB: 718,774,770 B across 313 files**, over two clean runs into an empty
root that came back identical to each other -- `chromium-1259` 714,490,837 B
(681.39 MiB) across 307 files, `ffmpeg-1013` 4,025,246 B across 3, `winldd-1007`
258,560 B across 2, and `.links` 127 B. **The Chromium tree grew by 242,564,860 B**,
237,248,512 B of it one new file, `chrome_renderer.dll`, with `chrome.dll`
7,357,440 B larger: its `chrome-win64` holds 306 files against 1254's 305, and the
directory still holds 307 because `playwright-core` 1.67 writes no
`DEPENDENCIES_VALIDATED` beside a Chromium. **The two files fewer are markers**:
`ffmpeg` and `winldd` are unchanged to the byte, which is the control, and each
lacks the empty `DEPENDENCIES_VALIDATED` a 1.66 install wrote. `.links` is 46 B
longer because this run's payload copy sat at a longer path. The peak arithmetic
of the paragraph above moves with it: 331,064,119 B + 718,774,770 B is
1,049,838,889 B, 1,001.20 MiB, and it is still arithmetic.

⚠️ `Corrected 2026-11-17 @ chromium 1254 (previously "**On disk it is now 440.61
MiB: 462,016,225 B across 315 files**", the reading at 1247)`. **On disk it is now
454.15 MiB: 476,209,864 B across 315 files**, over two clean runs into an empty
root that came back identical to each other -- `chromium-1254` 471,925,977 B
(450.06 MiB) across 307 files, `ffmpeg-1013` 4,025,246 B across 4, `winldd-1007`
258,560 B across 3, and `.links` 81 B. **The Chromium tree grew by 13,685,735 B at
the same file count**, and its file list is 1247's but for the version-named
manifest; `ffmpeg` grew by 507,904 B at the same four files; `winldd` is unchanged
to the byte and the file, which is the control. The peak arithmetic of the
paragraph above moves with it: 217,612,545 B is 207.53 MiB, plus 454.15 MiB, is
661.68 MiB, and it is still arithmetic.

⚠️ `Corrected 2026-10-03 @ chromium 1247 (previously "**458,475,923 B across 316
files**", the reading at 1246, 1245 and 1244)`. **On disk it is now 440.61 MiB:
462,016,225 B across 315 files**, over two clean runs into an empty root that came
back identical to each other -- `chromium-1247` 458,240,242 B (437.01 MiB) across
307 files, `ffmpeg-1011` 3,517,342 B across 4, `winldd-1007` 258,560 B across 3,
and `.links` 81 B. **The Chromium tree grew by 3,540,290 B and lost one file**;
the two shared components are unchanged to the byte and the file, which is the
control. `.links` is 12 B longer because this run's payload sat in a git worktree
with a longer path, which is the reason given below for comparing the three
component subtrees and never the root total.

✅ `Verified 2026-09-21 @ chromium 1246 -- **458,475,923 B across 316 files,
byte-identical and file-identical to the 1245 and 1244 readings**, over two clean
runs into an empty root that came back identical to each other as well
(`chromium-1246` 454,699,952 B across 308 files, `ffmpeg-1011` 3,517,342 B across
4, `winldd-1007` 258,560 B across 3, `.links` 69 B). The archive is keyed on
`browserVersion`, which has not moved across three revisions.`

✅ `Verified 2026-09-17 @ chromium 1245 -- **458,475,923 B across 316 files,
byte-identical and file-identical to the 1244 reading**, over two clean runs into
an empty root that came back identical to each other as well. The directory is
`chromium-1245` and everything inside it is what `chromium-1244` held: the
archive is keyed on `browserVersion`, which did not move.`

⚠️ `Corrected 2026-09-16 @ chromium 1244 (previously "**On disk it is
430.48 MiB** ... **451,389,780 B across 318 files** -- `chromium-1237`
447,613,809 B (426.88 MiB)")`. **On disk it is 437.24 MiB**, measured twice by
provisioning into an empty root and summing the files, **byte-identical across
both runs**, and again at 1245 on 2026-09-17: **458,475,923 B across 316 files**
-- `chromium-1245` (`chromium-1244` when this was first taken)
454,699,952 B (433.64 MiB) across 308 files, `ffmpeg-1011` 3,517,342 B
(3.35 MiB) across 4, `winldd-1007` 258,560 B (0.25 MiB) across 3, and `.links`
69 B. **Two files fewer and 7,086,143 B more**, all of it inside the Chromium
tree; the two shared components are unchanged to the byte and the file.

> **`.links` read 69 B on both families this time**, where the 2026-08-19
> Firefox run recorded 95 B -- it holds the absolute path of the `playwright-core`
> that asked for the install, so it is a property of where this repository sits
> on disk and not of a revision. It is included in the root totals above and
> is the one component of them that another machine will not reproduce; compare
> the three component subtrees, never the root total.

> ⚠️ **Corrected 2026-08-16 @ chromium rev 1237 (previously "433 MiB on disk ...
> chromium 428 MiB + ffmpeg 4 + winldd 1").** **On disk it was 430.48 MiB**, and
> the figure before that was three rounded components added up. Measured twice by
> provisioning into an empty root and summing the files: **451,389,780 B across
> 318 files** -- `chromium-1237` 447,613,809 B (426.88 MiB), `ffmpeg-1011`
> 3,517,342 B (3.35 MiB), `winldd-1007` 258,560 B (0.25 MiB) and `.links` 69 B.
> 426.88 is exactly what [the component table](#component-sizes) already
> recorded for full Chromium, so the two halves of this file disagreed by
> 2.5 MiB. **That component table is about `chromium-1237` and has not been
> re-measured at 1244**; only the provisioning figures in this section have.
>
> **The downstream "≈ 570 MB after first run" survives, and the reason is
> stated because it nearly produced a second wrong number.** That figure adds a
> payload quoted in **MB** to browsers quoted in **MiB**, and the payload's
> components are themselves MiB -- so the honest sum is 116.40 + 430.48 =
> **546.88 MiB, which is 573 MB**. The recorded ≈ 570 was right by way of two
> conflations that cancelled. It is now stated in one unit above, and the first
> attempt at this correction wrote "≈ 548 MB" by mixing them the other way.

**End to end it takes 20.83 s and 21.52 s on this machine's link**, measured twice
on 2026-12-21 at chromium **1259** into an empty browsers root, exit 0 both
times, with the installer inside a job object at below-normal priority.
*Corrected 2026-12-21 @ chromium 1259 (previously "**20.59 s and 16.98 s**
... measured twice on 2026-11-17 at chromium **1254**")*: 113.5 MB more on the
wire, a different priority and that day's link, and no phase was timed, so this
is the machine and the link on the day. *Corrected 2026-11-17 @ chromium 1254 (previously "**13.25 s and 17.05 s**
... measured twice on 2026-10-03 at chromium **1247**")*: 8.8 MB more on the wire
is under a second at this link's rate, and the first run was the slower one, so this
is still the machine and the link on the day. *Corrected 2026-10-03 @ chromium 1247 (previously "**11.28 s and 11.31 s**
... measured twice on 2026-09-21 at chromium **1246**")*: 1.5 MB more on the wire
does not explain four seconds, and the second run was the slower one, so this is
the machine and the link on the day. *Corrected 2026-09-21 @ chromium 1246 (previously "**11.29 s and 12.51 s**
... measured twice on 2026-09-17 at chromium **1245**"); corrected 2026-09-17 @
chromium 1245 (previously "**10.81 s and 10.60 s** ... measured twice on
2026-09-16")* -- and **the bytes did not move at all**, so
this is the link and the machine on the day, not anything about the
revision, which is exactly what `[MACHINE]` on this figure means. Re-establish by
timing `node.exe cli.js install-browser chromium --no-shell --no-progress`
against a fresh directory, with `PLAYWRIGHT_BROWSERS_PATH` pointed at it --
[`docs/probes/2026-09-16-provisioning`](../../docs/probes/2026-09-16-provisioning/README.md)
is the rig. `[FLOATS]` `[MACHINE]`

> ⚠️ `Corrected 2026-09-16 @ chromium 1244 (previously "**End to end it takes
> 12.6 s and 12.0 s on a ~300 Mbps link**, measured twice on 2026-08-16 ...
> Chromium's download and extraction together take **0.3 s → 11.7 s**, `ffmpeg`
> a further **0.5 s** and `winldd` **0.4 s**")`. **Faster on a larger download**,
> which is the link on the day and not a property of the revision -- this is a
> `[MACHINE]` number and the only transferable half is that it is seconds
> and not minutes.
>
> ⚠️ **The per-phase boundaries are NOT re-measured and have been dropped and not
> carried forward.** They came from the installer's own output timestamped
> per line, and that reading is not available through a pipe: Node buffers
> stdout when it is not a console, so both lines of a two-line install arrive
> together at process exit -- measured here at 5 ms apart for a download that
> took ten seconds. Whoever wants the phases back needs a console or an
> unbuffered channel, and until then a per-phase figure would be a number the
> instrument cannot produce.

> ⚠️ **Corrected 2026-08-16 (previously "20.3 s on a 300 Mbps link, measured
> 2026-08-14 ... an upper bound rather than a measurement").** It was an upper
> bound because that run also fetched `chrome-headless-shell`, which is
> [no longer provisioned](../../DECISIONS.md#processes-browsers-and-session-modes). The two runs above
> are of what BrowserAI actually downloads, so the figure is now a measurement of
> the thing and not of a superset of it.

### Firefox, measured the same way -- 2026-08-19

**Firefox provisioning is 136,410,539 B down = 136.4 MB, and 379,962,517 B =
362.36 MiB on disk across 70 files.** Re-measured 2026-12-21 at Firefox rev
**1588** / 162.0, ffmpeg **1013**, winldd **1007**, under `playwright-core`
1.67.0-alpha-2026-12-17 and `@playwright/mcp` 0.0.88, by two clean runs of
`node.exe cli.js install-browser firefox --no-shell --no-progress` into an empty
`PLAYWRIGHT_BROWSERS_PATH` -- **byte-identical across both runs** -- with the wire
figure taken from the exact `content-length` of each archive, which is how
[Chromium's 331.1 MB](#first-run-provisioning) was taken:

| Archive / directory | Down (`content-length`) | On disk | Files |
|---|---:|---:|---:|
| `firefox-win64.zip` -> `firefox-1588` | 134,618,278 B | 375,678,584 B (358.28 MiB) | 64 |
| `ffmpeg-win64.zip` -> `ffmpeg-1013` | 1,663,577 B | 4,025,246 B (3.84 MiB) | 3 |
| `winldd-win64.zip` -> `winldd-1007` | 128,684 B | 258,560 B (0.25 MiB) | 2 |
| `.links` | - | 127 B | 1 |
| **total** | **136,410,539 B = 136.4 MB** | **379,962,517 B = 362.36 MiB** | **70** |

`Corrected 2026-12-21 @ firefox 1588 / 162.0, playwright-core
1.67.0-alpha-2026-12-17, @playwright/mcp 0.0.88 (previously "**Firefox
provisioning is 134,029,725 B down = 134.0 MB, and 374,579,351 B = 357.23 MiB on
disk across 72 files**", measured 2026-11-17 at firefox rev **1573** / 159.0, with
`firefox-1573` at 132,237,464 B down and 370,295,464 B on disk across 64 files,
`ffmpeg-1013` across 4 files, `winldd-1007` across 3 and `.links` at 81 B)`. **A
new Firefox, and two files fewer that are not Firefox's**: Firefox 159.0 -> 162.0,
`+2,380,814` B on the wire and `+5,383,120` B on disk at the same 64 files,
`xul.dll` alone 2,507,264 B larger; `ffmpeg` and `winldd` are unchanged to the
byte, which is the control, and each lacks the empty `DEPENDENCIES_VALIDATED` that
`playwright-core` 1.67 no longer writes. `.links` is 46 B longer for the payload
copy's longer path.

⚠️ `Corrected 2026-11-17 @ firefox 1573 / 159.0 · playwright-core
1.66.0-alpha-2026-11-09 · @playwright/mcp 0.0.85 (previously "**Firefox
provisioning is 130,935,881 B down = 130.9 MB, and 365,581,437 B = 348.65 MiB on
disk across 71 files**", measured 2026-10-03 at firefox rev **1553** / 156.0, with
`firefox-1553` at 129,395,456 B down and 361,805,454 B on disk across 63 files, and
`ffmpeg-1011` at 1,411,741 B down and 3,517,342 B on disk)`. **A new Firefox and a
new ffmpeg**: Firefox 156.0 -> 159.0, `+2,842,008` B on the wire and `+8,490,010` B
on disk, and one file more, `firefox\notification-helper.exe`; ffmpeg 1011 -> 1013,
`+251,836` B on the wire and `+507,904` B on disk at the same four files. `winldd`
and `.links` are unchanged to the byte, which is the control.

⚠️ `Corrected 2026-10-03 @ firefox 1553 / 156.0 · playwright-core
1.64.0-alpha-1790635538000 · @playwright/mcp 0.0.83 (previously "**Firefox
provisioning is 130,934,199 B down = 130.9 MB, and 365,579,913 B = 348.64 MiB on
disk across 71 files**", measured 2026-09-21 at firefox rev **1549**, with
`firefox-1549` at 129,393,774 B down and 361,803,942 B on disk across 63 files,
and `.links` at 69 B)`. **A rebuild of the same Firefox 156.0**: `+1,682` B on
the wire and `+1,512` B on disk, all of it inside the Firefox tree, with the file
count unchanged at 63 and the two shared components unchanged to the byte. The
rounded MB is unchanged; the root's MiB ticks 348.64 → 348.65, of which 12 B is
`.links` recording a longer payload path. **Chromium moved 1246 → 1247 on the
same roll and DID move this time**, because its `browserVersion` did.

⚠️ `Corrected 2026-09-21 @ firefox 1549 / 156.0 · playwright-core
1.64.0-alpha-1789764292000 · @playwright/mcp 0.0.82 (previously "**Firefox
provisioning is 129,502,648 B down = 129.5 MB, and 362,121,791 B = 345.35 MiB on
disk across 69 files**", measured 2026-09-17 at firefox rev **1548** / 155.0,
with `firefox-1548` at 127,962,223 B down and 358,345,820 B (341.75 MiB) on disk
across 61 files)`. **This is the first Firefox roll in this table that is a new
BROWSER and not a rebuild** -- `browserVersion` 155.0 → **156.0** -- and it
reads like one: `+1,431,551` B on the wire and `+3,458,122` B on disk, against
`+327` and `+902` for the 1544 → 1548 roll, with the file count moving 61 → 63
for the first time since 1539. The two shared components are unchanged to the
byte and the file. **Chromium moved 1245 → 1246 and produced no difference at
all, for the third roll running**, which is again the control for this pair:
both families were re-measured through the same rig in the same session, and one
of them came back identical.

⚠️ `Corrected 2026-09-17 @ firefox 1548 · playwright-core
1.64.0-alpha-2026-09-17 (previously "**Firefox provisioning is 129,502,321 B
down = 129.5 MB, and 362,120,889 B = 345.35 MiB on disk across 69 files**",
measured 2026-09-16 at firefox rev **1544**, with `firefox-1544` at
127,961,896 B down and 358,344,918 B (341.74 MiB) on disk)`. **Firefox is the
only family that moved on this roll, and it moved by almost nothing**: `+327` B
on the wire and `+902` B on disk, all of it inside the Firefox tree, with the
file count identical at 61 and the two shared components unchanged to the byte.
The rounded MB and MiB totals are unchanged; the component MiB ticks 341.74 →
341.75. **Chromium moved 1244 → 1245 and produced no difference at all**, which
is the control for this pair: both families were re-measured through the same
rig in the same session, and one of them came back identical.

⚠️ `Corrected 2026-09-16 @ firefox 1544 / 155.0 · playwright-core
1.64.0-alpha-2026-09-14 · @playwright/mcp 0.0.81 (previously "**Firefox
provisioning is 127,247,129 B down = 127.2 MB, and 356,674,059 B = 340.15 MiB on
disk across 71 files** ... at Firefox rev **1539** / 153.0", with
`firefox-win64.zip` at 125,706,704 B and `firefox-1539` at 352,898,062 B across
63 files, and `.links` at 95 B)`. **Firefox's archive is the only component that
moved**: 125,706,704 → 127,961,896 B, `+2,255,192`; the two shared components
are byte-identical at the same revisions, and `.links` moved because it records
this repository's own path and not because anything upstream did.

> **Two files fewer in both families** -- Chromium 318 → 316, Firefox 71 → 69.
> For Firefox the per-component counts exist on both sides and both losses are
> inside the browser tree, 63 → 61, with the two shared components and `.links`
> unchanged at 4, 3 and 1. Chromium's old figure was never broken out per
> component, so where its two went is not established. Nobody has established
> *which* files left in either: the counts are recorded, the cause is not.

⚠️ **Corrected 2026-08-19 (previously "Firefox 153.0 (rev 1539) is 125,706,704 B
down and 352,898,062 B -- 336.55 MiB -- on disk ... BrowserAI creates no Firefox
sessions").** Both halves needed work. The **numbers were the Firefox archive and
the Firefox directory alone**, while Chromium's were stated for the whole
provisioning run -- so the two were not comparable, and the smaller pair was the
one about to be quoted at a caller. `install-browser firefox` fetches the same
three archives `install-browser chromium` does; `ffmpeg` and `winldd` are shared
by both families and land in the same root. And the second half stopped being
true on 2026-08-19, when `browserai_init` began accepting `browser: "firefox"`.

**Beside an existing Chromium, Firefox downloads the archive and nothing else --
127,961,896 B = 128.0 MB, not 129.5.** ⚠️ **Half of that is re-measured and half
is not, and the halves are named and not blended.** The archive's own size
**is** re-measured, by `HEAD` on 2026-09-16: 127,961,896 B. That it is *the only
thing fetched* beside an existing Chromium was measured once, on 2026-08-19, by
a third run -- `ffmpeg-1011` and `winldd-1007` copied into an empty root **with
their `INSTALLATION_COMPLETE` markers**, then `install-browser firefox`, which
printed exactly one `Downloading` line -- and **that third run was NOT repeated
on 2026-09-16**. `Corrected 2026-09-16 (previously "Firefox downloads
125,706,704 B and nothing else -- 125.7 MB, not 127.2 ... and left the root at the
same 356,674,059 B")` -- the byte count moved with the archive; the *and nothing
else* is carried forward unrepeated and says so here. So the family still has
**two honest figures answering different questions** -- 129.5 MB is what a machine
with no browsers at all pays for Firefox, 128.0 MB what a machine that already
has Chromium pays. `BrowserProvisioner.FirstRunDownloadSizes` quotes
**129.5 MB**: it is the upper bound, it is the same predicate as
[Chromium's 207.3 MB](#first-run-provisioning) -- one family into an empty root --
and the 1.5 MB between them cannot change a caller's decision about waiting.
CI quotes the incremental one, because there the Chromium step runs first.
*Re-read 2026-10-03 @ firefox 1553, by addition: the archive alone is
129,395,456 B = 129.4 MB by `HEAD`, the figure `BrowserProvisioner.FirstRunDownloadSizes`
quotes for the family is **130.9 MB**, and Chromium's is **208.8 MB**. The
129.5, 128.0 and 207.3 MB in this paragraph are the 2026-09-16 readings, and the
third run that established "nothing else" is still unrepeated. There has been no
CI since 2026-08-20.* *Re-read 2026-11-17 @ firefox 1573, by addition: the archive
alone is 132,237,464 B = 132.2 MB by `HEAD`, the family figure is **134.0 MB** and
Chromium's is **217.6 MB**.*
*Re-read 2026-12-21 @ firefox 1588, by addition: the archive alone is
134,618,278 B = 134.6 MB by `HEAD`, the family figure is **136.4 MB** and
Chromium's is **331.1 MB**.*

**`.links` is path-dependent and is not a constant.** It holds the absolute path
of the `playwright-core` package that requested the install -- **69 B in both
families on 2026-09-16**, from this repository's assembled payload, against the
95 B the 2026-08-19 Firefox run recorded from a longer one. Compare the three
component subtrees, not the root total, when comparing across machines.
*Read 2026-12-21, by addition: 127 B in both families, from a payload copy at a
longer path than the 81 B of 2026-11-17.*

**Against Chromium: 41.2% of the download and 52.9% of the disk.** Slow-link
arithmetic, stated as arithmetic: **1 m 49 s at 10 Mbps, 18 m 11 s at 1 Mbps**.
Peak disk while archive and tree coexist would be ~492 MiB, which is *arithmetic
and not a measurement* for exactly the reason [the Chromium
figure](#first-run-provisioning) is -- nobody has sampled free space across a run.
*Corrected 2026-12-21, re-derived from the pair measured that day at chromium 1259
and firefox 1588 (previously "62.7% of the download and 79.1% of the disk ...
**1 m 45 s at 10 Mbps, 17 m 27 s at 1 Mbps** ... ~474 MiB"). Those four were
derived from the 2026-10-03 pair and were not re-derived on 2026-11-17, when both
inputs moved, so they had been stale for 34 days.*
*Corrected 2026-10-03, re-derived from the pair measured that day at chromium 1247
and firefox 1553 (previously "62.5% of the download and 79.0% of the disk ...
**1 m 44 s at 10 Mbps, 17 m 16 s at 1 Mbps** ... ~469 MiB"). Those four were
derived from the 2026-09-16 pair and were not re-derived on 2026-09-21, when both
inputs moved, so they had been stale for twelve days.*
*Corrected 2026-09-17 (previously "`SessionManager.RequiredFreeBytes` stays at
640 MiB for both families: it is sized on the larger, both of Firefox's halves
are smaller, and a per-family bound would refuse nothing this one permits.")* --
there is no such constant now; free space is out of scope by the maintainer's
decision of 2026-09-17, and the figure above is a budget for a reader and not
a bound anything enforces. *`Corrected 2026-09-16 (previously "62.4%
of the download ... **1 m 42 s at 10 Mbps, 16 m 58 s at 1 Mbps** ... would be
~461 MiB")`, all four re-derived from the new measured pair.*

**End to end it took 8.76 s and 8.02 s** on this machine's link, exit 0 both
times, against Chromium's 20.83 s and 21.52 s in the same session. `[FLOATS]` `[MACHINE]`

> `Corrected 2026-12-21 @ firefox 1588 (previously "**End to end it took
> 10.30 s and 9.55 s** on this machine's link ... against Chromium's 20.59 s and
> 16.98 s", measured 2026-11-17 at rev 1573)`. The download grew by 2,380,814 B
> and the pair came back faster, with the installer at below-normal priority, so
> this is the link and the machine and not the revision.

> ⚠️ `Corrected 2026-11-17 @ firefox 1573 (previously "**End to end it took
> 7.94 s and 7.46 s** on this machine's link ... against Chromium's 13.25 s and
> 17.05 s", measured 2026-10-03 at rev 1553)`. The download grew by 3,093,844 B
> with ffmpeg's, and both families were slower on the day by more than that
> explains, so this is the link and the machine and not the revision.

> ⚠️ `Corrected 2026-10-03 @ firefox 1553 (previously "**End to end it took
> 7.25 s and 6.80 s** on the same ~300 Mbps link ... against Chromium's 11.28 s
> and 11.31 s", measured 2026-09-21 at rev 1549)`. The download grew by 1,682
> bytes and the pair moved by more than half a second, which is the link and the
> machine and not the revision.

> ⚠️ `Corrected 2026-09-21 @ firefox 1549 (previously "**End to end it took
> 6.91 s and 6.95 s** ... against Chromium's 11.29 s and 12.51 s", measured
> 2026-09-17 at rev 1548)`. **The download really did grow this time** -- 1.4 MB
> more on the wire -- and the elapsed pair still straddles the old one, which is
> the `[MACHINE]` tag earning its place: at these sizes the link's variance is
> larger than a megabyte of payload.

> ⚠️ `Corrected 2026-09-17 @ firefox 1548 (previously "**End to end it took
> 6.87 s and 6.75 s** ... against Chromium's 10.81 s and 10.60 s", measured
> 2026-09-16 at rev 1544)`. Both families are slower in this session and both
> downloads are within a kilobyte of what they were, so the four seconds' spread
> across the two sessions is the link and the machine, not the revisions --
> which is what `[MACHINE]` is here to say.

> ⚠️ `Corrected 2026-09-16 @ firefox 1544 (previously "**End to end it took
> 7.30 s and 6.60 s** ... Firefox's download and extraction together **1.1 s →
> 5.9 s** and **0.3 s → 5.2 s**, `ffmpeg` a further 0.4-0.5 s, `winldd`
> 0.4 s")`. The per-phase boundaries are dropped for
> [the same instrument reason as Chromium's](#first-run-provisioning): Node
> buffers a piped stdout, so the installer's per-line timestamps all land at
> exit.

**Re-establish** by running that command against a fresh directory and summing
the files, and `HEAD`ing the three URLs under
`https://cdn.playwright.dev/dbazure/download/playwright/builds/{firefox/1544,ffmpeg/1011,winldd/1007}/`.
**Chromium is the exception and does not resolve under that prefix** -- it is
`https://cdn.playwright.dev/builds/cft/<browserVersion>/win64/chrome-win64.zip`,
keyed on the browser version and not the revision. The revisions and the
browser version come from the payload's own `browsers.json`; never type one.
[`docs/probes/2026-09-16-provisioning`](../../docs/probes/2026-09-16-provisioning/README.md)
is the rig for both halves.

### One `install-browser ffmpeg` rebuilds both shared components -- 2026-08-19

**`install-browser ffmpeg` downloads `ffmpeg` and `winldd` together, and
re-downloads whichever of the two is missing.** Measured 2026-08-19 at
`@playwright/mcp` 0.0.79 / `playwright-core` 1.63.0-alpha-2026-08-05, against
this repository's assembled payload:

| Run | Root before | What it printed | Root after |
|---|---|---|---|
| 1 | empty | `Downloading FFmpeg ... 1011`, then `Downloading Winldd ... 1007` | `ffmpeg-1011` and `winldd-1007`, each with its own `INSTALLATION_COMPLETE` |
| 2 | `winldd-1007` deleted, `ffmpeg-1011` complete | `Downloading Winldd ... 1007` only | both complete again, `ffmpeg-1011` untouched |

**This is why `browserai_reinstall_browser`'s `shared` target passes one name and
still checks two markers.** Asking for both by name would re-download whatever
was already there; trusting the one command's exit code would trust upstream's
grouping, which is the thing that can move. `ProvisionedBrowsers.SharedInstallTarget`
carries the citation, and `BrowserProvisioner.RebuildShared` verifies each
component's own marker after the run. `[FLOATS]`

**Re-establish** with `node.exe cli.js install-browser ffmpeg --no-shell
--no-progress` into an empty `PLAYWRIGHT_BROWSERS_PATH`, then delete
`winldd-<rev>` and run it again. **What would falsify it is upstream regrouping
the two, and it fails in the safe direction here** -- the per-component marker
check turns a `winldd` that stopped arriving into a reported failure instead of
into a tree marked complete.

### Two installers cannot extract into one root -- upstream's `__dirlock` -- 2026-08-19

**Every `registry.install()` on a machine takes a `proper-lockfile` directory
lock at `<PLAYWRIGHT_BROWSERS_PATH>\__dirlock`, before it touches any executable
and for the whole install.** Read out of this repository's assembled payload at
`@playwright/mcp` 0.0.79 / `playwright-core` 1.63.0-alpha-2026-08-05:
`install-browser <x>` is `install <x>`, which is `installBrowsers` →
`registry.install(executables)`, whose body is `mkdir(registryDirectory)` →
`lock(registryDirectory, { lockfilePath: <root>\__dirlock, retries: { retries:
20, factor: 1.27579 } })` → the per-executable loop → `releaseLock()`. The lock
covers `registryDirectory`, which **is** `PLAYWRIGHT_BROWSERS_PATH`.

**This matters here because BrowserAI's own provisioning mutex is keyed on the
family** (`BrowserProvisioner.MutexNameFor` hashes `root|browser`), so a chromium
install and a firefox install run concurrently by design -- and **both** lay down
`ffmpeg` and `winldd` in the one root. Nothing on this side serialises that pair.
Upstream does.

Measured five ways, all on 2026-08-19 against the assembled payload:

| | What was done | What happened |
|---|---|---|
| **A** | `__dirlock` created and its mtime kept fresh by a probe; `install-browser ffmpeg` started against that root | **Nothing at all for 30 s** -- no directory, no download, not one line of output -- and the process stayed alive. It completed **8 s after** the probe removed the lock. The wait is therefore *before* any work, not during it |
| **B** | `install-browser chromium` and `install-browser firefox` started **8 ms apart** into one empty root | Clean serialisation. `__dirlock` held continuously from t+3.1 s; chromium exited 0 at t+10.2 s having downloaded chromium, `ffmpeg` **and** `winldd`; firefox then took the lock, downloaded **only** `firefox-win64.zip` because the two shared markers were already there, and exited 0 at t+17.8 s. Final root: `chromium-1237`, `firefox-1539`, `ffmpeg-1011`, `winldd-1007`, **all four with `INSTALLATION_COMPLETE`**, no `__dirlock` left behind |
| **C** | the same lock held fresh **for as long as the installer would wait** | Gave up at **470 s -- 7 min 50 s** -- exited **1**, and wrote **nothing at all** into the root. The message is upstream's own boxed `An active lockfile is found at: <path>` with `wait a few minutes if other Playwright is installing browsers in parallel` and the `rm -R <path>` escape |
| **D** | three `install-browser ffmpeg` started together into one empty root, **three rounds** -- a race into the shared component directories themselves | 3/3 exit 0 every round, both trees complete and byte-identical every round (`ffmpeg-1011` 3,517,342 B, `winldd-1007` 258,560 B), no `ELOCKED`, no residue |
| **E** | `__dirlock` created and then **never refreshed**, which is the state a killed installer leaves -- BrowserAI closes the installer's job on a cap or on `Dispose` | Reclaimed as stale and the install completed **in 13 s total**, against ~10 s for the same install with no lock present. An abandoned lock costs the next installer the staleness window and nothing else |

⚠️ *Added 2026-10-10 by addition, from the night of 2026-10-08:* **a sixth way,
F -- `__dirlock` deleted by another process while the installer holds it -- ends the
install with exit 1, 3 of 3.** Measured 2026-10-09 between 01:00:19Z and 01:00:58Z
under the suite lock, with BrowserAI's own payload of that day, `@playwright/mcp`
0.0.83 with `playwright-core` 1.64.0-alpha-1790635538000, under Node v24.21.0, run
as `cli.js install-browser chromium --no-shell --no-progress` with
`PLAYWRIGHT_BROWSERS_PATH`, `TEMP` and `TMP` pointing at a fresh root of the round's
own. Each planted round deleted the lock about 2.1 s after it appeared, and the
installer exited **1** about 5 s after the lock appeared, at its first refresh,
through `onCompromised` at `coreBundle.js:34787`, `setLockAsCompromised` at `:11220`
and the refresh's stat callback at `:11178`, with the message line
*"Error: ENOENT: no such file or directory, stat '<root>\__dirlock' Path:
<root>\__dirlock"*. The control round, nothing deleted, installed chromium v1247,
ffmpeg v1011 and winldd v1007 and exited 0 in about 14.7 s. Every frame and the Node
version match the failure of 2026-10-08 in a gate's first-run arm, whose record had
kept only the frames: the stack's two long paths per frame pushed the error line out
of the 800 characters `BrowserProvisioner[64]` then kept, and the record keeps that
line whole since 2026-10-10 (`BrowserProvisioner.Said`). **So the installer behaves
as its source says, and what deleted the lock that afternoon is not identified**: no
product code of that day's builds deletes `__dirlock`, and the one mechanism found
that leaves its end state, the suite's scratch reclaim, had no host running at the
moment. The reclaim checks a folder's owner since 2026-10-10. The rounds, the
driver and both log checks:
[`docs/evidence/2026-10-08-pw-lock`](../../docs/evidence/2026-10-08-pw-lock/README.md).

**So the corruption is upstream's to prevent and upstream prevents it.**
*Corrected 2026-08-19: `ReinstallSharedAsync`'s remarks previously called two
family installs racing into one shared component directory "reachable in the
shipped product". The concurrency is reachable; the race is not.*

**What is real is a wait, and it belongs to the waiter -- measurement C.** 20
attempts at a 1.27579 factor comes out at **470 s**, after which upstream fails
the install outright instead of queueing further. **A first-run chromium
download can outlast that**: 207.3 MB in 470 s is 3.5 Mbps (*corrected
2026-09-17, previously "203.8 MB in 470 s is 3.5 Mbps"*; both sizes give
3.5 Mbps to two figures, so the rate is unchanged and the size it is derived
from is not), and
`ProvisioningTimers.AbsoluteCap` is deliberately sized for links down to
0.60 Mbps -- so on any link slower than ~3.5 Mbps, a firefox install started
beside a chromium install fails with `ELOCKED` instead of waiting for it.

*Added 2026-12-25 @ playwright-core 1.67.0-alpha-2026-12-17 / node v26.15.1, by addition:* measurements A, B, C
and E were taken again and hold, C at 478.6 s on a busy machine. The Chromium archive
is 329,271,858 bytes at `chromium-1259`, so 470 s of waiting is outlasted by a first
Chromium download on any link slower than 5.6 Mbps, where the text above says 3.5.

**It fails loudly, writes nothing, and the next attempt succeeds.** BrowserAI's
own caps do not fire and do not need adjusting: the wait happens before the
browser's directory appears, so `ProvisioningTimers.ExtractionCap` has not
started and only the 45-minute `AbsoluteCap` covers it -- and 470 s is inside it.
What the caller sees is upstream's box, which names the path and says to wait a
few minutes. `[FLOATS]`

**Re-establish** measurement A: `mkdir <root>\__dirlock`, keep touching it faster
than `proper-lockfile`'s 10 s staleness window, run `install-browser ffmpeg
--no-shell --no-progress` against that root, and check the root stays empty.
**The refresh is the control** -- without it the lock goes stale in ten seconds and
the installer proceeds, which measurement E is. What would falsify all of this is
upstream dropping the lockfile, moving it inside the per-executable loop, or
scoping it to something narrower than the root;
`PayloadTests.UpstreamStillSerialisesEveryInstallOnOneLockOverTheWholeBrowsersRoot`
reads the four anchors out of the assembled bundle and asserts their order, so a
removal is a red build, not a rediscovery.

**⚠️ Chrome for Testing has exactly one mirror, so the retry rotation does not
help it.** Read 2026-08-16 out of `playwright-core/lib/coreBundle.js`: `cftUrl`
returns `{ path: "builds/cft/${browserVersion}/win64/chrome-win64.zip", mirrors:
["https://cdn.playwright.dev"] }` -- one host, and **no**
`/dbazure/download/playwright` prefix, which every other component does carry.
`ffmpeg`, `winldd` and `firefox` resolve to the two-host list
(`cdn.playwright.dev` and `playwright.download.prss.microsoft.com`) under that
prefix. Since retries index `downloadURLs[(attempt - 1) % downloadURLs.length]`,
**Chromium's five attempts all hit the same host**, and the mirror rotation that
justifies stripping `PLAYWRIGHT_DOWNLOAD_HOST` protects only the three small
components. Observed directly: with this machine's resolver failing on
`cdn.playwright.dev`, all five Chromium attempts failed against that one name.
Re-establish by grepping `cftUrl` in the resolved bundle. `[FLOATS]`

**This machine's DNS resolver fails intermittently on both Playwright CDN
names.** `cdn.playwright.dev` and `playwright.download.prss.microsoft.com`
resolve reliably through `1.1.1.1` and `8.8.8.8` and intermittently through the
configured server (its address is masked since 2026-12-28, at the maintainer's
245 b) -- and a **tight retry loop makes it worse**,
because the failures are negatively cached: twenty queries with no delay left
both names unresolvable for the following minute, six queries three seconds apart
resolved on the first attempt. It presents as `EAI_AGAIN` then `ENOTFOUND` in the
installer's output and looks exactly like an outage. `[MACHINE]`

> **What this supersedes, kept so the old numbers are recognisable and not
> mysterious.** The download was previously stated four ways across the
> repository -- 202.3 MB, 323.5 MB, ~300 MB, and ~0.9 GB peak disk -- and this
> file called the size `[UNVERIFIED]` on the grounds that only a run could settle
> it and no arithmetic may. A run settled it. 202.3 MB was **one term** of the
> 2026-08-14 sum, whose total was *"chromium 202.3 MB + shell 119.7 MB + ffmpeg +
> winldd = 323.5 MB down, ~700 MiB on disk"*, and the superseded slow-link
> figures -- 4 m 19 s at 10 Mbps, 43 m at 1 Mbps -- belonged to that larger total.
> The [2026-08-15 decision](../../DECISIONS.md#processes-browsers-and-session-modes) to run full Chromium
> in every mode stopped provisioning the shell, which is what moved the number:
> the old measurement was never wrong, it stopped applying.

**`PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD=1` does not stop the explicit installer.**
Measured 2026-08-16 @ `playwright-core` 1.63.0-alpha-2026-08-05: with the
variable set and `PLAYWRIGHT_BROWSERS_PATH` pointed at an **empty** directory,
`cli.js install-browser ffmpeg --no-progress` downloaded and extracted anyway.
The flag is read in exactly two places in `lib/coreBundle.js` --
`installBrowsersForNpmInstall`, the npm postinstall path, and
`ensureConfiguredBrowserInstalled`, the server's start-up auto-install -- and
`registry.install()`, which the `install-browser` command calls, does not
consult it. **Both halves matter to us:** the variable is
[mandated in the child's environment](../../DECISIONS.md#the-five-rules-that-make-floating-safe)
to stop the child provisioning behind our back, and it does still close that
door; but a build or a provisioning subsystem that relied on it as a global
kill-switch would be relying on something that was never true. Re-establish by
running the command above against a fresh directory. `[FLOATS]`

**Installing `ffmpeg` on Windows pulls `winldd` with it**, unasked -- the same
run produced both `ffmpeg-1011` and `winldd-1007`, which is why a browsers root
seeded by hand needs all three directories and not just Chromium's.
`[FLOATS]`

**In-session recovery is proven.** The same child navigates successfully once the
install lands, with no restart. `[FLOATS]`

**The revision is pinned for free and is never looked up online.**
`playwright-core/browsers.json` carries the revision and `browserVersion`; the URL
is built by substituting that version into a template that **307s** to Google's
bucket. That file is inside the artifact and **no "latest" lookup exists anywhere
in the registry code**, so a release knows forever which browser it wants. Old
builds still resolve back to **Chrome 115 (Jul 2023)** -- about three years of
evidence -- but **Google documents no retention policy**, so it is evidence and
not a guarantee. `[FLOATS]`

**Egress hosts:** `cdn.playwright.dev`, `storage.googleapis.com`,
`playwright.download.prss.microsoft.com`. `HTTPS_PROXY` / `HTTP_PROXY` /
`NO_PROXY` / `ALL_PROXY` and **`NODE_EXTRA_CA_CERTS`** are honoured on the
download path; **SOCKS is not supported** there. `[FLOATS]`

**`PLAYWRIGHT_BROWSERS_PATH` must be absolute.** A relative value resolves
against `INIT_CWD` -- inherited from any npm ancestor -- before `cwd`. `[FLOATS]`

**Layout under the browsers root, verified by execution:** `[FLOATS]`

```
<browsers-root>\
  chromium_headless_shell-1237\chrome-headless-shell-win64\chrome-headless-shell.exe
  chromium-1237\chrome-win64\chrome.exe
  ffmpeg-1011\ffmpeg-win64.exe
```

The asymmetry: the **outer** directory uses underscores, the **inner** one
dashes, so a path built consistently is wrong. **No sentinel file is needed to
launch** -- not `INSTALLATION_COMPLETE`, not `DEPENDENCIES_VALIDATED`; the only
launch-time check is file accessibility of the executable.

**`.links/` lives in the browsers root and nowhere else.** Read 2026-08-16 in
`playwright-core/lib/coreBundle.js` at `playwright-core`
1.63.0-alpha-2026-08-05: every reference is `path.join(registryDirectory,
'.links')` -- in `install()`, `uninstall()` and `listInstalledBrowsers()` -- so it
is **never** written into `node_modules`, and a payload build has nothing to
strip. Each file is named for the SHA-1 of an installing `playwright-core`
package directory and contains that directory's absolute path, one per line;
verified by running the installer from a fresh tree and reading the file it
produced. It therefore records the machine that **installed** the browser, which
under [first-run provisioning](#first-run-provisioning) is the user's machine
and not a build machine. **Do not delete it:** the stale-browser GC treats a
registry directory with no `.links` entry as prunable, which is what
`PLAYWRIGHT_SKIP_BROWSER_GC=1` exists to stop. Re-establish with
`grep -n '\.links' node_modules/playwright-core/lib/coreBundle.js`. `[FLOATS]`

**`DEPENDENCIES_VALIDATED` is written into the browsers root on first launch.**
Under `Program Files` that write silently fails and the validation re-runs every
launch. Prefer `%LOCALAPPDATA%` or a `%ProgramData%` path with write ACLs.
`[FLOATS]`

**Node SEA, `pkg` and `nexe` are dead ends.** `playwright-core` violates SEA's
"no filesystem module loading" constraint in **five verified ways**: `packageRoot`
computed from `__dirname`; a runtime `require` of `browsers.json` at a computed
path; two `childProcess.fork()` calls on sibling scripts; sibling bundle
requires; and `.wasm`/`vite` assets loaded by path. SEA would also save nothing --
its output *is* a copy of `node.exe` plus the blob. `vercel/pkg` was archived
**2024-01-13**. Bun and Deno both carry open issues on the Playwright
browser-launch path. `[FLOATS]`

### What grows on disk while an install runs, and when -- 2026-08-19

**The download does not touch the browsers root at all, and the extraction is the
only thing that does.** Measured 2026-08-19 against this repository's assembled
payload at `@playwright/mcp` 0.0.79 / `playwright-core` 1.63.0-alpha-2026-08-05,
by sampling both directories every 250 ms across a real
`install-browser <family> --no-shell --no-progress` into an empty root:

| Phase | Chromium (41 samples, 10,834 ms) | Firefox (27 samples, 6,918 ms) |
|---|---|---|
| Download directory created | t+581 ms | t+529 ms |
| Archive grows | 47,892 B → **202,283,919 B**, t+1,113 → t+6,164 ms | 13,859,716 B → **125,706,704 B**, t+1,061 → t+3,184 ms |
| Revision directory appears (extraction starts) | t+6,427 ms | t+3,450 ms |
| Revision directory grows | 15,971,824 B → 447,613,878 B | 12,748,084 B → 352,898,131 B |
| Archive unlinked | t+9,653 ms | t+5,570 ms |
| `ffmpeg` and `winldd` follow | root 451,131,220 → **451,389,780 B** | root 356,415,473 → **356,674,033 B** |

**Every single sample differed from the one before it**, in both phases and in
both families. That is what makes a *stall* detector on bytes-on-disk viable
where a total-time cap was not: the signal has a 250 ms granularity on a
~300 Mbps link, and the only thing that can hold it still is a link that has
stopped.

*Corrected 2026-12-25 @ playwright-core 1.67.0-alpha-2026-12-17 (previously "**Every single sample differed from the one
before it**, in both phases and in both families"):* measured again over three
installs into empty roots, the same bytes go to the same places and a sample can
stand still. Of the samples 250 ms apart, 43 of 43 in the download and 43 of 47 in
the extraction differed from the one before for Chromium, 20 of 20 and 71 of 114 for
Firefox, and 59 of 151 and 44 of 76 for a second Firefox install on a slow minute of
the link. The longest spells without a new byte were 11.6 s before the first byte
came, 2.5 s inside a download, 2.2 s between two components and 1.3 s inside an
extraction. A stall detector on these bytes still holds, because its cap is ten
minutes and not one sample.

**The two archive figures are exactly the `content-length` values
[recorded above](#first-run-provisioning)** -- 202,283,919 B and 125,706,704 B --
so the on-disk sample and the CDN figure are the same number reached two ways.
The root totals land on the recorded ones once `.links` is accounted for:
Chromium's 451,389,780 B is exact, and Firefox's 356,674,033 B is 26 B under the
recorded 356,674,059 B because **`.links` is path-dependent** and was 69 B in
this run against 95 B in the run that produced the recorded figure -- which is the
thing [the Firefox section](#firefox-measured-the-same-way----2026-08-19) already
warns about.

**Upstream downloads into `os.tmpdir()`, not into the browsers root.**
`downloadBrowserWithProgressBar` does
`mkdtemp(path.join(os.tmpdir(), "playwright-download-"))` and writes
`playwright-download-<name>-<platform>-<revision>.zip` into it, then
`removeFolders([uniqueTempDir])` in a `finally`. So on Windows the location is
whatever `TEMP` says, and **BrowserAI sets `TEMP` and `TMP` for the installer
child** to `<browsers root>\.downloads\<family>` --
`BrowserProvisioner.DownloadDirectoryName` plus the family, one subdirectory each
because the provisioning mutex is keyed on the family and two installs run at once
by design -- which is what makes one recursive weigh of the browsers root cover
both phases.
Proven, not assumed: the redirected chromium run above produced
451,389,780 B, byte-identical to the run with the default temp.

**Scanning `%TEMP%` instead would have been wrong, and it was measurably wrong on
this machine.** The default-temp run started with `tempdl = 128,684 B` and
`dirs = 2` before it had downloaded anything: a `playwright-download-PRU23e`
abandoned on 2026-08-16 was still there, holding a stale `winldd-win64.zip`.
Upstream's `finally` does not run when a killed installer is killed, and
BrowserAI closes the installer's job on a cap -- so its own residue would
accumulate there too.

**There is no other progress signal, and that is the second half of the
measurement.** `--no-progress` sets `PLAYWRIGHT_DOWNLOAD_NO_PROGRESS=1`, which
makes `downloadFile`'s `reportProgress` false, so the parent's
`getBasicDownloadProgress()` never prints a percentage line: the installer's
whole stdout for a chromium install is **six lines**, one `Downloading ...` and one
`... downloaded to ...` per archive. And `@playwright/mcp` emits no MCP progress
notifications at all ([kb](../mcp/sdk.md#lossless-passthrough-cancellation-notifications-and-error-frames)).

**Re-establish** by sampling `PLAYWRIGHT_BROWSERS_PATH` and the temp directory
recursively every 250 ms across `node.exe cli.js install-browser <family>
--no-shell --no-progress` into an empty root, once with `TEMP` redirected and
once without. **The control is the redirected/default pair** -- a single run
cannot tell "the redirect works" from "the download happened to land here". What
would falsify it is upstream downloading straight into the registry directory, or
`extractZip` starting to stream instead of writing whole files, either of which
would change *which* directory grows but not *that* one does. `[FLOATS]`
`[MACHINE]`

## What the first-run download costs the suite

**Measured 2026-08-17, eight full-suite runs, from TUnit's own per-test report.**
Nobody had asked: `FirstRunProvisioningTests` is the suite's longest test by a
factor of two and was assumed to dominate the wall clock. It does not, because
the suite runs four-wide.

| Run | Suite wall (test execution) | `FirstRunProvisioningTests` | Sum of all test durations |
|---|--:|--:|--:|
| Cold, before a cache existed | 36.50 · 35.84 · 35.91 s | 13.77 · 15.81 · 15.92 s | 132.6 · 130.1 · 129.5 s |
| Cold, and publishing the cache | 36.84 s | 17.13 s | 136.0 s |
| Seeded from the cache | 31.89 · 34.74 · 31.16 · 31.97 s | 3.49 · 3.88 · 3.36 · 3.22 s | 117.3 · 124.8 · 112.7 · 117.8 s |

**The download is worth 3.6-4.4 s of a ~36 s run -- 10 to 12% -- while the test
that performs it takes 12 to 14 s longer than its seeded form.** Means: 32.44 s
seeded, against 36.08 s for the pre-cache baseline and 36.84 s for a cold run
that also publishes. The gap between 13 s of test and 4 s of suite is the
parallelism: with the suite capped at four concurrent tests and ~130 s of total
test work, it is **work-bound and not critical-path-bound**, so removing 13 s
of work returns about a quarter of it to the clock. A test's own duration is
therefore not its cost to the suite, and this is the second time that distinction
has mattered here -- the first being a slice test that took 2.6 ms on a run that
really did launch a browser. `[MACHINE]`

**What publishing and seeding each cost is not separable from this data**, and is
recorded as unmeasured and not divided out: the single cold-with-publish run
(17.13 s) sits above a baseline whose own spread is 13.77-15.92 s, so the
451,389,838 B same-volume copy is inside that difference and cannot be read off
it. The seeded figure of 3.49-3.88 s is a whole first-run sequence -- published
binary start, `initialize`, `init`, two refusals, a `browserai_list`, the copy,
and one real navigation against a real Chromium -- not a copy time. `[MACHINE]`

**A cached run really does not reach the network, measured at the adapter and not
inferred from the code.** `Get-NetAdapterStatistics` sampled either side of
the first-run test alone, 2026-08-17:

| Mode | Bytes received across all adapters |
|---|--:|
| Seeded from the cache | **133,761** |
| `BROWSERAI_FIRST_RUN_CACHE=off`, forced cold | **425,355,150** |

A factor of **3,180**. `[MACHINE]`

> **The cold figure is ~2× the download because two adapters count the same
> bytes.** This machine carries `Ethernet` and `vEthernet (LAN-Bridge)` over it,
> and summing every adapter counts bridged traffic twice: 425,355,150 / 2 =
> 212.7 MB against a 203.8 MB payload, the remainder being TLS and TCP overhead.
> **Sum one physical adapter, not all of them**, when re-establishing this -- the
> ratio is the finding and the absolute number needs that correction.

**A cached tree is 432 MiB on disk and exactly one is kept**, pruned by the run
that publishes its replacement. Full census of what a first run produces, as
copied: **318 files, 451,389,838 B**. `[MACHINE]`

> ⚠️ **That is 58 B larger than [the figure above](#first-run-provisioning)
> (451,389,780 B), and the difference is not drift.** `.links/` holds one file
> whose *content* is the absolute path of the `playwright-core` package that
> installed the tree, so its length tracks where the installer ran from: 69 B
> from `payload\mcp\node_modules\playwright-core` at the repository root, 127 B
> from the same relative path under
> `src\BrowserAI\bin\Release\net10.0-windows\win-x64\publish\`, which is where
> the suite drives the published binary from. Both numbers are right for what
> they measured. **A census compared across two machines will differ for the same
> reason**, which matters before treating a mismatch as corruption --
> and is why the cache's own completeness check compares a tree against the stamp
> *it* was published with and not against a figure written down here.

**Re-establish** by running the suite twice within the hour and reading the
`first-run bytes` row of the coverage block, or `.work/suite-coverage.txt`, which
names the source, the age of the tree used, and the elapsed time. The mechanism
is [in TESTING.md](../../TESTING.md#the-first-run-download-runs-at-most-once-an-hour).

## Timings: spawn, resume, idle close, proxy overhead

`[MACHINE]` for every number, `[FLOATS]` for what they are numbers *about*.

> ⚠️ **Only the resume figure carries a date in the charter.** Spawn, navigation,
> idle close and proxy overhead are all recorded undated, so treat their dates as
> `[UNVERIFIED]` and re-stamp each at the next run. The numbers themselves are
> carried forward exactly as written -- none has been adjusted.

**A real browser reaches MCP-ready in 0.9-1.2 s (Chromium) and 3.1-4.0 s
(Firefox), against a 30-minute hang detector.** Measured 2026-08-17, **four runs
of each family**, through the product's own job object and launcher: the clock
starts when `CreateProcessW` returns for the launcher and stops when the driving
script has completed `initialize`, `tools/list` and a `browser_navigate` against
a real browser out of the provisioned tree, so it covers `node` start, `cli.js`
start, browser launch and one navigation.

| Browser | Time to MCP-ready | Processes in the job | Escapees | Survivors after an external kill |
|---|---|--:|--:|--:|
| Chromium 152.0.7977.8 (`chromium-1237`) | 932.7 · 977.3 · 996.0 · **1165.8 ms** | 10 · 11 · 10 · 11 | 0 | 0 |
| Firefox 153.0 (`firefox-1539`) | 3069.6 · 3206.0 · 3511.3 · **3997.9 ms** | 10 each run | 0 | 0 |

**Firefox is ~3.4× slower to first answer**, consistently, across every pair --
which is the transferable half, and it is the same direction as
[the cost ratios](#firefox-against-chromium-the-standing-cost-ratios) below. The
absolute numbers are this machine's.

**The headroom is the point, not the latency.** Playwright's own
`DEFAULT_PLAYWRIGHT_LAUNCH_TIMEOUT` is `3 * 60 * 1e3`. The slowest observed run
used **2.2%** of the 180 s the harness then waited. A launch timeout is
therefore not a knob worth tuning, and a launch that approaches it is not slow --
it is stuck, and should be read as a failure and not as a machine having a
bad day. `[MACHINE]` for the times and counts; `[FLOATS]` for the ratio and the
headroom, both of which move with a browser revision.

> ⚠️ **Corrected 2026-08-18 (previously "against a 180 s default patience ...
> the harness waits the same 180 s").** *The measured times above are unchanged
> and were not re-run; what changed is the harness they were measured against.*
> `BrowserContainmentTests.ReportPatience` is now `TestDefaults.BrowserHang`,
> **thirty minutes**, so the slowest observed run uses 0.22% of it and not
> 2.2%. The reason is the one this paragraph already gives, applied properly: a
> harness bound *equal* to Playwright's own launch timeout always wins the race
> against it, so upstream's diagnosis is replaced by *"the budget expired"* in
> the one case upstream had something to say -- observed at exactly 3m00s on a
> Firefox launch, 2026-08-17. And at unbounded suite parallelism 180 s was
> reachable by a launch that was merely starved: one run in four
> ([kb](../toolchain.md#running-419-tests-at-once-what-starves-and-by-how-much)).

**Re-establish by running the suite.** `BrowserContainmentTests` records
`readyMilliseconds` beside its containment counts **on every run, including the
ones that pass** -- which is deliberate: a bound can only be called too tight
against a distribution, and a distribution cannot be reconstructed from the runs
that failed.

> **Recorded here instead of left in the test output, and the earlier reasoning
> for leaving it out was wrong.** These numbers were measured before and kept out
> of the knowledge base on the grounds that an entry marked as floating creates a
> re-verification obligation. That is backwards: the obligation is the feature,
> and this is the cheapest kind of row there is -- the fact is asserted by a test
> that already runs on every build, so the row costs a line and nothing else.
> [Row 89](../re-verification.md) carries it. *(Written in words and not in
> the marker, which is the rule for prose about the convention: the counter reads
> the token and cannot tell a mention from a stamp.)*

**Child spawn costs ~300 ms.** That is the baseline a flat 5 s discovery probe
would be paid against ([the protocol split](../mcp/protocol.md#the-protocol-split)), and the
per-instance price of one node child per handle.
*Measured 2026-12-25 @ `@playwright/mcp` 0.0.88 by addition:* the figure had no dated run. From
the spawn to a connected client the best of sixty was 428 ms, the medians of the two quieter
batches about half a second, on a machine doing other work.

**A real navigation costs 0.43 s** -- `browser_navigate` to
`data:text/html,<h1>ok</h1>`, no network and no local server. `about:blank`
succeeds too trivially and its snapshot is empty, which is why the smoke
assertion uses a `data:` URL.

**Browser-idle close: the whole browser tree goes, the node child stays, and the
next call brings the browser back in ~0.41 s.** `[MACHINE]` `[FLOATS]`

> ⚠️ **Corrected 2026-08-16 @ `@playwright/mcp` 0.0.79 (previously "recovers
> 329 MB → 110 MB, and relaunch costs 186 ms", undated).** Both halves were in
> the right direction and neither number survived. Re-measured twice against a
> real child with `chromium-1237` / Chrome for Testing 152.0.7977.8, headless,
> on this machine:
>
> | | Run A | Run B |
> |---|---|---|
> | Browser processes after the first navigation | **8** | **7** |
> | Their total working set | **378.3 MB** | **369.4 MB** |
> | node's working set, throughout | 117.6 → 117.8 → 121.4 MB | 116.3 → 116.5 → 120.2 MB |
> | Browser processes after `browser_close` | **0** | **0** |
> | `browser_close` itself | 209 ms | 190 ms |
> | The next `browser_navigate` | **416 ms** | **409 ms** |
> | A `browser_snapshot` after it | 4.2 ms | 4.6 ms |
>
> So the shape of the old claim holds -- an idle session falls back to roughly the
> node child's own footprint -- while the totals are ~496 MB → ~118 MB and not
> 329 → 110, and the relaunch is **2.2× the recorded figure**. The old numbers
> carried no date and no version, which is why nobody could tell whether they had
> moved or had always been wrong.

**The relaunch is upstream's own behaviour, not something a caller or a proxy has
to arrange.** Playwright creates the browser lazily on first use, so the call
after a close simply works: no error, no `"browser is closed"` text on any path,
and a snapshot immediately afterwards returns the new page. This is the
measurement [the browser-idle timer](../../ARCHITECTURE.md#sessions)
rests on -- if the relaunch were not implicit, the timer would be a way of
breaking a session and not a way of reclaiming memory.

⚠️ **Since 2026-10-03 BrowserAI no longer rests on that relaunch.** *Added
2026-10-03 by addition; the measurement above stands as measured.* A field report
of 2026-10-01 met what a navigation hides: the call after an idle close ran on
`about:blank`, and a script written for the page the agent had left failed with
nothing saying why. Under the maintainer's P4 b the idle close now ends the whole
child, `node` included, and sends no `browser_close`; under his P2 a the next call
is refused until `browserai_resume`, which starts a new child whose browser reopens
the tabs through the browsers' own session restore
([below](#what-a-session-keeps-across-a-browser-close-and-what-brings-the-rest-back----measured-2026-10-03)).
`LiveSession` and `BrowserIdleTimer` carry it, and `SessionCloseTests` holds it.

⚠️ **And since later the same day the idle close asks the browser to close itself
first, for up to thirty seconds** -- *added 2026-10-03 by addition, Q367 a, the
maintainer's words verbatim: "Q367 a - but why just 1 sec.? Why not be very
gracefull here?"* The sentence above says it sends no `browser_close`; it sends
one now, waits for the answer, and then ends the whole child as before. **Why:**
a child ended through its stdin with no close first lost a store in 1 of 16
Chromium and 1 of 19 Firefox runs, and a `browser_close` first kept everything,
6 of 6 ([below](#how-old-a-write-must-be-before-a-hard-kill-keeps-it----measured-2026-10-03)).
**Why thirty seconds and not the shutdown's one:** that second is what Claude
Code leaves a server before it kills the tree, 0.53 to 1.15 s; at idle nobody is
waiting. A call that arrives meanwhile is refused at once with the sentence naming
`browserai_resume`, and a resume, a destroy or a shutdown that starts meanwhile
ends the wait at once. The slowest close the
[state-across-close batch](../../docs/evidence/2026-10-03-state-across-close/README.md)
timed answered in 1,163 ms on Firefox and 915 ms on Chromium, so the cap costs
nothing while a close is answered, and is about 26 times the slowest. It bounds
the one close that never answers, the one that meets
[an armed debugger pause](tools-and-artifacts.md#a-pause-met-first-by-a-close-wedges-the-session-and-nothing-in-browserais-surface-releases-it----measured-2026-10-03):
there it is how long a wedged browser and its child outlive the idle period,
thirty seconds after ten minutes, before the child is ended through its stdin,
which a paused child obeys. `LiveSession.IdleCloseBudget` is the cap;
`BrowserIdleTimerTests.AnIdleCloseAsksTheBrowserToCloseItselfAndEndsTheChildOnceItHasAnswered`,
`.AnIdleCloseThatIsNeverAnsweredEndsTheChildWhenItsCapRunsOut` and
`.AResumeThatMeetsAnIdleCloseStillWaitingEndsTheWaitAtOnce` hold it against a
child that answers, one that never does, and a resume in between. **Not re-measured:** what the close keeps when it answers was measured
through a raw child, and is not re-taken through the product here.

⚠️ **A minute since 2026-10-04, and a resume waits for the close** -- *added by
addition, D4.1 and Q378, the maintainer's words verbatim: "Make it a roomy 1 min. We
want everything nicely saved to disk even on a slow system." and "if we were to
resume within that close window we will need to handle atomicity and orderign
correctly."* Every clean close takes one cap, `SessionTimes.BrowserCloseCap`, where
`LiveSession.IdleCloseBudget` stood, twice
Chromium's 30 s cookie commit interval in [the durability entry](#committing-to-disk-sooner-and-session-restore-after-a-hard-kill----measured-2026-10-03):
the idle close, the shutdown of a server a client started, the session host's
shutdown before an update, and anything that meets a close in flight. A resume, a
release or a shutdown that meets one waits for the browser's answer up to the cap and
then ends the child; only a destroy ends the wait early. The third arm named above is
retired, and `CloseOrderingTests.AResumeThatMeetsAnIdleCloseStillWaitingWaitsForItAndThenReopens`
holds the opposite. **Measured through the product the same day**, against a real
Chromium whose close the suite's probe held back while a resume arrived: the resume
waited, and once the close went through, a cookie written just before it was read back
after the reopen, with both tabs restored
(`CloseOrderingTests.AgainstARealBrowserAResumeDuringASlowCloseWaitsAndTheWriteBeforeItSurvives`),
and the same through the session host for a kept session whose client came back
(`CloseOrderingTests.AgainstARealBrowserInTheHostAKeptSessionsSlowCloseIsWaitedForByTheNextClient`).
One run each per gate, so they say the close keeps the write when it is let finish,
and nothing about how often a cut-short close loses one.

⚠️ **`browser_close`'s own result text reads as though it closed a tab, and it
does not.** It answers *"No open tabs. Navigate to a URL to create one."* with
`await page.close()` as the code it ran -- yet every process under the browsers
root is gone afterwards, because closing the last page tears the persistent
context down and the browser with it. A reader who trusted the wording would
conclude the timer does nothing. Called again with no browser open it answers the
same text, is **not** an error, and costs 156-514 ms -- so a close that races
anything costs a round trip and not a failure.

⚠️ *Corrected 2026-10-03 by addition (previously "Called again with no browser
open it answers the same text, is not an error, and costs 156-514 ms").* **It
answers the same text and is not an error, and it LAUNCHES A BROWSER to close
it**: 8 or 9 Chromium processes and 8 Firefox processes were created and gone
again inside the call, 6 of 6 per family at `@playwright/mcp` 0.0.82 and 0.0.83,
taking 423 to 797 ms on Chromium and 1,244 to 2,130 ms on Firefox. See
[what a session keeps across a close](#what-a-session-keeps-across-a-browser-close-and-what-brings-the-rest-back----measured-2026-10-03).

**How to re-establish all of the above:** drive a real child directly --
`node <payload>/mcp/node_modules/@playwright/mcp/cli.js --config <cfg> --sandbox`
with `PLAYWRIGHT_BROWSERS_PATH` set -- through `initialize` → `browser_navigate`
→ `browser_close` → `browser_navigate`, counting processes whose
**`ExecutablePath` is under the browsers root** at each step and reading
`WorkingSet64`. Never match a process by image name: a foreign Firefox
and Chrome are on this machine. The *behaviour* half is asserted on every build
by `BrowserIdleTimerTests.AnIdleSessionLosesItsBrowserKeepsItsNodeChildAndTheNextCallStillWorks`;
only the numbers need the manual run.

✅ **RE-ESTABLISHED 2026-09-17 at chromium 1245 and firefox 1548**, clearing the
`[STALE]` this section carried for six hours. *Previously, and kept because it is
what the debt looked like:* "⚠️ **`[STALE]` since 2026-09-17.** The
`playwright-core` pull-forward to 1.64.0-alpha-2026-09-17 is a Playwright bump
**and** a chromium revision move, 1244 → 1245, which is both halves of this
measurement's trigger. Nothing below is adjusted; the cost is what a revision
most plausibly moves, and the **durability** half is the one
[reclaim is forever](../../ARCHITECTURE.md#sessions) rests on and the one to
re-take first, with
[`docs/probes/2026-09-16-resume`](../../docs/probes/2026-09-16-resume/README.md)
as the rig. [Re-verification row 38](../re-verification.md) carries the debt."

⚠️ **"Resume" is TWO paths since 2026-09-17, and this entry now says which
one each number is of.** Until `5d0d04f` the tool asked one question -- *do I
already own this directory* -- so there was only ever one path worth timing.
It asks a second now, and starts a replacement when the child behind the session
has gone ([the architecture](../../ARCHITECTURE.md#sessions)), which is a resume
that did not exist when the figure below was last taken.

- **Path A, a different process meets the directory.** The case the feature
  exists for, and the one the headline figure is of.
- **Path B, the same process repairs a session whose child died.** New on
  2026-09-17. Where this used to be a 7.68 ms no-op that left the session
  unusable, it is now a relaunch -- [see below](#the-resume-wedge-measured----2026-09-17).

✅ **RE-ESTABLISHED 2026-10-03 at chromium 1247 and firefox 1553 under
`@playwright/mcp` 0.0.83, through a `BrowserAI.Server.exe` published from
`5f1166c`, clearing the staleness mark the 0.0.83 roll left on
[row 38](../re-verification.md).** Twice per path per family as before, then four
more Path A runs on Firefox and two on Chromium once the first Firefox run had lost
a store: fourteen runs. *Corrected 2026-10-03 (previously "**Path A costs 494 and
456 ms on Chromium and 483 and 492 ms on Firefox, and loses only
`sessionStorage`. PATH B COSTS 406 and 401 ms on Chromium and 396 and 406 ms on
Firefox -- AND LOSES MORE THAN `sessionStorage`**").* **Path A costs 381 and 389
ms on Chromium and 523 and 425 ms on Firefox in the paired runs, and it now keeps
`sessionStorage` as well. Path B costs 392 and 373 ms on Chromium and 563 and 424
ms on Firefox, and it still loses persistent stores.**

| Store | Path A -- Chromium ×4 | Path A -- Firefox ×6 | Path B -- Chromium ×2 | Path B -- Firefox ×2 |
|---|---|---|---|---|
| Cookie (`max-age=3600`) | survived ×4 | survived ×6 | ⚠️ **GONE** ×2 | survived ×2 |
| `localStorage` | survived ×4 | survived ×5, ⚠️ **GONE** ×1 | survived ×2 | ⚠️ **GONE** ×2 |
| `sessionStorage` | ⭐ **survived ×4** | ⭐ **survived ×6** | gone ×2 | gone ×2 |
| IndexedDB, CacheStorage, one service worker | survived ×4 | survived ×6 | survived ×2 | survived ×2 |

⭐ **Path A kept `sessionStorage` 10 of 10, where every earlier sitting lost it,
and the likely cause is the product's.** Since 2026-10-03 every session launch
carries the browsers' own restore options
([below](#what-a-session-keeps-across-a-browser-close-and-what-brings-the-rest-back----measured-2026-10-03)),
and the resume now answers that the first browser call *"starts the browser, and
its own session restore reopens the tabs this profile last recorded"*, and the
hard-kill measurement of the same day saw a restored tab bring its
`sessionStorage` back in every run but one
([below](#committing-to-disk-sooner-and-session-restore-after-a-hard-kill----measured-2026-10-03)).
No arm here ran without the options, so the resume runs do not separate it from
the new browser revisions themselves. **Path B,
which relaunches after the child was killed, kept no `sessionStorage`, 4 of 4**,
so on that path nothing brought it back, which agrees with the hard-kill
measurement of the same day in that section.

⚠️ **ONE FIREFOX PATH A RUN IN SIX LOST `localStorage`, AND THE FIRST SERVER'S OWN
LOG SAYS THE BROWSER WAS NOT CLOSED.** Its stderr carries *"The browser on the
session at ... did not answer its close within 00:00:01 at shutdown; its child is
ended through its stdin and its job anyway"*: `LiveSession.ShutdownCloseBudget`,
one second, ran out before Firefox answered `browser_close`, and the child was
ended. The second paired run's log covers the same shutdown with no such line, and
that run lost nothing. The four extra Firefox runs kept their readings and not their
server logs, so whether their closes were answered in time is not recorded. The
budget's own remarks quote a Firefox `browser_close` at 444 to 1,163 ms, so a
close inside that range can miss it, and this run is one that did. The cookie
survived the run, as Firefox's cookie did on Path B.

⚠️ **The one-second budget is gone since 2026-10-04** -- *added by addition, D4.2, the
maintainer's words verbatim: "Same 1 min. under option d (lane c)"*. A shutdown's close
takes the one cap every close takes, `SessionTimes.BrowserCloseCap`, a minute. **Not
re-measured:** whether this Firefox path keeps its `localStorage` under the minute. Where
a client kills the server it started, its kill still lands first, so on that client's
own exit the browser is killed whatever the cap says; see the cap's remarks.

**Costs, 2026-10-03.** The paired runs first, the extra Path A runs after the
semicolon:

| | Chromium 1247 | Firefox 1553 | 2026-09-22 |
|---|---:|---:|---|
| **Path A** `browserai_resume` | **381** · **389**; 362 · 368 ms | **523** · **425**; 1,676 · 398 · 1,912 · 368 ms | 494 · 456 (C), 483 · 492 (F) |
| Path A, the next `browser_navigate` | 404 · 426; 373 · 390 ms | 1,721 · 1,270; 1,216 · 1,346 · 1,668 · 1,119 ms | 515 · 517 (C), 1,501 · 1,502 (F) |
| **Path B** `browserai_resume` | **392** · **373** ms | **563** · **424** ms | 406 · 401 (C), 396 · 406 (F) |
| Path B, the next `browser_navigate` | 641 · 578 ms | 2,319 · 2,050 ms | 526 · 573 (C), 2,455 · 2,333 (F) |

⚠️ **The two starred readings under the 2026-09-22 costs below do not hold at
this sitting**, and they stay as written because they were true of theirs.
Firefox did not resume within 3% of Chromium: 523 and 425 against 381 and 389 ms
on Path A, two of the extra Firefox resumes took 1,676 and 1,912 ms, and Path B
was 563 and 424 against 392 and 373. Path B was not cheaper than Path A on
Chromium, 392 and 373 against 381 and 389. What a 1.7 to 1.9 s resume spent its
time on is not established. Runs, logs and the rig as it ran:
[the batch](../../docs/evidence/2026-10-03-reverify-0.0.83/README.md).

*Run again in the night of 2026-12-25 @ BrowserAI 2.0.1-alpha.0.177 at `79f23a48` /
`@playwright/mcp` 0.0.88 / Chrome for Testing 160.0.8195.19 / Firefox 162.0, two runs a path
and family, by addition.* Path A kept every store, `sessionStorage` with them, 4 of 4. **What
Path B loses is what was too young**: the Chromium cookie 2 of 2, and `sessionStorage` 3 of
4. The fourth, a Chromium whose child was killed 22 s after the write, brought
`sessionStorage` back with its tab, which the launch switch
`--hide-crash-restore-bubble` allows since 2026-10-04; `localStorage` was kept 4 of 4 and
Firefox's cookie 2 of 2. **The costs were not re-established**: the machine ran at 94 to 99%
CPU from other work, and Path A took 771 and 2,401 ms on Chromium and 7,125 and 52,388 ms on
Firefox, whose resume starts the browser itself since 161.

**Path A costs 494 and 456 ms on Chromium and 483 and 492 ms on Firefox, and
loses only `sessionStorage`. PATH B COSTS 406 and 401 ms on Chromium and 396 and
406 ms on Firefox -- AND LOSES MORE THAN `sessionStorage`.** Re-measured
2026-09-22 at chromium **1246** / 154.0.8037.0 and firefox **1549** / **156.0**
under `playwright-core` 1.64.0-alpha-1789764292000 and `@playwright/mcp` 0.0.82,
against a real published `BrowserAI.Server.exe`, **twice per path per family --
eight runs, and the first Firefox reading Path B has ever had**. *Corrected
2026-09-22 (previously "**Path A costs 375 ms and 379 ms on Chromium and 389 ms
on Firefox, and loses only `sessionStorage`.** Re-measured 2026-09-17 at chromium
**1245** ... twice on Chromium and, **for the first time, once on Firefox** ...
**the load-bearing half held exactly, on both families**", whose durability table
described **Path A only** and was not labelled as doing so).*

**Path A's durability claim held exactly, again, on both families.** It is the
measurement the no-expiry-timer decision rests on -- the durable thing is the
profile, not the process.

⚠️ **PATH B'S DOES NOT, AND THAT IS THE FINDING OF THIS RE-MEASUREMENT.**
A relaunch after the child was **killed** loses persistent stores that a clean
handover keeps, and *which* ones it loses varies run to run. Every Path B run
lost at least one store beyond `sessionStorage`; no Path A run lost anything
else. Same probe, same `WRITE`, same `READ`, same origin, seconds apart.

| Store | Written before | Path A -- Chromium ×2 | Path A -- Firefox ×2 | Path B -- Chromium ×2 | Path B -- Firefox ×2 |
|---|---|---|---|---|---|
| Cookie (`max-age=3600`, **persistent**) | `cookie-value` | **survived** · **survived** | **survived** · **survived** | ⚠️ **GONE** · ⚠️ **GONE** | survived · survived |
| `localStorage` | `local-value` | **survived** · **survived** | **survived** · **survived** | survived · ⚠️ **GONE** | ⚠️ **GONE** · ⚠️ **GONE** |
| `sessionStorage` | `session-value` | **gone** -- the only loss | **gone** -- the only loss | gone | gone |
| IndexedDB | `idb-value` | **survived** · **survived** | **survived** · **survived** | **survived** · **survived** | **survived** · **survived** |
| CacheStorage | `cache-value` | **survived** · **survived** | **survived** · **survived** | **survived** · **survived** | **survived** · **survived** |
| Service worker registrations | 1 | **1** · **1** | **1** · **1** | **1** · **1** | **1** · **1** |

> ⚠️ **THE COOKIE IS NOT A SESSION COOKIE AND THAT WAS CHECKED BEFORE THIS
> WAS WRITTEN DOWN.** `document.cookie = 'reverify=cookie-value; path=/;
> max-age=3600'` -- an hour's persistent cookie, read back after a
> `browser_navigate` to the same origin. A session cookie would explain the loss
> away entirely, and it is not one. `localStorage` is persistent by definition.
> So both losses are losses of durable state.
>
> **IT REPRODUCED ACROSS TWO INDEPENDENT SITTINGS.** An earlier sitting the same
> evening was **discarded as invalid** -- its driver handed all eight runs one
> literal session path, `...\resume$tag`, because a heredoc ate a level of
> backslash escaping -- and is recorded here and not deleted because its
> durability column is identical to the valid one, store for store, in all four
> Path B runs. Eight Path B runs, two sittings, one result.
>
> **WHAT IT PROBABLY IS, LABELLED AS A READING AND NOT A MEASUREMENT.** Path
> A's server closes its stdin and exits, so the browser is shut down and flushes;
> Path B kills the node children by pid and the browser dies with them, losing
> whatever the cookie jar and the `localStorage` backing store had not yet
> written. That is consistent with every run -- the two stores that are flushed
> lazily are the two that go, and IndexedDB and CacheStorage, which commit on
> transaction, never do -- but **nothing here measured a flush**, and which store
> goes on which run was not predicted in advance.
>
> ⚠️ **AND THE PRODUCT SAYS OTHERWISE, IN A MODEL-FACING STRING, ON THIS
> EXACT PATH.** `SessionManager.ChildWasRelaunched` is what a Path B resume
> returns, and it reads: *"the browser server for this session had died and was
> relaunched. The session's directory, profile and log are unchanged, **so
> cookies and stored state are still there** -- but nothing that lived in the old
> process survived it..."*. The measurement says a cookie may not be. **No product
> change is taken here** -- the wording of a model-facing string is the
> maintainer's -- and it is [an open hazard row](../../HAZARDS.md#hazard-index)
> and not a sentence quietly edited.

#### A browser server that ends ITSELF loses the same stores as one that is killed -- measured 2026-09-22

⭐ **The obvious escape from the finding above was measured and it is closed.**
The table's own reading was that Path B kills the node children *"losing whatever
the cookie jar and the `localStorage` backing store had not yet written"*, which
invites the narrowing *then it is the kill, and a browser that dies of its own
accord flushes on the way out*. That was the one thing that would have let the
model-facing string keep its promise for real crashes. **It does not happen.**
`[FLOATS]`

Nine runs through
[`docs/probes/2026-09-16-resume/selfdeath-probe.js`](../../docs/probes/2026-09-16-resume/README.md),
at chromium **1246** and firefox **1549** under `playwright-core`
1.64.0-alpha-1789764292000 and `@playwright/mcp` 0.0.82, against a real published
`BrowserAI.Server.exe`. One arrangement, three ways for the child to go:

| How the browser server went | Chromium ×2 | Firefox ×2 |
|---|---|---|
| **`kill`** -- `Stop-Process` by pid, identity verified. The control, and it is Path B | cookie **GONE**, `localStorage` **GONE** | cookie survived, `localStorage` **GONE** |
| **`exit`** -- the child called `process.exit(0)` on itself | cookie **GONE**, `localStorage` **GONE** | cookie survived, `localStorage` **GONE** |
| **`abort`** -- the child called `process.abort()` on itself | cookie **GONE**, `localStorage` **GONE** | cookie survived, `localStorage` **GONE** |

**`IndexedDB`, `CacheStorage` and the service-worker registration survived in all
nine**, and `sessionStorage` went in all nine, which is what it does on every
path. Every run confirmed all six stores present before the death. The resume
returned `SessionManager.ChildWasRelaunched` in **290-344 ms** in all nine, and
the browser tree went to **0** processes in all nine.

⭐ **Not one arm is distinguishable from the control**, and the per-family pattern
is tighter than the killed-only table above it: **Chromium loses both the cookie
and `localStorage` on 5 of 5, Firefox loses `localStorage` and keeps the cookie
on 5 of 5.** So the loss is a property of *the browser not shutting down
cleanly*, not of *who ended it* -- which is why the corrected string says exactly
that and does not say "killed". **Q223 c**, and it is what settled Q223 b.

> **What the probe had to do to make a process end itself, recorded because it
> is a fact about upstream and not about this measurement.**
> `browser_run_code_unsafe` describes itself as executing *"arbitrary JavaScript
> in the Playwright server process"* and does so through
> `vm.runInContext` against a context built as `{ page, __end__ }` **and nothing
> else** -- read 2026-09-22 out of the payload's own
> `playwright-core/lib/coreBundle.js`. `process`, `setTimeout` and `require` are
> all undefined in that snippet. **The first version of this probe died on
> `ReferenceError: setTimeout is not defined` and reported a clean run**, because
> the child it meant to end never went anywhere and the before/after reads were
> trivially equal. The route that works is `page.constructor.constructor('return
> process')()` -- `page` is a host-realm object, so its constructor's constructor
> builds a function in the host realm, which is the escape node's own
> documentation says `vm` is not a defence against. **The tool's description is
> therefore accurate about the risk and misleading about the default scope**, and
> that matters for a tool this product forwards with an `allow` verdict.

> ⚠️ **ONE THING THE SELF-DEATH ARMS DO THAT THE CONTROL DOES NOT, named and not
> smoothed over.** A server has **two** `node` children; the control kills
> both, and `process.exit`/`process.abort` end exactly **one** -- the one
> BrowserAI's transport is talking to, which answered *"The browser child did not
> answer 'tools/call': IOException: The server shut down unexpectedly"* -- leaving
> the other alive, so those arms sat out the probe's full 30 s wait instead of
> finishing in the control's 42 ms. **It changes nothing about the readings**:
> the browser tree went to zero and the relaunch happened in every arm. What the
> surviving `node` is was not diagnosed, and is recorded as not diagnosed.

**Costs, 2026-09-22, two runs each.** Read them against the control in
[the cost ratios](#firefox-against-chromium-the-standing-cost-ratios): Chromium
is **byte-identical across 1244, 1245 and 1246**, and its own first-navigate
drifted **+15.3%** between the two sittings, so most of the movement below is the
machine.

| | Chromium 1246 | Firefox 1549 | previous |
|---|---:|---:|---|
| **Path A** `browserai_resume` | **494** · **456** ms | **483** · **492** ms | 375 · 379 (C), 389 (F) |
| Path A, the next `browser_navigate` | 515 · 517 ms | 1,501 · 1,502 ms | not recorded |
| **Path B** `browserai_resume` | **406** · **401** ms | **396** · **406** ms | 346 · 331 (C), none (F) |
| Path B, the next `browser_navigate` | 526 · 573 ms | 2,455 · 2,333 ms | 444 · 426 (C) |

> ⭐ **FIREFOX RESUMES WITHIN 3% OF CHROMIUM ON PATH A AND WITHIN 2% ON PATH B**,
> although it is 4.65× slower to first navigate. That is the second reading of
> the thing the previous entry called the first evidence and not argument
> that **a resume is about the DIRECTORY and not about the browser** -- and Path
> B, which relaunches a real browser, says it too.
>
> ⭐ **PATH B IS CHEAPER THAN PATH A ON BOTH FAMILIES**, by about 90 ms on
> Chromium and 88 ms on Firefox. Path A pays for a second process meeting a
> directory it does not own; Path B is already inside the process that does.

> ⚠️ `Corrected 2026-09-17 @ chromium 1245 · firefox 1548 · playwright-core
> 1.64.0-alpha-2026-09-17 (previously "**Resume costs 336 ms and 367 ms, and
> loses only `sessionStorage`.** Re-measured 2026-09-16 at chromium **1244** ...
> under `playwright-core` 1.64.0-alpha-2026-09-14")`. **The cost moved 336 and
> 367 → 375 and 379 ms, about 9%, and the durability claim is unchanged to the
> store.** ⭐ **Chromium cannot be the reason it moved**, and that is a control
> and not an inference: `chromium-1245` and `chromium-1244` are the same 308
> files at the same sizes with `chrome.exe` identical to the byte
> ([row 21](../re-verification.md)). What did change under the number is the
> **server**: `5d0d04f` landed between the two readings, and a resume now asks
> `ChildConnection.ChildHasGone` before it answers. 9% is also inside this
> machine's own drift on the same day
> ([the cost ratios moved 15-20% on an unchanged binary](#firefox-against-chromium-the-standing-cost-ratios)),
> so the two cannot be told apart from two readings and no attempt is made to.
>
> ⭐ **Firefox is the addition, not a correction.** 389 ms, first reading,
> against 375 and 379 on Chromium -- so the resume cost is **not** a Firefox
> cost ratio at all: the family that is 4.37× slower to first navigate resumes
> within 4% of the other. That is what a resume being about the *directory*
> and not about the browser looks like, and it is the first evidence for it
> that is not an argument.
>
> ⚠️ **The re-establishment procedure said "kill the node child, resume
> against the directory", and on 2026-09-16 doing exactly that did not produce a
> resume.** That measurement stands as a record of the product of that day and
> **has since been overtaken by a fix, not by a re-measurement** -- what it
> recorded was: with the node child killed under a **live** BrowserAI, the same
> server's `browserai_resume` answers *"This session is already open in this
> BrowserAI; nothing was changed"* in **7.8 ms**, and the next browser call
> **had not returned after 3 min 8 s**. So the number above is measured the way
> it still should be: the session is created and filled by one server, that
> server exits and its node child goes with it (verified gone by pid against a
> path BrowserAI owns), and **a second BrowserAI process meets the directory**.
> That is Path A, the case the feature exists for, and it is the shape
> `SessionRun` already uses for the move-versus-copy case.
>
> **The wedge was recorded and NOT diagnosed on 2026-09-16, was diagnosed on
> 2026-09-17, and was then fixed the same day.** The section below carries all
> three states in order.

> ⚠️ `Corrected 2026-09-16 @ chromium 1244 · playwright-core
> 1.64.0-alpha-2026-09-14 · @playwright/mcp 0.0.81 (previously "**Resume costs
> 515 ms and loses only `sessionStorage`.** Measured 2026-08-14")`. The cost
> moved 515 → **336 and 367 ms**; the durability claim is unchanged and is now
> asserted store by store and not listed in prose.
>
> ⚠️ **The re-establishment procedure said "kill the node child, resume against
> the directory", and doing exactly that does not produce a resume.** Measured
> 2026-09-16: with the node child killed under a **live** BrowserAI, the same
> server's `browserai_resume` answers *"This session is already open in this
> BrowserAI; nothing was changed"* in **7.8 ms** -- it is a no-op, not a
> relaunch -- and the next browser call against that session **had not returned
> after 3 min 8 s**, when the probe was stopped. So the number above is measured
> the only way it can be: the session is created and filled by one server, that
> server exits and its node child goes with it (verified gone by pid against a
> path BrowserAI owns), and **a second BrowserAI process meets the directory**.
> That is the case the feature exists for, and it is the shape `SessionRun`
> already uses for the move-versus-copy case.
>
> **The wedge is recorded and NOT diagnosed.** Whether the hang is bounded by
> anything, and whether a session in that state can be recovered without killing
> the server, was not established -- what is established is the 7.8 ms no-op, the
> wording, and that one call did not return inside 3 min 8 s.
> [`docs/probes/2026-09-16-resume`](../../docs/probes/2026-09-16-resume/README.md)
> is the rig, and it carries both shapes: the one-server arm that wedges and the
> two-server arm that measures.

### The resume wedge, measured -- 2026-09-17

> ✅ **THE PRODUCT MOVED AND THIS SECTION DID NOT UNTIL NOW. Added 2026-09-17,
> by addition: everything below is true of the slice it was measured against and
> is false of the current one.** The same three steps -- kill both `node`
> children by pid, `browserai_resume` in the same server, then one
> `browser_navigate` -- were re-run twice against a slice carrying `5d0d04f`,
> and **there is no wedge left to measure**:
>
> | | 2026-09-17, before `5d0d04f` | 2026-09-17, after -- two runs |
> |---|---|---|
> | `browserai_resume` after the kill | **7.68 ms**, *"already open in this BrowserAI; nothing was changed"* | **345.77 ms** and **330.92 ms**, carrying `SessionManager.ChildWasRelaunched` verbatim -- *"the browser server for this session had died and was relaunched ... no page is open, there are no tabs"* |
> | the next `browser_navigate` | **never returned in 900,000 ms** | **444 ms** and **426 ms**, `isError` false, a real page and a snapshot |
> | browsers under the browsers root | 8, then 0 after the kill, then 0 for fifteen minutes | 8, then **0** after the kill, then **8** again -- a fresh tree under the replacement child |
> | node children of the server | 2, then 0, then 0 | 2, then **0**, then **1** at the five-second poll |
>
> **What this does NOT re-measure, said where it is said and not in a
> footnote:** the probe resumes before it navigates, so a forward made
> *without* a resume was not exercised, and neither was
> `SessionErrors.BrowserServerHasGone`, the door-refusal that `5d0d04f` added
> for exactly that case. **The paragraph below beginning "Which product timer
> governs it" is therefore still unrefuted** -- nothing acquired a clock; what
> changed is that the call no longer reaches a dead child. Teardown was clean in
> both runs: the session destroyed, 0 browsers left.
>
> *Run again 2026-12-25 @ BrowserAI 2.0.1-alpha.0.177 at `79f23a48` /
> `@playwright/mcp` 0.0.88, by addition:* **the call without a resume is measured
> now**. With the child killed, `browser_navigate` was refused in 3, 38 and 3 ms
> with the words of `SessionErrors.BrowserServerHasGone`, 3 of 3 over Chromium and
> Firefox, and the resume and the next call worked.

**Nothing bounds it.** Kill a session's `node` child under a **live** BrowserAI,
resume in the same process, then make one browser call: the call **had not
returned after 15 minutes**, and 15 minutes was chosen as the largest timeout in
the product (10 minutes) plus five minutes of margin and not as a number the
probe felt like waiting. Measured 2026-09-17 against the published slice at
`1.0.1-alpha.0.25`, chromium **1244**, `playwright-core` 1.64.0-alpha-2026-09-14,
through
[`docs/probes/2026-09-16-resume/wedge-probe.js`](../../docs/probes/2026-09-16-resume/README.md);
the transcript and the process-log window are
[`docs/evidence/2026-09-17-resume-wedge`](../../docs/evidence/2026-09-17-resume-wedge/README.md).
`[FLOATS]`

| | |
|---|---|
| `browserai_init` then one `browser_navigate` | 333 ms, 407 ms |
| node children killed, by pid against a path BrowserAI owns | 2 killed; **all 8 browser processes went with them**, measured either side |
| `browserai_resume` in the same server | **7.68 ms**, *"This session is already open in this BrowserAI; nothing was changed"* |
| the next `browser_navigate` | **never returned in 900,000 ms** |
| a second client's `browserai_resume`, 31 s in | **refused in 15.3 ms**: *"is in use by PID 61684 ... Nothing was changed. BrowserAI does not wait for a lock"* |
| the first server, across the whole 15 minutes | alive, 0 node children, 0 browsers |

> **The 7.68 ms no-op corroborates the 2026-09-16 reading of 7.8 ms** and the
> refusal wording is byte-for-byte what that run recorded. What is new is that
> the hang was bounded deliberately and still did not end.

**Which product timer governs it: none.** The forward goes through
`ChildConnection.AskAsync`, which awaits
`_client.SendRequestAsync(request, cancellationToken)` under **the caller's token
and nothing else** -- there is no per-call timeout anywhere on that path. The
three timers a reader would reach for were all crossed or are not on it:

- `ChildConnection.ChildInitializationHang` is **10 minutes** and governs the
  child's `initialize` only. It was crossed at 600 s with no effect.
- `BrowserIdleTimer.DefaultIdlePeriod` is **10 minutes** and closes an idle
  browser. There is no browser left to close, and nothing fired.
- `LockScopes.PerDirectoryGate` is **120 seconds** and is taken and released
  before the call is forwarded, so it never sees the wait.

**What the process log records across the hang: one line, then silence.** The
server *did* notice, immediately --
`BrowserAI.Protocol.ChildProcessSession[4]`, `13:08:31.858Z`,
*"playwright-mcp[surface]: the peer closed its end of the connection"*, 347 ms
before the kill was even reported complete. **After that it writes nothing at
all** for the remaining fifteen minutes: no timeout, no refusal, no warning. So
the transport knows the peer is gone and the pending request is never told.

**Why `browserai_resume` does not help, stated as a mechanism and not as a
guess:** its question is *do I already own this directory*, and the answer is
still yes -- the session is in this process's own index and the live marker is
this process's. Whether the **child** behind it is alive is a different question
and nothing asks it.

**And a second client cannot recover it either**, which is the half the
2026-09-16 run left open. The directory lock is held by the wedged server, and
`browserai_resume` from a second process is refused by the ordinary in-use
refusal naming that pid. **The only recovery measured is the one the 2026-09-16
run used**: end the first server by pid, then destroy the session from a later
process. That worked here -- 12.6 MiB removed, nothing left in the index.

**To re-establish:** run `wedge-probe.js` with the published
`BrowserAI.Server.exe`, a scratch session directory and a bound in milliseconds.
It destroys its session on the way out. **It drives the product's shared data
root**, so never run it beside a suite run. ⚠️ **No product change is taken on
this** -- what to do about it is raised in
[`QUESTIONS.md`](../../QUESTIONS.md) and belongs to whoever owns the tool
surface.

**Proxying costs ~50 ms on a 500 KB payload.** From an equivalent Node prototype:
images passed through byte-identical (**509,620** base64 bytes), error shapes
preserved, ~50 ms added latency, ~300 ms one-off child spawn. It measured a
**Node** prototype and not the C# proxy, so it is `[UNVERIFIED]` as a
prediction of BrowserAI's own overhead -- a precedent, not a measurement of this
product.

**Suite costs, for cadence decisions:** real-child contract 2-5 s, smoke 10-30 s,
update 1-3 min. Estimates, not stopwatch figures. `[UNVERIFIED]`

### What a session keeps across a browser close, and what brings the rest back -- measured 2026-10-03

`[FLOATS]` `@playwright/mcp` **0.0.82** (`playwright-core`
1.64.0-alpha-1789764292000, `chromium-1246`, `firefox-1549`) and **0.0.83**
(1.64.0-alpha-1790635538000, `chromium-1247`, `firefox-1553`), each driven over
stdio the way BrowserAI drives it, headless, three runs per cell. Q325 and
Q328. [Evidence](../../docs/evidence/2026-10-03-state-across-close/README.md),
[rig](../../docs/probes/2026-10-03-state-across-close/README.md).

**`browser_close`, which is also what the idle close sends, keeps the profile
and loses the session.** A page set every kind of state, then the browser was
closed and the next call relaunched it; all four combinations of version and
family gave the same answer, and so did tearing the whole child down and
starting a new one in its place (design B, in the evidence):

| Kept | Lost |
|---|---|
| Persistent cookies, `HttpOnly` and script-set; `localStorage`; IndexedDB | Session cookies, `sessionStorage`, a typed form value, the scroll position, the tabs and their history |
| Firefox: a geolocation grant | Chromium: the geolocation grant, back to *denied*; and the page's own *denied* on clipboard-read came back *granted*, because BrowserAI's configuration grants it at every launch |

**The next call runs on `about:blank`**, and says so only in its page block:
*"Page URL: about:blank"* with an empty snapshot. A click on a ref taken before
the close answers *"Ref e4 not found in the current page snapshot"*, 3 of 3 in
every cell.

**The field shows the same.** In two sessions an agent ran on the installed
BrowserAI 1.1.0 between 24 and 29 September, the records hold five idle closes,
each 600.00 to 600.01 s after the previous call settled and each with no call
from the client behind it, and the first call after the last but one, a
`browser_evaluate` that depended on the page the agent had left, failed with a
`TypeError` on `about:blank`
([evidence](../../docs/evidence/2026-10-01-field-report/README.md), rows 55, 80,
83, 187 and 192, and row 188).

⭐ **The browsers can bring the session back themselves, through launch options
and nothing BrowserAI builds.** Chromium launched with `--restore-last-session`
reopened the closed tabs with their session cookies, `sessionStorage`, form
value, scroll position and history, 3 of 3 at both versions; Firefox did the same
with `browser.sessionstore.resume_session_once` together with
`restore_on_demand` and `restore_tabs_lazily` off. **The weaker settings do not:**
Chromium's `session.restore_on_startup` preference alone restored nothing,
Firefox's `browser.startup.page = 3` alone restored nothing, and
`resume_session_once` alone restored the tabs and the session cookie and none
of the rest. A page reached by a POST came back as an error page in Chromium and
by a GET in Firefox; neither posted it again. Playwright's own startup tab is one more blank tab beside the restored
ones unless `about:blank` is dropped from its default arguments. Armed for one
launch only, the next launch starts clean. The first call after a restoring
launch cost 424 to 1,006 ms on Chromium and 1.7 to 4.1 s on Firefox.

**The same holds after the caller's own close**: closing, tearing the child
down in 15 to 22 ms, and resuming in a new child launched with the restore
options brought those stores back, 3 of 3 per cell, with Firefox's history one
entry short; the first call
of the resumed session took 376 to 439 ms on Chromium and 1.39 to 1.58 s on
Firefox.

**Saved storage state is the other route, and it is narrower.** A storage-state
file carried cookies, session cookies included, and `localStorage`, and no
IndexedDB; after the browser died uncleanly Chromium had lost every cookie and
`localStorage` key and Firefox its session cookies and `localStorage`, and
setting the saved state brought those back, 3 of 3 per cell.

**A browser relaunch overwrites the network capture.** With capture on, the
archive written at a close holds only what the browser that just closed loaded:
after a relaunch and a second close it held the second browser's one request and
not the first browser's two, and a close with no browser open wrote an archive
with no entries at all. The archive is named once per child, so each browser of
that child writes over the last.

*Run again 2026-12-26 @ `@playwright/mcp` 0.0.88 / playwright-core 1.67.0-alpha-2026-12-17 /
Chrome for Testing 160.0.8195.19 / Firefox 162.0, one to two runs a cell, by addition:* the
stores, the restores and the overwriting read the same. **The end of the input writes no
capture any more**: with a browser open and requests in it, a child whose input ended left
the archive of the close before it, 3 of 3, where 0.0.82 and 0.0.83 wrote that browser's
requests 12 of 12. Read in the payload, the only handler left on the end of the input is
the exit watchdog's (`coreBundle.js:77247-77262`); the transport's own, which closed the
server, went with microsoft/playwright#43174. BrowserAI sends `browser_close` before it
ends a child, so a session's capture rests on that close being answered: a browser that does
not answer within the minute it gets is ended through its child's input, and its capture is
lost ([`HAZARDS.md`](../../HAZARDS.md#hazard-index)).

**Costs of the two designs**, medians over three runs at 0.0.82: a child with
the browser open tears down in 858 ms on Chromium and 825 ms on Firefox, and one
with only node in 16 and 18 ms; node alone holds 124 MB resident and 176 MB
private, against about 672 MB (Chromium) and 836 MB (Firefox) resident with two
local tabs open.

⚠️ **Not established:** whether the restore options survive a browser that was
killed and not closed, which is how a client ends a session; what a restored
page re-runs on load, beyond the one POST; and what a headed window does.
*Answered 2026-10-04 by addition, for the headed window:* a switch between a
window and none keeps everything, and a window a person closes keeps less;
[below](#switching-between-a-window-and-none-closing-the-window-and-closing-the-last-tab----measured-2026-10-04).
*Added 2026-10-03 by addition:* the resume re-measurement of the same day agrees
with the hard-kill reading below on one more path. A resume after the session's
child was killed, Path B of
[the resume re-measurement](#timings-spawn-resume-idle-close-proxy-overhead), came
back without `sessionStorage` 4 of 4 at chromium 1247 and firefox 1553, where a
resume through a second server kept it 10 of 10.

✅ *Measured 2026-10-03 at `chromium-1247` and `firefox-1553`, by addition,
[below](#committing-to-disk-sooner-and-session-restore-after-a-hard-kill----measured-2026-10-03):*
**after a hard kill, Chromium's switch restores nothing**, 0 of 27, and the
session that follows does not save its tabs until the crash is acknowledged;
`--hide-crash-restore-bubble` makes it restore, 11 of 11 runs that had the tabs
on disk. **Firefox's preferences restore whatever reached disk**, 27 of 27,
and the session file reaches disk 15 s or more after a change at the default
interval, and up to an hour later once nobody is at the machine.

✅ **Built 2026-10-04, Q376 a**, the maintainer's words verbatim: *"Q376 a"*: every
Chromium launch carries `--hide-crash-restore-bubble`,
`BrowserConfiguration.HideCrashRestoreBubbleSwitch`, with no guard of BrowserAI's own
against a page that crashes the browser at every launch.
`SessionCloseTests.AResumeAfterTheBrowserWasKilledReopensTheTabsItHadOnDisk` kills a
real Chromium's whole job once its session file names both tabs, resumes, and reads
both tabs back. Firefox's intervals are left at their defaults, Q377 e, and Chromium's
cookie interval as it is, Q378 a; see [DECISIONS](../../DECISIONS.md#the-zoom-out-of-2026-09-25-and-what-followed-it).

✅ **Built 2026-10-03.** Every session launch carries the options measured above:
`BrowserConfiguration.RestoreLastSessionSwitch` for Chromium,
`BrowserConfiguration.FirefoxSessionRestorePreferences` for Firefox, and
`BrowserConfiguration.DefaultPageArgument` in `ignoreDefaultArgs` for both. The
idle close sent `browser_close` when this was measured, as the first sentence of
this entry says; since the same day it ends the whole child instead, which is the
design B column above and keeps the same stores. *Added by addition, Q367 a:* and
since later that day it sends the `browser_close` first as well, waits up to
thirty seconds for the answer, and then ends the whole child
([above](#timings-spawn-resume-idle-close-proxy-overhead)).
`SessionCloseTests.AResumeReopensTheTabsThatWereOpenWhenTheBrowserWasClosed`
holds the restore through the product against a real Chromium and Firefox, and
`ConfigRoundTripTests.EverySessionLaunchCarriesTheBrowsersOwnRestoreAndAHeadedOneNoIdleTimeout`
holds the options in the generator.

⚠️ *Added 2026-12-28 by addition:* all of this is one browser closing and opening its own profile. What an
older Chromium or Firefox does with a profile a newer one has opened is another matter, and it can
cost every login: [profiles](../chromium/profiles.md#what-a-step-back-to-an-older-browser-does-to-a-profile----measured-2026-12-28).

**Re-establish** with the rig: `batch.js` runs a plan of scenarios, each a real
`@playwright/mcp` child driven over stdio for one version and family;
`aggregate.js` writes the tables and `summarise.js` prints `summary.txt`, whose
sections are the findings above.

### Switching between a window and none, closing the window, and closing the last tab -- measured 2026-10-04

`[FLOATS]` `@playwright/mcp` **0.0.83**, `playwright-core`
**1.64.0-alpha-1790635538000**, Chrome for Testing **155.0.8059.12**
(`chromium-1247`) and Firefox **156.0** (`firefox-1553`), node **v24.21.0**,
through a published `BrowserAI.Server.exe`, every run on a desktop of its own
that was never put on the screen. Two batches: the lifetime review's two
holds of the suite lock at `1.1.1-alpha.0.197`
([evidence](../../docs/evidence/2026-10-04-lifetime-switch/README.md),
[rig](../../docs/probes/2026-10-04-lifetime/README.md)), and the behaviour work's
runs at `1.1.1-alpha.0.206`, before its change and through it
([evidence](../../docs/evidence/2026-10-04-behave/README.md),
[rig](../../docs/probes/2026-10-04-behave/README.md)). Persisted on the
maintainer's decisions 10 a and 8 b, in his words verbatim: *"10 a"*, and *"8 b
- log in our catchup resume that it was the user who closed it."*

**A switch is a new browser, and it keeps everything.** A session signed in to
the rig's site, opened three tabs, wrote every store and typed into a form, then
`browser_close` and `browserai_resume` with `headed` the other way round, and
the first browser call after it. In **26 of 26 runs**, 6 or 8 per family and
direction over the two holds, the three tabs came back with the account still
signed in, the `HttpOnly` session cookie and the script-set one, the persistent
cookies, `localStorage`, IndexedDB, each tab's own `sessionStorage`, the text
typed into the form, the history (6 entries in Chromium, 5 in Firefox) and
Back to the page before. In the second hold, whose pages write nothing as they
load, every restored tab reported a navigation of type `back_forward`, 39 tabs
of 39: restored from session history, not loaded again.

| | Chromium | Firefox |
|---|---|---|
| The program, either way | `chrome-win64\chrome.exe`, with `--headless` or without it | `firefox.exe`, with `-headless` or without it |
| `browser_close` | 194 to 539 ms | 514 to 713 ms |
| `browserai_resume` | 379 to 537 ms | 398 to 628 ms |
| First call after it, to a window | 445 to 605 ms | 2,320 to 2,456 ms in 3 runs, 10,452 to 11,514 ms in 3 |
| First call after it, to none | 413 to 548 ms | 1,620 to 1,851 ms |
| The tabs' order, and the one selected | Different in 12 of 14 runs, with the first selected, 14 of 14 | Kept, with the first selected, 12 of 12 |
| The user agent | `HeadlessChrome/155.0.0.0` without a window, `Chrome/155.0.0.0` with one; `Sec-CH-UA` the same either way | The same either way |

*Run again 2026-12-26 @ BrowserAI 2.0.1-alpha.0.177 at `79f23a48` / `@playwright/mcp` 0.0.88 /
playwright-core 1.67.0-alpha-2026-12-17 / `chromium-1259` / `firefox-1588`, through
`BrowserAI.exe --mcp` and `browserai_close`, by addition.* 7 of 7 switches brought
everything back, all 21 tabs of type `back_forward`. **Firefox's order moved**: from none to
a window it was kept, 2 of 2, and from a window to none the tab opened first was listed last
and the second one selected, 3 of 3. The resume's own answer tells the caller that the
selected tab may not be the one they left, so nothing in it is wrong for this.
`browserai_close` answered in 737 to 1,676 ms on
Chromium and 936 to 2,789 ms on Firefox. A Firefox resume starts the browser itself since
161, so it took 7,787 to 9,092 ms and the first call after it 9 to 115 ms.

**A window a person closes was not noticed.** Closed the way a person closes
it, with `WM_CLOSE` posted to every top-level window on its desktop, the
browser's main process exited with code **0**, Chromium 3 of 3 and Firefox 2 of
2 where the code was read, the same code its own `browser_close` leaves (2 of 2
each). Until BrowserAI's change of the same day the session stayed open, and
the next call was answered, with no error, by `@playwright/mcp` starting a new
browser on its own: Chromium came back with all its tabs and Firefox with one,
6 of 6 runs each over the two batches, and `browserai_resume` answered that the
session was already live and nothing had changed. What came back, read on the
second hold's passive pages after a `browser_close` and a resume, 1 run per
family:

| | Chromium | Firefox |
|---|---|---|
| Tabs | 3 of 3 | 1 of 3 |
| Persistent cookies, `localStorage`, IndexedDB | Kept | Kept |
| The session cookies, `HttpOnly` and script-set | Lost | Kept |
| `sessionStorage` | Lost | Lost |
| The text typed into the form | Lost | Its tab did not come back |

**The last tab.** `browser_tabs` closing the only tab answers *"No open tabs.
Navigate to a URL to create one."* in both families. **Chromium stays up**,
with nothing open, 1 of 1 where it was watched for 20 s; **Firefox exits**, with
code 0, within 0.7 s, 2 of 2. Before BrowserAI's change the next
call found one `about:blank` tab in both (Firefox in a new browser that
`@playwright/mcp` started), and after `browser_close` and a resume nothing was
restored, 1 of 1 each.

**A kill.** A browser's main process ended with `TerminateProcess` and code 1
exited with code 1, 2 of 2 per family; a crash leaves its own code, and none
was provoked here. Before the change the next call started a new browser on
`chrome://new-tab-page/` (Chromium) or `about:blank` (Firefox), 2 of 2 each.

✅ **BrowserAI closes the session when its browser ends, since 2026-10-04**, the
maintainer's decision 8 b: *"8 b - log in our catchup resume that it was the
user who closed it. Also whe ntelling the agent it needs to resume first give it
the reason for the last close. Was it a user? Was it a timeout? Was it a close
call from the agent or another agent?"* `BrowserExitWatch` waits on the
browser's main process, found in the session's job by its provisioned image
path and the earliest creation time, and `LiveSession.TheBrowserEnded` reads the
exit code: 0 in a headed session is a person's close, 0 after a `browser_tabs`
close is the last tab, 0 in a headless one the browser's own exit, and any other
code a crash or a kill. The session is marked closed, its reason written into
`browserai.data` as a `closed` statement and a log row, and every call is
refused until `browserai_resume`, whose answer, like `browserai_catch_up`'s,
names the last close. `CloseReasonTests` holds it, with one arm that kills a
real Chromium.

**Through the change**, the same versions, 4 runs per family of a person's
close, two of them with the refusal's final wording, and 1 of each other kind:
the next call after a person closed the window was refused with *"A person
closed this session's browser window at ..."* and nothing reached a browser, 8
of 8; `browserai_resume` named the same close and opened the session again, and
`browserai_catch_up` showed it as the last recorded close, 8 of 8. The first
browser call after the resume brought back:

| | Chromium, 4 of 4 | Firefox, 4 of 4 |
|---|---|---|
| Tabs | Both | The first only |
| The text typed into the form | Kept | Its tab did not come back |
| Persistent cookies, `localStorage` | Kept | Kept |
| The session cookies, `HttpOnly` and script-set | Lost | Kept |
| `sessionStorage` | Lost | Its tab did not come back |

*Corrected 2026-12-26 @ BrowserAI 2.0.1-alpha.0.177 at `79f23a48` / `@playwright/mcp` 0.0.88 /
playwright-core 1.67.0-alpha-2026-12-17 / `chromium-1259` / `firefox-1588` (previously the
table above as what a person's close always leaves):* **what comes back is what had reached
the disk when the browser ended.** The four Chromium closes above came 3.9 to 4.7 s after
the write. Closed 7.0, 8.8 and 26.7 s after it, Chromium brought `sessionStorage` back with
its tab, 3 of 3, and still lost both session cookies. Firefox's session file trails a change
by 15 s or more, [below](#committing-to-disk-sooner-and-session-restore-after-a-hard-kill----measured-2026-10-03):
with the second tab 11 s old it brought back the first alone, and with it 28 s old both, the
typed text and `sessionStorage` with them, 1 of 1 each. The exit codes and the refusals were
as above.

A kill was refused with *"... ended at ... with exit code 1 (0x00000001), which
a crash or a kill leaves"*, 1 of 1 per family; Firefox closing its last tab
with *"... exited at ... after browser_tabs closed its last tab"*, 1 of 1; and
the session's own `browser_close` with *"... by a browser_close call from this
client, which gave the reason ..."*, 1 of 1 per family. Chromium closing its last
tab stayed up and the next call was answered, 1 of 1, as before.

**Re-establish** with the two rigs: `switch.mjs` for the switch, the window and
the last tab, and `behave.mjs` for the exit codes and the kill, each through
its batch script under the suite lock.

### How old a write must be before a hard kill keeps it -- measured 2026-10-03

`[FLOATS]` Chrome for Testing **154.0.8037.0** (`chromium-1246`) and Firefox
**156.0** (`firefox-1549`) under `playwright-core`
**1.64.0-alpha-1789764292000** and `@playwright/mcp` **0.0.82**, all from the
payload and run on its node, headless, with BrowserAI's own launch options.
Q356 a. [Evidence](../../docs/evidence/2026-10-03-hard-kill/README.md),
[rig](../../docs/probes/2026-10-03-hard-kill/README.md).

**The question is what the browser has written to disk at the instant it is
killed**, because
[that is how a client ends a session](../mcp/protocol.md#what-each-client-does-to-a-stdio-server-when-the-session-ends----measured-2026-10-03).
A page in a persistent profile writes an `HttpOnly` cookie, a script cookie, 40
`localStorage` keys, an IndexedDB record and a `sessionStorage` key; `D` seconds
later the whole tree is killed, by terminating its job or by
`taskkill /T /F`; the same profile is then launched again and read back. Three
runs per cell unless stated; the two kills gave the same results.

| Kept after a kill `D` s after the write | Chromium | Firefox |
|---|---|---|
| Cookies, both kinds | **only from D = 30 s**: 0 of 3 at every D up to 29.5 s, 3 of 3 from 30 s | **always**, from D = 0; *at Firefox 162.0 no longer, corrected 2026-12-26 below* |
| 40 `localStorage` keys | **from D = 5 s**: 0 of 3 up to 4.5 s, 3 of 3 from 5 s | **from D = 5.5 s**: 0 of 3 up to 4.5 s, 2 of 6 at 5 s, 3 of 3 from 5.5 s |
| The same keys with `--enable-aggressive-domstorage-flushing` | **from D = 1 s**: 0 of 3 at 0.5 s, 3 of 3 at 1, 1.5 and 2.5 s; cookies unchanged | - |
| IndexedDB | always | always |
| `sessionStorage` | never | never |
| A clean close, the control | everything but `sessionStorage` | everything but `sessionStorage` |

⭐ **A Chromium cookie needs thirty seconds and nothing shortens it.** The
switch that brings `localStorage` down to a second does not touch cookies, and
neither does a profile that has been through a full launch and close before
(two runs per cell, `warm` in the evidence: one of two cookies survived at 30 s).
**A second write is slower than the first in Chromium**: with a second write 10 s
after the first, its `localStorage` keys were lost at 20 and 45 s and kept at
55 s, two runs each, and its cookie was kept at all three. Why is not
established. Every profile that was checked, killed or not, reopened with its
SQLite stores intact.

⭐ **A clean shutdown of the `@playwright/mcp` child force-kills its own browser
1 ms after starting to close it.** When the child's stdin closes, two handlers
call `gracefullyClose()` on the same browser, the transport's end-of-stream
handler and the exit watchdog's stdin-close handler; the second finds the first
in progress and takes the force branch, which on Windows starts `cmd.exe` and
`taskkill /T /F`. Read at `coreBundle.js:9521-9533`, `:9571-9578`, `:73356`
and `:74118` of 1.64.0-alpha-1789764292000, and the same code at
1.64.0-alpha-1790635538000 and on `main` at `c2a031e`
(`processLauncher.ts:209-221` and `:272-275`, `watchdog.ts:35`, `server.ts:193`).
Measured: `taskkill.exe` under `cmd.exe` joined the tree 76 to 105 ms after the
stdin closed, in all 11 runs that traced it; the node child exited 411 to 566 ms
after the close; and of the 35 runs that wrote 1 s before the close and
completed, **one Chromium run lost its cookie and one Firefox run lost its 40
keys**, 16 and 19 runs of each. **A `browser_close` first kept everything, 6 of
6**, even with the tree killed the moment the tool answered: 203 to 286 ms for
Chromium and 533 to 592 ms for Firefox.

⚠️ *Narrowed 2026-11-17 by addition (previously the paragraph above alone, which stands as
the record of 1.64)*: **at `playwright-core` 1.66.0-alpha-2026-11-09, which `@playwright/mcp`
0.0.85 pins, the end of the input alone closes the browser once and gracefully, and the end
of the input during a close still kills it.**
[microsoft/playwright#43174](https://github.com/microsoft/playwright/pull/43174), merged for
#43098, removed the transport's end-of-stream handler, so the exit watchdog is the one
caller left: 1.64.0-alpha-1790635538000 has `process.stdin.on("end", () => void
transport.close())` and 1.66.0-alpha-2026-11-09 has no such line, read in both payloads'
`coreBundle.js`. Measured on 2026-11-17 with a rig of its own, headless, three runs per
family on each payload: on 0.0.85 every run logged `<gracefully close start>` and
`<gracefully close end>` and no `<forcefully close>`, nothing joined the child's job, and node
exited 359 to 408 ms after the input closed with Chromium and 988 to 1,895 ms with Firefox;
on 0.0.83 every run took the force branch 2 to 6 ms after the graceful start, and
`taskkill.exe` joined 208 to 920 ms after the input closed. With a `browser_close` sent
100 ms before the input closed, 0.0.85 took the force branch in six runs of six, 99 to 124 ms
after the close's own graceful start, because a second graceful close of a browser already
closing is the force branch, `gracefullyClose` in `processLauncher` ([evidence](../../docs/evidence/2026-11-17-adopted-playwright/README.md)). So
BrowserAI's own close before the input ends still decides what is kept, and a close that
runs out its cap is still ended by a kill. The survival table above was not taken again.

**What a hard kill leaves of a session**, read off a stand-in for BrowserAI's
session holders and not off the product, 3 of 3: the process is gone 37 to 40
ms after the kill, `browserai.lock` can be opened again 37 to 49 ms after it,
the store's `-wal` and `-shm` stay beside it, and the next reader sees every row,
the one that was in flight still marked in flight. Playwright's registry
descriptor for the killed browser stays until the next reap, which removed it
in 93 to 175 ms in every run that had one.

⚠️ **Not established:** why the second write is slower; whether the
aggressive-flushing switch costs anything a page can notice, or anything on disk
over a long session; and what a headed window does differently. Many runs of the
rig refused to kill a tree that held a process it could not prove its own, and
are recorded as refusals and not counted.

⚠️ *Corrected 2026-10-03 by addition, from
[the entry below](#committing-to-disk-sooner-and-session-restore-after-a-hard-kill----measured-2026-10-03),
measured at `chromium-1247` and `firefox-1553`:* **`sessionStorage` comes back
with its tab when the browser restores the tab.** This rig launched without
the restore options BrowserAI took up later the same day and read in a page of
its own, which is where the *never* in the table above comes from; with them,
every run that restored a tab brought its `sessionStorage` back but one. **And
a Chromium cookie does not need thirty seconds when something asks for a
commit**: a DevTools `Storage.clearDataForOrigin` for `cookies` on an origin
holding none committed the store at once, 12 of 12 kept from 0.10 s, and so
did 512 throwaway cookies. Nothing at launch shortens it. The windows
themselves held at the new revisions: Chromium cookies 30 s, `localStorage`
about 1 s with the switch and 5 s without, Firefox `localStorage` 5 s, Firefox
cookies and IndexedDB at once. ✅ *The second write, read at `155.0.8059.12`:*
without the switch a commit waits for the larger of 5 s and a limit of 60
commits an hour counted from when the storage area opened, so a second commit
comes no sooner than a minute after the area opened; with the switch the delay
is a flat second and the limit is not consulted
(`components/services/storage/dom_storage/storage_area_impl.cc:36-46` and
`:702-715`). Read at `chromium-1247`, measured at `chromium-1246`, and not
re-measured. What the switch costs over a minute is in the entry below.

*Corrected 2026-12-26 @ Firefox 162.0 (`firefox-1588`) / `playwright-core`
1.67.0-alpha-2026-12-17 (previously "Firefox cookies and IndexedDB at once"):* **a Firefox
cookie is no longer on disk at once.** Firefox 156 wrote a cookie in the call that stored
it. Since bug 2069800 it gathers cookie changes for `network.cookie.db.flushIntervalMs`,
500 ms by default, and writes them as one transaction
(`netwerk/cookie/CookieDBWriteQueue.cpp:132-154`,
`modules/libpref/init/StaticPrefList.yaml:15293-15300`, read at `e1faf9f52600`, the base of
`firefox-1588`; the preference's name is in that build's `xul.dll` and not in
`firefox-1553`'s). Killed the same way, **3 of 26 runs lost both cookies**, 0.40, 0.40 and
1.65 s old, and the 23 others kept them, the youngest 0.60 s old. In the run that lost them at
1.65 s the database's log had been opened 1.06 s before the kill and still held 32 bytes: the
window is the 500 ms and the commit after it, on a machine other work kept busy.

*Run again 2026-12-26 @ Chrome for Testing 160.0.8195.19 (`chromium-1259`) / Firefox 162.0,
37 kills, 4 after a `browser_close` and 2 ends of input, two or three runs a cell at D = 0, 5, 29.5
and 30 s, and the other windows unchanged:*
Chromium cookies 0 of 8 up to 29.7 s and 3 of 3 from 30.6 s; its 40 `localStorage`
keys without the switch 0 of 2 up to 0.8 s and 9 of 9 from 5.2 s; Firefox's 0 of 18 up to
3.1 s and 8 of 8 from 5.2 s; IndexedDB 37 of 37; `sessionStorage` 0 of 37, read in a page of its own. These ages are
the store's own, from the page's first write to the kill. The rig counts `D` from the moment the
page was done, which was 0.09 s later in the middle of October's runs and up to 13 s later in
these, because the machine was busy. With the child's input closed 1 s after the write nothing
joined its job, and both browsers kept everything but `sessionStorage`, one run each. With a
`browser_close` first and the tree killed the moment it answered they kept as much, two runs each.

**Re-establish** with the rig: `orchestrate.ps1` runs a plan from `plans/` and
writes one `results/*.jsonl` row per run; `summarize.py` prints the table above
as `survival-summary.txt`.

### Committing to disk sooner, and session restore after a hard kill -- measured 2026-10-03

`[FLOATS]` Chrome for Testing **155.0.8059.12** (`chromium-1247`) and Firefox
**156.0** (`firefox-1553`) under `playwright-core`
**1.64.0-alpha-1790635538000**, from the `@playwright/mcp` **0.0.83** payload
and on its node v24.21.0, headless, with the launch options
`BrowserConfiguration` and `ChildEnvironment` hold from `5f1166c` to `427188d`
(unchanged across those eight commits), on Windows 11 build 26300.9550 with 32
logical processors. The maintainer's ask, verbatim: *"An additional ask: figure
out if we can tell both browsers to commit everything directly to disk as well.
That can't hurt."* [Evidence](../../docs/evidence/2026-10-03-durability/README.md),
[rig](../../docs/probes/2026-10-03-durability/README.md).

**The method widens [the entry above](#how-old-a-write-must-be-before-a-hard-kill-keeps-it----measured-2026-10-03).**
Each run launches the profile once and closes it cleanly, launches it again and,
in most cells, opens two tabs and, in Chromium, changes a preference; then a
page writes an `HttpOnly` cookie, a script cookie, 40 `localStorage` keys, an
IndexedDB record, a Cache Storage entry and a `sessionStorage` key. The tree is
killed by closing its kill-on-close job a chosen time later, a watcher records
when each store's files change, and the profile is launched again and read
back. Most Firefox cells start writing right after a session write, the worst
case for its interval. **192 runs in 64 cells of three**: 162 survival runs and
30 workload runs. An age below is the age of the store's own write at the kill.

| Store | Chromium as BrowserAI launches it | Chromium, with a lever | Firefox as BrowserAI launches it | Firefox, with a lever |
|---|---|---|---|---|
| Cookies | **30 s**: lost up to 29.2 s (69 runs), kept from 31.1 s (3); the database written 30.0 to 30.1 s after the cookie | DevTools `Storage.clearDataForOrigin` for `cookies` on an origin that holds none: kept 12 of 12, from 0.10 s, the database written within 0.7 s of the cookie. `Network.setCookie` then `Network.deleteCookies` on that origin: 6 of 6. 512 throwaway cookies through `addCookies`: 3 of 3 | **At once**: 69 of 69, from 0.31 s; *at Firefox 162.0 no longer, corrected 2026-12-26 below* | None needed |
| `localStorage` | **About 1 s**, with the shipped `--enable-aggressive-domstorage-flushing`: lost in all 24 runs up to 0.93 s, kept in all 51 from 1.07 s; the file written 1.00 to 1.14 s after the write | Without that switch: lost up to 3.98 s, kept from 6.06 s, the file written 5.0 to 5.1 s after | **5 s**: lost up to 4.79 s, kept from 6.10 s; the file written 5.0 to 5.3 s after | None exists |
| IndexedDB and Cache Storage | **At once**: 93 of 93 each, from 0.05 and 0.04 s | - | **At once**: 69 of 69 each, from 0.24 and 0.20 s | - |
| Open tabs, on disk | **2.5 s** after the first change: lost up to 2.11 s, kept from 1.74 s, over 87 runs | None exists | **15 s or more, and up to an hour when idle**, below: kept 5 of 30 from 17.1 s, lost 25 up to 22.5 s | `browser.sessionstore.interval` and `browser.sessionstore.interval.idle` at 1000: lost up to 2.63 s (5 runs), kept from 1.93 s (13), every run older than 2.63 s kept. Both at 0: kept 6 of 6 from 1.88 s, lost 3 up to 1.52 s |
| Open tabs, restored after the kill | **Never**: 0 of 27, though 21 had them on disk | `--hide-crash-restore-bubble`: 11 of 11 that had them on disk, of 18 runs. `profile.exit_type` rewritten from `Crashed` to `Normal` before the relaunch: 6 of 6, of 9 | Whenever they were on disk: 27 of 27 | The same |
| Preferences | **10 s**: lost up to 9.3 s (78 runs), kept from 11.3 s (9); the file written 9.3 to 9.9 s after the change | None exists | - | - |

The restored tabs carried their `sessionStorage` in every run but one: after
two kills in a row at 1000, one Firefox run brought the first two tabs back
without it.

⭐ **After a hard kill, Chromium's `--restore-last-session` restores nothing,
and the session that follows saves nothing.** A kill leaves `profile.exit_type`
at `Crashed`, and Chromium does not restore on a launch after an unclean exit,
because a page could crash it again
(`chrome/browser/ui/startup/startup_browser_creator_impl.cc:492`, `:551-552` and
`:822-826`): the relaunch showed `chrome://new-tab-page/` in 27 of 27 runs. In
that next session `SessionService` keeps saving off until the crash is
acknowledged (`chrome/browser/sessions/session_service.cc:136-142` and
`chrome/browser/sessions/exit_type_service.cc:195-208`), and a new tab counts
toward that only in a window that was not created at startup
(`exit_type_service.cc:85-86` and `:111`). A tab opened there through Playwright
was followed by no write of the session file within 6 s, 3 of 3, where the
sessions launched with either lever below wrote theirs 1.2 to 1.4 s after the
tab. **`--hide-crash-restore-bubble` changes both**: `HasPendingUncleanExit`
reads false when it is on
(`chrome/browser/ui/startup/startup_browser_creator.cc:1599-1605`), the
relaunch restored the tabs in every run that had them on disk, and across two
kills in a row 3 of 3 came back with the tab opened between them. The switch's
own description is about ChromeOS (`chrome/common/chrome_switches.h:408-412`);
the check that reads it has no platform condition. Rewriting `Crashed` to
`Normal` in `Default/Preferences` before the relaunch did the same, 6 of 6 and 3
of 3, by editing a file the browser owns. A Chromium relaunch that restored took
369 to 626 ms (17 runs), and one that did not 377 to 1,674 ms (76). `[FLOATS]`

⚠️ **Except a profile killed before its first Preferences write: it restores nothing
with the switch on** -- *added 2026-10-04 by addition, measured through the suite's
own arm.* A relaunch that finds no `Default/Preferences` takes the profile for a new
one, and a new profile is given no last session whatever `--restore-last-session`
says (`chrome/browser/ui/startup/startup_browser_creator.cc:937-939`, and
`ProfileImpl::IsNewProfile` in `chrome/browser/profiles/profile_impl.cc:1657-1668`, at
155.0.8059.12); Playwright launches with `--no-first-run`, so the file alone decides.
Every run above warmed its profile with a launch and a clean close first, so none of
them met it. `SessionCloseTests.AResumeAfterTheBrowserWasKilledReopensTheTabsItHadOnDisk`
killed a fresh profile's first launch 3.1 s after the call that started it, with both
tabs in its session file and the switch on, and the relaunch showed
`chrome://new-tab-page/` and nothing else, 1 of 1. Waiting for the Preferences file
before the kill, the same arm brought both tabs back, 7 of 7, and without the switch,
still waiting for the file, nothing, 1 of 1. **Not established:** when a fresh
profile's first Preferences write comes; Chromium writes the file 10 s after a change,
in the table above.

⭐ **Firefox's session file trails a navigation by two 15 s timers in series,
and by an hour once nobody is at the machine.** The content process reports a
navigation after `browser.sessionstore.interval`
(`toolkit/components/sessionstore/SessionStoreListener.cpp:140`, `:212-235` and
`:359-366`), and the parent writes at most once per that interval
(`SessionSaver.sys.mjs:174-177`, read out of `firefox-1553`'s `omni.ja`), so a
tab change waits for one timer and then for the next free write. At D = 22 s,
two of three runs had written the tab opened first and not the one opened 0.4
to 0.6 s after it, in a write 14.1 s after the page's own. After a launch that
restored a session, the first write waits a full interval
(`SessionStore.sys.mjs:1388-1390`): 16.1 to 16.8 s after the first navigation,
30 of 30. **The idle interval is one hour** (`SessionSaver.sys.mjs:408-413`),
and Firefox is idle once it has itself run for `browser.sessionstore.idleDelay`,
180 s, with no keyboard or mouse input on the machine for as long: the idle time
it reads is the smaller of `GetLastInputInfo`'s and the time since its idle
service started (`widget/nsUserIdleService.cpp:385-389` and `:637-658`,
`widget/windows/nsUserIdleServiceWin.cpp:9-17`). In the 30 runs at the default,
Firefox had run for under a minute while the machine had seen no input for up
to 1,172 s at the write, and every one wrote on the active cadence. Forced with
`idleDelay` at 1 s, 2 of 6 runs wrote no session within 40 s of the first
navigation, and their tabs were not on disk at the kill 62 s after launch; the
input on the machine ended 11.5 s after launch in one of them and before launch
in the other. The other 4 had input up to the write and wrote 16.2 to 20.5 s
after the first navigation. Returning input replaces a write scheduled while
idle (`SessionSaver.sys.mjs:227-235`), which does not explain the run whose
input ended 11.5 s after launch.

**`browser.sessionstore.interval` and `browser.sessionstore.interval.idle` at
1000 bring the tabs to disk in 1.9 to 2.6 s**, the forced idle regime included,
and the first write after a restoring launch to 2.3 to 2.6 s, 18 of 18. The floor
is the 2 s every scheduled write waits (`SessionSaver.sys.mjs:167`), and no
preference moves it. At 0 the content side reports each change at once, form and
scroll changes included (`toolkit/components/sessionstore/SessionStoreChangeListener.cpp:378-381`),
and the first write came 0.4 to 1.6 s after a restoring launch, 9 of 9. Firefox
restored the tabs in every run that had them on disk, and across two kills in a
row 3 of 3 at the default and 3 of 3 at 1000: Playwright's build sets
`browser.sessionstore.resume_from_crash` to `false` (`playwright.cfg:230` in
`firefox-1553`), and BrowserAI's `resume_session_once` wins over the crash
(`SessionStartup.sys.mjs:421-422`). `[FLOATS]`

**What nothing at launch changes**, read at Chromium `155.0.8059.12` and at
`mozilla-firefox/firefox` `3bf8f468258c2181f455e23d4ffcd6acb8f4cdb1`, the base
revision of `firefox-1553`, with the session store and Juggler read out of
`firefox-1553` itself:

- **Chromium cookies**: the 30 s timer and the 512-operation batch are constants
  inside `BatchOperation` (`net/extras/sqlite/sqlite_persistent_cookie_store.cc:1234-1237`,
  the timer at `:1281-1291`). Only a flush reaches the store sooner, and
  `DeleteMatchingCookies` flushes even when nothing matched
  (`net/cookies/cookie_monster.cc:989`), which is why the DevTools call above
  works: `Storage.clearDataForOrigin` goes from
  `content/browser/devtools/protocol/storage_handler.cc:633` through
  `content/browser/storage_partition_impl.cc:3061` and
  `services/network/cookie_manager.cc:190` to `cookie_monster.cc:639-650`.
  *Read again 2026-12-25 @ 160.0.8195.19, by addition:* `Storage.clearDataForOrigin`
  now refuses an origin that is no valid URL or is opaque before it clears anything
  (`storage_handler.cc:626-650`); on a well-formed origin that holds nothing it still
  flushes, 2 of 2 kept at 0.5 and 1.3 s.
- **Chromium `localStorage`**: the switch fixes the delay at 1 s
  (`components/services/storage/dom_storage/storage_area_impl.cc:703-704`).
  Without it a commit waits for the larger of 5 s and two hourly limits, 60
  commits and the area's quota in bytes (`local_storage_impl.cc:48-59`,
  `storage_area_impl.cc:702-715`); the commit limiter allows the n-th commit no
  sooner than n minutes after the storage area was opened
  (`storage_area_impl.cc:36-46` and `:74`, `storage_area_impl.h:231-232`). An
  immediate commit happens when the origin's last page goes
  (`local_storage_impl.cc:124-130`, measured without the switch: 3 of 3 kept at
  0.33 s) or on a partition flush
  (`content/browser/storage_partition_impl.cc:3277-3283`), which no DevTools
  handler calls, by a search of `content/browser/devtools/protocol` on
  Chromium's `main` whose positive control was `ClearDataForOrigin`.
  `Storage.clearDataForOrigin` for `local_storage` commits only the area it
  clears (`local_storage_impl.cc:220-228`).
- **The Chromium session file**: `kSaveDelay`, 2500 ms
  (`components/sessions/core/command_storage_manager.cc:39`, the timer at
  `:320-330`).
- **Chromium Preferences**: 10 s (`base/files/important_file_writer.cc:46`),
  which `JsonPrefStore` takes as it is (`components/prefs/json_pref_store.cc:156-158`).
- **Chromium's Cache Storage index**: 20.05 s
  (`content/browser/cache_storage/cache_storage.cc:942`) and the simple cache's
  20 s (`net/disk_cache/simple/simple_index.cc:45`), both after the entries,
  which survived every kill.
- **Firefox `localStorage`**: `kFlushTimeoutMs`, a constant 5000
  (`dom/localstorage/ActorsParent.cpp:282`); the legacy implementation, which
  only `dom.storage.enable_unsupported_legacy_implementation` reaches
  (`modules/libpref/init/StaticPrefList.yaml:5431`), waits 5000 ms as well
  (`dom/storage/StorageDBThread.cpp:40`). The early flush is the datastore
  closing with the origin's last page (`ActorsParent.cpp:4051-4058` and
  `:5230-5236`): 2 of 3 kept at 0.50 and 0.57 s, and the third was killed with
  a 0-byte database beside its journal.
- **Firefox cookies** are written per change already
  (`netwerk/cookie/CookiePersistentStorage.cpp:725-760`). *Corrected 2026-12-26 @ Firefox
  162.0 (previously the sentence before this one, which holds for 156):* they are gathered
  for `network.cookie.db.flushIntervalMs`, 500 ms, and written as one transaction
  (`netwerk/cookie/CookieDBWriteQueue.cpp:132-154`). It is an ordinary preference, so a
  launch could set it lower; that was read and not tried.
- **Juggler** has no command that flushes storage or the session store: none
  of the 117 method and event names of its protocol in `firefox-1553` does.

**Costs.** Three runs per setting, each over a 60 s window opened 12 s after
launch. The page timer is a 50 ms interval, and its lag is how late it fires.

| Workload, browser | Setting | Write-call bytes | Store-file changes seen | Timer lag P99 |
|---|---|--:|---|---|
| Storage, Chromium | As launched, with the switch | 3.33 to 3.85 MB | `localStorage` 96 to 97 | 13.7 to 14.2 ms |
| Storage, Chromium | Without the switch | 2.67 to 3.18 MB | `localStorage` 2 to 3 | 14.0 to 14.7 ms |
| Storage, Chromium | As launched, with the DevTools cookie flush once a second | 4.77 to 5.29 MB | cookies 117 to 119, against 4; each call 6.1 to 9.8 ms | 13.2 to 13.5 ms |
| Storage, Firefox | Default, an idle delay of a day, 1000 or 0 | 17.7 to 18.1 MB in all 12 | the session file 4 at the default, 12 at 1000 or 0, 1.0 to 2.2 KB each | 2 to 25 ms |
| Form, Firefox | Default | 602 to 875 MB | the session file 4, about 1 KB each | 9 to 55 ms |
| Form, Firefox | 1000 | 806 to 873 MB | the session file 28 | 9 to 76 ms |
| Form, Firefox | 0 | 467 to 833 MB | the session file 29 to 31 | 6 to 109 ms |

The storage page writes `localStorage` every 100 ms over 20 keys of 1 KiB, a
cookie every second, an IndexedDB record every 2 s and a `pushState` every 5 s.
The form page holds 300 text fields that the driver fills through Playwright's
`fill` as fast as it answers, 2,026 to 4,209 fills a minute, while the page
scrolls every 50 ms. **Write-call bytes are not disk writes**: a job's counters
count a write to a pipe exactly as a write to a file
([job objects](../windows/job-objects.md)), and the form runs moved as much at
the default as with the levers, with reads of about the same size, while the
session file they wrote was about 1 KB. **What the Firefox setting costs on disk
is the session file times how often it is written**: under constant change,
about once every 2 s at 1000 or 0 and about every 15 s at the default. The
spread inside each Firefox form setting is wider than any difference between
them; another worktree's suite runs held the machine at a median 77% CPU during
them. A stall of 1.21 to 1.23 s showed up in 5 of the 6 Firefox storage runs at
the default interval and in none at 1000 or 0, and its cause is not
established. `[FLOATS]`

*Run again 2026-12-26 @ Chrome for Testing 160.0.8195.19 (`chromium-1259`) / Firefox 162.0
(`firefox-1588`) / `playwright-core` 1.67.0-alpha-2026-12-17, one run per setting, by addition.*
The storage page: Chromium 3.34 MB and 98 `localStorage` changes with the switch, 2.77 MB and 3
without it, P99 12.7 and 12.8 ms; with the cookie flush once a second 4.77 MB and 116 cookie
file changes. Firefox 19.2 MB at the default and 19.3 at 1000, the session file 4 and 12 times,
and no stall over 70 ms. The form page, filled five times a second and not flat out: 47.3 to
47.8 MB in all three settings and the session file 4, 32 and 30 times at the default, 1000 and
0. **What moved is the price of a flush**: *corrected 2026-12-26 (previously "each call 6.1 to
9.8 ms")* 101 ms a call, the mean of 54 calls in one run, and 27 and 49 ms for the two single
flushes of the day before, where October's twelve took 13 to 22 ms. The machine had other work
in both; whether Chromium or the machine made it dearer is not established. BrowserAI makes no
such call.

⚠️ **Not established:** what a large Firefox session costs on disk at 1000,
where the file is far larger than these; whether Playwright's synthesized input
counts as input to Firefox's idle detection, which on Windows is reset where
native input arrives (`widget/windows/nsWindow.cpp:4133` and `:6598-6606` for
the mouse) and which this rig never drove; why the forced idle run whose input
ended 11.5 s after launch wrote nothing within 40 s; whether Chromium with
`--hide-crash-restore-bubble` restores a page that crashes the browser itself on
every launch; what made the 1.2 s stalls; and anything about an operating-system
crash or a power loss, since every kill here ended processes and left the disk
cache to Windows. The forced idle cell has two runs without input, not three:
the four others had input from the person at the machine.

✅ **What became of the levers, 2026-10-04.** The maintainer took Chromium's
`--hide-crash-restore-bubble` onto every launch, *"Q376 a"*, with no crash-loop
guard; left Firefox's `browser.sessionstore.interval` and `.interval.idle` at their
defaults, *"Q377 e. Because combined with my D4.1 and D4.1 2 answer that would work
right?"*; and left Chromium's 30 s cookie commit as it is, *"30 sec. fits nicely in
the 1 min. we set under d4.1"*, which made that interval what every close's cap of a
minute is derived from. The intervals decide only for a browser that dies without a
clean close, and whether an agent's clicks keep Firefox out of its idle hour is in
[the not-established table](../not-established.md), read and not measured.

*Run again 2026-12-26 @ Firefox 162.0 (`firefox-1588`) / `playwright-core`
1.67.0-alpha-2026-12-17 / node v26.15.1, ten runs in nine cells, by addition.* The kills came
2.5 to 22 s after the write. Cookies, IndexedDB and Cache Storage were kept 10 of 10; what
moved for cookies lies
[below that age](#how-old-a-write-must-be-before-a-hard-kill-keeps-it----measured-2026-10-03).
`localStorage` was lost at 2.6, 3.7 and 3.7 s and kept from 5.4 s, the file complete 5.1 to
7.3 s after the write. The first session write after a restoring launch came 16.4 to 16.6 s
after the first navigation, 4 of 4, and the next one 16.0 to 16.3 s after the page's write:
the tabs were lost at 5.4 and 6.2 s and kept at 17.2 and 22.2 s. With both preferences at
1000 the first write came after 2.2 s, at 0 after 1.1 s, and two kills in a row at the default
brought back the first two tabs and not the one opened between them: the session file written
14.7 s after it did not hold it yet, as in two of October's three.

**The idle hour is real, and it was measured at its default**, which October could only force:
nobody had touched the machine for longer than either interval needs. Firefox was left running for 200 s, longer
than its `idleDelay` of 180 s, and then opened its first page and, 40 s later, two tabs. It
wrote no session file in the 60 s from that page to the kill, and the relaunch showed none of
them, 1 of 1. That
shows the pause and not its length, an hour. With `idleDelay` forced to 1 s it was the same, 2
of 2, and with both intervals at 1000 beside it the write came after 3.7 s and the tabs came
back, 1 of 1. The listener, the idle service and the two intervals read the same at
`e1faf9f52600`, the base of `firefox-1588`, and in its own `omni.ja`; the full interval after
a restoring launch is now at `SessionStore.sys.mjs:1864-1868`.

**Re-establish** with the rig: `chain.sh` runs plans through `orchestrate.ps1`,
one JSON line per run, and `table.py` prints the table above as `table.txt`;
`firstsave.py`, `cyclecheck.py`, `fxsess.py`, `summarize.py` and `formcost.py`
print the rest, as listed in [the evidence](../../docs/evidence/2026-10-03-durability/README.md).

### A headless Firefox that starts while Shift is held never finishes launching -- measured 2026-09-25

`[FLOATS]` Firefox **156.0** (`firefox-1549`, build 20260917210045) under
`playwright-core` **1.64.0-alpha-1789764292000** and node **v24.21.0** from the
payload, 341 launches between 2026-09-24T23:01Z and 2026-09-25T00:02Z
([evidence](../../docs/evidence/2026-09-25-firefox-safe-mode/README.md),
[rig](../../docs/probes/2026-09-25-firefox-safe-mode/README.md)).

**The Firefox launch that stops at 180 s is Firefox in safe mode.** On Windows a
Firefox browser process that starts while Shift is down, with Ctrl and Alt up,
enters safe mode unless `MOZ_DISABLE_SAFE_MODE_KEY` is set in its environment
(`IsSafeModeRequested`, `toolkit/xre/SafeMode.h`). The launcher process that
Playwright spawns skips that check and its child, the browser, makes it. In
safe mode `BrowserGlue._beforeUIStartup` opens the modal
`chrome://browser/content/safeMode.xhtml` before the first browser window
(`BrowserGlue.sys.mjs:395-407` in 1549's `browser/omni.ja`), and nothing there
checks for headless. So the first window never opens,
`browser-idle-startup-tasks-finished` never fires, juggler's startup promise
never resolves (`Juggler.js:48` and `:89-91`), `Browser.enable` waits on it
forever (`BrowserHandler.js:30-33`), and `launchPersistentContext` ends at
upstream's `DEFAULT_PLAYWRIGHT_LAUNCH_TIMEOUT`, 180 s. *"Juggler listening to
the pipe"* is still printed, because juggler registers its startup observer
later and observers run last-added-first, so the call log looks like any
launch.

| Arm, one launch at a time unless stated | Launches | Stuck | Launch p50 / p90 / max |
|---|--:|--:|---|
| No override: two smoke, 30 serial and the A/B control | 133 | **4** | 2,410 / 2,989 / 6,449 ms |
| of which the A/B control, interleaved launch by launch | 101 | 1 | 2,347 / 2,902 / 6,449 ms |
| `MOZ_DISABLE_SAFE_MODE_KEY=1`, the A/B treatment | 101 | **0** | 2,323 / 3,419 / 5,939 ms |
| Batches of three, no override | 30 | 0 | 3,774 / 4,989 / 6,340 ms |
| Batches of three and of six, `MOZ_DISABLE_SAFE_MODE_KEY=1` | 54 | 0 | 2,980 and 4,084 at p50 |
| `MOZ_SAFE_MODE_RESTART=1`, which forces the same state | 3 | **3** | - |
| `MOZ_SAFE_MODE_RESTART=1` and `MOZ_DISABLE_SAFE_MODE_KEY=1` | 2 | **2** | - |

**Every stuck browser read down to its content processes had one started with
`-safeMode`**: three of the four organic stalls (the fourth's capture stopped at
the browser process) and all five forced ones. **None of 287 healthy trees
had one.** Firefox hands that switch to a content process exactly when the
browser itself is in safe mode. A stuck profile stops at 21 files of about
850 KB at 30 s and at 25 files of 1,159,281 B at 180 s, with no `cert9.db`,
`key4.db` or `places.sqlite`; a healthy one has 56 to 64 files and 21.3 to
36.3 MB. The stuck browser is idle and not deadlocked: 0 ms of CPU over 2 s,
its main thread waiting on user input and answering `WM_NULL` at once.

⭐ **The override removes the keyboard trigger and only that.** 0 stalls in
155 launches with it, serial and batched. With both variables set the forced
arm still hung 2 of 2, which is what the source says: the variable gates the
key check, and `MOZ_SAFE_MODE_RESTART` and `-safe-mode` are separate entries to
the same state. **Stated with its limit:** the interleaved A/B alone is 1 in
101 against 0 in 101, which by itself is not significant, because the trigger
is the keyboard at an instant nobody recorded. The case rests on the
`-safeMode` signature, the forced reproduction and the source chain together.
The observed rate moved with time, 3 of the first 32 launches and then 1 of
the next 200, which fits a person typing nearby and proves nothing about it.

**What it is not, each measured:** contention (0 stalls in 30 launches in
batches of three without the override); memory (a commit limit on the launch's
own job fails FAST, in 3.6 to 13.1 s with *"Target page, context or browser has
been closed"*, and in one of the three runs with the browser exiting
`0xC0000005`); CPU starvation (a job held to 1% of the machine launched in
9.4 s, 2 of 2); and the stray sweep (all 20 sweeps in the two 2026-09-24 suite
windows that had this failure logged `terminated=0`, read in the product's own
log, which the batch does not keep).

*Added 2026-12-25 by addition:* and the `WM_SETTINGCHANGE` broadcast the install hooks
send. On 2026-09-24, before the cause was known, a script sent it to every top-level
window every 500 ms, 293 times in 300 s, while the four test classes that launch Firefox
ran eight times over: 112 of 112 arms passed and no launch got stuck. It is one
experiment. README's account of that day's gate has its result, and
[that session's ledger](../../docs/ledger/2026-09-24-development-session.md) has the rest.
The script is
`broadcaster.ps1` in [the rig](../../docs/probes/2026-09-25-firefox-safe-mode/README.md),
which says how it ran.

**A launch without a persistent profile should get past it, read in the
source and not measured here**: `firefox.launch()` passes `-silent`, which
resolves juggler's startup promise at once (`Juggler.js:83-87`).
`@playwright/mcp`, and so BrowserAI, uses the persistent path.

✅ *Added 2026-10-03 by addition: measured at two more builds.* At Firefox
**155.0** (`firefox-1543`) under `playwright-core` **1.63.0** and Firefox
**156.0** (`firefox-1553`) under **1.64.0-alpha-1790635538000**, on node
v26.7.0, the forced state hung the persistent launch at its 45 s timeout on both
(45,019 and 45,008 ms, one content process with `-safeMode` at 20 s), while
`launch()`, `newPage()` and `goto()` under the same forced state all worked on
both, in about 2.5 s with two `-safeMode` content processes. The unforced
persistent control launched in 1,598 and 1,924 ms
([evidence](../../docs/evidence/2026-10-03-upstream-reports/README.md),
`runs/ff-pw163` and `runs/ff-mcp083`). This is the reproduction filed as
[microsoft/playwright#43089](https://github.com/microsoft/playwright/issues/43089)
on 2026-10-03.

⚠️ **Not established:** who or what held Shift, because the keyboard was
deliberately not observed; what a HEADED launch does, which from the same
source is the Troubleshoot Mode dialog on the screen; and the 2026-09-22 row 38
stall, which stopped before *"Juggler listening"* and is earlier than safe mode
stops, so it stays unclassified. The fix decided on 2026-10-03 is Q312 b: the
variable in the child's environment, and a check that fails any suite run in
which a Firefox starts in safe mode. This entry records the measurement and not
the fix.

**Re-establish** with the rig: `run-batch.ps1` and `run-ab.ps1` launch headless
Firefox through the payload's `playwright-core`, each node and Firefox tree in a
`KILL_ON_JOB_CLOSE` job of its own, and write one `results.jsonl` row per launch;
`summary.py` prints the table above. **`-ForceEnv MOZ_SAFE_MODE_RESTART=1` is the
deterministic arm and the one to run first**: three of three stuck, no keyboard
involved. A newer Firefox that launches under it, or a `playwright-core` that
sets the variable itself, is the change to look for.

⚠️ *Added 2026-11-17 by addition:* **`playwright-core` 1.66.0-alpha-2026-11-09 sets the
variable itself**, the second change named above.
[microsoft/playwright#43178](https://github.com/microsoft/playwright/pull/43178), merged for
#43089, makes both Firefox launchers' `amendEnvironment` start from
`MOZ_DISABLE_SAFE_MODE_KEY: "1"` beneath the caller's own environment, read in the payload's
`coreBundle.js`; 1.64.0-alpha-1790635538000 has no such line. Measured the same day from the
environment block of the Firefox browser process, with the variable absent from node's own
environment, one launch each, headless: present under 1.66.0-alpha-2026-11-09 and Firefox
159.0, absent under 1.64.0-alpha-1790635538000 and Firefox 156.0 ([evidence](../../docs/evidence/2026-11-17-adopted-playwright/README.md)). So
`ChildEnvironment.Forced` now sets what Playwright sets. Whether BrowserAI's line goes is the
maintainer's to decide, because it is the second exception `AGENTS.md` names. ⚠️ *Decided
2026-11-17 by addition, the maintainer's 197 b, in his words verbatim: "197 b":* the line is
gone, `SafeModeKeyTests` reads the variable in the session's own Firefox, and the exception
is retired. The forced arm
was not run on Firefox 159, so the stall itself is unmeasured there; re-verification row 168
says what is owed. *Run 2026-12-25 @ Firefox 162.0 (`firefox-1588`) under `playwright-core`
1.67.0-alpha-2026-12-17, by addition:* the forced arm stalled 2 of 2, at 180,024 ms and at
45,066 ms under a 45 s limit, each with one `-safeMode` content process, and the launch
without it was up in 5,213 ms with none.

### A Firefox session resumed onto a page that can neither load nor come back from the cache waits out the 180 s launch -- measured 2026-10-13

`[FLOATS]` Firefox **156.0** (`firefox-1553`, build 20260927184314) under `playwright-core`
**1.64.0-alpha-1790635538000** and `@playwright/mcp` **0.0.83** on node **v24.21.0** from the
payload, driven through BrowserAI **2.0.1-alpha.0.1** published from `02ad1585`, with Chrome
for Testing **155.0.8059.12** (`chromium-1247`) beside it; `[MACHINE]` for every time. Three
measuring batches on 2026-10-13, one session at a time: twenty resumes between 05:43Z and
06:23Z, twelve between 11:38Z and 12:14Z and two between 12:15Z and 12:24Z; and eleven replays,
nine between 06:31Z and 06:47Z and two between 12:24Z and 12:28Z
([evidence](../../docs/evidence/2026-10-13-restore-stall/README.md),
[rig](../../docs/probes/2026-10-13-restore-stall/README.md)). The maintainer's 125 b of
2026-10-12, in his words verbatim, *"125 your recommendation"*, which opened
[the hazard row](../../HAZARDS.md) from two sightings of that day.

**Every Firefox resume onto a page served with `Cache-Control: no-store` after its server had
ended waited out Playwright's 180 s, 14 of 14 over the three batches, and every other resume
started in about a second, 0 of 20.** The first browser call after BrowserAI's own idle close
and `browserai_resume` was answered with *"TimeoutError: async initializeServer: Timeout
180000ms exceeded."* after 180,013 to 180,030 ms, and its call log ended, 14 of 14 and as both
sightings of 2026-10-12 did, on Firefox's jump list failing to fetch a favicon for that page:

| Arm, interleaved with the others of its batch | Batch | Resumes | Waited out 180 s | First start, min / median / max |
|---|---|--:|--:|---|
| Firefox, the dashboard's page, its server ended | first | 5 | 5 | 180,013 / 180,014 / 180,015 ms |
| Firefox, the same page, its server still answering | first | 5 | 0 | 960 / 984 / 1,056 ms |
| Firefox, the same page with none of the dashboard's headers, its server ended | first | 5 | 0 | 944 / 948 / 1,013 ms |
| Chromium, the dashboard's page, its server ended | first | 5 | 0 | 370 / 412 / 484 ms |
| Firefox, the same page with the dashboard's `Cache-Control: no-store` and no other header, its server ended | second | 5 | 5 | 180,015 / 180,017 / 180,030 ms |
| Firefox, the same page with every dashboard header but `Cache-Control`, its server ended | second | 5 | 0 | 961 / 1,057 / 1,192 ms |
| Firefox, the dashboard's page, its server ended, resumed again after the stall | second and third | 4 | 4 | 180,013 / 180,015.5 / 180,017 ms |

Within the first batch each other arm against the first, and within the second the arm with
`no-store` against the arm without it, Fisher's exact two-sided p = 0.0079; an arm of 5 of 5
has the exact 95% interval 0.48 to 1.00, and one of 0 of 5 has 0.00 to 0.52.

**What tells them apart is whether the restored page can come up at all, and the second batch
puts that on the cache alone.** With its server answering Firefox restored the page from it;
served with no `Cache-Control` of its own, the page came back out of Firefox's cache with its
server gone, its title, script and clock included; and Chromium showed its own error page,
`chrome-error://chromewebdata/`, and started. The dashboard answers with `Cache-Control:
no-store`, so with its server gone Firefox had only its error page to show. Served with that
one header the page waited out 180 s 5 of 5, and served with every other header the dashboard
sends, `Content-Security-Policy` and `Cross-Origin-Opener-Policy` among them, it came back from
the cache 5 of 5, its clock running and its event stream unanswered.

**Where it waits, read in Playwright's protocol log and in Firefox's own.** Replayed through
the payload's own `@playwright/mcp` child, with the config BrowserAI wrote for the stalled
resume and a copy of the profile taken before it, three of three stalled again (180,014 to
180,016 ms), and three of three started in 1,042 to 1,112 ms once the same address answered
again. In the stalled ones juggler attached the page, the restored tab's navigation was
aborted with `NS_ERROR_CONNECTION_REFUSED` about 1.8 s later, juggler sent `Page.ready`, the
error page's navigation committed under the page's own address and `DOMContentLoaded`
arrived, and no `Page.eventFired` with `load` came in the 180 s after it. Firefox's `DocLoader`
log shows the error page, `about:neterror?e=connectionFailure`, finishing with 0 active URLs
78 ms after the failure, and its session store's own log shows the restore finished.
Playwright's persistent launch ends in `loadDefaultContextAsIs`, which waits for its first
page's main frame to report `load`, and since BrowserAI drops Playwright's own blank page
(`BrowserConfiguration.DefaultPageArgument`) the restored tab is that first page.

**What it is not.** Safe mode: none of the fourteen stalled browsers had a content process
started with `-safeMode`; each had six content processes, and its browser process used 0.97 to
2.97 s of processor time in the 180 s; thirteen of the fourteen profiles stopped growing 65 s
into the call, at 83 or 84 files, and the fourteenth changed last at 150 s. Nor BrowserAI: the
replays stalled without it.

**What the next call meets, and the resume it asks for.** Each of the eight stalls the rig
followed with a second call had that call answered in 43 to 134 ms with *"The browser server
for '...' ended while 'browser_snapshot' was running ... Call browserai_resume on that
directory to start a new browser server"*, and BrowserAI's background recorded the
`@playwright/mcp` child as ended with exit code 0, 8 of 8. Resumed at once, as that answer
asks, three of four were refused in 528 to 694 ms with *"The Firefox profile at '...' is held
open by another process, so no browser was started and nothing was changed"*; the two refusals
that named the holder named a Firefox, which Windows describes as *'Nightly'*, started 36 ms
after the second call was sent, and the census of the step's job, read every five seconds, saw
neither. Asked again five seconds after a refusal, or at once where there was none, both
sessions of the third batch resumed, and the first call after it was answered in 1,733 and
1,479 ms with one tab, `about:blank`: the stall did not come back, and the page did not either.

**What the restore options change, replayed on one stalled profile.** Keeping Playwright's
own blank page, `about:blank` taken out of `ignoreDefaultArgs`, started in 1,070 ms, with the
restored tab beside the blank one in the session Firefox saved. Switching the restore off, or
making it lazy, through `firefoxUserPrefs` stalled as before, 180,014 ms each: Playwright
hands those preferences to the juggler Firefox in `Browser.enable` (the delivery
[the resurrection article](../chromium/resurrection.md) measured on 2026-08-16), and the
restore went ahead on the value the last launch had left in the profile's `prefs.js`,
`browser.sessionstore.resume_session_once` true, although `Browser.enable` was sent 0.7 s
before the restored tab was attached. Written into the copy of the profile as a `user.js`,
which Firefox reads as it starts, the same switch, `browser.sessionstore.resume_session_once`
false, started in 1,143 ms on `about:blank`, its `load` in the same millisecond as its
`Page.ready`. The lazy restore written the same way,
`browser.sessionstore.restore_on_demand` and `browser.sessionstore.restore_tabs_lazily` true,
stalled as before, 180,018 ms: the one tab was the selected one, which a lazy restore loads at
once, and it went to the dead address, failed with `NS_ERROR_CONNECTION_REFUSED` and committed
the error page under it with no `load`.

⚠️ **Not established:** a page on another host that cannot be reached, which the rig did not
try; a session with more than one tab; the sightings' ten minutes of idle time, which the rig
shortened to one (the close is the same path); a window; what started the Firefox that held
the profile after a stall; whether a `user.js` keeps the restore off across later launches,
which one replay cannot show; and why juggler reports no `load` for that error page, which is
juggler's own code and was not read further.

**Re-establish** with the rig: `run.ps1 -Stage measure -Name <batch>` under the suite's lock
and `summarize.mjs` over the batch, with `-Arms ff-dead-nostore,ff-dead-cacheable,ff-dead-again:2`
for the second batch's arms and `-Arms ff-dead-again-wait -Rounds 2` for the third's; then
`run.ps1 -Stage replay -From <batch>` for where a stall waits, with `-Variants` naming the
restore options to replay. A Firefox build whose juggler reports `load` for a restored error
page, or a `playwright-core` whose persistent launch stops waiting for its first page's
`load`, is the change to look for: the `ff-dead` arm then starts.

⚠️ *Added 2026-10-13 by addition*, the maintainer's 161 of that day, in his words verbatim,
*"161 your recommendation"*: a Firefox session keeps Playwright's blank page since that day,
so the blank page is the first page the persistent launch waits for, and the resume closes it
once a reopened tab is up. What that measured is
[the entry below](#a-firefox-sessions-restore-with-playwrights-blank-page-kept-starts-in-about-a-second-and-closing-the-blank-page-once-a-reopened-tab-is-up-breaks-nothing----measured-2026-10-13).
The missing `load` itself was reproduced the same day with no restore and no launch option at
all, juggler's two paths were read, and it was reported to Playwright:
[the entry after it](#firefox-reports-no-load-for-its-network-error-page-with-every-launch-option-at-its-default----measured-2026-10-13).

### A Firefox session's restore with Playwright's blank page kept starts in about a second, and closing the blank page once a reopened tab is up breaks nothing -- measured 2026-10-13

`[FLOATS]` Firefox **156.0** (`firefox-1553`) under `playwright-core`
**1.64.0-alpha-1790635538000** and `@playwright/mcp` **0.0.83** on node **v24.21.0** from the
payload, the payload's own child started the way the restore-stall rig's replays start it,
with BrowserAI's Firefox config of 2026-10-13 and the one change of 161: nothing in
`ignoreDefaultArgs`, so Playwright's blank page is kept; `[MACHINE]` for every time. One
batch, 15:31:48Z to 15:49:52Z on 2026-10-13: five arms, three rounds with the arms interleaved
in each, and two resumes in each repetition, each with a new child on the same profile, 30
resumes ([evidence](../../docs/evidence/2026-10-13-blank-page/README.md),
[rig](../../docs/probes/2026-10-13-blank-page/README.md)). The maintainer's 161 of 2026-10-13,
in his words verbatim, *"161 your recommendation"*, whose recommendation asked for this
measurement before a resume closes the blank page.

**Every resume started in about a second, the stall of the entry above included, and closing
the blank page once a reopened tab was up broke nothing, 27 of 27.**

| Arm | The first run | Resumes | Launch, min / max | The child's first list | The reopened pages listed |
|---|---|--:|---|---|---|
| `one-dead` | one page, `no-store`, its server ended before the resumes | 6 | 1,163 / 1,434 ms | the blank page alone | 1,553 to 1,818 ms after the launch answered, titled *"Problem loading page"* |
| `one-alive` | the same page, its server answering | 6 | 1,120 / 1,338 ms | the blank page, then the page | with the launch |
| `three-mixed` | three such pages, the first in the blank page's tab and two in tabs of their own, the first one's server ended | 6 | 1,641 / 1,895 ms | the blank page, then the two live pages | the live pages with the launch, the dead one 1,563 to 1,577 ms after it |
| `none` | the browser started and closed, no page | 6 | 1,088 / 1,370 ms | the blank page twice, the one Firefox saved and the new one | - |
| `fresh` | none, so the profile holds no session file | 6 | 1,128 / 2,376 ms | the blank page alone at the first resume, twice at the second | - |

**Which tab Firefox selects.** In all 18 restores with a reopened page, Firefox's
`sessionstore-backups/recovery.jsonlz4`, read once Firefox had written it after the launch,
held the blank page as the last tab of the first window and its selected one; each page the
first run opened with `browser_tabs` `new` was a window of its own, with its one tab selected.
In the 9 with two blank pages the second was the selected one. The child listed the blank page
first in every first list, 30 of 30: it lists a tab once its page has come up, and the blank
page comes up first.

**What closing it does.** `browser_tabs` `select` on the first reopened tab and then `close`
on the blank page answered without an error 27 of 27, the three first resumes of `fresh`
having nothing to close; in `three-mixed` the two took 47 to 72 ms together. The current tab
then read `document.visibilityState` `visible` 30 of 30, `browser_snapshot` answered 30 of
30, the session Firefox saved at the next clean close held the reopened tabs without the blank
page, and the second resume of every repetition met the first one's tabs, 15 of 15.

**Telling a tab on Firefox's error page.** The dead tab's `document.documentURI` was
`about:neterror?e=connectionFailure&u=...` in all 12 of its resumes, under the tab's own
address, and every live tab's was its own address. One `browser_run_code_unsafe` call that
read every tab at once took 506 to 522 ms for one tab or three, once 1,248 ms; the two other
tabs of `three-mixed`, each made current and read with `browser_evaluate` one at a time, took
523 to 541 ms each. ⚠️ *Added 2026-10-13 by addition, on a reading of the texts of 161 that
day:* the resume marks a tab only when the page's `e=` is `connectionFailure`, the code
measured here, or `netTimeout`, `netReset`, `netInterrupt` or `dnsNotFound`, which also mean
the address gave no answer (`FirefoxRestore.NothingAnswered`). In Firefox's
`docshell/base/nsDocShell.cpp`, read on its main branch that day and not in `firefox-1553`,
the same page serves a redirect loop, a server error and a failed TLS handshake, none of them
measured here, and those tabs are listed without the mark.

**What BrowserAI does with it**, since 2026-10-13: the resume of a Firefox session starts its
browser, lists the tabs every 250 ms until the list has held for 3 s, closes the blank page once
a reopened tab is listed, and reads every tab's document URI in one call;
`SessionTimes.FirefoxRestorePoll`, `FirefoxRestoreQuiet` and `FirefoxRestoreWait` in
[the numbers index](../numbers.md). A session's live pages come up with the launch and a dead
one about 1.6 to 1.8 s after it, so the time the list must hold has to outlast that gap:
derived from the listing times, and not run, a 1 s span would have answered before the dead
tab in all six `three-mixed` resumes. ⚠️ *Added 2026-10-13 by addition, measured that day*:
under the suite's full run, the PowerShell half of the gate at `f4778400`, the commit charge at
88 to 89%, the real-Firefox arm's resume of the `one-dead` case had no reopened tab 10 s after
the browser's start, 1 of 1, the start's own log line reading *"started its browser in
00:00:10.1579153: the child listed 1 tab(s) last"*, and the resume answered that nothing had
come up. The wait has counted from the first list's answer, with the browser up, since then,
so a slow launch no longer eats it.

⚠️ **Not established:** a machine slower than this one, on which a dead tab comes up more than
3 s after the last change and is left out of the resume's answer, the open edge of
`SessionTimes.FirefoxRestoreQuiet`; a restored page on another host; a window; a session of
more than three tabs; and a blank page that is not the first tab the child lists, which the
batch never produced and the resume leaves open.

*Run again 2026-12-25 and 2026-12-26 @ Firefox 162.0 (`firefox-1588`) / `@playwright/mcp`
0.0.88 / playwright-core 1.67.0-alpha-2026-12-17 / node v26.15.1, by addition.* The five arms
once and `none` and `fresh` again, 16 resumes. 15 started, with the blank page first and
current in every first list, Firefox's selected tab in 6 of 6 restores with a page and the
second of two blank pages otherwise; closing it answered without an error 13 of 13, and a
dead tab was listed 1.15 to 1.44 s after the launch answered, on
`about:neterror?e=connectionFailure`, 4 of 4. The launches took 1,488 to 3,028 ms in the six
of 05:15Z, and 2,317 to 32,972 ms in the nine taken at midnight at 94 to 100% CPU. **One
start timed out**, the second resume of `none` at midnight, after 180,031 ms: Firefox wrote
*"Juggler listening to the pipe"* 177 s after its launch, and the process sampler beside it
has a hole of 169.9 s, so the machine was not running programs then. It carries no sign of
safe mode, and it is the point at which the 2026-09-22 launch in
[the open questions](../not-established.md) stopped.

*Added later on 2026-12-26 by addition:* **one `browser_tabs` answer can hold two tab lists, and
a tab in it can have no address.** Read in `coreBundle.js` at `playwright-core`
1.67.0-alpha-2026-12-17: the tool reads every tab and writes the list under `### Result`; the
answer is then built, which reads every tab again and, when the title, the address or another
part of one's header changed in between and there is not exactly one tab, adds the new list under
`### Open tabs`. A page counts as a tab from the moment it exists, and its address is empty until
it shows something. Met once, in a full run that day, by a resume of a real Firefox: *Result* held
the blank page alone, *Open tabs* the blank page and `- 1: []()`.

**Re-establish** with the rig: `run.ps1 -Stage blank -Name <batch>` under the suite's lock and
`summarize.mjs` over the batch, whose tables are the ones above.

### Firefox reports no `load` for its network error page, with every launch option at its default -- measured 2026-10-13

`[FLOATS]` Firefox **156.0** (`firefox-1553`) and Chrome for Testing **155.0.8059.12**
(`chromium-1247`) under `playwright-core` **1.64.0-alpha-1790635538000** alone, on node
**v24.21.0** from the payload; `[MACHINE]` for every time. Three batches of the blank-page rig
on 2026-10-13: `repro`, 15:49:52Z to 15:50:50Z, `navigate`, 15:52:02Z to 15:52:24Z, and
`issue`, 16:02:21Z to 16:03:24Z ([evidence](../../docs/evidence/2026-10-13-blank-page/README.md),
[rig](../../docs/probes/2026-10-13-blank-page/README.md)). The maintainer's 161 d of that day,
which reports the stall to Playwright: [microsoft/playwright#43341](https://github.com/microsoft/playwright/issues/43341),
opened 2026-10-13T16:11:51Z.

**A page on a live address that navigates itself to one nothing answers on commits Firefox's
error page under that address, and `waitForLoadState('load')` then waits out its timeout,
15,001 ms; in Chromium the page commits `chrome-error://chromewebdata/` and `load` arrives in
36 ms.** Nothing in the launch options is changed, so this is the missing `load` of the
restore-stall entry above without a restore and without `ignoreDefaultArgs`. A `goto` to such
an address does not show it: the goto fails with `NS_ERROR_CONNECTION_REFUSED`
(`net::ERR_CONNECTION_REFUSED` in Chromium), the page stays on `about:blank` and `load`
resolves at once, in both browsers.

**The persistent launch, through `playwright-core` alone**, a profile given one page served
with `Cache-Control: no-store`, closed, and launched again with
`browser.sessionstore.resume_session_once` in `firefoxUserPrefs` and a 30 s timeout:

| Variant | Outcome |
|---|---|
| `about:blank` in `ignoreDefaultArgs`, the page's server ended | `Timeout 30000ms exceeded.` after 30,003 ms |
| Playwright's blank page kept, the server ended | launched in 1,067 ms, on the blank page |
| `about:blank` left out, the server still answering | launched in 1,124 ms, on the page |
| `about:blank` left out, the page cacheable, the server ended | launched in 1,080 ms, on the page out of Firefox's cache |

**The two scripts the report carries, run as written**, from a folder whose `node_modules`
re-exports the payload's `playwright-core`: `repro.mjs` printed *"page.waitForLoadState: Timeout
15000ms exceeded."* and a `document.documentURI` of `about:neterror?e=connectionFailure&u=...`;
`restore.mjs` printed *"browserType.launchPersistentContext: Timeout 30000ms exceeded. (after
30001 ms)"*; and `repro.mjs` with Chromium, launched with `channel: 'chromium'` because the
scratch root holds no headless shell, printed *"load after 31 ms"* on
`chrome-error://chromewebdata/`.

**Where it waits, read on 2026-10-13.** In juggler on Playwright's main at `6284a53`,
`FrameTree.onStateChange` calls `forcePageReady()` when a main-frame navigation stops with an
error, which is the `Page.ready` the protocol log shows, and `PageAgent._onNavigationAborted`
emits `DOMContentLoaded` and `load` through `_emitAllEvents` for a subframe whose first
navigation was aborted, and not for the main frame; the roll to `r1559` of 2026-10-09, the
only change to either file since `r1553`, touched neither path. In the payload's
`coreBundle.js`, `loadDefaultContextAsIs` waits for the main frame of
`possiblyUninitializedPages()[0]` to reach `load`.

⚠️ **Not established:** why Firefox's error page never fires a `load` that juggler forwards,
when its `DOMContentLoaded` does arrive, which is juggler's or Firefox's own code and was not
read further; an address on another host; a headed browser; and Chromium's headless shell.

**Re-establish** with the rig: `run.ps1 -Stage repro`, `-Stage navigate` and `-Stage issue`
under the suite's lock, each with a new `-Name`, and `summarize.mjs` over each batch. The
change to look for is #43341 fixed in a `playwright-core` the payload pins, or in a Firefox
build it brings: the `repro` stage's first variant and the `issue` stage's `restore.mjs` then
launch, and the `navigate` stage's Firefox row resolves. That is the day 161's blank page can
go again, [re-verification](../re-verification.md) row 222.

⚠️ *Re-measured 2026-11-17 by addition, on the maintainer's 178 b:* **unchanged on the payload
of `@playwright/mcp` 0.0.85**, `playwright-core` 1.66.0-alpha-2026-11-09 with Firefox 159.0
(`firefox-1573`) and Chrome for Testing 158.0.8127.18. The `issue`, `navigate` and `repro`
stages gave what they gave above: `repro.mjs` timed out waiting for `load` on
`about:neterror`, `restore.mjs` after 30,015 ms, the page that navigates itself waited out
15,013 ms, Chromium's `load` came after 32 and 59 ms, and the restore with the blank page left
out and its server ended timed out at 30,004 ms where with the blank page kept it launched in
1,863 ms ([evidence](../../docs/evidence/2026-11-17-adopted-playwright/README.md)). **#43341 was closed as not planned** on 2026-10-13 at
20:50:01Z by `yury-s`, in his words verbatim:

> We're treating this as browser-specific behaviour. When a navigation fails, `goto`,
> `waitForURL` and `reload` already throw `NS_ERROR_CONNECTION_REFUSED` right away, and
> `page.on('requestfailed')` fires for the navigation request with the same error, so the
> failure can be detected without waiting for `load`. Only a bare `waitForLoadState('load')`
> waits out its timeout. WebKit doesn't show an error page at all and stays on the previous
> page.
>
> The launch hang needs session restore (`browser.sessionstore.resume_session_once`) together
> with removing `about:blank` through `ignoreDefaultArgs`. Custom launch arguments/options like
> that aren't supported (see #42093); with the default arguments, the persistent launch works.
> Closing.

The contributor's change to juggler,
[microsoft/playwright#43345](https://github.com/microsoft/playwright/pull/43345), was closed
unmerged. So nothing upstream is going to take this wait away, and 161's blank page stays in
a Firefox launch.

### What a server's start costs before its first answer -- measured 2026-10-04

`[FLOATS]` on the payload, `@playwright/mcp` **0.0.83** with `playwright-core`
**1.64.0-alpha-1790635538000** and node **v24.21.0**; `[MACHINE]` for every time.
BrowserAI **1.1.1-alpha.0.192** published from `1ee00ec0`, Windows 11 Pro 10.0.26300.
Taken 2026-10-04 between 00:26Z and 02:07Z. Everything it was read from:
[`docs/evidence/2026-10-04-startup-measure`](../../docs/evidence/2026-10-04-startup-measure/README.md),
`part3/` and `q369/fieldstarts.out`. It is what the first turn and the one-binary
design's relay rest on: **where the time goes between a client starting a server and
the server's first answer.**

| Part of the start | Time |
|---|---|
| BrowserAI's own work before it starts Playwright | 36 to 63 ms, 9 warm starts |
| Playwright's own start, `node` with `@playwright/mcp` | 350 to 520 ms with a warm disk cache; 1.08 to 1.6 s with a cold one |

**The same, read off this machine's real installs**: BrowserAI's process logs of
1.0.0 and 1.1.0 from 2026-09-15 to 2026-10-04, 25 files, each start's time from its
"started" record to its "serving" record. 681 installed starts, 673 of them with a
serving record (391 of 1.0.0 and 290 of 1.1.0):

| Over | Starts | Share |
|---|--:|--:|
| 1.0 s | 200 of 673 | 29.7% |
| 1.3 s | 137 of 673 | 20.4% |
| 2.0 s | 60 of 673 | 8.9% |
| 5.0 s | 13 of 673 | 1.9% |

Median **0.453 s**, p90 **1.864 s**, p99 5.797 s, max 8.608 s. These are lower
bounds on what a client waits, because the client's clock starts a little before
BrowserAI logs "started". Set against the first-turn waits measured the same day in
[the protocol article](../mcp/protocol.md), about 1.3 s in Codex and 2 s in Claude
Code as BrowserAI is registered, one start in five would have missed Codex's first
turn and one in eleven Claude Code's.

**The real product's answers, timed from the client's side:**

| Case | `initialize` answered | `tools/list` answered | `codex exec`'s first turn has the tools |
|---|---|---|---|
| A front, the session host already running | 84 to 90 ms, 5 runs | 93 to 100 ms | 6 of 6 |
| A front with no host and no coordinator: the front runs the logon task, which starts the coordinator, which starts the host | 606 to 710 ms, 5 runs | 614 to 727 ms | 5 of 6; the miss took about 2.0 s, because Playwright's `node` needed 1.3 s cold |
| Not installed, serving in-process | 461 to 653 ms warm, and 2,003 ms on the first run, 5 runs | 10 ms later | 6 of 6, warm |

**And a coordinator with nothing to do stops at once**: "The coordinator stops: no
newer package is staged, no tab is open and no session host runs", 5 of 5, within
1 ms, so every cold front of option c went through the Task Scheduler. The
coordinator held its pipe 79 to 103 ms after the front started, 10 of 11 runs and
303 ms once, and the front logged that the host came up 475 to 619 ms after it asked.

*Added 2026-12-25 @ BrowserAI 2.0.1-alpha.0.177 at `79f23a48` / `@playwright/mcp`
0.0.88 / node v26.15.1, by addition:* **a start no longer starts Playwright**, since the
relay answers the tool list from the binary and the background serves the sessions. Ten
warm starts beside a running background answered `initialize` in 65 to 139 ms and
`tools/list` 4 to 5 ms later. Playwright's own start moved to the call that opens a
session: 4,702 and 2,543 ms for the first two of a sitting and 613 and 576 ms for the
next two, where the child alone answered in 387 to 422 ms in five starts and 631 to 886
ms in the five after them. The installed 2.0.0 logs no "serving" record; from "started"
to "connected to the background" seven in ten of about 1,200 starts took a median of
0.019 s, p90 0.167 s, p99 3.486 s and at most 11.459 s, 4.3% over 1 s and 0.2% over 5 s.
The others logged no connection, most of them the first of the two starts Codex makes
([kb](../mcp/protocol.md#codex-opens-with-serverdiscover-too-and-starts-a-refusing-server-twice----measured-2026-12-25)).

**Re-establish it** with the batch's `rig/part3.js.txt` and `rig/fieldstarts.py.txt`,
the second read-only over the installed BrowserAI's process logs; compare against
`part3/` and `q369/fieldstarts.out`.

### From the sign-in task to the first answered call -- measured 2026-12-26

`[FLOATS]` on codex-cli **0.180.0-alpha.5.1** and on the payload, `@playwright/mcp` **0.0.88**
with Chrome for Testing 160.0.8195.19; `[MACHINE]` for every time. BrowserAI
**2.0.1-alpha.0.185**, whose product sources are those of `79f23a48`, installed from the suite's
own pack, on Windows 11 Pro 10.0.26300. Taken 2026-12-26 from 07:04:44Z to 07:06:29Z, eight runs
of each part. Everything it was read from:
[`docs/evidence/2026-12-26-sign-in-to-first-call`](../../docs/evidence/2026-12-26-sign-in-to-first-call/README.md).
**The machine was in use**: 22 to 51 % of its processor time in the first two parts and 39 to
94 % in Codex's, with 15.4 to 17.5 GB of memory to hand out. **This build does not
lower its own priority**; the build that does was measured three hours later, at the end of this
entry.

**A server that starts at the same moment as the background**, which is a sign-in that reopens
an editor. All but the first two rows count from the moment the sign-in task was asked for; the
task was run by hand, so a sign-in's own load is not in it:

| | Minimum | Median | Maximum |
|---|--:|--:|--:|
| No background at all: `initialize` answered, from the server's own creation | 70.5 ms | 75.3 ms | 83.3 ms |
| No background at all: `tools/list` answered, from the same | 73.3 ms | 78.5 ms | 86.4 ms |
| The background's process is created | 49.2 ms | 54.8 ms | 89.1 ms |
| `initialize` answered | 72.7 ms | 77.2 ms | 78.9 ms |
| The first call sent | 76.9 ms | 81.3 ms | 83.5 ms |
| The background serves its pipe | 130.5 ms | 137.6 ms | 175.8 ms |
| The relay is connected to it | 595.9 ms | 598.1 ms | 605.3 ms |
| The first call, `browserai_list`, answered | 600.9 ms | 603.7 ms | 610.6 ms |
| The first session open | 931.9 ms | 979.5 ms | 1,144.3 ms |
| The first page loaded | 1,440.5 ms | 1,593.0 ms | 3,104.6 ms |

**Most of the first call's wait is the relay's pause between two looks, and not the
background's start.** The pipe was served 421.8 to 472.2 ms before the relay connected, median
459.9 ms. A call that arrives while there is no background puts the relay's next look
`RelayConstants.LookWhileHolding` ahead, 500 ms, a number chosen on 2026-10-08 as about one
start through the Task Scheduler, which had been measured at 514 to 674 ms for the design before
this one. A start takes about a quarter of that now.

**Every Codex thread had BrowserAI's tools in its first model request, 24 of 24**, all 72 of
them: eight with no background, eight with one that was up and eight with the task run in the
same moment. Counted from the start of the server that makes the thread's calls, the request
went out in two groups:

| | Minimum | Median | Maximum |
|---|--:|--:|--:|
| 16 runs | 171.4 ms | 186.6 ms | 320.4 ms |
| 8 runs in a row, the last four with no background and the first four with one | 1,681.8 ms | 2,339.7 ms | 2,978.8 ms |

In the eight slow runs everything around the request was slow: Codex needed 1.0 to 2.5 s to
start its first server, against 0.3 to 0.8 s, and timed its call to BrowserAI at 0.21 to
0.39 s, against 0.014 to 0.023 s. BrowserAI's own start was not: 69 to 83 ms to its first
log line, against 68 to 92 ms. **What slowed that minute is not established**; the
processor was in use for 39 to 52 % of it, less than in most of the fast runs.

**`codex exec` starts its server twice**, 24 of 24 runs by BrowserAI's own log, 95 to 631 ms
apart, median 114.5 ms. Wherever there was a background, the later of the two is the one that
connected to it.

**The control, in which the tools are missing**: against a server that answers nothing for 40 s,
the same Codex sent its first request with none of its tools, with
`startup_timeout_sec = 600` as without it. Claude Code 2.1.358 left the tool out as well by
default, and with `MCP_TIMEOUT=600000` its first request waited and carried it. One run each.

**What it means for Codex's one-second grace**: the relay has answered the tool list within
90 ms of its creation, background or not, so more than nine tenths of the second are left. How
long the grace is at 0.180 was not measured; one second is what 0.155 and 0.160 gave. The
design before this one took 614 to 727 ms to the same answer when it started cold
([above](#what-a-servers-start-costs-before-its-first-answer----measured-2026-10-04)).

**Re-establish it** with
[the rig](../../docs/probes/2026-12-26-sign-in-to-first-call/README.md), which prints every
spread above but three rows: when the pipe was served, when the relay connected and the time
between Codex's two servers come out of the install's log, with the batch's
`derived/figures.py.txt`, written for eight runs.

✅ **Run again the same day, 10:02:15Z to 10:03:15Z, on the build that runs at Below Normal, looks
every 100 ms while it holds a call and answers Codex at the revision it opens with**, BrowserAI
2.0.1-alpha.0.290 at `b6af71b1`, eight runs of each part, everything else the same:

| | Minimum | Median | Maximum | The median before |
|---|--:|--:|--:|--:|
| No background at all: `tools/list` answered | 61.1 ms | 68.7 ms | 72.9 ms | 78.5 ms |
| The background serves its pipe | 117.1 ms | 123.0 ms | 136.1 ms | 137.6 ms |
| From there until the relay is connected | 61.9 ms | 68.6 ms | 77.8 ms | 459.9 ms |
| The first call, `browserai_list`, answered | 188.5 ms | 195.3 ms | 209.2 ms | 603.7 ms |
| The first session open | 575.0 ms | 600.8 ms | 2,320.3 ms | 979.5 ms |
| The first page loaded | 1,067.1 ms | 1,120.4 ms | 2,818.5 ms | 1,593.0 ms |
| Codex's first request, from the start of its server | 124.3 ms | 137.6 ms | 303.9 ms | two groups |

**The first call after a sign-in is answered in a third of the time**, and what went is the pause
between two looks. Every Codex thread had all 72 tools in its first request again, 24 of 24, and
**`codex exec` started its server once**, 24 of 24. **What the low priority costs cannot be read off
these two runs**: the machine was quieter in the second, 10 to 32 % of its processor time in use, and
in a quiet minute a lower class gives way to nobody. Three of the eight first sessions took 1.1 to
2.3 s to open, the five others 0.58 to 0.60 s; what those three waited for was not looked for.

## Firefox against Chromium: the standing cost ratios

✅ **Run again 2026-12-26 at chromium 1259 (160.0.8195.19) and firefox 1588 (162.0), through
BrowserAI 2.0.1-alpha.0.177 with the payload of `@playwright/mcp` 0.0.88: 1.28× RAM, 4.06×
first navigate, 4.40× profile disk.** *Corrected 2026-12-26 (previously "**1.18× RAM, 3.57×
first navigate, 2.76× profile disk**"), which clears the mark owed since 2026-11-17.* Twelve
rounds per family in three sittings within half an hour, the families alternating, headless, and
every round loaded the page. The processor was at 35 to 88 % through the rounds.

| Axis | Chromium 1259 (12 rounds) | Firefox 1588 (12 rounds) | Firefox : Chromium |
|---|---:|---:|---:|
| Resident set, whole browser tree | **464.1** MB (456.8-475.8) | **595.8** MB (578.6-599.0) | **1.28×** |
| First navigate, cold -- includes the launch | **952.5** ms (791-3,727) | **3,863** ms (2,952-5,832) | **4.06×** |
| Second navigate, browser already up | **57.5** ms (40-140) | **80** ms (64-187) | **1.39×** |
| Profile directory on disk, after 30 s (6 rounds) | **8,471,417 B** (164.5 files) | **37,238,906.5 B** (59.5 files) | **4.40×** |
| Processes under the browsers root | 8 in eight rounds, 9 in four | 6 every round | **0.75×** |

**The profile ratio moved because Chromium's profile shrank**, from 13.2 MB in 179 files on
2026-10-03 to 8.5 MB in 164 to 168, while Firefox's grew by 2 %. Which Chromium change did it was
not looked for. Chromium's resident set fell too, by 7 %, and Firefox's rose by 1 %.

⚠️ **The first navigate is a reading of the machine as well.** The first sitting, six rounds a
family, read 952.5 against 5,091.5 ms, **5.35×**; the two after it, three rounds a family each, read
931.5 against 3,318.5 ms together, **3.56×**, which is the 3.57× of 2026-10-03. The first sitting
read the profile after 2 s, where every earlier one waited 30, so its profiles are
not in the table; at 2 s the ratio is 4.35× over all twelve rounds. The rig is the one of
2026-09-17 carried to one background and one relay for all rounds, without the retired idle axis.
Rounds and rig: [the batch](../../docs/evidence/2026-12-25-reverify/README.md), `row-34/`.

✅ **RE-ESTABLISHED 2026-10-03 at chromium 1247 (`browserVersion`
155.0.8059.12) and firefox 1553 (156.0), clearing the staleness mark the
`@playwright/mcp` 0.0.83 roll left on [row 34](../re-verification.md) that
morning.** Six rounds per family in one sitting, the families alternating round
by round, through a `BrowserAI.Server.exe` published from `5f1166c` with the 0.0.83
payload; **every Firefox round produced a browser this time.** *Corrected
2026-10-03 (previously "**1.19× RAM, 4.65× first navigate, 2.76× profile
disk**").* **1.18× RAM, 3.57× first navigate, 2.76× profile disk.** Profile disk
is unchanged to three figures and is 2.76× on every round; RAM moved one in the
third figure; **first navigate left the 4.37× to 4.65× band the last three
sittings held**. There is no unchanged binary to read the instrument against this
time: Chromium is a new `browserVersion`, and firefox 1553 is a rebuild of the
same 156.0 whose `xul.dll` hashes differently from 1549's.

| Axis | Chromium 1247 (6 rounds) | Firefox 1553 (6 rounds) | Firefox : Chromium |
|---|---:|---:|---:|
| Resident set, whole browser tree | **497.5** MB (484.6-500.8) | **587.9** MB (586.5-590.0) | **1.18×** |
| First navigate, cold -- includes the launch | **659** ms (576-702) | **2,355** ms (2,071-4,744) | **3.57×** |
| Second navigate, browser already up | **48** ms (37-91) | **59** ms (45-75) | **1.24×** |
| ~~Idle CPU over 30 s, no page activity~~ | **742.5** ms (155-1,112) | **570.5** ms (469-875) | struck, as since 2026-09-18: Firefox's whole range sits inside Chromium's |
| Profile directory on disk | **13,204,703.5 B** (179 files) | **36,467,388 B** (66 files) | **2.76×** on all six |
| Processes under the browsers root | 8 · 9 · 9 · 8 · 9 · 9 | 7 every round | **0.78×** |

⚠️ **Read the first-navigate ratio with its spread.** Firefox's six first
navigates were 2,090, 4,744, 2,071, 2,594, 3,532 and 2,115 ms, so the per-round
ratio runs from 2.98× to 8.23× and the median falls between two rounds that are
479 ms apart. Against 2026-09-22, Chromium's first navigate moved **+14%** (576 to
659 ms) and Firefox's **-12%** (2,679 to 2,355 ms); with both binaries changed,
how much of either is the machine is not separable from two sittings, and no
attempt is made. **Second navigate turned over**, 0.72× to 1.24×, on medians of
48 and 59 ms that one round moves; it is recorded as a number that moved, the way
the processes row was last time, and the processes row is back at 0.78× because
Chromium's median went back to 9. The rounds, the rig as it ran and the per-round
files: [the batch](../../docs/evidence/2026-10-03-reverify-0.0.83/README.md).

✅ **RE-ESTABLISHED 2026-09-22 at chromium 1246 and firefox 1549 (`browserVersion`
156.0), clearing the `[STALE]` this section carried since 2026-09-21.** All three
surviving ratios were re-taken in **one sitting**, Chromium first and then
Firefox, at six rounds for Chromium and **nine for Firefox of which eight
produced a browser** -- see the round that did not, below, which is named and not
dropped. **Two ratios are unchanged and one moved back up**: RAM **1.19×**
and profile disk **2.76×** are identical to three figures, first navigate
**4.37× → 4.65×**. *Previously* ✅ **RE-ESTABLISHED 2026-09-17 at chromium 1245
and firefox 1548**, clearing the `[STALE]` this section carried for six hours,
and taken at **six rounds per family** and not the stated three -- because
the one axis that had flipped sign is the one three rounds cannot settle, and a
second set of three costs four minutes. *Previously, and kept because it is what the debt looked like:*
"⚠️ **`[STALE]` since 2026-09-17, hours after these were taken and against
both families at once.** The `playwright-core` pull-forward moved **chromium 1244
→ 1245 and firefox 1544 → 1548**, and the header below says of these four that
*every one of them moves with a browser revision*. Nothing here is adjusted:
three rounds per family is the stated minimum, so re-taking them is a measurement
session, with
[`docs/probes/2026-09-17-cost-ratios`](../../docs/probes/2026-09-17-cost-ratios/README.md)
as the rig. [Re-verification row 34](../re-verification.md) carries the debt."

**1.19× RAM, 4.65× first navigate, 2.76× profile disk -- and idle CPU is NOT
ESTABLISHED and is no longer an axis of this section.**
*Corrected 2026-09-22 (previously "1.19× RAM, 4.37× first navigate, 2.76×
profile disk").*
*Corrected 2026-09-18 (previously "and idle CPU has no sign at this sample
size")* -- that sentence left the axis open and this one closes it: **the axis is
retired as unmeasurable on a developer machine** (Q215 = a) and is
[a row in what this project has not established](../not-established.md) and
not a ratio in the table below. **The three that remain are measured and
unchanged.** Measured 2026-09-17 against Chromium as the unit, **six
rounds per family**, through the product's own `browserai_init` →
`browser_navigate` against a local origin, at chromium **1245** / 154.0.8037.0
and firefox **1548** / 155.0 under `playwright-core` 1.64.0-alpha-2026-09-17.
`[FLOATS]` `[MACHINE]` -- the absolute numbers are this machine's. Medians, with
the observed range beside each.

**Measured 2026-09-22.** Chromium **6 rounds**, Firefox **8 rounds that produced
a browser out of 9 run**. Medians, with the observed range beside each.

| Axis | Chromium (6 rounds) | Firefox (8 of 9) | Firefox : Chromium |
|---|---:|---:|---:|
| Resident set, whole browser tree | **494.5** MB (483.5-505.4) | **587.5** MB (584.8-590.9) | **1.19×** |
| First navigate, cold -- includes the launch | **576** ms (567-597) | **2,679** ms (2,547-2,768) | **4.65×** |
| Second navigate, browser already up | **85** ms (72-109) | **62** ms (57-70) | **0.72×** |
| ~~Idle CPU over 30 s, no page activity~~ | **516** ms (405-767) | **704** ms (329-874) | ~~**1.36×**~~ -- **RETIRED 2026-09-18, NOT ESTABLISHED**, and the 2026-09-22 reading is a third confirmation and not a new number: the two columns **overlap completely again**, Firefox's lowest (329) below Chromium's lowest (405) and Firefox's highest (874) above Chromium's highest (767). The columns stand as readings; the ratio is struck |
| Profile directory on disk | **13,207,350 B** (181 files) | **36,474,446 B** (66 files) | **2.76×** on all eight |
| Processes under the browsers root | 8 · 9 · 9 · 8 · 8 · 8 | 7 every round | **0.88×** |

⚠️ **ONE FIREFOX ROUND IN NINE PRODUCED NO BROWSER AT ALL, and it is named
here and not dropped.** Round 2 of the sitting: `browserai_init` answered
normally in **459 ms**, and then **both** navigations returned only after
**180,031 ms** and **180,679 ms** -- three minutes each, which is neither
BrowserAI's own timeout nor anything this product writes. When the rig looked,
**zero** processes were running under the browsers root, resident set **0**, and
the profile had reached **1,159,208 B across 25 files** against **~36.47 MB
across 66** on every healthy round. **THE PRODUCT'S OWN STRAY SWEEP IS EXCLUDED,
from its own announcements and not by argument**: every sweep in the whole
sitting -- fifteen of them, including the failing round's own at
`23:16:43.94` -- reported `candidates=0` and terminated nothing. **What it WAS
is not established by THIS rig**, because `ratios-probe.js` destroys its session
on the way out and takes the session's own log with it, so the one record that
would have said why was deleted by the measurement.

✅ **BUT THE SAME SIGNATURE WAS CAUGHT WITH ITS ERROR TEXT ATTACHED LATER THE
SAME EVENING, in the row 38 resume runs, and the identification is stated as
INFERRED and not measured.** A Firefox `browser_navigate` there returned
after **180,023 ms** carrying:
*`TimeoutError: async initializeServer: Timeout 180000ms exceeded.`* with a call
log reading `<launching> ...\firefox-1549\firefox\firefox.exe -no-remote
-headless -profile ... -juggler-pipe about:blank`, then `<launched> pid=147320`,
then `[pid=147320][err] *** You are running in headless mode.` -- **and nothing
further**. So Firefox *started* and never finished `initializeServer`; the
juggler handshake never completed. **180,000 ms is upstream's own
`DEFAULT_PLAYWRIGHT_LAUNCH_TIMEOUT`, `3 * 60 * 1e3`, which
[this article already documented](#timings-spawn-resume-idle-close-proxy-overhead)
years of readings ago** -- and the paragraph there says a launch that approaches
it *"is not slow -- it is stuck"*. That is the number that ended both calls.
**What makes this an inference and not a measurement** is that the
cost-ratio round's own error text was destroyed with its session: what matches is
the family, the evening, the zero process count and the duration to within
**31 ms of 180,000** on one and **8 ms** on the other. **Rate: 2 stuck launches in
roughly 20 Firefox launches that evening, and 0 in roughly 20 Chromium ones.** Three more rounds were then run and all three were
clean, so the observed rate is **1 in 9**. *Added 2026-12-26 @ `firefox-1588`:* one of 16
Firefox launches ran into the same 180 s, at 180,031 ms, on a machine at 94 to 100% CPU whose
process sampler stood still for 169.9 s beside it, and the other 15 took 1,488 to 32,972 ms
([below](#a-firefox-session-resumed-onto-a-page-that-can-neither-load-nor-come-back-from-the-cache-waits-out-the-180-s-launch----measured-2026-10-13));
so under load the limit can be met by a launch that is slow and not stuck. The medians above are over the eight
rounds that produced a browser; **including the failed round would have put a
180-second navigate and a zero resident set into a median**, which is a different
claim, not a more honest one.

✅ *Added 2026-10-03 by addition: the round that produced no browser matches a
cause that has since been reproduced, and the row 38 stall does not.* The
2026-09-25 research reproduced a 180-second Firefox stall one launch at a time on
an idle machine, 4 in 133 launches, and it is Firefox in safe mode: a Shift key
down when the browser process starts, a modal Troubleshoot Mode window nobody can
see, and a `Browser.enable` that is never answered. One reproduction ran the full
180,009 ms and its profile ended at **25 files and 1,159,281 B**, against this
round's **25 files and 1,159,208 B**. That is a match and not a proof, because
this round's error text went with its session. See
[the safe-mode entry](#a-headless-firefox-that-starts-while-shift-is-held-never-finishes-launching----measured-2026-09-25).
⚠️ **The row 38 stall is NOT the same signature, and the paragraph above that
calls it one is narrowed by this note**: its call log ends at *"You are running in
headless mode"*, before *"Juggler listening to the pipe"*, and every safe-mode
stall printed that line. It stops earlier, and what stopped it is not
established. The readings above are unchanged.

> ⚠️ **THE CHROMIUM CONTROL IS STRONGER THAN IT WAS: 1246 IS 1245 IS 1244.**
> All three revisions hold the same 308 files at the same 308 sizes and
> `chrome.exe` is SHA-256 `e3390ab4...` in every one
> ([the licensing read](../packaging/dependencies.md#third-party-payload-as-shipped)
> re-established that at 1246 on the same day). So Chromium's own column between
> 2026-09-17 and 2026-09-22 is **entirely the instrument**, and it says how much
> each axis drifts on a binary that cannot have changed:
>
> | Chromium's own column, one unchanged binary | 2026-09-17 | 2026-09-22 | drift |
> |---|---:|---:|---:|
> | Profile directory | 13,207,388 B | 13,207,350 B | **−0.0003%** |
> | Resident set | 499.2 MB | 494.5 MB | **−0.9%** |
> | Idle CPU over 30 s | 478 ms | 516 ms | **+8.0%** |
> | First navigate | 500 ms | 576 ms | **+15.3%** |
> | Second navigate | 72 ms | 85 ms | **+18.3%** |
> | Processes (median) | 9 | 8 | one round of six |
>
> **Read the Firefox movements against that column and almost nothing is left.**
> Firefox's first navigate moved **+22.7%** (2,184 → 2,679 ms) while Chromium's
> moved **+15.3%** on a binary that did not change; its second navigate moved
> **+25.7%** against Chromium's **+18.3%**; its resident set moved **−1.0%**
> against Chromium's **−0.9%**. **So the ratio moving 4.37× → 4.65× is mostly
> the machine and not Firefox 156.0**, and what is genuinely established is the
> band this axis has occupied across three sittings: **4.37×, 4.62×, 4.65×**.
> The two axes that did NOT drift are the two worth quoting to three figures, and
> they are the two that came back identical: **profile disk 2.76× on every one of
> eight rounds** -- Firefox's own profile grew **+26,066 B, 0.07%**, and the ratio
> did not move at the third figure -- and **RAM 1.19×**.
>
> ⚠️ **The processes row moved 0.78× → 0.88× and it is Chromium's median that
> moved, not Firefox's.** Firefox was **7 on all eight rounds**, as it was on all
> six before. Chromium went `8 8 9 9 9 9` to `8 9 9 8 8 8`, a median of 9 to a
> median of 8 -- **one round either way flips it**, which is what a median of a
> small integer does. Recorded as a number that moved, not as a finding.

> ⚠️ `Corrected 2026-09-17 @ chromium 1245 · firefox 1548 · playwright-core
> 1.64.0-alpha-2026-09-17 (previously "**1.19× RAM, 4.6× first navigate, 0.77×
> idle CPU, 2.76× profile disk.** Measured 2026-09-17 ... **three rounds per
> family** ... at chromium **1244** / 154.0.8037.0 and firefox **1544** / 155.0
> under `playwright-core` 1.64.0-alpha-2026-09-14", with Chromium 487.5 · 494.7 ·
> 507.6 MB, 413 · 417 · 1,297 ms, 39 · 57 · 66 ms, 312 · 813 · 843 ms,
> 13,207,311 B and 8 · 9 · 10 against Firefox 587.0 · 589.8 · 590.2 MB,
> 1,907 · 1,923 · 2,962 ms, 49 · 52 · 53 ms, 532 · 624 · 750 ms, 36,444,338 B
> and 7 · 7 · 7)`. **Three axes came back identical, one moved inside its own
> spread, and two moved -- one of them across 1.0 for the second time in a day.**
>
> - **RAM 1.19×, profile disk 2.76× and processes 0.78× are unchanged**, the
>   profile row to three figures on every one of six rounds.
> - **First navigate 4.62× → 4.37×**, inside the per-round band of both runs.
> - **Second navigate 0.90× → 0.68×.** *Corrected with it (previously "The
>   second-navigate row has no such spread and is where the two families are
>   genuinely close")* -- at 0.68× they are not close, and the direction has been
>   Firefox being the **faster** of the two all along once its browser is up.
> - ⚠️ **Idle CPU 0.77× → 1.31×, the second sign reversal this one axis has
>   recorded inside a single day.** What follows from that is a conclusion about
>   the axis and not about either browser.

⚠️ **This run carries a control the morning's could not, and it is the reason
the paragraph above can say which movements are real: Chromium did not change.**
`chromium-1245` and `chromium-1244` hold the **same 308 files at the same 308
sizes** and `chrome.exe` is SHA-256 `e3390ab4...` in both, because the archive is
keyed on `browserVersion` and 154.0.8037.0 did not move with the revision
([row 21](../re-verification.md), and again in
[the licensing read](../packaging/dependencies.md#third-party-payload-as-shipped)).
**So every movement in Chromium's own column between the two runs is the
instrument and not the browser**, which makes the pair a repeatability test
of this rig:

| Chromium's own column -- one unchanged binary | morning, 3 rounds | evening, 6 rounds | what that says |
|---|---:|---:|---|
| Profile directory | 13,207,311 B | 13,207,388 B | **+77 B, 0.0006% -- an instrument** |
| Resident set | 494.7 MB | 499.2 MB | **+0.9% -- an instrument** |
| First navigate | 417 ms | 500 ms | +20%, and the morning's 1,297 ms outlier did not recur |
| Second navigate | 57 ms | 72 ms | +27% |
| Idle CPU over 30 s | 813 ms | 478 ms | **−41%, on a 2.65× spread inside one session** |

**Idle CPU is not measuring the browser at this sample size, and no number of
further rounds of this instrument will fix that.** Chromium's six rounds span
**360-955 ms** -- 2.65×, on a binary that did not change -- and Firefox's span
**266-781 ms**. **The two distributions overlap completely**: Firefox's lowest
round is below Chromium's lowest and Chromium's highest is above Firefox's
highest. So the **1.31×** in the table is what two medians happen to say and is
**not a claim that Firefox burns more idle CPU**. Across three measurements this
axis has read ~24×, 0.77× and 1.31×, and exactly one thing is established by
all three together: **Firefox does not burn an order of magnitude more idle CPU
than Chromium.** Which of the two burns more, if either, is **not established**,
and the reason is the instrument -- `TotalProcessorTime` differenced across one
30-second window, on a machine with other things on it -- and not the round
count. ✅ **RETIRED 2026-09-18, and of those three answers it is the third.**
*Corrected 2026-09-18 (previously "⚠️ **What to do about that is not decided
here**: a longer window, CPU sampled rather than differenced, or the axis
retired as unmeasurable on a developer machine are three different answers, and
choosing between them belongs to whoever wants the number.")* -- the axis is
**not established** (Q215 = a) and is listed as such in
[what this project has not established](../not-established.md).

**Nothing consumes it, and that was checked, not assumed.** These four
ratios were the whole of the evidence behind Chromium being the default family
until 2026-09-17, when that decision was re-grounded on the maintainer's own
reason (Q206) and stopped resting on a measurement at all. A grep over the
repository for the axis finds it in this article, in
[row 34](../re-verification.md), in the changelog entries that record the
readings, in the rig's own README and in two sentences that ARGUE from it --
[the charter's browser-families row](../../DECISIONS.md) and `SessionManager`'s
doc comment, both of which said *idle CPU reversed sign* while explaining why
the cost argument no longer carries the default. Both are corrected by addition:
the conclusion is unchanged and the reason for it is now the sign reversals
themselves and not either direction being true.

**What survives is one sentence, and it is all three measurements together
support: Firefox does not burn an order of magnitude more idle CPU than
Chromium.** The recorded ~24× is refuted by both later readings. Which of the
two burns more, if either, is not established, and **re-opening it needs a
different instrument and not more rounds of this one** -- a longer window, or
CPU sampled and not differenced, on a machine with nothing else running.

⚠️ **The ratio is the transferable half, and this pair of runs is evidence for
that and not an assertion of it.** Both families were 15-20% slower to first
navigate in the evening than in the morning -- Chromium 417 → 500 ms on a binary
that did not change, Firefox 1,923 → 2,184 ms on one that changed five files --
and **the ratio moved by 5%**, 4.62× → 4.37×. Machine-wide drift divides out of
a ratio and does not divide out of a time.

> ⚠️ `Corrected 2026-09-17 @ chromium 1244 · firefox 1544 · playwright-core
> 1.64.0-alpha-2026-09-14 (previously "**~2× RAM, ~10× first navigate, ~24× idle
> CPU, ~20× profile disk.** Measured 2026-08-14 against Chromium as the unit",
> carrying `[UNVERIFIED]` as to method)`. **Every one of the four moved, and one
> of them changed SIGN.**
>
> - **Idle CPU is the reversal, and it is the largest single error this article
>   has carried.** The recorded ~24× said Firefox burns two dozen times
>   Chromium's idle CPU; measured over three 30-second windows with no page
>   activity, Firefox burns **less** -- 0.77× on medians, and Firefox's *worst*
>   round (750 ms) is below Chromium's *worst* (843 ms). A claim that was not
>   merely imprecise but pointed the wrong way.
> - **RAM, first navigate and profile disk all moved the same direction:
>   towards each other.** 2× → 1.19×, 10× → 4.6×, 20× → 2.76×.
> - **What survives is the SIGN on three of four axes**, which is what
>   [the time-to-MCP-ready figures](#timings-spawn-resume-idle-close-proxy-overhead)
>   already corroborated: Firefox is slower to first answer, heavier in memory
>   and larger on disk. The *magnitudes* were wrong by between 1.7× and 7×, and
>   the fourth axis was wrong outright.
>
> **This is the first time these four have been measured with a preserved
> harness.** The 2026-08-14 figures came from a session whose rig was not kept,
> which is why the entry carried `[UNVERIFIED]` as to method and told the reader
> to re-measure before any decision turned on them. The rig is now
> [`docs/probes/2026-09-17-cost-ratios`](../../docs/probes/2026-09-17-cost-ratios/README.md)
> and the entry no longer carries that marker.

⚠️ **Read the first-navigate row with its spread, not its median -- and the
spread is itself not stable.** *Corrected 2026-09-17 (previously "A single pair
would have supported any answer in that band, which is how an order-of-magnitude
claim survives being quoted. The second-navigate row has no such spread and is
where the two families are genuinely close.")* The morning's three rounds were
Chromium 413, 417 and **1,297** ms against Firefox 1,907, 1,923 and **2,962** ms
-- one outlier each, both high, per-round ratio **1.47× to 7.16×** against a
4.62× median. The evening's six have **no outlier in either family**: Chromium
490-534 ms, Firefox 2,084-2,339 ms, per-round ratio **4.00× to 4.68×**. Same
rig, same machine, **the same Chromium binary** -- so a single pair would have
supported any answer between 1.47× and 7.16× in the morning and nothing outside
4.00-4.68× in the evening. **Three rounds is a floor and not a sufficiency**,
and how much it buys is a property of the day.

⚠️ **The profile-disk row is the tight one and the only one worth quoting to
three figures**: 2.76× on all six rounds. Five of Chromium's six profiles fall
inside **6 bytes** of each other, with one round 2,051 B larger; Firefox's six
span 6,347 B. The *file* counts run the other way -- Chromium 181 files in
13.2 MB, Firefox **66** in 36.4 MB -- so a comparison by file count says the
opposite of one by bytes, and neither is wrong. ⚠️ **Firefox's profile lost a
file on this roll and gained bytes**: *corrected 2026-09-17 (previously "Firefox
67 in 36.4 MB", 36,444,338 B)* -- **67 → 66 files** and 36,444,338 →
**36,448,380 B**, measured at 1548 against the 1544 reading. Chromium's file
count is unmoved at 181, which is what a byte-identical browser should do.

**What this does NOT settle, and what has since been settled elsewhere.**
*Corrected 2026-09-17 (previously "These four were *\"the whole of the evidence
behind Chromium being the default family\"*. Three of them are now between 1.7×
and 7× smaller than the figures that argument was made from and the fourth points
the other way, so **the evidence behind that decision has changed and the
decision has not been revisited**. Nothing here re-opens it; that belongs to
whoever owns the charter, and it is raised there rather than settled here.")* It
was raised there and it was answered on 2026-09-17, in the maintainer's words:
*"the reason for the default is that chrome is the most widely used"*.
**Chromium stays the default and these four ratios are no longer offered as the
reason for it** -- the claim that they were the evidence is retired and not
re-argued, and [the charter](../../DECISIONS.md) now carries the ground as a
decision and not as a measurement. **Nothing here is retracted**: the
measurements above stand, and what they no longer do is carry a choice.

**To re-establish:** open one session per family through the product, drive the
same navigation in each, and compare resident set, wall time to first paint and
profile-directory size on disk. *Corrected 2026-09-18 (previously "... compare resident
set, wall time to first paint, idle CPU over a fixed window with no page
activity, and profile-directory size on disk")* -- **three axes, not four.** The
rig still takes an idle-CPU reading and a re-run will print one; it is not a
row of this section any more, for the reason above, and a reading printed is
not an axis re-established. **Three rounds per family is the floor and six is what this section was
last taken at** -- *corrected 2026-09-17 (previously "**Three rounds per family
minimum** -- one pair cannot distinguish a ratio from an outlier, which is the
defect the spread above exposes")*, which is still true and is no longer the
whole of it: three rounds cannot distinguish a ratio from an outlier, and six
were not enough to give the idle-CPU axis a sign. Count processes by
**`ExecutablePath` under the browsers root** and never by image name: a foreign
Firefox and Chrome are on this machine. The **ratio** is the transferable half;
the absolute numbers are whichever machine ran them. ⚠️ **Re-take both
families in one sitting.** The two runs behind this section were six hours apart
and the machine moved 15-20% between them on an unchanged binary, so a ratio
assembled from two sittings measures the gap between them as much as the gap
between the browsers.

## A Chromium session that acts as a phone loses a tab at every restart, and how it keeps them -- measured 2026-12-28

**Measured 2026-12-28** at Chrome for Testing 160.0.8195.19 (`chromium-1259`), Firefox 162.0
(`firefox-1588`), `@playwright/mcp` 0.0.88 and `playwright-core` 1.67.0-alpha-2026-12-17, on Windows 11 Pro
10.0.26300, hidden and with a window on a desktop nobody sees, with three tabs of a site on `127.0.0.1`.
[Rig](../../docs/probes/2026-12-28-page-settings/README.md),
[evidence](../../docs/evidence/2026-12-28-page-settings/README.md). It is the maintainer's 241 a, in
[`DECISIONS.md`](../../DECISIONS.md#the-builds-older-choices-put-to-him-decided-2026-12-28). `[FLOATS]`

**The loss.** Playwright's `loadDefaultContext` opens a page of its own for a device whose `isMobile` is
true and closes the first one the browser had, because that one existed before it could be told to be a
phone's. After a restart the first one is a tab of the session's. Of three tabs a Pixel 7 had two after one
restart and one after the next; an iPhone 15 had two after one and still two after the next. Which tab goes is not fixed.
Playwright's blank page, put back in front of them, does not help: Chromium's switch that reopens a session
puts the tabs where the blank page was asked for.

**What keeps them**, as BrowserAI does it (`DeviceTabs`):

1. **The first page is an app window's**, `--app=data:text/html,`. Chromium opens that window in place of the
   session's, and Playwright closes its page. ⚠️ `--app=about:blank` is not taken as an app, and a tab is
   lost as before.
2. **The page Playwright then opens is the first in an ordinary window**, and there Chromium reopens the
   session by itself when the profile says *Continue where you left off*, `session.restore_on_startup` 1.
   Each tab waits until Playwright has made it the device's.
3. **That setting is signed**, in `Default\Secure Preferences`, and a value written by anybody else is
   dropped: a session whose file was written by hand came back empty, twice. So Chromium writes it itself,
   in a run of its own without a window, through the call its settings page makes. The run took 3.0 to
   13.9 s in the rig, once per profile, and opens none of the session's tabs. `--restore-last-session`,
   which does the same for every other session, is read only at the start and does nothing here.

**17 restarts through Playwright, 12 hidden and 5 with a window, lost no tab**, two of them after a crash of
the browser and four in a session that had been an ordinary one: each came back with its history and with
what its page had kept in `sessionStorage`. ⚠️ **One restart of Chromium alone lost a tab, and why was not
found**: a session's first, in the first of three runs of a script without Playwright. The two later runs lost
none in 42, 12 of them of a session without this way. After a person closes the last tab and opens a new one, a restart brings back that one and none of the
old ones, with the setting and without it.

**Firefox needs nothing**: Playwright closes no page there, and all three tabs came back in 8 of 8 restarts.

**What a page reads of a device.**

| | Chromium | Firefox |
|---|---|---|
| Pixel 7: screen, page, sharpness | 412x915, 412x839, 2.625 | 412x839, 412x839, 2.625 |
| iPhone 15: screen, page, sharpness | 393x852, 393x659, 3 | 393x659, 393x659, 3 |
| Touch | A coarse pointer, `ontouchstart`, `maxTouchPoints` 1 | A coarse pointer, `ontouchstart`, ⚠️ `maxTouchPoints` 0 |
| User agent | The device's, with the version of this Chromium in a Pixel's | The device's |
| Client hints | The device's: `?1` and `"Android"` or `"iOS"` | None, as a Firefox sends none |

⚠️ **What gives it away.** `navigator.platform` stays `Win32` in Chromium. An iPhone sends no client hints and
this one does, because it is Chromium: Playwright changes the name and not the browser. A Firefox that says it
is a Pixel's Chrome is a Firefox in all else. ⚠️ **A reopened tab's first request in Chromium names the phone
in its user agent and says `?0` and `"Windows"` in its client hints**, 49 of 49; every later request and the
page's own script say the phone. A page without a viewport tag is laid out 980 px wide, as on a phone.

**The 7 of the 207 devices whose `isMobile` is false**, the `Desktop` ones, take the way of an ordinary
session and need nothing. The device's page is what a screenshot shows: a Pixel 7's arrives at 412x839.

**Re-establish** with the rig's arms `chromium-hidden-pixel`, which shows the loss, and `-pixel-kept`,
`-pixel-crash` and `-pixel-late`, which do not have it;
`DeviceTests.ASessionResumedAsAPhoneComesBackWithEveryTab` reads the published server without a window, in
both browsers, on every run.
