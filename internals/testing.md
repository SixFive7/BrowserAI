<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# Testing

This page says how to run the tests, how to read what a run says, and how to write a test that fits in.

There is one test project, `tests/BrowserAI.Tests`, with TUnit. It tests the code from inside, and it also drives the published `BrowserAI.exe` with real browsers, real AI apps and a real installer. That is why the whole suite needs a developer's PC, and there is no hosted build that runs it.

Why so much of it uses the real thing: the browser server can look healthy when it is not. With a wrong path to the browser it starts, lists its tools and answers a call with a success that has `isError: true` inside. Only a real page that really opens shows that it works.

## How to run the suite

The clone has to lie [outside your user profile](getting-started.md#what-you-need).

**Put the payload together first**, in a new clone or worktree. The publish takes it along, and a program that was published without one starts no browser. `-FromLock` takes the versions that this commit records:

```powershell
pwsh -File build/payload/Build-Payload.ps1 -FromLock
```

**Then publish**, also after a commit. [When to publish again](getting-started.md#when-to-publish-again) lists what makes the published program too old:

```powershell
dotnet publish src/BrowserAI/BrowserAI.csproj -c Release -r win-x64 --self-contained
```

Then run the suite once from each shell, one after the other, with the script that is made for it. From PowerShell:

```powershell
$null = New-Item -ItemType Directory -Force .work/suite
Start-Process pwsh -WindowStyle Hidden -ArgumentList '-NoProfile','-File','build/test/Invoke-OrdinaryGate.ps1' -RedirectStandardOutput .work/suite/ord-ps-1-driver.log
```

And from Git Bash:

```bash
mkdir -p .work/suite
nohup bash build/test/invoke-ordinary-gate.sh > .work/suite/ord-bash-1-driver.log 2>&1 </dev/null &
```

Both take a tag to name their logs with: `-Tag <name>`, and in Git Bash the first argument.

- **Look into the driver's log for the line with `starting`** before you start to wait. Then wait for the last line, `ORDINARY-PS-DONE` or `ORDINARY-BASH-DONE`: the run ended without a failure and left nothing behind. `FAILED` means that a test failed or that the run left nothing about itself as a whole. `ABORTED` or `REFUSED` means that the tests did not run, or that something was left behind. There can be more than one such line, and the lines above them say what happened.
- **The run itself is in `.work/suite/<tag>.log`**, with the counts, every failure, and at the end what the run says about itself.
- A run takes ten to twenty-five minutes, depending on what else the PC does.

One run from each shell is enough for ordinary work. A release takes three from each, with the two scripts that [Making a release](releasing.md#5-test-six-times) names.

### Why it runs apart from you and into a file

A test can leave a program running that still holds the output of the command that started the run. When you read that output through a pipe, the end never comes, and a time limit does not help. A file has no such problem. It also keeps what a run said when the run was stopped halfway.

### Why both shells

Windows accepts `C:\` and `c:\` for the same folder, and programs hand over both. PowerShell's script gives the tests the path with a capital, the one of Git Bash with a small letter. A comparison of two paths that forgets this is right in one run and wrong in the other. For the same reason the two scripts stay two: one script for both shells would test one spelling twice.

### What the scripts do around the run

1. They take the installer lock, `.work/installer.lock`, with `build/test/InstallerLock.ps1`. The tests really install a test copy of BrowserAI for the current user, and only one run on the PC can do that at a time. The second waits up to thirty minutes. The empty file `.work/installer.lock.guard` beside it stays: it lets one of two runs at a time look at the lock and take it.
2. They look at what the PC holds, with `build/test/Get-ClearanceSnapshot.ps1`, and stop when something of an earlier test is still there, or when they could not look. The log gives the command that removes what is still there. A settings file of an AI app that is there and cannot be read counts as not having looked: the log names the file and what is wrong with it. For a program that still runs from the folder of the tests, `build/test/Get-ScratchProcesses.ps1` finds it and prints the command that ends it.
3. They pack the test copy of the installer from what you published.
4. They remove what the last run wrote about itself, so that it cannot be taken for this run's.
5. After the run they copy the folders of failed tests, look at the PC again and compare. They do so after a red run as well.

### Two runs at the same time disturb each other

Both use the same data folder and the same list of sessions, and the search for stray browsers covers the whole PC. A worktree of its own does not change that. Nor does `BROWSERAI_ROOT`: only the test copy of the installer reads it. Agree who runs when.

### While you work: the quick check

```powershell
pwsh -NoProfile -File build/test/Invoke-QuickCheck.ps1
```

It compiles the tests and runs every one that needs nothing but that, in 2 to 3 minutes when the PC is not full. Then it reads from git what you changed, and names the groups of tests that your change asks for as well. `-Owed` runs those too, and publishes the program first when it is older than the code. `-Plan` only names them.

| Group | Its tests need |
|---|---|
| no mark | Nothing but the compiled tests. The quick check always runs these |
| `Program` | The published program |
| `Browser` | A real Chromium or Firefox |
| `Scripts` | A PowerShell, Git Bash, compiler or packer of their own, or a packed installer |
| `Installed` | The test copy of the installer, or a real AI app. Only a full run has these |
| `Long` | Nothing, but they take long, and a short test of the same thing stands beside them. Only a full run has these |

- **It proves only what it ran**, and says so in its last line. A push and a release need the full run from both shells.
- It takes no installer lock, and it compiles and works in folders of its own: `bin/Quick` and `.work/quick-scratch`. So it can run beside a full run, though both get slower. With `-Owed` it may publish, so wait with that until the full run is over.
- Its build leaves out three slow analyzer rules, CA2000, CA5390 and CA5403. Every other build has them.
- The mark stands under `[Test]`: `[Property("Ring", "Program")]`. You need not remember it. `SuiteEnvironment` fails a test that asks for something its mark does not allow, in every run, and the message has the line to write. A test without a mark is a quick one, so a new test never falls out of every run.
- Which part of the code asks for which group stands in a table in the script. A file that no line of it knows asks for all of them. A test file asks for the groups of its own tests, and of the tests in other files that use something of it. A file in `Harness` that no other file there uses asks for the groups of the tests that use it.

### One test, or a few

Run the test program itself with a filter:

```powershell
dotnet build BrowserAI.slnx
tests/BrowserAI.Tests/bin/Debug/net11.0-windows/BrowserAI.Tests.exe --treenode-filter '/*/*/ChangelogTests/*'
```

The four parts are assembly, namespace, class and test. A group is chosen behind the last: `/*/*/*/*[Ring=Program]`. **A filter can quietly choose the wrong tests.** The sign `|` means "or" only inside one part: `/*/*/(ATests|BTests)/*` takes both classes. Two whole paths with `|` between them run everything, or the first class only, and still report a success. Always quote the filter, and look at the count.

A filtered run proves nothing about the rest. Only a full run from both shells is a reason to say that something works.

### What a run reads from the environment

The four scripts set what they need. The rest is for you, or for a test.

| Variable | Set by | What it does |
|---|---|---|
| `BROWSERAI_RELEASE_RUN` | The two scripts of a release | With `1`, a test that would be skipped fails, and so does a run with a filter or outside a release |
| `BROWSERAI_DRIVE_CASE` | All four scripts | `upper` or `lower`: how the script spelled the drive letter. The run is red when it got the other spelling |
| `BROWSERAI_INSTALLER_LOCK_HELD` | All four scripts | Says that the script holds the installer lock, so that the run does not wait for it |
| `BROWSERAI_QUICK_CHECK` | [The quick check](#while-you-work-the-quick-check) | The groups that the run has, such as `Quick,Program`, or `1` for a run that names none. It takes no installer lock and does not look at what the PC holds. It fails when it has no filter, when its filter gave it other tests than those groups have, or when it is a release run too |
| `BROWSERAI_FIRST_RUN_CACHE` | You | With `off`, the test of a first start downloads its browser, whatever the cache holds |
| `BROWSERAI_RELEASE_PACKAGE`, `BROWSERAI_RELEASE_FEED` | You | A packed `.nupkg`, or a folder with an installer and its feed, to test in place of those in `Releases`. The two scripts of a release refuse to start with one of them, because they count their runs for the package in `Releases` |
| `BROWSERAI_EXPECTED_ABSENT` | Nobody today | What this PC cannot have, or `none`. Anything else that is missing then fails the run |
| `BROWSERAI_FILTER_PROBE`, `BROWSERAI_SCRATCH_RECLAIM_PROBE`, `BROWSERAI_SUITE_WINDOW_PLANT`, `BROWSERAI_TOOL_LIST_PLANT` | A test, for a second test program that it starts | Tells that second program what to do or to write down. Do not set one yourself |

## What a run needs

The run looks up what the PC has and lists it. When something is missing, the tests that need it are skipped, with a message that says how to get it.

| Name in the list | What it is | How to get it |
|---|---|---|
| `published slice` | The published program, called the slice in the code | The `dotnet publish` above |
| `repository payload` | Node and Playwright in `payload/` | `pwsh -File build/payload/Build-Payload.ps1 -FromLock` |
| `Chromium`, `Firefox` | The browsers in `%LocalAppData%\BrowserAI` | Open a session in BrowserAI with that browser. It downloads what is missing, but it looks at the markers alone. When only its program is missing, close every session and call `browserai_reinstall_browser` for it instead |
| `packed release`, `release installer` | The test copy of the installer | `pwsh -File build/release/New-Release.ps1 -TestPackOnly`. The run scripts do this |
| `shipping release` | The real package in `Releases` | `pwsh -File build/release/New-Release.ps1`, on a tagged commit |
| `client CLI`, `Codex CLI` | Claude Code and Codex, as BrowserAI itself finds them | Install them. The tests give them empty settings folders and never touch yours |
| `git` | git, in a real checkout | A clone, not an unpacked archive |

`PARTIAL` in that list means that something is there and broken. That fails every run, because a broken install is not a missing one. `UNKNOWN`, for one of the AI apps, fails every run too.

**A skip is a test that did not run.** Always read the number of skipped tests. A release run turns each of them into a failure. Never write `[Skip]` on a test: `HouseRuleTests.NoTestInTheTreeIsSkipped` refuses it. A test that needs something from the table asks for it with one of the `Require` methods of `SuiteEnvironment`.

The tests of the installer are also skipped while Windows' list of apps still has a test copy, `BrowserAI.app.test`, whose folder exists or is not named. The run scripts look at that list before a run and stop when it has one. Their log gives the command that removes the entry, and says what to look at first. A run of the test program itself removes the entry of a run that was stopped.

## What a run says about itself

Every run writes a block about itself to `.work/suite-coverage.txt`, and the scripts put it at the end of the run's log. Read it before you read the failures: it can explain all of them at once.

| Row | Good | What the other words mean |
|---|---|---|
| The names of the table above | `PRESENT` | See there |
| `publish freshness` | `FRESH` | `STALE`: a file that the published program was made from has changed since. Publish and run again. Every test that drives it is red until then. A release run also asks that the program has the version of its commit |
| `test cases` | a number | How many cases the run had, and how many ran at once. A full run is red when they are not [the ones on the list](#the-list-of-tests) |
| `release run` | `no` for ordinary work | `YES`: nothing may be skipped or filtered |
| `release cut` | `NOT A CUT` for ordinary work | `THE CUT`: everything belongs to one release, which a release run demands |
| `filter` | `FULL RUN` | `FILTERED`: only a part ran. `UNREAD`, `DISAGREED`: the run cannot tell |
| `drive letter` | `UPPER` or `LOWER` | The spelling that the run got. When it is not the one its script declared, the run is red |
| `first-run bytes` | `CDN` or `CACHED` | Whether the test of a first start really downloaded a browser. It does so at most once an hour, and always in a release run |
| `foreground lock` | `CAN SEE` | `BLIND`, `IF IDLE`: a setting of this Windows keeps the run from seeing a browser that takes the keyboard. See [What can still go wrong](hazards.md#building-and-testing) |
| `commit charge` | `HEALTHY` | `TIGHT`, `CRITICAL`: Windows was almost out of memory. Repeat a failure about time on a quiet PC before you believe it |
| `windows` | `CLEAN` | `SHOWN`: a test put a window on the screen. `UNWATCH`: nobody could look. Both fail the run, with exit code 10 |
| `firefox safe mode` | `CLEAN` | `SAFE`: a Firefox started in safe mode, which stalls it for minutes. That fails the run |
| `installer lock` | `HELD` by the script, or `TAKEN` by the run itself | `WAITED`: another run kept it too long, so the tests of the installer were skipped |
| `ended trees` | a number | How long programs took to be gone after their test ended them. Only for reading |
| `asked again` | `nothing` | What the tests asked a second time because a limit of the program ran out, how often, and which limit. A user meets that limit too |
| `longest waits` | seconds | The five longest waits: what a test waited for, where in the code and in which test |
| `grew most` | seconds | The ten tests that took longer than in the best of the earlier full runs. How much slower the whole run was is left out first |
| `times kept` | a file name | The file in `.work/suite/times` with the times of this run. Only for reading. The row is not there when the run could not write one |

**No run is red because of `asked again`, `longest waits` and `grew most`.** A test is red for a wrong result, a missing one or a hang, and never because it was slow: that says as much about the PC as about the program. So the slowness is written down, and the scripts print these rows at the end of a green run as well. Read them after a change that could cost time. The times of each full run are in `.work/suite/times`.

`UNREAD` in any other row means that no test of the run asked for it, as in a quick check or a run with a filter.

`expected absent` says whether the PC declared in `BROWSERAI_EXPECTED_ABSENT` what it cannot have. Nothing sets that today.

### When a test is red

- Read the failure, then the block above, and then the folder of the test. Some tests move their folder to `.work/kept` when they fail, and the script copies it to `.work/suite/<tag>-kept`.
- **A test that is red once in many runs is red.** Find what it waited for or what it shared. Run it again to learn more, not to get a green one.
- Never make it green by a longer number, a second try, or a weaker claim. When the claim itself was wrong, say in the change why.
- Look for another run on the PC when a browser disappeared or a folder was swept away.

A run begins by clearing up after runs that were stopped. It ends programs that it can prove an earlier run started, by process id and start time, it takes away the drive letters that such a run left, and it deletes `.work/test-scratch`. So copy anything you want to keep out of there.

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

`FakePlaywrightChild` stands in for the browser server. It speaks the protocol over a pipe in memory, so a test with it needs no Node and no browser. Its tool list has two short tools of its own. A test that needs the real list hands in `upstream/snapshots/tools-list.json`.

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
- The test helpers of the MCP library are not used. They join one client to one server, and BrowserAI stands between two such links. They are written for xUnit and come in no package, so we would have to keep a copy up to date by hand.
- `rig.Child` tells what reached the fake: `ToolCallsReceived`, `MethodsReceived` and `FramesReceived`.
- Always write `await using`: disposing it ends the parts in the one order that does not hang.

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
| `PatientRegisterAi` | The real RegisterAI, with the suite's own time limits |
| `ScratchHomes` | Empty settings folders for real AI apps |
| `ScriptedModel`, `ClientRun` | A real Claude Code or Codex, with a model whose answers the test writes |
| `ScriptShell` | One PowerShell that stays, for tests that call a script of `build/`. Each call gets a session of its own in it |
| `PlainChromium` | One shared look from outside at a session's Chromium |
| `ScratchDirectory` | A folder that is removed afterwards, also when it holds links |
| `DestroyGuard` | Keeps every client here from asking for the deletion of a folder that is not in the scratch folders |
| `KeptOnRed` | Keeps that folder when the test fails, and renames a folder once no virus scanner has a file in it open |
| `TestFiles` | Copies and reads files, and opens one for the test alone once no virus scanner has it open |
| `PrivateDesktop` | A desktop that nobody sees, for a program that shows a window |
| `JobObjectScope`, `EndedTree` | Programs that surely end with the test |
| `OutputHolder` | A program that exits while a process it left behind holds its output open |
| `CapturingLoggerProvider`, `ProcessLogRecords` | What the program wrote to its log |
| `ToolCalls` | A call of a tool, with its answer or its text |
| `Waits` | A wait for a condition, up to the limit that finds a hang. One that ran out says what it waited for and where |
| `Patience` | The list of what was waited for and what was asked again. `Waits` and every other patient helper report to it with one call, and so does a loop of a test's own |
| `SuiteTimes` | The times of a full run, and the tests that grew most |
| `RigEnd` | Takes a rig apart, also when a failed assertion left a call that still waits on the test's `ManualClock` |

`tests/BrowserAI.TestProbe` is a small program that plays the part of another process: it holds a lock, ends in some way, or keeps an output open.

## What a good test looks like here

- **It has been red.** Write it, watch it fail for the reason that you expect, and then make the change. A test that was never red can be one that cannot fail.
- **Its name is a sentence** that says what holds: `AStatementThatWaitsInTheStoreHoldsNoOtherCallerOfTheSession`.
- **It asks at the outside where it can**: what an AI app receives, what is on the disk, which program still runs. Such a test survives a rewrite.
- **It waits for something that happens**, and never for a time that ought to be enough. The hang limits of `TestDefaults` are there for when it never comes. They are minutes long, because many tests run at once and a busy PC makes everything slow.
- **It claims nothing about speed.** "Done within two seconds" is a test of the PC. `HouseRuleTests.NoAssertionBoundsAMeasuredDurationWithANumberItInvented` refuses a number like that. Where speed is a promise, count what the program does on a `ManualClock`: reads, tries, requests.
- **A limit inside ends before the one around it**, and the failure says the reason of the inner one.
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

- **Alone** run the test in `RegistrationTests` that sets up the real AI apps and single tests beside it, `InheritedEnvironmentTests`, `HostEnvironmentTests`, the overload in `SaturationTests`, and one test of `StraySweepTests`.
- **Apart from each other** run the installer's tests (`RealInstallerTests` and the word `installer`), the tests with `stray-sweep`, those of `LowPriorityTests`, and those of `BackgroundProcessTests`.
- **A file whose tests change an environment variable** has the attribute without a word on every test. Each program that any other test starts inherits that variable, and a word cannot keep those away. `HouseRuleTests.EveryArmInAFileThatOverridesTheEnvironmentRunsBesideNothing` checks it.

Use neither to cure a test that fails now and then. Find what it shares.

## The list of tests

`tests/BrowserAI.Tests/cases.txt` has every test class with its number of cases, where each row of `[Arguments]` counts as one. A run fails when the suite has another number. So a test that disappears by accident, or loses half of its cases in a change, is noticed. Nothing else would tell: a run with one test less is as green as before. A test that is replaced by another in the same class is not noticed.

After you add or remove a test, the run is red once and writes the new list to `.work/suite-cases.txt`. Look at what differs, and copy it over the old one when that is what you meant.

## The upstream-review gate

A build makes the four files in `upstream/snapshots/` again from the Playwright in `payload/` when the payload or one of them has changed since the last comparison, or one is gone, and compares them with the committed ones. A difference stops the build. Without a payload it says that it did not compare.

A publish of the program alone compares as well, because every session of a program made from two that differ refuses to open.

The tests add three things:

| Tests | Red when |
|---|---|
| `UpstreamReviewTests` | The build took another version of a dependency than `upstream/upstream-review.json` says somebody read |
| `UpstreamSnapshotTests` | A snapshot does not match, or is not explained in that file |
| `ToolVerdictTests` | Playwright has a tool for which `tool-verdicts.json` has no verdict, or the other way round |

None of them can see whether somebody really read it. So such a red is a review that still has to be done, and [Taking a new version of an upstream](upstream-review.md) is how. Do not edit the files to get a green run. Claude Code is reminded of that by a hook, `.claude/hooks/upstream-review-gate.ps1`. The other hook there, `process-identity-reminder.ps1`, points it to the rules for finding a process when it edits a C# file in a folder `Interop` or `Sessions`.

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
