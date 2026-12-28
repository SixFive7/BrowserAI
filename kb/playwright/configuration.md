<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Upstream configuration facts

**Versions in force** unless an entry says otherwise: `@playwright/mcp` 0.0.79 · `playwright-core` 1.63.0-alpha-2026-08-05, read from the resolved bundle · Chrome for Testing 152.0.7977.8 (`chromium-1237`) · Firefox 153.0 (`firefox-1539`) · Windows 11 Pro 26200.

⚠️ **That line is the baseline the OLDEST entries here were taken at, and it is left standing as one -- *added by addition 2026-09-21, the fourth roll since*.** What the tree resolves today, read from [the payload lock](../../build/payload/package-lock.json) and [the committed `browsers.json` snapshot](../../upstream-snapshots/browsers.json), not from memory: `@playwright/mcp` **0.0.82** · `playwright-core` **1.64.0-alpha-1789764292000** (epoch milliseconds and not a date, and nothing here parses it as one) · Chrome for Testing **154.0.8037.0** (`chromium-1246`) · Firefox **156.0** (`firefox-1549`). **Every dated entry below states the versions it was taken at**, which is what makes this a baseline, not a claim about any of them; an entry with no versions of its own was taken at the line above.
Measured on [the reference machine](../README.md#the-reference-machine).

All `[FLOATS]`, all read from the shipped
`playwright-core/lib/coreBundle.js` or the shipped binaries unless noted.

## Silent config failures

**`contextOptions.permissions: ["clipboard-read"]` is fatal to Firefox and fine
on Chromium.** A Firefox context created with it fails at
`async initializeServer` with `Unknown permission: clipboard-read`, and the
browser exits -- so a config that names it for both families does not degrade a
Firefox session, it makes **every** Firefox session unusable, on the first
browser call. Chromium takes it and grants it. It is the second key after
`channel` whose correct value is *absent for one family*, and the first whose
wrong value is a hard failure, not an opinion that never arrives.

> `Measured 2026-08-20 @ @playwright/mcp 0.0.79 / playwright-core
> 1.63.0-alpha-2026-08-05, firefox-1539.` Found by writing the key for both
> families and watching `FirefoxSessionTests.AFirefoxSessionRunsFromInitThroughAnArtifactToDestroy`
> go red on a real front-door navigation -- the error text above is upstream's
> own, out of the `### Error` block the call returned. **Re-establish** by
> generating a session config with `permissions` set, for each family in turn,
> and driving one `browser_navigate` through the published binary. **The control
> is the Chromium arm**: a Firefox launch that fails cannot be told from a
> Firefox that is broken for some other reason without a Chromium launch that
> succeeds on the identical key. `ConfigRoundTripTests` reads the key back out
> of a live Chromium and `RequiredSessionOpinions` requires it for Chromium
> only, so the *presence* is a red build; that Firefox still rejects it is
> **manual**, because asserting it would mean a test whose success is a browser
> failing to start. `[FLOATS]`


**`chromiumSandbox: true` in a config file is honoured.** `Corrected 2026-09-14
@ @playwright/mcp 0.0.80 / playwright-core 1.63.0-alpha-2026-08-31 (previously
"**`chromiumSandbox: true` in a config file is discarded.** With it set
explicitly, the browser and every child still ran `--no-sandbox`. Only the CLI
`--sandbox` flag enabled it. `validateBrowserConfig` *intends* `chromiumSandbox
= true` on non-Linux, so this is upstream behaviour contradicting upstream
intent -- and it means the default posture is unsandboxed.")` **The fix predicted
below arrived, and the prediction was right in both halves.** Measured on the
0.0.79 → 0.0.80 review by the same arm that used to assert the defect: with
`chromiumSandbox: true` in a hand-written config and **no** flag, **0** of the
live browser's processes carried `--no-sandbox`, where the same measurement
returned 6 against the previous pin. Upstream's intent and upstream's behaviour
now agree, and the default posture on this path is sandboxed.

> `Verified 2026-08-16 @ @playwright/mcp 0.0.79 / playwright-core
> 1.63.0-alpha-2026-08-05.` Re-measured three ways from the resolved browser
> command line of a live Chromium, not from the config: **nothing set →
> `--no-sandbox` present** (6 processes carried it); **`chromiumSandbox: true` in
> the config file, no flag → still present** (6 processes); **`--sandbox` on the
> command line → absent from the browser and from every one of its children** (0
> occurrences anywhere in the tree). Re-establish with `SandboxFlagTests`, which
> runs the first-and-third case through the product and the second directly
> against the child.
>
> **And the mechanism is now measured, not inferred**, which is what
> explains the contradiction. Upstream declares **both** `--sandbox` and
> `--no-sandbox`, and commander gives `sandbox` a default of **`false`** instead
> of leaving it undefined -- read back twice from the shipped bundle by parsing
> an empty argv through `tools.decorateMCPCommand`, `opts.sandbox === false`
> while `opts.headless === undefined`. `configFromCLIOptions` then sets
> `launchOptions.chromiumSandbox` whenever `cliOptions.sandbox !== undefined`,
> and the CLI stage merges **last**, so it always overwrites the config file's
> value and `validateBrowserConfig`'s non-Linux `chromiumSandbox = true` branch
> is unreachable on the MCP path. That also predicts the fix precisely: any
> future config key upstream reads *after* the CLI merge would work, and this one
> never can. `[FLOATS]`
>
> ⚠️ **Fixed upstream 2026-08-17, and IN the version this build resolves since
> 2026-09-14.** *Corrected 2026-09-14 (previously "and not yet in a version this
> build resolves"), and the paragraph below it that began "**Everything measured
> above still describes the shipped tree**" is now historical, not
> current -- it is kept because it is what made the arrival recognisable.*
> `@playwright/mcp` 0.0.80 pins `playwright-core` 1.63.0-alpha-2026-08-31, and
> the normaliser is **gone from the shipped bundle**: diffing
> `coreBundle.js` between the two alphas, the single line
> `options.sandbox = options.sandbox === true ? void 0 : false;` is the only
> removal inside `decorateMCPCommand`'s action, and everything downstream of it
> -- `configFromCLIOptions`, `validateBrowserConfig`'s non-Linux branch and the
> launcher's `if (options.chromiumSandbox !== true) chromeArguments.push("--no-sandbox")`
> -- is byte-identical. **The outcome was then measured, not deduced from
> that**, which matters because the commander semantics in between are exactly
> the part nobody should reason about: see the corrected headline above.
> [microsoft/playwright#42288](https://github.com/microsoft/playwright/pull/42288)
> -- *fix(mcp): do not clobber chromiumSandbox from the config file* -- deletes the
> normaliser named above outright (`options.sandbox = options.sandbox === true ?
> undefined : false`, four lines, zero additions) and adds two tests citing
> [playwright-mcp#1716](https://github.com/microsoft/playwright-mcp/issues/1716),
> which was closed `COMPLETED` by the merge. **Everything measured above still
> describes the shipped tree**: `@playwright/mcp` 0.0.79 pins `playwright-core`
> 1.63.0-alpha-2026-08-05, and both predate the merge -- re-resolved and confirmed
> unmoved on 2026-08-19.
>
> **What changes when it arrives, and it is a mechanism change and not an
> outcome change on Windows.** `--sandbox` used to work by mapping to
> `undefined` and falling through to `validateBrowserConfig`'s non-Linux
> `chromiumSandbox = true`; after the fix commander leaves the flag `undefined`
> when it is absent and `true` when it is passed, so `configFromCLIOptions` sets
> the key **explicitly**. BrowserAI passes `--sandbox` on the command line and is
> therefore sandboxed on both sides of the change -- which is why this is a
> re-verification row, not a defect. The half that does invert is the
> config-file key, which starts working; nothing in this product sets it.
>
> ⚠️ **"Sandboxed" here does not include the network service, and that is a
> different mechanism entirely** -- see
> [the entry below](#the-network-service-runs-unsandboxed-and-the-cause-is---disable-field-trial-config-not-anything-about-our-tree----measured-2026-08-29).
> Passing `--sandbox` gets a sandboxed renderer, storage service and GPU child
> and leaves the network service at Medium integrity, because upstream's own
> `chromiumSwitches` turns off the field-trial config that would have enabled it.

**`--storage-state` together with `--user-data-dir` is a silent no-op** -- exit 0,
empty stderr, no state applied, and nothing anywhere says the option was dropped.
Recorded 2026-08-19 at `@playwright/mcp` 0.0.79 / `playwright-core`
1.63.0-alpha-2026-08-05, from
[the auth-transfer review](../../docs/reviews/2026-08-19-auth-transfer-and-session-modes.md#why-the-config-route-fails-silently),
which met it while asking whether a human's login can be handed to an unattended
run. The key counts below were re-established here on the same day.

The mechanism is three things stacked, and each of them looks correct on its own:

1. **`storageState` is the only key that exists on one side of the divide.**
   `scheme.BrowserNewContextParams` declares **32** keys and
   `scheme.BrowserTypeLaunchPersistentContextParams` declares **49**, and
   `storageState` is the *single* member of the first that is absent from the
   second. Re-counted 2026-08-19 out of the assembled bundle: the difference the
   other way is 18 keys -- `userDataDir`, `channel`, `headless`, `args`, `env`,
   `firefoxUserPrefs` and the rest of the launch surface. *Corrected 2026-12-25 @
   `playwright-core` 1.67.0-alpha-2026-12-17 (previously "18 keys"):* the two
   declare 32 and 50 keys now, `storageState` is still the single one, and the other
   way there are 19, `webkitSettings` being new.
2. **`tObject` drops what it does not declare, without an error.** Its body
   iterates `Object.entries(schema)` and reads `arg[key]` for each -- it never
   walks the *argument's* keys at all (except `__testHook*`, and only
   `isUnderTest()`). So an undeclared key is not rejected, it is simply never
   copied into the validated result. *Read again 2026-12-25 @ 1.67.0-alpha-2026-12-17:*
   `tObject` takes a map of required and a map of optional fields now, and walks those
   two and nothing else.
3. **`createPersistentBrowser` spreads `...config.browser.contextOptions`
   straight into `launchOptions`**, so a `storageState` written into
   `contextOptions` reaches `launchPersistentContext` looking entirely accepted,
   and is dropped at the validator two frames later.

**So it is accepted at every visible layer**: the CLI parses it, the config
merges it, the launch call receives it, and the browser never sees it. A
persistent context has a profile on disk and that profile is the state, which is
presumably why upstream's own help says *"path to the storage state file for
isolated sessions"* -- but nothing enforces the word *isolated*, and no diagnostic
is produced when it is ignored.

**BrowserAI is unaffected and would be affected the moment it stopped being.**
It writes `browser.userDataDir` for every session and writes no `storageState`
anywhere, so it is on the persistent side by construction. What this entry is for
is the next reader who reaches for `--storage-state` to seed a signed-in session:
it will look like it worked.

**Re-establish** by counting the keys in the two `tObject({...})` blocks in
`playwright-core/lib/coreBundle.js` and diffing them, then reading `tObject`'s own
body. **The control is the reverse difference** -- a diff that comes back with
`storageState` alone in one direction and 18 keys in the other (19 since 1.67) is a real
comparison; one that comes back empty both ways means the blocks were not found.
`[FLOATS]`

**`--caps` takes any word at all: `--caps bogus` is accepted, exit 0, no
diagnostic.** Recorded 2026-08-19 at the same versions. Upstream parses it with
`commaSeparatedList`, whose whole body is
`value.split(",").map(v => v.trim())` -- no enum, no membership check, nothing.
The neighbouring options show that this is an omission and not a style:
`--codegen`, `--console-level` and `--image-responses` are all declared with
`enumParser.bind(null, "<flag>", [ ... ])` and reject an unknown value loudly.

**It is also why `--caps storage` works although the help documents only three
values.** `--caps <caps>` is described as *"comma-separated list of additional
capabilities to enable, possible values: vision, pdf, devtools"*, and
[`upstream-snapshots/cli-help.txt`](../../upstream-snapshots/cli-help.txt) carries
that sentence verbatim -- but the value is only ever compared against the
capability names the tool filter uses, and `storage` is one of them. The help
string and the accepted set are maintained separately and have drifted.

**BrowserAI does not pass `--caps` at all** and
`ChildLaunch` says why in place: the flag *replaces* the config file's capability
list instead of merging with it, so passing it would silently wipe what the
generator just wrote. The value of this entry is the pair of directions it fails
in -- an unknown capability is accepted and does nothing, and a real one is
undocumented -- so neither the help nor a green exit code is evidence about what a
capability list actually contains.

**Re-establish** by reading the `--caps` declaration in the bundle's
`decorateMCPCommand` chain and comparing its parser with `--codegen`'s, and by
reading `commaSeparatedList`'s body. **The control is `--codegen bogus`**, which
must fail: without it, a `--caps bogus` that exits 0 cannot be told from a probe
that never reached the parser. `[FLOATS]`

**`loadConfig` is a bare `JSON.parse` with no schema validation**, so a renamed
or removed key is silently ignored. `--output-mode` was a no-op for its entire
life -- a hardcoded literal in 0.0.78's bundle, never read from config -- and was
then removed outright in 0.0.79, where passing it produces `error: unknown
option` and exit 1. The two failure classes are asymmetric and both are live: a
**CLI flag fails loudly**, a **JSON config key fails silently**.

### The network service runs unsandboxed, and the cause is `--disable-field-trial-config`, not anything about our tree -- measured 2026-08-29

**`--sandbox` gets you a sandboxed browser and a sandboxed renderer, storage and
GPU child. It does not get you a sandboxed *network* service, and nothing
anywhere says so.** Measured 2026-08-29 through the published binary, on a real
session with a real navigation, by reading process tokens by pid -- `@playwright/mcp`
0.0.79 / `playwright-core` 1.63.0-alpha-2026-08-05, Chromium revision 1237,
Windows 11 Pro 26200.

**The mechanism, and it is not a failure.** `chromiumSwitches` in the shipped
bundle begins with `--disable-field-trial-config` -- literally its first element,
read verbatim out of
`payload/mcp/node_modules/playwright-core/lib/coreBundle.js` -- and it is passed
unconditionally. That switch turns off the field-trial testing config, which is
what enables `NetworkServiceSandbox` in an *unbranded* Chromium; a build applying
it says so in its own verbose log, `variations_field_trial_creator.cc:603]
Applying FieldTrialTestingConfig`. With the switch present the sandbox is
therefore **never attempted**: no attempt, no failure, no fallback, and no
diagnostic. **This is upstream behaviour on every platform, not a property of
this tree** -- and the same outcome is stock Chrome's default, so it is not
BrowserAI-specific either.

**The tokens, which is the only evidence that settles it.** Six processes of one
live product session, read for `TokenIsAppContainer`, `TokenIsSandboxed`,
`TokenIsRestricted`, integrity and restricted SIDs:

| Process | AppContainer | Sandboxed | Restricted | Integrity | Restricted SIDs |
|---|---:|---:|---:|---|---|
| browser root `chrome.exe` | 0 | 0 | 0 | Medium `S-1-16-8192` | 0 |
| **network service** | **0** | **0** | **0** | **Medium `S-1-16-8192`** | **0** |
| renderer | 0 | 1 | 1 | Untrusted `S-1-16-0` | 1 -- `S-1-0-0` (NULL SID) |
| storage service | 0 | 1 | 1 | Untrusted `S-1-16-0` | 1 -- `S-1-0-0` (NULL SID) |
| GPU process | 0 | 1 | 1 | Low `S-1-16-4096` | 5, incl. `NT AUTHORITY\RESTRICTED` |
| `node.exe` (the payload child) | 0 | 0 | 0 | Medium `S-1-16-8192` | 0 |

The network service's own command line carries `--service-sandbox-type=none`.
⚠️ **The token fields above are the capture verbatim; the role column is the
measuring pass's own assignment** -- the capture recorded pids and token fields
and no product-side process tree survived it, so the roles are re-derivable only
by re-running the procedure below, and are stated as the pass's, not as
the artefact's.

**The positive control, which is what makes the zeros mean something.** Stock
Google Chrome 152.0.7977.65 out of `C:\Program Files`, given
`--disable-field-trial-config --enable-features=NetworkServiceSandbox`, produced
a network service with `--service-sandbox-type=network`, `TokenIsAppContainer`
**1**, `TokenIsSandboxed` **1**, AppContainer number 34, package SID
`S-1-15-2-3750051434-...-2070849743`, Low integrity and **nine** capability SIDs --
a genuine AppContainer, on the same machine, in the same session, minutes apart.
So the reading instrument can see a sandboxed network service; it did not see
one on the product path because there was not one.

**Six arms, and each answers something the others cannot.** All launched
headless, stderr captured, the network service found by descent from the pid the
launcher started and never by image name:

| Arm | `sandbox_win.cc` error | Network service |
|---|---|---|
| provisioned tree, plain | **present** | `sbx=none`, Medium -- sandbox *attempted and failed* |
| provisioned tree `+ --disable-field-trial-config` | **absent** | `sbx=none`, Medium -- sandbox *never attempted* |
| provisioned tree `+` that switch `+ --enable-features=NetworkServiceSandbox` | **present** | `sbx=none`, Medium -- attempt forced back on, fails again |
| provisioned tree with the **product's own 45 flags**, captured verbatim from the live session's browser command line | **none at all -- zero `ERROR:` lines of any kind** | `sbx=none`, Medium |
| stock Chrome, plain | absent | `sbx=none`, Medium -- **the same outcome by default** |
| stock Chrome `+` both switches | absent | `sbx=network`, **AppContainer** |

⚠️ **The fourth arm corrects an inference instead of confirming it.** Before it
was run, the absence of any sandbox complaint on the product path was explained
by `playwright-core` routing the browser's stderr into its own
`RecentLogsCollector` -- a reason that was established and an observation that was
never made. The arm shows there is **nothing to route**: with the product's real
flag list the browser emits no error line at all, because the sandbox is not
attempted. Routing may well also be true; it is not the explanation.

**The latent half.** Were the sandbox ever
attempted on this tree, it would fail -- which is what arms one and three show
directly. Chromium's network-service AppContainer runs an `AccessCheck` of
`chrome.exe` for `GENERIC_READ | GENERIC_EXECUTE` as the package identity, and a
tree under `%LOCALAPPDATA%` grants neither `ALL APPLICATION PACKAGES` nor
`ALL RESTRICTED APPLICATION PACKAGES`. The browser says so in one line and then
carries on:

```
[...:ERROR:sandbox\policy\win\sandbox_win.cc:804] Sandbox cannot access executable
C:\Users\jori\AppData\Local\BrowserAI\browsers\chromium-1237\chrome-win64\chrome.exe.
Check filesystem permissions are valid. See https://bit.ly/31yqMJR.: Access is denied. (0x5)
[...:ERROR:content\browser\network_service_instance_impl.cc:650] Network service crashed
or was terminated, restarting service.
```

The restart is Chromium's own
`kRestartNetworkServiceUnsandboxedForFailedLaunch`, and the session then runs
with an unsandboxed network service for its whole life, with full functional
recovery and nothing persisted. **Counted, not assumed: the restart line
appears once in the plain arm and twice in the forced arm** -- a failed launch
that is retried before it is given up on, which is not what "restarting service"
on its own suggests.

⚠️ **This ACL premise is measured on direct launches only.** Arms one and three
are `Probe-Chromium`-style direct launches of the provisioned executable; the
product path never reaches the `AccessCheck` at all, so nothing here has observed
the failure *through* `@playwright/mcp`. The ACEs themselves were re-confirmed on
2026-08-29 -- three bare entries and no package SID on the BrowserAI browsers
root, identical on Playwright's own `ms-playwright` root, and the `Program Files`
control carrying the package ACE whose SID the forced arm's capability list
matches verbatim. **BrowserAI writes no ACL anywhere**, so this is a property of
where a per-user install puts a browser and not of anything this product does to
it.

**Nothing was changed and both halves are watched, not fixed** -- see
[the hazard row](../../HAZARDS.md#hazard-index) and
[re-verification row 121](../re-verification.md), which is where the two triggers,
the re-check and what fires when either lands are now written. *Corrected
2026-09-23 (previously "[the watch item](../../TODO.md#upstream-asks)")* -- that
item is deleted and its whole content is in the row; a watch whose content is a
re-check procedure belongs in the re-check table. Granting the two ACEs today would
change nothing observable, and a regression test for it would assert against a
launch that never attempts the sandbox.

**Re-establish** by launching the provisioned `chrome.exe` directly with
`--headless --enable-logging=stderr --v=1`, once plain and once with
`--disable-field-trial-config`, and grepping each stderr for
`sandbox_win.cc`: **present then absent is the whole finding**, and the plain arm
is the positive control without which the absent one is indistinguishable from a
capture that missed it. Then find the network service by walking descendants of
the pid you started and matching
`--utility-sub-type=network.mojom.NetworkService` on the command line -- never by
image name -- and read its token. **For the second control, do the same with a
`Program Files` Chrome and `--enable-features=NetworkServiceSandbox` added**: a
run in which no arm ever produces `TokenIsAppContainer = 1` proves nothing about
sandboxing and only that the reader cannot see it. `[FLOATS]`

> ✅ *Verified 2026-10-03 @ Chrome for Testing 155.0.8059.12 (`chromium-1247`),
> with one line number corrected (previously "`network_service_instance_impl.cc:650`").*
> **Present then absent, twice each.** Launched directly and headless with
> `--enable-logging=stderr --v=1`, each plain launch logged the
> `sandbox_win.cc:804` refusal once, the restart once, now at
> `network_service_instance_impl.cc:653`, and one `Applying
> FieldTrialTestingConfig`; with `--disable-field-trial-config` added, none of the
> three appeared. The network service, found by descent from the launched pid,
> carried `--service-sandbox-type=none` in all four. The token reads, the forced
> arm and the `Program Files` control were not repeated, since the row's check is
> the two direct launches; the four stderr captures are in
> [the batch](../../docs/evidence/2026-10-03-reverify-0.0.83/README.md).

## Defaults that are not what they look like

**`validateBrowserConfig` defaults to `chromium` *and* sets `channel: "chrome"`**
when no `browserName` is given -- i.e. the user's **installed Google Chrome**, not
anything we shipped. Verified empirically: with an *empty* browsers directory,
`initialize`, `tools/list` and `browser_navigate` all succeeded.

**Binary selection** (`getExecutableName`): a channel that is a chromium alias
(`chrome-for-testing`) → `chromium`; any other channel → that channel; otherwise
`headless ? "chromium-headless-shell" : "chromium"`. So **headless does not force
the shell -- absence of a channel does**, and `chrome-for-testing` yields the full
binary even headless.

> **The alias list is exactly one entry**, read from the resolved bundle
> 2026-08-16: `chromiumAliases = ["chrome-for-testing"]`, referenced by
> `isChromiumAlias` and by `resolveBrowsers`. It is also what upstream's own
> `--browser chromium` resolves to -- `resolveBrowserParam` returns
> `{ browserName: "chromium", channel: "chrome-for-testing" }` -- so the channel
> BrowserAI generates is upstream's own spelling, not a synonym.
> Re-establish by grepping the bundle for `chromiumAliases`; a second alias would
> not break anything, but the *first* one being renamed would break every launch.
> `[FLOATS]`
>
> **Confirmed end to end 2026-08-16:** a launch with
> `browserName: "chromium"`, `channel: "chrome-for-testing"` and
> `headless: true` resolved
> `...\BrowserAI\browsers\chromium-1237\chrome-win64\chrome.exe`, with `--headless`
> on its command line and no `chromium_headless_shell-1237` directory present at
> all. Asserted every run by `HeadlessBinaryTests`.
>
> **And the failure when the tree is empty is loud, which is the whole premise.**
> With the same generated config and an empty `PLAYWRIGHT_BROWSERS_PATH` root,
> `initialize` and `tools/list` still succeed -- as they did in the 2026-08-13
> measurement -- and `browser_navigate` returns `isError: true` with
> *`Browser "chrome-for-testing" is not installed; expected executable at
> <root>\chromium-1237\chrome-win64\chrome.exe. Run `npx @playwright/mcp
> install-browser chrome-for-testing` to install`*. The remediation string
> names a package BrowserAI does not ship; replacing it is
> first-run provisioning's
> job. `[FLOATS]`

> ✅ **`--browser chromium` supplies a channel, so it takes the alias branch.**
> `Corrected 2026-08-17 (previously "This selector is authoritative, and one
> observation disagrees with it ... `[UNVERIFIED]` as to which branch the 0.0.79
> run took")`. `resolveBrowserParam` is the stage between the CLI and this
> selector, and for the single value `"chromium"` it substitutes
> `channel: "chrome-for-testing"` -- which `isChromiumAlias` then matches, so
> `getExecutableName` returns before it ever reaches its `headless ? ...` line.
> [kb: detection](../windows/detection.md#enumeration-works----and-it-moves-the-safety-boundary)
> recorded `--headless --browser chromium` spawning full `chrome.exe`, and that
> is what this selector predicts once the stage above it is read. **Nothing is
> retracted on either side**; what was missing was one function.
>
> The `headless ? "chromium-headless-shell" : "chromium"` line is the
> **fall-through**, reachable only when no channel is set at all, which no
> `--browser` value produces. It is still true that BrowserAI gets the full
> binary **because it sets the channel** -- it sets `browserName` *and* an explicit
> chromium-alias channel in every mode -- and the shell branch is not something to
> rely on being unreachable by accident. `[FLOATS]` -- re-establish by reading
> `resolveBrowserParam`, `configFromCLIOptions` and `getExecutableName` together
> in the resolved bundle, never `getExecutableName` alone.

**On Windows `headless` defaults to `false`.** `resolveCLIConfigForMCP` sets it
only to `os.platform() === "linux" && !process.env.DISPLAY`.

> **It is a default, not an override, and the distinction is load-bearing.**
> Read from the resolved bundle 2026-08-16, the assignment is guarded:
> `if (browser.launchOptions.headless === void 0) browser.launchOptions.headless
> = ...`. So a config file's `headless: true` **survives** on Windows -- confirmed
> by a launch whose browser command line carried `--headless`. Read the entry
> above as *"no key means a window appears"*, never as *"upstream overwrites
> your key"*. Unlike `chromiumSandbox`, commander leaves `opts.headless`
> **undefined** when the flag is absent, which is why the CLI stage does not
> stamp on this one. `[FLOATS]`

**`isolated` is not auto-defaulted on the MCP path.** The auto-default block
(`!options.profile && !options.persistent && !userDataDir && ...`) lives in
`resolveCLIConfigForCLI`, the `playwright` CLI daemon path -- not in
`resolveCLIConfigForMCP`. It is also structurally impossible for us:
`validateBrowserConfig` throws on `isolated` + `userDataDir`. The legacy
setup set it explicitly in three of its four modes.

**`outputMaxSize` has no default at any merge stage.** `defaultConfig` contains
only `browser: {launchOptions:{}, contextOptions:{}}` and `timeouts: {action:
5e3, navigation: 6e4, expect: 5e3, settle: 500}`; `mergeConfig` filters through
`pickDefined`, which drops `undefined`. When set, `_enforceOutputBudget()` runs on
**every tool response**, recursively lists the whole output directory, and unlinks
oldest-mtime-first past the threshold, sparing only the current response's writes.
Unlink failures go to a debug log. Settable via
`PLAYWRIGHT_MCP_OUTPUT_MAX_SIZE`, so stripping the flag is not enough.

**Inline images are always downscaled.** `scaleImageToFitMessage` shrinks to fit
1568 px and ~1.15 megapixels, unconditionally and with no config. The **file
written to disk is full resolution** -- the cap is on the copy entering the
model's context.

**`--console-level` defaults to `info`**, which silently drops `debug` messages.

**An unset `userDataDir` puts every run's profile in a directory keyed by the
client's working directory.** `createUserDataDir` is
`path.join(defaultCacheDirectory(), "ms-playwright-mcp",
"mcp-<channel-or-browserName>-<sha256(clientInfo.cwd).slice(0,7)>")` with an
eager `mkdir(..., {recursive: true})`, and it is reached from exactly one call
site -- `config.browser.userDataDir ?? await createUserDataDir(...)`, inside the
launch path. So **a distinct client cwd is a distinct profile directory, created
the moment a browser launches, and never cleaned up.**

> **Measured 2026-08-16 @ `@playwright/mcp` 0.0.79 / `playwright-core`
> 1.63.0-alpha-2026-08-05.** On this machine the pile reached **159 directories
> / 877 MB** before BrowserAI began setting the key -- it had been 27 / 193 MB on
> 2026-08-14 and 47 / 318 MB earlier the same day, because every suite run with a
> fresh scratch directory adds one. **Setting `browser.userDataDir` avoids the
> function entirely**, verified by deleting `%LOCALAPPDATA%\ms-playwright-mcp\`
> and running the whole suite twice: absent both times. Re-establish the same
> way -- delete it, run the browser-touching tests, and look. There is a constraint
> that comes with the key: `validateBrowserConfig` throws on `isolated` together
> with `userDataDir`, so the two can never both be set. `[FLOATS]`
>
> ⚠️ **A hand-written config in a test is subject to the same default.** The
> first check found one directory recreated, by the one test that writes its own
> config to exercise `chromiumSandbox`. A config that launches a browser and does
> not name a `userDataDir` writes there, whoever wrote it.
>
> ✅ *Verified 2026-10-03 @ `@playwright/mcp` 0.0.83 / `playwright-core`
> 1.64.0-alpha-1790635538000, chromium 1247 and firefox 1553.*
> `%LOCALAPPDATA%\ms-playwright-mcp\` was absent after each of the two two-shell
> gate rounds the 0.0.83 review ran that morning, each a `FULL RUN` of 896 tests
> that drove both families, the second green in both shells; the review's gate
> driver tested for the directory at the end of each round. It was still absent
> that evening, after the day's other suite runs. The driver's records are in
> [the batch](../../docs/evidence/2026-10-03-reverify-0.0.83/README.md).

**There is no trace option at 0.0.79 -- not on the CLI and not in the config.**
`tracesDir` is computed internally as `path.resolve(outputDir, "traces")` and is
not configurable; the nearest surviving feature is **`saveSession`**
(`--save-session`), *"whether to save the Playwright MCP session into the output
directory"*.

> **Measured 2026-08-16** by grepping the resolved bundle for `saveTrace` (no
> hits) and reading the committed `cli-help.txt` and `config-schema.d.ts`
> snapshots (no trace key in either). This matters because
> [the session modes](../../ARCHITECTURE.md#sessions) make
> `tracing` a boolean modifier on every session mode, and it therefore maps to
> `saveSession` and not to a trace. Re-establish with the same grep at each
> bump; a restored trace option is a reason to revisit the mapping. `[FLOATS]`

⚠️ **What `saveSession` writes, and what BrowserAI's `tracing` now says about
it** -- *added 2026-10-03 by addition, Q371 a, the maintainer's words verbatim:
"Q371 a"*. Read that day at `@playwright/mcp` **0.0.83** (`playwright-core`
1.64.0-alpha-1790635538000) in the payload's `coreBundle.js`, not run: with the
key on, the backend creates a `SessionLog` (`:67528`), which makes a folder
named `session-<Date.now()>` in the output directory (`:67462`) and appends one
Markdown section per tool call to `session.md` in it (`:67458`): the tool's
name, its arguments as JSON, and the parsed answer -- its result, error, the
Playwright code it ran, tabs, page, events, modal state and any attachments,
with the snapshot file read in and the answer's own text left out
(`parseResponse`, `:67129`). **None of that is a trace, and the trace viewer
cannot open it.** A trace is `browser_start_tracing` and `browser_stop_tracing`,
which wrote one under the output directory's `traces` folder and linked it from
the stop's answer in
[the debugger-tools batch](../../docs/evidence/2026-10-03-debugger-tools/README.md)
at 0.0.82. Until that day both `tracing` descriptions said *"Record this session
into its output directory"* and the instructions *"'tracing: true' records the
run"*, so a model that wanted a trace turned this on and got a `session.md`.
They now say what is written and name the two tools.
`ModelSurfaceTests.TheTracingArgumentSaysWhatItWritesAndNamesTheToolsThatRecordATrace`
reads the three bundle lines on every build, so an upstream rename is a red build
and not a description gone stale; row 67 carries the mapping.
*Corrected 2026-10-04 by addition: that arm is
`ModelSurfaceTests.TheTranscriptArgumentSaysWhatItWritesAndThatTypedPasswordsLandInIt`
since the rename below, and it reads the same three lines.*

⚠️ **What `session.md` holds, measured, and the argument is `transcript`
since 2026-10-04** -- *added 2026-10-04 by addition. Q371 c, the maintainer's
words verbatim: "I like option c and the rename to transcript."* Option c renamed
the argument to what it does, shortened both descriptions and took the clause
about it out of the instructions; `tracing` is now an argument neither tool has,
refused like any other. **Measured 2026-10-03** at `@playwright/mcp` 0.0.83
through a published BrowserAI, one headless Chromium session against a page the
driver served on `127.0.0.1` with sample credentials, and **again 2026-10-04**
through the build that renamed it
([evidence](../../docs/evidence/2026-10-03-q371-refusals-and-transcript/README.md)).
**It holds each browser tool call that succeeded**, one `### Tool call: <name>`
section each, with the arguments as upstream received them and the parsed result:
the page, the snapshot, the events and any attachment, so a screenshot is in it as
base64 PNG and a 16,396-byte one made most of a 26,822-byte file. BrowserAI's own
`session` and `why` are not in it, because they are removed before a call is
forwarded, and a default upstream filled in is: `browser_take_screenshot` showed
a `scale` the call never sent. **Text typed into a page is in it as plain text**,
the typed password both times. **A call that failed is not in it**: the
`browser_click` on a reference that was not on the page is missing from both
runs, as are the calls BrowserAI refused, which never reached upstream. The
folder was `output\session-1791069599122` before and
`output\session-1791072657892` after, named for the time in milliseconds when
the log was created. The reading above found the first two and could not show
the last two; the description now says all four in one text on both tools:
*"Write session.md, a Markdown transcript of this run: every browser tool call
with its arguments and its result, page snapshots and screenshots included; a
call that fails can be missing. It goes in a new folder per run,
output\session-&lt;time in milliseconds&gt;, inside the session folder. Text typed
into the page, passwords included, is stored in it as plain text. Defaults to
false. Lasts until this browser closes; a later browserai_resume starts without
it unless it is passed again."* **Re-establish** with the evidence batch's
`drive.cjs` against a published BrowserAI; it serves its own page and reports
which output files carried the password. Row 191 carries it. `[FLOATS]`

**`browser_get_config` answers Markdown with JSON inside it, not JSON.** The tool
body is `response.addTextResult(JSON.stringify(context.config, null, 2))`, but
the response builder prefixes every text section with `### <title>` before it
reaches the wire unless the response is `_raw`.

> **Measured 2026-08-16** -- the first version of `ConfigRoundTripTests` parsed
> the whole text and failed with *"'#' is an invalid start of a value"*. Anything
> reading this tool must slice the JSON out (first `{` to last `}`); a heading
> cannot contain a brace. Re-establish by calling the tool and looking at the
> first line. `[FLOATS]`

**`playwright-core` 1.67 adds one switch to every Chromium launch and two
variables to every Firefox launch** -- read 2026-12-21 @ 1.67.0-alpha-2026-12-17
against 1.66.0-alpha-2026-11-09. Chromium starts with
`--optimization-guide-performance-class=8`, from
[microsoft/playwright#44014](https://github.com/microsoft/playwright/pull/44014),
merged 2026-11-09 for #43992: of the Chrome for Testing browser processes the
census caught, all ten that 1.67 started carried it, one of them 158 driven by
the 0.0.88 payload, and none of the seven that 1.66 started, one of them 160
driven by the 0.0.85 payload, so it rides `playwright-core` and not the
browser. It is one of two changes to the module that builds the switches; the
other adds `SuppressFullscreenFromUnfocusedView` to `disabledFeatures`, from
#44315 for #44288. Firefox starts with `MOZ_REMOTE_SETTINGS_DISABLED=1` and
`MOZ_REMOTE_SETTINGS_DEVTOOLS=1` beside `MOZ_DISABLE_SAFE_MODE_KEY=1`, from
[microsoft/playwright#44672](https://github.com/microsoft/playwright/pull/44672),
merged 2026-12-11, whose code remark cites #29601: read out of the started Firefox's own environment with no
`MOZ_` variable in node's, against `MOZ_DISABLE_SAFE_MODE_KEY=1` alone under
1.66. Both variables come before the caller's environment in the object that
builds it, so a caller's own value wins
([the batch](../../docs/evidence/2026-12-21-adopted-playwright/README.md)).

## Browser provisioning

**Downloads retry 5 times, rotating mirrors** --
`downloadURLs[(attempt - 1) % downloadURLs.length]`. This is why
`PLAYWRIGHT_DOWNLOAD_HOST` must be stripped: it collapses the mirror list to one
host, so all five attempts hit the same dead server.

> ⚠️ **Qualified 2026-08-16: Chrome for Testing already has only one mirror**, so
> for the browser itself the rotation is a no-op and the five retries all hit
> `cdn.playwright.dev`. The full finding, with the URL shapes, is in
> [kb: first-run provisioning](provisioning-and-timings.md#first-run-provisioning).
> The strip is still right -- it is what keeps the rotation working for `ffmpeg`,
> `winldd` and `firefox` -- but "five attempts at five hosts" was never true of
> the 202 MB half of the download.

**The per-socket stall timeout is upstream's `NET_DEFAULT_TIMEOUT = 3e4`**, read
2026-08-16 out of the resolved bundle, applied as
`+(getFromENV("PLAYWRIGHT_DOWNLOAD_CONNECTION_TIMEOUT") || "0") || NET_DEFAULT_TIMEOUT`
and passed down to `request.setTimeout`. **BrowserAI sets nothing**, so the
figure stays upstream's instead of being duplicated into a constant of ours that
would drift the day theirs moved; the variable is absent from the installer's
environment by construction, because
`src/BrowserAI/Protocol/ChildEnvironment.cs` is an allowlist. The two caps
BrowserAI *does* own -- 10 minutes with no progress and 10 minutes on extraction
-- are both far above it, so a stalled socket is upstream's retry loop's business
and not ours. *Corrected 2026-10-09 (previously "The three caps BrowserAI *does*
own -- 45 minutes absolute, 10 minutes on extraction, 60 as a crash tripwire --
are all far above it")*: the cap on the total gave way to the cap on no progress
on 2026-08-19, at the maintainer's decision, and the sixty-minute tripwire went the
same day, so `ProvisioningTimers` carries two caps and a poll. *Added 2026-10-09:*
the figure is recorded, and never set, as `SessionTimes.UpstreamDownloadStallTimeout`,
so the caps can be weighed against it; its row in
[the numbers index](../numbers.md) says how to read it again. Re-establish by grepping `NET_DEFAULT_TIMEOUT` in
`coreBundle.js`. `[FLOATS]`

**The four download-host variants, named.** Measured 2026-08-16 from the
resolved payload, not from memory --
`grep -o "PLAYWRIGHT_[A-Z_]*DOWNLOAD_HOST"
payload/mcp/node_modules/playwright-core/lib/coreBundle.js | sort -u` returns
exactly `PLAYWRIGHT_DOWNLOAD_HOST`, `PLAYWRIGHT_CHROMIUM_DOWNLOAD_HOST`,
`PLAYWRIGHT_FIREFOX_DOWNLOAD_HOST` and `PLAYWRIGHT_WEBKIT_DOWNLOAD_HOST`, and
nothing else. Every document that says *"and its three per-browser variants"*
means these; the strip list in `src/BrowserAI/Protocol/ChildEnvironment.cs`
carries all four by name and refuses them even under a different casing, because
a Windows environment block is case-insensitive. Held at `playwright-core`
**1.63.0-alpha-2026-08-05**; re-run the grep at each bump, since a fifth browser
would add a fifth. `[FLOATS]`

**`INSTALLATION_COMPLETE` short-circuits without validating anything.** Written
last, so an *interrupted* install self-heals. But a browser corrupted **after** a successful install never re-downloads --
**measured 2026-09-23 @ playwright-core 1.64.0-alpha-1789764292000, node
v24.21.0, in both directions**: with `INSTALLATION_COMPLETE` present,
`install chromium-headless-shell` never touched the browser and left a
0-byte executable exactly where it was, and with the marker removed the same
command went straight for `Chrome Headless Shell 154.0.8037.0 (playwright
chromium-headless-shell v1246)`; the short-circuit is
`downloadBrowserWithProgressBar` returning on the marker before anything
else happens (`coreBundle.js`,
`existsAsync(browserDirectoryToMarkerFilePath(...))`). ⚠️ **What the launch
then reports depends on the corruption and is not always `EFTYPE` --
corrected 2026-09-23 (previously "`spawn EFTYPE` forever")**: a 0-byte
executable and a truncated PE both give `browserType.launch: spawn EFTYPE`
with an `EFTYPE` error code, while **ten bytes of non-PE garbage gives
`spawn UNKNOWN`**. Both controls held -- a valid unrelated executable in the
same place spawns and fails later on its arguments, and a *missing* file
takes the *"Executable doesn't exist ... npx playwright install"* path
instead -- so a classifier must not key on `EFTYPE`. And upstream's
remediation string points at `npx @playwright/mcp install-browser chromium`,
a package we do not ship resolving a different revision. `[FLOATS]`

> ✅ *Verified 2026-10-03 @ `playwright-core` 1.64.0-alpha-1790635538000, node
> v24.21.0, `chromium-headless-shell` 1247.* **Both errnos and both controls
> hold**: with `INSTALLATION_COMPLETE` present, a 0-byte executable and one cut
> to 2,048 bytes of a real PE gave `spawn EFTYPE` with code `EFTYPE`, ten bytes
> of ASCII gave `spawn UNKNOWN` with code `UNKNOWN`, a valid unrelated executable
> in the same place was launched and failed on its arguments, and a missing file
> took the *"Executable doesn't exist"* path. The arms and their output:
> [the batch](../../docs/evidence/2026-10-03-reverify-0.0.83/README.md).

**The remediation string's exact shape, because BrowserAI replaces it.** Read
2026-08-16 in `playwright-core/lib/coreBundle.js`, `throwIfExecutableMissing`:

```
`${label} is not installed${location}. Run \`${command}\` to install`
```

with `label` = `Browser "${target}"` or `FFmpeg`, `location` =
`; expected executable at ${path}` when the error carries one, and `command`
chosen by a ternary on `config.skillMode` between
`npx @playwright/mcp install-browser ${target}` and
`playwright-cli install-browser ${target}`. ⚠️ **`target` is the resolved
*channel*, not the browser family** --
`config.browser.launchOptions?.channel ?? config.browser.browserName` -- so a
BrowserAI caller is told to install **`chrome-for-testing`**, which is not a
`browserName` at all. `src/BrowserAI/Runtime/ProvisioningRemediation.cs` matches
the whole `Run \`...install-browser...\` to install` clause, so **both** branches of
that ternary are covered by one pattern; a reword upstream would make the strip
stop firing silently, which is why this shape has
[a row of its own](../re-verification.md). `[FLOATS]`

**⚠️ `browser_get_config` needs the browser executable to exist.** Measured
2026-08-16 @ `@playwright/mcp` 0.0.79, twice, by driving `cli.js` directly with
`PLAYWRIGHT_BROWSERS_PATH` at an **empty** directory: the call answers
`isError: true` with `Browser "chrome-for-testing" is not installed; expected
executable at ...`, from `throwIfExecutableMissing`. It does **not** launch
anything -- which is why the round trip is cheap on a provisioned machine -- but
the binary has to be there. **This contradicts
[The provisioning design](../../ARCHITECTURE.md#the-runtime-it-ships)'s claim that the
tool keeps working during first-run provisioning**, and the plan was corrected
and not the measurement: BrowserAI keeps every upstream tool waiting while a
download is running, including this one, because upstream's error would advise
provisioning a browser that is already being provisioned (*corrected 2026-12-28, previously
"refuses every upstream tool while a download is running"*). Re-establish with
`cli.js --config <cfg>` against a fresh browsers root and one
`browser_get_config` call. `[FLOATS]`

**Integrity is ours to provide.** Playwright validates only `content-length`;
upstream closed and locked the request for checksums
([microsoft/playwright#39559](https://github.com/microsoft/playwright/issues/39559)).

**`winldd` dependency validation is a permanent no-op for Chromium.** Upstream
passes `["chrome-win"]` while Chromium extracts to `chrome-win64`
(`EXECUTABLE_PATHS.chromium["win-x64"] = ["chrome-win64","chrome.exe"]`), so it
checks a directory that does not exist. Same for `chromium-headless-shell` vs
`chrome-headless-shell-win64`. Firefox passes `["firefox"]`, the real directory,
so it **does** run -- **39 binaries and +329 ms for Firefox**, cached in
`DEPENDENCIES_VALIDATED` with
`kMaximumReValidationPeriod = 30 * 24 * 60 * 60 * 1e3`, i.e. a recurring monthly
cost. If upstream ever fixes the directory name, Chromium starts validating on
cold start too -- a latency regression from a one-character fix.

⚠️ **Corrected 2026-08-19 (previously "Chromium starts validating 39 binaries on
cold start").** **39 is Firefox's measured count and Chromium's has never been
measured** -- it cannot be, from here, precisely because the check does not run
against a directory that exists. What is known about Chromium is the shape of the
regression, not its size; treat a Chromium figure as `[UNVERIFIED]` until the
directory name is fixed upstream and the count is taken. The Firefox number
matters more than it did: `browserai_init` has offered `browser: "firefox"` since
2026-08-19, so this cost is now paid on a caller's cold start and not only by
the suite. [HAZARDS](../../HAZARDS.md#hazard-index) carries the row.

*Corrected 2026-12-21 @ `playwright-core` 1.67.0-alpha-2026-12-17 (previously
"**`winldd` dependency validation is a permanent no-op for Chromium.**" and "If
upstream ever fixes the directory name, Chromium starts validating on cold start
too -- a latency regression from a one-character fix."):* **1.67 runs no host
validation for Chromium at all**, so the regression above can no longer arrive by
the directory name. The `chromium` and `chromium-headless-shell` entries of the
registry carry no `_validateHostRequirements`, and nor do `ffmpeg` and `winldd`,
which carried `() => Promise.resolve()` in 1.66;
`_validateHostRequirementsForExecutableIfNeeded` returns before the marker when
an entry has none, so no `DEPENDENCIES_VALIDATED` is written beside them. Counted
over the two `coreBundle.js` files, 1.66.0-alpha-2026-11-09 against 1.67:
`"chrome-win"` 2 and 0, `"chrome-win64"` 1 and 1, `DEPENDENCIES_VALIDATED` 1 and
1, `_validateHostRequirements` 18 and 9. Firefox's entry is unchanged and still
checks `["firefox"]`, so its monthly cost stands, and its 39 binaries and +329 ms
were not re-measured. A fresh 1.67 install wrote the marker for `firefox-1588`
alone ([the batch](../../docs/evidence/2026-12-21-adopted-playwright/README.md)).
What would bring a Chromium cost back is an entry that carries the check again,
and [re-verification row 10](../re-verification.md) watches for it.

## Environment, merge order and startup output

**The merge order is config file → environment → CLI**, and `@playwright/mcp`
reads **53** `PLAYWRIGHT_MCP_*` variables in its config env mapping -- `BROWSER`,
`HEADLESS`, `USER_DATA_DIR`, `EXECUTABLE_PATH`, `OUTPUT_DIR`, `ISOLATED`,
`CONFIG`, `SECRETS_FILE`, `STORAGE_STATE`, `CAPS` and 43 more. **The real total
is 56**: `PLAYWRIGHT_MCP_PING_TIMEOUT_MS`, `PLAYWRIGHT_MCP_EXTENSION_TOKEN` and
`PLAYWRIGHT_MCP_PROFILE_DIR_NAME` are read *outside* that mapping. An allowlist
test must derive the count from the resolved bundle and never carry a literal.
The figure is [re-verification row 17](../re-verification.md)'s.

⚠️ **`Corrected 2026-12-21 @ playwright-core 1.67.0-alpha-2026-12-17 (previously
"reads **48** ... and 38 more ... **The real total is 51**")`.** Re-measured with
the same predicate and the previous bundle as the positive control, the
`coreBundle.js` of the `@playwright/mcp` 0.0.85 payload, which returned
**48 + 3 = 51** as this paragraph recorded; the bundle that ships returns
**53 + 3 = 56**. `@playwright/mcp` 0.0.88 added `PLAYWRIGHT_MCP_BIND`,
`PLAYWRIGHT_MCP_SESSION_NAME`, `PLAYWRIGHT_MCP_RESUME_SESSION`,
`PLAYWRIGHT_MCP_SESSION_COLOR` and `PLAYWRIGHT_MCP_CLOSE_TABS_ON_DISCONNECT`, all
five inside `configFromEnv`, so the outside set is unchanged at three. None of them
reaches a child, because the allowlist does not name them, and none is refused,
because BrowserAI writes none of the five keys. For `PLAYWRIGHT_MCP_BIND` that
absence is what keeps a session's browser out of Playwright's server registry
([the entry](tools-and-artifacts.md#every-launched-browser-leaves-a-descriptor-in-localappdatams-playwrightb-and-nothing-reaps-it----measured-2026-09-16)).

⚠️ **`Corrected 2026-11-17 @ playwright-core 1.66.0-alpha-2026-11-09 (previously
"reads **43** ... and 33 more ... **The real total is 46**")`.** That figure was
already one behind on 2026-09-21, when `@playwright/mcp` 0.0.82 added
`PLAYWRIGHT_MCP_WEBMCP` inside the mapping and row 17 and `ChildEnvironment`
moved to 44 + 3 = 47 while this paragraph did not. Re-measured with the same
predicate and the previous bundle as the positive control, 1.64.0-alpha-1790635538000
read out of its registry tarball, which returned **44 + 3 = 47** as row 17
recorded; the bundle that ships returns **48 + 3 = 51**. `@playwright/mcp` 0.0.84
added `PLAYWRIGHT_MCP_IGNORE_ROOTS` and `PLAYWRIGHT_MCP_REDACT_URL_PARAMS`, and
0.0.85 `PLAYWRIGHT_MCP_BACKGROUND` and `PLAYWRIGHT_MCP_NO_TAB_GROUP`, all four inside
`configFromEnv`. None of them reaches a child, because the allowlist does not name
them, and none is refused, because BrowserAI writes none of the four keys.

⚠️ **`Corrected 2026-09-17 @ playwright-core 1.64.0-alpha-2026-09-17 (previously
"reads **42** ... and 32 more ... **The real total is 45**")`. Re-measured with the
PREVIOUS bundle as the positive control, which returned 42 + 3 = 45 exactly as
this paragraph recorded** -- so the predicate was proved able to find what was
there before it was believed about what is there now. The one addition is
**`PLAYWRIGHT_MCP_FILE_PATHS`**, read *inside* `configFromEnv` as
`if (e.PLAYWRIGHT_MCP_FILE_PATHS) options.filePaths = enumParser("--file-paths",
["relative","absolute"], e.PLAYWRIGHT_MCP_FILE_PATHS)`, so the **outside** set is
unchanged at three for the first time in three bumps. It arrived with the
[dated `playwright-core` override](../../DECISIONS.md#versioning-policy-everything-floats-the-build-freezes-it)
and not with an `@playwright/mcp` roll, which is why this correction is
stamped at a `playwright-core` version that no wrapper release names.
**Unlike `PLAYWRIGHT_MCP_CODEGEN`, this one WAS added to
[`ChildEnvironment.Refused`](../../src/BrowserAI/Protocol/ChildEnvironment.cs)**:
the config generator writes `filePaths` explicitly, so the variable redirects a
decision the config already took, which is the test every other refusal in that
list passes and the code-generation language did not.

⚠️ **`Corrected 2026-09-15 @ playwright-core 1.64.0-alpha-2026-09-14 (previously
"reads **41** ... and 31 more ... **The real total is 43**", with two outside the
mapping)`. Re-measured with the PREVIOUS bundle as the positive control, which
returned 41 + 2 = 43 exactly as this paragraph recorded -- so the predicate was
proved able to find what was there before it was believed about what is there
now.** `@playwright/mcp` 0.0.81 added two: `PLAYWRIGHT_MCP_IDLE_TIMEOUT` sits
*inside* `configFromEnv` beside the other timeouts, and
`PLAYWRIGHT_MCP_PROFILE_DIR_NAME` is read straight off `process.env` in the
resolver that picks the `--extension` channel, which is why the *outside* set
grew for the first time since it was recorded. Neither can reach the child:
`ChildEnvironment` is an allowlist, so a variable nobody named is absent by
construction.

⚠️ **`Corrected 2026-09-14 @ playwright-core 1.63.0-alpha-2026-08-31 (previously
"reads **40** ... **The real total is 42**")`. Re-measured, not
incremented, and the old bundle was the positive control**: the same predicate --
distinct `PLAYWRIGHT_MCP_*` names matched as `e.PLAYWRIGHT_MCP_...` for the
mapping, every distinct occurrence for the total -- run over
1.63.0-alpha-2026-08-05's own `coreBundle.js` returned **40 + 2 = 42**, which is
the figure this paragraph had carried since it was written, so the counter was
answering the same question before it was believed about the new one. Against
1.63.0-alpha-2026-08-31 it returns **41 + 2 = 43**. The single addition is
**`PLAYWRIGHT_MCP_CODEGEN`**, read inside the mapping as
`if (e.PLAYWRIGHT_MCP_CODEGEN) options.codegen = enumParser("--codegen",
["none","typescript","python","java","csharp"], e.PLAYWRIGHT_MCP_CODEGEN)`; the
two outside the mapping are unchanged. **Nothing in BrowserAI needed a change**,
and that is [the allowlist](../../src/BrowserAI/Protocol/ChildEnvironment.cs)
holding, not luck -- a variable nobody named is absent from a child by
construction, which is the whole reason that list is an allowlist. It was
deliberately **not** added to `ChildEnvironment.Refused`, which names variables
that redirect a decision the config generator already took; the code-generation
language for recorded actions is not one.

**`--codegen`'s own default moved in the same version and the rendered help did
not.** The option's description string went from a literal `"typescript"` to an
interpolated `${defaultCodegenLanguage}` -- and `cli-help.txt`, regenerated from
the resolved payload, is **byte-identical across the bump**, which is what says
the interpolation still evaluates to `typescript`. The snapshot is the
measurement here; reading the template would have said nothing.

**`capabilities` replaces, it does not merge.** `mergeConfig` spreads defined
overrides, so passing `--caps` on the command line **silently wipes** the config
file's capability list -- and `PLAYWRIGHT_MCP_CAPS` triggers the identical wipe,
which is an environment route to a bug that a "never pass `--caps`" rule does not
close.

**`PLAYWRIGHT_SKIP_VALIDATE_HOST_REQUIREMENTS` writes a line to stderr when
set** -- enough on its own to trip an error-shaped-stderr classifier.

**Playwright's stale-browser GC deletes any registry directory not
referenced by a `.links` entry -- measured 2026-09-23 @ playwright-core
1.64.0-alpha-1789764292000, both directions.** Against a scratch registry
root with an **empty** `.links`, seven planted browser-shaped directories
were all deleted with *"Removing unused browser at ..."*, `chromium-1246`
and `firefox-1549` included, while `not-a-browser\` and `reinstall.lock`
were untouched -- selection is a basename prefix match
(`isBrowserDirectory`) and nothing else. The control is the other half: with
**one** `.links` file pointing at the payload's own `playwright-core`,
exactly the five revisions its `browsers.json` names survived and only the
two stale revisions went. Against the real root as it stands that is **8 of
the 9 entries under `%LocalAppData%\BrowserAI\browsers`, 2,446,370,634 B in
1,119 files**, with `reinstall.lock` the only survivor -- so the blast
radius is the whole provisioned tree and not only Chromium. ⚠️ **And
`PLAYWRIGHT_SKIP_BROWSER_GC=1` does not cover it**: the variable is read at
the `install` call site and **not** at the `uninstall` one, so an
`uninstall` run in this root deletes everything regardless -- the same seven
directories went with the variable set. `PLAYWRIGHT_SKIP_BROWSER_GC=1` is
therefore necessary and not sufficient, pruning old revisions is the
caller's job, and `uninstall` must never be run against a root BrowserAI
owns. `[FLOATS]`

⚠️ **Corrected 2026-08-16 @ `@playwright/mcp` 0.0.79 (previously "A healthy start
prints `Session: <path>` to stderr, every time").** It prints that line **only
when `saveSession` is on**, and a healthy start with it off writes **nothing at
all** to stderr. Measured twice each way on 2026-08-16 -- `node.exe cli.js
--config <abs> --sandbox`, `initialize` → `browser_navigate
data:text/html,<h1>ok</h1>` against `chromium-1237`, whole stderr buffer read to
EOF after a graceful stdin close. With `saveSession: true` stderr is **exactly one
line**, `Session: <outputDir>\session-<epoch-ms>`. With `saveSession: false` it is
empty. The mechanism is in `coreBundle.js`: `this._sessionLog =
this._config.saveSession ? await SessionLog.create(this._config, clientInfo.cwd) :
void 0`, and `SessionLog.create` is the only `console.error(`Session:
${sessionFolder}`)` call site in the bundle.

The old sentence was true of the setup it was written against -- all four of that
launcher's `config.json` files set `saveSession: true` -- and it is **not** true of
BrowserAI's default, which writes the key from the `tracing` modifier and leaves
it off (*the `transcript` argument since 2026-10-04, Q371 c*). Nothing about the
classifier changes either way: silence is benign too.
`[FLOATS]`, [row 33](../re-verification.md).

**Which error shapes actually reach stderr at 0.0.79, measured twice each,
2026-08-16.** The dead `--output-mode` flag still does: stderr carries `error:
unknown option '--output-mode'` and the process exits **1**. The missing browser
**does not**: against an empty browsers root, `initialize` succeeds, `tools/list`
succeeds, `browser_navigate` returns a JSON-RPC **success** whose body is
`isError: true` carrying `Browser "chrome-for-testing" is not installed; expected
executable at ...`, the process exits **0**, and stderr is **empty**. That is the
founding failure shape arriving from upstream, and it means the second ported
regex's `is not installed` phrase has no stderr occurrence to match in this
version. It is kept regardless: the regexes are
[ported verbatim](../../ARCHITECTURE.md#process-containment-and-observability) precisely so that a transcription
difference cannot be a silent behaviour change, and a phrase that fires on no
current output costs nothing while a deleted one cannot be recovered by anybody
who did not know it was there. `[FLOATS]`.

> **Why `isError` is a sound gate, read out of the bundle and not inferred
> from the two measurements above.** `Response.serialize()` returns
> `...sections.some((section) => section.isError) ? { isError: true } : {}`, and
> `addSection` sets `isError: title === "Error"` -- so the flag is set by the
> presence of an `Error` section and by nothing else, and
> `throwIfExecutableMissing`'s throw is what puts one there. That is what makes
> `BrowserProxy.Remediate`'s `isError` gate lossless on the provisioning path.
> ⚠️ **It is not a provenance guarantee about the *text*.** The same `_build()`
> puts the `Error`, `Page`, `Snapshot` and `Events` sections into **one** result,
> and `renderTabMarkdown` pushes `` `- Page Title: ${tab.title}` `` -- the page's
> own title -- so an `isError: true` answer against a live tab carries
> page-controlled text and the console and snapshot pointers alongside the error.
> *Verified 2026-08-24 @ `@playwright/mcp` 0.0.79 / `playwright-core`
> 1.63.0-alpha-2026-08-05.* **Re-establish it** by grepping
> `payload/mcp/node_modules/playwright-core/lib/coreBundle.js` for
> `sections.some` and for `isError: title ===`.

## Policy

**Chrome for Testing reads policy from
`HKLM|HKCU\SOFTWARE\Policies\Google\Chrome for Testing`** -- verified from Unicode
strings in the shipped `chrome.exe`/`chrome.dll`. Not `Policies\Chromium`, not
`Policies\Google\Chrome`. A perfectly isolated namespace: nothing set there can
reach the user's Chrome. Recorded as a reusable lever even though no policy
solves the resurrection problem.

⚠️ **`GetUserDataDirFromRegistryPolicyIfSet` reads
`SOFTWARE\Policies\<brand>\UserDataDir` and *overrides the command line***, in
`chrome_elf` before the browser parses argv. If that key is ever set, per-session
profile isolation collapses silently. Measured absent everywhere on this machine
(all three brands, HKLM and HKCU, including `WOW6432Node`). **Assert at startup
that the resolved user-data-dir is what we passed.** `[MACHINE]` for the absence,
`[FLOATS]` for the mechanism.

⚠️ *Added 2026-12-28 by addition.* **BrowserAI looks, after the first call that leaves a Chromium
up**: Chromium holds its `lockfile` in the folder it settled on, and where that is not the session's,
the title of its message window says which one it is. The answer is then withheld and every later call
refused (`LiveSession.ProfileElsewhere`, `ProfileFolder`). The command line was no way to see it,
because the policy leaves it as it was. **No run under a real policy was made.**

## The password-save prompt, and what actually suppresses it -- measured 2026-09-23

`[FLOATS]` chromium 1246 (154.0.8037.0), chromium-headless-shell 1246, firefox
1549 (156.0), playwright-core 1.64.0-alpha-1789764292000, @playwright/mcp 0.0.82,
Windows 10.0.26200.

**A sign-in POST makes Chromium offer to save the password, and the offer is a
top-level window over the page.** An agent driving the session cannot dismiss it:
it is not in the accessibility snapshot, so the page underneath stays covered and
the next tool call answers about something nobody can see.

**It happens in HEADLESS Chromium**, which is the finding that makes this
testable at all without putting a window on somebody's screen. Driven through a
real generated config against a local form that posts to itself:

| launch | new top-level windows after the POST | prompt |
|---|---|---|
| no `args` at all | **2** | yes |
| `args: ["--enable-automation"]` | **0** | no |
| `args: ["--enable-automation", "--disable-blink-features=AutomationControlled"]` | **0** | no |

So **`--enable-automation` is what suppresses it** and the second switch changes
nothing about the prompt. The second switch is written anyway, for a reason that
is not about passwords at all and is below.

⚠️ **`profile.password_manager_enabled` IS A DEAD KEY AT CHROMIUM 154.** Seeded
as `{"profile":{"password_manager_enabled":false}}` into the profile's
`Preferences` before launch, it survives the launch unread -- the file is 7,777
bytes afterwards and still carries the key -- and the prompt appears anyway,
three new windows. `credentials_enable_service`, the key most advice names
beside it, is not in the file at all. Anyone reaching for a preference here is
reaching for something that stopped working.

⚠️ **ANY BrowserAI ARGUMENT CONTAINING `--disable-blink-features` SILENTLY
DROPS UPSTREAM'S OWN.** `@playwright/mcp` appends
`--disable-blink-features=AutomationControlled` to the Chromium command line
**unless the caller already passes an argument containing that substring** --
whatever its value. So writing `args` at all, for any reason, removes a switch
upstream chose, and the removal is invisible: nothing warns, and the browser
starts. Writing the switch explicitly is what makes the launch come out identical
either way, and it is why this product's `args` is a pair and not a single entry.
Read back from `browser_get_config` in every arm.

**`--enable-automation` reveals nothing to a page that a page could not already
see** -- 43 of 43 page-visible properties are identical between a launch with the
switch and one without, measured 2026-09-24.

⚠️ ***Corrected 2026-09-24 (previously "**`navigator.webdriver` reads `true` at
chromium 1246 with or without the switch** -- measured in three fingerprint arms
including a plain launch with neither switch ... [Re-verification row
109](../re-verification.md) says `navigator.webdriver` is `false` on Chromium and
is STALE as of this measurement").*** **The flag reads `false` through the
product's config, headed and headless, with and without `--enable-automation`**,
and the false reading has a named cause: those three arms were raw
`playwright-core` launches **without**
`--disable-blink-features=AutomationControlled`. Playwright's own
`--remote-debugging-pipe` turns Chromium's `EnableAutomationControlled` feature
on; `@playwright/mcp` appends the blink switch; the switch is applied later and
wins. So a probe that skips the wrapper measures a browser this product never
launches. `kb/chromium/fingerprinting.md` and row 109 were right the whole time,
and the stale mark placed on that row lasted one day.

**Firefox: the preference is set and the behaviour is NOT established.**
`signon.rememberSignons: false` through `firefoxUserPrefs` reaches the running
child and no prompt appeared -- **and no prompt appeared in the control either**,
on a fresh profile with the preference absent, on the same form and the same
POST. So what is established is that the switch is set, and nothing about what
setting it prevents. It is written anyway, because a default this product does
not control is not a decision, and the cost is one line.
`PasswordPromptTests.TheFirefoxRememberSignonsPreferenceReachesTheChild` asserts
exactly the established half and says so.

**Re-establish** by generating a real session config for each family, launching
the child through the product's own funnel, navigating to a local form that POSTs
to itself, and sampling `EnumWindows` before and after the submit **filtered by
the job's pid set**. Two things make it honest: the window set must be sampled
**after the first navigation**, because a child answers `initialize` without
starting a browser and every window the browser legitimately owns then reads as
new; and the arm with the switches removed is the control, without which "no
window appeared" is indistinguishable from a browser that never started. The rig
is `.work/password-2026-09-23/`, and
`PasswordPromptTests.NoWindowOpensOnASignInPostAndAControlChildProvesTheProbeCanSeeOne`
is the suite's copy of it. **Planted red 2026-09-23** by removing
`--enable-automation`: the arm named `Chrome_WidgetWin_1`, title *"Save
password?"*, which it reports and does not assert.

## What `--enable-automation` changes that a page or a server can see -- measured 2026-09-24

`[FLOATS]` Chromium **154.0.8037.0** (revision **1246**), `@playwright/mcp`
**0.0.82**, `playwright-core` **1.64.0-alpha-1789764292000**, node **v24.21.0**.
Rigs, per-arm fingerprints and the Google arms:
[`docs/evidence/2026-09-23-password-prompt`](../../docs/evidence/2026-09-23-password-prompt/README.md).

**The question, in the maintainer's words, once the switch had been chosen to
suppress the password prompt:** _"But we do have the outstanding issue of the
browser identifying as automated. Testable by a google search askign for a
captcha. Is option a something that triggers that?"_

⭐ **No. Headed through the product's own funnel, the switch changes nothing a
page or a server can see.** 43 of 43 JS-visible properties identical with and
without it, and 13 of 14 request headers identical -- the fourteenth being the
ephemeral port in a header that carries one. **`navigator.webdriver` is `false` in
both arms.** The switch's observable effect is the one it was chosen for: the
password-save prompt does not open.

⚠️ **AND IT CORRECTS A CLAIM THIS PROJECT MADE THE DAY BEFORE, which is the more
useful half.** *Corrected 2026-09-24 (previously recorded on 2026-09-23 as
"`navigator.webdriver` is TRUE at chromium 1246", which was carried far enough to
mark [re-verification row 109](../re-verification.md) stale).* **Row 109 is
correct and was never stale.** The `true` reading came from the researcher's own
raw `playwright-core` launch, which does not carry
`--disable-blink-features=AutomationControlled`: Playwright's
`--remote-debugging-pipe` turns the `EnableAutomationControlled` feature **on**,
and `@playwright/mcp` appends the blink switch that turns it back off **after**
that, so the wrapper's argument wins in the real funnel and never in a bare
`playwright-core` script. The stale mark was reverted in the same change that
recorded this.

⚠️ **The trap underneath it is worth more than the reading.** Upstream appends
`--disable-blink-features=AutomationControlled` to the configured arguments
**unless the configured arguments already contain the string
`--disable-blink-features`**. So any BrowserAI argument mentioning that switch for
any reason silently drops upstream's `AutomationControlled` suppression and turns
`navigator.webdriver` true. That is why this product writes **both** entries
explicitly, and why the round-trip test asserts both.

> ✅ *Verified 2026-10-03 for the HEADLESS half only @ Chrome for Testing
> 155.0.8059.12 (`chromium-1247`), `@playwright/mcp` 0.0.83.* Through the
> product's own funnel, headless, the switch again changed nothing a page or a
> server can see: 43 of 43 JS-visible properties identical with and without it,
> 13 of the 14 headers of the page request identical, the fourteenth being `host`
> with its ephemeral port, and `navigator.webdriver` `false` in both arms. The
> append the trap above turns on is unchanged in the 0.0.83 bundle
> (`coreBundle.js:74335`, previously :73755): the switch is pushed only when no
> configured argument already contains `--disable-blink-features`. Through raw
> `playwright-core`, headless, `navigator.webdriver` reads `true` without that
> switch and `false` with it, and it is the only one of the 43 properties that
> differs between the two, as at 1246. ⚠️ **The headed arms were not re-run**, because nothing may put a window on the screen
> today; the headed reading above stands at chromium 1246, and
> [row 152](../re-verification.md) keeps its staleness mark for that half. The
> arms: [the batch](../../docs/evidence/2026-10-03-reverify-0.0.83/README.md).

> ✅ *Verified 2026-10-04 for the HEADED half @ Chrome for Testing 155.0.8059.12
> (`chromium-1247`), `@playwright/mcp` 0.0.83, on a desktop of the rig's own that
> was never on the screen (Q382 b).* Through the product's own funnel, headed,
> the switch changed nothing a page or a server can see: 43 of 43 JS-visible
> properties identical with and without it, 13 of the 14 headers of the page
> request identical, the fourteenth `host` with its ephemeral port, and
> `navigator.webdriver` `false` in both arms. Through raw `playwright-core`,
> headed, `webdriver` reads `true` without
> `--disable-blink-features=AutomationControlled` and `false` with it, with and
> without `--enable-automation`, and it is the only one of the 43 that moves.
> **The private desktop showed the page what the visible one did**: against the
> same six arms taken on the visible desktop on 2026-09-24 at chromium 1246, the
> only properties that differ are the four that carry the version (`userAgent`,
> `appVersion` and the two client-hint brand lists) and the only headers that
> differ are `user-agent`, `sec-ch-ua`, `accept`, which gained `image/jxl`, and
> `host`; window and screen sizes, device pixel ratio, the WebGL renderer (the
> machine's own GPU through Direct3D 11) and the notification permission are the
> same. Each arm ran a visible Chrome window on the private desktop and none on
> the visible one, in its window census. The `direct` arm, Chrome started with
> nothing driving it, reported nothing in two minutes, as it reported nothing on
> 2026-09-24. Row 152's staleness mark is cleared. The arms:
> [the batch](../../docs/evidence/2026-10-04-lifetime/README.md).

> ✅ *Verified 2026-12-26 for both halves @ Chrome for Testing 160.0.8195.19
> (`chromium-1259`), `@playwright/mcp` 0.0.88, on a desktop that was never on the
> screen.* Through the product's own funnel, with a window and without, the
> switch changed nothing a page or a server can see: 43 of 43 properties and 13 of
> 14 headers identical with and without it, the fourteenth `host` with its
> ephemeral port, and `navigator.webdriver` `false` in all four arms. Through raw
> `playwright-core`, with a window, `webdriver` is `true` without
> `--disable-blink-features=AutomationControlled` and `false` with it, and it is
> the only one of the 43 that moves. Against the arms of 2026-10-04 at chromium
> 1247 only the four properties and two headers that carry the version differ, and
> `host`. **A wider page reads the same**: of about 210 readings, the TLS hello and
> the order of the request headers among them, none moved when the switch was taken
> out of the payload's child, but the frame counts and one elapsed time, which
> vary by themselves. The two `direct` arms reported nothing again, and
> [the parity measurement](../chromium/fingerprinting.md#what-a-server-and-a-page-can-tell-between-browserais-browser-and-the-same-browser-started-plainly----measured-2026-12-25)
> shows a likely cause: on this machine a Chrome for Testing started plainly in a new profile
> loads no page at its first start. The arms:
> [the batch](../../docs/evidence/2026-12-25-browser-parity/README.md).

### The Google arms, and what they did not establish

**Eight arms, interleaved, from one residential address**: the product funnel with
the switch and without it, twice each; two *realistic* arms that accept the
consent interstitial first; and a raw `playwright-core` arm at Playwright's own
defaults as the outside control. **Every one of the eight met an unusual-traffic
page or a reCAPTCHA on the search.** The Google home page loads normally in all
eight.

⚠️ **So the switch is not the cause, and the cause is NOT ESTABLISHED.** An
outcome that is identical in the arm with the switch, the arm without it and the
raw-defaults control cannot be attributed to the switch -- and it cannot be
attributed to anything else here either. Three candidates were left standing and
none was tested: the address's own reputation, the Chrome for Testing build's
`sec-ch-ua` brand reading `Chromium` instead of `Google Chrome`, and Playwright's
remote-debugging pipe. **This entry records a negative result about the switch and
an open question about Google**, and the second is in
[not-established](../not-established.md).

**Option b would be identical on the wire by construction**, since seeding
`credentials_enable_service: false` into the profile's `Preferences` changes no
command line and no header at all.

**Re-establish it** with `fp.mjs` from the batch, which runs the same fingerprint
page through four launch paths and diffs the property sets, and with `google.mjs`,
which is written to take **at most three searches per arm** from one address. ⚠️
**Re-running the Google half is a live request to a third party from the
maintainer's own address**, and it produced a captcha on every arm the first time;
treat a repeat as an experiment on somebody else's service and keep it small.

## What a browser writes to standard error, and where it surfaces -- measured 2026-10-12

**Every line the browser writes to standard error is a line of Playwright's browser log**,
`[pid=<n>][err] <line>`, and Playwright keeps the last 150 of them: an error about the
browser closing quotes them under *Browser logs:*. **The same lines go to the `pw:browser`
channel of Playwright's debug log**, which writes them to the child's own standard error
when the child's `DEBUG` names the channel. Read in the payload's `playwright-core`
1.64.0-alpha-1790635538000, under `@playwright/mcp` 0.0.83, on 2026-10-12: `launchProcess`
hands each line to the launch's `progress.log`, whose call log reaches
`debugLogger.log("browser", ...)` for the life of the browser and not only while it starts,
and to a `RecentLogsCollector`, whose `kLogCount` is 150; the connection's `_onClose` copies
`recentLogs()` into the error. `[FLOATS]`

**What the browser logs carried without Chromium's own logging, read 2026-10-12.** Five reds
of `ScreenshotLimitTests`' real Chromium arm quoted them, one of 2026-10-04, two of
2026-10-10 and two of 2026-10-12, all at `chromium-1247` (Chrome for Testing 155.0.8059.12),
launched without `--enable-logging`. Each held Playwright's `<launching>` and `<launched>`
lines, two of them also held Chromium's own `ERROR` lines about its Google Cloud Messaging
registration (`registration_request.cc:291`, `mcs_client.cc:702` and `:704`), and each then
ended in the call log's *fonts loaded*: no line from the moment the browser ended. Nor did
any carry Playwright's `<process did exit: exitCode=..., signal=...>`, which it logs when it
sees the process close, after the error has taken its copy. **So without the switch the
browser log carries Chromium's errors and nothing below them**, and in these five it said
nothing about the end.

**With `--enable-logging=stderr` among the session's Chromium arguments and
`DEBUG=pw:browser` in its child's environment**, both handed in by the suite's rig
(`RigSessionEnvironment.WithChromiumLoggingAsync`, the maintainer's 94 b), two runs of the
same arm on 2026-10-12 at the same revision, one of them green, each carried two lines in the
arm's own output, as the session's child stderr at debug level: Chromium's `WARNING` line
*"Command line too long for RegisterApplicationRestart"* (`chrome_browser_main_win.cc:832`),
written as the browser starts, which no red's browser log had held, and Playwright's own
*"`<process did exit: exitCode=0, signal=null>`"*, which names the browser's exit code. That
one `WARNING` was all Chromium wrote in either run, two pages and four full-page captures.

**To re-establish it**, run `ScreenshotLimitTests` filtered and read the real Chromium arm's
`output` in the TUnit report beside the run: lines carrying `pw:browser [pid=` and `][err] [`
followed by Chromium's own `pid:tid:MMDD/HHMMSS.mmm:LEVEL:file(line)]` prefix, and a
`<process did exit` line once the browser has ended. For the other half, decode the
*Browser logs:* block of a red's answer out of its run log, where it is JSON-escaped.

⚠️ *Added 2026-10-13 by addition:* the next red of that arm, the release run's at
`44368995`, carried the same `WARNING` and nothing else from the browser before its end,
which was a crash Chromium logs nothing about; what named it was the minidump the crash
left in the kept profile. See [the section below](#chrome-for-testing-samples-its-own-stacks-and-the-sampler-can-crash-the-browser----measured-2026-10-13).
⚠️ *Added 2026-10-13 a second time by addition:* the maintainer's 132 b took the switch and the
variable off that arm, and `RigSessionEnvironment.WithChromiumLoggingAsync` with them, so no arm
starts Chromium with its own log now; what Playwright does with a browser's standard error is
unchanged.

## Chrome for Testing samples its own stacks, and the sampler can crash the browser -- measured 2026-10-13

**Chrome for Testing starts Chromium's stack sampling profiler in every browser process**,
because it carries no Google Chrome branding and Chromium counts such a build as a local
one. Read at Chromium 155.0.8059.12 on 2026-10-13: `GetReleaseChannel()` in
`chrome/common/profiler/thread_profiler_configuration.cc` gives no channel unless
`OFFICIAL_BUILD` and `GOOGLE_CHROME_BRANDING` are both set, `build/config/chrome_build.gni`
refuses `is_chrome_for_testing` beside `is_chrome_branded`, and with no channel
`DefaultPlatformConfiguration::GetEnableRates` enables the profiler for every launch.
`ChromeMainDelegate` starts it as soon as the browser's thread pool exists; it samples the
main thread every 100 ms for the first 30 s and then for 2 % of the time
(`kFractionOfExecutionTimeToSample` in `components/sampling_profiler/thread_profiler.cc`).
Each sample copies the thread's stack and walks the copy on a thread pool worker
(`base/profiler/stack_sampler.cc`) with Windows' `RtlVirtualUnwind`
(`base/profiler/win32_stack_frame_unwinder.cc`). Its own thread is named
`StackSamplingProfiler`, which the dump below holds and which 9 of the 9 launches of the
rig whose threads were read ran. `[FLOATS]`

**The walk crashes the browser when a sample stops its main thread on an epilogue clang
wrote outside the form Windows reads.** Measured 2026-10-13 at `chromium-1247` (Chrome for
Testing 155.0.8059.12, `chrome.dll` SHA-256
`73a2713b3043992677537f605fb1fbc16fe9e1e72024f5aef76f706fe677bc98`) and Windows 11 Pro
10.0.26300, from the Crashpad dump the browser left in its profile on the release run's red
of `ScreenshotLimitTests.AgainstARealChromiumAPageOnePixelPastTheLineIsRefusedAndOneAtItIsNot`
at `44368995`, 2026-10-12T22:04:23Z, read with `cdb` against Microsoft's public symbols:

- The browser process (`ptype` `browser`, the pid Playwright launched) took 0xC0000005, a
  read of address 0x218, at `ntdll!RtlpUnwindPrologue+0x381`, under `RtlVirtualUnwind`
  called from `chrome.dll` on a thread named `ThreadPoolForegroundWorker`. Its exit code was
  -1073741819, which the session's record and `SessionLog` event 14 hold.
- The context being unwound had its instruction pointer at `chrome.dll` RVA 0x557D48C, the
  `vzeroupper` between `pop rbp` and `ret` at the end of a function whose unwind data uses
  RBP as its frame register with an offset of 0x80 and saves XMM6 at 0x290. Its RBP was 0,
  its RSP pointed into a copy of a stack on the heap, and its RDI into the stack of the
  thread named `CrBrowserMain`.
- The establisher frame the unwinder had written was 0xFFFFFFFFFFFFFF80, RBP less 0x80.

[Microsoft's rules for an x64 epilog](https://learn.microsoft.com/en-us/cpp/build/prolog-and-epilog)
allow an `add` or a `lea` of RSP, register pops and a `ret` or a `jmp`, and *"No other code
can appear"*, because the unwinder recognizes an epilog by scanning the code. With the
`vzeroupper` in the way it unwinds the frame as a body, takes RBP, which the `pop` has
already given back to the caller, for this frame's, and reads the saved XMM6 at
0 - 0x80 + 0x290 + 8. A scan of `chrome.dll`'s `.text` for the bytes of
`pop <register>; vzeroupper; ret` finds 1,514 such endings, 80 of them after `pop rbp`.
`[FLOATS]`

**A full-page capture of a long page puts the main thread there.** `PageHandler::ScreenshotCaptured`
in `content/browser/devtools/protocol/page_handler.cc` runs the PNG encoder on the UI
thread, and the function at RVA 0x557D080 converts pixels eight at a time to three bytes
each, so a capture of a page 16,384 rows tall passes that epilogue again and again inside
the profiler's first 30 s. That the encoder is what calls the function is read from the code
and the timing, not from a symbol: this build's symbols are not on Chromium's symbol server.

**The rig's A/B** ([`docs/probes/2026-10-13-stack-profiler`](../../docs/probes/2026-10-13-stack-profiler/README.md),
evidence in [`docs/evidence/2026-10-13-stack-profiler`](../../docs/evidence/2026-10-13-stack-profiler/README.md)),
from 2026-10-12T22:27:38Z to 22:36:03Z under the suite's lock: `playwright-core`
1.64.0-alpha-1790635538000 from the payload, a copy of `chromium-1247`, BrowserAI's launch
arguments, and full-page captures of a 1920x16385 and a 1920x16384 page for 28 s from each
launch, the two modes alternating:

| | Launches | Captures | Browser lost | `StackSamplingProfiler` thread |
|---|--:|--:|--:|---|
| As BrowserAI launched it | 10 | 287 | 5 | 9 of the 9 read |
| With `--disable-stack-profiler` added | 10 | 439 | 0 | 0 of 10 |

Each of the five left a dump with the same site, `ntdll.dll+0x20191` on a
`ThreadPoolForegroundWorker`: four at RVA 0x557D48C, and one at RVA 0x54E4350, the same
ending in another function of the same shape, where the caller's RBP was 5. Fisher's
one-sided p over the launches is 0.016; at the first row's rate of 1.74 % a capture, the
chance of the second row's 439 captures losing nothing is 0.00045. The Application log
holds no `Application Error` or `Windows Error Reporting` event between 22:00Z and 22:40Z,
for the release red or the rig's five, where it holds 383 `Application Error` events since
2026-09-15.

⚠️ *Added 2026-10-13 by addition, from the rigs of the upstream reports of the same
day:* three more A/Bs of ten launches each way, a cut-down loop through Playwright with its
own default arguments, `channel: 'chromium'` and full-page captures of a 1920x16384 page for
28 s from each launch, lost the browser in 3 of 10 at 155.0.8059.12, 2 of 10 at
156.0.8078.4 (`chromium-1248`, Playwright 1.64.0) and 4 of 10 at Canary 157.0.8101.0, and in
0 of 10 with the switch at each: 14 of 40 against 0 of 40 with the A/B above, Fisher's
one-sided p 0.000015, every loss a dump at the same site. Canary 157.0.8101.0 carries
CL 8482885, the fix of [Chromium issue 473587142](https://issues.chromium.org/issues/473587142) for a crash in
`RtlVirtualUnwind` under `StackSampler::WalkStack` during a `Page.captureScreenshot`, which
restores the registers other than RBP in the stack copy; with RBP the frame register here and
0 no stack address, it does not cover this. **Playwright's own default for `headless: true`,
`chromium-headless-shell` 155.0.8059.12, runs no `StackSamplingProfiler` thread**; the full
Chrome for Testing, the channel BrowserAI launches, does. Reported as [microsoft/playwright#43327](https://github.com/microsoft/playwright/issues/43327)
on 2026-10-13, and a comment on the Chromium issue is drafted for the maintainer.
⚠️ *Corrected 2026-10-13 by addition (previously the sentence before, with nothing after
it)*: the Chromium report went out the same day at 01:26:48Z as a new issue that links
473587142, [572877174](https://issues.chromium.org/issues/572877174), and the Playwright issue links it. The
reports, their `cdb` readings and the dumps' digests are in
[the evidence batch](../../docs/evidence/2026-10-13-stack-profiler/README.md).

**`--disable-stack-profiler` keeps the profiler from starting.** Chromium reads the switch
in `GenerateBrowserProcessConfiguration`, which then gives the browser no profile and its
child processes no `--start-stack-profiler`; Chromium's source reads it nowhere else, read
at 155.0.8059.12 and searched on its main branch on 2026-10-13, and neither Playwright's
`chromiumSwitches` nor the payload's `playwright-core` passes it. BrowserAI passes it on
every Chromium launch since 2026-10-13, the maintainer's 129 a
(`BrowserConfiguration.StackProfilerSwitch`), and
`StackProfilerTests.AgainstARealChromiumASessionsBrowserStartsNoStackSamplingProfiler`
reads the session's browser for the thread. `[FLOATS]`

⚠️ *Corrected 2026-11-17 by addition (previously the paragraph above, which still stands as
the record of 2026-10-13)*: **Playwright passes the switch itself, and Chrome for Testing 158
starts no such profiler of its own.** `playwright-core` puts `--disable-stack-profiler` in
`chromiumSwitches` on every Chromium launch since
[microsoft/playwright#43364](https://github.com/microsoft/playwright/pull/43364), merged
2026-10-14 at 18:19:40Z as its answer to #43327, which closed as completed the same minute;
1.66.0-alpha-2026-11-09, which `@playwright/mcp` 0.0.85 pins, carries it, read in its
`coreBundle.js`. And Chromium's [CL 8573923](https://chromium-review.googlesource.com/c/chromium/src/+/8573923),
*"[profiler] Disable the stack sampling profiler in Chrome for Testing"*, merged 2026-10-14 at
18:40:20Z as `7d8d8353` (commit position 1718823, bug 572877174), returns from the profiler's
configuration in a Chrome for Testing build unless `IsBrowserTestModeEnabled()`, read in its
diff; Chromium's dashboard puts its first build at 158.0.8106.0, and the payload's Chrome for
Testing is 158.0.8127.18. Read on 2026-11-17 through the payload's own `playwright-core`, headless, one launch each, from the thread names Windows reports for the browser process: Chrome for Testing 158.0.8127.18 ran no `StackSamplingProfiler` thread with Playwright's switch, none with the switch taken out through `ignoreDefaultArgs`, and none with it taken out and `--browser-test` added; the earlier payload's Chrome for Testing 155.0.8059.12 ran one with no switch and none with BrowserAI's. ([evidence](../../docs/evidence/2026-11-17-adopted-playwright/README.md))
So BrowserAI's copy is gone since 2026-11-17, the maintainer's 178 b, in his words verbatim:
*"178 b - update the project now to the latest playwright and re-check all workarounds we
have"*, and `StackProfilerTests` reads the effect for whoever passes the switch. The arm was planted red the same day by a scratch edit, never committed, that took Playwright's switch out through `ignoreDefaultArgs` and pointed the session's Chromium and the arm's lookup at `chromium-1247`: it found `StackSamplingProfiler` among the browser's threads and failed, and with the edit taken out it passed. On the payload's own Chrome for Testing no launch option tried could plant it red, since none of the three launches above started the profiler.
The crash rig was not run again: with no profiler thread there is no walk to crash in, and
the decision does not rest on it.

**A crash leaves a minidump in the profile**, `profile\Crashpad\reports\<id>.dmp`, 2,805,056
bytes for the release red and 2.8 MB for each of the rig's, although Playwright launches
Chromium with `--disable-breakpad`; it holds memory of the browser process. Whether Crashpad
would upload one is not checked. *Checked 2026-12-25 by addition:* it does not, at Chrome for
Testing 160.0.8195.19
([profiles](../chromium/profiles.md#a-crashs-minidump-stays-in-the-profile-and-nothing-sends-it-anywhere----measured-2026-12-25)).

**To re-establish it**, run the rig as its README says, with and without the switch, and
read each dump with `dumpsig.py`; run `StackProfilerTests` filtered with the switch taken
out of `BrowserConfiguration.ChromiumArguments`, which must go red on the
`StackSamplingProfiler` thread. For the mechanism, open a dump in `cdb`, `.ecxr`, then
`.cxr` on the context the unwinder was handed and `.fnent` on its instruction pointer.

## Shutdown

**`setupExitWatchdog`** hooks `stdin` close, `SIGINT` and `SIGTERM`, calls
`gracefullyCloseAll()`, and hard-exits after 15 s
(`setTimeout(() => process.exit(0), 15e3)`). Closing stdin is therefore the
graceful teardown path and needs no killing at all.
*Measured 2026-12-25 @ `playwright-core` 1.67.0-alpha-2026-12-17, by addition:* with
a browser that cannot answer, its main process suspended, the server left 18.5 s after
its stdin closed on Chromium and 16.9 s on Firefox: at 15 s it stops waiting, then ends
the browser's tree with `taskkill /T /F` before it exits, and nothing of the tree was
left.
