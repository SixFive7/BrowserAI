<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Testing: a hard requirement, and the release gate

> **Salvaged 2026-08-17 from `TESTING.md`, which is consumed and deleted
> like every other section of the plan.** What moved here is the part that does
> not stop being true once the code exists: the argument for the suite, what the
> build itself must fail on, why the upstream-review gate is the suite,
> not a hook, and why the test harness is ours, not upstream's. What
> stayed behind was the plan's own checklist of tests to write, because the
> suite is now the record of which tests exist. Nothing was reworded in the
> move except links that pointed at files being deleted.

> **This document is a requirement, not an aspiration, and it is not severable
> from the [versioning policy](DECISIONS.md#versioning-policy-everything-floats-the-build-freezes-it).**
>
> [Versioning policy](DECISIONS.md#versioning-policy-everything-floats-the-build-freezes-it)
> puts every dependency on latest at build time. That makes the suite **the only
> thing standing between an upstream change and a shipped regression** --
> floating without a suite that can catch a breaking change is strictly worse
> than pinning. The two decisions are one decision: neither is valid alone, and
> weakening the suite silently converts the versioning policy into a liability.
>
> Three rules follow, and none of them are negotiable per-release:
>
> - **No release is cut with a red test.** Not "a known failure", not "unrelated
>   to this change", not "it passes locally".
> - **No release is cut with a skipped, quarantined or conditionally-ignored
>   test.** A `Skip` attribute in the tree at release time is a red build wearing
>   a disguise. Flakiness is a defect to fix, not a state to tolerate.
> - **Coverage of the boundary is mandatory, not incidental.** Every tool in the
>   surface diffed against the golden `tools/list` snapshot **with its
>   `inputSchema`**, every config key validated against the shipped runtime,
>   every `PLAYWRIGHT_MCP_*` override accounted for. A tool upstream adds,
>   removes or re-shapes fails the build -- that rule is what makes an upstream
>   change a red build instead of a surprise in production.
>
>   ⚠️ *Corrected 2026-08-18 (previously "Every tool **classified by session
>   type** ... An unclassified tool fails the build -- that rule is what makes an
>   upstream addition a red build instead of a **security incident**").* The
>   tool-permission policy was removed: it was never a boundary against the
>   caller, who chooses the session directory and reads the profile inside it as
>   the same Windows user -- [measured 2026-08-18](kb/chromium/profiles.md#chromiums-cookie-store-and-what-it-takes-to-read-one----measured-2026-08-18),
>   which is later than the removal and is recorded that way round.
>   The snapshot was doing the change-detection all along
>   and does it better -- a name-keyed classification never saw a schema change.
>   See [the upstream-review gate](#the-upstream-review-gate).

The founding bug was reproduced during research. Pointing `executablePath` at a
non-existent binary produces:

```
exit code 0  ·  stderr EMPTY  ·  initialize OK  ·  tools/list → 24 tools
tools/call   → JSON-RPC *success* response, body: {"isError": true, ...}
```

**Every conventional health signal is green.** The single bit that says "broken"
is `isError` inside a 200-equivalent body. Transport-level assertions,
protocol-level assertions, exit codes, stderr scanning and `tools/list` **cannot
detect this class at all**.

So: any smoke test that stops at `tools/list` reproduces the exact five-day
blindness described at the top of the charter. The minimum viable assertion is a
real navigation -- measured at **0.43 s** with no network and no local server
([kb: timings](kb/playwright/provisioning-and-timings.md#timings-spawn-resume-idle-close-proxy-overhead)).
Use `data:text/html,<h1>ok</h1>`, not `about:blank` -- the latter succeeds too
trivially and its snapshot is empty.

Five layers, run at different cadences:

| Layer | Drives | Cost | When |
|---|---|---|---|
| **Unit** | stderr classifier, artifact prefix sort, tool filter and re-describe with **names passed through unchanged**, **`session` routing and the one liveness refusal**, lock signature and PID-recycle logic, config validator | ms | every build |
| **Fake child** | Full proxy over an in-process `Pipe` pair -- no `Process`, no Node. Passthrough fidelity, error shapes, image bytes, cancellation, child death | ms | every build |
| **Real-child contract** | Real `node` + the **resolved** `cli.js`, **no browser**. Golden `tools/list` snapshot, negotiated protocol version, argv contract, config-key validation | 2-5 s | **every build** |
| **Smoke** | Real child **and real browser**. `browser_navigate`, `isError`, real stderr classification, process-tree lifecycle | 10-30 s | every build · **mandatory before release** |
| **Update** | Real feed URL resolves and returns a manifest; `vpk pack` can emit a delta; N→N+1 applies and the installed version moves | 1-3 min | **mandatory before release** |

**The real-child contract layer changes character under a floating build.** When
the payload was hand-pinned it was a slow-moving regression check that could
reasonably run nightly. Now it is *the* mechanism that detects an upstream
Playwright change, and it runs on **every build** -- 2-5 seconds is nothing
against the alternative of finding out from a user. Its golden snapshots are the
tripwire; a diff there is not a test failure to suppress but the notification
this whole design exists to produce.

`McpClient.CreateAsync` accepts the `IClientTransport` *interface*, so the fake
child is an in-process `McpServer` joined by two `Pipe`s -- no processes, no
ports, fully parallel-safe.

> ⚠️ **Corrected 2026-08-16 (previously the Fake-child row also claimed "stderr
> back-pressure").** A layer whose whole premise is that it starts no process has
> no stderr pipe to fill, so that item could only ever have been satisfied by a
> fake of the thing under test. It lives where the pipe does:
> `DirectStdioClientTransportTests.AChildThatFillsTheStderrPipeBeforeAnyWorkStillGetsItsWorkDone`
> writes ~20,000 lines -- well past the 64 KiB a Windows anonymous pipe buffers --
> **before** the child writes its report, so a transport that does not drain does
> not fail the test, it hangs it. The other item on that row worth naming is
> **cancellation**, which the layer really can do and does: a call the double
> holds open without blocking its own read loop, so it can still hear the
> notification it is being asked to observe.

**The most important test in the suite** is mechanical: read the real child's
`tools/list` and assert it is exactly the committed snapshot -- every name, in
order, **with every `inputSchema`** -- so a tool upstream adds, removes or
re-shapes is a red build that a human has to adjudicate before a release can be
cut. `VerticalSliceTests` also asserts every one of those names gained
BrowserAI's `session` parameter, because a tool that slipped through the rewrite
would be answerable by the run's own child.

⚠️ *Added 2026-10-08 by addition: the snapshot is what the product answers with
since that day.* The server compiles `upstream-snapshots/tools-list.json` in and
answers `tools/list` from it, so the comparison above now runs at two moments: the
build regenerates the snapshot from the payload and fails on a difference, and every
session the product opens asks its own child for its list and refuses to open on a
difference, byte for byte. `BuiltInToolListTests` holds the published server
answering with no Playwright server running, a real session opening in each
family, the binary carrying the snapshot and the comparison naming the first tool
that differs; `ErrorCatalogueTests.TheInstallIsBrokenRowIsEmittedByASessionChildWhoseListDiffers`
holds the refusal. **`LosslessPassthroughTests` changed meaning with it**: it held the
rewrite of a list the run's own child answered, and holds the rewrite of the list
the rig hands its BrowserAI, which is what the product compiles in.

⚠️ *Corrected 2026-08-18 (previously "assert **every** tool name carries an
explicit session-type classification. An unclassified tool fails the build. That
turns 'a new upstream tool leaks into interactive mode' from a security incident
into a red build", following the charter's
[Known trade-offs](DECISIONS.md#known-trade-offs)).* The classification and the
`(tool, mode)` permission matrix behind it were removed on 2026-08-18: they were
never a boundary against the caller, who owns the session directory and therefore
the profile inside it. The sentence is kept in corrected form and not deleted
because "the most important test in the suite" moved, and a reader who learned the
old one needs to be told where.

**The gap between builds, and what actually covers it.** Every build resolves
latest, so every build is already a drift check. What remains is the quiet week:
upstream publishes **daily alphas**, so a week with no commits is a week in which
the tree silently diverges from what was last proven green. There are **no
automated checks of any kind** -- no hosted CI, no scheduled job, no git hook
([DECISIONS → Locking, logging, versioning and registration](DECISIONS.md#locking-logging-versioning-and-registration)).

⚠️ **That sentence was false between 2026-08-18 and 2026-08-20 and is true again.**
Hosted CI existed for those two days and was removed at the maintainer's decision;
[Continuous integration](#continuous-integration) below is what is left of it, and
what it cost to remove.

Two things close it, and neither is a scheduled job:

- **[The daily drift check](../AGENTS.md#the-daily-drift-check)** -- a directive that
  fires at the start of a working session, not on a clock.
  ***Corrected 2026-08-18 (previously "It runs by construction, because the check
  happens when the work happens").*** **That is reasoned, not measured, and the
  reasoning does not hold in the case this bullet is answering.** The gap
  [`drift-check.json`](../drift-check.json) names is *"a quiet month is a month in
  which upstream can move unobserved"* -- and a directive that fires only when
  work happens is, by definition, silent during a quiet month. It closes the
  *working-session* half and nothing else. What is actually established is
  compliance so far: `lastChecked` was stamped on four consecutive days against
  commits on six, on a repository that has never yet had a quiet period. **The
  release checklist below is what really closes the gap**, because it re-resolves
  before anything reaches a user; this bullet catches drift earlier and only
  while somebody is working.
- **[The release checklist](RELEASING.md)** -- which re-resolves everything
  and requires green before a release may be cut, so a quiet period cannot reach
  a user unexamined.

What is genuinely lost is *predictability*: the first build after a quiet period
discovers the divergence instead of being told about it in advance. That cost is
accepted, recorded here, not softened, and **is part of what the post-v1
review of the no-automated-checks decision has to weigh**.

Lifecycle tests must wrap themselves in their own job object (`KILL_ON_CLOSE`,
`using`-scoped) so a failed assertion cannot leave a stray `chrome.exe`, and must
never match processes by image name -- a test that kills `chrome.exe` by name will
one day close the developer's browser.

**A record in the machine's shared process log is matched by its writer's whole
identity, `(pid, creationFileTime)`, and never by the pid alone.** *Added
2026-10-10.* The log keeps thirty days of every BrowserAI on the machine and
Windows reuses pids inside that window, so a check scoped by a bare pid is
answered by a stranger's history. `ProcessLogRecords` has matched on the pair
since 2026-08-29, and `SaturationTests.TheDesignPointHoldsWithEveryProcessBrowserAndSessionAtOnce`
did not: planted red on 2026-10-10 with the background's records kept out of the
shared log, it passed, because the background was pid 70276 and 36 records of a
BrowserAI of 2026-09-17 under that number stood in the files it read. Its
torn-record scope, its record count and its every-process-wrote check now read the
pair from each record's header, and
`SaturationTests.AStrangersTornRecordIsNotThisRunsAndOneThisRunWasPartyToIs` holds
a recycled pid as a stranger's at either end of a tear. ⚠️ *Added later on 2026-10-10
by addition:* the same arm's cleanup of the shared app root keyed on the bare pid as
well, read after its processes had died, and now takes only the instance folder its
background made while it lived: the background's pid at the front of the name and a
creation time between that process's own and the close of its job.
`SaturationTests.TheBookkeepingReclaimTakesOnlyWhatThisRunsBackgroundMadeWhileItLived`
holds the rule over folders whose creation times it sets.

**Every run starts by reclaiming what a previous run may have leaked.** Settled
2026-08-16. This suite drives machine-wide named objects, real processes and real
directories, so a run that is killed -- a failed assertion taking the host with
it, a debugger detached, a CI agent recycled -- leaves state behind that the
*next* run meets as a failure. That failure reports the wrong cause: it names the
change under test while describing the previous run's crash, and the time goes on
the wrong bug.

The reclaim pass runs before anything else and is idempotent:

- **The machine-wide mutexes are acquired with `AbandonedMutexException` caught
  and treated as acquired**, which is race R3 (`StraySweepTests`) met in the test
  host, not in production. Unhandled, one crashed run disables the suite
  the same way it would disable sweeping.
- **Anything the previous run recorded is terminated by `(pid,
  creationFileTime)`** from its own spawn record -- never by image name, which is
  the rule `NeverByImageNameTests` enforces and which applies to test code with no
  exception. A PID whose creation time no longer matches is skipped, not killed.
  `SpawnRecord` is the record: `.work\spawn-record.txt`, one row per process the
  harness starts, appended by `JobObjectScope.LaunchAsync` and `ProbeProcess`, read by
  the pass before it touches the tree -- a live process is what holds the files a
  delete cannot take, so the other order reports a locked file and names the wrong
  cause. ⚠️ *Written 2026-08-19; before that **nothing wrote a record**, so this
  bullet had no input and the pass quietly did nothing while reading as though it
  did.* It terminates the process it named, not a tree, because
  `Process.Kill(entireProcessTree: true)` is banned repository-wide; a grandchild
  is the job object's business.
  `ProcessLogTests.TheSpawnRecordEndsAPreviousRunsProcessAndSkipsARecycledPid`
  drives all three cases, and the middle one is **this test host's own pid with a
  deliberately wrong creation time** -- a reclaim that regressed to matching on the
  number alone would end the run, not fail it.

  ⚠️ **Corrected 2026-08-29 (previously "one line per process the harness starts ...
  read and *emptied* by the pass").** A row also names its **owner** -- the identity
  of the process that started the recorded process and holds the job object
  containing it -- and the pass terminates a subject only when that owner is
  neither this process nor any process still running. Rows it declines are written
  back verbatim, so the file is rewritten, not emptied. **The previous
  behaviour was a machine-wide kill with no interlock**: the pass runs on first use
  of a scratch root *in each process*, so a second harness process reading a live
  run's record ended that run's browsers, probes and slices with exit code 1 and
  then deleted the tree they were using -- measured 18 of 18, and the reason
  [`QUESTIONS.md`](QUESTIONS.md) §8a exists. **The pass also announces what it
  ends**: one `WARN` per terminated process in the machine's process log, naming
  the identity, the owner it found gone, the exit code and the record it was
  honouring; a pass that ended nothing stays silent. This does *not* make two
  concurrent suite runs safe -- see [the working rules](../AGENTS.md) -- it makes them
  stop killing each other's processes.
- **The scratch root is deleted with the routine that survives a locked file**
  (`TreeDelete`), because the common leftover is a session directory a browser
  has not finished letting go of, and a delete that fails whole here fails the run
  for the previous run's reason.

  ⚠️ **The scratch root every checkout shares takes only folders whose owner is
  gone -- *added 2026-10-10 by addition, 5 a, the maintainer's words verbatim:
  "5 a"*.** `%LocalAppData%\BrowserAI-test-scratch` is one folder for every
  worktree, and until that day the pass deleted everything in it, so a run in one
  worktree deleted a live gate's app roots in another: proven 2026-10-08. Each
  folder there now gets an owner record beside it, `<folder>.owner`, written before
  the folder by `ScratchRoot.CreateUnderProfileAsync` and naming the process that made
  it by pid and creation time, the way `.work\installer.lock` names a holder. The
  pass deletes a folder only when that process is gone, or when it has no record
  and was made more than a day ago, and every folder it deletes is a line in the
  machine's process log, `BrowserAI.Tests.ScratchReclaim[1]`, with the UTC moment
  and the deleting process's pid and creation time, so the next deletion names its
  deleter. `ScratchReclaimTests.AnotherTestHostsReclaimTakesOnlyTheFoldersWhoseOwnersAreGone`
  drives the pass from a second test host while the first holds a folder, and was
  watched red against the old pass, which deleted that folder with the rest. A folder
  that went only in part is `BrowserAI.Tests.ScratchReclaim[2]`, which says how many
  nodes would not go and that the folder keeps its owner record until a later pass takes
  the rest -- *added 2026-10-10 by addition, round 2 of the texts review (previously the
  `[1]` line said such a folder was deleted)*. **The
  repository's own scratch keeps the old pass**: it is one per checkout, so what
  keeps two runs in one checkout apart is still the suite lock, which nothing
  enforces.
- **Leftover session-index entries are removed**, since the index is machine-wide
  and a test run's entries otherwise show up in a developer's real
  `browserai_list`.

**The pass is itself a test.** It runs the same reclaim the product performs, so a
defect in reclaim shows up as a suite that cannot start clean -- which is a louder
signal than a sweep that quietly finds nothing.

**The update path needs its own tests, and one of them has to be a real
upgrade.** Put every Velopack call behind an interface with `virtual` network
methods so the check → download → apply state machine can be driven
hermetically; that seam is what lets the in-house prior art hold 48 update tests
without ever touching the network. But both bugs that actually shipped in that
prior art sat *outside* that seam -- the feed-URL composition, and the wrapper
class itself, which has no tests at all. So the pre-release lane must also spend
real time on two assertions the hermetic tests structurally cannot make:
**resolve the production feed URL** over HTTP and assert a manifest comes back (a
local-directory source composes paths differently and will pass where production
404s), and **publish N→N+1, apply it, and assert both that a delta package was
generated and that the installed version moved**. Delta granularity is the reason
Velopack was chosen at all ([kb](kb/packaging/velopack.md#the-update-lane-end-to-end-against-a-real-feed)),
and nothing in-house had ever proved `vpk` produces one before 2026-08-16.

⚠️ **RE-SCOPED 2026-09-22: THAT IS A CLAIM ABOUT WHAT `vpk` CAN DO, AND IT IS NO
LONGER A CLAIM ABOUT WHAT A RELEASE SHIPS.** *Previously the paragraph above
stood alone, and "delta granularity is the reason Velopack was chosen at all"
read as a description of the product.* Every release packs **full packages
only** from 1.1.0, at the maintainer's decision
([DECISIONS](DECISIONS.md#locking-logging-versioning-and-registration)), so
`build/New-Release.ps1` passes `--delta None` and no published feed carries a
`Delta` row. **What this layer proves is unchanged and still worth proving** --
that `vpk` produces a delta when asked, and that an N→N+1 apply moves the
installed version -- because the second half is the update lane itself and the
first is what makes the decision a choice, not a limitation. **The
choosing is now asserted, not assumed**, by
`ReleaseScriptTests.EveryReleasePacksFullPackagesOnlyAndTheFeedCarriesNoDeltaRow`,
whose positive control is exactly the delta this paragraph describes.

## How the suite is run: detached, teed, and the log polled

**Settled 2026-08-23. This section owns the invocation; every other file points
at it.** A suite run here is two minutes on a quiet machine and has been over
four on a loaded one, and until this was written the documented way to start one
was to type `dotnet test` and let it stream.

**Never let the run hold the caller's pipe.** `dotnet test` starts MSBuild nodes
and a test host, and the test host starts probes and browsers -- and a grandchild
that inherits the stdout handle keeps the pipe open after the command it came
from has exited. The caller then never sees EOF, **so its declared timeout does
not fire**: the call is wedged, and no timeout, no `Stop` hook and no watchdog
can reach it, because a wedged caller never reaches a turn boundary at all. That
is not a hypothetical -- it cost a full night's work once, 824 minutes against a
400-second limit. The second half is cheaper and happens more often: **a run
stopped part-way used to take its output with it**, so the evidence of the thing
you stopped it to look at was gone.

Both are answered by the same shape. Redirect the run into a file, detach it, and
poll the file.

**From PowerShell:**

```powershell
$root = (Get-Location).Path
$root = $root.Substring(0, 1).ToUpperInvariant() + $root.Substring(1)   # C:\... -- forced
$log  = ".work\suite\ps-$(Get-Date -Format yyyyMMdd-HHmmss).log"
$run  = "`$env:BROWSERAI_DRIVE_CASE='upper'; dotnet test '$root\BrowserAI.slnx' 2>&1 |" +
        " Tee-Object -LiteralPath '$log'; Get-Content .work\suite-coverage.txt | Add-Content -LiteralPath '$log'"
Start-Process pwsh -PassThru -WindowStyle Hidden -WorkingDirectory $root `
    -ArgumentList '-NoProfile','-Command',$run
```

**From Git Bash:**

```bash
root=$(cygpath -m "$PWD")                                              # C:/...
root="$(printf %s "${root:0:1}" | tr 'A-Z' 'a-z')${root:1}"            # c:/... -- forced
log=.work/suite/bash-$(date +%Y%m%d-%H%M%S).log
nohup bash -c "BROWSERAI_DRIVE_CASE=lower dotnet test '$root/BrowserAI.slnx' 2>&1 | tee $log
               cat .work/suite-coverage.txt >> $log" >/dev/null 2>&1 </dev/null &
```

⚠️ **AND SINCE 2026-09-23 THOSE TWO INVOCATIONS ARE FILES IN THE TREE,
NOT SOMETHING RETYPED FROM THIS SECTION -- Q239 b, *added by addition*.**
Four drivers, two per shell, plus the clearance snapshot they share:

| File | What it is |
|---|---|
| [`build/Invoke-OrdinaryGate.ps1`](../build/Invoke-OrdinaryGate.ps1) | one run, forces `C:\`, declares `upper` |
| [`build/invoke-ordinary-gate.sh`](../build/invoke-ordinary-gate.sh) | one run, forces `c:/`, declares `lower` |
| [`build/Invoke-ReleaseGate.ps1`](../build/Invoke-ReleaseGate.ps1) | three runs under `BROWSERAI_RELEASE_RUN`, forces `C:\`, declares `upper` |
| [`build/invoke-release-gate.sh`](../build/invoke-release-gate.sh) | three runs under `BROWSERAI_RELEASE_RUN`, forces `c:/`, declares `lower` |
| [`build/New-Release.ps1 -TestPackOnly`](../build/New-Release.ps1) | the suite's installer, packed from the publish the run tests (two until 2026-10-08, D7 a), under the lock and before the first run -- *added 2026-09-24, Q287 a; see [the suite's installer](#the-suites-installer-is-packed-from-the-tree-before-each-run)* |
| [`build/InstallerLock.ps1`](../build/InstallerLock.ps1) | the drivers' half of `.work\installer.lock`: each driver takes it for its own pid before its first clearance snapshot, declares the token in `BROWSERAI_INSTALLER_LOCK_HELD` for the run it starts, and lets it go at the end -- *added 2026-09-24, Q291 a; see [the installer lock](#the-installer-lock-is-the-suites-own)* |
| [`build/Get-ClearanceSnapshot.ps1`](../build/Get-ClearanceSnapshot.ps1) | the six readings compared either side of every run, and it never repairs what it finds -- *six since 2026-09-24 (previously five), when the hooks began registering with Codex and `~\.codex\config.toml` became a file a run must not change*. ⚠️ *The registration reading is a read-only parse of the `browserai` entry in `~/.claude.json` since 2026-09-24 (previously `claude mcp get browserai`), Q281, the maintainer's words verbatim: "Q281 a". The client's own verb starts the client, which health-checks the server and can write that very file; `SuiteCoverageTests.TheClearanceSnapshotReadsTheRegistrationWithoutStartingTheClient` holds the parse*. ⚠️ *The Codex reading is the `[mcp_servers.browserai]` entry of `~\.codex\config.toml`, line for line, since 2026-09-24 (previously the whole file by length and SHA-256), Q292, the maintainer's words verbatim: "Q292 a - Same for claude code". The Codex desktop app rewrites that file when it starts, and a whole-file hash stopped a gate on it; the Claude Code reading was already the entry alone. `SuiteCoverageTests.TheClearanceComparesOnlyEachClientsBrowserAiEntry` runs the script against a scratch profile, rewrites both files around the entry and then the entry itself, and holds both halves*. ⚠️ *And a seventh reading since 2026-09-24, Q294 b: `HKCU\Environment\Path` read raw -- its kind, its length and the SHA-256 of its unexpanded text, and every entry naming BrowserAI. The install and uninstall hooks write it now and the test pack runs them in every gate, so it must come out of every gate byte-identical; `SuiteCoverageTests.TheClearanceReadsTheUserPathByteForByte` compares the line with the test host's own read*. ⚠️ *And a ninth since 2026-10-10, the maintainer's 9 a: the toasts' activator under `HKCU\Software\Classes`, the real application id's and the test pack's, each id's `CustomActivator` value and the class derived from the id as the product derives it, with the test pack's marked `MUST BE ABSENT`. No test may write where Windows reads the class, so `SuiteCoverageTests.TheClearanceNamesATestPacksActivatorLeftBehind` runs the script over a scratch key through its `-ClassesKey`, which the gate never passes*. ⚠️ *And an eleventh since 2026-10-13, the maintainer's 160 c, verbatim: "160 c": the records under the data root's `tool-lists` keyed by a test host of this checkout, which a session's start records under `.work\clearance\test-hosts` and whose records its end removes, with any left marked `MUST BE ABSENT`. `SuiteCoverageTests.TheClearanceNamesAToolListRecordATestHostLeftBehind` runs the script over a scratch data root through its `-DataRoot`, which the gate never passes. The tenth, the folder links' scheme of 2026-10-12, is in the script's own description*. *And since 2026-12-21 the seventh names every entry under `%LOCALAPPDATA%\BrowserAI-test-scratch` as `MUST BE ABSENT`, 230 a, the maintainer's words verbatim: "230 \*", each with a `remove with:` line that leaves the value's kind and every other entry as they were. A real-installer arm's hooks put such an entry there and its reclaim takes it off, so one that stands is a cut-off run's, and one that stood on both sides of a run compared equal. `SuiteCoverageTests.TheClearanceNamesAUserPathEntryUnderTheSuitesScratchFolderWithTheLineThatRemovesIt` runs the script over a scratch key through its `-EnvironmentKey`, which the gate never passes, and runs each removal line it prints against that key*. ⚠️ *And a twelfth since 2026-12-25, for RegisterAI 1.0.0, whose `register` and `unregister` write Claude Code's own settings: every `allow`, `ask` and `deny` rule of `~/.claude/settings.json` that names `mcp__browserai`, and nothing else of that file. It is always the file under the profile, whatever `CLAUDE_CONFIG_DIR` says, so a run that started RegisterAI without a scratch folder shows as a rule left behind or a rule taken away. `SuiteCoverageTests.TheClearanceNamesEveryRuleAboutBrowserAiInClaudeCodesOwnSettings` runs the script over a scratch profile with doctored files*. ⚠️ *And a thirteenth since 2026-12-26, for the app RegisterAI 1.0.0 adds: the lines of `~/.dsh/cordis.patch.yml` and of `~/.dsh/profiles/desktop/cordis.patch.yml` that name BrowserAI, and nothing else of either file, always under the profile, whatever `DSH_HOME` says. `SuiteCoverageTests.TheClearanceNamesEveryLineAboutBrowserAiInDeepSeekHarnessesOwnSettings` runs the script over a scratch profile* |

⚠️ **THIS IS NOT THE SHARED WRAPPER SCRIPT `AGENTS.md` FORBIDS, and the
difference is the whole reason there are four files.** That rule is about one
script standing in for both halves, which would run one instrument twice and
report what two report. Each of these forces and declares **its own** spelling,
and `SuiteCoverageTests.EveryGateDriverDeclaresTheDriveLetterSpellingItForces`
reads all four as text and fails if a driver forces one case and declares the
other, if a shell's half forces the case the other shell's must, or if an
ordinary half sets the release variable.

**Why they were moved at all, and it is a measured cost, not a
preference.** They were recreated from this section every session and lived in
the ephemeral scratch folder, so the closing wipe took them every time. On
**2026-09-22 at 19:26** one was launched after a wipe that had removed it: it
died on its first line, in milliseconds, and **read exactly like a driver that
was working** -- fourteen minutes were lost waiting on it. That is also why each
driver prints a `starting` line, and why the caller must read the driver's own
log for it before waiting.

⚠️ **A DRIVER HANDS ITS RUN A FILE AND WAITS FOR THE RUN'S OWN PROCESS -- 64 c,
the maintainer's words verbatim: *"64 c now"*, added 2026-10-11 by addition.**
Until that day each driver read `dotnet test` through a pipe, a `Tee-Object` in
PowerShell and a `tee` in Git Bash, the shape of the two invocations above, and a
pipe ends only when every process holding its write end has closed it. Twice that
day a suspended child of a test host held it after the run had printed its
summary, and the driver waited with nothing in any log to say why ([the hazard
index](HAZARDS.md#hazard-index), the frozen-child wedge). Each driver now starts
the run with its output redirected to the run's log, waits for that process, and
copies the log into its own output as it grows; the coverage block is appended
with the log shared, because a child the run left behind may still hold it open.
`GateDriverTests.ADriverFinishesWhileAChildItsRunLeftBehindStillHoldsTheRunsOutput`
runs all four against a run that leaves such a child behind. **The two invocations
above are still the 2026-08-23 shape**, and a run started by hand that way can
still be held by such a child, which is one more reason the drivers are the way to
run a gate.

⚠️ *Added 2026-11-18 by addition, the maintainer's 188 a, in his words verbatim: "188 a -
only surface this question again after you have verified if that solution works."* **The
PowerShell arms run the drivers under whatever `pwsh.exe` the search path names, the Microsoft
Store's packaged one included.** That PowerShell is an app execution alias, for which Windows
refuses the job list, so `JobLauncher` starts it suspended with the desktop-app policy that keeps
what it starts in the arm's job, assigns it and resumes it ([the hazard
index](HAZARDS.md#hazard-index),
[kb](kb/windows/processes.md#a-packaged-executable-is-refused-a-job-list-and-what-it-starts-leaves-the-job-unless-the-desktop-app-policy-keeps-it----measured-2026-11-18)).
The four arms were red under the Store's PowerShell 7.7.0.0 until that day.
`JobContainmentTests.ThePowerShellOfTheGateDriversAndEverythingItStartsAreContained` holds, both
ways a driver starts a child, that the child is in the job and gone after the launcher is ended,
and `JobContainmentTests.OnlyAnAppExecutionAliasTakesThePackagedLaunch` that only an alias takes
that launch.

⚠️ **A DRIVER RUNS NOTHING ON A MACHINE THAT IS NOT CLEAN -- 212 c, the
maintainer's words verbatim: *"212 c"*, added 2026-11-18 by addition.** The
snapshots either side of a run are compared, and a reading flagged on both sides
compares equal: that day a gate's PowerShell half ended *"clearance clean"* while
both of its snapshots flagged `browserai-test` ([the hazard
index](HAZARDS.md#hazard-index)). Each driver now takes its before snapshot first,
under the installer lock and before the test pack, and when it flags anything as
`MUST BE ABSENT` the driver packs nothing, runs nothing, lets the lock go and ends
with `ORDINARY-PS-REFUSED-ON-CLEARANCE`, or its own shell's and gate's form of it,
after printing each flagged reading with the `remove with:` line the snapshot
writes beside it. The command is printed and never run: clearing a reading is a
person's call, and the leftover uninstall key's line carries the two checks the
section on that key names. A release driver's snapshot before its test pack is
`<prefix>-before`; each of its runs still takes its own pair.
`GateDriverTests.ADriverRunsNothingWhenItsBeforeSnapshotFlagsWhatMustBeAbsentAndNamesTheRemoval`
holds all four, and `SuiteCoverageTests.TheClearanceNamesATestPacksLinkSchemeLeftBehind`
the removal line.
*Added 2026-12-21 by addition, 230 a, the maintainer's words verbatim: "230 \*"*: an
entry of the user PATH under the suite's scratch folder is one of those readings, and
`GateDriverTests.ADriverRunsNothingWhileTheUserPathHoldsAnEntryUnderTheSuitesScratchFolder`
holds all four drivers over the real script, run beside each one over a scratch key.

*Added 2026-12-25 by addition:* **three more of the things a run can leave behind are
readings, each marked `MUST BE ABSENT` with a `remove with:` line.**

- **A task of any test pack.** Every logon task whose name begins `BrowserAI.app.` is one,
  whatever the id a pack was given, `BrowserAI.app.test.planted` included; the shipping
  install's begins `BrowserAI.app sign-in` and is never among them. *Previously
  `BrowserAI.app.test *`, with a space, which a derived id does not match.*
  `SuiteCoverageTests.TheClearanceNamesATestPackTaskLeftBehind` plants one of each.
- **A process running from `%LOCALAPPDATA%\BrowserAI-test-scratch`**, where the
  real-installer arms install. The Task Scheduler starts the background of such an install,
  so it is in no job of the suite and outlives a test host that is ended. The reading gives
  its pid, its creation time and its path, and chooses it by that path
  (`build/Get-ScratchProcesses.ps1`); its removal line ends the pid only while both still
  match. `SuiteCoverageTests.TheClearanceNamesAProcessLeftRunningFromTheScratchFolder`
  leaves one and runs that line. *Since 2026-12-26 the path is asked of the kernel, through
  a handle*: WMI and `Get-Process` give none for a process left suspended, which is what a
  client or a RegisterAI becomes when its starter is ended inside its start, and
  `SuiteCoverageTests.TheClearanceNamesAProcessLeftSuspendedInTheScratchFolder` leaves one.
  **It says something only under the installer lock**, which
  a driver holds from before its first snapshot to its end: a snapshot taken by hand while a
  run is under way names that run's own processes.
- **The suite's own Start Menu shortcut, `BrowserAI (suite).lnk`**, which its uninstall
  removes. `SuiteCoverageTests.TheClearanceNamesTheSuitesOwnShortcutLeftBehind` holds it.

*Added 2026-12-26 by addition:* **a reading of something that must be absent says `MUST BE
ABSENT` when it fails, too.** Until then it wrote `UNREADABLE` and its reason, the same line
before and after a run, so a reading that could not be taken compared equal and the gate
called the machine clean. Such a line carries no `remove with:`, because what has to be
cleared is not known. `SuiteCoverageTests.AReadingOfWhatMustBeAbsentThatFailsIsFlagged` holds
it.

⚠️ **Between two runs, wait for `.work\test-scratch` to be released, not
for the first run to report.** *Added 2026-09-15.* A test host that has printed
its summary has not necessarily let go: on the 2026-09-15 release gate, **137
rig directories were still handle-held after run 1 reported**, and the second
run then created its own beside them, so the reclaim pass at the head of run 2
was contending with a tree the previous host was still unwinding. The cheap
check is the directory itself -- clear it, and start the next half only once it
is **empty**:

```powershell
while ((Get-ChildItem .work\test-scratch -Force -ErrorAction SilentlyContinue).Count -gt 0) {
    Remove-Item .work\test-scratch\* -Recurse -Force -ErrorAction SilentlyContinue
}
```

⚠️ **That block does not run under every agent harness, and the failure is a
refusal, not a no-op -- *added 2026-09-21 by addition, because the block
above is what a human types and is correct at a PowerShell prompt*.** Claude
Code's PowerShell tool refuses the **wildcard** form outright, with
*`Remove-Item on system path '.work\test-scratch\*' is blocked. This path is
protected from removal.`* -- measured 2026-09-21 against a real rig directory,
with the same directory then removed by the form below, which is the positive
control that separates *the guard refused* from *there was nothing there*. The
guard reads the **argument**, so piping the same children in is accepted:

```powershell
while ((Get-ChildItem .work\test-scratch -Force -ErrorAction SilentlyContinue).Count -gt 0) {
    Get-ChildItem .work\test-scratch -Force -ErrorAction SilentlyContinue |
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
}
```

**Both forms clear the same set and the loop condition is unchanged**, so the
step and its meaning are the same; what differs is only which spelling a harness
will let through. Nothing enforces either, for the reason the paragraph below
gives.

A directory that will not clear is the signal, not the inconvenience: something
from the last run is still alive. **Nothing enforces this** -- it is a property of
two runs, not of one, and no test inside either can see the other.

⚠️ **This step was also hiding a product defect, and that is worth knowing about
a step whose job is hygiene -- *2026-09-17*.** Until that day the reclaim pass
could not take a read-only file, and `.git` is full of them: git writes every
loose object read-only, and `Runtime/TreeDelete` called `File.Delete` on the
attribute as it found it. The 2026-09-17 release gate went red at the head of its
own run 1, on a tree nobody had changed -- a `release-notes-tag-*` rig left by a
**filtered** run twenty minutes earlier, six objects answering *Access to the path
'...' is denied*, eleven directories above them answering *The directory is not
empty*. **It was deterministic and not a race**: the rig's own `Dispose` had been
failing the same way on every run since the arm was written, and
`Remove-Item -Recurse -Force` clears the attribute, so the block above had been
removing the evidence between every pair of runs for as long as anybody had been
typing it. `TreeDelete` clears the attribute and retries since that day
([the hazard row](HAZARDS.md#hazard-index)), so a run leaves no residue of this
shape at all -- the clear is back to being about **handles**, which is what the
paragraph above measures. **Clear after a filtered run too**: a filtered run is a
development convenience and its residue is not.

Then poll `$log` -- `Get-Content -Tail`, `tail -c`, or wait on the summary:

```bash
until grep -q "Test run summary" "$log"; do sleep 5; done; tail -12 "$log"
```

**Four things this shape has to keep, and does:**

- **Each half forces its own drive-letter spelling and declares what it forced**,
  which is the entire point of running both -- see
  [the section below](#the-two-spellings-are-forced-and-the-run-says-which-one-it-got).
  A wrapper script shared between the two shells would destroy exactly this and
  would look like a simplification.

  ⚠️ ***Corrected 2026-08-24 (previously "The shell the test host inherits is
  still the shell you started from ... `Start-Process pwsh` from PowerShell and
  `bash -c` from Git Bash each pass their own working directory down, so the
  drive letter still arrives `C:\...` from one and `c:\...` from the other --
  verified 2026-08-23, on the six-run gate that shipped this section, by reading
  the spelling back out of each log").*** The verification was real and the
  property was not: it holds run to run and not by construction. **On the
  2026-08-24 gate all six runs received `C:`** -- three of them silently
  duplicating the other three -- and the gate reported exactly what a genuine
  two-instrument gate reports; on the very next gate the two shells did differ.
  What was inherited was never the *shell*, it was whatever started the shell.
- **Everything the gate reads is still produced**: the `total` / `failed` /
  `succeeded` / `skipped` block, the coverage block, and the run's file
  artifacts. The coverage block goes to `.work\suite-coverage.txt` and the HTML
  report to `TestResults\` regardless of where the console output went.
- **`Tee-Object` and `tee` both flush as the run goes**, so the log is readable
  while the run is still going and survives the run being killed. Observed
  directly: the log carried the test host's first line 90 seconds before the
  summary arrived.
- **The window is hidden, not absent**, because a detached run still
  starts a process and [every launch in this tree suppresses its
  console](../AGENTS.md). A run started this way puts nothing on the screen.

⚠️ **A red arm can keep its scratch folder in `.work\kept\`** -- *added 2026-10-12, the
maintainer's 94 a, in his words verbatim: "94 your recommendation"*. The reclaim at the
head of every run deletes `.work\test-scratch` whole, and every gate driver clears it
before its run, so a rig's session folder, whose record says how its browser ended, went
before anybody read it. `Harness/KeptOnRed` moves an arm's scratch folder under
`.work\kept\`, in a folder named for the moment, the test host's pid, the arm and the
first eight characters of a GUID, and the arm's failure says where after its own message.
The real Chromium arm of `ScreenshotLimitTests` is the one arm that does it. ⚠️ **Every gate
driver copies the kept folders into its run's records** -- *corrected 2026-10-12 (previously
"**The drivers do not copy it**, so whoever collects a red run's evidence copies the folder
the failure names"), the maintainer's 119, in his words verbatim: "119 your
recommendation"*. After each run and before its clearance comparison, a driver copies every
folder under `.work\kept\` into `.work\suite\<tag>-kept\`, beside the run's log, made fresh
for the run, and names each one in its own output and in the run's log, with whether that
run kept it; a folder it could not copy whole is named with the error, and a run with none
says so. Nothing deletes a kept folder, so a later run copies it again and names it as kept
before that run. `KeptOnRedTests` holds the move and the message over a kept root of its
own, and `GateDriverTests` the four drivers' copy.

**`BROWSERAI_RELEASE_RUN=1` goes on the same invocation** -- set it in the
detached shell's own environment, not the caller's, or the variable is not where
the test host will read it. [Release checklist item 8](RELEASING.md#8-run-everything)
is where that matters and what it changes.

**Nothing enforces this.** A test could read this file and check the code fence
still says `nohup`, and that would assert the documentation, not the
practice; the practice is a habit of whoever types the command, and this section
is the reader it needs.

### The suite's installer is packed from the tree before each run

**Q287, decided 2026-09-24 by the maintainer, verbatim: *"Q287 a"*.** *Previously
the real-installer arms installed whatever pack a release cut had left in
`Releases\test-pack`*, which on the day the per-client registration record landed
was a 1.1.0 build writing the old record: no real `Setup.exe` had run a hook this
tree wrote since the last release. **Every gate driver now runs
`build/New-Release.ps1 -TestPackOnly` after taking the installer lock and before its
first run.** It packs `BrowserAI.app.test` from the two publishes the run tests --
`src\BrowserAI\bin\Release\...\publish` and the configuration app's (one publish since 2026-10-08, D7 a: the one executable's) -- refuses a publish whose
baked version is not the tree's, and packs the same directory once more under the
shipping id into `Releases\test-pack\twin`, so the arm that compares the two packs
keeps comparing two packs of one publish. It never reads or writes the shipping feed,
renames no download, archives nothing and writes no manifest, body or upload set;
the twin's installer and archive are deleted as soon as they exist. **Publish both
slices before starting a gate**: the step reads the publishes and does not make
them, and the ILC check is the publish's own log.

**What holds it.** The `release installer` capability is absent unless the test pack
carries, byte for byte, the published server and app (`ReleaseLayout.TestPackMismatchAsync`),
and `SuiteEnvironment.RequireReleaseInstallerAsync` then holds the publish to the tree
through `PublishedSlice.EnsureFresh`. `RealInstallerTests.TheSuitesInstallerIsTheBuildThisRunTested`
drives the byte comparison both ways over archives it composes;
`ReleaseScriptTests.ATestPackOnlyRunPacksTheSuitesInstallerAndItsTwinAndNothingElse`
runs the mode for real into a scratch output that already holds a shipping feed, and
requires every byte of it unchanged; and
`SuiteCoverageTests.EveryGateDriverPacksTheSuitesInstallerFromTheTreeBeforeItsRun`
reads all four drivers. A pack takes about forty seconds
([kb](kb/packaging/velopack.md#how-long-a-test-pack-takes----measured-2026-09-24)).

⚠️ **A release gate packs it from the release publish -- Q305, decided 2026-09-25 by the
maintainer, in his words: *"Q305 a"*.** *Added by addition; until that day every driver
packed from the two dev publishes, so at a cut the real-installer arms installed bytes the
release does not ship (ILC makes different bytes of one tree on every publish).* The two
release drivers pass `-FromReleasePublish`, which packs from `artifacts\publish-release`,
the directory [release checklist item 7](RELEASING.md#7-build-clean) publishes both
projects into, and refuses one whose baked version is not the tree's. **The two ordinary
drivers still pack from the dev publishes** and must not pass it: an ordinary gate made no
release publish. In a release run the `release installer` capability compares the pack
with the release publish (`ReleaseLayout.PackedBinaries`), and the slice arms still drive
the dev publishes, so a release gate needs both publishes. The driver scan above holds
both halves, and was watched red against the two release drivers as they stood.

⚠️ **The arm that classifies the release directory's files asks for a shipping release of
its own** -- *added 2026-10-10 by addition, round 2 of the texts review, found by the
final gate.* `ReleaseScriptTests.NothingElseInTheReleaseDirectoryIsPublished` reads every file a
pack leaves at the top of `Releases\`, and it asked for the `packed release` capability,
which the test pack's twin under `test-pack\twin\` satisfies, so in a fresh worktree, where
the gate's test pack is the only pack there is, it failed on a directory with nothing at its
top. It asks for `shipping release` now, a shipping pack's full package at the top of the
directory (`SuiteEnvironment.RequireShippingReleaseAsync`), which reads ABSENT there and skips the
arm loudly, naming `build/New-Release.ps1` and the main checkout's `Releases` folder; a
release run fails on it, since a release is cut into that directory before it is gated.
Watched red against a copy of a fresh worktree's `Releases\` holding only the twin, and
watched skip against the same.

### The installer lock is the suite's own

**Q291, decided 2026-09-24 by the maintainer, verbatim: *"Q291 a"*.** *Previously a
convention nothing in the tree read*: every run that included `RealInstallerTests`
was to be started by somebody holding `.work\installer.lock` by hand. Those arms
install the test pack under one Add/Remove key and one Start Menu title, and since
Q294 b they put its folder on the user's PATH, so two at once is the collision the
test id exists to prevent.

**The suite takes it from a session hook**, which no filter can deselect, and lets it
go when the session ends: `InstallerLock.TakeAsync` creates the file naming the test host's
pid and creation time, waits for a live holder up to `TestDefaults.InstallerLockWait`,
and takes over from a holder that is gone. **A gate driver takes it first**, through
[`build/InstallerLock.ps1`](../build/InstallerLock.ps1), and declares the token in
`BROWSERAI_INSTALLER_LOCK_HELD`, so the test host finds the holder it was told about
and neither waits for it nor lets it go; a host that took the lock itself declares it
the same way for the child test hosts some arms start. A run that could not take it
runs no installer arm: the `release installer` capability reads absent and names the
holder, which is a skip in an ordinary run and a failure in a release run. The
coverage block's **`installer lock`** row says which of the three it was -- `TAKEN`,
`HELD` or `WAITED`.

**Held by:** `InstallerLockTests` (the decision over constructed readings, this run's
own hold, and the drivers' script driven against a scratch lock for a live, a foreign
and a dead holder) and
`SuiteCoverageTests.EveryGateDriverHoldsTheInstallerLockForItsWholeRun`, which reads
all four drivers. **One file for every checkout**: a linked worktree resolves the main
checkout's `.work` through its `.git` file, because the state the lock guards is the
machine's.

### An arm that ends a background waits for everything in it

*Added 2026-12-26.* Closing a job returns before its processes are gone, and a process that is going
can have its files open ([kb](kb/windows/processes.md#what-is-told-to-end-is-not-gone-yet-and-a-browser-can-have-its-files-open-until-it-is----measured-2026-12-26)).
An arm that opens a profile again, or renames a folder, after it ended the background that used it
therefore closes the job through `Harness/EndedTree`: it holds every process the job lists, those of
the jobs inside it included, closes it, waits for all of them within a hang detector, and names what is
left. The coverage block's **`ended trees`** row says how many trees a run ended that way and how long
the slowest took to go, which no arm asserts on. `LowPriorityTests` ends both of its backgrounds that
way, and the stop's arm of `BackgroundProcessTests` does when it keeps its scratch folder; `SessionRun`
waits by renaming the folder until Windows lets it, and no other arm that closes the job on a background
opens one of its sessions again. **Held by:** `EndedTreeTests`, with a process that a debugger holds at
its end.

### The installed background runs through the real Task Scheduler

**D14 b, the maintainer's words of 2026-10-08, verbatim: *"d14 b"*.** Four arms of
`RealInstallerTests`, in `RealInstallerTests.Scheduler.cs`, each install the suite's
pack with its real `Setup.exe` into scratch roots and drive the one background the way
an installed BrowserAI is driven: a person's start runs the task and the background is
the Task Scheduler's process, serving the dashboard and keeping a session across a
killed relay; a relay started while the install's `Update.exe` runs answers at once; a
deleted task and a disabled one are each named once a relay's 45 s hold has run out
(*corrected 2026-12-28, previously 150 s*),
and a person's start registers the deleted one again and starts a background the same
relay then reaches; and a data root BrowserAI refuses is a crash every call is told at
once. **The two holds are waited out**: the hold is
the product's own `RelayConstants.HoldBound`, and nothing in the suite shortens it.
Each arm uninstalls what it installed, which takes back the task, the registrations,
the PATH entry and the toasts' activator, and stops a background through its pipe,
never through the task's End. **Nothing reaches the screen**: every person's start
carries `--write-address` and runs on a desktop of the suite's own, every session is
headless, and the background keeps one hidden window, which the first arm finds. The
relays and the person's starts get a client's environment, with no `BROWSERAI_ROOT` and
no `BROWSERAI_UPDATE_FEED`, so the data root reaches them as an argument.

*Added 2026-12-26 by addition:* **a fifth arm runs the same install between the real
clients**, `RealInstallerTests.ASessionGoesFromOneRealClientToTheNextWithItsPageStillLoaded`
in `RealInstallerTests.Clients.cs`. The task runs as at sign-in, and one session then goes
from a real Claude Code that finishes, to a real Codex that is closed, to a Claude Code
killed in the middle of a turn, to a Codex that is killed, and to a last relay of the
suite's own. Each client starts the server the install registered: Codex over the
scratch home the installer was given, and Claude Code from a copy of the entry in its
scratch home, handed over with `--mcp-config` and `--strict-mcp-config` beside a home of
its own, because the arm's folder is inside this repository, whose own project servers
it must not start. So the arm holds what the entry says and how the client ends what it
starts, and not that Claude Code finds the entry at user scope by itself. Each client
reads the value the client before it left in the page's own memory and leaves its own,
so a page that was loaded again or a browser that was closed and reopened is told from
the one that was left. The arm needs `claude.exe` and a Codex CLI beside the installer
and is skipped without either. A registration the install hook had no time for is the
background's to make, in the one pass it makes at its start; the arm waits for the
entries or for the end of that pass, and fails with what both recorded. Claude Code's
model is the arm itself, through `Harness/ScriptedModel`, which holds each turn until
the arm answers it: the client that is killed is killed while its turn is open, and no
length of time decides whether it was working. **What a client's end does to a session
on the published slice, without an install, is `BackgroundProcessTests`' own arm**,
`HoweverAClientEndsItsServerTheSessionsBrowserPageAndProfileAreAsTheyWere`, once for
each of three ends: the tree kill by parent links, the end of input, and the job's
termination. It also closes and reopens the session and reads out of the profile the
cookie and the `localStorage` entry of the client's last call, and a cookie the next
client set in the call before the close, which only a clean close has on disk.

### The two spellings are forced, and the run says which one it got

**Settled 2026-08-24, at the maintainer's decision, and it replaces a property
that held by luck.** [Continuous integration](#continuous-integration) below says
the gate runs two shells because they hand the test host two different
drive-letter spellings. That was true often enough to be believed and it was
never guaranteed: **all six runs of the 2026-08-24 gate received `C:`**, three of
them silently duplicating the other three, and nothing anywhere said so. The
spelling comes from whatever started the shell, so a harness-started Git Bash and
a human-started one are not the same instrument.

**Measured 2026-08-24 on this machine, which is why `cd` is not the lever.** A
Git Bash that *inherits* its working directory hands a child `c:\...`; the same
shell after **any** `cd` -- `/c/...`, `c:/...`, `C:/...`, `c:\...` -- hands it `C:\...`,
because MSYS resolves the real path and Windows always answers upper. So the two
invocations above force the spelling somewhere `cd` cannot reach it:

- **`dotnet test` is given an absolute, explicitly-spelled path to the
  solution.** That spelling lands in `MSBuildProjectDirectory`, in `TargetPath`
  and therefore in the test host's own `AppContext.BaseDirectory`, whatever the
  shell's working directory says -- measured through
  `dotnet msbuild -getProperty:TargetPath` from both shells, each handed the
  other's spelling, and confirmed end to end by reading the coverage row back out
  of a real run. **MSYS re-spells a command path and a `cd`, and does not touch a
  path passed as an argument**, which is what makes this work from Git Bash at
  all.
- **Each half declares what it forced**, in `BROWSERAI_DRIVE_CASE` -- `upper` from
  PowerShell, `lower` from Git Bash -- set in the detached shell's own
  environment, exactly as `BROWSERAI_RELEASE_RUN` is and for the same reason.

⚠️ **The declaration is the half that is not optional.** A forced spelling that
silently fails to take is the same trap in a new coat, so
`SuiteCoverageTests.TheRunReportsTheDriveLetterSpellingItActuallyReceived` fails
the run when the spelling it received is not the one this run declared, and
`SuiteEnvironment.SummaryAsync()` carries a **`drive letter`** row on every run --
declared or not -- naming the spelling, the base directory it was read off, and
whether the forcing took. Unset declares nothing and asserts nothing, which is
what an ordinary developer run has always done; the fault is planted in both
directions by the pure arm beside it, because a machine that declares nothing
cannot plant it live.

**The coverage block reaches `.work\suite-coverage.txt` and does not reach a
`dotnet test` log**, measured 2026-08-24: neither the real stdout handle nor the
real stderr handle survives the MTP integration, which talks to the test app over
a channel of its own. That is why both invocations above append that file to the
run's log as their last act -- a six-run gate otherwise keeps one copy of a block
it needs six of.

**This is not `DriveLetterCase` restated.** That type spells every guard path
both ways *inside* a run, including a spelling no Windows API ever returns, so
the class of defect is red from either shell whoever runs it. What is forced here
is the **gate's claim about itself**: that its two halves are two instruments.
Different guarantees, and the first cannot stand in for the second.

⚠️ **They differ in a second dimension nobody had measured, found 2026-09-15 by a
test that asserted the wrong thing.** A test host started by
`Start-Process pwsh -WindowStyle Hidden` inherits a **console** standard input;
one started by `nohup bash -c ... | tee` inherits a **pipe**. The arm that noticed
was red from PowerShell and green from Git Bash on the same tree, and it was
rewritten -- a suite cannot assert either value without asserting a property of
whoever started it (`InstallerHandoffTests.TheConsoleQuestionIsRepeatableAndHasNoSideEffect`
carries the reading). It matters because the product now asks that question at
teardown: a BrowserAI whose launcher is gone **and** whose stdin is a console has
no signal that can ever arrive. Neither gate half can produce that pair -- the
launcher is alive in both -- which is exactly why the arm cannot be a value
assertion.

### The run says whether it was filtered, and a release may not be

**A filtered run is a CORRECT run.** Every number it prints is true of what it
ran; the false thing is the sentence a human writes underneath it, and no test
can read that sentence. What a test can do is make the run **state the premise**,
so `SuiteEnvironment.SummaryAsync()` carries a **`filter`** row on every run, beside
`drive letter` and for the same reason: it is the run's claim about itself,
not a fact about the machine.

| State | What it means |
|---|---|
| `FULL RUN` | The platform handed the framework no filter, so the run discovered the whole assembly |
| `FILTERED` | The platform handed the framework a filter, quoted in full beside it. Six further lines say the run is **evidence about what it selected and about nothing else**, and name the `\|` trap below |
| `UNREAD` | Nothing read the filter, or the framework had not populated its contexts when it was read. **Never spelled `FULL RUN`** -- a null filter read too early is identical to a run that had none, and that false green is worse than no row at all |
| `DISAGREED` | The two contexts TUnit fills from one value carry different values. The instrument is broken, so the run may not be read as filtered *or* as unfiltered, and it fails in **both** modes exactly as `CapabilityState.Partial` does |

⚠️ **It is read from the platform's own `ITestExecutionFilter` and never from
`Environment.GetCommandLineArgs()`.** `TUnitTestFramework.ExecuteRequestAsync`
takes the filter off `ExecuteRequestContext.Request`, stringifies it and gives it
to the context provider, which fills `GlobalContext.TestFilter` and
`TestSessionContext.TestFilter` -- so `SuiteFilter` reads the filter the framework
**applied**, whatever route it arrived by, including an IDE's uid-list selection
that never touches a command line. `ICommandLineOptions` was the first choice and
is unreachable from a test: it lives on TUnit's `internal` service provider and is
never registered in the dictionary that provider's own `GetService` reads
([kb](kb/toolchain.md#a-filter-reaches-the-test-hosts-own-command-line-under-dotnet-test----measured-2026-08-24)).

**`BROWSERAI_RELEASE_RUN=1` fails the run when the state is `FILTERED`**, and
when it is `UNREAD` with it -- *this run cannot say whether it was filtered* is not
a premise a release may rest on. An ordinary run is never refused for being
filtered, because the iteration loop the rule exists to permit depends on it.

⚠️ ***Corrected 2026-08-24 (previously "**`BROWSERAI_RELEASE_RUN=1` makes
`FILTERED` a failing test**, and `UNREAD` with it").*** The sentence was
unqualified and the mechanism was not: the refusal shipped as an ordinary
`[Test]`, `SuiteCoverageTests.ARunThatWasFilteredIsNeverARelease`, so
`BROWSERAI_RELEASE_RUN=1` together with a filter that did not happen to select
that one method was a filtered run, a claimed release, and **green** -- the guard
failing in exactly the class of run it exists to guard. **A refusal a filter can
remove is not a refusal.** It is now raised from
`SuiteCoverage.ReportWhatThisRunExercised`, the `[After(TestSession)]` hook that
writes the coverage block, and the `[Test]` is kept as the in-run echo, not
as the mechanism.

**What TUnit guarantees about that, measured 2026-08-24 at TUnit `1.65.0` /
`Microsoft.Testing.Platform` `2.3.3`, not assumed:** a
`[Before(TestSession)]`/`[After(TestSession)]` hook is registered against the
session and not against a test node, so no `--treenode-filter` and no IDE
uid-list selection can deselect it; an exception thrown out of one is reported as
`Test adapter test session failure`, counted in the summary as a failure, and the
host **exits 10**. Re-establish it by running the test executable directly with
`BROWSERAI_RELEASE_RUN=1` and a filter naming any single method, and reading the
exit code -- which is exactly what the child control below does.

⚠️ **The guarantee has one limit and it is stated and not implied.** The
refusal needs a test session to exist. A run that never starts one -- a filter
naming no assembly at all, a host that fails before the framework registers its
hooks -- reports nothing and is refused by nothing. That run is not a release
either, and nothing in this repository makes it fail.

⚠️ **The positive control is a real child process, and it is not decoration.**
Every run of this suite is unfiltered, so the reading comes back empty on every
one of them -- and a reading that can only ever come back empty is
indistinguishable from one that cannot read.
`SuiteCoverageTests.AFilteredChildRunReadsAsFilteredAndIsRefusedAsARelease`
starts the test host again with `BROWSERAI_RELEASE_RUN=1` and a filter naming
**one method that is not the refusal** -- `AReleaseRunFailsWhereAnOrdinaryRunSkips`,
which passes -- and asserts the child read `FILTERED` carrying that exact filter
string, that it exited non-zero anyway, and that its console carries the refusal's
own sentence. Watched red three ways: with the reading blinded the parent printed
`FULL RUN` over a genuinely filtered run and **only this arm caught it**, 11 of
the other 12 staying green; with the refusal still an ordinary `[Test]` the child
reported `total: 1 · failed: 0 · succeeded: 1 · Passed!` and exited 0, against
`Expected to not be equal to 0`; and in that same child console the variable name
`BROWSERAI_RELEASE_RUN` appeared **six times** while the refusal's sentence
appeared **none**, which is why the console assertion names the sentence.

⚠️ ***The console assertion was a tautology until 2026-08-24*** -- it read
`console.Contains("BROWSERAI_RELEASE_RUN")` under a comment calling it the
decisive half, and the `FILTERED` row itself ends *"`BROWSERAI_RELEASE_RUN=1`
makes this state a failure."*, printed through the real standard output handle on
every filtered run whether anything refused or not. It now names a sentence
`SuiteFilter.Refusal` is the only producer of.

**The child writes its own coverage block beside its own report and not over the
repository's.** `SuiteCoverage.ReportPath` is repository-rooted for an ordinary
run and derived from `BROWSERAI_FILTER_PROBE` for the probe child; before
2026-08-24 the child wrote its one-test `FILTERED` block over `.work/suite-coverage.txt`
while the parent was still running. The parent rewrote it at its own session end,
so the copy a gate log appends was never wrong -- but anyone reading the file
during that window got the child's.

### A release run gates the cut it ships

**The maintainer's 103 e, his words of 2026-10-12 verbatim: *"103 your
recommendation"*, which was b for 2.0.0 and e afterwards.** *Added 2026-10-13.*
Since 2026-10-08 the changelog is compiled into the binary for the dashboard's What
is new page, so the stamp changes the program a person installs, and until the
running order changed the six release runs drove a binary built before it: a
pre-release version, an `[Unreleased]` section, and no tag for the page's links.
[The running order](RELEASING.md#the-order-the-last-six-steps-are-executed-in----and-it-is-not-the-numbering)
now stamps, seals and tags before the publishes and the pack, and
`ReleaseCutTests.AReleaseRunGatesTheStampedTaggedCommitAndTheProgramThatShips` is what
a run can read of that order. **In a release run it fails unless:**

- the tag exactly at HEAD is `v` and the newest dated section of `CHANGELOG.md`;
- `[Unreleased]` holds no entry, so nothing the release ships reads as not yet
  released;
- that section is dated the day `drift-check.json` was last taken, both being the
  day of the cut;
- the test host, the published slice and the release publish in
  `artifacts\publish-release` were each built as that version, so none was built
  before the tag;
- the slice and the release publish each carry this tree's `CHANGELOG.md` byte for
  byte, which is 103 b's search for the stamped heading, made over the whole file in
  every run;
- and the full package that ships carries the release publish, which
  `ReleaseLayout.MismatchBetweenAsync` compares by SHA-256.

**An ordinary run gates no cut**, so it holds the judgement over readings it builds,
each fault alone, and the byte search over the test host's own `BrowserAI.App`
assembly, which carries the changelog as a resource, with a copy one byte different
as the control that the search can come back empty. That a published binary carries
the changelog as one run of its bytes was measured on 2026-10-13
([kb](kb/toolchain.md#a-resource-the-build-compiles-in-is-one-run-of-its-bytes-in-the-published-binary----measured-2026-10-13)).

**It is a test and not a refusal from the session hook**, as the filter's is: a
filter that deselects it makes the run a filtered one, which a release run refuses
from the session hook already, so a release run that reaches its end green has run
this arm. The maintainer's words of 2026-10-13 verbatim: *"146 your
recommendation"*, which was this arm now and, later, a row of the coverage block
naming the tag, the version and the commit each release run gated, so that six green
logs say which cut they gated; that row is
in every block since 2026-12-25, below -- *previously "a TODO item"*.

**What it cannot see**: whether the tag is pushed, which comes after the go; whether
the six runs were six, since each run reads only itself; and whether the lookups
behind the drift check's stamp were taken, which is the honesty rule
`drift-check.json` carries.

### The run states the cut it gated

*Added 2026-12-25 by addition, the second half of the maintainer's 146.* Every run's
coverage block carries a **`release cut`** row under its `release run` row, in one of three
states, and each names the tag exactly at HEAD, the version the test host was built as, the
commit, and what the working tree holds beside it: `with nothing uncommitted`, or with how
many changes, new files that git does not ignore counted among them. *The last since
2026-12-26:* a commit names what a run tested only while nothing beside it was.

| State | What it means |
|---|---|
| `THE CUT` | The arm above finds nothing wrong: the tag, the stamp, the drift check, the test host, the slice, the release publish and the full package are one release, and nothing is uncommitted |
| `NOT A CUT` | At least one of them is not so, which every ordinary run is; the row says how many. It fails a release run and no other |
| `NOT ESTABLISHED` | The commit or a file of the cut could not be read, and the row says why. A release run fails on it |

**The row and the arm are one reading**, `Harness/ReleaseCut`, taken once in a run: the arm
fails with what `Problems` finds in it, and the row reads `THE CUT` exactly when that is
nothing. `SuiteCoverageTests.TheRunStatesTheCutItGated` holds the tie over the cut and over
every fault the arm is held to, and the block's own row against this run's reading. No
ordinary run is a cut, so the row a release prints is driven from a stand-in and never by a
tag in this repository. `SuiteCoverageTests.TheCutsReadingNamesWhatTheWorkingTreeHoldsBesideTheCommit`
holds the reading of the tree over a scratch repository. **What it does not see**: a change
that was built in and taken out again before the run, which is in the binaries and not in
the tree.


## Two executables, and what each half of the suite can see

*Added 2026-09-15.* BrowserAI ships two binaries and a library, and the suite
reaches them three different ways -- stated once, because "the product" is
no longer one thing.

⚠️ **One executable again since 2026-10-08 -- D7 a, the maintainer's words
verbatim: *"d7 a"*.** *Added by addition; the table below is the record of the two.*
`PublishedSlice.Executable` is `src\BrowserAI\bin\Release\...\publish\BrowserAI.exe`,
and `PublishedSlice.AppExecutable` is the same file under a second name. Every arm
that speaks MCP to it passes `PublishedSlice.Mcp`, the `--mcp` a client's
registration carries, and every arm that drives the configuration app's modes
passes that mode's own argument, because a start with no argument is a person's and
opens a browser tab. `AppBinaryTests` reads the one file's subsystem and manifest
and holds the mode decision; the release pack carries one binary and
`ReleaseLayout.PackedBinaries` compares one.

⚠️ **A relay and one resident background since 2026-10-08 -- S a and p a, the
maintainer's words verbatim: *"s a"* and *"p a"*.** *Added by addition.* A published
`--mcp` start is a relay, which serves no call by itself, so `RawStdioClient` starts a
background beside every published relay that names no pipe: in the relay's own job,
on a pipe of its own named from `BackgroundPipe.NamePrefix`, the run's pid and a GUID,
and handed to both with `--pipe`, the way D11 a says a developer starts one
(`tests/BrowserAI.Tests/Harness/PublishedBackground.cs`). The background is the
containment subject `SliceRun` reads, and its record is deleted with the client.
`RelayTests` drive the relay in process against hand-written backgrounds,
`BackgroundUpdatesTests` the update core with every seam replaced, and
`BackgroundProcessTests` the published background and its relays against a real
Chromium. No arm starts a background through the real task, and none raises a real
toast. Deleted with what they drove: `SessionHostCoordinatorTests`,
`SessionHostAccessTests`, `SessionHostBoundsTests`, `SessionHostProcessTests`,
`CoordinatorWakeTests`, `CoordinatorTests`, `ServerPipeTests`, `SignInStepTests` and
`UpdateInProgressTests` as whole files, and arms of `UpdateTests` and
`PageServiceTests`, which keep a `RETIRED` remark where each stood.

⚠️ **Retired 2026-10-10 with code nothing called after that build**, *added by
addition*, the maintainer's decision *"9 a"*. Four `UpdateTests` arms drove the
live-instance census, deleted that day: the reclaim half of one of them is carried over
as `UpdateTests.AMarkerThatCannotBeOpenedIsLeftAloneByTheReclaimAndNamedInItsReason`, and
the reclaim's other arms stay. Three `ErrorCatalogueTests` arms drove `BrowserProxy`'s
update refusals, which no product path called after 2026-10-08, so the catalogue's census
counted two rows nothing real could say; the rows went with the members, the catalogue's
own count reads 41, and what a model meets during an update is held by `RelayTests` over
`RelayErrors`.
Each keeps a `RETIRED` remark where it stood.

⚠️ **A published binary is given its data root as `--data-root` since 2026-10-08, step 5
of the one-binary build.** *Added by addition.* No running BrowserAI reads
`BROWSERAI_ROOT` any more, so an arm that wants a scratch data root for a relay passes
`BrowserAiPaths.DataRootArgument`, and the harness hands it on to the background it
starts beside that relay. Only the real-installer arms still set `BROWSERAI_ROOT`, in
the installer's environment, where the install hook reads it once and writes
`--data-root` into the task and the registrations
(`HouseRuleTests.NoRunningBrowserAiReadsABrowserAiVariable`).

| What | How the suite reaches it | What it cannot see |
|---|---|---|
| `BrowserAI.Server.exe` | The **published slice**: a real NativeAOT publish driven over stdio. `PublishedSlice.Executable` moved to this name on 2026-09-15 | Nothing new. This is the half that was always covered. *Added 2026-10-03 by addition, with option c (Q366 b):* **an installed server's road to its session host.** The published host and front are driven over the `--host` and `--relay` seams, and the front's search through the coordinator and the logon task in process with a scheduler that starts nothing; no arm runs an installed server that reaches its host through the real task, because that would start a coordinator through the scheduler from inside the suite |
| `BrowserAI.exe`, the configuration app | Three ways, and none of them is "open the window and look". `ConfigurationAppTests` asserts each client's sentences and offers, and the `--report` file, as pure functions of an `AppState`; `AppBinaryTests` reads the PE subsystem out of both binaries, the app's embedded manifest and its main thread's apartment -- *corrected 2026-10-03 (previously "`ConfigurationAppTests` asserts every sentence, link and button as a pure function of an `AppState`; `TaskDialogLayoutTests` holds the interop structures against Microsoft's metadata and reads the PE subsystem out of both binaries"), when the window was deleted*; `RealInstallerTests` installs a real pack, starts it with `--write-address`, and asserts that its page answers at the address it was handed, that it shows no top-level window of its own and no console window, and that it exits 0 a minute after its last tab -- *corrected 2026-10-03 (previously "asserts the window's **shape** -- one visible top-level window, class `#32770`, no console window, exit 0 on `WM_CLOSE`"), when a start began opening a browser tab and no window*. **And the browser tab, added 2026-10-03, three ways more, none of which opens anything on the screen**: `PageListenerTests` from raw sockets against the listener and its gate; `PageServiceTests` over raw HTTP and raw event streams, with the update machinery, the servers and the desktop replaced and the minute moved on a clock the arm drives; `PageRegistrationTests` the same way, with the product's registrar over an in-process RegisterAI; and `PageBrowserTests` in a headless Chromium and Firefox driven through a BrowserAI session. The suite's own banned-symbol list refuses the shell calls that would open a tab or Explorer. *Corrected 2026-12-25 (previously also a folder picker, the one the arms replaced and the one the list refused), [235](DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25)* | **That Windows draws it correctly.** Nothing here can see a layout, a truncation or an icon. The maintainer looking at it once is the only thing that can, and that is stated and not implied |
| `BrowserAI.Core` | Directly, through `InternalsVisibleTo`. Its types are `internal` and the suite asserts on them exactly as it did when they were in the server | Nothing new |

⚠️ **The `--report` path exists because of the second row.** A window application
whose only entry point opens a window is one nothing can assert anything about,
so the app has a headless mode that writes the same state the dialog renders. A
report that disagreed with the screen is a red, not a support artifact
nobody can trust -- which is what makes it worth having two consumers of one type
and not two renderings of one idea.

⚠️ **The console check in the installer arm is BY PID and is weaker than it
looks.** With the default terminal set to Windows Terminal, a console allocated
to a process shows up as a window owned by *Windows Terminal's* process -- which
is exactly what reported a clean screen while two windows were on it. What
carries that guarantee is the subsystem read out of the binary, the cause,
not the symptom.

⚠️ **A test host stopped mid-installer-arm leaves
`HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\BrowserAI.app.test`
behind, and the next run then SKIPS all three installer arms instead of failing.**
*Observed 2026-09-17.* The arm installs under the suite's own pack id and removes
the key on the way out; stop the host between those two and the key outlives the
run, pointing at a scratch root the same teardown has already deleted. The
capability that gates those arms treats a key it did not write in this run as a
run that did not clean up -- which is the right refusal, and it means a gate can
come back **green with three arms unrun**: read the `skipped` count, never the
`failed` count alone. Clearing it is the `reg delete` the refusal message itself
names (`ReleaseLayout.ClearTheLeftoverKey`), and **two things are checked before
running it** -- that `InstallLocation` is under `%LocalAppData%\BrowserAI-test-scratch`
**and** that the directory is gone. A key pointing at a directory that still
exists is a live install, not residue, and deleting it would strand one.
The values one held are in
[`internals/evidence/2026-09-17-reverify/`](evidence/2026-09-17-reverify/README.md).

⚠️ **Every scratch `CLAUDE_CONFIG_DIR` this suite hands the real client is seeded
as already ONBOARDED, before the client is started.** *Added 2026-09-22.* A fresh
scratch configuration directory is empty -- that emptiness is the whole point of
it, and it is also, to `claude.exe`, a machine nobody has ever signed in on,
which is the shape in which a client may run its first-run onboarding and open a
browser window. This suite runs on the maintainer's own desktop.
`Harness/OnboardedClientConfig.SeedAsync` writes `hasCompletedOnboarding: true` into
`$CLAUDE_CONFIG_DIR\.claude.json` -- the client's own `plugin eval` sandbox
recipe, quoted from the bundle, not invented here -- and all three sites go
through it: the registration arms' `PointTheClientAt` and the two installer arms,
whose real `Setup.exe` runs a hook that registers with the client.
`HouseRuleTests.EveryScratchClientConfigurationIsSeededAsOnboardedBeforeTheClientRuns`
refuses a site that skips the seam and
`RegistrationTests.TheScratchConfigurationIsSeededWithWhatTheClientReadsAsOnboarded`
holds that the file carries the marker.

⚠️ **The guard is ASSERTED and has never been measured against the flow, and that
is why its [hazard row](HAZARDS.md#hazard-index) is `open`, not `closed`.**
Measuring it means running the sign-in flow to watch it suppressed, which is the
event being guarded against, so nothing here shows that an unseeded directory
would have opened a window -- only that the marker is there. It is the same weaker
claim, in the same words, that
[the handle rule](#what-the-build-itself-must-fail-on) makes. **And there is no
non-interactive signal to set instead**: `claude mcp add` carries no such flag,
the only onboarding-named variable in the bundle is a force-**on**, and the
published documentation does not document the marker at all -- so the key is
`[FLOATS]` against somebody else's self-updating binary.

⚠️ **A Claude Code and a Codex the suite starts open with `server/discover` at `2026-07-28`,
as a person's do, and the suite runs each at the older revision as well -- *corrected
2026-12-25 @ Claude Code 2.1.358 and codex-cli 0.180.0-alpha.5.1 (previously "A Claude Code
the suite starts opens with `initialize`, and a person's opens with `server/discover` at
`2026-07-28`", which the paragraph after this one is the record of)*.** BrowserAI serves both
since that day. `ProtocolSplitTests.BothOpeningsAreServedAndEachListsEveryToolAndHasACallAnswered`
sends the published binary each opening, a list and a call; the two `ClientReconnectTests`
arms that drive a client through the rig's `shim.js` run it left to itself and told to use
the older revision, `MCP_PROTOCOL_NEGOTIATION=legacy` for Claude Code and
`CODEX_MCP_PROTOCOL_VERSION` in the server's own `env` for Codex, and each run asserts how
the client opened before anything else. **So a client that changes what it does by itself
turns those arms red**, and
[the kb](kb/mcp/protocol.md#both-revisions-served----measured-2026-12-25) says how to measure what
it does now. `Harness/ClientRun` takes both variables out of the environment it inherits.

⚠️ **The record of 2026-10-08: a Claude Code the suite starts opens with `initialize`, and a
person's opens with `server/discover` at `2026-07-28`.** From 2026-09-30 the
maintainer's own sessions opened the new way and the installed 1.1.0 failed 145 of
153 of them, while every run under a scratch `CLAUDE_CONFIG_DIR` still opened with
`initialize`, so no arm saw it
([kb](kb/mcp/protocol.md#the-new-opening-request-and-the-one-revision-browserai-offers----measured-2026-10-08)).
**So the new opening is sent by hand.**
`ProtocolSplitTests.TheNewOpeningRequestIsRefusedWithTheOneRevisionBrowserAiOffersAndTheOldOneListsTheTools`
drives the published binary over raw stdio with Claude Code's two frames and holds
the refusal, the fallback and the tool list; the class now describes a revision
offered upward and a revision pinned downward, and no longer a split between the
newest and a pin. What it cannot see is the client: which opening a real session
takes is read in the client's own logs, with
[the rig](probes/2026-10-08-protocol-pin/README.md).

⚠️ **No test reaches a person's own settings of any app RegisterAI knows, one it learns later
included -- *added 2026-12-26*.** RegisterAI 1.0.0 writes apps' settings itself, and
DeepSeek Harness, the app it adds, was known to no list of the suite. So the suite keeps no list:
`Harness/HarnessVariables` reads the `describe` of the payload's own RegisterAI once a run, takes
the variable that moves each app's settings from the place `describe` gives for them, and checks
that each one does move them. An app with no such variable, or one whose variable does not move
its settings, stops the run and names the app. Every RegisterAI, Claude Code, Codex and DeepSeek
Harness a test starts is handed a scratch folder for each of them, and scratch folders for
`USERPROFILE`, `HOME`, `APPDATA`, `LOCALAPPDATA`, `TEMP` and `TMP` as well, because the apps look in
the profile where RegisterAI does not (`Harness/ScratchHomes`). The test host names an empty folder
for every app in its own environment, so a start that forgot reaches those and not the person's, and
the end of a run fails on anything left there. `HarnessHomesTests` holds each of these, and each was
watched red.

⚠️ **Every background the suite starts is handed scratch client homes, and a test install
handed none starts no RegisterAI -- *added 2026-12-21*.** Since the maintainer's 229 every
start of the background makes the apps' entries follow BrowserAI's settings, and a read of the
setup page runs RegisterAI's `status`. `Harness/PublishedBackground` hands each background it
starts one `--harness-home <VARIABLE>=<folder>` for each app, folders under the run's scratch root
made once per run (*corrected 2026-12-26, previously "`--claude-config-dir` and `--codex-home`, two
folders"*), the first seeded through `OnboardedClientConfig.SeedAsync` as every scratch
configuration the suite hands Claude Code is. The published slice is not installed, so its
start's pass sets nothing up, and a read of its setup page reads both apps' user scope there. It
reads no project's file, wherever it runs. *Corrected 2026-12-25 (previously a walk up from the
background's working directory that passed over the user profile and every folder whose `.claude`
or `.codex` is a home RegisterAI's runs read), when the setup in one project went, [235](DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25): before
the walk was made to pass those folders over, on 2026-12-21, two rigs of that day had run Codex
with the person's own home that way
([measured](kb/mcp/protocol.md#the-approval-registerai-040-writes-and-what-it-takes-away----measured-2026-12-21)).*
`HarnessHomesTests` holds the product's half: a test install handed no folder starts no RegisterAI
for a start or a page read, one that was handed them hands RegisterAI exactly those, and the
shipping install ignores them. *Corrected 2026-12-26 (previously `ClientHomesTests`, over two homes
that BrowserAI knew by name).* **What no test reads is a person's own files**, so whether a
run left them as they were is read by hand: the entries for BrowserAI in `.claude.json`,
`.claude/settings.json` and `.codex/config.toml`, before the run and after it. ⚠️ *Added
2026-12-25 by addition:* for a gate the clearance reads all three on both sides of every run,
`settings.json` since that day, and a difference stops it. *And every start of RegisterAI by the
suite or by a build script names every folder*, since RegisterAI 1.0.0 writes `settings.json`
itself: `HarnessHomesTests.EveryRegisterAiTheSuiteAndTheBuildStartIsHandedEveryFolder` holds
the ones made in code, and every arm that runs an installer names them in the installer's
environment, in `BROWSERAI_HARNESS_HOMES`.

⚠️ **The suite's stand-in for RegisterAI is held to the schema the real one publishes -- *added
2026-12-26*.** `Harness/FakeRegisterAi` answers most arms, and until that day nothing but a reader
compared what it writes with what RegisterAI writes. RegisterAI's `describe` carries a JSON Schema of
its own documents, and `FakeRegisterAiTests` checks each kind of answer the stand-in gives against it,
with doctored answers as the control. **What it cannot see**: whether RegisterAI gives such an answer
in the case an arm uses it for, which
`RegistrationTests.ThePayloadsRegisterAiRegistersBrowserAiWithEveryRealAppItFinds` holds for the
answers it meets with the real apps.


## The background's stop, its record and a background that is a process of its own

*Added 2026-10-10 with the maintainer's 9 a.* Most of the background's
arms run its server in this process (`BackgroundServerRig`), and three paths cannot:
a relay reading the exit code of the background it held, a person's start ending a
background that took the connection and never answered, and the stop's outcomes when
something serves the pipe and does not end or does not answer.

| What | How the suite reaches it |
|---|---|
| A connection accepted while the background stops | `BackgroundServerTests.AConnectionAcceptedWhileTheBackgroundStopsIsWaitedFor` holds the listener with the product's seam `BackgroundServer.Accepted`, starts the stop on a thread of its own and lets the listener go once the stop is waiting for it |
| The bound on a connection's first message, and its refusal (*added 2026-10-11, 34 d*) | `BackgroundServerTests.AFirstMessageIsWaitedForAsLongAsABackgroundMayBeSilent` and `.AConnectionWhoseFirstMessageHasNotComeWhenTheBoundRunsOutIsRefusedAndClosed` run the bound on the rig's `ManualClock` through the product's seam `BackgroundServer.Clock`: each reads the moment the background armed for a connection and moves the clock to it, so no arm waits out 150 s. *Corrected 2026-12-28:* the bound is `RelayConstants.HangBound` since a relay holds a call for 45 s |
| A call that takes longer than 45 s, and the hour its result is kept (*added 2026-12-28, [250](DECISIONS.md#a-call-that-takes-longer-than-45-seconds-decided-2026-12-28)*) | `SlowCallTests` for the background and `RelayTests` for the relay, on a `ManualClock` each moves to the moment it waits for, so no arm waits out the 45 s or the hour |
| A call that waits for a browser download or for a reinstall (*added 2026-12-28, [267](DECISIONS.md#when-a-call-takes-long-and-when-a-call-is-held-back-decided-2026-12-28)*) | `DownloadWaitTests` with an installer double the arm lets finish or fail, and `ReinstallBrowserTests` with the browsers' claim or the provisioning mutex held by the arm; both on a `ManualClock`, so no arm waits out a look |
| One relay whose connection fails | `BackgroundServerTests.ARelayWhoseLinkFailsKeepsNoOtherFromBeingToldToEnd` puts a double of `IRelayLink` that throws what a disposed link throws ahead of a real relay |
| A background that is a process of its own | the probe's `background-standin` mode takes the background's pipe and writes its record through the product's code, answers nothing, and exits with the code it was given when its standard input closes; `BackgroundFinderTests.TheExitCodeOfTheBackgroundARelayHeldIsWrittenIntoItsRecord` reads its exit code through the finder |
| A hung background ended by a person's start | `PersonStartTests.AHungBackgroundTheRecordNamesIsEndedItsRecordClearedAndANewOneStarted` copies the probe under a scratch install's `current\` with everything its manifest names (`ProbeImage`), so the image the start verifies lies under the install root |
| The uninstall hook's stop | `BackgroundStopTests`: still running when the bound ran out, nothing serving the pipe, and a pipe held by the arm that never answers or answers a refusal |
| A relay's first call with no list and no background | `RelayTests.AFirstCallWithNoToolListAndNoBackgroundIsRefusedAtOnceAndTheNextIsHeld` |
| Why each session closed when the background ended (*added later on 2026-10-10, the texts review's #24*) | `CloseReasonTests` declares each shutdown's cause on a session host's own manager and reads the record and the resume back; `BackgroundServerTests.ARelayTheUpdateEndsLeavesWhatItDroveRecordingTheUpdate` ends a relay through the roster; `BackgroundProcessTests.ABackgroundStoppedThroughItsPipeRecordsTheStopForEverySessionItHeld` stops a published background with the uninstall hook's own stop and reads both sessions' records. ⚠️ *Waited for with the suite's hang detector since 2026-10-14, the maintainer's 171 (previously the hook's own 45 s, which the product does not promise a background ends within)* |
| The installer's log (*added later on 2026-10-10*) | `RealInstallerTests.InstallingTwiceOverOneRootLeavesTheDataRootByteIdentical` reads `%LOCALAPPDATA%\velopack\velopack_<test pack id>.log` after its installs for the sign-in task's line, which names this install root's task |

## The update toasts and the update pages: what the suite can and cannot see

*Added 2026-10-08 with the update toasts (T).* **No test shows a toast**: a toast is
drawn by the shell over whatever the person at the machine is doing (Q278), and the
rule for the one-binary build is that nothing a run starts shows a window, a toast or
takes focus. What the suite holds instead, and where it stops:

| What | How the suite reaches it | What it cannot see |
|---|---|---|
| The four toasts' content | `UpdateToastContentTests` parses each toast's XML, holds every field the ready toast binds against the values its data supplies, and reads every click's arguments back; since 2026-10-10 it also holds the holders line to `UpdateToastContent.HoldersLineCharacters` at every count up to 99 of each kind (2.3 a), and, by #47 and #60 of the texts review the same day, every toast's text to its banner: a title in two lines and the rest in four, measured through `Harness/BannerText` in Segoe UI at 14 px against the lines the night's crops showed first. ⚠️ *Added 2026-10-10 by addition, from the afternoon's on-screen check:* `NoCommandVersionOrQuotedNameIsSplitAcrossTwoLines` looks for a line end inside every command, version and quoted name of every toast at every count, with two pre-release versions; `BannerText` breaks where the banner does, at a space and after a slash or a hyphen that a letter follows, held line for line to five texts of that day's crops; and it measures one text at a time in the process, because a width read beside another thread's measuring came back wrong 3 times of 3,000 | How Windows draws them, which the screen measurements of 2026-10-08 saw by day and that night, 300 shows. A character count stands in for the banner's width, measured once on one machine. The text measurement is GDI's, the banner's is not, and the banner breaks a path in more places than the measurement's spaces, so it can count a line more than the screen shows, as it does for the failed toast of that night |
| Raising, the countdown and its stops | `UpdateToastsTests`, through a surface that records what Windows would have been asked and a clock the arm moves. ⚠️ *Added 2026-10-11 by addition, 49 b:* one arm has the background's own update core raise them, over `BackgroundUpdateRig`'s seams, through the indirection `Program.Background` hands the toasts, and holds that an update that installs at once raises none and one that waits raises the ready toast. A second arm, added with 52 b, has a second `UpdateToasts`, standing for the after-update start, raise the installed toast from the memory the first one wrote, with the reconnect line for what the ended relays needed | Nothing new: the surface is the seam |
| The hand-written interop | `ToastInteropTests` holds every Windows Runtime interface's id and slot order against the metadata Windows ships in `System32\WinMetadata`, and the activator's two through CsWin32; it composes a real toast object through every interface the product shows one with and reads each setting back, and writes and reads a real `NotificationData` map | `Show`, `Update` and the history, the three calls that reach the screen |
| The activator | `ToastActivationTests` pins the class derived from the application id, writes and removes the registration under a scratch key in `HKCU\Software\BrowserAI.Tests`, and hands a click to the activator's class object in process | COM starting the program for a real click, measured on 2026-09-24 and not since |
| A broken install, told to the person (10 b, *added 2026-10-10*) | `BrokenInstallTests`: the notice's one toast per run through a recording surface, a session whose child lists different tools through the product's own session host, every page's notice, an open tab told at once, and the click | How Windows draws the toast, as for the update toasts |
| The update and changelog pages | `UpdatePageTests` and `ChangelogPageTests`, rendered from snapshots and served through the page's own listener, and `ToastPageStartTests`, the start and the pipe verb each page is opened by | A person's browser |
| The dashboard's home, the pages behind its cards and the live views (40 to 46, *added 2026-10-11*) | `DashboardTests`, through the page's own listener and event streams over a raw socket, with the background's sessions, the setup, the update core and the session folders' measurement replaced by stand-ins and a clock the arm moves; `BackgroundPageFoldersTests`, over a real session index and real folders in a scratch data root, a junction among them; `BackgroundUpdatesTests.TheWatchSaysWhereUpdatesComeFromAndWhenTheLastCheckBegan`; and `PageBrowserTests.InARealBrowserTheMapDrawsItsLinesAndANewStateKeepsTheFocusAndTheChoice`, in a headless Chromium and Firefox, for the map's lines and the focus a new state keeps. ⚠️ *Added 2026-10-12 by addition, the maintainer's 60 and the session page dropped:* `ConversationsMapTests`, over raw HTTP and the composer itself, for the map's markup, the session an address chooses, the inspector's lines and a storage row of a folder not open; and `PageBrowserTests.InARealBrowserEachLineNamesItsStateAndAConversationsHalfCarriesEveryStateOfItsSessions`, in both engines, for the lines' words, the strands, the legend, the inspector's pointer, the arrow keys and the chosen card a new state keeps. ⚠️ *Added 2026-10-13 by addition, at the maintainer's request of that day that the map is drawn at every count:* `DashboardTests.TheMapIsDrawnWhateverTheNumberOfConversationsAndSessions`, over raw HTTP at 3 to 40 rows, and `PageBrowserTests.InARealBrowserAMapOfManyRowsGrowsInHeightOnlyAndKeepsBrowserAIAndTheInspectorInView`, in both engines at forty rows, for the map's width and height, its rows, BrowserAI's column and its card in view, the inspector in view, and the arrow keys out of BrowserAI's column. ⚠️ *Added 2026-12-28 by addition, 260.7:* a tab's stream is a WebSocket since that day, which `RawEventStream` opens by hand; `PageBrowserTests.InARealBrowserEightCopiesOfOneTabStayConnectedAndAButtonWorksInEach` and `PageBrowserTests.InARealBrowserATabSaysThatBrowserAIIsGoneAndIsConnectedAgainOnceItIsBack`, in both engines | How the page looks, which the build's screenshots in [`internals/design/dashboard-2026-10-11`](design/dashboard-2026-10-11/README.md) show and no arm reads |

⚠️ **The suite's `BannedSymbols.txt` refuses what would reach the screen or the real
registration**: the product surface's constructor and both factories that make one,
the user's own classes key, and the activator's registration with COM. The surface's
static `Compose` stays usable, because building a toast object shows nothing.

## The names of the clients' conversations: what the suite can and cannot see

*Added 2026-10-10 with the maintainer's answer of that day, verbatim: "1.1-2.3 I accept
all your recommendations".* The background names each relay's conversation from the
client's own records, which are Claude Code's and Codex's internals. **No arm reads the
maintainer's real `~\.claude` or `~\.codex`**: every configuration folder and home an arm
names is a scratch directory, and every file in one is written by the arm in the shapes
the measurement of 2026-10-08 read
([kb](kb/mcp/protocol.md#which-conversation-of-a-client-started-a-server----measured-2026-10-08)).

| What | How the suite reaches it | What it cannot see |
|---|---|---|
| The VS Code extension's title rule | `ClaudeCodeTitleTests`, over records written as text: which title wins from which end, where Claude Code's file for a rename comes in between, the prompts, and the field read as the extension reads it; and `ConversationReaderTests.ARenameShowsThroughATurnLongerThanTheRecordsEnds`, over that file beside a record | The extension changing its rule, which [re-verification](kb/re-verification.md) row 208 says how to read |
| The order of the sources, the reads that never hold a file, a torn file, a record under another project folder, a Codex index | `ConversationReaderTests`, over scratch files, with the product's reads wrapped where a torn read has to be handed over; a client's handles are stood in by a handle that writes and deletes | A real client writing while BrowserAI reads, measured on 2026-10-08 and not since |
| What the relay reads of its client | `ClientRecognitionTests` over a written environment and parent reading, and `ProcessLivenessTests.ARelayReadsItsParentAndItsParentsParentEachWithItsCreationTime` over a real chain of three processes, the test host where a VS Code window's extension host stands | A real VS Code, which no arm starts |
| The greeting, the roster, a Codex call's thread and the log | `RelayTests`, `BackgroundServerTests` and `InheritedEnvironmentTests`, which also hold that no log record and no greeting carries a title, a prompt, a session id or a messaging token | Nothing new |
| When the names are read | `BackgroundUpdatesTests` and `UpdateToastsTests` count the reads that name the conversations: a draw reads them once, and the update core's passes and the toast's countdown never | Nothing new |
| The pages and the toast | `UpdatePageTests`, `PageServiceTests` and `UpdateToastContentTests` | How Windows and a browser draw them |
| *Added later on 2026-10-10.* A Codex thread's first message, 1.4 a's middle step | `ConversationReaderTests`, over a scratch `state_5.sqlite` and rollouts laid out as codex-cli 0.162.0 lays them, the first message past the first 64 KB and behind a `user`-role message Codex wrote itself; `CodexStateTests`, over databases the arm writes through the product's own SQLite layer at 3.53.4 in the three states the open turns on, a database closed cleanly, one a writer holds with every row in its log, and a log copied with no `-shm`, each asserted by the folder's files before and after the read; and `BackgroundServerTests`, which holds that no log record names the message | A real Codex writing its database or its rollout while BrowserAI reads them, another Codex version's layout, and the desktop app's rollouts at 0.159 alpha, which nothing read; and the vendored SQLite the binary links, 3.54.0 since the same night, since the test host loads the package's 3.53.4 |

## A person's start and the sign-in task step: how their lines are held

*Added 2026-10-10 with the texts review's fixes.* The lines that
review corrected, a person's start's 6102, 6104, 6106 to 6109, 6112 and 6113 and the
sentence the hooks' sign-in task step reports when it fails, are held word for word up to
any reason Windows supplies, in `PersonStartTests` and `SignInTaskTests`. They are read
through the formatter the product's own log uses, which is what printed a `TimeSpan` as
`00:00:30` and a missing code as `(null)`. *6114 to 6117, added 2026-12-26, are held the
same way.* Three cases cannot be provoked the way a person's start or a hook meets them:

| What | How the suite reaches it |
|---|---|
| What Windows says about a hung background it would not open or end (6109) | `PersonStartSettings.EndProcess`, a seam beside the scheduler's: the arm hands in Windows' sentence, because this process's own pid always opens and nothing here may end it. Its default, `PersonStart.EndByItsVerifiedIdentity`, is the one that ends anything |
| A Task Scheduler failure whose reason ends in a full stop | `ScheduledTasks.Failed`, `internal` for the purpose: the real scheduler's failures are not the suite's to choose |
| A copy beside the install that cannot be written or deleted | a directory where `background-task.xml` goes, so both fail with no access rule changed anywhere |

## Provisioning caps: what a duration test may assert here

**Two of the suite's arms drive a cap that is measured in wall-clock time, and
both are written as a RATIO, not as a duration** --
[the house rule](#every-duration-is-a-hang-detector-or-it-is-a-defect) is why.

- `ProvisioningTests.TheStallCapStopsADownloadThatNeverProgresses` drives a
  double that writes **nothing at all**, so the cap fires on a state, not
  on a race: no amount of scheduling delay can make an installer that never
  touches the disk look like one that is working.
- `.ASlowInstallThatKeepsWritingIsNotStoppedHoweverLongItTakes` is the other half,
  and it is the arm that is red against a total-time ceiling. ⚠️ **Rewritten
  2026-08-20 onto two seams** *(previously "Sixty writes 25 ms apart against a
  one-second cap: the **total** is about 1.5× the cap and the largest **gap** is
  about a fortieth of it, so everything can stretch by a factor of thirty before
  the two meet")*. The ratio reasoning was sound and insufficient -- a ratio
  between two **real** clocks is still a race, and this arm went red once in nine
  consecutive full-suite runs with the product behaving perfectly. It now survives
  **1,000 polls each one tick short of the whole budget**, nearly seven simulated
  days against a ten-minute cap, in milliseconds of wall clock.
- `.TheStallCapFiresOnTheFirstPollAfterTheBudgetPassesWithNoBytes` is the other
  side of the same statement and pins the **exact poll** the detector fires on,
  which no wall-clock test of this could ever have asserted.

⚠️ **Both of the detector's inputs are seams, and one alone would not have been
enough.** `ProvisioningTimers.Clock` is a `TimeProvider` -- and the **poll wait**
goes through it too, because a loop whose arithmetic reads an injected clock and
whose sleep reads the wall clock cannot be driven at all. The second seam is
`BrowserProvisioner.WeighBrowsersRoot`, because the detector judges an install on
bytes under the browsers root as well as on time, so a frozen clock beside a real
directory is still half a race. The two together let a test drive the loop in
**lockstep**: the product asks what the root weighs, and answering is where the
test moves the clock. **There is no real duration anywhere in either arm**, so
there is no load under which they behave differently -- which is what closed
[the hazard row](HAZARDS.md#hazard-index) that this flake opened on the same day.

⚠️ **What that replaced, kept because the reasoning still applies to every other
double in this suite.** The old arm's installer ran on a `LongRunning` thread,
not on the pool, and that was a correctness requirement: the product's
watcher polls from a thread of its own and never starves, so a double that ticked
from the pool would starve at unbounded parallelism while the watcher did not, and
the cap would fire on the scheduler, not on the behaviour under test.
**Observed exactly that way on 2026-08-19: green alone, red in a full run.** The
real installer is a separate OS process and is never pool-bound either, so a
double must be as schedulable as the thing it replaces and not be given an
advantage.

## The first-run download runs at most once an hour

**Settled 2026-08-17, on the maintainer's instruction:** *"Add a cache of sorts
so that it only downloads once per hour. I don't want to hammer the servers.
Especially if we are going to run this more with more tests now."*

`FirstRunProvisioningTests` provisions Chromium into an **empty** browsers root
through the published binary, which is **331.1 MB** off Playwright's CDN every
run (*re-measured 2026-12-21 at chromium 1259; previously 217.6 MB, re-measured 2026-11-17 at chromium 1254, 208.8 MB before that, and 203.8 MB before the 2026-09-16 reading*) ([kb](kb/playwright/provisioning-and-timings.md#first-run-provisioning)).
That was one run a day. It is about to be dozens.

**What is cached is the provisioned tree, and the hour runs from the download.**
`.work/first-run-cache/` holds a single entry -- the browsers root a cold run
produced, and a stamp naming when the bytes were fetched, which revision they
are, and how many files and bytes the tree holds. Inside the hour the test seeds
from it; outside it, the test downloads for real and replaces the entry. **A
cached run never touches the stamp**, so the ceiling is also a floor: the
genuinely cold path runs at least once per hour of runs, and is not
deferred forever by use.

**A cached run is not a different test wearing the same name -- it is the same
test taking the product's own cross-process path.** BrowserAI serialises installs
on a `Global\` mutex keyed on the browsers root, and a process that does not get
it *does not download*: it watches for the marker the holder will write. So a
cached run takes that mutex first, and everything else is unchanged -- `init`
answers at once and reports `provisioning`, every browser tool is refused with the
size and a route out, `browserai_list` keeps answering, and the same child
navigates against a real Chromium once the marker lands, with no restart. The
seed writes every byte before it writes a single `INSTALLATION_COMPLETE`, which
is upstream's own ordering and the reason a watching process cannot see a
half-copied tree. It also exercises `WaitForAnotherProcess` end to end, which
nothing else does outside a double.

**What a cached run cannot prove**, stated here because a test that quietly stops
exercising its subject is the failure class this repository exists to eliminate:
that Playwright's CDN is up, that `cftUrl` still resolves, that the revision the
payload pins is still served, and that `install-browser --no-shell` still does
what its name says. The layout assertions still run, against bytes a real
download produced **within the hour**, not within the second.

**Four mechanisms stop that becoming silent, and the first is the one that
matters:**

- **A release run never uses the cache.** `BROWSERAI_RELEASE_RUN=1` forces the
  CDN, so no release is cut on evidence that came out of `.work\`.
- **Every run says which path it took**, in the same coverage block that makes a
  degraded run distinguishable from a real one -- a `first-run bytes` row reading
  `CDN`, `CACHED` or `NOT RUN`, with the age of the tree it used.
- **The ceiling is a ceiling**, and a stamp dated in the future is refused,
  not trusted forever.
- **`BROWSERAI_FIRST_RUN_CACHE=off`** forces a cold run without editing anything.

**A partial cache is refused, not used**, and the completeness signal is
the same one BrowserAI itself trusts plus a census the marker cannot give:
`chromium-<rev>/INSTALLATION_COMPLETE`, an `ffmpeg-*` marker, `chrome.exe` where
the payload says, **no** `chromium_headless_shell-*` -- a cache carrying one would
make the negative assertion pass for the wrong reason -- and a file-and-byte count
matching the stamp. `FirstRunCacheTests` drives every one of those refusals
against a three-file planted tree, in milliseconds, and never touches the real
cache.

**Publishing is committed by a rename, never by a write.** The tree is copied
into `.staging-<guid>\`, which readers do not enumerate, and then moved to
`entry-<stamp>-<guid>\` in one `MoveFileEx`. The destination name carries a GUID,
so two publishers cannot collide and neither needs a lock -- the same answer, for
the same reason, that the session index gives to eight concurrent writers instead
of reaching for `FileMode.Append`.

**The cost, measured 2026-08-17 over eight full-suite runs on the reference
machine** ([kb](kb/playwright/provisioning-and-timings.md#what-the-first-run-download-costs-the-suite)):
a cached run's suite wall time is **31.2-34.7 s** against **35.8-36.8 s** cold,
and the test itself drops from **13.8-17.1 s** to **3.2-3.9 s**. The download is
therefore worth **10-12%** of the suite's wall clock -- far less than the test's
own duration suggests, because the suite runs every test at once and the download
overlaps other tests. *(Corrected 2026-08-17 (previously "the suite runs
four-wide"): the four-way cap was removed the next day, and the percentage above
was measured under it -- the ratio is not re-measured here and the wall times it
quotes are the capped ones.)* **The saving is bandwidth, not seconds**, which is what was asked
for; and the same measurement establishes that a cached run reaches the network
for **133,761 B** where a cold one moves **425 MB** across the adapter counters.

## The run says which question it answered about focus

**Added 2026-08-24.** `JobLauncher` sets `STARTF_USESHOWWINDOW` with
`SW_SHOWNOACTIVATE` so that a headed browser's first window appears without
taking the foreground, and that is measured
([kb](kb/windows/processes.md#sw_shownoactivate-keeps-a-headed-chromium-off-the-foreground-and-firefox-never-takes-it----measured-2026-08-24)).
*Corrected 2026-10-03 by addition: measured for Chromium, which at revision 1247
still stays off the foreground with the flag; Firefox 1553 takes the foreground
with the flag and without it, so the flag does not do this for a headed Firefox.*
**No test in this suite can check it, and the reason is the machine, not
the code.** `SPI_GETFOREGROUNDLOCKTIMEOUT` reads `2147483647` ms here, so Windows
refuses a foreground change in the general case: a focus experiment answers *no
steal* on both arms, and a change that reintroduced stealing would pass here and
fail on somebody else's screen.

**So the run reports what it could have seen, and never implies more.** A
`foreground lock` row sits in the coverage block beside `first-run bytes`, and
carries one of four states with the number it read:

| State | What it means |
|---|---|
| `CAN SEE` | The timeout is zero. The lock never applies, so a browser taking the foreground is visible the moment it happens |
| `IF IDLE` | The timeout expires inside the budget an experiment here may take, so a machine nobody is typing at reaches the moment a steal becomes visible |
| `BLIND` | The timeout outlasts that budget. **This machine.** Three further lines say the run *did not answer* the question and name the exception -- a foreground window owned by an ancestor of the launching process -- that makes a null trial read as a pass |
| `UNREAD` | Windows refused the call, which is neither of the above and is not reported as either |

**The band edge derives from `TestDefaults.BrowserHang`** instead of being
written at the comparison, for [the same reason every other bound
does](#every-duration-is-a-hang-detector-or-it-is-a-defect): *can this machine
discriminate?* is exactly *can the lock expire inside the time an experiment here
is allowed to take?*, and the only budget in this suite for anything involving a
real browser is that one.

⚠️ **It reports and it never repairs, and both halves are deliberate.** Nothing
calls `SPI_SETFOREGROUNDLOCKTIMEOUT`: the timeout is a machine-wide user
preference, and a suite that wrote to it to make itself informative would be
editing the developer's desktop and invalidating every `[MACHINE]` figure already
recorded against this machine. Nothing here starts a browser or touches the
foreground either -- a test that provoked a real steal would put a window over
whoever is at the keyboard.

**It is a row and not a `SuiteCapability`**, and the distinction is the one
`first-run bytes` already draws. Every capability names a command that produces
it, so `BROWSERAI_RELEASE_RUN=1` turning an absence into a failure is actionable.
This one is not: the only thing that would turn it green is changing that
setting, so a capability would make every release from this machine unreachable
with no permitted remedy. `ForegroundLockTests` holds the bands, the boundary
between them and both directions of the warning; `SuiteCoverageTests` holds that
the row reaches the block.

### The run records the machine's commit charge

**Added 2026-08-30, and it exists because a hazard row asked for it by name and
nothing took it.** The six-run-gate row in [`HAZARDS.md`](HAZARDS.md#hazard-index)
closed on 2026-08-24 against a kernel-level memory leak that was never this
repository's -- **137.4 GB committed of a 157.7 GB limit** at the worst of it --
and it closed by naming the one reading that separates that cause from a live
one: *the commit charge beside the run*. The sentence went into the document and
no run ever took the reading, so for six days the question could not be asked of
any gate this project ran. On 2026-08-29 the same shape recurred, and the reading
did not exist for that run either.

**So every run now carries a `commit charge` row**, read at both ends of the
session through `GetPerformanceInfo` -- the same figure as
`Get-Counter '\Memory\Committed Bytes'`, which is what the hazard row names --
with one of four states:

| State | What it means |
|---|---|
| `HEALTHY` | Under three quarters of the limit at both ends. A hang detector reached here is evidence about the code |
| `TIGHT` | Three quarters or more. A timing failure is not safely attributable to the change under test, and the row says so in two further lines |
| `CRITICAL` | Nine tenths or more. Allocations fail outright in this band; *"The paging file is too small"* is what the suite reported the last time it happened, and three further lines name the hazard row |
| `UNREADABLE` | Windows would not answer. Reported as its own state and never as a zero, because a zero would read as an idle machine |

**Two readings, not one, and the verdict is taken on the worse of them.**
The difference between the ends is what separates *the machine was already
loaded* from *this suite loaded it*, which are different findings with different
owners; and a run that started `CRITICAL` and ended `HEALTHY` because whatever
was eating the machine got reaped mid-run is a run whose timings are suspect, so
an end-only verdict would call it healthy and lose exactly the finding the row
exists for.

⚠️ **No assertion reads the numbers, and that is
[`MachineLoad`](../tests/BrowserAI.Tests/Harness/MachineLoad.cs)'s standing rule,
not caution.** Every figure here is a property of whatever else the
machine is running, so a bound on one would be a test that passes or fails
depending on the developer's other windows. What
`SuiteCoverageTests.TheRunReportsTheMachinesCommitChargeAndEveryBandIsExercised`
asserts is that the row reaches the block, that each band is classified
correctly -- driven in-process from synthetic readings, because a healthy machine
sits in one band for ever and the two bands that matter would otherwise first run
on the day something is already wrong -- and that an unreadable reading says so.

**It is a row and not a `SuiteCapability`**, for `foreground lock`'s reason
exactly: nothing anybody types makes a machine's commit charge healthy, so a
capability would make a release from a loaded machine unreachable with no
permitted remedy instead of telling the reader what to distrust.

### The run fails when it puts a window on the screen

**Added 2026-09-24, Q278, and it is the one row in the block that fails the run by
itself.** The maintainer, verbatim: *"make sure this focus stealing is not
something that ends up in the testbed."* The audit behind it found that
`RealInstallerTests.TheInstalledMainExecutableOpensOneDialogAndNoConsoleWindow`
had put the configuration app's `#32770` task dialog on the interactive desktop in
every full run with the release installer since 2026-09-15, asking for the
foreground, and that every green gate in those nine days had passed through it
without a line saying so.

**The watch lives in the test host and runs from the session hooks.**
`[Before(TestSession)]` takes a baseline of the visible top-level windows and
starts one thread holding two out-of-context WinEvent hooks -- object create
through show, and system foreground -- with no `WINEVENT_SKIPOWNPROCESS`, so the
host's own windows count too. `[After(TestSession)]` stops it, sweeps for anything
of the suite's still open, writes a **`windows`** row and then throws, so the host
exits **10**. A filter cannot deselect it, for the reason the release refusal
above cannot be deselected either.

**A window is the suite's in three cases and no fourth**: the host's own; a process
descending from the host by a live parent chain, each parent created before its
child; or an image under the repository, `ScratchRoot.PathAsync` or
`ScratchRoot.ProfileScratchAsync`. The machine's own browsers root is never one of
them. The rule is `WindowWatch.Classify`, a pure function, and
`WindowWatchTests` drives it both ways over synthetic sightings on every run.

| State | What it means |
|---|---|
| `CLEAN` | Watched, and nothing the run started showed a window or took the foreground. The row names the desktop, the event count and the baseline |
| `SHOWN` | Watched, and something of the suite's was shown, created visible, brought forward or left open. One line per window -- class, title, pid and creation time, image, rectangle, time and which of the three rules made it the suite's -- and **the run fails in every mode** |
| `UNWATCH` | The hooks never went in, and **the run fails in every mode** since 2026-09-24 -- Q290, the maintainer's answer verbatim: *"Q290 a"*. *Previously "An ordinary run proceeds and says why; `BROWSERAI_RELEASE_RUN=1` makes it a failure, because a release may not claim a screen nobody watched".* A run that could not watch has nothing to say about the screen, and a row reporting that in words let it pass anyway. `WindowWatchTests.TheRowAndTheRefusalSayWhatTheWatchSaw` holds all six cells of the table, planted red against the old one |

**What it cannot see is everything off its own desktop**, and that is the property
the fix is built on: a child started on a `PrivateDesktop` shows its windows where
nobody is looking and where the host's hooks do not reach. So a Windows-subsystem
binary is started there, and never with `CreateNoWindow` alone -- the flag governs a
console and does nothing for a GUI child, and
`HouseRuleTests.EveryProcessLaunchInTheTreeSuppressesTheConsoleWindow` no longer
credits it at such a launch. A toast is drawn by the shell and is not attributable
here either; `HouseRuleTests.NoTestRaisesARealToast` and the suite's own
`BannedSymbols.txt` cover that route.

⚠️ **The positive control is a real child and not only a pure function.**
`WindowWatchTests.AChildRunThatShowsAWindowExitsTenNamesItsClassAndThisRunNeverSeesIt`
starts this same test host on a private desktop, filtered to one planted arm that
shows a window through the probe's `window-show` mode, and requires exit 10, the
class in the child's console and in its `windows` row, and nothing of that class in
the parent's own reading. A watch that stopped seeing would fail it.

### A run that cannot tell whether a client is installed fails

**Added 2026-12-21, the build's choice, for his review.** The real-client arms need
Claude Code or Codex, and the suite asks the payload's RegisterAI which of them is
installed, one `status` per run. Until that day a question that ran out of time read
as *not installed*: on 2026-11-18 it ran out in both halves of the gate at `d89b780f`,
with the machine's commit charge at 87.6 to 90.0 % of its limit, and the four
real-client arms skipped as though the clients were absent
([the record of that gate](status/count.md#every-number-before-it)).

**The answer has three values now.** The first ask is the product's own, its
`--timeout` and its wait. One that runs out of time is asked once more, with twice
that `--timeout` and a wait a whole product `--timeout` past it, so that RegisterAI's
own limit ends the run first and its answer still names every client it found. A
client RegisterAI looked for and did not find reads `ABSENT` and its arms skip, as
before. When no answer can be read, or the answer has no result for a client, that
client reads **`UNKNOWN`**: an arm that needs it fails in every mode, and the
session's end fails the run with a sentence naming it, whether or not any arm asked.
A payload with no RegisterAI in it still reads `ABSENT`, with the path it looked at.

`SuiteCoverageTests.AClientQuestionThatRunsOutOfTimeIsAskedOnceMoreWithALongerLimit`
and `SuiteCoverageTests.AClientQuestionWithNoAnswerCannotTellAndOneThatFindsNoClientIsAnAbsence`
drive `SuiteEnvironment.FindClientsAsync` against a RegisterAI that answers from a
script, and `SuiteCoverageTests.ARunThatCouldNotTellWhetherAClientIsInstalledFailsInEveryModeAndSaysWhich`
holds the refusal and the row's word; each was watched red against the two answers
of before.

### The run states the publish freshness it established

**Added 2026-08-30, and it exists because a check that is silent on success
leaves a suspicion with nothing to be checked against.**
`PublishedSlice.EnsureFresh` has compared the published NativeAOT binary against
every input that goes into it since the beginning, and it did exactly two things:
it threw, or it said nothing. The coverage block's `published slice` row reports
`PRESENT`, which is a claim about **existence** and not about freshness. So
twelve green gate logs carried no sentence about whether the binary they drove
belonged to the tree they were reading.

**On 2026-08-30 a gate runner went looking for one and reached for the nearest
figure to hand: a commit date.** It put commit `56383c9`'s **01:20:40**, which
touched `src/BrowserAI/Sessions/SessionLock.cs`, beside the published binary's
`LastWriteTime` of **01:14:16.500**, and reported that four gate sets -- twelve
full runs -- had driven a stale binary while passing the check. **Every reading in
that account was true and the conclusion was false.** `SessionLock.cs`'s own
timestamp was **01:12:22.665**, one minute 53.8 seconds *before* the publish;
`git commit` records when it ran and never touches a working-tree file. The batch
edited, published, gated and then committed, which is the order its own commit
message says it took. Dissolving it took an investigation, and **one line in
those twelve logs would have ended it in a second.**

**So every run now carries a `publish freshness` row**, immediately below the
capability rows the reader with that suspicion is already looking at, in one of
three states:

| State | What it means |
|---|---|
| `FRESH` | The binary is at least as new as every input. The row states its modification time, the newest input's time and name, how many inputs were compared, and the margin between them |
| `STALE` | At least one input is newer. The row states the margin the other way round, how many inputs are newer, and three further lines saying that every slice arm in the run refused and did not run, with the publish command |
| `NOT ESTABLISHED` | There was no binary to compare anything against. Nothing was measured and the row says so, instead of printing a margin against a timestamp Windows returns for a file that does not exist |

⚠️ **The row and the guard are one comparison, not two.**
`PublishedSlice.Measure` walks the inputs once; `RefusalFor` renders that reading
as the exception `EnsureFresh` throws and `RowFor` renders the same reading as
this row. A second enumeration for the row would be free to ask a subtly
different question, which is precisely how the corpus scan came to disagree with
`git ls-files` by 520 files under a remark asserting that the two matched.
`SuiteCoverageTests.TheRunStatesThePublishFreshnessItEstablished` asserts the tie
live, in both directions: the guard refuses exactly the readings the row declines
to spell `FRESH`.

**Timestamps are UTC to the millisecond, and both halves are deliberate.** The
whole of the misreading turned on a gap of one minute 53.8 seconds, so a row
printed to the minute would have made it worse, not better; and the two
figures put side by side that day were a local-time file stamp and a commit date,
with nothing in either sentence naming a zone.

**The `STALE` rendering is exercised from synthetic readings**, for the
`commit charge` bands' reason: a healthy tree publishes and then runs, so a real
`STALE` arrives perhaps once a fortnight and the rendering that matters would
otherwise first run on a day somebody is already confused. The refusal text is
driven the same way -- arranging a genuinely stale publish inside a test would
leave the tree needing a re-publish to go green again.

**Its absence is gated on the executable and not on the whole capability.** A
publish whose payload is missing still has an answerable freshness question and
gets a real answer; that its tier is broken is a different sentence, and
`published slice PARTIAL` plus `NothingThisRunLacksIsHalfInstalled` already carry
it. Each row answers its own question instead of borrowing another's verdict.

**It is a row and not a `SuiteCapability`, and the reason is the opposite of
`commit charge`'s.** That one is not a capability because nothing anybody types
would turn it green. This one is not a capability because `published slice`
**already is one** and reports the artefact's existence -- freshness is a second
question about the same artefact, and the two were conflated by a reader who had
only the first.

#### A publish rewrites a lock file, and the diff is committed, not reverted

⚠️ **Measured 2026-09-16, and the first version of this note was wrong about
which publish does it.** A **RID-specific** restore -- `-r win-x64`, which every
publish of either executable performs -- adds an empty
`"net10.0-windows7.0/win-x64": {}` section to
[`src/BrowserAI.Core/packages.lock.json`](../src/BrowserAI.Core/packages.lock.json).
`BrowserAI` and `BrowserAI.App` carry that section in the tree already, because
both are published RID-specific; `BrowserAI.Core` is a library that never was
until the app started being published with a RID, so it is the one file that
moves.

**It is not a property of a standalone `dotnet publish`.** It was first seen
after one -- reverted in `ac244ff` as *"a restore artifact nobody asked for rather
than a resolution anybody reviewed"* -- and **`build/New-Release.ps1` produces the
identical diff**, watched on a full pack run at 04:05 on 2026-09-16, as does the
slice publish the suite itself asks for, watched at 04:33. So it is not avoidable
by choosing one publish over the other. **A RELEASE publish should still go
through the release script**, for every other reason: it is the thing that stages
each publish into `artifacts\publish-<exe stem>`, reads both ILC logs, refuses a
missing executable by name and wires the icon into the pack. **The suite's slice
is the other publish and is meant to be direct** -- it lands under
`src\<project>\bin\`, which the release script never writes, and
`PublishedSlice`'s own refusal prints the command.

⚠️ **Somebody decided, and the decision is COMMIT -- *corrected 2026-09-16
(previously the heading read "the diff is reverted rather than committed" and
this paragraph read "**Until somebody decides otherwise, the diff is reverted and
never committed** -- `git checkout -- src/BrowserAI.Core/packages.lock.json` --
because an empty section is a restore artifact rather than a resolution anybody
reviewed, and a lock file is a record of what was reviewed")*.** That is **Q199**,
taken on 2026-09-16 by the maintainer and executed by the release batch that met
the diff for the third time in one night. Two reasons, and the second is the one
that settles it. **It is what a RID restore genuinely resolves** -- the same
section `BrowserAI` and `BrowserAI.App` already carry, written by the same
restore, over a library they both publish RID-specific. And **the revert habit had
already failed once**: the paragraph above records the section reaching `HEAD` in
a `git add -A` and being reverted in `ac244ff`, which is a rule kept by
remembering, and this repository writes that shape down as a defect, not
as care.

⚠️ **THE FILE HAS TWO STATES AND THE LAST RESTORE WINS -- measured 2026-09-16
*after* the decision, and it changes what the decision buys, not the
decision itself.** A RID restore writes one state and a **non-RID** restore
writes the other, and `dotnet test` performs a non-RID one, so a suite run
removes the section as reliably as a publish adds it. Measured on this tree, in
one pass, each state byte-stable under repetition of its own kind:

| Restore | `src/BrowserAI.Core/packages.lock.json` | SHA-256 |
|---|---|---|
| `dotnet restore src/BrowserAI/BrowserAI.csproj -r win-x64` | section **present** | `fab160c4...` |
| `dotnet restore BrowserAI.slnx` -- what `dotnet test` runs | section **absent** | `7f30ec57...` |

**So committing it does not end the oscillation; it moves which end of it is the
dirty one** -- and that is still the right way round, which is the argument,
not a restatement of the decision. The diff that matters is the one a **commit**
follows: in this repository a publish is followed by a release commit, and a
suite run is followed by reading a log. The one time this file reached `HEAD`
unreviewed, it was a `git add -A` after a publish. The state a publish leaves
behind is therefore the state that must be committed, and it now is.

⚠️ **THE OSCILLATION IS OVER, BY CONSTRUCTION, NOT BY HABIT -- *corrected
2026-09-17 (previously "**The cost is stated rather than hidden.** `git status`
shows this one file modified after every suite run, including all six of a release
gate, and the repair is `dotnet restore <project> -r win-x64` -- or nothing at all,
because [the release checklist's re-pack step](RELEASING.md#7-build-clean)
performs exactly that restore and leaves the tree clean before the release commit
is written", and "**The way that would end the oscillation outright was not taken,
and is written down so that it can be.** `BrowserAI.Core.csproj` declaring the RID
it is only ever published under would make every restore -- solution or project,
RID named or not -- resolve the same set and write the same file. That is a build
change to a library three projects reference, with its own consequences for their
outputs, and it belongs to whoever owns the build rather than to a release
batch")*.** The way that was written down so that it could be taken **was taken**:
[`src/BrowserAI.Core/BrowserAI.Core.csproj`](../src/BrowserAI.Core/BrowserAI.Core.csproj)
declares `<RuntimeIdentifier>win-x64</RuntimeIdentifier>` from 2026-09-17. That
is **Q201**, decided the same day, and the decision it replaces is Q199 instead
of contradicting it: Q199 chose *which* of two states to commit, which was the
only move available while there were two.

**Measured the day it went in, five reads, every one `fab160c4...`** -- the state
this table calls *section present*, now written by the restore that used to remove
it:

| Restore, after the RID is declared | `src/BrowserAI.Core/packages.lock.json` |
|---|---|
| `dotnet restore --force-evaluate` (solution) | `fab160c4...` |
| `dotnet publish src/BrowserAI.App/BrowserAI.App.csproj -c Release -r win-x64 --self-contained` | `fab160c4...` |
| `dotnet restore` (plain, solution) | `fab160c4...` |
| `dotnet restore src/BrowserAI/BrowserAI.csproj -r win-x64 --force-evaluate` | `fab160c4...` |
| `dotnet restore BrowserAI.slnx --force-evaluate` | `fab160c4...` |

**`7f30ec57...` is no longer reachable**, and the last two rows are the pair that
disagreed -- each forced to actually re-resolve, because a restore that finds a
lock file and is not asked to re-evaluate does not rewrite anything and would
have proved nothing. `dotnet build` of the whole solution after the change: 0
warnings, 0 errors. What the RID costs is one directory level: the library's own
build output moves to `bin\<config>\net10.0-windows\win-x64\`, which nothing in
this tree reads by path.

**`git add -A` after a suite run is still wrong** -- that was never about this file
in particular, and it is no more right now that this file has stopped moving.

**The other way out, `--locked-mode` restores that fail and do not rewrite, was
not taken and is still the wrong shape here**: it would have **refused** this
section instead of recording it, and the section is a resolution, not a
corruption.

## We write our own harness

We do **not** vendor the MCP SDK's test fixtures. They are 1,082 lines
(Apache-2.0, unpublished to NuGet), they wire a single client↔server pipe pair
where a proxy needs two hops, and copying them means a permanent three-way merge
against an upstream that edits `tests/` weekly
([kb: SDK behaviours](kb/mcp/sdk.md#sdk-behaviours-a-proxy-must-work-around)).
Writing ~100-200 lines ourselves buys a harness shaped for *this* product and
frees the framework choice.

Two lessons are inherited deliberately, not by copying, because they cost
upstream real time to find:

- **Pin `DiscoverProbeTimeout` in test clients.** The SDK's own base class sets it
  explicitly, citing [csharp-sdk#1701](https://github.com/modelcontextprotocol/csharp-sdk/issues/1701)
  -- CI slowness spuriously tripped the probe. This is the same 5-second hazard as
  the protocol split ([kb](kb/mcp/protocol.md#the-protocol-split)), met from the
  other side.
- **Disposal order is load-bearing:** cancel the token → complete *both* pipe
  writers → await the server task → dispose the provider. Any other order hangs
  or throws.

  > ⚠️ **Measured 2026-08-16: right about the consequence, wrong about the
  > mechanism.** Removing one step at a time and running the whole suite,
  > cancellation and completing both writers **each** end `McpServer.RunAsync` on
  > their own -- the suite is green with the cancellation removed entirely -- and
  > **only** completing both writers closes the hop. They are two independent ways
  > to end the server task, not a sequence in which the first enables the second.
  > Both are kept, for reasons that are now stated and not inherited.
  > [The four-way table is in kb](kb/mcp/sdk.md#error-shape-and-teardown-seen-from-an-in-process-harness).

What we build, and what each replaces:

| Component | Purpose | Replaces |
|---|---|---|
| `McpTestHarness` | The **two-hop** topology: test client → BrowserAI (server) ... BrowserAI (client) → fake child. Two pipe pairs, not one. | `ClientServerTestBase` |
| `FakePlaywrightChild` | Scriptable in-process MCP server standing in for each session's `@playwright/mcp` -- *since 2026-10-08 only the sessions': the rig stands no double where the run's own child was, and hands its BrowserAI the list the product compiles in, which each double answers unless an arm programs another*: canned `tools/list`, programmable `tools/call` results, injectable errors, delays, oversized payloads, unknown content types, mid-call death | `TestServerTransport` |
| `TUnitLoggerProvider` | Routes `ILogger` into TUnit's per-test output | `XunitLoggerProvider` + `DelegatingTestOutputHelper` |
| `CapturingLoggerProvider` | Captures log records for assertions | `MockLoggerProvider` |
| `TestDefaults` | The suite's whole vocabulary of **hang detectors** -- `InProcessHang`, `ProcessHang`, `BrowserHang` -- plus the probe-timeout pin above and the initialization pin below | `TestConstants` |
| `JobObjectScope` | `using`-scoped job object so a failed assertion cannot leak a `chrome.exe` | *(nothing upstream)* |
| `RawStdioClient` | A **hand-written JSON-RPC client over raw stdio**, sharing no code with the product. The independent oracle for the real-child and smoke tiers | *(nothing upstream -- and nothing of ours)* |

Nothing from `NodeHelpers.cs` (577 lines of `npm install` machinery for the SDK's
conformance suite) is wanted.

### Why the raw client is mandatory, not a nicety

**Settled 2026-08-16.** [Deviations 1 and 5](STACK.md#nine-places-where-the-sdk-must-be-deviated-from)
commit BrowserAI to writing **both** its own client transport *and* its own
server transport. That is the right call for the product and it has a consequence
the plan never stated: with the SDK's transports replaced on both ends, a test
that drives BrowserAI through an `McpClient` is **testing the code under test
using the code under test.** A symmetric bug -- the same escaping assumption on
the way out and on the way in, the same framing mistake made twice -- passes
green, and every layer above it inherits the same blind spot.

The oracle has to be something that shares no code with the product. Concretely, a
client that:

- speaks **newline-delimited JSON-RPC** directly onto the child's stdin and reads
  its stdout, with no SDK type between the assertion and the bytes;
- **correlates by `id`** and **skips notifications** instead of assuming the next
  line is the answer -- the reason the naive version works locally and hangs under
  load;
- **drains stderr and attaches it to every failure message**, because
  [the founding bug's only signal was in a body that looked successful](#testing-a-hard-requirement-and-the-release-gate)
  and a failure with the child's stderr missing is a failure that has to be
  reproduced by hand before it can be read;
- sets **`UTF8Encoding(encoderShouldEmitUTF8Identifier: false)` on all three
  streams**, since [`Console` stdio defaults to CP437 in both directions and a
  hand-rolled `StreamWriter` adds a BOM](kb/windows/processes.md#stdio-exit-codes-and-process-startup)
  -- a test harness that gets this wrong fails the product for the harness's
  defect;
- sets **`WorkingDirectory` explicitly**, because
  [an unset one passes `null` to `CreateProcess`](DECISIONS.md#windows-process-spawning)
  and the child silently inherits the test host's cwd.

**Prior art to copy and not reinvent:** an in-house `McpStdioClient` in a
sibling project's test tree, unpublished and not reachable from this repository
-- 261 lines, verified 2026-08-16, carrying all five properties above. (An earlier
note in this project put it at 233 lines; it has grown since.) It exists there for
the same reason it is needed here: to prove the wire protocol, not the
SDK's model of it.

## Every duration is a hang detector, or it is a defect

**Settled 2026-08-18**, the maintainer's instruction verbatim: *"Remove any
timings other than timeouts that catch really hung processes. Even on slow
systems. ... Best case scenario is that we remove all the timing things and have
everything push or event driven with only timeouts for VERY good reasons. Like
relaxed timeouts that catch hung tests or something. But these should have ample
of room so tests do not hit these even under constrained system resources."*

Every duration in `tests/` therefore answers one question, and the answer decides
what happens to it.

| It is... | Then |
|---|---|
| **guessing how long something takes** | Delete it. Replace it with the event it was standing in for: a handle that signals, a process that exits, a file that appears, a frame that arrives, a gate the test releases, a `ManualClock` the test drives |
| **catching a hang** | Keep it, take it from `TestDefaults`, and give it headroom a starved machine cannot reach. Say on it that it is a hang detector and that nothing may assert on it |

**A promptness assertion wearing a hang detector's name is the defect**, not the
safeguard. Deleting one is not weakening a test; it is deleting a test of the
wrong thing -- and in every case here the property the stopwatch claimed to
establish was already asserted, decisively, one or two lines away.

Three rules follow, each of which has a scar behind it:

- **The vocabulary is `TestDefaults` and nothing else invents a number.**
  `InProcessHang` (5 min), `ProcessHang` (10 min), `BrowserHang` (30 min),
  `InitializationHang`. Twenty-two per-file constants used to hold 30, 60, 90,
  120 or 180 seconds of their own; they derive now, so two layers cannot
  disagree.
- **The same bound must never be expressed twice.** The shape to hunt hardest is
  the tighter of two layers winning invisibly: a launcher that gave up at 60 s
  under a host advertising 180 s reported a launch that failed at 60 s as a
  three-minute timeout, and an unset SDK `InitializationTimeout` did the same
  thing wearing a dependency's clothes. Make the inner one derive from the outer,
  or delete it.
- **A bound a busy machine can reach is not detecting a hang.** At
  `SuiteParallelism.Unbounded` the entire failure population was three messages --
  46 `Initialization timed out`, 71 `No frame arrived on this pipe within 30 s`,
  48 bare `A task was canceled` -- and not one was a logic fault
  ([kb](kb/toolchain.md#running-419-tests-at-once-what-starves-and-by-how-much)).

⚠️ **Half of this is a mechanism now, and the half that is not is the more
interesting one.** *Added 2026-08-23, after the sweep this rule authorised was
found to have left two of these standing.*
`HouseRuleTests.NoAssertionBoundsAMeasuredDurationWithANumberItInvented` reads
the tree for an assertion that bounds a **measured** duration from above, and
fails if the bound is a number, not the name of one -- `1000`, or a
`TimeSpan.From...` around a literal. It carries a synthetic positive control
rebuilt from the exact assertion deleted that day, because the tree is clean and
a clean tree is indistinguishable from a scan whose needles stopped matching.

**What it cannot see is a promptness claim wearing a named constant**, which by
text alone is the same thing as a hang detector -- so the two rows of the table
above are still adjudicated by a reader, and the mechanism only closes the
*"invented its own number"* half. That should be said plainly, instead of
letting a green build imply the rule is now automatic. What made the survivors
findable at all was that the 2026-08-18 sweep **left its comments behind** where
it deleted each one; the second survivor was found on 2026-08-23 only because the
first had just been fixed and somebody went looking for siblings. Lower bounds
are not examined -- load can only make one pass -- and neither is the inverse shape
that watches a call *fail* to return (`SessionLockTests.StillBlocked`), which is
sized against the defect, not against the product and is the one duration
here a starved machine makes safer.

⚠️ **And a third case the two rows above do not cover: a property whose only
witness is the clock.** Added 2026-08-19. `CanonicalPath` answers *is
this a network path* before the one call in it that opens a directory, and an
**ordering** cannot be observed any other way -- the answer is identical either
way, twenty-two seconds apart. There is no bound that satisfies both halves of
the rule: one with headroom a 419-test run cannot reach is far above a single
22-second stall. **So it is not asserted, and the test says so in place** instead
of carrying a number that would eventually go red on a busy machine and be
"fixed" by raising it. What is asserted instead is *which branch produced the
answer*, which is decisive about the branch and silent about the order;
`CanonicalPathTests.TheNetworkRefusalDoesNotComeFromTheCallThatOpensThings`
names the gap, and [the re-verification index](kb/re-verification.md) carries the
22-second figure as a manual row. **A named gap beats a bound that measures the
machine.**

**A polling interval is not a bound and is not covered by this.** A loop that
samples every 25 ms until a condition holds can make a run slower; it cannot make
it redder. What matters is the deadline the loop gives up at.

⚠️ **Unless the loop moves a `ManualClock` as it samples.** *Added 2026-10-08, by
addition.* A loop that advances the clock a step each time it finds the condition
not yet true makes the clock a function of the machine's speed: every sample a
slow event costs is one more step, and an assertion about a moment after the loop
reads a time the machine chose. `IdleCountdownTests` stepped a whole idle period
every 20 ms until a closed session's child had stopped, and in the PowerShell half
of a gate at `6694dda8` a slow close carried the clock past a visible window's hour
before the arm asserted the window open. The shape that cannot do it is to move the
clock to the moment the event is due and then wait for the event with the clock
still. A closed row in [the hazard index](HAZARDS.md#hazard-index) records it, with
the two plants that reproduced it.

## What the build itself must fail on

**Settled 2026-08-16.** Some of this suite's job is done before a single test
runs, by the compiler and by the AOT compiler. These are release gates in the same
sense as everything above -- the build configuration that enforces them is in
[STACK.md](STACK.md#the-build-configuration), and what each one catches is here,
because each exists to close a specific silent failure.

**Warnings are errors, and `CS0162` -- unreachable code -- is promoted, not
left as a warning.** Unreachable code is not a tidiness complaint; it means the
compiler proved a branch cannot execute, and in this codebase the branch that
cannot execute is usually a guard, a `catch`, or a cleanup path. A warning in a
build with thousands of lines of output is a warning nobody reads, and the failure
it predicts is one this project has already named repeatedly: the recovery path
that was never going to run.

**Non-empty ILC output fails the publish, and this is the one the analyzers cannot
catch.** Observed and recorded, not re-run in this repository: **a
NativeAOT publish exited 0 while ILC emitted `Method '...' will always throw
because: Failed to load assembly '...'`.** Exit code zero, an artifact on disk, and
a binary that throws the moment that code path is reached. Analyzers at error
severity do not see it, because the analyzer ran against source and this was
decided by the AOT compiler afterwards --
[the same shape as everything in the charter's opening table](DECISIONS.md#the-setup-this-replaces),
arriving from the toolchain instead of from upstream. The gate is mechanical:
capture ILC's output and fail the publish if it is non-empty. Publishing AOT and
running the suite against it is required before committing to it, and this is the
check that makes that publish meaningful, not merely completed.

**AOT and trim warning suppression is scoped per-assembly, never repo-wide.** A
repo-wide suppression is permanent and invisible: it silences the warning for
every assembly added afterwards, including the one that will actually be broken by
it. Suppress on the assembly that needs it, with the reason beside the
suppression, and the day a second assembly needs the same suppression is a day
someone has to decide that on purpose.

**Never `UseSystemResourceKeys`.** It strips the framework's exception message
strings, leaving bare resource keys in their place -- a real size win for a
NativeAOT binary and completely wrong for this product. **This product's error
text is read by a model deciding what to do next**, which is the founding premise
of the error catalogue (`SessionErrors`); an exception surfacing as
`Arg_DirectoryNotFound` instead of a sentence naming the path is an error
catalogue that has been silently emptied. The saving is **161,280 bytes, 157.5 KiB, 0.9% of the
binary** against a shipped payload of **111,984,018 bytes (106.8 MiB)** -- both
halves *measured 2026-08-18* by publishing twice and changing only this property.
*Corrected 2026-08-18 (previously "The saving is measured in kilobytes against a
~117 MB payload")*: the word **measured** was doing work nothing supported --
there was no numerator and the denominator was never weighed. The number came out
where the sentence guessed, and there is no version of this trade that is close.
Assert the property is unset, so it cannot arrive later as somebody's size
optimisation. ✅ **Asserted 2026-08-16 by
`BuildConfigurationTests.UseSystemResourceKeysIsExplicitlyFalseEverywhereItAppears`**,
which had been required and written nowhere for as long as the sentence existed --
found by [release checklist item 7](RELEASING.md) looking for the evidence it asks
for. It refuses any value other than `false` in any build file **and requires the
declaration to be present in `Directory.Build.props`**: the default is already off,
so a file that never mentions it would pass a "not true" check while telling the
next reader nothing.

## The model-facing surface, and the counts documents publish

**Added 2026-08-18.** Two gates that are the same idea in two places: a claim the
repository makes about itself is checked against the thing it claims about.

**Nothing model-facing may exceed the client's silent truncation budget.** Claude
Code's MCP documentation states, verbatim, *"Claude Code truncates tool
descriptions and server instructions at 2KB each. Keep them concise to avoid
truncation, and put critical details near the start."* The truncation is
**positional, not semantic** -- it cuts wherever the limit falls, mid-sentence, and
everything after it is never seen. That is the worst failure shape available: the
text exists in source, reads correctly in review, and never arrives.

`ModelSurfaceTests.EveryModelFacingStringFitsTheClientsSilentTruncationBudget` is
the gate, and five things about it are deliberate:

- **It measures off the wire, not off source.** It reads `SliceRun` -- the
  published NativeAOT binary, a real `@playwright/mcp` child, real JSON-RPC over
  real pipes. These strings are assembled from concatenated constants,
  interpolated tables and a schema rewrite performed on the child's own nodes, so
  a scan of string literals misses precisely the cases that break.
- **Three surfaces, and the third is the one that was uncovered:** the server
  `instructions`, every tool `description`, and **every parameter `description`
  inside every `inputSchema`**. That last is where BrowserAI's own injected
  `session` description lands on 58 upstream tools at once, and it was asserted by
  nothing at all. *Corrected 2026-08-18 (previously "59") -- `browser_annotate` is
  withheld from the surface, so its schema is one fewer place that string lands.*
- **Enumerated dynamically**, so a tool upstream adds next year is covered without
  anybody editing the test. Per-surface floors keep that from becoming vacuous.
- **Characters and UTF-8 bytes measured, failing on characters.** *Corrected
  2026-08-18 (previously "failing on whichever is larger. It is not documented
  which the client counts").* It is now measured: the client counts UTF-16
  characters and never bytes. The byte figure is printed and not gated.
- **Hard at 100%, with no warning tier.** This does not contradict the recorded
  argument against a headroom gate -- that argument was against failing *below*
  100%, so that a surface that grew failed on the line about the surface,
  not on a budget line. Over 100% is a broken state, not a tight one.
  *(Reworded 2026-08-20, previously "so that a fourth session mode fails on the
  six-consumer line"; session modes and the six-consumer test are gone, and the
  argument was never about modes.)*

It prints every length sorted on a **passing** run, to the run output and to
`.work/description-budget.txt`, because a gate that only speaks when it fails
cannot tell anybody they are forty bytes from silent truncation.

> **The per-string reading is measured, not assumed.** *Corrected 2026-08-18
> (previously "⚠️ The per-string reading is an assumption and the constant says
> so ... the experiment commissioned to settle it has its data").* The experiment
> ran @ Claude Code 2.1.234, reading the `tools` array the client sends to the
> Messages API: **per string, 2,048 UTF-16 characters, cut at `> 2048`**, no
> per-tool bucket, no whole-surface total, and parameter descriptions not
> truncated at all. `browserai_init`'s whole entry -- 3,360 bytes as the client
> sends it -- arrives intact, so the feared casualty was never one. The per-tool
> totals stay **reported and not asserted**, now as the figure a future release
> introducing a per-tool bucket would be judged against. See
> `ClientTruncationBudget` and
> [kb](kb/mcp/protocol.md#what-2kb-each-means----measured-2026-08-18--claude-code-21234).

**Every count a surviving document publishes about this repository is checked
against a live scan.** `ReVerificationIndexTests` had done this for one sentence
since 2026-08-17; on 2026-08-18 four counts in prose were wrong at once -- one of
them because a *correction* had replaced a right number with a wrong one by
measuring a different predicate over the same table. `RecordedCountTests`
generalises it, on two rules:

- **The published number and its check derive from one implementation.** Nothing
  re-implements a scan, because a second definition of *what counts as a row* is a
  second answer waiting to happen.
- **A per-category count is asserted category by category**, and the sum against
  the total. A wrong total is only visible against the sum of its parts, which is
  exactly how the earlier error survived.

The sentence in the document is the anchor, so **rewording it fails the build**
instead of silently unhooking the check. Four counts it cannot mechanise are
named in the class, each with the reason -- the executed-test count in
[`internals/status/count.md`](status/count.md), in `README.md` until 2026-12-28,
is a different predicate from any reflection over `[Test]` methods, and the
installer size needs an artifact that `Releases/` gitignores.

### The dated records are append-only

**Added 2026-08-20, because the failure had already happened.** The `lock.json` →
`browserai.json` rename swept the whole tree, reached `internals/reviews/` and
`CHANGELOG.md`'s released sections and rewrote history -- a 2026-08-18 review came
out claiming a filename that did not exist for another two days. Nothing failed;
a human reading the diff caught it, and the only thing standing between the next
sweep and the same outcome was a sentence of prose in
[`internals/reviews/README.md`](reviews/README.md). **Prose does not stop a
find-and-replace.**

`AppendOnlyRecordTests` is the mechanism, and it is deliberately **narrow**. Two
kinds of thing are dated records: every `internals/reviews/*.md` **except**
`README.md`, which carries the index and the status table and is *meant* to be
updated; and each **released** `CHANGELOG.md` section, never `[Unreleased]`,
which is not a record of anything until a release stamps it. What is held is the
**prefix** -- the characters a record already had, by count and by SHA-256 -- so
appending an addendum passes, rewriting a sentence in the middle fails, and
truncating fails with the arithmetic in the message.

**A deliberate edit stays possible and stops being silent.** A typo fix in a
review is legitimate; changing a sealed record means changing its seal in the
same commit, which is a line in the diff -- the same trade
[`upstream-review.json`](../upstream-review.json) takes, and the same warning
applies: **re-sealing a record to make the test pass is rewriting history with an
extra step.** A second arm requires every dated record in the tree to be sealed
and every seal to still resolve, so the newest review -- the one a sweep is most
likely to be run beside -- cannot be the one thing nobody registered.

**Why not `git log --numstat`**, which would say for free whether a file has ever
had a line deleted: it fails on both halves. A legitimate typo fix deletes a
line, and the changelog's protection is per-*section*, not per-file, which
no whole-file history check can express.

## The upstream-review gate

**Settled 2026-08-15, replacing an approval prompt with evidence.** The first
design put a `PreToolUse` hook on [`upstream-review.json`](../upstream-review.json)
that asked a human to approve every edit. It was abandoned for two reasons, and
the second is the one that matters.

It did not work. Measured 2026-08-15: under `permission_mode: bypassPermissions` a
hook's `permissionDecision: "ask"` returned to a **delegated agent** is silently
downgraded to allow. The edit lands unprompted. The gate was inert against
precisely the caller most likely to trip it, and nothing reported that.

And it asked the wrong question. *"Did a human approve this?"* proves nothing even
when answered -- a click is not a review -- and it puts a person in a loop they have
no reason to want to be in. **The question that matters is "did the checks run, and
what did they find?"**, and that is very nearly mechanical.

### What the gate actually checks

Four snapshots, regenerated from the resolved payload on every build and diffed
against committed copies:

| Snapshot | Catches | Why it cannot be caught otherwise |
|---|---|---|
| `tools-list.json` | a tool added, removed, renamed, or its schema changed; and since 2026-12-28, in its `devices`, a device of Playwright's added, removed or renamed, or one that became a phone or stopped being one | - |
| `cli-help.txt` | a flag that vanished | **the `--output-mode` class** -- that flag was a no-op for its entire life and nothing noticed |
| `config-schema.d.ts` | a renamed or removed config key | **the silent class.** `loadConfig` is a bare `JSON.parse` with no schema validation, so a renamed key is discarded without error |
| `browsers.json` | a moved browser revision | changes what first-run provisioning downloads |

**A diff fails the build with the diff itself in the failure message.** That is the
whole point: not *"someone should look"*, but *"here is precisely what moved --
adjudicate it."*

### The verdicts file, and the tool set it is judged against

**A snapshot diff says *a tool appeared*. It cannot say *and nobody has decided
whether we forward it*** -- a snapshot is a record of upstream and a verdict is a
statement about this product, so the two cannot live in one file.
[`tool-verdicts.json`](../tool-verdicts.json) is the second half, added 2026-08-26:
one row per tool, `allow` / `deny` / `answer`, tracked at the repository root and
copied into the payload it describes. `ToolVerdictTests` is what makes it a gate,
not a note.

| Arm | Catches |
|---|---|
| coverage, **both directions** | a tool in `tools-list.json` with no row -- the Playwright bump that ADDS one; and a row naming a tool the snapshot does not carry -- the bump that REMOVES one, which a one-directional check would miss for ever |
| the doctored-file controls | the coverage comparison itself having stopped asking. A zero-disagreement answer reads identically whether the file is complete or the check is broken, so one row is removed and one invented and the *text* of each disagreement is asserted |
| `authored` against `SessionToolSurface.Names` | one of BrowserAI's own tools added or renamed without the file following, in either direction |
| every `deny` carries a `why` and an ISO `since` | a denial whose refusal would carry nothing a caller can act on. The `why` **is** the refusal, below BrowserAI's own first sentence |
| `judgedAgainst` against the committed payload lock | verdicts that describe a tool set which is no longer the one shipping |
| the malformed and missing shapes | a build serving on a file it could not read. **Deny-by-default makes this the loud case**: an empty verdict set refuses every call, so a silent fallback would present as a server that starts, advertises a full surface and then refuses everything, naming no file. Fifteen doctored shapes, each asserted to refuse *and* to name the file, with the undoctored file as the positive control |
| the payload copy against the tracked file | the build target that copies it having silently stopped running, which would leave the product reading a file the suite never tests |

**The comparison is on every build; the adjudication is release-gated** --
[`RELEASING.md` item 4](RELEASING.md#4-the-four-snapshots-and-the-verdict-file-adjudicated).
Moving the comparison behind the release would be a downgrade for the same reason
the snapshot diff is not there either.

Alongside them, the two things the suite already proves: **every test green**, and
the `browser_get_config` round-trip showing every opinion BrowserAI generated
survived into the child.

### Re-verification, automated where it can be

[The re-verification index](kb/re-verification.md) lists the measured
facts a version bump can silently invalidate. Each row carries an **`Automated
by`** column naming the test that re-establishes it, or `-` where no test can.

Some rows can be automated and some cannot: whether an upstream behaviour change
affects an abstraction of ours is a judgement, not an assertion.

> ⚠️ **Corrected 2026-08-16 (previously: "Several already exist as tests and
> simply need wiring to their row -- the browser is unregistered for restart,
> `--no-sandbox` is absent from the resolved command line, zero process leakage
> after a hard kill, the `Chrome_MessageWindow` lookup finds a browser we
> launched, the cross-process window read still bypasses `WM_GETTEXT`.")** None of
> those tests existed. Wiring the column found **eight rows naming a test type
> that no build had ever produced** -- rows 1, 2, 3, 4, 4a, 4b, 7 and 8 -- which is
> the exact failure this section warns about one paragraph later. They were
> written from spike work that lived in `.work/`, never in the suite. All eight
> went back to *manual*, each naming what owed it, and `ReVerificationIndexTests`
> now fails the build on any row naming a test the assembly does not carry. Three
> rows moved the other way in the same pass: 11, 12 and 15 are answered by the
> snapshot gate, which measures them from the resolved payload on every build.

**The split is the design.** An automated row is answered by the suite and needs no
human. A manual row **must** be answered in the marker entry, by name, with an
outcome. A row that is neither automated nor answered fails the gate.

### What the marker records

`reviewed` and `date` stay, but they stop meaning *"a human read this"* and start
meaning *"these diffs were adjudicated"*. Each entry gains:

- **`snapshots`** -- for each of the four, `unchanged` or an adjudication of what
  changed.
- **`reverification`** -- for each manual row, its outcome. Automated rows are not
  listed; the suite owns them. *Corrected 2026-12-26 (previously a field of each
  entry): it is one block beside the entries, because a row can rest on several
  upstreams and has one answer.*
- **`notes`** -- unchanged in spirit and now checkable: what changed, what was
  adopted, **and what was declined and why.** A decline with a reason is worth as
  much as an adoption, because it stops the same question being re-litigated at
  the next bump.

**A test asserts the entry is consistent with what actually moved.** If
`config-schema.d.ts` changed and the entry's `snapshots` does not adjudicate it,
the gate fails. If a manual re-verification row has no outcome, the gate fails.
**You cannot record a review that ignores what the build observed** -- which is the
property the approval prompt never had.

> **Built 2026-08-16, and what is not.** The four snapshots, the
> regenerate-and-diff on every build, the marker test (`UpstreamReviewTests`), the
> snapshot's own coherence checks (`UpstreamSnapshotTests`) and the `Automated by`
> gate (`ReVerificationIndexTests`) are all built.
>
> ⚠️ ***Corrected 2026-12-26: `reverification` IS BUILT too, and the last
> paragraph of this note is the record of why it waited.*** Every manual row was
> run again, taken on by a proof or named as not reached on 2026-12-25 and
> 2026-12-26, and `upstream-review.json` holds the answers.
> `UpstreamReviewTests.EveryManualReVerificationRowIsAnsweredByNameAtTheReviewedVersions`
> holds them against the index in **both directions**, and holds each answer to
> the versions the file says were reviewed: a bump turns red the rows whose `at`
> names what moved, by number, and no others. It cannot tell whether an outcome is
> true, and nothing in it goes red when Windows, a client or the .NET SDK moves.
> [How a bump is answered](UPSTREAM-REVIEW.md#the-manual-re-verification-rows)
> is in the procedure.
>
> ⚠️ ***Corrected 2026-09-23: `snapshots` IS BUILT and `reverification` is
> not, so the paragraph below is now about one field and not two.*** Every entry
> carries a `snapshots` block -- one line per golden snapshot, `unchanged` or
> `changed` and the adjudication -- **reduced from the prose those reviews already
> carried** and not typed to make a suite green. Three real bumps have landed since
> this note was written and each adjudicated what moved in `notes`, which is what
> made the field writable.
> `UpstreamReviewTests.EveryEntryAdjudicatesEveryGoldenSnapshotByName` holds the
> block's names against `upstream-snapshots/` in **both directions**, so a fifth
> snapshot forces every entry to answer for it and a deleted one cannot linger.
> ⚠️ **What it cannot do is tell whether an adjudication is TRUE**: `unchanged`
> on a snapshot that moved is a false sentence in a JSON string and no scan reaches
> it. What it holds is that every snapshot was ANSWERED, which is the failure that
> actually happens.
>
> **The `reverification` field was deliberately not built until 2026-12-26, and
> the reason was not effort.** *Corrected that day (previously "is deliberately
> not built yet, and the reason is not effort"); the "around forty" below was never
> counted, and on that day the word stood in 167 of the index's 244 rows.* Today every entry in `upstream-review.json` is a
> baseline: nothing has moved, so there is nothing to adjudicate. A test demanding
> that field now could only be satisfied by writing an outcome for **every manual
> row** -- around forty of them, where the reviews that have happened answer a named
> handful each. That is a review that did not happen, typed out to make a suite green,
> which is the same act as
> [editing the marker to make a test pass](../AGENTS.md#rules-a-mechanism-enforces).
> The fields land with the **first real bump**, when there is something true to
> write in them; until then the marker test is what fires, and it fires on exactly
> the event that creates the obligation.

### What the hook becomes

Not a permission gate. It can inject the procedure as `additionalContext` when the
marker is touched, so whoever is editing knows what is required -- but it decides
nothing, blocks nothing, and prompts nobody.

> **The general lesson, recorded because it outlives this file.** A hook returning
> `ask` is **not** an enforcement mechanism: it is inert against delegated agents under
> bypass, and against a human it only proves a click. Enforcement belongs in the
> suite, where it is evidence, not assent. If a rule can be a failing test,
> it must be one -- and this is the case that proves the rule applies to our own
> tooling too.

## Continuous integration

**There is none, as of 2026-08-20.** `.github/workflows/build.yml` existed from
2026-08-18 and was deleted that day at the maintainer's decision, verbatim:
*"Remove CI completely. Let all the tests run on my machine only. I want no CI and
no github runner."* `.github/` is gone entirely and not left as an empty husk.
Bringing it back needs self-hosted runner infrastructure that does not exist yet,
and the maintainer is considering leaving GitHub before that happens -- so
[the TODO item](../TODO.md#continuous-integration) deliberately does not assume
GitHub Actions.

**The whole gate is now the suite, run on the maintainer's machine, from both
shells.** [The release gate](RELEASING.md#the-release-gate) is the only thing
between a change and a shipped release, and there is nothing behind it. Two
consequences a reader has to carry:

- **Run the suite from PowerShell *and* from Git Bash.** Not a preference. The
  drive-letter casing a test host inherits differs between them, and a
  single-shell run bakes in whichever spelling happens to agree -- which is exactly
  what CI did, running `pwsh` end to end, and why that defect was reported twice
  from a machine and never once from a build
  ([kb](kb/windows/detection.md#windows-re-spells-a-paths-drive-letter-a-process-never-re-spells-its-own)).
  `DriveLetterCase` is the mechanism that catches it from either shell; running
  both is the belt beside it. ⚠️ **Since 2026-08-24 the difference is *forced*
  and not inherited, and each half declares what it forced** -- *previously
  this bullet's "differs between them" was the whole of it, and it was true run
  to run and not by construction*. See
  [the two spellings are forced](#the-two-spellings-are-forced-and-the-run-says-which-one-it-got).

  ⚠️ **Once from each shell is the gate for ordinary work; three from each is the
  RELEASE gate.** *Written down 2026-08-24, after the release gate had been
  applied to every intermediate batch -- six full runs, at two to four minutes
  each, where two would do.* The repetition exists for the flake that appears
  once in three, which is how [the probe-report race](HAZARDS.md#hazard-index)
  was found on 2026-08-19; nothing about an intermediate batch needs it, and
  [the release checklist](RELEASING.md#8-run-everything) is where it is owed.

  ⚠️ **And publish the slice again after any `src/` change, before either run --
  *added 2026-09-17 by addition*.** Neither this paragraph nor
  [`AGENTS.md`](../AGENTS.md)'s said so, and the only place it was written down was
  the refusal it produces: a gate attempt on 2026-09-17 cost **34 reds** reading
  *the published binary ... is older than 7 source file(s), so this test would
  prove nothing about the code in the tree*. Around thirty arms drive the
  published NativeAOT binary, not the tree, and `PublishedSlice.EnsureFresh`
  refuses all of them together. The commands are the two that refusal names:
  `dotnet publish src/BrowserAI/BrowserAI.csproj -c Release -r win-x64
  --self-contained`, and the same shape over
  `src/BrowserAI.App/BrowserAI.App.csproj`. *Corrected 2026-10-08 by addition,
  D7 a: one command since the one executable, the first; the configuration app
  is a library linked into it.* **A release publish does not do it**
  -- `build/New-Release.ps1` stages into `artifacts\publish-<exe stem>` and never
  writes `src\<project>\bin\`. The early signal is
  [the `publish freshness` row](#the-run-states-the-publish-freshness-it-established),
  which reads `STALE` and names the newest input; the thirty refusals are the
  late one.

  ⚠️ **AND IT IS NOT ONLY `src/`: A PAYLOAD REBUILD OBSOLETES THE SLICE TOO --
  *added 2026-09-22 by addition, and the bullet above says `src/` twice and means
  it literally*.** `PublishedSlice.EnsureFresh` counts
  `build/payload/package-lock.json` among its inputs, so
  `build/Build-Payload.ps1` -- which deletes and re-resolves that lock on every
  run -- leaves the published binaries older than something that went into them,
  exactly as a source edit would. **Measured 2026-09-22 on the release gate's own
  pre-flight run: 47 reds**, every one of them
  *the published binary at '...\BrowserAI.Server.exe' is older than 1 source
  file(s) ... build\payload\package-lock.json*, on a tree whose `src/` nobody had
  touched since the previous publish. **Re-publish BOTH slices after a payload
  rebuild**, with the same two commands, and note the ORDER a release runs in:
  [item 1](RELEASING.md#1-everything-re-resolved-to-latest-and-green) re-resolves
  the payload and [item 8](RELEASING.md#8-run-everything) runs the suite, so the
  rebuild always comes first and the re-publish is always owed.

  ⚠️ **AND A FILE THE BINARY COMPILES IN OBSOLETES IT AS WELL -- *added 2026-10-13 by
  addition, the maintainer's words verbatim: "147 b"*.** Since 2026-10-08 the one
  executable compiles in `CHANGELOG.md` for the What is new page and
  `upstream-snapshots/tools-list.json` and `tool-verdicts.json` for the tool list,
  and until 2026-10-13 none of them was an input of `PublishedSlice.EnsureFresh`, so an
  edit to one after a publish left every slice arm driving a binary that did not carry
  it, reading `FRESH`. The inputs now include every product project's
  `EmbeddedResource` items, read from copies of the project files the suite carries,
  so a later one is covered without a change here, and
  `CompiledInFilesTests.TheFreshnessCheckWatchesEveryFileAProductProjectCompilesIn`
  holds them to the projects. **Publish the slice again after a changelog edit**, which
  most changes make.
- **Nothing builds a contributor's pull request any more.** For a public
  repository that is the real cost of the removal: 54% of this project's
  enforcement is a test or a release-phase check, and a pull request can now break
  any of it with nothing to say so before somebody pulls it and runs the suite.

⚠️ **`BROWSERAI_EXPECTED_ABSENT` still exists and nothing sets it.** *Corrected
2026-08-20 (previously "`build.yml`'s test step sets `BROWSERAI_EXPECTED_ABSENT:
PackagedRelease,ClientCommandLine`", added 2026-08-19).* The workflow was the
variable's only consumer anywhere in the repository, so with CI gone the live arm
`SuiteCoverageTests.EveryAbsentCapabilityIsOneThisRunsEnvironmentDeclared` asserts
nothing on every run -- which is *correct, not broken*: an unset variable
declares nothing, which is what a developer machine has always done. The
reconciliation itself is still held by
`SuiteCoverageTests.TheExpectedAbsentDeclarationIsReconciledAgainstWhatIsAbsent`,
which is pure and in-process and unaffected. **The third arm was deleted,
not re-pointed.** `TheWorkflowStillDeclaresWhatItExpectsToBeAbsent` read
`build.yml`, scoped to the step that ran the suite, and its positive control --
*this really is the step that runs the suite* -- is the thing a re-pointed version
could not have: a scan for "any pipeline definition that runs the suite without
declaring the pin" passes over an empty directory, over a typo in its own path and
over a pipeline shape it does not recognise, indistinguishably. Restoring it
against whatever runs the suite next is part of
[the TODO item](../TODO.md#continuous-integration).

**What a capability skip means, kept because it did not depend on CI.** *Settled
2026-08-18, because a green build reporting skips reads like a rule being broken
and is not.* [The house rule](../AGENTS.md) -- *no skipped, quarantined or
conditionally-ignored test in the tree* -- is about the **tree**, and
`HouseRuleTests.NoTestInTheTreeIsSkipped` enforces exactly that: no `[Skip]`
attribute anywhere. A capability skip is a different thing. It is decided at run
time, it names the capability, the path to restore it and the switch that makes it
fatal, and it is reported as **skipped, not passed** so the run's summary
cannot be mistaken for a healthy one. That is the gate working. **Zero skipped is
a release requirement**: [release checklist item 8](RELEASING.md#the-release-gate)
demands it, and it is met by cutting from a machine that has every capability
present. ⚠️ **Two of those capabilities are produced by the release
script and by nothing else** -- the packed `.nupkg`, and, since 2026-09-15, the
real `Setup.exe` the installer arm runs twice over one install root -- so *every
capability present* means **pack first, then run the gate**. The installer
capability has one more way of being absent, and it is a refusal, not a
gap: it reads ABSENT when this machine already has an Add/Remove entry for the
pack id, because installing under `--installto` would repoint that entry at a
scratch directory and the uninstall that follows would delete it. *Previously this paragraph also recorded that a GitHub runner skipped
exactly 4 -- `EveryNoticeIsInsideThePackedRelease` for the missing packed `.nupkg`,
and `TheClientIsLocatedByFileNameAndNeverAsAShim`,
`TheClientStillSaysWhatTheExitCodesCannot` and
`TheRealClientRegistersBrowserAiAtUserScopeAndNothingElseIsTouched` for the missing
`claude.exe`. There is no runner to count on now; the number is kept here because
it is the only record of what a machine without those two capabilities reports.*

**A red `UpstreamReviewTests` means upstream moved and nobody reviewed it.** That
is [the marker gate](#the-upstream-review-gate) working, not a stale file.
Adopting a moved version is what needs the review. Lock-file drift is now reported
by [release checklist item 1](RELEASING.md#1-everything-re-resolved-to-latest-and-green)
alone -- with `--exit-code` on both diffs, which is stricter than the `git diff` the
workflow ran into a job summary.

## The release gate

**Lives in [`RELEASING.md`](RELEASING.md#the-release-gate)**, beside the
checklist that enforces it -- the six-step sequence of resolve, build, run
everything, green-or-stop, the maintainer decides, cut it. This heading is kept so
every link into it still resolves.
