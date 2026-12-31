<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# What BrowserAI relies on in Windows: processes

This page lists how Windows starts, ends and connects processes, and how .NET does so on Windows, where BrowserAI's code or tests depend on it. Files, windows, notifications and the page are on [the Windows page](windows.md).

Each heading is a fact. Under it stand the version it was last checked with, what relies on it, and how to check it again.

[The page about this folder](README.md) explains the words. A **child** is a program that another one started. "Build 26300" is Windows 11 build 26300.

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
- **Check again:** `JobObjectTests.TheProductAssignsThroughTheAttributeListAndNeverAfterTheFact` and `JobObjectTests.TheTransportsOwnJobHoldsItsChildAndIsConfiguredTheSameWay`.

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
- **Relied on by:** `StandardInput.IsAPipe`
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
- **Relied on by:** `ProcessLiveness.IsAlive`, `HeldProcess.TryTerminate`, `LockFileHolder`, the `pid=` field of every log line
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

### `TASK_CREATE` leaves a task that is there as it is, and answers 0x800700B7
Microsoft does not name that number. `TASK_CREATE_OR_UPDATE` replaces the task, and enables one that a person has disabled when the definition says so. So a missing task is made with the first.
- **Holds for:** build 26300.10253
- **Relied on by:** `ScheduledTasks.RegisterMissingAsync`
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
- **Holds for:** Windows 11, as read in Microsoft's documentation
- **Relied on by:** `SessionEndWindow`
- **Check again:** `BackgroundProcessTests.ABackgroundToldOfASignOutClosesEveryBrowserBeforeWindowsEndsIt` sends the messages. For the rest, sign out with a session open and read the log after signing in.

### The time of the sign-in tells two starts of Windows apart
`WTSQuerySessionInformationW` with `WTSSessionInfo` gives it as `LogonTime`. It belongs to the sign-in and not to the clock, so a sleep leaves it as it is. Fast Startup signs the person out and goes on with the old kernel: the time of the last start of Windows stays the same then, and the sign-in is another one. The session of the services has no sign-in, and its time is 0.
- **Holds for:** build 26300 for the call and its values. Microsoft's documentation says that the value is the time of the sign-in, and that Fast Startup signs every person out
- **Relied on by:** `WindowsSession.SignedInAt`, `BackgroundRecord`, `BackgroundFinder`
- **Check again:** note the value, let the PC sleep and compare. Then shut down with Fast Startup on, start, and compare again.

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
.NET 10 counted that time. So a wait measured with it counts only the time that the PC is awake, and the moment at which Windows started, worked out from it, is too late after a sleep. The timers of .NET stand still with it, and the timestamp of `TimeProvider.System` goes on. It counts from the start of Windows, so every process reads the same.
- **Holds for:** .NET 11.0.1
- **Relied on by:** `AwakeClock`, `RelayProtocol.Arrived`, `WindowsSession.StartedAt`, `BackgroundFinder`, `PersonStart`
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

- **What a real sign-out does to an open session.** The messages and the five seconds are from Microsoft's documentation, and the test sends the messages itself.
- **What a sleep and Fast Startup do to the time of the sign-in.** That is from the documentation as well.
