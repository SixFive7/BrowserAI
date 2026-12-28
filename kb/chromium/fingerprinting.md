<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Automation fingerprinting

**Versions in force** unless an entry says otherwise: Windows 11 Pro 26200 · Chrome for Testing 152.0.7977.8 (`chromium-1237`) · `chromium-headless-shell` revision 1237 · `@playwright/mcp` 0.0.79 · `playwright-core` 1.63.0-alpha-2026-08-05.
Measured on [the reference machine](../README.md#the-reference-machine).

Measured 2026-08-15: **65 headless launches across four phases**, each launch
serialising a large fixed set of JS-visible properties out of a page and
differencing the arms field by field, with replicates and interleaved arm order.
**The harness was a spike and is not in this repository**, so nothing here is
reproducible by running something we ship. What is reproducible is the method,
which is stated in enough detail below to rebuild: enumerate the surface, take
8-10 replicates per arm with alternating lead, and **split each arm against
itself as a control** -- that last step is what tells a real difference from
harness noise, and it is what caught the two false positives recorded below.

**`--browser-test` is not web-detectable.** **0 deterministic differences** across
486 leaf fields (chrome.exe) / 487 (headless shell), with 8-10 replicates per arm,
interleaved with alternating lead. Four self-controls (each arm split against
itself) also returned 0 with the same noise structure, proving the differ was
sensitive enough to have caught a single changed bit. `[FLOATS]`

Surface covered: full `window` enumeration (1,242 keys), `navigator` prototype
chain and descriptor shapes, `window.chrome` shape, 14 permission states vs
`Notification.permission`, plugin/mimeType arrays, WebGL1+2 (unmasked
vendor/renderer, 67 extensions, 31 params, 12 precision formats), canvas PNG and
pixel hashes, font metrics, OfflineAudioContext hash, WebGPU adapter, media
capabilities, WebRTC candidate types, storage estimate, high-entropy UA hints,
`matchMedia` × 18, Intl/timezone, native `Function.prototype.toString` of 8
patchable natives, `Error.stack` shape, and the `console.debug` / `Error.stack`
CDP timing tricks.

Also measured identical: HTTP headers (30 headers × 13 requests × 5 arms,
including all Client Hints after `Accept-CH`/`Critical-CH`), and reachability of
`chrome://version` from web content (`fetch` → `TypeError`, `window.open` →
`null`, iframe → empty, `pushState` → `SecurityError`), byte-identically in both
arms.

**Two Phase-1 candidates were artefacts of the harness itself** and vanished in
Phase 2: a
6-byte `performance.memory` delta caused by a per-run URL tag of differing length
landing on the JS heap, and a Compute Pressure `fair`/`nominal` split caused by
CPU-heavy benchmarks running inside the observation window. Recorded
because both looked like real signals.

**The switch is not propagated to renderers.** Absent from
`render_process_host_impl.cc`'s `kSwitchNames[]`, absent from
`runtime_features.cc`'s `switchToFeatureMapping`, absent from
`bad_flags_prompt.cc`'s `kBadFlags` (so no "unsupported flag" infobar). Measured:
it appears on exactly one line of the process tree, and both renderer command
lines are byte-identical between arms. `[FLOATS]`

**Call-site inventory: 11 files**, not the 9 an earlier pass found -- the two
missed are Fuchsia-only (`fuchsia_web/webengine/...`), including the only
renderer-side consumer anywhere in Chromium, which is not built for Windows. The
one that deserved the closest look was
`content/browser/in_memory_federated_permission_context.cc` -- auto-completing
FedCM requests *is* web-observable -- and it is ruled out because Chrome's
`ProfileImpl`/`OffTheRecordProfileImpl` override
`GetFederatedIdentity*PermissionContext()`, so the in-memory context is
content_shell-only. `[FLOATS]`

> ✅ *Verified 2026-10-03 @ Chrome for Testing 155.0.8059.12 (`chromium-1247`).*
> *Read again 2026-12-25 @ Chrome for Testing 160.0.8195.19 (`chromium-1259`), by
> addition: the same 11 files, and the FedCM one moved: it is
> `content/browser/webid/in_memory_federated_permission_context.cc` now (previously
> "`content/browser/in_memory_federated_permission_context.cc`").*
> **The inventory is the same 11 files at 155.0.8059.12 as at 152.0.7977.8**,
> read with `git grep -w 'switches::kBrowserTest'` at both tags of
> `chromium/src`, each fetched at depth 1. The three lines either side of every
> call site, 87 lines at each tag, are identical once the line numbers are
> removed; what moved is line numbers only. The two lists and both normalised
> context files are in
> [the batch](../../docs/evidence/2026-10-03-reverify-0.0.83/README.md).

**The only real behavioural delta is the memory-pressure monitor.** With the
switch, `CreateMemoryPressureMonitor` returns `nullptr`, so the browser never
fires `MemoryPressureListener` → `ChildProcess::OnMemoryPressure` → Blink cache
purge / V8 pressure. That chain fires only under **genuine OS memory pressure**
and its absence is observable only by waiting for a purge that never comes -- not
a static fingerprint bit. Compute Pressure does not expose it:
`PressureObserver.knownSources === ['cpu']`, and `observe('memory')` throws.
`[FLOATS]`

**Baseline exposure, identical in both arms -- this is the context that makes the
question near-moot:** `[FLOATS]`

- The user agent contains the literal string **`HeadlessChrome`**. That is a
  one-line detection, already present.
- Playwright passes **43 switches** plus `about:blank`. It does **not** pass
  `--enable-automation`. `--disable-blink-features=AutomationControlled` is added
  by the **MCP config layer** (`coreBundle.js:71899`), not by `chromiumSwitches`.
- `navigator.webdriver === false` -- `runtime_features.cc:377-379` maps
  `kEnableAutomation`, `kHeadless` **and** `kRemoteDebuggingPipe` to
  `EnableAutomationControlled`, and the MCP-added blink flag cancels it.
- `chrome-headless-shell` is far more exposed than full `chrome.exe`:
  `window.chrome` absent entirely, `plugins.length === 0`, SwiftShader renderer,
  and `Notification.permission === 'denied'` while `permissions.query()` reports
  `'prompt'` -- the classic mismatch tell.

**The padding alternative measures identically** -- 0 differences across 486
fields. Unknown switches are not in `kSwitchNames` and not in `kBadFlags`, so they
are web-invisible by the same mechanism. `[FLOATS]`

**No evidence any bot-detection vendor or anti-detect project references
`--browser-test`.** Zero hits across GitHub code search (rebrowser-patches,
patchright, puppeteer-extra, undetected-chromedriver, nodriver) and four web
searches spanning DataDome, Castle, CloakBrowser and BotBrowser writeups. **This
is absence of evidence, not evidence of absence** -- stated as such. The
literature's switch-detection surface is `--enable-automation`, `--headless` and
`--disable-blink-features=AutomationControlled`, all detectable via their
*effects*, and all already in play here regardless. `[FLOATS]`

**Residual risk measurement cannot rule out:** real OS memory pressure was never
induced (deliberately); headful was not tested (hard constraint, though nothing
renderer-side depends on the switch); one Chromium version; and no real
bot-detection service was exercised (local-only constraint).

## The user agent and `navigator.webdriver`, through the config alone -- measured 2026-08-19

**Asked because the maintainer asked it:** can the user agent and
`navigator.webdriver` be set to a normal browser's values *through the generated
child config*, with no Playwright driving and no init script? Measured by
driving the payload's own `cli.js` over stdio with a hand-written config and
reading both values back through `browser_evaluate`, at `@playwright/mcp` 0.0.79
/ `playwright-core` 1.63.0-alpha-2026-08-05, Chromium 152.0.7977.8
(`chromium-1237`) and Firefox 153.0 (`firefox-1539`), headless:

| Arm | `navigator.userAgent` | `navigator.webdriver` |
|---|---|---|
| chromium, nothing set | `... HeadlessChrome/152.0.0.0 Safari/537.36` | `false` |
| chromium, `browser.contextOptions.userAgent` set | `... Chrome/152.0.0.0 Safari/537.36` -- **the value we asked for** | `false` |
| firefox, nothing set | `... rv:153.0) Gecko/20100101 Firefox/153.0` | **`true`** |
| firefox, `browser.contextOptions.userAgent` set to a distinct string | `BrowserAI-probe/1.0 distinct-context-option` -- **the value we asked for** | **`true`** |
| firefox, `firefoxUserPrefs["dom.webdriver.enabled"] = false` | unchanged | **`true`** -- the pref does nothing |
| firefox, `firefoxUserPrefs["general.useragent.override"]` set -- **the control** | `BrowserAI-probe/1.0 distinct-pref` | `true` |

> ✅ *Verified 2026-10-03 @ `@playwright/mcp` 0.0.83 / `playwright-core`
> 1.64.0-alpha-1790635538000, Chrome for Testing 155.0.8059.12 (`chromium-1247`)
> and Firefox 156.0 (`firefox-1553`), headless, the same six arms through the
> payload's own `cli.js`.* **Every cell above holds with the versions moved**:
> Chromium reads `HeadlessChrome/155.0.0.0` with nothing set and the asked-for
> `Chrome/155.0.0.0` with `contextOptions.userAgent`, `webdriver` `false` both
> times; Firefox reads `rv:156.0 ... Firefox/156.0`, takes the distinct
> `contextOptions.userAgent` and the `general.useragent.override` control, and
> reports `webdriver` `true` in all four arms, `dom.webdriver.enabled: false`
> included. The reduced user agent keeps its major-then-`.0.0.0` shape at 155.
> Rig and readings:
> [the batch](../../docs/evidence/2026-10-03-reverify-0.0.83/README.md).

**Three findings, and the control is what makes the third one mean anything.**

1. **`browser.contextOptions.userAgent` works, for both families.** It is a
   plain config key: `configFromCLIOptions` maps `--user-agent` onto the same
   key, `userAgent` is declared in **both**
   `BrowserNewContextParams` and `BrowserTypeLaunchPersistentContextParams`, and
   `createPersistentBrowser` spreads `contextOptions` into the launch -- so unlike
   [`storageState`](../playwright/configuration.md#silent-config-failures) it is
   not dropped on the persistent path.
2. **Chromium's user agent is the only thing headedness changes here**, and the
   difference is the one token `HeadlessChrome` against `Chrome`. Firefox's is
   byte-identical across headedness, so Firefox needs no override for this.
3. **`navigator.webdriver` is not reachable from the config on Firefox.**
   `dom.webdriver.enabled: false` left it `true`. **The control is the row above
   it**: `general.useragent.override` set through the *same* `firefoxUserPrefs`
   object *did* take effect, so the prefs channel demonstrably reaches Firefox
   and this particular pref does not govern the flag in Playwright's build.
   Turning it off would need an init script, which is outside what a config can
   do.

**The staleness trap, stated because it is the reason not to do the obvious
thing.** A hardcoded UA goes stale the moment `browsers.json` moves, and it moves
with every `@playwright/mcp` bump -- and it fails **silently and in the wrong
direction**: a server would see `Chrome/152.0.0.0` from a browser that is
actually 154, which is a *worse* signal than an honest `HeadlessChrome`. Two
derivations avoid it and neither is free:

- **From the payload.** `browsers.json` carries `browserVersion` beside the
  revision -- `152.0.7977.8` here -- and the measured UA reports
  `Chrome/152.0.0.0`, i.e. the major followed by `.0.0.0`. So the string is
  composable with no launch. What it pins is the *shape* of Chrome's reduced UA
  (`Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like
  Gecko) Chrome/<major>.0.0.0 Safari/537.36`), which is one revision's worth of
  evidence and an assumption about a policy this repository has not measured.
- **From the browser.** Read the headless UA the browser itself produces and
  replace the token `HeadlessChrome` with `Chrome`. Every version number then
  comes from the browser and nothing can go stale -- but the value is only
  available *after* a launch, and `contextOptions.userAgent` is applied at launch,
  so it needs either a probe launch per revision or a cached value beside the
  browsers root.

**Nothing is implemented.** This entry is the research; the decision is the
maintainer's, and the wider parity measurement it belongs to is the open item in
[`../../TODO.md`](../../TODO.md). `[FLOATS]`

*Corrected 2026-10-04 (previously "**Nothing is implemented.**"), by addition:
the decision was taken and built, below.* The paragraph above is left as it was
written.

*Added 2026-12-26:* the wider parity measurement was taken against the same build
started plainly,
[at the end of this article](#what-a-server-and-a-page-can-tell-between-browserais-browser-and-the-same-browser-started-plainly----measured-2026-12-25).

### A hidden Chromium sends the headed user agent, derived from the browser -- built and measured 2026-10-04

`[FLOATS]` `@playwright/mcp` **0.0.83**, `playwright-core`
**1.64.0-alpha-1790635538000**, Chrome for Testing **155.0.8059.12**
(`chromium-1247`) and Firefox **156.0** (`firefox-1553`), each arm on a desktop
of its own that was never put on the screen.
[Evidence](../../docs/evidence/2026-10-04-behave/README.md),
[rig](../../docs/probes/2026-10-04-behave/README.md).

**The decision**, the maintainer's 6 b, in his words verbatim: *"6 b"*, whose
option b was to give a hidden Chromium the headed user agent, derived from the
browser and never written down.

**Which mechanism, measured first.** The payload's own `cli.js`, driven over
stdio with a config per arm, against a local page that echoes what it was sent,
a dedicated worker, a service worker, and a tab restored by a relaunch; one run
per arm in each of two batches:

| Arm, hidden unless named | `User-Agent`, page, worker | Service worker's script fetch | A restored tab's first request | `Sec-CH-UA` | Full version list, platform version |
|---|---|---|---|---|---|
| Nothing set | `HeadlessChrome/155.0.0.0` | `HeadlessChrome` | `HeadlessChrome` | `"Chromium";v="155", "Not(A:Brand";v="24"` | `155.0.8059.12`, `19.0.0` |
| Nothing set, headed | `Chrome/155.0.0.0` | `Chrome` | `Chrome` | The same | `155.0.8059.12`, `19.0.0` |
| `contextOptions.userAgent` | `Chrome/155.0.0.0` | **`HeadlessChrome`** | **`HeadlessChrome`** | The same | `155.0.8059.12`, **`10.0`** |
| `--user-agent` | `Chrome/155.0.0.0` | `Chrome` | `Chrome` | The same | **empty**, **empty** |
| `--user-agent`, headed | `Chrome/155.0.0.0` | Not taken | Not taken | The same | **empty**, **empty** |

So **the switch is the browser's own and covers every request from the first**,
and Playwright's context option is applied page by page, after a page exists,
so it missed what starts before one, and it states a platform version of its own
making, `10.0`, read off the user agent string. **What the switch costs**: the
high-entropy client hints, in the headers a server asks for with `Accept-CH` and
from `getHighEntropyValues`, are answered empty under any `--user-agent`, headed
or not, where an unmodified browser fills them; the full version list, the
platform version, the architecture and the bitness. The default hints are
unchanged.

**The derivation.** `chrome.exe --headless --dump-dom` on a `data:` page that
writes `navigator.userAgent` answers the headless string in 673 to 832 ms, 6 of
6 over the two batches; `HeadlessChrome/` replaced by `Chrome/` gives exactly the string the headed
browser sends, and every version in it is the browser's own.

✅ **Built 2026-10-04.** `HeadedUserAgent` asks the provisioned `chrome.exe` once
per build and keeps the answer in `browserai-user-agent.txt` inside the
revision's own directory, stamped with the executable's length and write time,
and every hidden Chromium launch carries `--user-agent` with it,
`BrowserConfiguration.HiddenUserAgent`. A headed launch carries nothing, and a
Firefox launch nothing: Firefox's user agent is the same either way. **Through
the published server, before and after**, 2 runs per mode before and 3 after:

| | Hidden, before | Hidden, after | Headed, before and after |
|---|---|---|---|
| `User-Agent`, `navigator.userAgent`, a worker's | `HeadlessChrome/155.0.0.0` | `Chrome/155.0.0.0` | `Chrome/155.0.0.0` |
| `Sec-CH-UA`, `Sec-CH-UA-Platform` | `"Chromium";v="155", "Not(A:Brand";v="24"`, `"Windows"` | The same | The same |
| Full version list, platform version | `155.0.8059.12`, `19.0.0` | Empty | `155.0.8059.12`, `19.0.0` |
| The first request of a tab a resume restored hidden | Not taken | `Chrome/155.0.0.0`, 2 of 2 | -- |

⚠️ **What is left, said and not hidden.** A page that asks for the high-entropy
hints can tell a hidden session from a visible one: it gets empty values from
the first and filled ones from the second, where before it got the same values
from both and a different user agent. And a hidden session opened while
Chromium is still being provisioned has no browser to ask, so it launches with
the browser's own user agent until its next launch; the session's log says so.
⚠️ *Corrected 2026-12-28 by addition:* it launches with what this build's Playwright has for a visible
Chromium since that day, its device *Desktop Chrome* with the version cut to the major number
(`HeadedUserAgent.Expected`), and so does a launch whose ask failed.
`HeadedUserAgentTests` holds the derivation, the kept answer and the switch, and
one arm reads a real hidden Chromium's requests.

*Run again 2026-12-25 and 2026-12-26 @ `@playwright/mcp` 0.0.88 / playwright-core 1.67.0-alpha-2026-12-17 /
Chrome for Testing 160.0.8195.19 (`chromium-1259`), by addition.* The first table holds
with `160` for `155` and `"Not)A;Brand";v="99", "Chromium";v="160"` for the brands, but
for one cell: under `contextOptions.userAgent` a restored tab's first request said
`HeadlessChrome` in 2 of 3 runs and `Chrome` in the third, taken at 94 to 100% CPU, so
whether the option arrives in time is a race. Through the published server a restored
tab's first request said `Chrome/160.0.0.0`, 2 of 2. **Asking the browser takes longer**:
1,059 to 2,658 ms in nine answers and 21,513, 16,351 and 8,078 ms in the three taken at
94 to 100% CPU, where `SessionTimes.HeadedUserAgentAskBound` gives it 30 s before the
session launches with the hidden browser's own user agent.

**Re-establish** with the rig's `raw.mjs` and `raw2.mjs` for the mechanisms, and
`behave.mjs` with `scenario=ua` and `scenario=restore` through a published
server.

**Re-establish** by driving `cli.js` with a config carrying each arm and
evaluating `JSON.stringify({ ua: navigator.userAgent, webdriver: navigator.webdriver })`.
**Keep the `general.useragent.override` arm** -- without a pref that is known to
work, a `dom.webdriver.enabled` that changes nothing cannot be told from a prefs
channel that was never wired up.

### How long the ask takes at low priority, and what running out of time cost -- measured 2026-12-26

**Measured 2026-12-26** with a copy of the provisioned Chrome for Testing 160.0.8195.19 on Windows 11
Pro 10.0.26300, an NVMe disk, a machine in ordinary use: `chrome.exe --headless --dump-dom` started
as `HeadedUserAgent` starts it, at Normal in both priorities and at Below Normal with Low disk
priority, with the browser's files in memory and with them put out of it first. *Beside* is beside
eight of the suite's browser classes running once. All 81 asks answered. Seconds, median and slowest
of 8 to 12: `[FLOATS]`

| | Normal, files in memory | Normal, files not in memory | low, files in memory | low, files not in memory |
|---|---|---|---|---|
| Alone | 0.61 / 0.78 | 0.75 / 7.01 | 1.14 / 8.95 | 1.42 / 8.10 |
| Beside | 0.70 / 1.31 | 0.83 / 6.79 | 1.28 / 7.94 | 1.64 / 15.41 |

On the same machine under a heavier load of other work the ask took 8.1, 16.4 and 21.5 s the same
day at Normal. BrowserAI gave it 30 s, and at low priority that is not a bound a healthy browser is
sure to meet.

**What running out of time cost.** A hidden session was launched with its own user agent, and the
build was remembered as one that cannot be asked, so every hidden session after it said
`HeadlessChrome` too, for as long as the background ran. Read in `HeadedUserAgent.ForAsync`, and
`HeadedUserAgentTests.AnAskThatRanOutOfTimeIsAskedAgainByTheNextLaunch` went red on it.

✅ **Changed 2026-12-26.** The ask has two minutes (`SessionTimes.HeadedUserAgentAskBound`), one that
ran out of time is asked again by the next hidden launch, three in a row at most, and launches that
waited while another asked take its outcome, so that several sessions opened at once wait for one
ask. The ask stays at low priority. **Not measured**: a spinning disk, and an ask while the machine's disk is busy for
minutes. *Added 2026-12-28 by addition:* an ask that fails in any other way, because the browser could
not be started or gave no answer, is asked again by the same rule, and the three in a row count both.
A launch whose ask failed, the first of them included, sends what this build's Playwright has for a
visible Chromium since the same day, and no longer HeadlessChrome.

`ask_rig.py` in [`docs/probes/2026-12-26-low-priority`](../../docs/probes/2026-12-26-low-priority/README.md)
re-establishes the table, and
[the evidence batch](../../docs/evidence/2026-12-26-low-priority/README.md) holds its lines.

## What a server and a page can tell between BrowserAI's browser and the same browser started plainly -- measured 2026-12-25

`[FLOATS]` `@playwright/mcp` **0.0.88**, `playwright-core` **1.67.0-alpha-2026-12-17**, Chrome
for Testing **160.0.8195.19** (`chromium-1259`), Playwright's Firefox `firefox-1588` and Firefox
**162.0.2** as installed on the machine, 2026-12-25 and 26, each arm on a desktop of its own that was
never on the screen. [Evidence](../../docs/evidence/2026-12-25-browser-parity/README.md),
[rig](../../docs/probes/2026-12-25-browser-parity/README.md). The maintainer's requirement is *"I
would like the web servers to not see the difference."*, and this entry is what the difference is.
Nothing was changed for it.

**How it was compared.** One page and three listeners on `127.0.0.1` read about 210 values out of
each browser, the TLS hello and the HTTP/2 opening included, and no outside site was asked anything.
*Plain* is the same program started with nothing but a new profile and an address. *Session* is that
browser through a published BrowserAI with a window. Two rounds of an arm, where there are two, say
which readings vary by themselves; the tables hold only what does not. They were read again on
2026-12-26 with the first page of a session kept apart from the tab a resume brings back, and no
entry changed.

⭐ **A server can tell a session from the plain browser on the first request, and what gives it
away is language, time zone, the TLS hello and what the page is allowed, never the user agent or
`navigator.webdriver` on Chromium.** What the rendering gives, canvas, WebGL and fonts, is the same
on Chromium to the last reading. *Added 2026-12-28 by addition:* two of the four are gone. The zone is the
browser's own since 2026-12-26, and the TLS hello is that of a person's own Chrome, which is not what
the plain Chromium sends ([below](#against-a-persons-own-firefox-and-chrome----measured-2026-12-28)).

### Chromium

| Channel | Plain | Session with a window | |
|---|---|---|---|
| TLS, JA4 | `t13d1518h2_8daaf6152771_4980c97edce0` | `t13d1517h2_8daaf6152771_cb7bf5808d99` | **Different by one extension**, 4832, which the main branch of BoringSSL named `server_padding` on 2026-12-26; ciphers, groups, signature algorithms and key shares are the same. JA3 is new for every connection in both, because Chromium shuffles its extensions |
| HTTP/2 opening | Settings, window update, priority, order of the pseudo-headers | The same | Same, but for the place of `accept-language` among the headers |
| `Accept-Language`, `navigator.languages` | The list Chromium has for its own interface language, which is that of Windows, each after the first with a `q` | The locale of the machine's region alone, without a `q` | **Different**, and `Accept-Language` stands before `Accept` where a plain browser puts it after `Accept-Encoding`. A session's service worker script is fetched with the plain list, so one session sends both. *Since 2026-12-26, with `--accept-lang`*: that script is fetched with the session's own locale and its language after it with a `q`, 3 of 3 sessions |
| Time zone, date and number formats | The zone of the machine's region | The zone Windows' name maps to without a region; formats of the region's locale | **Different where the two mappings differ**, below. *Since 2026-12-26 the zone is the same*, 3 of 3 sessions; the formats are still the region's |
| User agent, client hints, `webdriver` | `webdriver` `false` | The same | Same, high-entropy hints included |
| Global names of the page | 1,239 on `window`, 84 on `navigator`, 313 on `document` | 1,243, 83 and 314 | **Different**: a session has WebMCP (`document.modelContext`, `ModelContext`, `Tool`, `ToolActivatedEvent`, `ToolCancelEvent`) and lacks `navigator.globalPrivacyControl`, which reads `false` in the plain browser |
| `permissions.query`, 22 readings | `prompt` or `granted` | `denied`, but `clipboard-read` `granted` and `storage-access` `prompt` | **Different in 20 of 22**, `Notification.permission` `denied` among them. *Since 2026-12-28 in 13 of 22*: the seven a plain Chromium grants without asking read [`granted` in a session too](#what-a-page-of-a-session-may-do-without-being-asked----measured-2026-12-28) |
| Screen and window | The monitor's real size, 30-bit colour, P3 and HDR | A screen of 1920x1080 with 24-bit colour and neither; the page is exactly as large as the screen and the window, 1936x1214, larger than it | **Different**, and the session's sizes are ones no real window has. *Since 2026-12-28 the screen is [the monitor's](#the-screen-the-theme-and-the-pop-ups-of-a-session----measured-2026-12-28)*, larger than the page and the window; the colour depth, P3 and HDR are as they were |
| Colour scheme | The person's | Always light | **Different** where the person's is dark. *Since 2026-12-28 [the same](#the-screen-the-theme-and-the-pop-ups-of-a-session----measured-2026-12-28)* |
| Canvas 6, WebGL and WebGPU 15, fonts 4 readings | | The same | Same |
| Pop-up without a click | Blocked | Opens | **Different**. *Since 2026-12-28 [blocked](#the-screen-the-theme-and-the-pop-ups-of-a-session----measured-2026-12-28)*, but for one within some five seconds of a call of Playwright's |
| 400 address changes in a row | Held at 200 | All 400 | **Different** |
| Storage of a third-party frame | Its own, empty | The top site's | **Different**; the third party's cookie is sent in both |
| An audio context without a click | `suspended` | `running` | **Different** |
| A tab that is not in front | `hidden`, no focus, 4 ticks of a 100 ms timer in 5 s | `visible`, focused, 50 ticks | **Different** |
| Why a page was not kept for Back | `masked` | `null` | **Different**; neither came back whole |
| Extensions | Two addresses inside Chromium's own extensions, the PDF viewer's page and the Hangouts component, refused | The same | Same: what a page can see of a person's extensions was not looked at, because a new profile has none |
| Profile over its life | Empty at the first start; cookie, storage, caches and service worker there at the second | The same | Same, but `history.length` is 1 and 1 against 2 and 3 |

**A hidden session against one with a window** differs in three things: the high-entropy client hints
are empty, as [measured on 2026-10-04](#a-hidden-chromium-sends-the-headed-user-agent-derived-from-the-browser----built-and-measured-2026-10-04),
`screen.isExtended` is `false`, and the scrollbar takes 0 pixels where it takes 15.

**Where each comes from, one cause taken out at a time.** Through the payload's own child with a
session's config, all of it reads as it does through BrowserAI. ✅ *Measured:*

- **The config's `contextOptions` make the language, the zone, the formats, the screen and window
  sizes and all 20 permission readings.** Without that key each of them reads as in the plain
  browser. The config grants `clipboard-read`, and Playwright's `Browser.grantPermissions` answers
  every permission it does not name with a refusal: that last half is the protocol's documentation,
  and what is measured is the key.
- **`--disable-field-trial-config`, a Playwright switch, makes the TLS hello and the missing
  `globalPrivacyControl`.** A plain start with only that switch sends the session's JA4 and lacks the
  property. Chrome for Testing otherwise applies the field trials Chromium tests with, so the plain
  browser is the unusual one here, and which of the two a person's Chrome resembles is not measured.
  ✅ *Measured 2026-12-28*, one reading: the TLS hello of an installed Chrome 159.0.8154.113 is the
  session's in 21 of 21 readings, and its `globalPrivacyControl` is the plain browser's.
- **`--enable-automation` makes none of it**: without it nothing in the table moved
  ([row 152](../re-verification.md)).

*Read in the source of 1.67.0-alpha-2026-12-17 and not taken out one by one:* `--force-color-profile=srgb`
for the colour, `--disable-popup-blocking`, `ThirdPartyStoragePartitioning` under `--disable-features`, `--disable-back-forward-cache`,
`Emulation.setFocusEmulationEnabled` with the two background switches for the tab, and the light
scheme Playwright emulates when none is asked for; BrowserAI's own `--enable-features=WebMCP` for
WebMCP; and `--disable-ipc-flooding-protection` for the 400 address changes. Chromium's own
`navigation_rate_limiter.cc`, at the tag 160.0.8195.19, holds a page at 200 of them while the page is
younger than ten seconds and lets 200 more through once it is older. A plain page 5.7 s
old was held at 200, and sessions' pages of 3.9 to 4.9 s made all 400. Two plain pages of an earlier run made
all 400 too; they were slow, because Chromium counted them as hidden, and their age was not
recorded. **Not established** is what starts the audio context. Playwright makes
its own calls into a page with `userGesture: true`, which may be it, and that was not tried.

### Firefox

Playwright's own Firefox build, started plainly and through a session:

| Channel | Plain | Session with a window | |
|---|---|---|---|
| TLS, JA4; HTTP/2 opening | `t13d1517h2_8daaf6152771_3cbfd9057e0d` | The same | Same |
| `navigator.webdriver` | `true` | `true` | Same: this build says so however it is started |
| Language and formats, header included | `en-US,en;q=0.9` | The region's locale alone | **Different**; the header order is the same |
| Time zone | The zone of the machine's region | The zone without a region | **Different**, as on Chromium. *Since 2026-12-26 the same*, 1 of 1 |
| Global names | 1,033 on `window`, 59 on `navigator` | 1,035 and 60 | **Different**: WebMCP (`navigator.modelContext`, `ModelContext`, `ModelContextClient`) |
| Autoplay | `disallowed`, audio context `suspended` | `allowed`, `running` | **Different** |
| Window | 1280x915 inside | 1920x1080 inside, on the monitor's real screen | **Different** |
| Permissions 22, media 41, fonts 4, behaviour 11 readings | | The same | Same |
| Canvas | | Pixels the same | Same; the digest of the PNG is new in every run of every Firefox, plain ones included |

A hidden session's screen is 1366x768 with a page of 1920x1080 on it, and it has a WebGL context. *Since 2026-12-28
its screen is [the person's monitor](#the-screen-the-theme-and-the-pop-ups-of-a-session----measured-2026-12-28), and a session of either kind has their theme and stops a
window a page opens by itself*.

**Against an installed Firefox.** A copy of the installed 162.0.2 with a new profile, started
plainly, beside Playwright's build started plainly. Same: TLS, HTTP/2, header order, fonts, permissions, canvas pixels and storage. Different:
`webdriver` `false`; a PDF viewer with its five plugins; a pop-up without a click blocked; address
changes held at 199; a third-party frame's storage its own and its cookie not sent; a tab that is
not in front `hidden`; the person's colour scheme; no Web Serial. **Against a session** the installed
one differs in these and in all that the table above holds, and in nothing else but the sizes of a
window, its focus and the length of its history: 22 of its 32 readings of who it is are a session's, 7 of 11 behaviours, 22 of 22 permissions
and 4 of 4 of the fonts.

### Against a person's own Firefox and Chrome -- measured 2026-12-28

**The installed Firefox 162.0.2 and Chrome 159.0.8154.113, on the profiles a person uses every day,
read the rig's page once each**, and right after it, on the same screen, a plain Chromium
160.0.8195.19, a plain `firefox-1588`, and a session of each with a window, through a BrowserAI
published from `143861bf`. ⚠️ **One reading of each, and of the person's browsers only *the same* or
*different* is written down**, never a value. The HTTP/2 opening, a tab that is not in front, a second
start and the 400 address changes were not read of them.
[Evidence](../../docs/evidence/2026-12-28-own-browsers/README.md).

| | Chrome | Firefox |
|---|---|---|
| Readings compared | 275 | 262 |
| The same as the session's | 200 | 207 |
| The same as the plain start's | 239 | 219 |
| **The person's is the plain start's and the session's is not: what BrowserAI causes** | **45** | **14** |
| Only the person's differs: their settings, their profile or another build | 17 | 33 |
| All three differ | 13 | 8 |
| The person's is the session's and the plain start's is not | 6 | 2 |

⭐ **What BrowserAI causes, all of it.** On Chromium, 45 readings in seven groups:

- **what a page is allowed**: 20 of the 22 answers of `permissions.query`. Seven of them,
  `clipboard-write`, `screen-wake-lock`, `accelerometer`, `gyroscope`, `magnetometer`,
  `background-sync` and `payment-handler`, were read before the change of that same day that grants
  them to a session's pages; since then a session answers those as a plain start does. Thirteen are left;
- **the screen**: its size and the free part of it, the colour depth twice, P3, HDR, and that the
  page is as large as the screen and the window larger than it, 8 readings;
- **the colour scheme**, two readings and the request header that carries it;
- **the formats**: the locale, twice, with a date and a number written in it;
- **the place of `accept-language`** among the headers, in 2 of 3 requests. In the third the order
  differed between all three browsers;
- **names a page finds**: those of WebMCP, and `navigator.globalPrivacyControl` missing, 5 readings;
- **three behaviours**: a pop-up opens without a click, a third-party frame gets the top site's
  storage, and `history.length`.

On Firefox, 14: the language and its formats with the `accept-language` header, 11 readings; an
audio context that starts without a click, 2; and WebMCP, 1.

**Beside these the sizes of the window differ in both families, and on Chromium the languages.** All
three browsers had their own, so the comparison cannot lay them to one. What a session sets there, a
page of 1920x1080 and the locale of the region alone, stands in the tables [above](#chromium).

⚠️ **For Firefox, eleven of the 41 others are Playwright's build and no setting of a person.**
`webdriver`, `mimeTypes`, `plugins`, `pdfViewerEnabled`, a pop-up without a click, a third-party
frame's cookie and its storage, two readings of the colour scheme, and the lists of names on
`window` and `navigator` are what differed on 2026-12-25 between that build and a copy of the installed
Firefox with a new profile, which has nobody's settings. Every Firefox session is that build, so a
site can tell it from an installed one by these. Whether the person's Firefox answers as that copy did
was not compared. Of the other thirty, six are the digest of the PNG, which is new every time, and the
window's sizes, place and frame count; in the remaining 24 the session answered as the plain start
did, so they say nothing of BrowserAI.

**What this adds to 2026-12-25 and 26.** Everything BrowserAI causes here was found then against the
plain start, and nothing new was. Four things are answered:

- ✅ **The TLS hello does not give a session away against this Chrome**: 21 of 21 readings are the
  same, JA4 among them, and the plain Chromium's hello is the one that differs, in 3. The Chrome is
  one major version older than the session's browser, and one of the same version was not measured.
- ✅ **The zone is the person's in both families**, which was the repair of 2026-12-26.
- ✅ **Canvas, WebGL and fonts are the same as in the person's Chrome**, 25 of 25 readings; before,
  that was known against the plain Chromium only.
- ✅ **A Firefox with a window on a real screen has WebGL**, and the 15 readings of it are the same
  in the plain start, the session and the person's own.

An audio context without a click is no sign in Chromium against this Chrome: it answered as the
session does and not as the plain start. Why was not looked at. On the screen both browsers, plain
and in a session, read as visible and in focus and drew frames at the same pace, 2 apart in a second;
and a Chromium tab that is not in front was `hidden` in the plain start and `visible` in the
session, as on the desktop nobody sees.

#### What could still be done about it: candidates, read and not tried

*Written 2026-12-28 from `playwright-core` 1.67.0-alpha-2026-12-17 and `firefox-1588`. None of it was
decided, and none was tried.* ⚠️ *The first three were decided and built later that day, the
maintainer's 253 a, and [measured](#the-screen-the-theme-and-the-pop-ups-of-a-session----measured-2026-12-28).*

- **The colour scheme.** Playwright emulates `light` where `contextOptions` names none
  (`coreBundle.js`), and its documentation says `colorScheme: null` gives the system's. In
  Playwright's Firefox a preference of the build says light too (`ui.systemUsesDarkTheme`), so there
  BrowserAI would have to read Windows' own choice and name it. **The price**: an agent's screenshots
  follow the person's theme.
- **The screen.** `contextOptions.screen` sets what a page reads as the screen and leaves the
  viewport alone, so naming the monitor's size would mend the size and the page that fills it. The
  free part of the screen was not looked at. Colour depth, P3 and HDR are laid to
  `--force-color-profile=srgb`, which `ignoreDefaultArgs` could leave out; a screenshot's colours would
  then depend on the monitor.
- **The pop-up.** `--disable-popup-blocking` could be left out the same way. A page that opens a window
  without a click would then be stopped in a session too.
- **Language and formats.** Without `contextOptions` Chromium has its own list, header place and formats
  back, measured on 2026-12-25, so leaving out `locale` alone should do it. A site would then follow
  the language of Windows and not the region, and Playwright's Firefox would answer `en-US` on every
  machine.
- **Third-party storage.** Its switch is one name in a single long `--disable-features` of
  Playwright's, so BrowserAI would have to carry a copy of that list and follow it at every bump.
- **`globalPrivacyControl`** is missing because of `--disable-field-trial-config`. Leaving that out would
  bring the property back and trade it for the TLS hello, which is a person's Chrome's now.
- **Firefox's PDF viewer** is off by a preference of Playwright's build, `pdfjs.disabled`, which
  `firefoxUserPrefs` could turn back on, and with it presumably the plugins and formats a page reads. A PDF
  would then open in a tab where it is downloaded now.
- **Out of reach**: Firefox's `navigator.webdriver`, which that build sets however it is started; and
  WebMCP's names, which a page's own tools need. The permissions a plain Chromium would ask a person
  for stay refused by decision.

### The time zone, and why it can differ

.NET's `TimeZoneInfo.TryConvertWindowsIdToIanaId` without a region gives the zone Windows' name maps
to for the world; Chromium and Firefox take theirs from ICU, whose source looks at the region set in
Windows first. That is read, and what is measured is that both gave this machine's regional name. Read
with .NET 11.0.1 over its 144 Windows zones and 244 regions, 193 pairs of a zone and a region give
another name than the world's, and 170 regions have at least one: `W. Europe Standard Time` is
`Europe/Berlin`, and `Europe/Amsterdam` in the Netherlands; `Romance Standard Time` is `Europe/Paris`,
and `Europe/Brussels` in Belgium; `GMT Standard Time` is `Europe/London`, and `Europe/Dublin` in
Ireland. For these three the clock is the same at every hour looked at, one in six from 2020 to
2029, and only the name differs; the other pairs were not compared.

**Since 2026-12-26 BrowserAI converts with the region**, `RegionInfo.CurrentRegion`, so a session's
default zone has the name both browsers give it when started plainly. That it is the same region is
read and not measured, because a machine whose country and locale agree cannot tell the two apart:
.NET 11 and the ICU of both browsers ask Windows the same thing, `GetUserGeoID(GEOCLASS_NATION)` and
then `GetGeoInfo` for its two letters, and `wintz.cpp` is one and the same file at Chromium
160.0.8195.19 and on Firefox's release branch of 162.0.3. They part where no country is set or .NET
has no culture for it: .NET then takes the locale's region and ICU the world's name. A machine that
has Windows' switch for daylight saving time turned off reads `Etc/GMT-1` or its like in a browser,
which this conversion does not give; read, and not tried.

### A zone name Playwright's Firefox refuses ends the launch

Measured 2026-12-26 at `firefox-1588` and `chromium-1259`, over every name the conversion can give a
machine with Windows' ICU 72: 331 names, 143 zones by 244 regions. `[FLOATS]` **Chromium took all of them and
Firefox refused 15**: `Africa/Asmera`, `America/Buenos_Aires`, `America/Coral_Harbour`,
`America/Godthab`, `America/Indianapolis`, `Asia/Calcutta`, `Asia/Katmandu`, `Asia/Rangoon`,
`Asia/Saigon`, `Atlantic/Faeroe`, `Europe/Kiev`, `Pacific/Enderbury`, `Pacific/Johnston`,
`Pacific/Ponape` and `Pacific/Truk`. Playwright's part of that Firefox accepts a zone only when
`Intl.supportedValuesOf("timeZone")` holds it (`TargetRegistry.js`, `setTimezoneOverride`), and that
list has one current name per zone, `Asia/Kolkata` and `Europe/Kyiv`. `firefox-1553` has the same
line. A name it does not hold ends the launch: a session with `Asia/Calcutta` or `Europe/Kiev`
answered its first browser call with *"async initializeServer: Protocol error
(Browser.setTimezoneOverride): Invalid timezone ID"*, and `Europe/Amsterdam` and `UTC` opened.
To take it again: hand each name `TryConvertWindowsIdToIanaId` gives, over every region and
every Windows zone but `UTC`, to `browser.newContext({ timezoneId })` of the payload's `playwright-core`, one browser per
family, about four minutes together.

Seven of the 15 were the default of a machine before the region was part of the conversion: the
zones of India, Nepal, Myanmar, Argentina, Greenland and Indiana, and the one that Finland, the
Baltic states, Ukraine and Bulgaria share. So BrowserAI writes no `timezoneId` for a Firefox session
in the machine's own zone, whose browser is in it already, and a Chromium session keeps the key. A
machine set to UTC was never one of them: .NET gives `UTC` there. A caller who names one of the
older names for another machine's zone in a Firefox session is refused as before.

**`TZ` in the browser's environment is no way to set the zone.** With `TZ=Asia/Tokyo` a page and a
worker in both families, started plainly, read the machine's own zone, one start each with it and one without,
while the payload's `node` took it. Firefox's source on Windows takes ten short names from it, `UTC`
and `PST8PDT` among them, and no `Area/City` one.

### What came up beside the question

- ⚠️ **A tab that a resume brings back to a Chromium session asks its server with the browser's own
  language, and its page can run its first script with the browser's own language and time zone.** One
  session with `locale` `ja-JP` and `timezone` `Asia/Tokyo` was closed and resumed fifteen times over
  a page the browser may not keep, so that each tab brought back asked for it again: **in 14 of 15 the
  request carried the machine's own `Accept-Language`**, where the session's first request had carried
  `ja-JP`. In 1 the page's first script read the machine's language, `Intl` locale and zone. Over a page
  that came from the cache, with no request, that was 7 of 15, and in three sessions of default
  settings, resumed once each, the language in all three and the zone in one. Before it was two seconds
  old every one of these pages read the session's values. The first page of a session read them at once in all six
  that were looked at, and in Firefox all eleven tabs brought back did; what Firefox's asked their
  server with was not measured.
  So a site can answer a resumed session in another language than before, one that asks the page once,
  as it starts, keeps the wrong answer, and a run that passes `locale` or `timezone` to test another
  market meets both.
  **Why**, read in Playwright's source: `--restore-last-session` has Chromium open the tab as it starts, and
  Playwright sets both per page once it has attached. It makes a new page wait for that, with
  `waitForDebuggerOnStart`, and cannot do so with one that is already running; Firefox it tells for the
  whole browser context at once. It is the gap measured
  [for the user agent on 2026-10-04](#a-hidden-chromium-sends-the-headed-user-agent-derived-from-the-browser----built-and-measured-2026-10-04).
  BrowserAI writes both settings into the child's configuration before the browser is started and makes
  no call in between, so no order of its calls would close it. **What the command line can do**, measured
  in the payload's own child on one profile, fifteen restarts each and not through a session: with
  `--accept-lang=ja-JP` every tab brought back asked with `ja-JP,ja;q=0.9` and every first script read
  `ja-JP` as its language, while the `Intl` locale and the zone were still the machine's in 4 of 15.
  With `--lang=ja-JP` beside it, over the page from the cache, they were in 7 of 15, the locale then `ja`. There is no
  switch for the zone: no text with `time-zone` in it stands in Chromium 160's `chrome.dll`, where
  `accept-lang` does, and its ICU asks Windows alone. Nor can the tab be held back that way:
  a launch with a profile waits for a first page, so `--no-startup-window` would leave it waiting; that was
  read and not tried. An open row of the [hazard index](../../HAZARDS.md#hazard-index).
  ✅ **Since 2026-12-26 every Chromium launch carries `--accept-lang` with the session's locale**, and
  the same session was closed and resumed again through BrowserAI, fifteen times over each page: all 15
  tabs that asked again asked with `ja-JP,ja;q=0.9`, and all 30 first scripts read `ja-JP` as their language.
  The `Intl` locale and the zone were still the machine's in 4 of 15 and, from the cache, in 2 of 15.
  In three sessions of default settings, resumed once each, the tab brought back read language, `Intl`
  locale and zone as the session has them, where the language was wrong in all three before; the zone
  no longer can be, because the [default is the browser's own](#the-time-zone-and-why-it-can-differ).
  *Corrected 2026-12-26 (previously "In 2 of 13 Chromium sessions with a locale of their own, a page read
  the browser's own language when it started, and the session's a while later, without being loaded again",
  of the session's first page): the rig wrote the readings of the tab brought back over those of the
  first page, which the age each page now sends with them showed.*
- ⚠️ **Granting `clipboard-read` turns seven other permissions from `granted` into `denied`**, for a
  page of a Chromium session: `clipboard-write`, `accelerometer`, `gyroscope`, `magnetometer`,
  `background-sync`, `payment-handler` and `screen-wake-lock` read `granted` in the plain browser
  and in the payload's child without the key. So a page's own copy button may be refused in a session.
  That was not tried, because a copy that went through would have replaced what the person at the
  machine had on the clipboard. ✅ *Changed 2026-12-28*: BrowserAI
  [names the seven too](#what-a-page-of-a-session-may-do-without-being-asked----measured-2026-12-28),
  and each reads `granted` in a session.
- **Two remarks in `BrowserConfiguration` said what a Chromium does without `locale` and without
  `timezoneId`, and neither holds at 160.** It does not fall back to `en-US` whatever the machine is,
  and an absent zone gives the zone's name and not only its offset; both are corrected there. The
  Firefox build does answer `en-US`.
- **A plain Chrome for Testing loads no page at its first start in a new profile** on this machine,
  and loads at the second. With `--disable-field-trial-config` it loaded at the first, one of one.
  The rig starts it again; no session showed it.

### Codecs and protected video, out of the same readings

*Added 2026-12-28.* The page asked every browser what it plays, with `canPlayType`, and which
protection it has, with `requestMediaKeySystemAccess` for a protected H.264 video, and nobody had read
the answers out. In [the same evidence](../../docs/evidence/2026-12-25-browser-parity/README.md), all
23 files of Chromium alike, plain and session, with a window and hidden, and all 13 of Firefox alike:

| Asked | Chromium | Firefox |
|---|---|---|
| H.264 (`avc1.42E01E`), HEVC (`hvc1.1.6.L93.B0`), AV1, VP9 | `probably` | `probably` |
| AAC (`mp4a.40.2`), Opus | `probably` | `probably` |
| FLAC | `probably` | `maybe` |
| Dolby Digital Plus (`ec-3`) | no | no |
| Widevine | refused, `NotSupportedError` | no answer within 4 s |
| PlayReady | refused, `NotSupportedError` | refused, `NotSupportedError` |
| Clear Key, the control | granted | granted |

⭐ **So the browser BrowserAI brings has the licensed codecs, and what it lacks is protected video.**
It is Chrome for Testing, whose builds
[turn them on](https://chromium.googlesource.com/chromium/src/+/refs/tags/160.0.8195.19/build/config/features.gni)
as Google Chrome's do, read at the tag of this version (`proprietary_codecs`). Chromium's code for
Widevine is in the build, and the module that plays the video is not in the download: Google Chrome
159.0.8154.113 on the same PC has a folder `WidevineCdm` beside its program, and `chromium-1247` and
`chromium-1259` have none.

**Not measured:** that a video plays. `canPlayType` is the browser's own word, and a page that asks
Playwright's Firefox for Widevine was not watched for longer than those 4 s.

### What this could not show

- **WebGL in a Firefox with a window**: on a desktop that is never on a screen it has none, in all
  three ways of starting it. ✅ *Read 2026-12-28 on a real screen*: it has one, the same in a session.
- **Focus and frames on a real monitor**, for either browser with a window. ✅ *Read 2026-12-28*, one
  reading of each ([above](#against-a-persons-own-firefox-and-chrome----measured-2026-12-28)).
- **Visited links and autofill.** The page reads neither: a browser answers a page the same for a
  visited link as for any other, and offers autofill to a person at a form and not to a script. That
  is why there is nothing here to compare, and it was not tested.
- **A person's own browser**: their profile's extensions, history and settings, their Chrome, which
  was not started because a Chrome started from anywhere writes to the registry key the person's own
  keeps its preference checksums in, and anything their Chrome adds to Chrome for Testing. The rig's
  `own.mjs` reads the same channels from a browser the person opens, and until that has been done the
  item stays open in [`../../TODO.md`](../../TODO.md). ✅ *Done 2026-12-28*
  ([above](#against-a-persons-own-firefox-and-chrome----measured-2026-12-28)). What a page can see of a
  person's extensions is still not looked at by name: the page asks for two addresses inside
  Chromium's own.
- **HTTP/3, a resumed TLS session, the TCP level, and WebRTC through an outside server**: nothing of
  the rig speaks them.

**Re-establish** with the rig's `run.py`, a few arms to a run, and `compare.py --pairs`. Keep two
rounds of at least one arm: without them a reading that varies by itself counts as a difference.

## What a page of a session may do without being asked -- measured 2026-12-28

**Measured 2026-12-28** at Chrome for Testing 160.0.8195.19 (`chromium-1259`), `@playwright/mcp`
0.0.88 and `playwright-core` 1.67.0-alpha-2026-12-17, without a window. One page on `127.0.0.1` asked
`navigator.permissions.query` for 42 permissions: in that Chromium started plainly with a new profile,
and in a session through the published server, before and after the change of that day. **Only the
states were read.** Nothing was copied, locked or registered, because the person at the machine was
working on it. `[FLOATS]`

| Permission | Plain | Session, before | Session, since |
|---|---|---|---|
| `clipboard-read`, and `clipboard-write` with `allowWithoutGesture`, which is one permission in Chromium | `prompt` | `granted` | `granted` |
| **The seven**: `clipboard-write`, `screen-wake-lock`, `accelerometer`, `gyroscope`, `magnetometer`, `background-sync`, `payment-handler` | `granted` | `denied` | **`granted`** |
| **Three more**: `background-fetch`, `keyboard-lock`, `pointer-lock` | `granted` | `denied` | ⚠️ `denied` |
| `storage-access`, asked by a page about its own site | `granted` | `prompt` | `prompt` |
| `camera` and `midi`, each also in the form that asks for more, `captured-surface-control`, `display-capture`, `geolocation`, `idle-detection`, `local-fonts`, `local-network`, `local-network-access`, `loopback-network`, `microphone`, `notifications`, `persistent-storage`, `push`, `web-app-installation`, `window-management` | `prompt` | `denied` | `denied` |
| `periodic-background-sync`, and `fullscreen` with `allowWithoutGesture` | `denied` | `denied` | `denied` |
| `ambient-light-sensor`, `bluetooth`, `hand-tracking`, `nfc`, `smart-card`, `speaker-selection`, `system-wake-lock`, `top-level-storage-access`, `web-printing` | `TypeError`: this build has no such name | The same | The same |

**Why BrowserAI has to name them.** Playwright turns `contextOptions.permissions` into the protocol's
`Browser.grantPermissions`, which refuses whatever it does not name. So the list is all a page gets
without asking, and not an addition to what Chromium gives.

⚠️ **Playwright has no name for the three.** Its table for Chromium has 18 names, read in
`playwright-core/lib/coreBundle.js` (`doGrantPermissions`), and any other ends the launch with
`Unknown permission`. So a page that holds the mouse pointer, as a 3D viewer or a game does, catches
the keyboard in full screen or downloads in the background is refused in a session where a plain
Chromium lets it. That each call fails is what the state says and was not tried.

**`storage-access` is not named, although Playwright could.** It is the permission of a frame of
another site to reach its own cookies, for which a plain Chromium asks, and a grant would hold for
those frames too. Whether a session treats a page's own site any differently was not tried.

**The three sensors are one permission underneath.** Playwright maps each of their names, and
`ambient-light-sensor`, to the protocol's `sensors`.

**Firefox takes one of the eight.** Playwright's table for it has six names, `geolocation`,
`persistent-storage`, `push`, `notifications`, `screen-wake-lock` and `local-network-access`, and any
other name ends the launch, [measured with `clipboard-read`](../playwright/configuration.md#silent-config-failures).
A Firefox session is given no list, and its pages have what Firefox gives them.

**Re-establish** with `PagePermissionTests.APageOfAChromiumSessionMayDoWhatAPlainChromiumAllowsWithoutAsking`,
which starts the plain browser beside the session on every run and prints both columns. A plain Chrome for
Testing loaded nothing at its first start in a new profile and loaded at the second, and at the first
with `--disable-field-trial-config`, which a session has too and the arm uses. All 42 states were the
same with it and without it.

## The screen, the theme and the pop-ups of a session -- measured 2026-12-28

**Measured 2026-12-28** at Chrome for Testing 160.0.8195.19 (`chromium-1259`), Firefox 162.0
(`firefox-1588`), `@playwright/mcp` 0.0.88 and `playwright-core` 1.67.0-alpha-2026-12-17, on a PC with
three monitors, the main one of 3840x2160 at 100 %, and Windows' apps in the dark theme. Two pages of
one site on `127.0.0.1`, through the payload's own child with a session's config, without the three
settings and with them, hidden and with a window on a desktop nobody sees.
[Rig](../../docs/probes/2026-12-28-page-settings/README.md),
[evidence](../../docs/evidence/2026-12-28-page-settings/README.md). It is the maintainer's 253 a, in
[`DECISIONS.md`](../../DECISIONS.md#what-a-site-sees-of-the-persons-windows-decided-2026-12-28). `[FLOATS]`

| What the page reads | The person's own browser | A session, before | A session, since |
|---|---|---|---|
| Screen, Chromium | 3840x2160, of which 3840x2112 is free | 1920x1080 and all of it free: exactly the page's size | **3840x2160**, and all of it free |
| Screen, Firefox with a window | 3840x2160, of which 3840x2112 is free | The same | The same: it is given no screen |
| Screen, hidden Firefox | | ⚠️ 1366x768, under a page of 1920x1080 | **3840x2160**, and all of it free |
| Theme, `prefers-color-scheme` | The one Windows has | `light` | **The one Windows has** |
| Theme in the request header, Chromium | The one Windows has | ⚠️ `dark` in the first page's second request, in an isolated tab and in a reopened one, and `light` in a second tab: Windows' wherever Playwright's had not taken over | **The one Windows has**, in every request |
| A window the page opens as it loads, or seven seconds after the last click | Stopped | Opened | **Stopped** |

The first column is [the parity measurement](#what-a-server-and-a-page-can-tell-between-browserais-browser-and-the-same-browser-started-plainly----measured-2026-12-25)'s
and the reading of [a person's own two](#against-a-persons-own-firefox-and-chrome----measured-2026-12-28).
The page's own size, the window's size and its place are the same with the settings as without them. ⚠️ Two later readings of a Firefox
are not: its window is 40 px taller in a page that a click opened and after a `browser_resize`, once a window has been stopped, for which
Firefox shows a bar of its own; whether that bar is the cause was not looked at. The settings hold in a second tab, in a tab in an isolated context
and in the tabs a restart brings back.

**What is written**, by `BrowserConfiguration`: `contextOptions.screen` with the main monitor's physical
pixels, where it is larger than the page in both directions; `contextOptions.colorScheme`; and for the
pop-ups `--disable-popup-blocking` in Chromium's `ignoreDefaultArgs` and `dom.disable_open_during_load`
in Firefox's preferences. Monitor and theme are read each time a session's browser is about to start
(`WindowsLook`). ⚠️ **Three cases have another screen**: a page as large as the monitor or larger, and a
PC with no monitor to read or in a remote session, leave Chromium's as it was; a hidden Firefox gets the page's own
size there, because without the key it names 1366x768 whatever the monitor is; and a Firefox with a
window never gets the key, because without it it answers what the person's own does, the taskbar's part
taken off included.

**Nothing else moved.** [The parity rig](../../docs/probes/2026-12-25-browser-parity/README.md) read the published
build before and with the settings, 266 to 297 readings an arm: apart from what the machine's load decides and
the picture hash that a Firefox makes anew at every start, the screen, its free part, whether window and page fit
it, the theme with its header and the pop-up without a click are all that differ. **Of the 45 readings in which a
session's Chromium differed from the maintainer's own Chrome, seven are gone by that, and of the 55 for Firefox three**, reckoned
from the two comparisons and not read again beside his.

**What an AI does still opens a window**, 2 of 2 browsers, hidden and with a window: its click on a
button and on a link with `target=_blank`, a window opened 1.5 s after the click, `browser_evaluate`,
and `browser_run_code_unsafe` by a function and by a click. **What is stopped now**, as in a person's
browser: the second window of one click, one opened 7 s after the click, and one from a
`browser_evaluate` that waits 7 s first. ⚠️ **A page can still open one by itself for about five seconds
after any call of Playwright's into it**, because Playwright makes its calls with `userGesture: true`: a
page that opened a window 0.3 s after it had loaded got it, with `navigator.userActivation.isActive`
`true` that no click had caused. ⚠️ **No answer and no console message says that a window was stopped**:
the console held 0 messages. The note on `browser_tabs` says so.

**`browser_emulate_media` goes over it for one tab**: `light` and `dark` each took, and `null` gave the
theme of Windows back in both browsers.

⚠️ **What a site can still tell of these three.**

- **After `browser_resize` the screen is the page's size again**, 1200x800 for both after a resize to
  that: Playwright sets the two together (`setViewportSize`). A session opened with its own `viewport`
  keeps the monitor's.
- **A window a page opens with a size of its own**, `width=240,height=180` in the rig, reads that size as
  its screen in Chromium, for the same reason. What it read before was not looked at.
- **The free part of the screen is all of it** in Chromium and in a hidden Firefox, where a person's
  taskbar takes some: Playwright has no key for it. A person whose taskbar hides itself reads the same.
- ⚠️ **At a hidden Chromium's restart the first script of a restored tab can read a screen of 800x600**, under a
  page of 784x505, before Playwright reaches the tab: 3 of the 7 restarts looked at, with the settings and
  without them. The theme is right from that first script, because Chromium reads it itself.
- **Colour depth 24 where the person's screen has 30, and no P3 or HDR**, from Playwright's own
  `--force-color-profile=srgb`, which was left alone.

**Re-establish** with the rig's arms `chromium-hidden-now` and `-dark`, the same with `window` and with
`firefox`; `WindowsLookTests.APageOfASessionReadsThePersonsScreenAndThemeAndOpensNothingByItself` reads
the published server without a window on every run.
