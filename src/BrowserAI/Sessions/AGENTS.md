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
- **A call that waited goes on only with the session it looked at.** A session is known again by its record's `Origin`: the time of its first statement, and the file it stands in, because a copy begins at the same time. Whoever takes a folder after a wait passes the one it read, and gets `SessionLockOutcome.NotTheSession` when another session lies there by now. A session that is open here is claimed through `SessionClaims.ClaimAsync`, and leaves the list of open ones only as the very object that was looked at. `SessionClaimTests`.
- **Without the folder's named lock nothing is deleted.** `SessionLockTests.AReleaseThatCannotHaveTheGateDeletesNothingAndLetsTheDirectoryGo`.
- **A new writer of `SessionLock` goes through its `WriteAsync`**, which hands the work to the store inside the lock `_inProcess` and awaits it outside. Awaited inside, one slow disk stops every caller of the session; handed over outside, a write can come behind the store's close. `SessionLockTests.AStatementThatWaitsInTheStoreHoldsNoOtherCallerOfTheSession` and `.EveryWriterIsRefusedOnceAReleaseAndDeleteHasMarkedTheSession`.

## The record

- **Rows are added and never changed, except that a call's own row gets its outcome.** Nothing is cut or removed. `SessionRecordTests.AFieldGainsARowOnlyOnChangeAndNothingIsEverEvicted`.
- **A call is written down before it goes to the browser, and a call that cannot be written down does not go.** `ErrorCatalogueTests.ACallWhoseLogRowCannotBeWrittenIsRefusedAndNeverReachesTheChild`. One exception: `browserai_close` goes on and says that its row is missing, because refusing it would keep the browser open. A refused call is a row too, in the log of the open session it names: `SessionLogTests.ARefusedCallIsRecordedAsAFailedRowCarryingTheRefusal`. In BrowserAI's own tools `SessionClaims.RefuseAsync` writes it: `SessionHostTests.ACallWithoutAReasonIsInTheLogOfTheOpenSessionItNames`.
- **A call that ends without an answer settles its row too.** A row without an outcome reads as a call that still runs, or whose BrowserAI ended, so it is right only for those two. The text says what did not happen as well as what did: a caller who leaves before a close has begun has closed nothing. `TabRestoreTests.AnOpeningItsCallerStopsWaitingForSaysSoInTheLog` and `.ACloseItsCallerStopsWaitingForBeforeItBeganClosesNothing`.
- **JSON that comes out of a record is read through `WireJson.AsAWhole`.** Anybody can write into that file, and one value that throws takes every other session out of `browserai_list`. `SessionListTests.ARecordWithAValueThatCannotBeReadIsListedAndUsedLikeAnyOther`.
- **Reading a session's folder can leave files in it**, because SQLite makes two beside the store. The sweep therefore reads the guard only: `SessionIndexTests.ASweepOpensNoSessionsStoreAndLeavesACleanlyClosedOneAtTwoFiles`.
- **The index is a list of pointers and proves nothing.** Follow a pointer and look at the folder. An entry goes only when its folder is there to be asked and holds no session: a drive that is away keeps its entries, and so does a folder that Windows does not show, which `Directory.Exists` calls missing: `SessionIndexTests.AnEntryWhoseFolderWindowsDoesNotShowIsKept`. The index takes no lock: `SessionIndexTests.TheIndexTakesNoLockAndDeletesNoDirectory`.

## What an AI sees

- **Which Playwright tools are open is data, in `tool-verdicts.json`, and a tool without a row is refused.** Never refuse one by name in C#. A row with a `switch` is open only while the person has it on. `ToolVerdictTests`, `SessionPolicyTests` and `OwnCodeSwitchTests`. BrowserAI's own tools are the names in `SessionToolSurface.Names`.
- **Playwright's schemas come from `UpstreamToolList`, never typed over.** `BuiltInToolListTests` compares them with a running browser server.
- **A refusal stands in `SessionErrors`**, says what to do next, and is reached by a test. `ErrorCatalogueTests.EveryRowInTheCatalogueWasTriggeredBySomethingAbove`. No test finds a refusal written elsewhere.
- **A value of the wrong JSON type gets a refusal that names it, not an internal error.** Read a string through `BrowserProxy.Text`. `SessionPolicyTests.AWrongJsonTypeOnNameSessionOrWhyIsANamedRefusalAndNeverAnInternalError`.
- **No tool asks an AI to confirm.** An AI answers yes. `ModelSurfaceTests.NoAuthoredToolAsksTheCallerToConfirmAnything`. Six calls are held back once, and get past that question when they come again: one for a folder that already holds files (`SessionErrors.FolderWithFilesHeldBack`), one for a folder inside or around another session (`SessionErrors.SessionBesideOthersHeldBack`), a resume of a session that somebody else made (`SessionErrors.SessionFromElsewhereHeldBack`), one with a longer idle time than usual (`SessionErrors.LongerIdleHeldBack`), a resume with other settings (`SessionErrors.SettingsHeldBack`), and the first call of a connection that never asked for the tool list (`SessionErrors.ToolListPredatesThisServer`). The relay asks that last question before the background sees the call, so the same call can then be held back about the session as well. `FolderHoldBackTests`, `NestedSessionTests`, `SessionPlaceTests`, `SettingsHoldBackTests`, `RelayTests`.

## Closing and cleaning up

- **Marking a session closed and marking its clean close as in flight is one step**, `LiveSession.BeginACleanClose`. Between two steps a shutdown would end the browser server before the browser was asked to save. `CloseOrderingTests.AShutdownThatMeetsAnIdleCloseThatIsStillWritingItsReasonLetsTheBrowserClose`.
- **A resume that starts the browser counts as a running call**, `LiveSession.Running`, from before the session is published until its row is settled. Whatever lets go of a session whose client has gone asks for a running call and for a browser, and a browser that is starting is neither. `BackgroundServerTests.ASessionWhoseResumeIsStartingTheBrowserIsNotLetGoUnderTheStart`.
- **Whatever lets go of a session records its end**, in `SessionClaims.RecordItsEndAsync`. An opening that no close follows reads as one that a crash or a kill of BrowserAI ended. `BackgroundServerTests.ASessionWhoseCallIsStartingTheBrowserIsNotLetGoUnderTheCall`.
- **Whether there is a browser to close is asked once for a close**, `LiveSession.HasHadABrowser`, and one that has gone since counts. Asked a second time, a browser that crashes in between reads as one that never started, with nothing to lose. `CloseOrderingTests.ABrowserThatEndsAsItIsClosedIsNotSaidToHaveClosedWell`.
- **`TearDownAsync` returns when the session is torn down, to every caller.** The process ends after a shutdown, and would take a release that still waits with it. `CloseOrderingTests.AShutdownWaitsForASessionThatIsBeingLetGo`.
- **A destroy deletes no other session.** It looks for sessions in the folder on the disk and in the index, inside the hold on the folder. After that no answer about a path is kept: the delete holds the folder itself, `FileIdentity.Hold`, asks what stands in it as it comes to it, `NestedSessions.MayBeOne`, leaves what can be a session, and says so. A new wait in a destroy needs the same question behind it. `NestedSessionTests`, `SessionClaimTests`.
- **`StraySweep` ends a browser only when its path is one BrowserAI installed, its window or its Firefox profile lock names a session's folder, and that session can be taken.** Anything else is reported and left running. `StraySweepTests.ACandidateNoWindowClaimsIsReportedLoudlyAndLeftRunning`.
- **`BrowserIdleTimer` is the only timer that closes a browser.** A running call holds it off: `BrowserIdleTimerTests.ACallThatOutlivesThePeriodIsNotClosedUnderneath`. It takes its clock from outside, so no test waits.
