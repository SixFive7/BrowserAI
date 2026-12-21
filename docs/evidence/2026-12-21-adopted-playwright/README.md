<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-21 - the rows re-checked on the adopted Playwright

**The rigs run in the round that adopts `@playwright/mcp` 0.0.88**, by the maintainer's
226 a, against the payload built that day and kept at `.work\payload-0.0.88-registerai-0.4.0`:
`@playwright/mcp` **0.0.88**, `playwright-core` **1.67.0-alpha-2026-12-17**, Chrome for
Testing **160.0.8195.19** (`chromium-1259`), Firefox **162.0** (`firefox-1588`) and node
**v26.15.1**. Where a run names the earlier payload it is the one
[`2026-11-17-adopted-playwright`](../2026-11-17-adopted-playwright/README.md) adopted:
`@playwright/mcp` 0.0.85, `playwright-core` 1.66.0-alpha-2026-11-09, Chrome for Testing
158.0.8127.18 (`chromium-1254`), Firefox 159.0 (`firefox-1573`) and node v26.13.1. `0.0.83`
is the payload 2.0.0 ships, with `playwright-core` 1.64.0-alpha-1790635538000 and Chrome for
Testing 155.0.8059.12 (`chromium-1247`). Each rig ran from a copy of its payload. Every
browser was headless and was launched from the shared browsers root, into which nothing was
installed, with `PLAYWRIGHT_SKIP_BROWSER_GC=1` and `PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD=1` in the
environment of every child; every run took the suite lock through one holder, one rig at a
time at below-normal priority, between 10:00Z and 10:46Z.

## What is here

| Folder | What it is |
|---|---|
| `tall/` | Full-page screenshots on the raw child: the lifetime rig's banded page at 16,400 and 50,000 px and the behave rig's page at its exact heights, on Chrome for Testing 160 and 158, on each payload with the other's Chromium, and on Firefox 162; and the two readers' outputs over the images |
| `tall-diagnose/` | Why no Chromium image repeated: the 2026-11-17 rig replayed through its own launcher on 0.0.85 and on 0.0.83, and six launches that read the browser's own GPU report through `SystemInfo.getInfo` beside one capture of the 16,400 px page each |
| `webp/` | Row 122's bracket on the raw child, 0.0.88 with Chrome for Testing 160 and 0.0.85 with 158: 16,383 and 16,384 px, `webp`, `png` and `jpeg` |
| `rows/` | Rows 121 and 141 of [the re-verification index](../../../kb/re-verification.md), each by the method the row gives |
| `profiler/` | The thread names of the Chrome for Testing browser process in seven launches |
| `blank-page/` | The `issue`, `navigate` and `repro` stages of [the blank-page rig](../../probes/2026-10-13-blank-page/README.md), each with its summary |
| `firefox-env/` | The `MOZ_` variables of the Firefox browser process each payload's `playwright-core` started |
| `provisioning/` | Row 21: Chromium and Firefox installed twice each by the payload's own `install-browser` into four new, empty roots, timed and summed on disk |
| `download-sizes/` | The `HEAD` answers for the four archives of each payload, with the URLs its registry gives |
| `trees/` | The markers in each fresh root and in the shared browsers root, and the new Chromium and Firefox trees compared file by file with the previous revisions |
| `launcher/` | `HKCU\Software\Mozilla\Firefox\Launcher` read before and after each run that started a Firefox, read only |
| `markers/` | The marker files of the four browser revisions in the shared root, read after each group of runs |
| `reads/` | What was read out of the two `coreBundle.js` files: row 10's validation entries and counts, the Chromium switches, the Firefox environment, the browser collector's gate, the `PLAYWRIGHT_MCP_` names and the download URL templates; two module diffs of the screenshot code; the two payloads' `node.exe` and `mcp` tree; and the machine's display adapters and the Windows session the runs were made in |
| `rig/` | Every script that produced the above, as text, as it ran; `tall-raw.mjs` gained an optional browser argument after the first four runs, and `tall-raw.before-executable-arg.mjs.txt` is the version those four ran |

## What the runs found

**No Chromium image repeated past 16,384 px, on any revision, and the roll is not why: in the
Windows session these runs were made in, Chromium composites in software.** The session is a
Remote Desktop one, `rdp-tcp#0`, and the machine's adapters are an NVIDIA GeForce RTX 5080 and
the Microsoft Remote Display Adapter. Chrome for Testing 160 and 158 both named the Microsoft
Basic Render Driver as their first device and reported `gpu_compositing: disabled_software`.
The lifetime rig's banded page came back whole with `isError: false`: at 16,400 px all 164
bands were right and none of the 16 rows past the line repeated the row 16,384 px above it,
at 50,000 px all 500 bands were right and none of 33,616 rows repeated, and the control found
0 of 15,384. Chrome for Testing 160 and 158, each payload driving the other's Chromium, and the
2026-11-17 rig replayed through its own launcher on 0.0.85 and on 0.0.83 with Chrome for
Testing 155 all gave one image of the 16,400 px page, 680,204 bytes and one SHA-256; at
50,000 px, 160 and 158 gave one image of 2,158,698 bytes. On 2026-11-17 the same rig on Chrome
for Testing 158 gave 749,804 bytes whose 16 rows past the line repeated the top 16.

Launched with `--use-angle=swiftshader`, which turned GPU compositing on (`gpu_compositing:
enabled`, on SwiftShader), 160 and 158 both repeated **every 8,192 px**: bands 0 to 81 right,
band 82 at y 8,250 showing band 0, and the 16 rows past 16,384 equal to the top 16, in one
image of 736,897 bytes from the two. `--use-angle=d3d11` took the Basic Render Driver and stayed
in software, as `--disable-gpu` did, and both gave the 680,204-byte image. **So the 16,384 px
line measured on 2026-10-04 and 2026-11-17 fits compositing on the machine's own GPU, which
this session could not reach, and it was not re-established.** The earlier batches did not
read which compositing their runs had.

At the behave rig's exact heights, 16,384 and 16,385 px, Chromium 160 and 158 gave the same
two images, and the one row past the line did not repeat row 0.

**Firefox 162 holds both of its halves.** The 16,400 px page came back whole in 285 ms at
709,188 bytes, the byte count Firefox 159 gave on 2026-11-17; the 50,000 px page was refused
in 15 ms with *"Protocol error (Page.screenshot): Cannot take screenshot larger than 32767"*,
`isError: true` and no file. At exactly 32,767 px it came back whole, 1,521,069 bytes, none of
the 16,383 rows past 16,384 repeating; at 32,768 px it was refused the same way, in 15 and
14 ms.

**A `webp` past 16,383 px is still an error.** On 0.0.88 and Chrome for Testing 160: 16,383 px
gave a valid 1,916-byte 1280x16383 image inline and on disk, 16,384 px gave `isError: true`
with *"Protocol error (Page.captureScreenshot): Unable to encode screenshot"* and no file, and
`png` and `jpeg` at 16,384 px gave 98,931 and 768,991 bytes. 0.0.85 and 158 gave the same four
answers to the byte. On 2026-11-17 the same rig on 158 gave 8,732 bytes for the `webp` and
137,816 for the `png`, and the same 768,991 for the `jpeg`; what moved the two was not
established. `tools/list` on 0.0.88 has 25 tools, and `browser_take_screenshot` gained an
`omitBackground` property.

**Row 141 holds, and its bytes moved on the same revision.** On 160 and on 158, six captures
across two browser processes gave one SHA-256, `2a6c23a3...`, at 3,462 bytes, and the
one-character change another, `68bbf012...` at 3,532 bytes. On 2026-11-17 the same rig, byte
for byte, on 158 gave `9834f156...` at 3,561 bytes. Today's 3,462 bytes are the SHA-256 the
headless shell gave on 2026-09-23 and 2026-10-03.

**Row 121 holds.** On 160 the plain launch logged one `sandbox_win.cc:803` refusal and one
`network_service_instance_impl.cc:656` restart, and the launch with
`--disable-field-trial-config` neither, twice each. `--disable-field-trial-config` is still the
first element of `chromiumSwitches` and unconditional.

**Chrome for Testing 160 ran no stack sampling profiler.** `StackSamplingProfiler` was absent
from the browser process with Playwright's `--disable-stack-profiler`, with the switch taken out
through `ignoreDefaultArgs`, and with it taken out and `--browser-test` added; 158 ran none with
the switch and none without it; Chrome for Testing 155 on 0.0.83 ran one with no switch and none
with BrowserAI's, which is the positive control. The switch is still in 1.67's
`chromiumSwitches`.

**The blank page is still needed for a Firefox restore.** Each stage gave what it gave on
2026-11-17. `repro`: a restore with the blank page left out timed out at 30,007 ms, with it kept
it launched in 1,190 ms, and with the server answering or the page cacheable in 1,302 and
1,363 ms; a `goto` to a refused address was refused on both families and the wait for `load`
after it resolved, in 1 ms. `navigate`: Firefox's wait for `load` after the page sent itself to
a refused address timed out at 15,011 ms on `about:neterror`, and Chromium's resolved in 40 ms.
`issue`: the restore timed out at 30,007 ms, the Firefox reproduction ran out its 15,000 ms wait
for `load`, and Chromium reported `load` after 47 ms. The census caught `firefox-1588` in every
Firefox step and `chromium-1259` in the `navigate` and `issue` stages; the `repro` stage's one
Chromium launch fell between two of the census's reads, 2 s apart, and was not caught.

**`playwright-core` 1.67 runs no host validation for Chromium at all.** The `chromium` and
`chromium-headless-shell` entries of its registry carry no `_validateHostRequirements`, and nor
do `ffmpeg` and `winldd`, which carried `() => Promise.resolve()` in 1.66; the marker's writer
now returns before the marker when an entry has none. Counted over the two `coreBundle.js`
files, 1.66 against 1.67: `"chrome-win"` 2 and 0, `"chrome-win64"` 1 and 1,
`DEPENDENCIES_VALIDATED` 1 and 1, `_validateHostRequirements` 18 and 9, and
`kMaximumReValidationPeriod` 2 and 2. Firefox's entry is unchanged and still checks
`["firefox"]`. A fresh 1.67 install wrote `DEPENDENCIES_VALIDATED` for `firefox-1588` and for
no Chromium, ffmpeg or winldd directory, and `chromium-1259` in the shared root, which the rigs
launched through the registry several times, held `INSTALLATION_COMPLETE` alone in each of the
five reads taken between them, the last after the day's last Chromium launch.

**Firefox 162 left five values for its path, and nothing removed them.** Before the first
Firefox run the key held 45 values for 9 paths and none for `firefox-1588`; after it, 50 for 10,
the five being `Image`, `Blocklist`, `Launcher`, `Browser` and `Telemetry` for `firefox-1588`,
and the key held the same 50 names after every later Firefox run. The rigs removed and changed
nothing; each of the three blank-page stages reported that Firefox itself had rewritten the
`Launcher` and `Browser` values of its path.

**Firefox starts with `MOZ_REMOTE_SETTINGS_DISABLED=1`.** With no `MOZ_` variable in node's
environment, the Firefox browser process 0.0.88's `playwright-core` started carried
`MOZ_DISABLE_SAFE_MODE_KEY=1`, `MOZ_REMOTE_SETTINGS_DEVTOOLS=1` and
`MOZ_REMOTE_SETTINGS_DISABLED=1`; the one 0.0.85 started carried `MOZ_DISABLE_SAFE_MODE_KEY=1`
alone. In the bundle the two new variables come before the caller's environment, which
therefore overrides them.

**Chromium starts with `--optimization-guide-performance-class=8`, and the switch rides
`playwright-core`.** Of the Chrome for Testing browser processes the census caught, all ten
started by 1.67 carried it, one of them 158 driven by 0.0.88, and none of the seven started by
1.66, one of them 160 driven by 0.0.85. It is one of two changes to the module that builds the
switches: the other adds `SuppressFullscreenFromUnfocusedView` to `disabledFeatures`.

**The list behind BrowserAI's `--enable-features` is unchanged**: `enabledFeatures` in 1.67 is
`CDPScreenshotNewSurface`, unless `PLAYWRIGHT_LEGACY_SCREENSHOT` is set, and
`SkipListAccountsWithoutGaiaCookies`, as in 1.66, the two that
`BrowserConfiguration.WebMcpFeatureSwitch` carries beside `WebMCP`.

**Chromium's first run is 331.1 MB down and 685.48 MiB on disk.** `HEAD` on the four archives:
Chrome for Testing 160's `chrome-win64.zip` is 329,271,858 bytes, last modified 2026-12-08,
113,451,574 more than 158's 215,820,284; Firefox 162's `firefox-win64.zip` is 134,618,278
bytes, 2,380,814 more than 159's 132,237,464; ffmpeg 1013's 1,663,577 and winldd 1007's 128,684
are unchanged, which is the control, and the same `HEAD` on the 0.0.85 URLs gave the 2026-11-17
figures again. So Chromium is 331,064,119 bytes down and Firefox 136,410,539. Installed twice
each into four new, empty roots by `install-browser <family> --no-shell --no-progress`, each
pair came back byte-identical: Chromium 718,774,770 bytes across 313 files, `chromium-1259`
714,490,837 across 307, `ffmpeg-1013` 4,025,246 across 3, `winldd-1007` 258,560 across 2 and
`.links` 127 bytes, in 20.83 and 21.52 s; Firefox 379,962,517 bytes across 70, `firefox-1588`
375,678,584 across 64 and the same three beside it, in 8.76 and 8.02 s. **The Chromium tree
grew by 242,564,860 bytes and one file**, `chrome_renderer.dll` at 237,248,512 bytes, with
`chrome.dll` 7,357,440 bytes larger; Firefox's tree grew by 5,383,120 bytes at the same 64
files. **Each family has two files fewer, and they are the markers 1.67 no longer writes**:
ffmpeg's and winldd's `DEPENDENCIES_VALIDATED`, which a 1.66 install wrote and the shared root
still holds from 2026-11-17. `.links` holds the payload's path, 127 bytes for this run's copy.
The payload half, read out of the two payloads: `node.exe` v26.15.1 is 100,523,336 bytes against
v26.13.1's 100,089,160, and the `mcp` tree 19,402,620 bytes across 204 files against 19,164,522
across 195, each the figure its own `payload.json` records.

## What was cut, and what is not here

`originals.sha256` names every file cut and the digest of each original: the user profile path
replaced with `%USERPROFILE%`, another project's folder in the Firefox launcher key replaced with
`<another project>`, and terminal escape sequences removed. Every other file is whole.
`not-kept.sha256` names every image the rigs wrote, with its size and digest, and the four
verbose browser logs of row 121, whose counts `sandbox-arms.log` and `summary.json` carry. Not
kept and not listed: the browser profiles, the temporary and registry folders, the page
snapshots the child wrote and the start gates. The user name column of `query session` was left
out when it was read.

**Not run.** No browser was started headed, and no Chromium run could reach the machine's own
GPU, so Chromium's 16,384 px line, of rows 190 and 197, was not re-established, nor were row
197's JPEG, width and element arms. `tall.mjs` and `behave.mjs` were not run through the
published server; both families were taken on the raw child. Row 221's own rig, its `ff-dead`
arm, and the blank-page rig's `blank` stage were not run. Row 10's cold start was not timed,
since 1.67 runs no validation for Chromium to time.
