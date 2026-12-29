<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# `Sessions\`: one folder is one session

For whoever changes how a session is found, taken, used, closed or deleted. The folder is the name of the session, its lock and its content, and two processes of BrowserAI can meet in it at any moment. The two files that hold the lock and the record are in [`Storage\`](../Storage/AGENTS.md); the names of the locks are in `src/BrowserAI.Core/Sessions/LockScopes.cs`.

## Paths

- **A path from outside goes through `CanonicalPath.Of` once, and everything named after it comes from `SessionPath`**: the lock's name, both files and the key in the index. Two pieces of code that resolve a path in their own way end up with two owners of one session. `CanonicalPathTests` and `SessionPathTests` hold these two; nothing sees a third way.
- **The order inside `CanonicalPath.Of` matters: first the spelling, then the volume, then the file system.** A network path whose server is gone would otherwise hold the caller, and a thread of the pool, for about twenty seconds. `CanonicalPathTests.TheNetworkRefusalDoesNotComeFromTheCallThatOpensThings`.
- **`PathOrigin.Read` asks Windows nothing.** It is for a path that BrowserAI wrote itself, and it refuses one that this version would not have written.
- **Compare paths without regard to case.** The same folder arrives as `c:\` and as `C:\`. `CanonicalPathTests.CaseAndTrailingSeparatorsAreNotAliasesBecauseTheyAreOneSessionByDesign`.

## Taking a session

`SessionLock.TryAcquireAsync` looks at the guard, waits at the folder's named lock, writes `browserai.lock`, holds it, and only then opens the record. The lock is held for the session's whole life, and Windows lets go of it when the process ends, however it ends.

- **Only a sharing violation means that somebody holds the session.** Every other answer of the first look goes on to the named lock, which decides. `SessionLockTests.AProbeThatFindsTheDirectoryFreeStillProvesItAtTheGate`.
- **`SessionLock.ProbeLiveness` takes no lock and opens no record.** `SessionLockTests.TheLivenessProbeTakesNoLockAndOpensNoDatabase`. Whatever cannot be read is said to be unknown, never free: `SessionListTests.ListSaysWhichSessionsAreInUseAndNeverPrintsCouldNotTellAsFree`.
- **Only the hold that follows this process's own write waits for a handle of somebody else to go.** `SessionLockTests.TheOnlyOpenThatWaitsAHandleOutIsTheOneThatFollowsOurOwnWrite`.
- **`TryTakeWithoutWritingAsync` is for deleting a session and for nothing else.** `HouseRuleTests.AMethodThatIsSafeForOneCallerHasNoOther`.
- **A new writer of `SessionLock` checks `_disposed` and hands its statement to the store inside the lock `_inProcess`, and awaits it outside.** Awaited inside, one slow disk stops every caller of the session. `SessionLockTests.AStatementThatWaitsInTheStoreHoldsNoOtherCallerOfTheSession` and `.EveryWriterIsRefusedOnceAReleaseAndDeleteHasMarkedTheSession`.

## The record

- **Rows are added and never changed, except that a call's own row gets its outcome.** Nothing is cut or removed. `SessionRecordTests.AFieldGainsARowOnlyOnChangeAndNothingIsEverEvicted`.
- **A call is written down before it goes to the browser, and a call that cannot be written down does not go.** `ErrorCatalogueTests.ACallWhoseLogRowCannotBeWrittenIsRefusedAndNeverReachesTheChild`. A refused call is a row too: `SessionLogTests.ARefusedCallIsRecordedAsAFailedRowCarryingTheRefusal`.
- **Reading a session's folder can leave files in it**, because SQLite makes two beside the store. The sweep therefore reads the guard only: `SessionIndexTests.ASweepOpensNoSessionsStoreAndLeavesACleanlyClosedOneAtTwoFiles`.
- **The index is a list of pointers and proves nothing.** Follow a pointer and look at the folder. The index takes no lock: `SessionIndexTests.TheIndexTakesNoLockAndDeletesNoDirectory`.

## What an AI sees

- **Which Playwright tools are open is data, in `tool-verdicts.json`, and a tool without a row is refused.** Never refuse one by name in C#. `ToolVerdictTests` and `SessionPolicyTests`. BrowserAI's own tools are the names in `SessionToolSurface.Names`.
- **Playwright's schemas come from `UpstreamToolList`, never typed over.** `BuiltInToolListTests` compares them with a running child.
- **A refusal stands in `SessionErrors`**, says what to do next, and is reached by a test. `ErrorCatalogueTests.EveryRowInTheCatalogueWasTriggeredBySomethingAbove`. No test finds a refusal written elsewhere.
- **A value of the wrong JSON type gets a refusal that names it, not an internal error.** Read a string through `BrowserProxy.Text`. `SessionPolicyTests.AWrongJsonTypeOnNameSessionOrWhyIsANamedRefusalAndNeverAnInternalError`.
- **No tool asks an AI to confirm.** An AI answers yes. `ModelSurfaceTests.NoAuthoredToolAsksTheCallerToConfirmAnything`. Four calls are held back once, and go through when they come again: one for a folder that already holds files (`SessionErrors.FolderWithFilesHeldBack`), one with a longer idle time than usual (`SessionErrors.LongerIdleHeldBack`), a resume with other settings (`SessionErrors.SettingsHeldBack`), and the first call of a connection that never asked for the tool list (`SessionErrors.ToolListPredatesThisServer`). `FolderHoldBackTests`, `SettingsHoldBackTests`, `StaleToolListTests`.

## Closing and cleaning up

- **`StraySweep` ends a browser only when its path is one BrowserAI installed, its window or its Firefox profile lock names a session's folder, and that session can be taken.** Anything else is reported and left running. `StraySweepTests.ACandidateNoWindowClaimsIsReportedLoudlyAndLeftRunning`.
- **`BrowserIdleTimer` is the only timer that closes a browser.** A running call holds it off: `BrowserIdleTimerTests.ACallThatOutlivesThePeriodIsNotClosedUnderneath`. It takes its clock from outside, so no test waits.
