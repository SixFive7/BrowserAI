<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Profile directories, fallback, and native dialogs

**Versions in force** unless an entry says otherwise: Windows 11 Pro 26200 · Chrome for Testing 152.0.7977.8 (`chromium-1237`) · system Google Chrome 151.0.7922.138 · `@playwright/mcp` 0.0.79 · `playwright-core` 1.63.0-alpha-2026-08-05.
Measured on [the reference machine](../README.md#the-reference-machine).

Measured 2026-08-15. **The idea of deliberately poisoning a profile directory to
make an unwanted Chrome fail to start is refuted empirically, not merely from
source.**

**Path occupied by a file** → `RecursiveDirectoryCreate` fails →
`GetDefaultUserDataDirectory` fallback → **8 healthy processes, still running at
25 s**. MCP `initialize` and `browser_navigate` both returned OK. **The poisoning
is completely invisible to the MCP client.** Message window titled with the
fallback path. Not registered for restart. `[FLOATS]`

**Existing directory with a deny-all DACL** → **exits at ~2.5 s with code 21**
(`CHROME_RESULT_CODE_PROFILE_IN_USE`). **No fallback** -- the default profile
directory was never created. No dialog, no message window. **This is a different
code path from the file case**: `RecursiveDirectoryCreate` succeeds on an
existing directory, so there is no fallback; the singleton lock then fails and
Chrome fails closed. `[FLOATS]`

> ✅ *Verified 2026-10-03 @ Chrome for Testing 155.0.8059.12 (`chromium-1247`),
> `@playwright/mcp` 0.0.83, with one figure corrected (previously "exits at
> ~2.5 s").* **The file case still falls back invisibly**: through the payload's
> own `cli.js`, headless, with `userDataDir` naming a file, `initialize` and
> `browser_navigate` answered without error, and at 30.7 s seven processes were
> running with a message window titled with
> `%LOCALAPPDATA%\Google\Chrome for Testing\User Data`, not registered for
> restart. **The deny-all directory still exits 21 with no fallback and no
> window**, and it now does so **154 ms** after the launch. The arms and their
> logs: [the batch](../../docs/evidence/2026-10-03-reverify-0.0.83/README.md).

> *Corrected 2026-12-26 @ Chrome for Testing 160.0.8195.19 (`chromium-1259`) / `@playwright/mcp` 0.0.88 /
> playwright-core 1.67.0-alpha-2026-12-17
> (previously "The file case still falls back invisibly" and "The poisoning is completely
> invisible to the MCP client").* **The file case raises a modal box first, headless too, and
> the launch waits behind it.** Through the payload's own `cli.js`, headless, with `userDataDir`
> naming a file, on a desktop of its own that nobody looks at: *Failed to create data directory*
> was up, one browser process stood beside its crash handler, and `browser_navigate` answered
> only with the launch's timeout, after 180 s at the default and after 40 s with
> `launchOptions.timeout` at 40000. **Neither side has moved since October**: `@playwright/mcp`
> 0.0.88 and 0.0.83, each with `chromium-1259` and with `chromium-1247`, gave the same, 6 of 6.
> **Once the box is closed, everything the two entries above describe is what follows**: with
> `WM_CLOSE` posted as soon as it was up, the call answered in 1.8 and 2.0 s, one browser, one
> GPU, three renderer and two utility processes ran on the fallback profile, no window was
> visible and nothing was registered for restart, 2 of 2. So the client sees nothing of the
> fallback and all of the wait. October's arm answered in 5.4 s with those same processes and
> looked for windows once, 30.7 s after the launch, on a desktop a person was using; that
> somebody closed the box in those seconds would explain it, and it was not recorded.
> Chromium shows the box itself with no check for headless or for `--noerrdialogs`, which
> headless sets (`MaybeShowInvalidUserDataDirWarningDialog`,
> `chrome/browser/ui/startup/bad_flags_prompt.cc:401`, called from
> `chrome/browser/chrome_browser_main.cc:1311`, at 160; the same code at 155). **The deny-all
> directory still exits 21**, after 207 ms and with no window. That it does not fall back
> rests on October's run: in this one the fallback folder was there before the launch.

## Chromium's cookie store, and what it takes to read one -- measured 2026-08-18

**Measured 2026-08-18 @ Chrome for Testing 152.0.7977.8 (`chromium-1237`) /
`@playwright/mcp` 0.0.79 / `playwright-core` 1.63.0-alpha-2026-08-05 / Windows 11
Pro 26200.** **This entry exists because the sentence it replaces had none of
that.** *"The agent runs as the same Windows user, so DPAPI decrypts for it"* is
the argument that removed BrowserAI's entire `(tool, mode)` permission layer on
2026-08-18; it was repeated in six documents and terminated in a `kb/` line with
no date, no version and no method. The specific unasked question was **App-Bound
Encryption** -- Chrome 127+ wraps the DPAPI key in a second layer bound to the
browser's own code identity, precisely to stop another process on the same
machine doing this. **The argument holds. ABE is not in play here.** `[FLOATS]`

**The subject was a session BrowserAI configures**, created under the
repository's own scratch tree and nothing else: a `headless` child on the
generated config, navigated twice to a **loopback** HTTP server that set
`Set-Cookie: browserai_probe=...; Max-Age=86400`, confirmed live through
`document.cookie`, then closed with `browser_close` so the store was flushed.
**No profile outside that directory was read**, and the reader refuses any path
outside it by construction.

**What the profile holds.** 162 files, of which two matter:
`profile\Local State` (4,185 B) and `profile\Default\Network\Cookies` (20,480 B).

**What was measured, from a second process running as the same user:**

| Question | Answer |
|---|---|
| `os_crypt` keys in `Local State` | `audit_enabled` and `encrypted_key`. **Nothing else** |
| `os_crypt.app_bound_encrypted_key` | **absent** -- no ABE key was ever created for this profile |
| `encrypted_key` shape | 317 B, ASCII prefix `DPAPI`, remainder a DPAPI blob |
| Cookie row's scheme tag | **`v10`** -- the AES-256-GCM-under-DPAPI scheme. **Not `v20`**, which is what ABE writes |
| `CryptUnprotectData`, no entropy, no prompt struct, `dwFlags` 0 | **succeeded**, returning a **32-byte (256-bit)** master key |
| AES-256-GCM over the cookie's `encrypted_value` | **succeeded**: 90 B → 59 B of plaintext |
| The plaintext | a **32-byte prefix** and then the cookie value byte for byte |

**So the answer to *what exactly is required* is: DPAPI alone.** No elevation, no
COM, no service, no admin -- one `crypt32!CryptUnprotectData` and one AES-GCM,
against files the calling agent chose the location of. The 32-byte prefix on the
plaintext is Chromium's domain binding; it changes what a reader must skip and
nothing about whether it can read.

> ✅ *Verified 2026-10-03 @ Chrome for Testing 155.0.8059.12 (`chromium-1247`),
> `@playwright/mcp` 0.0.83, through a `headless` session of a BrowserAI published
> from `5f1166c`.* **Every row of the table holds**: `os_crypt` holds
> `audit_enabled` and `encrypted_key` and nothing else, no
> `app_bound_encrypted_key`, a 317-byte `DPAPI`-prefixed key that
> `CryptUnprotectData` turns into 32 bytes, scheme tag `v10`, and AES-256-GCM
> recovering the cookie: 101 B to 70 B, the value after a 32-byte prefix. **The
> prefix was checked this time and it is the SHA-256 of the cookie's host**,
> `127.0.0.1`, which is what *domain binding* above means. The cookie was set by a
> loopback server and read from a second process against a copy, as before:
> [the batch](../../docs/evidence/2026-10-03-reverify-0.0.83/README.md).

⚠️ **The stronger form of the result, and the reason it is not "ABE could not
possibly apply here".** `elevation_service.exe` **is present** in the provisioned
`chrome-win64` tree, and this machine **does have** a registered
`GoogleChromeElevationService` -- from the operator's own Google Chrome 151 under
`C:\Program Files`, stopped. So the ABE machinery exists on this machine and the
provisioned browser still produced a DPAPI-only key and a `v10` cookie. The
measurement is therefore about what a **zip-provisioned Chrome for Testing under
a custom `--user-data-dir`** does, not about what is installable. **What has not
been measured is the converse** -- whether any configuration of this browser
*would* produce `v20` -- and nothing here should be read as saying it cannot.
`[FLOATS]`

**How to re-establish.** Create the session as above; read
`os_crypt.encrypted_key` out of `Local State`, base64-decode it, drop the 5-byte
`DPAPI` prefix and pass the rest to `CryptUnprotectData`; read
`Default\Network\Cookies` **against a copy, read-only** (`node:sqlite` does it
with no dependency); split `encrypted_value` as 3-byte tag, 12-byte nonce,
ciphertext, 16-byte tag, and decrypt with the recovered key. **Check
`app_bound_encrypted_key` and the row's scheme tag first** -- they are what says
which scheme is in force, and a decrypt that fails without them looks like a
broken script, not like ABE.

## The dialog hazard -- worse than "a dialog appears"

**Chrome's "Failed to create data directory" box blocks startup entirely until
dismissed.** Measured on a short direct launch: at 6 s there was **one process,
no renderers, no GPU, and no registration**, with a visible `#32770` dialog. After
posting `WM_CLOSE`: **10 processes and registration**. `[FLOATS]`

> ✅ *Verified 2026-10-03 @ Chrome for Testing 155.0.8059.12 (`chromium-1247`),
> with one count corrected (previously "10 processes").* The dialog, titled
> *Failed to create data directory* with one OK button, was visible 215 ms after
> a direct launch against a path occupied by a file. At 6 s: **one browser
> process and nothing else**, the dialog the only visible window, no restart
> registration. After `WM_CLOSE`: **11 processes** (one browser, one GPU, seven
> renderers, two utility) and a registration of 157 characters. ⚠️ **What a
> dismissed dialog leads to is a headed browser on the fallback profile**: four
> seconds after the close, a visible *about:blank - Google Chrome for Testing*
> window was up, and the fallback directory had been created. This arm puts two
> windows on the screen and was run with the maintainer at the desk; what
> appeared and for how long is in
> [the batch](../../docs/evidence/2026-10-03-reverify-0.0.83/README.md).

- `--noerrdialogs` does **not** suppress it. A suppressing switch was not
  identified. `[UNVERIFIED]`
- *Corrected 2026-12-26 (previously "Playwright's full arg list produced **no dialog at all**
  in the poisoned run -- so the hazard is configuration-dependent and will not show up in every
  test"):* Playwright's full argument list, headless, raises it as well, 9 of 9 launches,
  [above](#profile-directories-fallback-and-native-dialogs). A direct launch the same day had it
  up after 282 ms and stood at one browser process at 6 s; after `WM_CLOSE` 11 processes and a
  headed window on the fallback profile.
- The dialog is class `#32770` and owned by a known PID, so it is findable and
  dismissable -- a usable mitigation, though prevention is better.
- *Added 2026-12-28 by addition:* **BrowserAI prevents it since that day.** Before each browser
  server it makes the profile folder where it is missing and a file in it, and refuses in words when
  Windows does not let it, which takes the box, the fall-back and the exit with code 21 away for a
  session's own folder (`ProfileFolder.WhyUnusableAsync`).

**This is the third native-dialog trap found this week**, after Firefox's
profile-lock modal (blocking up to 180 s;
`DEFAULT_PLAYWRIGHT_LAUNCH_TIMEOUT = 3 * 60 * 1e3`) and the same dialog reaching
a live desktop during measurement. The pattern is general enough to be
a rule: **the child's failure modes include GUI dialogs on a headless server, so
BrowserAI must validate every path it hands the child before launch.**

> ⚠️ `[UNVERIFIED]`, deliberately not tested: with `channel: "chrome"` and an
> unusable user-data-dir, Playwright's Chrome falls back to the **personal**
> profile, where `ProcessSingleton` forwards its command line to the
> already-running personal Chrome and exits. Running it would have driven the
> operator's own browser. It follows directly from the fallback and singleton
> behaviour both measured above, and it is a further argument for launching the
> Chrome for Testing build BrowserAI **provisions** instead of
> `channel: "chrome"`. **Provisioned, not bundled**: ["our own" means the build
> BrowserAI manages, never one shipped inside the
> installer](../../DECISIONS.md#processes-browsers-and-session-modes) -- the installer carries no
> browser at all.

## A crash's minidump stays in the profile, and nothing sends it anywhere -- measured 2026-12-25

`[FLOATS]` Chrome for Testing **160.0.8195.19** (`chromium-1259`), `@playwright/mcp`
**0.0.88**, `playwright-core` **1.67.0-alpha-2026-12-17**, Windows 11 Pro 10.0.26300, a
hidden session through a published BrowserAI on a desktop of the rig's own.
[Evidence](../../docs/evidence/2026-12-25-crash-dump/README.md),
[rig](../../docs/probes/2026-12-25-crash-dump/README.md).

**The question is the maintainer's 133 a of 2026-10-13**: a Chromium that crashes writes a
minidump of the crashed process into the session's profile although Playwright passes
`--disable-breakpad`
([found that day](../playwright/configuration.md#chrome-for-testing-samples-its-own-stacks-and-the-sampler-can-crash-the-browser----measured-2026-10-13)),
the memory in it may hold a login's state, and whether Chromium sends it anywhere was not
checked.

⭐ **It does not.** Under the configuration BrowserAI writes, Crashpad kept every dump as
`pending` with no upload tried, after the crash and for the minute after the next start in
the same profile, and its handler opened no connection of any kind.

**What the database read**, `Crashpad\settings.dat` and `Crashpad\metadata` in the profile,
once before the crash and again after each step:

| Moment | Uploads allowed | Reports | Upload attempts | Crash handler |
|---|---|---|--:|---|
| Before the crash | No | None | -- | Running, no `--url` |
| 30 s after the browser process was crashed through `Browser.crash` | No | One, `pending` | 0 | Gone within 3 s |
| 60 s after the next start in the same profile | No | The same one, `pending` | 0 | A new one, no `--url` |
| 29 s after a page was crashed through `Page.crash` | No | Two, both `pending` | 0 | The same |
| After `browserai_close` | No | Two, both `pending` | 0 | Gone |

`browserai_destroy` deleted the profile and both dumps with it.

**With a window it is the same**, the session repeated on 2026-12-26 with `headed: true` on a
desktop that was never on the screen: both dumps `pending` with no upload tried at the same five
moments, uploads not allowed, no `--url` on any crash handler and not one event of theirs in the
trace. The first start in a new profile ran two handlers, the second of them watching the first;
both were gone within 2 s of the crash.

**Which process crashed**, read out of each dump by
[`dumpsig.py`](../../docs/probes/2026-10-13-stack-profiler/dumpsig.py): the first is of the
browser process, `ptype` `browser` and the browser's own pid, 3,111,184 bytes; the second is
of the page's renderer, `ptype` `renderer`, 1,143,488 bytes. A run an hour and a half earlier
gave 3,112,832 and 1,141,936 bytes and the same states, and the session with a window
3,510,720 and 1,115,888.

**What the processes opened**, read from Windows' own event trace of TCP, UDP, Winsock and
name lookups, by pid and by each process's own lifetime:

- **The two crash handlers: nothing.** Neither has a single event in the trace.
- **The browser's network process, the only one of the browser's that opened anything**, at
  each start: the rig's own page on `127.0.0.1`; two name lookups; a probe to
  `[2001:4860:4860::8888]:443` that carries no data; and one address of Google's on port 443,
  to which it sent 6,587 bytes at the first start and 11,355 at the start after the crash,
  in all, against 704,890 for the compressed dump the control below sent. Over the four starts of the other arms it sent 9,285
  to 13,603 bytes there, and 9,214 and 13,515 over the two of the session with a window. Chromium's own net log of two of those names the address,
  `www.google.com`, and what was asked of it: `/complete/s`, `/async/newtab_ogb` and, at the
  first start, `/async/ddljson`, the new-tab page's own requests, and nothing of a crash.
- **Windows Error Reporting took nothing either**: no `Application Error` and no `Windows
  Error Reporting` event for the crashes, and no new report folder. Read off the Application log
  and the report folders, and the log again on 2026-12-26: 35 events between 2026-12-25 21:00Z and
  2026-12-26 04:41Z, none during any of the four runs. The log does show a browser's crash when
  Windows gets it: a Firefox of another run that ended with `0x80000003` is in it. No copy of that reading is in the evidence.

**Why, and the two controls that show it.** Crashpad uploads when its handler was given an
address, and when the database allows it. The session's handler has no address: Chrome for
Testing is built without Google Chrome's, and the one other way to give it one, the variable
`CHROME_CRASHPAD_SERVER_URL`, is not among the variables BrowserAI passes to a child. Two
arms of the payload's own child, started on 2026-12-26 with that variable naming a server of
the rig's own on `127.0.0.1`, show the rest:

| Arm | Uploads allowed | After the crash |
|---|---|---|
| With an address | No, the default of a new profile | The report set to `completed` with no attempt, and no request at the server |
| With an address, the database's bit set by the rig | Yes | One attempt: a `POST` of 704,890 bytes of gzip arrived at the server, the report `completed` and uploaded, and the trace shows the crash handler's own pid sending 705,496 bytes |

The second is what makes the rest a finding: the same browser, crashed the same way, does
send its dump once both conditions hold, and both the server and the trace see it.

⚠️ **What this does not cover.** `CrashUploadTests` below reads a hidden session only. A dump's life past the minute after the next start was not
watched; Crashpad's own retry, every 15 minutes, runs in its upload thread, which a handler
without an address does not start (read in the source at 160.0.8195.19, not measured). Google's crash
address, `https://clients2.google.com/cr/report`, stands in `chrome.dll`; what else in Chromium
sends to it was not looked at or provoked. Firefox was not asked:
no minidump of a Firefox session is known here.

**What holds it**: `CrashUploadTests` starts a real session and reads the crash handler's
command line and the profile's settings, so a Chromium roll that gives Chrome for Testing an
address, or allows uploads in a new profile, is a red build.

**To re-establish it**, run the rig as its README says and read the traces it takes; row 238
of [the re-verification index](../re-verification.md) says when.

## What a step back to an older browser does to a profile -- measured 2026-12-28

`[FLOATS]` Chrome for Testing **155.0.8059.12** (`chromium-1247`) and **160.0.8195.19**
(`chromium-1259`), Firefox **156.0** (`firefox-1553`) and **162.0** (`firefox-1588`), which are the
browsers of BrowserAI 2.0.0 and 2.1.0, with the switches of `playwright-core`
1.64.0-alpha-1790635538000 and 1.67.0-alpha-2026-12-17, on Windows 11 Pro 10.0.26300. 60 runs and
272 browser starts, each run on a new profile: the old browser, the new one, the old one again and the
new one again. The browsers were started by themselves, with the arguments BrowserAI and
Playwright give them. [Evidence](../../docs/evidence/2026-12-28-step-back/README.md),
[rig](../../docs/probes/2026-12-28-step-back/README.md).

**A Chromium session loses every login for good, on a PC that Chromium counts as managed. A
Firefox session does not open**, and opens again with everything in the new browser. The step
forward, from the old browser to the new one, lost nothing in any run.

| What was done | What the old browser has | What the new one has afterwards |
|---|---|---|
| **Firefox, nothing** | It does not open. A hidden one waits behind a message box, *"This profile was last used with a newer version of this application. Please create a new profile."*, one with a window behind the dialog *"You've launched an older version of Firefox"* | Everything |
| Firefox, `MOZ_ALLOW_DOWNGRADE=1` for the old one | All cookies. A site that uses the Cache API, as one with a service worker mostly does, has lost its local storage, IndexedDB and cache, also one the new browser never opened. Another site has its local storage, and its IndexedDB gives an error if the new browser opened the site | What was deleted stays gone; the IndexedDB that gave an error is whole |
| Firefox, `compatibility.ini` deleted from the profile after the new one closed | The same | The same |
| The same, with each site's `cache` folder deleted too | All cookies and all local storage; IndexedDB as above | Only the caches are gone |
| `compatibility.ini` deleted, and the new one killed | Cookies. A site that uses the Cache API gives an error for all its storage, also at a second start | Nothing was deleted |
| **Chromium, nothing, on a managed PC** | **Nothing, for any site.** The first start ends after 1 to 2 s with exit code 33; over a pipe nothing takes its place, and the next start opens a signed-out profile | Nothing of before |
| Chromium, `--user-data-migrated` for the new one | Everything | Everything |
| Chromium, `Last Version` deleted before the new one starts, or after it closed | Everything | Everything |
| Chromium with an older copy in the profile already, and the switch alone, or `Last Version` deleted before the new one starts and not after | Nothing, as without them | Nothing of before |
| The same, with the folder `Snapshots` deleted before the new one starts, or with `Last Version` deleted before and after | Everything | Everything |

"Everything" is lasting and session cookies, local storage, IndexedDB and the Cache API. Typed form data are
emptied in every case where Chromium keeps the profile.

**Why Chromium does it.** `chrome/browser/downgrade` keeps copies for a step back, and only where
`UserDataSnapshotEnabled` says so: on a PC that belongs to a domain or to Entra ID, on one where a
work account is merely added to Windows, because `base::IsEnterpriseDevice` asks
`IsJoinedToAzureAD` and that is true there too, or with a token of Chrome's cloud management
(`downgrade_manager_delegate_impl.cc:27`, `base/enterprise_util_win.cc:33`). On such a PC the first
start of 160 copies part of the profile to `Snapshots\155.0.8059.12`. That copy holds no cookies,
which it looks for at `Default\Cookies`, their old place, and no local storage or IndexedDB, which are
not on its list. When 155 then reads a higher number in `Last Version`,
it sets the whole profile aside, puts the highest copy that is not newer than itself in its
place, starts itself again and deletes what it set aside
(`PrepareUserDataDirectoryForCurrentVersion` in `downgrade_manager.cc`). Without a copy that fits, or
without `Last Version`, it opens the profile as it stands. `--user-data-migrated` is the switch
Chromium gives itself for that second start, and with it the browser returns before it looks at either
(lines 172 to 179 at 160.0.8195.19). **An older copy does the same harm**: BrowserAI 1.0.0 and 1.1.0
carried Chromium 154, so a session they made and 2.0.0 opened on such a PC has a copy of 154 already,
and that is why `Snapshots` has to go as well.

**Why Firefox does it.** The refusal is `LastVersion` in the profile's `compatibility.ini`. Past it, the
Cache API is what costs the storage. 162 raises the `caches.sqlite` of every site from schema 31 to 33 as it
starts; 156 takes 33 for damage (`dom/cache/QuotaClient.cpp:88-101`) and answers damage by removing the
site's whole folder, in which its local storage and its IndexedDB stand as well
(`dom/quota/ActorsParent.cpp:4323`). It did so 1.7 to 5.0 s after its start, before a page was asked
for, in all ten runs with four sites in which the new one had been closed. IndexedDB went from 26 to 27, which 156
refuses and leaves alone. The cookies' schema is 17 in both.

**What would keep the logins, and is not built**, by the maintainer's 257 c of 2026-12-28: BrowserAI does
not go back to an older version.

- **Chromium**: `--user-data-migrated` among BrowserAI's own arguments, and `Snapshots` deleted from the
  profile before each start. The two together lost no login in any run. They belong in the newer
  of the two builds. By the source they also save a profile that 160 opened without them, from its next start
  on; that was not run.
- **Firefox**: `compatibility.ini` deleted once the browser is up. The old browser then has the cookies, and
  deletes the storage of every site that uses the Cache API for good, so a step back
  that today only waits becomes one that loses something. `MOZ_ALLOW_DOWNGRADE=1` in the environment of a child
  helps from the build after the one that sets it: 2.0.0 does not set it.
- **Going forward costs nothing**: the older code of BrowserAI, published under a higher number with the newer
  browsers, meets no profile from a newer browser.

⚠️ **What this does not cover.** The published 2.0.0 with its Playwright was not run, so the words its first
failed call gives are not known. The PC counted as managed because of a work account; one that is not
managed was not measured, and by the source it opens the profile as it stands, the way it does with the
switch. Real sites, a service worker itself, saved passwords, history, site permissions and
`sessionStorage` were not looked at, nor `Last Version` deleted only after the new one closed with an older
copy present, nor more than two starts of the old browser on the newer
profile, nor a session the new browser made. Why a killed 162 leaves errors where a closed one leaves a deletion was not
found. `compatibility.ini` also records whether Firefox encrypts its databases, read in the source, so deleting it could do
harm in a version that turns that on.

**To re-establish it**, run the rig as its README says; row 257 of
[the re-verification index](../re-verification.md) says when.
