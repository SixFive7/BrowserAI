<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# Testing

This page says how to run the tests, how to read what a run says, and how to write a test that fits in.

There is one test project, `tests/BrowserAI.Tests`, with TUnit. It tests the code from inside, and it also drives the published `BrowserAI.exe` with real browsers, real AI apps and a real installer. That is why the whole suite needs a developer's PC, and there is no hosted build that runs it.

Why so much of it uses the real thing: Playwright's server can look healthy when it is not. With a wrong path to the browser it starts, lists its tools and answers a call with a success that has `isError: true` inside. Only a real page that really opens shows that it works.

## How to run the suite

The clone has to lie [outside your user profile](build.md#what-you-need).

**Publish first**, also after a commit. [When to publish again](build.md#when-to-publish-again) lists what makes the published program too old:

```powershell
dotnet publish src/BrowserAI/BrowserAI.csproj -c Release -r win-x64 --self-contained
```

Then run the suite once from each shell, one after the other, with the script that is made for it. From PowerShell:

```powershell
Start-Process pwsh -WindowStyle Hidden -ArgumentList '-NoProfile','-File','build/Invoke-OrdinaryGate.ps1' -RedirectStandardOutput .work/suite/ord-ps-1-driver.log
```

And from Git Bash:

```bash
nohup bash build/invoke-ordinary-gate.sh > .work/suite/ord-bash-1-driver.log 2>&1 </dev/null &
```

The folder `.work/suite` has to exist. Both take a tag to name their logs with: `-Tag <name>`, and in Git Bash the first argument.

- **Look into the driver's log for the line with `starting`** before you start to wait. Then wait for the last line, `ORDINARY-PS-DONE` or `ORDINARY-BASH-DONE`: the run ended without a failure and left nothing behind. `FAILED` means that a test failed or that the run wrote nothing about itself. `ABORTED` or `REFUSED` means that the tests did not run, or that something was left behind. There can be more than one such line, and the lines above them say what happened.
- **The run itself is in `.work/suite/<tag>.log`**, with the counts, every failure, and at the end what the run says about itself.
- A run takes ten to twenty-five minutes, depending on what else the PC does.

One run from each shell is enough for ordinary work. A release takes three from each, with the two scripts that [Making a release](RELEASING.md#5-test-six-times) names.

### Why it runs apart from you and into a file

A test can leave a program running that still holds the output of the command that started the run. When you read that output through a pipe, the end never comes, and a time limit does not help. A file has no such problem. It also keeps what a run said when the run was stopped halfway.

### Why both shells

Windows accepts `C:\` and `c:\` for the same folder, and programs hand over both. PowerShell's script gives the tests the path with a capital, the one of Git Bash with a small letter. A comparison of two paths that forgets this is right in one run and wrong in the other. For the same reason the two scripts stay two: one script for both shells would test one spelling twice.

### What the scripts do around the run

1. They take the installer lock, `.work/installer.lock`, with `build/InstallerLock.ps1`. The tests really install a test copy of BrowserAI for the current user, and only one run on the PC can do that at a time. The second waits up to thirty minutes. The empty file `.work/installer.lock.guard` beside it stays: it lets one of two runs at a time look at the lock and take it.
2. They look at what the PC holds, with `build/Get-ClearanceSnapshot.ps1`, and stop when something of an earlier test is still there, or when they could not look. The log gives the command that removes it. For a program that still runs from the folder of the tests, `build/Get-ScratchProcesses.ps1` finds it and prints the command that ends it.
3. They pack the test copy of the installer from what you published.
4. They remove what the last run wrote about itself, so that it cannot be taken for this run's.
5. After the run they copy the folders of failed tests, look at the PC again and compare. They do so after a red run as well.

### Two runs at the same time disturb each other

Both use the same data folder and the same list of sessions, and the search for stray browsers covers the whole PC. A worktree of its own does not change that. Nor does `BROWSERAI_ROOT`: only the test copy of the installer reads it. Agree who runs when.

### One test, or a few

While you work, run the test program itself with a filter:

```powershell
dotnet build BrowserAI.slnx
tests/BrowserAI.Tests/bin/Debug/net11.0-windows/BrowserAI.Tests.exe --treenode-filter '/*/*/ChangelogTests/*'
```

The four parts are assembly, namespace, class and test. **A filter can quietly choose the wrong tests.** The sign `|` means "or" only inside one part: `/*/*/(ATests|BTests)/*` takes both classes. Two whole paths with `|` between them run everything, or the first class only, and still report a success. Always quote the filter, and look at the count.

A filtered run proves nothing about the rest. Only a full run from both shells is a reason to say that something works.

### What a run reads from the environment

The four scripts set what they need. The rest is for you, or for a test.

| Variable | Set by | What it does |
|---|---|---|
| `BROWSERAI_RELEASE_RUN` | The two scripts of a release | With `1`, a test that would be skipped fails, and so does a run with a filter or outside a release |
| `BROWSERAI_DRIVE_CASE` | All four scripts | `upper` or `lower`: how the script spelled the drive letter. The run is red when it got the other spelling |
| `BROWSERAI_INSTALLER_LOCK_HELD` | All four scripts | Says that the script holds the installer lock, so that the run does not wait for it |
| `BROWSERAI_FIRST_RUN_CACHE` | You | With `off`, the test of a first start downloads its browser, whatever the cache holds |
| `BROWSERAI_RELEASE_PACKAGE`, `BROWSERAI_RELEASE_FEED` | You | A packed `.nupkg`, or a folder with an installer and its feed, to test in place of those in `Releases` |
| `BROWSERAI_EXPECTED_ABSENT` | Nobody today | What this PC cannot have, or `none`. Anything else that is missing then fails the run |
| `BROWSERAI_FILTER_PROBE`, `BROWSERAI_SCRATCH_RECLAIM_PROBE`, `BROWSERAI_SUITE_WINDOW_PLANT`, `BROWSERAI_TOOL_LIST_PLANT` | A test, for a second test program that it starts | Tells that second program what to do or to write down. Do not set one yourself |

## What a run needs

The run looks up what the PC has and lists it. When something is missing, the tests that need it are skipped, with a message that says how to get it.

| Name in the list | What it is | How to get it |
|---|---|---|
| `published slice` | The published program, called the slice in the code | The `dotnet publish` above |
| `repository payload` | Node and Playwright in `payload/` | `pwsh -File build/Build-Payload.ps1` |
| `Chromium`, `Firefox` | The browsers in `%LocalAppData%\BrowserAI` | Open a session in BrowserAI with that browser. It downloads what is missing |
| `packed release`, `release installer` | The test copy of the installer | `pwsh -File build/New-Release.ps1 -TestPackOnly`. The run scripts do this |
| `shipping release` | The real package in `Releases` | `pwsh -File build/New-Release.ps1`, on a tagged commit |
| `client CLI`, `Codex CLI` | Claude Code and Codex, as BrowserAI itself finds them | Install them. The tests give them empty settings folders and never touch yours |
| `git` | git, in a real checkout | A clone, not an unpacked archive |

`PARTIAL` in that list means that something is there and broken. That fails every run, because a broken install is not a missing one. `UNKNOWN`, for one of the AI apps, fails every run too.

**A skip is a test that did not run.** Always read the number of skipped tests. A release run turns each of them into a failure. Never write `[Skip]` on a test: `HouseRuleTests.NoTestInTheTreeIsSkipped` refuses it. A test that needs something from the table asks for it with one of the `Require` methods of `SuiteEnvironment`.

The tests of the installer are also skipped while Windows' list of apps still has a test copy, `BrowserAI.app.test`, whose folder exists or is not named. An entry of a run that was stopped is removed by itself. Of any other, look first whose it is: the row gives the command that removes it.

## What a run says about itself

Every run writes a block about itself to `.work/suite-coverage.txt`, and the scripts put it at the end of the run's log. Read it before you read the failures: it can explain all of them at once.

| Row | Good | What the other words mean |
|---|---|---|
| The names of the table above | `PRESENT` | See there |
| `publish freshness` | `FRESH` | `STALE`: the published program is older than the code. Publish and run again. Every test that drives it is red until then |
| `release run` | `no` for ordinary work | `YES`: nothing may be skipped or filtered |
| `release cut` | `NOT A CUT` for ordinary work | `THE CUT`: everything belongs to one release, which a release run demands |
| `filter` | `FULL RUN` | `FILTERED`: only a part ran. `UNREAD`, `DISAGREED`: the run cannot tell |
| `drive letter` | `UPPER` or `LOWER` | The spelling that the run got. When it is not the one its script declared, the run is red |
| `first-run bytes` | `CDN` or `CACHED` | Whether the test of a first start really downloaded a browser. It does so at most once an hour, and always in a release run |
| `foreground lock` | `CAN SEE` | `BLIND`, `IF IDLE`: a setting of this Windows keeps the run from seeing a browser that takes the keyboard. See [What can still go wrong](HAZARDS.md#building-and-testing) |
| `commit charge` | `HEALTHY` | `TIGHT`, `CRITICAL`: Windows was almost out of memory. Repeat a failure about time on a quiet PC before you believe it |
| `windows` | `CLEAN` | `SHOWN`: a test put a window on the screen. `UNWATCH`: nobody could look. Both fail the run, with exit code 10 |
| `firefox safe mode` | `CLEAN` | `SAFE`: a Firefox started in safe mode, which stalls it for minutes. That fails the run |
| `installer lock` | `HELD` by the script, or `TAKEN` by the run itself | `WAITED`: another run kept it too long, so the tests of the installer were skipped |
| `ended trees` | a number | How long programs took to be gone after their test ended them. Only for reading |

`expected absent` says whether the PC declared in `BROWSERAI_EXPECTED_ABSENT` what it cannot have. Nothing sets that today.

### When a test is red

- Read the failure, then the block above, and then the folder of the test. Some tests move their folder to `.work/kept` when they fail, and the script copies it to `.work/suite/<tag>-kept`.
- **A test that is red once in many runs is red.** Find what it waited for or what it shared. Run it again to learn more, not to get a green one.
- Never make it green by a longer number, a second try, or a weaker claim. When the claim itself was wrong, say in the change why.
- Look for another run on the PC when a browser disappeared or a folder was swept away.

A run begins by clearing up after runs that were stopped. It ends programs that it can prove an earlier run started, by process id and start time, and it deletes `.work/test-scratch`. So copy anything you want to keep out of there.

## How the tests are built

| Kind | What is real | What it is for |
|---|---|---|
| One part | Only the class | Rules, texts, reading and writing files |
| A few parts together | Everything of ours, in the test's own process, with doubles at the edge | Sessions, the background, the relay, updates, BrowserAI's own page |
| The published program | `BrowserAI.exe` with Playwright behind it | Protocol, start and end, two conversations at once |
| A real browser | Chromium or Firefox too, without a window | Opening pages, downloads, tabs that come back, how a browser ends |
| The installer | The test copy, installed, updated and removed | Installing, updating, setting up AI apps |
| The repository as text | The files | House rules, links, lists that must agree with the code |

The classes below are in `tests/BrowserAI.Tests/Harness`. Look there before you write something new.

### The fake browser server

`FakePlaywrightChild` stands in for Playwright's server. It speaks the protocol over a pipe in memory, so a test with it needs no Node and no browser. Its tool list has two short tools of its own. A test that needs the real list hands in `upstream-snapshots/tools-list.json`.

`McpTestHarness.ThroughTheProxyAsync` puts the client of the test, BrowserAI and that fake in one row:

```csharp
await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
    child.Tools["browser_navigate"] = new FakeToolBehaviour
    {
        ErrorCode = -32000,
        ErrorMessage = "the fake child refused this navigation",
    });
```

- `FakeToolBehaviour` says what a tool does: a literal answer (`RawResult`), an error, an answer that waits (`HoldUntil`), progress in between, a file that it writes, or an end without an answer (`DieWithoutAnswering`).
- The client is `RawPipeClient`. It keeps the bytes as they came, because the promise of BrowserAI is that Playwright's answers arrive unchanged, and a library would hide a change.
- `rig.Child` tells what reached the fake: `ToolCallsReceived`, `MethodsReceived` and `FramesReceived`.
- Always dispose the harness with `await using`. It ends the parts in the one order that does not hang.

A fake proves what BrowserAI does with an answer. It never proves what Playwright answers. That takes a test with the real server.

### The other stand-ins

| Class | What it gives you |
|---|---|
| `RawStdioClient` | An AI app that starts the published program and talks to it. It gives each test a background of its own, on a pipe name of its own, so nothing reaches the BrowserAI that you use |
| `SliceRun` | One shared run of the published program with a real browser, for tests that only read what it did |
| `RelayRig`, `BackgroundServerRig`, `SessionHostRig` | The relay, the background and its sessions, inside the test |
| `BackgroundUpdateRig`, `PageRig` | The update and BrowserAI's own page, inside the test |
| `ManualClock` | A clock that only the test moves. Minutes of waiting pass in no time |
| `FakeRegisterAi` | RegisterAI, with the entries of the AI apps in memory |
| `ScratchHomes` | Empty settings folders for real AI apps |
| `ScriptedModel`, `ClientRun` | A real Claude Code or Codex, with a model whose answers the test writes |
| `ScratchDirectory` | A folder that is removed afterwards, also when it holds links |
| `KeptOnRed` | Keeps that folder when the test fails |
| `PrivateDesktop` | A desktop that nobody sees, for a program that shows a window |
| `JobObjectScope`, `EndedTree` | Programs that surely end with the test |
| `CapturingLoggerProvider`, `ProcessLogRecords` | What the program wrote to its log |

`tests/BrowserAI.TestProbe` is a small program that plays the part of another process: it holds a lock, ends in some way, or keeps an output open.

## What a good test looks like here

- **It has been red.** Write it, watch it fail for the reason that you expect, and then make the change. A test that was never red can be one that cannot fail.
- **Its name is a sentence** that says what holds: `AStatementThatWaitsInTheStoreHoldsNoOtherCallerOfTheSession`.
- **It asks at the outside where it can**: what an AI app receives, what is on the disk, which program still runs. Such a test survives a rewrite.
- **It waits for something that happens**, and never for a time that ought to be enough. The hang limits of `TestDefaults` are there for when it never comes. They are minutes long, because many tests run at once and a busy PC makes everything slow.
- **It claims nothing about speed.** "Done within two seconds" is a test of the PC. `HouseRuleTests.NoAssertionBoundsAMeasuredDurationWithANumberItInvented` refuses a number like that.
- **A search that finds nothing has a control.** When a test says that no file contains something, it also shows that the same search finds it in a text where it does stand.
- **It leaves nothing behind and touches nothing of yours**: no window, no Windows notification, no settings of a real AI app, no program that it finds by name. It ends only what it started.
- **It never blocks a thread**, and reads and writes files asynchronously, as the program does. The build refuses the calls that do.
- **It awaits every assertion**: `await Assert.That(actual).IsEqualTo(expected)`. Without `await` it checks nothing, and the build refuses that too.

TUnit is the only test library. FluentAssertions needs a paid licence, and `Microsoft.NET.Test.Sdk` does not go together with TUnit. `ForbiddenDependencyTests` holds both.

There are no tests for how Windows draws a notification, for a real VS Code, or for the browser that a person uses every day. Look at those yourself when you change something there.

## Tests that run alone

The tests run beside each other. TUnit starts at most twice as many at once as the PC has processors, and `--maximum-parallel-tests` or `TUNIT_MAX_PARALLEL_TESTS` changes that. A test that only waits holds a place too. One that cannot stand another beside it says so:

| Attribute | What it does | When |
|---|---|---|
| `[NotInParallel]` | Nothing else runs beside it. Such tests come one by one, after all the others | The test changes something of the whole process or the whole PC |
| `[NotInParallel("stray-sweep")]` | Only the tests with the same word stay away | A few tests share one thing |

- **Alone** run the installer's tests (`RealInstallerTests`), those that set up AI apps (`RegistrationTests` and single tests beside it), `InheritedEnvironmentTests`, the overload in `SaturationTests`, and one test of `StraySweepTests`.
- **Apart from each other** run the tests with `stray-sweep`, those of `LowPriorityTests`, and those of `BackgroundProcessTests`.
- **A file whose tests change an environment variable** has the attribute without a word on every test. Each program that any other test starts inherits that variable, and a word cannot keep those away. `HouseRuleTests.EveryArmInAFileThatOverridesTheEnvironmentRunsBesideNothing` checks it.

Use neither to cure a test that fails now and then. Find what it shares.

## The upstream-review gate

`dotnet build BrowserAI.slnx` makes the four files in `upstream-snapshots/` again from the Playwright in `payload/` and compares them with the committed ones. A difference stops the build. Without a `payload` it says that nothing was compared, and goes on.

Publishing the program alone does not compare. When the two differ, the publish succeeds and every session of that program refuses to open, so build after each new payload.

The tests add three things:

| Tests | Red when |
|---|---|
| `UpstreamReviewTests` | The build took another version of a dependency than `upstream-review.json` says somebody read |
| `UpstreamSnapshotTests` | A snapshot does not match, or is not explained in that file |
| `ToolVerdictTests` | Playwright has a tool for which `tool-verdicts.json` has no verdict, or the other way round |

None of them can see whether somebody really read it. So such a red is a review that still has to be done, and [Taking a new version of an upstream](UPSTREAM-REVIEW.md) is how. Do not edit the files to get a green run. Claude Code is reminded of that by a hook, `.claude/hooks/upstream-review-gate.ps1`. The other hook there, `process-identity-reminder.ps1`, points it to the rules for finding a process when it edits a C# file in a folder `Interop` or `Sessions`.

## The rules that `HouseRuleTests` holds

Most of them stand in [the rules for working here](../AGENTS.md#rules-that-the-build-and-the-tests-hold). These do not, because you meet them in one place only:

| Test | What it holds |
|---|---|
| `TheScannedCorpusIsExactlyWhatGitSaysTheRepositoryHolds` | The rules about text read every file that is in git, and no source or page that is not |
| `NoTextFileInTheTreeCarriesAControlByte` | No text file has a control character that nobody sees |
| `NoCommentCarriesTheResidueOfTheScriptThatWroteIt` | No comment has a leftover of the script that wrote it, such as a `%s` that was never filled in |
| `EveryHookScriptIsAsciiWithNoByteOrderMark` | The scripts in `.claude/hooks` are plain ASCII, because Windows PowerShell 5 runs them and reads anything else wrongly |
| `NoTestRaisesARealToast` | No test shows a Windows notification |
| `EveryNativeDeclarationIsWhereTheUnsafeCodeIsLookedFor` | A call into Windows is declared in a folder `Interop`, and one into SQLite in `Storage\Sqlite.cs` |
| `NoPollReadsARecordTheProductMovesIntoPlaceExceptThroughItsOwnReader` | A test that waits for a file which BrowserAI replaces reads it with BrowserAI's own reader. A bare read can meet the moment of the move and fail |
| `TheSessionGuardsTwoLoadBearingLiteralsAreTheOnesItIsWrittenWith` | The two ways of opening `browserai.lock` that keep two BrowserAIs out of one session |
| `ThePrefixIsDerivedInOnePlaceAndTheRestOfTheTreeAsksForIt` | Whether a path lies in a folder is decided in `CanonicalPath` only |
| `NoIndexWalkFiltersBySubtreeAfterFollowingTheEntry` | A search in one folder does not open the sessions of other folders first |
| `TheThreeWholeMachineIndexReadersStillTakeTheWholeMachineRead` | The three readers that need every session on the PC do read them all |

## The texts that a model reads

AI apps cut long texts without a word. `ModelSurfaceTests.EveryModelFacingStringFitsTheClientsSilentTruncationBudget` asks the published program for its instructions, tools and parameters, and fails when one of them has more than 2,048 characters. Every run writes the lengths to `.work/description-budget.txt`.

---

[All of internals](README.md)
