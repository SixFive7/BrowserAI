<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# `Storage\`: the lock and the record of a session

For whoever changes what BrowserAI writes in a session's folder. Two files answer two questions:

| | `browserai.lock` | `browserai.data` |
|---|---|---|
| Question | Who has this session | What happened in it |
| Kind | A few lines of JSON | A SQLite database |
| Written | Once, when the session is taken | At every call |
| Held | Open for the session's whole life, others may read | Open while the session is, others may read |
| Code | `LockFile` | `SessionStore`, over `SqliteDatabase` and `Sqlite` |

The record cannot be the lock as well: a reader of a database sees only what is committed, and committing ends the lock.

## The lock

- **`LockFile.Hold` opens the file for writing and lets others only read.** So Windows refuses a second owner, shows a third process at once that there is one, and lets go when the owner dies. `LockFileTests.AHolderRefusesASecondWriterAndAdmitsEveryReader`.
- **`LockFile.Probe` has four answers**: free (there is no file), released (a file nobody holds), held, and undetermined. Undetermined is never free. `LockFileTests.TheProbeTellsFreeFromHeldFromReleased` and `.AProbeThatCannotAnswerSaysSoRatherThanSayingFree`.
- **It names its owner by pid and creation time.** A file with a name BrowserAI does not know, without the creation time, or longer than `LockFile.LongestFile`, is refused and not guessed at. `LockFileTests.ALockFileThatIsNotOursIsRefusedRatherThanGuessedAt` and `.ALockFileLongerThanBrowserAiWritesIsRefusedByItsLength`.
- **It is written once, through to the disk.** `LockFileTests.TheLockFileIsWrittenOnceAndNeverRewrittenMidSession` and `HouseRuleTests.TheSettingsAndALockFileReachTheDiskBeforeTheyAreMovedIntoPlace`.

## The record

- **Every statement runs on the store's own thread, through `SessionStore.RunAsync`.** The connection refuses any other thread. `SqliteStorageTests.EveryStatementOnASessionStoreRunsOnTheStoresOwnThreadAndNowhereElse`.
- **Only the owner of the lock writes.** One exception: `SessionStore.RecordLookAsync` adds one row for whoever read the session, and changes no other. `SessionLookTests`. Nothing stops a second exception.
- **A new store gets its tables and its first statements in one transaction.** So a store is whole, or it is empty and belongs to an `init` that was cut off, which the next `init` finishes and a destroy removes. `SqliteStorageTests.ANewStoreAndItsFirstStatementsArriveTogetherOrNotAtAll`.
- **A new store is made without a rollback journal.** One that a BrowserAI leaves that is ended at that moment makes every later read refuse the folder. `SqliteStorageTests.ANewStoreIsMadeWithoutARollbackJournal`.
- **A folder can come from somebody else, so every open looks at what the file holds before it reads a row.** A trigger, a view, an index or a default would run something, and is refused. A new column goes behind the others, with a name and a type and nothing else. `SqliteStorageTests.AFileThatRunsSomethingOfItsOwnIsNotReadAsARecord`.
- **A read stops at sizes that no session reaches**, because a small file can hold a table without an end: `SessionStore.MostStatements`, `MostLogRows` and `MostReadAtOnce`. `SqliteStorageTests.AReadStopsAtTheSizeThatNoSessionReaches`. So a writer reads the record again before it commits, and a log at its limit takes no more rows, which is asked in the transaction that adds one: a session that a write took past a size could not be opened or destroyed any more. `RecordAtItsLimitTests`.
- **What came last is read from the order of the rows and not from their times**, because a clock can be set back. `SessionRecordTests.WhatCameLastIsReadFromTheOrderOfTheRecordAndNotFromTheClock`.
- **A reader opens, reads and closes at once.** While it has the store open, Windows does not delete the file. `DestroyBesideALookTests`.
- **Reading can create `browserai.data-wal` and `browserai.data-shm`**, so do not count on a folder staying as it was after a read. `SqliteStorageTests.AReadOnlyOpenInAWritableDirectoryRecoversACrashedLogAndLeavesAnIndexBehind`.
- **A reader waits for a store that is busy or whose owner is just dying, and for nothing else.** `SessionLock.ReadStoreAsync` holds the list of codes. One more code there turns a refusal into a long wait.
- **`SessionStore.OpenAsItStandsAsync` makes no file beside the store and does not see what is still in the write-ahead log.** It is for the owner of the session, when that log is absent or empty. `HouseRuleTests.AMethodThatIsSafeForOneCallerHasNoOther`.
- **There is no converter.** A store of another version is refused, and the refusal says which. `SqliteStorageTests.AStoreFromAnotherSchemaIsRefusedWithTheVersionAsTheReason`.
- **Nothing is cut**, neither a value nor the number of rows. `SqliteStorageTests.NothingInTheStoreIsCappedByLengthOrByCount`.

## Calls into SQLite

- **Open through `SqliteDatabase`, always.** Every way it has to open one calls `Sqlite.EnsureInitialized` first. Without that the published program ends with an access violation, and the tests do not show it, because they load another build of the library. `HouseRuleTests.SqliteIsInitialisedBeforeAnythingElseOfItIsCalled`.
- **Every declaration carries `DllImportSearchPath.SafeDirectories`**, all of them the same. `System32`, right in [`Interop\`](../Interop/AGENTS.md), is wrong here. The library is looked up once per process, so one wrong declaration can work for as long as another runs first. `HouseRuleTests.EveryNativeDeclarationLooksForItsLibraryInTheOnePlaceItIsIn`.
- **Pass the length of a text in bytes and bind it with `Sqlite.Transient`.** With a length of -1 a value ends at its first zero byte. `SqliteStorageTests.AStoredValueCarryingAZeroByteComesBackWhole`.
- **One statement for each `Prepare`; several go through `Execute`.** SQLite compiles the first and says nothing of the rest.

The library is source in `third-party/sqlite`, compiled by `build/Sqlite.targets` into the program. A compile option changes there and in `Sqlite.IntendedCompileOptions`, and `SqliteTests` compares the two; `upstream/check.json` says how a new version is taken. Not taken: the package `Microsoft.Data.Sqlite`, which brings an older library with it. `ForbiddenDependencyTests.TheSqliteMetaPackageIsNeverReferenced`.
