<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# What BrowserAI relies on in Windows

This page lists how Windows behaves where BrowserAI's code or tests depend on it, so that a builder does not undo a choice whose reason cannot be seen in the code.

Each heading is a fact. Under it stand the version it was last checked with, what relies on it, and how to check it again. The installer has a page of its own, [installer.md](installer.md).

A **relay** is the small server that each AI conversation starts. The **background** is the one BrowserAI process of a user that holds the sessions. A **child** is the `node.exe` of a session, which starts the browser. "Build 26300" is Windows 11 build 26300, and "the suite" is the test suite under `tests/`. Where **Check again** names a test, that test holds the fact on every run.

## Starting a program

### A child joins its parent's job, and leaves it only when the job allows that
A process may break away only from a job with `JOB_OBJECT_LIMIT_BREAKAWAY_OK` or `JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK`. Asking for it without either makes the start fail with error 5. So BrowserAI's job has neither, and closing its handle ends the whole tree. It has no user-interface limits either, because Windows does not nest a job with those, and Node and the browsers make jobs of their own.
- **Holds for:** build 26300, Chromium 160.0.8195.19, Firefox 162.0
- **Relied on by:** `JobObject.CreateKillOnClose`, `JobObject.CreateKillOnCloseAtLowPriority`
- **Check again:** `JobContainmentTests.ADescendantTreeIsContainedAndNothingSurvivesTheLauncher`, `BrowserContainmentTests` and `JobObjectTests.TheJobSetsNoUiRestrictions`.

### A child put in a job after its start has already let grandchildren out
Between `Process.Start` and `AssignProcessToJobObject` the child runs, and what it starts then is in no job. `PROC_THREAD_ATTRIBUTE_JOB_LIST` puts it in the job at its creation. .NET has no way to ask for that, which is why BrowserAI calls `CreateProcessW` itself.
- **Holds for:** build 26300
- **Relied on by:** `JobLauncher.Start`
- **Check again:** `JobObjectTests.AChildIsAMemberOfTheJobBeforeItCanRunAnything`.

### A child inherits every inheritable handle in the process, unless the start lists them
Redirected streams need `bInheritHandles`, and that hands over all inheritable handles, also the pipe ends of another start on another thread. A child with a copy of a sibling's pipe keeps that pipe open, and one with the job's handle keeps the job alive after BrowserAI has ended. `PROC_THREAD_ATTRIBUTE_HANDLE_LIST` makes the set exact.
- **Holds for:** build 26300
- **Relied on by:** `JobLauncher`
- **Check again:** `JobContainmentTests.AChildInheritsThisLaunchsPipesAndNoOtherInheritableHandle`.

### A program from the Microsoft Store, such as its PowerShell, is refused the job list
The start fails with access denied. So it is started suspended, put in the job and then resumed. What it starts still leaves the job, unless the start also carries `PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY` with `PROCESS_CREATION_DESKTOP_APP_BREAKAWAY_DISABLE_PROCESS_TREE`.
- **Holds for:** build 26300, PowerShell 7.7.0.0 from the Store
- **Relied on by:** `JobLauncher.IsAppExecutionAlias`
- **Check again:** `JobContainmentTests.ThePowerShellOfTheGateDriversAndEverythingItStartsAreContained`, on a PC whose `pwsh` comes from the Store.

### A text file named `.exe` puts a dialog on the screen and holds the start
`CreateProcessW` shows "Unsupported 16-Bit Application" and returns only once somebody closes it. For a `.cmd` file it starts `cmd.exe`, which expands `%NAME%` in the arguments. So BrowserAI reads a file's header before every start and refuses what is not a Windows program.
- **Holds for:** build 26300.10253
- **Relied on by:** `JobLauncher.WhyNotAProgramAsync`, `PeSubsystem`
- **Check again:** on a desktop nobody looks at, start a text file renamed to `.exe` from a process whose error mode is 0. The call does not return until the dialog is closed. `NotAProgramTests` holds BrowserAI's refusal.

### Redirecting a child's streams does not suppress its console window
Only `CREATE_NO_WINDOW` (`CreateNoWindow` in .NET) does. Started from a terminal the child joins its console and nothing shows. From a parent without a console, each forgotten flag puts a terminal window on the person's screen.
- **Holds for:** build 26300.10253
- **Relied on by:** `JobLauncher`, and every `ProcessStartInfo` in the tree
- **Check again:** from a parent without a console, start `cmd.exe` with redirected output, once with the flag and once without, and list the visible top-level windows. `HouseRuleTests.EveryProcessLaunchInTheTreeSuppressesTheConsoleWindow` holds BrowserAI's side.

### A child with a console brings a `conhost.exe` into its job
So whether a browser is open is read by comparing the number of processes in the job with the number there was before any browser.
- **Holds for:** build 26300
- **Relied on by:** `ChildConnection.HoldsMoreThanItsOwnProcesses`
- **Check again:** `SessionCloseTests.ARealChildWithNoBrowserReadsAsNoneAndOneWithAPageReadsAsOne`.

### `SW_SHOWNOACTIVATE` keeps a visible Chromium from taking the foreground, and not Firefox
It works only together with `STARTF_USESHOWWINDOW`. `CREATE_NO_WINDOW` does nothing for a program that has windows. It reaches the program that is started with it and nothing that this one starts: Node asks for an ordinary window for each browser, so a session's visible Chromium does take the foreground.
- **Holds for:** build 26300.10253, Chromium 160.0.8195.19, Firefox 162.0
- **Relied on by:** `JobLauncher`, for Node and for the Chromium without a window that it starts itself. No session's browser relies on it.
- **Check again:** bring a window to the front that belongs to an ancestor of the process that starts the browser. Without that, Windows' foreground lock refuses the change in both cases. Start a visible browser with and without the flag and read `GetForegroundWindow`.

### A program without a console, started without standard handles, reads end of input at once
.NET gives it `Stream.Null`. So it is with a double-click, the installer and the Task Scheduler. An AI app gives a pipe, so a start without one has nobody to serve.
- **Holds for:** build 26300.10253, .NET 11.0.1
- **Relied on by:** `StandardInput.IsAPipe`, `StandardInput.IsAConsole`
- **Check again:** `InstallerHandoffTests.AClientsStartWithNoPipeOnStandardInputIsNobodyToServe`.

### A read of standard input is ended by neither a cancelled token nor a closed stream
It stays parked in Windows. The thread that reads has to be a background thread that is abandoned at the end; code that awaits the read never exits.
- **Holds for:** build 26300, .NET 11.0.1
- **Relied on by:** `StdioChannel`
- **Check again:** `InstallerHandoffTests.ThePublishedBinaryExitsWhenItsLauncherIsGoneAndStdinIsAConsole`.

### .NET's console writes neither UTF-8 nor plain line ends
`Console.Out` uses the console's old code page and ends a line with CR and LF, and a `StreamWriter` made with `Encoding.UTF8` starts with a byte-order mark. Each of them breaks the connection to an AI app. So nothing but `StdioChannel` writes to standard output.
- **Holds for:** .NET on Windows; no version was noted when it was seen
- **Relied on by:** `StdioChannel`
- **Check again:** `StdioChannelTests.AFrameIsWrittenAsUtf8WithLfAndNoBom` holds BrowserAI's side. Write an accented letter to `Console.Out` into a pipe and read the bytes for the rest.

### A caller that is ended inside `CreateProcessW` leaves its child suspended for good
The child's first thread is held until the call returns. If the caller dies first, the child stays in the process list without ever running. So BrowserAI hands RegisterAI a time limit that is shorter than its own wait, and ends it only when that limit did not work.
- **Holds for:** build 26300.10253. RegisterAI 1.0.0 leaves nothing behind, because it puts itself and what it starts in a job.
- **Relied on by:** `ProcessBounds.RegisterAiTimeout`, `ProcessBounds.RegisterAiBudget`
- **Check again:** end a process in a loop at the moment it starts a child, and look for a child with no processor time.

## The end of a process

### An exit code does not say how a process ended
| How it ended | Exit code |
|---|---|
| Its job was closed | 0 |
| `taskkill /F`, or `TerminateProcess(handle, 1)` | 1 |
| `Process.Kill` in .NET | -1 |

So 0 is no proof of a clean end, and 1 is no crash.
- **Holds for:** build 26200
- **Relied on by:** `LaunchedProcess.TerminatedExitCode`, `BackgroundRecord`, which notes a clean end in a file
- **Check again:** end one child in each of the three ways and read its exit code.

### Windows gives a process id out again within seconds, but not while a handle to it is open
So a process is always named by its id together with its creation time. Code that opens a process checks that time before it acts, and keeps the handle until it is done.
- **Holds for:** build 26300
- **Relied on by:** `ProcessLiveness.IsAlive`, `StrayCandidate.TryTerminate`, `LockFileHolder`, the `pid=` field of every log line
- **Check again:** `ProcessLivenessTests.EveryProcessHandleOpenedInTheProductIsPairedWithACreationTimeRead` and `StraySweepTests.TerminationIsRefusedWhenTheRecordedCreationTimeNoLongerMatches`.

### A process that has ended can still be opened while anyone holds a handle to it
It is in no process list any more, yet `OpenProcess` succeeds and `IsProcessInJob` still says yes. Reading its image path fails with 31. Whether it lives is told only by its handle, which is signalled at the end.
- **Holds for:** build 26300.9550
- **Relied on by:** `ClientLivenessWatcher`, `ProcessLiveness`
- **Check again:** `ProcessLivenessTests.AWatchIsRefusedWhenThePidOpensAndItsProcessHasAlreadyExited`.

### A process that was told to end keeps its files open until it is really gone
Closing a job returns at once, while a browser's last process can take seconds more, and a delete in that time leaves files behind. So BrowserAI waits for every process of the tree before it says that a session has ended.
- **Holds for:** build 26300, Chromium 160.0.8195.19, Firefox 162.0
- **Relied on by:** `ChildProcessSession`, `SessionTimes.ChildTreeEnd`, `HandleWaits`
- **Check again:** `DirectStdioClientTransportTests.ATeardownReturnsOnceTheWholeTreeIsGone`. For the times, end a browser by its job while the disk is busy and time each process's handle.

## Priority

### A process can lower its own processor and disk priority, and what it starts inherits both
No privilege is needed. A program that BrowserAI opens for the person, such as Explorer, inherits it too, also through `ShellExecuteW`. So BrowserAI raises itself for the moment of such a start.
- **Holds for:** build 26300
- **Relied on by:** `ProcessPriority.Lower`, `ProcessPriority.AtNormal`, `ShellInterop`
- **Check again:** `LowPriorityTests.AProcessLowersItselfAndNeverRaisesItself` and `LowPriorityTests.AProgramHandedToThePersonsShellKeepsNormal`.

### A job can hold its members at a low class without a privilege, although Microsoft's page asks for one
A member that raises itself is told that it worked, and stays low. Chromium needs that, because it raises its GPU process above Normal. A job has no documented limit for the disk priority, so BrowserAI sets that on the child itself.
- **Holds for:** build 26300, Chromium 160.0.8195.19
- **Relied on by:** `JobObject.CreateKillOnCloseHeldAt`, `JobObject.LowerTheDiskOf`
- **Check again:** `LowPriorityTests.AProcessInTheProductsJobCannotRaiseItself` and `LowPriorityTests.EveryProcessAroundABrowserIsLowHoweverHighItsStarterIs`.

### Low disk priority waits until the disk has nothing else to do
Microsoft's published disk driver serves a Low request once no Normal one has come for 12 ms, or after 500 ms. A relay whose program is not in memory answered its first `tools/list` in a quarter of a second at Normal, and in up to three seconds at Low. Codex waits one second for a server's tools before its first turn, and Claude Code two. So a relay lowers itself only after that first answer, or after 30 seconds without a question.
- **Holds for:** build 26300, on an NVMe disk
- **Relied on by:** `RelayConstants.FirstListBound`
- **Check again:** while another program writes to the disk, time the first `tools/list` answer of a freshly copied `BrowserAI.exe`, at Normal and at Low. `LowPriorityTests.AClientsServerGivesWayOnceItHasAnsweredItsFirstToolList` holds BrowserAI's side.

### A task's own priority sets what its program gets
| Priority in the task | Processor | Disk |
|---|---|---|
| 5 | Normal | Normal |
| 7, the default | Below Normal | Low |

The sign-in task has 5, because BrowserAI can lower itself and cannot tell afterwards what it should raise a person's programs to.
- **Holds for:** build 26300
- **Relied on by:** `SignInTask.DefinitionFor`
- **Check again:** register a task without a `Priority` element, run it, and read the priority class of its process.

## Files and folders

### A rename over a file is refused while anyone has that file open, whatever they share
.NET throws `UnauthorizedAccessException`, which is not an `IOException`. A virus scanner or a reader passing by is enough. During the rename an open can be refused as well, and for a moment the name can be absent. So the rename is tried again until the holder has gone, and a reader does not take one absence for a deletion.
- **Holds for:** build 26300, .NET 11.0.1
- **Relied on by:** `FileSystemThread.ReplaceFileAsync`, `RenameWindow`, `SessionIndexEntryState.RecordInFlight`
- **Check again:** `SessionLockTests.ARenameCannotReplaceALockFileWhoseOwnHandleIsStillOpen`.

### `Directory.Delete` with `recursive` empties a folder that is in use and names one file
It deletes all it can and throws one exception for the first thing that stayed. `TreeDelete` names everything that stayed, and removes a junction without entering it. `Directory.Move` is refused with nothing changed when a process stands in the folder or has a file in it open, so a rename is how BrowserAI claims a folder that may still be in use.
- **Holds for:** build 26300.10253, .NET 11.0.1
- **Relied on by:** `TreeDelete`, `InstanceDirectory.Claim`
- **Check again:** `TreeDeleteTests` and `InstanceDirectoryTests.ARunThatIsStillGoingKeepsItsInstanceDirectoryAndEverythingInIt`.

### A folder made with rights of its own keeps them when it is moved on the same drive
Everything made in it takes them over. A copy, and a move to another drive, take the rights of the place they come to. A folder that somebody makes on `C:\` lets every account of the PC read and change what is in it, and the user's own folder lets in the user, Windows and the administrators.
- **Holds for:** build 26300
- **Relied on by:** `FolderRights`, `FileSystemThread.CreatePrivateDirectoryAsync`, `SessionLayout.CreateAsync`
- **Check again:** `ProfileFolderTests.TheProfileOfANewSessionIsOpenToItsUserAloneAndTheOtherFoldersAreAsTheOneAroundThem`. `icacls C:\` shows the rights of a drive.

### What keeps a folder from being renamed
| Somebody has | The rename |
|---|---|
| a file or folder inside it open, in any way | refused, error 5 |
| the folder itself open without sharing deletion, or as its current folder | refused, error 32 |
| a program inside it running, with its current folder elsewhere | goes through |
| an Explorer window on the folder itself | goes through |

An update renames the program folder, so BrowserAI looks for such a holder before it closes any session. Opening a file with nothing shared is a quick test, which misses handles on the attributes alone. `NtQueryInformationFile` with class 47 names the processes, in about a quarter of a second for each path. Windows does not let an ordinary user open a process of a service, such as a virus scanner, but still gives its file name.
- **Holds for:** build 26300
- **Relied on by:** `InstallFolderLook`, `FileUsers`
- **Check again:** `InstallFolderLookTests`, which holds each answer beside a real rename.

### A running browser keeps its folder from being renamed or deleted
That holds for the revision's folder and for the folder of all browsers. The `ffmpeg` and `winldd` folders are held by nobody. So removing or reinstalling a browser waits until no process runs from it.
- **Holds for:** build 26300.10253, Chromium 160.0.8195.19, Firefox 162.0
- **Relied on by:** `BrowserProcesses.RunningFrom`, `MaintenanceLock`, `RevisionPrune`
- **Check again:** start a downloaded browser with its current folder elsewhere, and try to rename the folder its program is in and the one above.

### Flushing a stream does not put it on the disk
`FlushAsync` hands the data to Windows and no further. `FileOptions.WriteThrough` at the open sends each write to the drive, although the drive's own cache can still lose the last of them in a power cut. A record that has to survive is written with it, beside the old one, and then moved into place.
- **Holds for:** build 26300, .NET 11.0.1
- **Relied on by:** `LockFile.WriteAsync`, `MaintenanceLock`, `RegistrationSettings`
- **Check again:** `HouseRuleTests.TheSettingsAndALockFileReachTheDiskBeforeTheyAreMovedIntoPlace` holds the option. Microsoft's page on file buffering says what it does.

### `FileMode.Append` loses lines when several processes write one file
.NET seeks to the end itself, so two writers overwrite each other. The shared log is written under a lock on one byte (`LockFileEx`). That byte lies at the far end of the largest possible file, because Windows also refuses readers a locked byte.
- **Holds for:** build 26300
- **Relied on by:** `NativeFile.TakeGate`, `RollingFileWriter`
- **Check again:** `ProcessLogTests.ConcurrentProcessesDoNotLoseEachOthersRecords`.

### A reader has to allow what the writer is doing
Windows checks the share mode of both. A file with a live writer opens only for a reader that shares writing. The size that a folder listing gives for such a file can be 0.
- **Holds for:** build 26300
- **Relied on by:** `LockFile.ReadAsync`, and every reader of the log in the suite
- **Check again:** `LauncherEvidenceTests.AFileALiveWriterIsHoldingComesBackReadableAndAtItsTrueLength`.

### SQLite opens its files without sharing deletion
So a session's record cannot be deleted while any process reads it, and a deletion under way makes SQLite's open fail with `SQLITE_CANTOPEN`. Destroying a session waits for a reader, and a reader that is refused tries again before it says that there is no record. SQLite itself tries such an open again for about 1.4 seconds first (`winRetryIoerr` in `sqlite3.c`), which no busy timeout shortens.
- **Holds for:** build 26300, SQLite 3.55.0
- **Relied on by:** `SessionTimes.RecordReopenPatience`, `SessionTimes.RenameBudget`
- **Check again:** `DestroyBesideALookTests`.

### Windows lets a file handle go however its process ends
So an open file says who owns a session or the browsers folder, and a crash needs no clean-up.
- **Holds for:** build 26300
- **Relied on by:** `LockFile`, `MaintenanceLock`, `LiveInstances`
- **Check again:** `ReinstallBrowserTests.AReaderThatDiesReleasesTheRootWithNothingRunningToCleanUp`.

## Paths

### `Path.GetFullPath` rewrites names that Windows would not keep
It drops a dot or a space at the end of a name, turns `NUL` into the device `\\.\NUL`, and expands a short 8.3 name. It leaves junctions, `subst` letters and the `\\?\` prefix as they are. BrowserAI refuses such an ending and such a device name before the call, and asks the open folder for its real name afterwards.
- **Holds for:** build 26300, .NET 11.0.1
- **Relied on by:** `CanonicalPath`, `VolumeIdentity.FinalNameOf`
- **Check again:** `CanonicalPathTests.ANameWindowsWillNotKeepVerbatimIsRefusedBeforeAnythingCanSilentlyRewriteIt`.

### A file call on a share that does not answer takes about 21 seconds
A mapped drive letter is such a share, and looks like a local path. `GetDriveTypeW` knows a mapped letter in a millisecond, but takes the 21 seconds itself for a `subst` letter that points at one. `QueryDosDeviceW` never touches the network. So BrowserAI asks that first and follows each `subst` by hand.
- **Holds for:** build 26300.10253, .NET 11.0.1
- **Relied on by:** `VolumeIdentity.Of`, `VolumeIdentity.Through`, `StraySweep.IsRootedLocalDriveLetterPath`
- **Check again:** map a letter to an address that does not answer, `subst` another onto it, and time the first `File.Exists`, `GetDriveTypeW` and `QueryDosDeviceW` on each. `StraySweepTests.ATitleOnALetterSubstitutedOntoAMappedDriveIsRefusedToo` holds BrowserAI's side.

### Windows and a process spell the same path differently
Windows gives a process's image path with a capital drive letter and with junctions followed. The process itself keeps the spelling it was started with. So paths are compared without regard to case, against both spellings of a folder. So the suite tries both spellings of the drive letter.
- **Holds for:** build 26300
- **Relied on by:** `ImageSpellings.OfDirectory`, `BrowserProcesses.ScanFor`, `DriveLetterCase`
- **Check again:** `StraySweepTests.DetectionSeesABinaryThroughAJunctionedRootAndStillSeesNothingElseInIt`.

### A running program keeps the `Path` it was started with
A new program gets the machine's entries followed by the user's. After BrowserAI has changed the user's `Path` it sends `WM_SETTINGCHANGE`. Explorer acts on that message, so what it starts next has the new `Path`. A program that does not act on it, and all that it starts, keep the old one until it is started again.
- **Holds for:** build 26200
- **Relied on by:** `EnvironmentBroadcast`, `RegistryUserPathStore`
- **Check again:** add an entry to the user's `Path`, send the message, and read `Path` in the open terminal and in a new one.

## Mutexes and pipes

### A mutex whose owner died is given to the next one, with an exception
.NET throws `AbandonedMutexException`, and the caller then owns the mutex. Only a process that had the mutex open before the death sees it. Taking the exception for a failure would lock a session until everyone who has the mutex open has gone.
- **Holds for:** build 26300, .NET 11.0.1
- **Relied on by:** `MachineMutex`, `RegistrationPassLock`
- **Check again:** `SessionLockTests.AnAbandonedMutexIsAcquiredAndTheAcquisitionSaysSo`.

### Only the thread that took a mutex can release it
Asynchronous code continues on another thread, so each mutex BrowserAI holds has a thread of its own for as long as it is held.
- **Holds for:** build 26300, .NET 11.0.1
- **Relied on by:** `MachineMutex.HoldAsync`
- **Check again:** `MachineMutexTests.AMutexDisposedUnderItsHoldIsAnErrorOfTheHoldAndNotTheEndOfTheProcess`.

### A mutex name may hold one backslash, the one after `Global\`
.NET throws `DirectoryNotFoundException` for another. So a path is hashed before it becomes a name. An ordinary user needs no privilege to create a `Global\` name.
- **Holds for:** build 26300.10253, .NET 11.0.1
- **Relied on by:** `LockScopes`, `RootKey`
- **Check again:** `SessionLockTests.TheThreeScopesAreNamedInOnePlaceAndAllOfThemAreGlobal`. Create a mutex named `Global\a\b` to see the exception.

### Another user cannot open a mutex this user made
Windows gives the user, the system and the sign-in session access and nobody else. From Git Bash the administrators take the place of the sign-in session. Two users who share a folder would so get an error and no lock. So BrowserAI refuses a program or data folder outside the user's own profile.
- **Holds for:** build 26300.10253
- **Relied on by:** `InstallRootScope`
- **Check again:** create a `Global\` mutex and read its security descriptor. `InstallRootScopeTests` holds the refusal.

### Anyone can read a pipe with the default security, and anyone can take its name first
The default gives Everyone and Anonymous read access. BrowserAI's pipe admits only its own user and refuses other computers with `PIPE_REJECT_REMOTE_CLIENTS`. `FILE_FLAG_FIRST_PIPE_INSTANCE` refuses the start with access denied when the name is taken, so a second background learns that there is a first. The 255 of `PIPE_UNLIMITED_INSTANCES` is not a limit: 2,000 connections were held at once.
- **Holds for:** build 26300, .NET 11.0.1
- **Relied on by:** `NamedPipes.CreateStreamServer`, `BackgroundServer`
- **Check again:** `BackgroundServerTests.ASecondBackgroundOnTheSameNameFailsWithAccessDeniedAndTheFirstServesOn`. Read the descriptor of a pipe made without one for the default.

### Windows writes down who made a pipe, a mutex, a task or a folder
Its owner is the account of the process that made it, and the Administrators group when that process ran as administrator. An account without administrator rights cannot make an object that belongs to somebody else, so the owner tells another account's pipe from the user's own. A pipe opened for reading and writing may be asked for its owner through the same handle. `epmapper`, a pipe of Windows itself, belongs to the account NETWORK SERVICE and lets every user in, so it stands for a stranger's pipe in the tests.
- **Holds for:** build 26300
- **Relied on by:** `ObjectOwner`, `NamedPipes.OpenClient`, `MachineMutex.Create`, `ScheduledTasks`
- **Check again:** `ObjectOwnerTests` and `MachineMutexTests`.

### A pipe's server can act as its client, unless the client opens it otherwise
`ImpersonateNamedPipeClient` gives the server the client's rights after the first read. With `SECURITY_SQOS_PRESENT` and `SECURITY_IDENTIFICATION` in the open it only learns who the client is.
- **Holds for:** build 26300
- **Relied on by:** `NamedPipes.OpenClient`
- **Check again:** `ObjectOwnerTests.TheServerOfAPipeLearnsWhoTheClientIsAndCannotActAsHim`.

### A client that wrote and left before the server waited is reported with 232
`ConnectNamedPipe` answers `ERROR_NO_DATA`, and what the client wrote can still be read. A server that takes the answer for a failure stops listening.
- **Holds for:** build 26300, .NET 11.0.1
- **Relied on by:** `NamedPipes.WaitForClientAsync`, `BackgroundServer`
- **Check again:** `BackgroundServerTests.AClientThatLeftBeforeTheListenerWaitedKeepsNoOtherOut`.

## The Task Scheduler

A task starts BrowserAI's background, at sign-in and on request.

### What a task starts belongs to no AI app
It is a child of the scheduler's service and in none of the app's jobs, so it lives on when the app ends its servers, whichever way it does that. That is why a task starts the background. It also never sees the environment of whoever asked for the start, so settings travel as arguments in the task, and a running BrowserAI reads no variable of its own.
- **Holds for:** build 26300.10253, Claude Code 2.1.358, Codex CLI 0.180.0-alpha.5.1
- **Relied on by:** `SignInTask.ArgumentsFor`, `InstallerSettings`
- **Check again:** `HouseRuleTests.NoRunningBrowserAiReadsABrowserAiVariable` and `BackgroundProcessTests.HoweverAClientEndsItsServerTheSessionsBrowserPageAndProfileAreAsTheyWere`.

### A user can register a sign-in task without administrator rights, if the trigger names that user
A trigger for any user is refused with 0x80070005. `LogonType` is accepted only beside a `UserId`.
- **Holds for:** build 26300.10253
- **Relied on by:** `SignInTask.DefinitionFor`
- **Check again:** `SignInTaskTests.TheRealSchedulerKeepsTheTaskAndRemovesItAgain`.

### `IgnoreNew` starts one instance and answers every request with success
So the answer does not say whether a new background was started; whoever asked reads that from the pipe. A missing task answers 0x80070002 and a disabled one 0x80041326.
- **Holds for:** build 26300.9550
- **Relied on by:** `ScheduledTasks`, `PersonStart`, `BackgroundFinder`
- **Check again:** request a run twenty times at once and count the processes. `PersonStartTests` and `BackgroundFinderTests.TheTaskIsReadWithoutChangingItAndEachOfItsStatesIsNamed` hold the use.

### Only a run through COM can pass an argument into a task
`IRegisteredTask::Run` fills `$(Arg0)`. At sign-in the text `$(Arg0)` arrives as it stands, which is how the background knows that nobody asked for it.
- **Holds for:** build 26300.9550
- **Relied on by:** `SignInTask.StartedByArgument`, `ScheduledTasks.RunAsync`
- **Check again:** register a task that writes its arguments to a file, and start it at sign-in and through COM.

### Ending a task terminates its process after about a second
The scheduler first closes the process's top-level windows. What the process started lives on. So the background is asked to stop through its pipe and never through the task.
- **Holds for:** build 26300.9550
- **Relied on by:** `BackgroundStop`
- **Check again:** end a running task from the Task Scheduler and time the end of its process.

### A process that a task starts may not bring its own window to the front
`AllowSetForegroundWindow` fails with 5 in it. So in an installed BrowserAI the background opens neither the page nor a folder itself: the process that the person's click started does, after it has asked the background what to open. A browser that a task's process starts can still come to the front.
- **Holds for:** build 26200 for the process itself, build 26300.9550 for a browser it starts
- **Relied on by:** `PageOpener`, `PersonStart`
- **Check again:** let a task start a program that calls `AllowSetForegroundWindow` with its own id while another program is in front. It answers false, with error 5.

## Signing out

### Only a top-level window hears that the person signs out
A message-only window does not get `WM_QUERYENDSESSION` and `WM_ENDSESSION`, and a hidden top-level one does. Windows waits about five seconds for an answer. The background has such a window, so that it can close every browser in time.
- **Holds for:** Windows 11, as read in Microsoft's documentation. A real sign-out has not been tried.
- **Relied on by:** `SessionEndWindow`
- **Check again:** `BackgroundProcessTests.ABackgroundToldOfASignOutClosesEveryBrowserBeforeWindowsEndsIt` sends the messages. For the rest, sign out with a session open and read the log after signing in.

### The time of the sign-in tells two starts of Windows apart
`WTSQuerySessionInformationW` with `WTSSessionInfo` gives it as `LogonTime`. It belongs to the sign-in and not to the clock, so a sleep leaves it as it is. Fast Startup signs the person out and goes on with the old kernel: the time of the last start of Windows stays the same then, and the sign-in is another one. The session of the services has no sign-in, and its time is 0.
- **Holds for:** build 26300 for the call and its values. Microsoft's documentation says that the value is the time of the sign-in, and that Fast Startup signs every person out. Neither a sleep nor Fast Startup was tried.
- **Relied on by:** `WindowsSession.SignedInAt`, `BackgroundRecord`, `BackgroundFinder`
- **Check again:** note the value, let the PC sleep and compare. Then shut down with Fast Startup on, start, and compare again.

## Finding a browser that nobody owns

After a crash of the background a browser can be left behind. The sweep finds it by the path of its program and by the profile it uses, and never by the name of the program, because the person has browsers of their own.

### Chromium names its profile in the title of a hidden window
The class is `Chrome_MessageWindow` and the title is the profile's folder, with backslashes and without one at the end. An exact lookup ignores case and misses any other spelling. `EnumWindows` never lists such a message-only window; `FindWindowExW` with `HWND_MESSAGE` walks them. It sees only the windows of its own desktop, so BrowserAI starts no browser on another desktop.
- **Holds for:** build 26300.10253, Chromium 160.0.8195.19
- **Relied on by:** `MessageWindows`, `StraySweep`
- **Check again:** `MessageWindowTests` and `StraySweepTests.TheSweeperFindsARealBrowserItLaunchedItselfInTheInteractiveSession`.

### The walk over those windows stops early when a window goes
`FindWindowExW` then answers nothing with error 1400, which looks like the end of the list. The walk starts again when it reads that error.
- **Holds for:** build 26300
- **Relied on by:** `MessageWindows.Walk`
- **Check again:** `MessageWindowTests.ARealWalkFindsBothWindowsAndIsToldWhenItsPlaceHasGone`. What the walk does with it: `MessageWindowTests.AWalkThatLosesItsPlaceStartsAgainUntilItsBudgetIsUsedUp`.

### `GetWindowTextW` reads another process's title without asking that process
Microsoft's page says that it sends a message, which a hung browser would not answer. In fact Windows reads its own copy. Any program can give its window such a title, so a title is checked before a file call is made on it.
- **Holds for:** build 26300
- **Relied on by:** `MessageWindows.TitleOf`, `StraySweep.IsRootedLocalDriveLetterPath`
- **Check again:** `MessageWindowTests.ACrossProcessReadGetsTheRealNameFromAWindowThatSuppressesWmGetText`.

### The Restart Manager says which process has a file open
It gives the id and the start time, and takes about 0.6 seconds for each question. Firefox has no window that names its profile, so BrowserAI asks who holds `parent.lock`, and only when that file exists.
- **Holds for:** build 26300, Firefox 162.0
- **Relied on by:** `RestartManager.HoldersOf`, `FirefoxProfile`
- **Check again:** `FirefoxTests.AFirefoxWeLaunchedIsAttributedToItsSessionAndIsNotRegisteredForRestart`.

## Windows, links and input

### A link of BrowserAI's page is started by Explorer, and a folder it opens comes to the front
Firefox hands the link to Explorer, which starts BrowserAI with the right to the foreground. That process then opens the folder. In the trials a folder opened by another process came to the front too, and a dialog did not, even after the right was handed over.

That other process was started from a shell. One that the Task Scheduler started, as it does the background, was not tried. In use, a folder that such a background opened has stood behind the browser, and why was not found. So nothing says where a folder comes that the background itself opens, as it does in a build that is not installed.
- **Holds for:** build 26300.10253, Firefox 162.0.2
- **Relied on by:** `LinkStart`, `LinkScheme`, `ShellInterop`, `PageLinks`
- **Check again:** click a folder button on BrowserAI's page in Firefox. The folder comes to the front, and the process that opened it is a child of `explorer.exe`.

### Windows tells when the person last typed or moved the mouse, and which window is in front
`GetLastInputInfo` and `GetForegroundWindow` need no hook and cost microseconds. The time is a 32-bit count of milliseconds that starts again at 0 after 49.7 days, so two readings are compared by their difference as unsigned 32-bit numbers.
- **Holds for:** build 26300.9550
- **Relied on by:** `InputActivity`, `VisibleInputWatch`
- **Check again:** `VisibleInputWatchTests.TheComparisonHoldsAcrossTheTickCountWrappingToZero`.

### The size of the main screen can be read in real pixels, whatever the scale
`EnumDisplaySettingsW` answers in real pixels to every program. `GetSystemMetrics` answers the scaled size to one that does not say in its manifest that it knows about scaling. With no display named, the first answers for the one that the calling thread runs on. That was the main screen on a PC with three.
- **Holds for:** Microsoft's documentation, December 2026. It was not tried on a screen with a scale.
- **Relied on by:** `MainMonitor`
- **Check again:** on a screen at 150%, call both from a thread that was set to know nothing of scaling (`SetThreadDpiAwarenessContext` with -1).

### Memory that processes share is counted for each of them
The working set less its private part is a steady measure of it; the shared commit is not. The processor time of a job includes the processes that have ended. The page's figures are built on both. The private part comes from `PROCESS_MEMORY_COUNTERS_EX2`, which Windows 11 has from version 23H2, and version 22H2 has with its later updates. An older one refuses the question, and the page says that it could not measure.
- **Holds for:** build 26300.10253, Chromium 160.0.8195.19
- **Relied on by:** `ProcessUsage`, `PageUsage`
- **Check again:** read both figures every two seconds for an idle browser and compare how much they move.

### A desktop whose window memory is full kills Chromium without a word
The person's desktop has 20,480 KB for its windows. Windows tells that size and not how much is in use. When it is spent Chromium ends with 0x80000003 before its first window. So a test that lost a browser that way tries to make a window itself.
- **Holds for:** build 26200
- **Relied on by:** `DesktopHeapProbe`, in the suite
- **Check again:** on a desktop of its own, make windows with titles of 2,048 characters until it refuses, and start Chromium there.

## Notifications

### What a notification shows
| Part | Limit |
|---|---|
| Buttons | one row that never wraps; a long label is cut off, so buttons have to be few and short |
| Title | two lines |
| Text | four lines |
| Line | breaks after a space, a slash, or a hyphen with a letter behind it |

- **Holds for:** build 26300.9550 for the lines, build 26200 for the buttons
- **Relied on by:** `UpdateToastContent`, `BannerText` in the suite
- **Check again:** `UpdateToastContentTests.EveryToastsTextShowsWholeInItsBanner` holds the texts against measured widths. After a Windows update, raise the update notification once and compare it on the screen.

### Only a COM activator hears a click after BrowserAI has gone, with what was chosen
Windows starts the program registered for the application id with `-Embedding` and hands the click over. A click on a notification without an activator is lost, and a link in its place would lose the chosen value. A window opened from the click may come to the front. That somebody closed it with the X is told only to the process that raised it, while that runs.
- **Holds for:** build 26200
- **Relied on by:** `ToastActivatorRegistration`, `ToastActivation`
- **Check again:** `ToastActivationTests` for the registration. For Windows' part, raise the notification, end BrowserAI, click a button and read the log.

### A notification of the kind "reminder" stays until somebody acts on it
It needs a button that acts in the background, or Windows treats it as an ordinary one. Its texts can be changed in place without a new banner or sound. Windows answers `NotificationNotFound` once the person has dismissed it, and BrowserAI then stops counting down.
- **Holds for:** build 26300.9550
- **Relied on by:** `UpdateToasts`, `WindowsToastSurface.UpdateAsync`
- **Check again:** `UpdateToastsTests.TheCountdownStopsOnceWindowsNoLongerHasTheToast` holds the use. Raise one and watch the countdown for the rest.

### A new notification with the tag of an old one is often shown without a banner
In trials 58 of 77 replacements showed a banner, against 85 of 86 when each kind had its own tag and the others were removed first. Nothing tells that a banner was left out.
- **Holds for:** build 26300.9550
- **Relied on by:** `UpdateToastContent`, which gives each kind its own tag, and `UpdateToasts`
- **Check again:** replace a notification twenty times in each way and count the banners.

## The page on 127.0.0.1

The background serves BrowserAI's own page to the person's browser.

### No listener on 127.0.0.1 checks the `Host` header by itself
Kestrel answers a request for `attacker.example`, so a website could reach the page by pointing its own name at 127.0.0.1. `PageGate` admits only the page's own host, its secret token and its own origin. A request that is no proper HTTP never gets that far: Kestrel itself answers it with an empty 400 or 431.
- **Holds for:** .NET 11.0.1
- **Relied on by:** `PageGate`, `PageListener`
- **Check again:** `PageListenerTests.TheGateAdmitsOnlyTheTokenOurHostAndOurOriginAndRefusesEachRuleOnItsOwn` and `PageListenerTests.WhatKestrelRefusesItselfIsAnsweredEmptyAndReachesNoRoute`.

### A browser sends the cookies of 127.0.0.1 to every port
A cookie knows a host and a path and no port, and two ports of one host are the same site, so `SameSite=Strict` does not keep a cookie from another port either. Its path does: a cookie for `/x/` goes along only with addresses below `/x/`. So the page's cookie is for a path that begins with a random name.
- **Holds for:** RFC 6265, chapter 8.5
- **Relied on by:** `PageGate.CookiePath`
- **Check again:** `PageBrowserTests.InARealBrowserNoOtherServerOfThisPcIsSentThePagesCookie`. With `PageGate.CookiePath` set to `/` it has to fail.

### Any page may open a WebSocket to 127.0.0.1 and read what comes back
The rule that keeps a page from reading another origin's answers does not hold for a WebSocket. The server has to look at `Origin` itself. A page on another port of this PC is the same site, so a cookie whose path it knows goes along.
- **Holds for:** RFC 6455, chapter 10.2
- **Relied on by:** `PageGate`, which admits a WebSocket from its own origin only
- **Check again:** `PageServiceTests.ATabsStreamOpensForOurOwnPageAndForNobodyElse` holds what the gate does with one.

### Another program can take a port that a listener already has
Unless the socket asks for exclusive use, a second program of the same user can bind the same address. The page takes its last port again after a restart, because a browser remembers "always allow" for one origin, port included.
- **Holds for:** build 26300, .NET 11.0.1, Firefox 162.0.2
- **Relied on by:** `PageListener`, `PageListenerRecall`
- **Check again:** `PageListenerTests.NothingElseOfThisAccountCanTakeTheListenersAddress` and `PageServiceTests.TheListenerStaysUpWhileTheBackgroundRunsAndARestartTakesItsLastPortAgain`.

### Letting go of a WebSocket read resets the connection
What was sent last is then lost. So the page's stream sends its goodbye and waits for the browser's before it stops reading.
- **Holds for:** .NET 11.0.1, seen in BrowserAI and read in the source
- **Relied on by:** `PageService`
- **Check again:** let `PageService.SendUntilItGoesAsync` cancel its read right after the last send and run `PageServiceTests`.

### A tab may close itself only while it has one entry in its history
That holds for a tab that a browser opened from its command line. Once a link in it was followed, `window.close()` does nothing. So a tab that a newer one has replaced asks to close, and also says that it was replaced and can be closed.
- **Holds for:** Chromium 160.0.8195.19, Firefox 162.0
- **Relied on by:** `PageAssets`, `PageTabs`
- **Check again:** `PageBrowserTests.InARealBrowserThePageConnectsPostsThroughTheGateAndAsksToCloseWhenReplaced` holds that it asks. Open a page from the command line, follow a link in it and call `window.close()` for the rest.

## .NET on Windows

### An unhandled exception reaches the crash handler before anything is cleaned up
`FailFast` and a stack overflow run neither the handler nor any `finally`. So the log line of a crash is written in the handler, and it is absent for those two.
- **Holds for:** build 26300, .NET 11.0.1
- **Relied on by:** `ProcessLog`
- **Check again:** `ProcessLogTests.AnUnhandledExceptionStillLeavesItsLastLogLineOnDisk`.

### The next native call erases the last error
`Marshal.GetLastPInvokeError` survives ordinary code, but one `File.Exists` between the call and the reading sets it to 0. Read it in the next statement.
- **Holds for:** .NET 11.0.1
- **Relied on by:** every declaration with `SetLastError` under `Interop`
- **Check again:** let `OpenProcess` fail on process 4, call `File.Exists`, and read the error.

### A library beside the program is not found with the search path for Windows' own
Every Windows function is declared with `DllImportSearchPath.System32`, which keeps a planted file from being loaded. SQLite is a loose file beside the test host, so its declarations use `SafeDirectories`. Once a library is loaded the search path is not looked at again, which hides a wrong one.
- **Holds for:** .NET 10.0.11
- **Relied on by:** `Sqlite`
- **Check again:** put a small library beside a program and call it first through a declaration with `System32`. It is not found.

### Two Windows structures cannot be generated
The source generator refuses `NativeOverlapped` and `ComVariant` by value (SYSLIB1051), and CsWin32 refuses `OVERLAPPED` and `VARIANT` (PInvoke003). So BrowserAI writes both by hand. A field in the wrong place raises no error, so the suite compares every hand-written structure with Microsoft's metadata.
- **Holds for:** .NET SDK 11.0.101, CsWin32 0.3.382
- **Relied on by:** `NativeFile`, `TaskSchedulerInterop.Variant`
- **Check again:** `InteropLayoutTests.EveryStructHasTheSizeWindowsSaysItHas` holds the layouts. Replace one by the generated form and build to see the refusal.

### `Environment.TickCount64` stops while the PC sleeps
.NET 10 counted that time. So a wait measured with it counts only the time that the PC is awake, and the moment at which Windows started, worked out from it, is too late after a sleep. The timers of .NET stand still with it, and the timestamp of `TimeProvider.System` goes on.
- **Holds for:** .NET 11.0.1
- **Relied on by:** `AwakeClock`, `WindowsSession.StartedAt`, `BackgroundFinder`, `PersonStart`
- **Check again:** compare it with `QueryUnbiasedInterruptTime`, which leaves sleep out, and `GetTickCount64`, which counts it.

### A timer with a completion routine stops when the thread that set it ends
One without such a routine goes on, and one with a manual reset stays signalled after its first tick. Microsoft's page about `SetWaitableTimerEx` says both of the first case. BrowserAI's timer uses neither, because threads of the pool come and go.
- **Holds for:** build 26300.10253
- **Relied on by:** `CoalescableTimer`
- **Check again:** set a timer of 200 milliseconds in a thread that then ends, and count its signals for two seconds from another thread: ten without a routine, none with one.

### A timer can fire about two milliseconds early
By the clock of `TimeProvider.System` the moment has then not come yet. Code that looks at the clock in its timer has to set the timer again, or it waits for ever.
- **Holds for:** build 26300, .NET 10.0.12
- **Relied on by:** `RelayEngine`
- **Check again:** set a thousand one-shot timers and compare the clock at each with its due time.

## Not known

- **What another user of the same PC can do with the page's port.** By its design that user is refused without the token, and can take the port once BrowserAI has let it go. It takes a second account to try.
- **What happens to a session in a folder whose path is longer than 260 characters when Windows has `LongPathsEnabled` off**, as a new PC has it. BrowserAI does not look at that setting, and a trial takes a PC where it is off.
