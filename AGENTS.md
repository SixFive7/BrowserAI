<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Working on BrowserAI

BrowserAI gives AI apps a real web browser on Windows. It is one program, `BrowserAI.exe`, written in C# and compiled ahead of time. Each AI conversation starts it as a relay; one background process for each user keeps the browser sessions and drives [Playwright's MCP server](https://github.com/microsoft/playwright-mcp), which comes with it.

This page holds the rules for working here, for people and for AI agents. The rest is one step away:

| You want | Go to |
|---|---|
| What BrowserAI does for its users | [`docs/README.md`](docs/README.md) |
| How the program is built up, and where to look for what | [`internals/architecture.md`](internals/architecture.md) |
| From a fresh clone to a program, a test run and an installer | [`internals/getting-started.md`](internals/getting-started.md) |
| Why something is the way it is | [`internals/decisions/`](internals/decisions/README.md) |
| What can still go wrong | [`internals/hazards.md`](internals/hazards.md) |
| Facts about Windows, the browsers, Playwright and the AI apps that the code relies on | [`internals/facts/README.md`](internals/facts/README.md) |
| How the tests are run and written | [`internals/testing.md`](internals/testing.md) |
| Making a release | [`internals/releasing.md`](internals/releasing.md) |
| Work that is decided and not done | [`TODO.md`](TODO.md) |

Four folders have rules of their own, in an `AGENTS.md` beside the code: [`Interop`](src/BrowserAI/Interop/AGENTS.md), [`Runtime`](src/BrowserAI/Runtime/AGENTS.md), [`Sessions`](src/BrowserAI/Sessions/AGENTS.md) and [`Storage`](src/BrowserAI/Storage/AGENTS.md). They hold for the folders of the same name in `src/BrowserAI.Core` and `src/BrowserAI.Page` too, and the `AGENTS.md` there says so. Read the one you work in first.

## Write what is true now

Comments, documents and rules say what is true now, and why.

- **No history.** No dates, no word on how it was before, no quotations, and not who decided. Git keeps the history. The tag `records-2026-12-29` holds the old records: reviews, raw measurements, drafts.
- **A comment gives the reason.** It says what the code cannot say: why it is done this way, and what breaks otherwise. When the code changes, the comment changes with it.
- **A fact about another program** names the version it was checked with (for an online service the month), what relies on it, and how to check it again. It stands on the page of that program in [`internals/facts/`](internals/facts/README.md).
- **A decision** keeps its reason, and what was not chosen when somebody would propose that again.
- **Plain words, short sentences.** Characters a person types: straight quotes, ordinary hyphens, three full stops. No stock phrases.
- **`docs/` is for users, `internals/` for builders.** A page under `docs/` does not link to `internals/`.

What changed for users goes into [`CHANGELOG.md`](CHANGELOG.md), in the same change as the code.

## Prefer a mechanism to a habit

When a rule can be a failing test, an analyzer or a compiler error, make it one. The rules in the next section are held that way. Do not weaken a test, suppress a warning or lower a severity to get something through: fix the code.

## Rules that the build and the tests hold

**The program**

| Rule | Held by |
|---|---|
| `stdout` is the line to the AI app. Nothing writes to it but `StdioChannel`: one stray character breaks the conversation. | [`src/BrowserAI/BannedSymbols.txt`](src/BrowserAI/BannedSymbols.txt) |
| A process is never ended because of its name. BrowserAI ends only what runs in a job object it made, or a process whose id, start time and path it checked. | [`build/BannedSymbols.txt`](build/BannedSymbols.txt), `NeverByImageNameTests` |
| Every process is started without a console window. | `HouseRuleTests.EveryProcessLaunchInTheTreeSuppressesTheConsoleWindow` |
| No thread is blocked: no `GetResult`, `Wait`, `Thread.Sleep` or `WaitForExit`, in the program and in the tests. A handle is awaited through `HandleWaits`, a named mutex is held through `MachineMutex.HoldAsync`. The few waits that stay have their reason beside them. | [`build/BannedSymbols.txt`](build/BannedSymbols.txt), `StarvedPoolTests` |
| Files are read and written asynchronously, because a disk can be slow. | [`build/BannedSymbols.txt`](build/BannedSymbols.txt), `HouseRuleTests.EveryFileStreamInTheTreeIsOpenedForAsynchronousIo` |
| The program lists, creates, deletes and renames files on one thread of its own, through `FileSystemThread`. | [`src/BrowserAI/BannedSymbols.txt`](src/BrowserAI/BannedSymbols.txt), `DedicatedThreadTests` |
| A folder is deleted through `TreeDelete` only, which does not follow links out of it and names what it could not remove. | [`build/BannedSymbols.txt`](build/BannedSymbols.txt), `TreeDeleteTests` |
| A record is replaced with `FileSystemThread.ReplaceFileAsync`, which waits for a reader that has the old file open. | `HouseRuleTests.EveryMoveIntoPlaceWaitsOutAHolderOfTheFileItReplaces` |
| Every statement on a session's database runs on that database's thread, and no lock is held meanwhile. | `SqliteStorageTests`, `SessionLockTests` |
| A raw handle that lives longer than one expression is reference counted, and every field of `STARTUPINFO` has its flag. | `HouseRuleTests` |
| Every time that the program is tuned with stands in one of six classes and has a row in [`numbers.md`](internals/facts/numbers.md). A size or a count stays where it is used and gets a row too, but no test sees one that is missing. | `NumbersIndexTests` |
| A running BrowserAI reads no `BROWSERAI_` variable: a setting is an argument. | `HouseRuleTests.NoRunningBrowserAiReadsABrowserAiVariable` |
| Nothing asks how much room a disk has. | `HouseRuleTests.NothingAsksAVolumeHowMuchRoomItHas` |

**The tools an AI sees**

| Rule | Held by |
|---|---|
| Playwright's tools pass through with their own names, schemas and descriptions. The list is compiled in, and every session's Playwright has to give the same list. BrowserAI's advice about a tool is a `note` in [`tool-verdicts.json`](tool-verdicts.json), added behind the description. | `LosslessPassthroughTests`, `BuiltInToolListTests` |
| Every tool has a verdict in [`tool-verdicts.json`](tool-verdicts.json): `allow`, `deny` or `answer`. A name without one is refused. A new row is the owner's to approve. | `ToolVerdictTests` |
| Playwright is driven through its MCP server only. [The scope](internals/scope.md) says why. | `ForbiddenDependencyTests` |
| The server's instructions and each description of a tool or an argument fit in 2,048 characters, and an error in 10,000. An AI app cuts a longer one without telling us. | `ModelSurfaceTests`, `UnrecognisedArgumentTests`, `ToolListInRefusalsTests` |

**The build and what it depends on**

| Rule | Held by |
|---|---|
| Every dependency floats to its newest version, and a lock file records what was built. Nothing is pinned to get around a problem. SQLite is the one exception, because nobody publishes it in the form this needs. | `BuildConfigurationTests`, `SqliteTests` |
| A new version of an upstream is reviewed before it ships: [`upstream-review.md`](internals/upstream-review.md). Never edit [`upstream/upstream-review.json`](upstream/upstream-review.json) or a file in `upstream/snapshots/` to get a test green. | `UpstreamReviewTests`, `UpstreamSnapshotTests` |
| Warnings are errors, in every project. | `BuildConfigurationTests` |

**The tests themselves**

| Rule | Held by |
|---|---|
| TUnit only, and every assertion is awaited. An assertion that is not awaited checks nothing. | `ForbiddenDependencyTests`, TUnit's analyzers |
| No test is skipped or put aside. | `HouseRuleTests.NoTestInTheTreeIsSkipped` |
| A time limit in a test finds a hang and never judges speed. It comes from `TestDefaults` or from the program's own limit. | `HouseRuleTests.NoAssertionBoundsAMeasuredDurationWithANumberItInvented` |
| A test that changes an environment variable of the process runs alone: `[NotInParallel]` without a key. | `HouseRuleTests.EveryArmInAFileThatOverridesTheEnvironmentRunsBesideNothing` |

**The text in this repository**

| Rule | Held by |
|---|---|
| No dates and no history in comments and documents. | `HouseRuleTests.NoCommentOrDocumentTellsItsHistory` |
| No stock phrases, and no characters that people do not type. | `HouseRuleTests.NoMaintainedProseCarriesATell`, `HouseRuleTests.NoTextFileCarriesACharacterAPersonDoesNotType` |
| Every source file opens with the two licence lines. | `HouseRuleTests.EverySourceFileCarriesTheTwoLineSpdxHeader` |
| Every link leads somewhere and is spelled as the file is, and every type, member and page that a document, a comment or a script names exists. The links in the published sections of a changelog are left out: they name the files of that release. | `DocumentationLinkTests`, `DocumentedSymbolTests` |
| One thing has one name on every page. [The list of words](internals/README.md#words-and-their-names-in-the-code) says which. | `HouseRuleTests.EveryPageCallsAThingByItsOneName` |
| A page for builders has at most 400 lines, and one that is a table 600. A longer one is divided by subject. | `BuildersPagesTests` |
| Nothing is stated on an assumption. What is not checked yet is marked `[ASSUMED]`, and that marker has to be gone before the change is done: check the claim, name its source, or take it out. | `HouseRuleTests.NoClaimInTheTreeIsMarkedAssumed` |
| The section of a released version in the changelog does not change. | `AppendOnlyRecordTests` |

## Rules that need you

- **See the test fail first.** Every change of behaviour comes with a test that is red without it. The one exception is the reference counting of raw handles: no test can bring about that race, so a test holds that the counting is there.
- **No tool is made by combining tools of Playwright.** [The scope](internals/scope.md) says why, and no test sees it.
- **Look up a version; do not remember it.** The same goes for what a library does. When you could not check something, say so in the same sentence.
- **A search that finds nothing proves nothing** until the same search has found something that is there.
- **Use the newest stable C#** that the compiler here takes. Older ways of writing it count as a fault of style.
- **Ask the owner** before you change a decision, add or allow a tool, keep a wait that blocks a thread, publish anything, or make a release.

### Running the tests

**While you work, run `pwsh -File build/test/Invoke-QuickCheck.ps1`.** It is the first answer about a change, in 2 to 3 minutes when the PC is not full, and it names the tests that the change asks for besides. It is no gate: it leaves out the three slowest analyzer rules, and every test that needs the published program, a browser, a script or an installer. [`testing.md`](internals/testing.md) has the rest. What goes wrong most often:

- **Publish first.** Many tests drive the published program, and refuse one that was made from other files than those here. [When to publish again](internals/getting-started.md#when-to-publish-again) lists which files count.
- **One full run from PowerShell and one from Git Bash** before a change counts as tested. The two spell the drive letter differently, and that has been a source of faults. A release takes three of each.
- **Part of the tests is for working, not for proof.** A run with a filter can leave out tests that you meant to include, and still say that all passed.
- **One run at a time on a PC.** The browsers, the session list and the log belong to the user account and not to the checkout, so two runs disturb each other.
- **Start a run in the background, with its output in a file.** A run that writes into your own pipe can keep it open after it has ended.

### Scratch files

Everything you make while working goes into `.work/` at the root, which git ignores, and nowhere else on the PC. The one exception is the data folder of a BrowserAI that you start yourself, which [has to lie in the user profile](internals/getting-started.md#start-what-you-built).

## Once a day: is there something newer?

Before the first work of a day, look at `lastChecked` in [`upstream/check.json`](upstream/check.json). When it is not today, look up the newest version of everything listed there, in the way its `how` says, and write down what you found. Set the date only after the lookups gave an answer.

Something newer is information, not an order: report it, offer [the review](internals/upstream-review.md), and go on with the work. There is one exception. **When Playwright brings a newer Chromium than the last release has, review it and propose a small release to the owner within a week**, because users get a newer browser only with a newer BrowserAI, and an AI visits sites with it that nobody chose.
