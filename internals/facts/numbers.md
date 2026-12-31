<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# The numbers BrowserAI tunes

This page lists every number that somebody could tune, with what it governs, where it comes from and how to find out whether it is still right.

## How a row is written

- **Symbol**: the member that holds the number, as `Type.Member`.
- **Value**: what it holds. A time has a unit, a size is in `KiB` or `MiB`, and the rest is a plain number.
- **Governs**: what waits for it, stops at it or is cut at it.
- **Kind**: one of four.
  - **Measured**: the number is what a measurement gave.
  - **Derived**: it is computed from other rows, which the cell names.
  - **Chosen**: a judgement.
  - **Upstream**: somebody else's program or Windows sets it.
- **How to check it**: what to read or run, or what the number was weighed against. A judgement without any measurement has only its reason, and the cell says so.

The facts behind a row stand in the other pages of [this folder](README.md): the apps in [AI apps](ai-apps.md), the browsers in [Playwright](playwright.md), [Chromium](chromium.md) and [Firefox](firefox.md), Windows in [Windows](windows.md), and Velopack in [the installer](installer.md).

## What the tests hold

`NumbersIndexTests` compares this page with the code in every run:

- Every number in the six classes for times has a row, with the value that the code holds. The classes are `SessionTimes`, `ProcessBounds`, `UpdateBudgets`, `RelayConstants`, `ClientLimits` and `WordingTimes`.
- Every row names a member that exists and holds that value, and says its kind and how to check it.
- Every wait that a call of a tool can meet ends inside the limits of the apps.
- No other file under `src/` writes a time as a number. Zero and Windows' error codes are let through.

The test does not see a unit that a sentence picks by comparing `TotalMinutes` with a number, a time inside a text such as the script of the page, or a number that is no time. The last table is kept by hand for that reason.

Not listed: versions of protocols and schemas, codes and structure sizes of Windows and SQLite, limits that Windows sets, and the numbers of the test suite.

## Adding a number

Put a time in the class it belongs to, with a comment that names the member that reads it. Give the type that uses it a member with that value, so that the reason stands beside the code. Add the row here in the same commit. A number that is no time may stay where it is used, and gets a row when somebody could tune it.

## Sessions and browsers: `SessionTimes`

| Symbol | Value | Governs | Kind | How to check it |
|---|---|---|---|---|
| `SessionTimes.HiddenIdleMinutes` | `10` | After how many quiet minutes a session without a window closes its browser, when the call names no time | **Chosen** | Long enough for an AI to think between two calls, short enough that an unused browser does not hold memory. |
| `SessionTimes.VisibleIdleMinutes` | `60` | The same for a session with a window | **Chosen** | A person's keyboard and mouse in the window count as use, so an hour without either is a window that nobody uses. |
| `SessionTimes.BrowserIdlePeriod` | `10 min` | The standard time of `BrowserIdleTimer` | **Derived** from `SessionTimes.HiddenIdleMinutes` | Follows that row. |
| `SessionTimes.TraceViewerLinger` | `1 h` | How long Playwright's trace viewer goes on serving a folder after its last request | **Derived** from `SessionTimes.VisibleIdleMinutes` | Follows that row. The viewer does not say when its tab closes, so only quiet tells that nobody uses it. |
| `SessionTimes.ChromiumCookieCommitInterval` | `30 s` | What `SessionTimes.BrowserCloseCap` is computed from | **Measured** | Let a page set a cookie, kill the browser's whole job a set time later and look for the cookie: Chromium 160.0.8195.19 lost it up to 29.7 s and kept it from 30.6 s. Chromium's `sqlite_persistent_cookie_store.cc` names 30 seconds. |
| `SessionTimes.BrowserCloseCap` | `1 min` | How long a clean close may take before the browser server is ended, and how long `browserai_reinstall_browser` waits for whoever has the browsers in use | **Derived**: twice `SessionTimes.ChromiumCookieCommitInterval` | Follows that row; `CloseBoundsTests` holds it. |
| `SessionTimes.VisibleInputCheckInterval` | `2 s` | How often BrowserAI looks whether a person used a visible window | **Chosen** | Never measured. More than a second, which is what Microsoft asks of a timer that repeats. |
| `SessionTimes.VisibleInputCheckTolerance` | `1 s` | How late Windows may run that look, to join it with another timer | **Chosen** | Half the interval, so two looks are at most 3 s apart. |
| `SessionTimes.ChildInitializationHang` | `10 min` | How long the browser server may take to answer `initialize` before it counts as hung | **Chosen** | A start takes about half a second, and took 31 s once on a full processor. The 60 s of the .NET library failed 46 times in twenty runs of the suite without anything being wrong. |
| `SessionTimes.ChildStandardErrorDrain` | `2 s` | How long the error output of a session's browser server, and everything a browser's installer wrote, is read after the process ended | **Chosen** | Never measured. There is a bound because a process that it started can hold the pipe open. |
| `SessionTimes.ChildShutdown` | `5 s` | How long a browser server may take to end after its input closed, before its job is closed | **Chosen** | Close the input of one and time its end: up to 1.5 s in the slowest case. `CloseBoundsTests` holds the value. |
| `SessionTimes.ChildTreeEnd` | `30 s` | How long BrowserAI waits for every process of a closed job to be gone, and for a stray browser it ended | **Chosen** | Destroy sessions with a browser at work and time the last process: up to 2.29 s behind the browser server in 150 of them. |
| `SessionTimes.HeadedUserAgentAskBound` | `2 min` | How long asking Chromium for the user agent of a visible browser may take | **Chosen** | Time the ask on a busy machine: up to 21.5 s. It leaves three of the five minutes that Codex gives a call. |
| `SessionTimes.InstanceDirectoryYoungAge` | `5 min` | How new the folder of a BrowserAI process must be for a sweep to leave it alone | **Chosen** | Never measured. It covers the moment between making the folder and opening the marker in it. |
| `SessionTimes.InstanceDirectoryRemoval` | `2 s` | How long the background, when it ends, tries to remove its own folder while a file in it is open | **Chosen** | Never measured. What is left goes to the sweep of the next start. |
| `SessionTimes.DetachedWindowLook` | `15 s` | How often BrowserAI looks whether the window of a session without a conversation is still open | **Chosen** | Never measured. The price of a late look is one idle Node process for at most that time. |
| `SessionTimes.RenameBudget` | `30 s` | How long a reader waits for a file that is being replaced, a move waits for whoever has the old file open, the first entry of a session in the index waits for whoever has the new file open, and a destroy waits for whoever has the session's record open | **Chosen** | Two seconds failed under the full suite, after three tries. Look at it again only when it is ever reached; `SessionLockTests.TheGateOutlastsEveryWaitTakenInsideIt` holds it under `SessionTimes.PerDirectoryGate`. |
| `SessionTimes.TextRecordPatience` | `2 s` | How long a reader of a small text file of BrowserAI's own, such as the switch for agents' own code, waits for a program that holds it | **Chosen** | Never measured. Whoever asks waits as long when the file stays held, and the hook of an update, which reads such files too, has 15 seconds in all. |
| `SessionTimes.RenameRetryFirstDelayMilliseconds` | `5` | The first pause between two tries in those waits, in milliseconds; each next one is twice as long | **Chosen** | Never measured, and no reason is known. |
| `SessionTimes.RenameRetryLongestDelayMilliseconds` | `100` | The longest pause in those waits, in milliseconds | **Chosen** | Never measured, and no reason is known. |
| `SessionTimes.IndexMoveBudget` | `500 ms` | How long the rename over an entry that already stands in the session index is tried | **Chosen** | Never measured. Giving up costs nothing, because the entry that stands says the same. |
| `SessionTimes.IndexMoveRetryFirstDelayMilliseconds` | `5` | The first pause between two tries of that rename, in milliseconds; each next one is twice as long | **Chosen** | Never measured, and no reason is known. |
| `SessionTimes.IndexMoveRetryLongestDelayMilliseconds` | `50` | The longest pause between two tries of that rename, in milliseconds | **Chosen** | Never measured, and no reason is known. |
| `SessionTimes.IndexRecordPatience` | `2 s` | How long one look at the whole index waits for records that cannot be read, all of them together | **Chosen** | Never measured. A record is unreadable for milliseconds while a session is taken or destroyed, and one that stays so must not hold up a list for each entry. |
| `SessionTimes.IndexLitterAge` | `1 h` | How old a left-over file of the session index must be before a sweep removes it | **Chosen** | Never measured. Such a file normally lives for microseconds, and the age protects the one of a writer at work. |
| `SessionTimes.RecordReadRetryFirstDelayMilliseconds` | `5` | The first pause when a session's record cannot be read for a moment, in milliseconds; each next one is twice as long | **Chosen** | Never measured, and no reason is known. |
| `SessionTimes.RecordReadRetryLongestDelayMilliseconds` | `100` | The longest pause of that wait, in milliseconds | **Chosen** | Never measured, and no reason is known. |
| `SessionTimes.RecordReopenPatience` | `250 ms` | How long a reader goes on when SQLite cannot open a record that is there | **Chosen** | Read a record in a loop while another process destroys the session, and count the refusals. It is also how much later a folder without write access is refused, so it stays short. |
| `SessionTimes.ActionLimit` | `30 s` | How long Playwright tries one action on a page, such as a click, some text or a screenshot, before it says why it could not | **Derived**: `RelayConstants.AnswerWithin` less `RelayConstants.AnswerMargin` | Follows those rows; `NumbersIndexTests` holds the order. Playwright's own is 5 s, which screenshots and clicks passed in full runs of the suite. |
| `SessionTimes.NavigationLimit` | `75 s` | How long Playwright waits for a page to open | **Derived**: twice `RelayConstants.AnswerWithin` less `RelayConstants.AnswerMargin` | Follows those rows. Playwright's own is 60 s. |
| `SessionTimes.PageToolBudget` | `20 s` | How long BrowserAI waits for a tool of a web page | **Chosen** | It has to end before the 30 s of Playwright, `DEFAULT_PLAYWRIGHT_TIMEOUT` in `coreBundle.js`, which no setting changes. Tools that worked answered in about half a second. |
| `SessionTimes.FolderSizesFreshFor` | `1 min` | How old the measured size of the session folders may be before a listing measures again | **Chosen** | Never measured. A size is out of date at once while a browser writes, so this only spares a repeated listing the work. |
| `SessionTimes.TabRestorePoll` | `250 ms` | How often a resume of Firefox lists the tabs while Firefox opens them again | **Chosen** | One list takes milliseconds, and a tab took up to 1.8 s to come back. |
| `SessionTimes.TabRestoreQuiet` | `3 s` | How long the list of tabs must at least stay the same before a resume says what came back, also in a Chromium session that acts as a phone. After a start of the browser that took longer it is as long as that start | **Chosen** | Resume a session with one tab of a server that answers and one of a server that is gone, and time both. The second came 1.8 s after the launch. |
| `SessionTimes.TabRestoreWait` | `30 s` | The longest that such a resume waits for the tabs, counted from the first list. The look at which of them show Firefox's error page is a part of it | **Derived**: `RelayConstants.AnswerWithin` less `RelayConstants.AnswerMargin` | Follows those rows, so that the answer of a resume whose browser starts at once is still its first one. The slowest tab of that check took 1.8 s. |
| `SessionTimes.BrowserStartCap` | `5 min` | How long an init or a resume waits for the answers of the browser servers it starts, up to the list of the tabs, and with it every call that waits for that resume | **Chosen** | Longer than the 180 s in which Playwright gives up a launch by itself, so only a server that hangs reaches it. |
| `SessionTimes.ProvisioningStallCap` | `10 min` | How long the installation of a browser may write nothing | **Chosen** | It has to be longer than 470 s: that long Playwright's installer waits for its own lock without writing anything, before it gives up. Read `__dirlock` in `coreBundle.js`. A browser that waits for the install of another one is given `SessionTimes.ProvisioningLongestLook` more. |
| `SessionTimes.ProvisioningExtractionCap` | `1 h` | How long unpacking a browser and everything after it may take | **Chosen** | The worst case that was reckoned, not measured, is 42 minutes on a disk that other programs keep busy. `ProvisioningTests.AnUnpackingAsSlowAsABusyDiskMakesItIsNotStopped` holds that case. |
| `SessionTimes.ProvisioningPoll` | `1 s` | How often the installation of a browser is looked at, and how often a waiting call looks whether the browsers are free | **Chosen** | Never measured, and no reason is known. |
| `SessionTimes.ProvisioningRetryPause` | `5 min` | How long after a failed download the next call may start another | **Chosen** | Never measured. On a full disk or without a network the next download fails too, and one try can fetch the archive of 331 MB five times. |
| `SessionTimes.ProvisioningLongestLook` | `1 min` | The most time that counts between two looks at an installation | **Chosen** | Never measured. The clock goes on while the computer sleeps and the installer does not; `ProvisioningTests.AnInstallGoesOnAfterTheComputerSlept` holds what it is for. |
| `SessionTimes.WindowsProxyAnswer` | `30 s` | How long the start of a browser download waits for Windows to say which proxy it uses for one of the three sites, before it goes on with what is known | **Chosen** | Never measured. Windows answers at once from its settings; only a proxy script that it has to look for takes time. |
| `SessionTimes.UpstreamDownloadStallTimeout` | `30 s` | Nothing: how long Playwright waits for a silent connection while it downloads, kept to weigh our own bounds against | **Upstream** | Search `coreBundle.js` for `NET_DEFAULT_TIMEOUT`. |
| `SessionTimes.LookRecordPatience` | `5 s` | How long the note of a look waits for another writer of the record, before the look is answered without it | **Chosen** | Let two programs each add 1,000 rows to one record. The longest wait was 50 ms. |
| `SessionTimes.ResultKeptFor` | `1 h` | How long the result of a slow call can be fetched | **Chosen** | Never measured. A result can be large and stays in memory until it is fetched, so it may not stay for ever. |
| `SessionTimes.PerDirectoryGate` | `120 s` | How long a process waits for its turn on a session's folder, and the busy timeout of the session's record | **Chosen** | One turn can hold three waits of `SessionTimes.RenameBudget`, and this must be longer; `SessionLockTests.TheGateOutlastsEveryWaitTakenInsideIt` holds the sum. |

## Waits between processes: `ProcessBounds`

| Symbol | Value | Governs | Kind | How to check it |
|---|---|---|---|---|
| `ProcessBounds.HandOutBound` | `10 s` | How long a person's start goes on without a page before a box says that it is still waiting, counted over the whole start | **Chosen** | Never measured. The background may have to start, and its web server after it. |
| `ProcessBounds.LinkStartBound` | `30 s` | How long the start of a clicked folder link waits for the background's answer. When it runs out nothing opens, and a box and the log say so | **Chosen** | Never measured. It is long because a background on a busy PC still opens the folder, and after that time a person has clicked again. |
| `ProcessBounds.BackgroundBusyBound` | `2 s` | How long one look for the background waits while its pipe is busy | **Chosen** | Never measured. The relay looks again anyway. |
| `ProcessBounds.PipeBusyRetry` | `10 ms` | The pause before asking again for a busy pipe | **Chosen** | Never measured. A pipe is busy only until the background has made its next instance. |
| `ProcessBounds.BackgroundExitBound` | `2 s` | How long a relay waits for a background whose pipe closed to end, to read its exit code | **Chosen** | Never measured. A pipe closes as its process ends. |
| `ProcessBounds.SessionEndWindowLeaveBound` | `5 s` | How long BrowserAI waits for the thread that listens for a sign-out to stop | **Chosen** | Never measured. Stopping is one message. |
| `ProcessBounds.BackgroundRecordWriteBound` | `2 s` | How long a change of the background's record waits for another change to end, and then for a reader that has the file open | **Chosen** | Never measured. A read is one call. |
| `ProcessBounds.BackgroundAcceptRetry` | `1 s` | The pause after the background could not take a connection | **Chosen** | Never measured. Windows can refuse for want of memory, and asking at once adds to that. |
| `ProcessBounds.BackgroundRecordWriteRetry` | `20 ms` | The pause between two tries to replace the background's record | **Chosen** | Never measured, and no reason is known. |
| `ProcessBounds.BackgroundRecordLateRetry` | `10 s` | The pause between two tries of a background to write the record that it could not write when it started, and before it looks again at one that it wrote without the record's lock | **Chosen** | Never measured. A crash before the record is written goes unnamed, and a try costs one small file. |
| `ProcessBounds.BackgroundStopBound` | `45 s` | How long the uninstaller waits for the background to stop | **Chosen** | It has to leave room inside `ProcessBounds.VelopackUninstallHookLimit`; `RegistrationBudgetTests` adds the steps up. A hook that has spent time before the stop waits for what is left. |
| `ProcessBounds.PersonStartBound` | `150 s` | How long a start by a person waits for a background to open its pipe | **Derived**: half of `ClientLimits.StricterToolCall` | Follows that row, as `RelayConstants.HangBound` does: a relay calls a background without a pipe still starting for as long. Run the scheduled task and time the pipe: well under a second on a quiet PC. |
| `ProcessBounds.PersonStartAskAgain` | `30 s` | After how long without a pipe that start asks the Task Scheduler for the background again | **Chosen** | Never measured. An ask while the background before it still ends is answered with success and starts nothing, and closing its browsers can take that one up to a minute. |
| `ProcessBounds.PersonStartRecordInterval` | `1 s` | How often that start reads the background's record meanwhile, to tell a refused folder at once | **Chosen** | Never measured. At every look it would keep a background on a busy PC from writing the record. |
| `ProcessBounds.PersonStartUpdaterBound` | `30 s` | How long a start by a person waits for BrowserAI's updater to end before it starts a background | **Chosen** | Never measured. The updater that only starts BrowserAI is gone a moment later. |
| `ProcessBounds.PersonStartHungBound` | `150 s` | How long a background may leave a person's start without its page, before that start gives up, and ends the background when that answered nothing at all | **Derived**: half of `ClientLimits.StricterToolCall` | Follows that row. It is long because ending the background closes every browser. |
| `ProcessBounds.PersonStartAliveInterval` | `10 s` | The pause before a person's start that waits for its page asks whether the background answers at all | **Chosen** | Never measured. As often as `RelayConstants.ProbeInterval`: fifteen of them fit in `ProcessBounds.PersonStartHungBound`. |
| `ProcessBounds.PersonStartLookInterval` | `100 ms` | How often a person's start looks for the pipe | **Chosen** | Never measured, and no reason is known. |
| `ProcessBounds.ScheduledTasksCallBound` | `5 s` | How long one call to the Task Scheduler may take | **Chosen** | Time a registration, a run and a delete: at most 22 ms. Now and then one call in a full run of the suite gets no answer in this time, and nobody knows why. A start that is answered late can still come, and a hook waits for a late answer at its end. |
| `ProcessBounds.AfterUpdateAskBound` | `10 min` | How long the start after an update goes on asking the Task Scheduler for the background. A relay says for twice as long after the background's end that BrowserAI may still start by itself, because that start begins only when the update is installed | **Chosen** | Never measured. Nothing else brings BrowserAI back before the next sign-in, and nobody waits for that start to end, so it outlasts minutes in which a full PC starts nothing. |
| `ProcessBounds.AfterUpdateAskPause` | `5 s` | The pause between two of those asks | **Chosen** | Never measured. As long as `ProcessBounds.ScheduledTasksCallBound`. |
| `ProcessBounds.RegisterAiTimeout` | `30 s` | The time RegisterAI gets for one run outside a hook, as `--timeout` | **Chosen** | It is RegisterAI's own standard value: read `DefaultTimeoutSeconds` in its `CommandLine.cs`. A run takes 0.3 to 2.5 s on a quiet machine. |
| `ProcessBounds.RegisterAiBudget` | `32 s` | How long BrowserAI waits for that run, from the moment that Windows has started it | **Chosen** | Two seconds more than `ProcessBounds.RegisterAiTimeout`, for RegisterAI to stop its clients and answer. Change both together. |
| `ProcessBounds.RegisterAiOutputDrain` | `5 s` | The longest wait for RegisterAI's output after the run, never more than what is left of the run's wait | **Chosen** | Never measured. There is a bound because a process it started can hold the pipe open. |
| `ProcessBounds.RegisterAiInstallTimeout` | `20 s` | The time RegisterAI gets in the install hook | **Chosen** | Two seconds less than `ProcessBounds.RegisterAiInstallBudget`. |
| `ProcessBounds.RegisterAiInstallBudget` | `22 s` | The longest that the install hook waits for RegisterAI. With less than three seconds left it starts none | **Chosen** | What `ProcessBounds.VelopackInstallHookLimit` leaves after one call to the Task Scheduler and the margin; `RegistrationBudgetTests` adds it up. |
| `ProcessBounds.RegisterAiUninstallTimeout` | `5 s` | The least time RegisterAI gets in the uninstall hook | **Chosen** | Two seconds less than `ProcessBounds.RegisterAiUninstallBudget`. |
| `ProcessBounds.RegisterAiUninstallBudget` | `7 s` | The least that the uninstall hook waits for RegisterAI, after the longest stop of the background | **Chosen** | What `ProcessBounds.VelopackUninstallHookLimit` leaves: 60 less 45, 5 and 3. `RegistrationBudgetTests` adds it up. |
| `ProcessBounds.VelopackInstallHookLimit` | `30 s` | After how long Velopack kills the install hook | **Upstream** | Read the number in the call of `run_hook` in Velopack's `install.rs`. |
| `ProcessBounds.VelopackUpdateHookLimit` | `15 s` | After how long Velopack kills the update hook | **Upstream** | Read it in `apply_windows_impl.rs`, or let a hook wait: it is killed after 15.0 s. |
| `ProcessBounds.VelopackUninstallHookLimit` | `60 s` | After how long Velopack kills the uninstall hook | **Upstream** | Read it in `uninstall.rs`. Velopack's documentation says 30 s and is wrong. |
| `ProcessBounds.HookMargin` | `3 s` | What the longest path of every hook leaves free of Velopack's limit | **Chosen** | Never measured under load. It covers a few writes to the registry and to files, and the end of the process. The start is not in it, because a hook counts its time from the creation of its process. |
| `ProcessBounds.HookSlowAfter` | `5 s` | After how much time a hook writes into its log how long each of its steps took | **Chosen** | More than an ordinary step takes: in 85 hooks that the suite ran beside each other, none took more than 1.8 s. |
| `ProcessBounds.DataRootRemovalReserve` | `15 s` | What the uninstall hook keeps of its time for deleting the data after a *Yes* | **Chosen** | Never measured. Moving the folder aside is one step, and a deletion that is cut off is finished by the next background. |
| `ProcessBounds.DataRootMovePatience` | `2 s` | How long the uninstall hook waits for a program that has something of the data open, before it leaves the folder that is in use | **Chosen** | Never measured. A scanner lets a file go sooner, and it comes out of the 15 seconds in the row above. |
| `ProcessBounds.DataRootQuestionLeast` | `10 s` | The least time a person gets to answer whether the data goes; with less left nobody is asked | **Chosen** | Never measured. The question is a dozen lines. |
| `ProcessBounds.SavedTaskPatience` | `1 s` | How long a hook waits for a program that has `background-task.xml` open before it says that the copy could not be written | **Chosen** | Never measured. The update hook has 15 seconds in all; `RegistrationBudgetTests` adds this wait up too. |
| `ProcessBounds.ProgramReadPatience` | `1 s` | How long `BrowserAI.exe` is tried again when Windows does not let it be read, before no AI app is pointed at it | **Chosen** | Never measured. A scanner lets a file go sooner, and a hook takes it out of `ProcessBounds.HookMargin`. |
| `ProcessBounds.AfterAnotherPass` | `10 s` | How long after a hook, or after another process's registration, the background begins one of its own | **Chosen** | Velopack ends every process of the program after a hook. Read in the setup's log how long after the hook that is: up to 2.4 s with 930 processes running. |
| `ProcessBounds.RegistrationLockReopen` | `1 s` | How often a registration asks again for a lock that Windows does not let it open | **Chosen** | Never measured. A registration takes seconds. |
| `ProcessBounds.SettingsResetPatience` | `2 s` | How long the reset on the page *Your AI apps* waits for a program that has the settings file open | **Chosen** | Never measured. A person is waiting, and a scanner lets a small file go at once. |
| `ProcessBounds.PageListenerStopBound` | `5 s` | How long the web server of the page gets to stop, and how long the end of the page waits for its last record | **Chosen** | Never measured, and no reason is known. |
| `ProcessBounds.PageSwitchStopBound` | `32 s` | How long the end of the background waits for the last click on the switch for agents' own code | **Derived**: `SessionTimes.RenameBudget` plus `SessionTimes.TextRecordPatience` | Follows those rows. It runs beside the rest of the end, and `OwnCodeSwitchTests` holds it below `ProcessBounds.BackgroundStopBound`. |
| `ProcessBounds.PageRefusalPeriod` | `1 min` | How often at most the page's web server writes a refused request into the log. The others it counts | **Chosen** | Never measured. Enough to see that somebody asks and what for, and less than 1 MB a day. |
| `ProcessBounds.PageReadPatience` | `500 ms` | How long drawing the page waits for data it can do without | **Chosen** | Never measured. That data can wait behind the deletion of a large folder, and half a second does not feel like a page that hangs. |
| `ProcessBounds.PageRecallPatience` | `30 s` | How long the web server of the page waits at its start for the record of its last port and name | **Chosen** | Never measured. A small file on a disk that works is read in milliseconds. Without the record the page gets another address, and open tabs, bookmarks and "always allow" are lost for good. Only a person's start waits for it, far below `ProcessBounds.PersonStartHungBound`, and a stop of the background ends the wait. |
| `ProcessBounds.PageOpeningKept` | `10 s` | How long a trace that was opened waits for the tab that asked for it | **Chosen** | Never measured. The tab asks again after a second. A later click has to open the trace as it is then. |
| `ProcessBounds.PageStreamRetry` | `3 s` | The pause before an open tab connects again after its stream ended | **Chosen** | Never measured. Chromium waits as long for an event stream: `kDefaultReconnectDelay` in `event_source.cc`. |
| `ProcessBounds.PageTapPatience` | `500 ms` | How long the page waits for the click of a tap before it draws a new state | **Chosen** | A browser that waits for a double tap sends the click after 300 to 350 ms, as Chrome's documentation says. |
| `ProcessBounds.PageHoldsWatchPeriod` | `1 s` | How often the page looks for a new state while a tab is open | **Chosen** | Never measured. The countdowns on the page count in seconds. |
| `ProcessBounds.PageNamesInterval` | `1 min` | How often the page reads the names of the conversations again while a tab is open and nothing else changes | **Chosen** | Never measured. A new name may come a little late, and each time the records of every connected app are read. |
| `ProcessBounds.PageUsageInterval` | `2 s` | How often the use of processor and memory is read while a tab shows it | **Chosen** | Time one reading: 0.2 ms with one session, 0.8 ms with four. |
| `ProcessBounds.PageUsageWindow` | `2 min` | How far back the charts of that use reach | **Chosen** | Never measured. It is sixty readings. |
| `ProcessBounds.ShortestTimerPeriod` | `1 ms` | The shortest period of a `CoalescableTimer` | **Upstream** | Microsoft's page about `SetWaitableTimerEx`: the period is whole milliseconds, and zero means once. |
| `ProcessBounds.LogLockPatience` | `2 s` | How long a record waits for another BrowserAI that writes to the same file of the log, before it goes into the next file | **Chosen** | Never measured. One write of some hundred bytes takes microseconds. The bound is for a process that is suspended while it writes, and each other process meets it once. |
| `ProcessBounds.ProcessLogRetentionDays` | `30` | How many days an old file of the log is kept | **Chosen** | Never measured. |

## The update: `UpdateBudgets`

| Symbol | Value | Governs | Kind | How to check it |
|---|---|---|---|---|
| `UpdateBudgets.AbsoluteBudget` | `30 min` | The whole download of an update | **Chosen** | Compare the size of the full package, which [the installer page](installer.md#packing) gives, with what a slow line of 500 kbit/s carries in this time, 112 MB. |
| `UpdateBudgets.StallBudget` | `60 s` | How long that download may make no progress | **Chosen** | Velopack itself has no such bound: look for a timeout behind the response headers in its download code. |
| `UpdateBudgets.CheckBudget` | `15 min` | How long asking for a new version may take | **Derived**: `UpdateBudgets.CrashTripwire` less `UpdateBudgets.AbsoluteBudget` | Follows those rows. |
| `UpdateBudgets.CrashTripwire` | `45 min` | The outer end of one update pass, and of one "Install now" on the page | **Chosen** | Reaching it means that a bound inside it did not work, and that is a defect. |
| `UpdateBudgets.CheckInterval` | `10 min` | How often BrowserAI asks for a new version at most, also over crashes and restarts | **Chosen** | Velopack never asks by itself and does not limit how often it is asked. |
| `UpdateBudgets.ReadyToEndBound` | `10 s` | How long each relay may take to say that it can end, and then to end | **Chosen** | Never measured. A relay that does not answer puts the update off, and costs nothing more. |
| `UpdateBudgets.SessionsCloseBound` | `15 min` | How long "Install now" waits until every session is closed, before it installs nothing | **Chosen** | Never measured. It has to be longer than the limits inside one close together, just under ten minutes, which `UpdateTests.TheWaitForTheSessionsCloseLiesBetweenTheirOwnLimitsAndThePages` holds. |
| `UpdateBudgets.FailedUpdateFirstWait` | `10 min` | How long a version is left alone after an update that installed nothing, and how long BrowserAI waits before it looks again at an AI app that a start or a change on the page missed for time; twice as long after every further try | **Chosen** | Never measured. Every try of an update closes all of BrowserAI, so they must not follow each other quickly. |
| `UpdateBudgets.FailedUpdateLongestWait` | `8 h` | The longest that either wait gets | **Chosen** | Never measured. A program that is closed in the evening has let the update through by morning. |
| `UpdateBudgets.InstallFolderLookAgain` | `10 min` | How long after another program was found in the way of an update BrowserAI looks again | **Chosen** | Never measured. A look closes nothing and does not count as a try. |
| `UpdateBudgets.InstallFolderLookBound` | `30 s` | How long one look for such a program may take | **Chosen** | Time a look over the installed folder: up to 2.9 s for its 267 files on a busy computer. |
| `UpdateBudgets.UnfinishedLooks` | `3` | After how many looks in a row that did not get to their end an update goes on without one | **Chosen** | Never measured. Each costs a wait of ten minutes, and the update that then meets a program in the way fails and is tried again later. |
| `UpdateBudgets.ToastActivationBound` | `10 s` | How long the process that Windows starts for a click on the notification waits for that click | **Chosen** | Click a notification and time the start: 21 to 40 ms. |
| `UpdateBudgets.ToastTick` | `1 s` | How often the countdown in the notification is written | **Chosen** | It counts in seconds. |
| `UpdateBudgets.ToastCallBound` | `10 s` | How long a caller waits for Windows to answer about a notification | **Chosen** | Never measured, and no reason is known. |

## The relay: `RelayConstants`

| Symbol | Value | Governs | Kind | How to check it |
|---|---|---|---|---|
| `RelayConstants.AnswerMargin` | `15 s` | How far an answer stays from the shortest limit an app puts on one call | **Chosen** | Never measured. It covers the difference between two clocks and the way back of the answer. |
| `RelayConstants.AnswerWithin` | `45 s` | By when every call has an answer: its result, or `still_running` with what fetches the result later | **Derived**: `ClientLimits.DeepSeekHarnessToolCall` less `RelayConstants.AnswerMargin` | Follows those rows. |
| `RelayConstants.AnswerGrace` | `10 s` | How much longer the relay leaves the answer to a background that is alive | **Chosen** | Never measured. Only the background can say `still_running`, so it goes first, also when a busy PC makes it late. The last answer is still 5 s inside the shortest limit, which `NumbersIndexTests.EveryCallHasItsAnswerInsideTheShortestClientsLimit` holds. |
| `RelayConstants.HoldBound` | `45 s` | How long a call is held while there is no background | **Derived**: `RelayConstants.AnswerWithin` | Follows that row. |
| `RelayConstants.HangBound` | `150 s` | How long the background may be silent before the relay says that it hangs, and how long the background waits for the first message of a connection | **Derived**: half of `ClientLimits.StricterToolCall` | Follows that row. |
| `RelayConstants.SilentAfter` | `20 s` | After how much silence of the background the relay answers without `RelayConstants.AnswerGrace` | **Derived**: twice `RelayConstants.ProbeInterval` | Follows that row. |
| `RelayConstants.ProbeInterval` | `10 s` | How often the relay asks the background whether it is alive while a call is open | **Chosen** | Never measured. Fifteen of them fit in `RelayConstants.HangBound`, so one slow answer decides nothing. |
| `RelayConstants.LookWhileHolding` | `100 ms` | How often the relay looks for the background while it holds a call | **Chosen** | Run the scheduled task and time the pipe: 131 to 176 ms. The look should not add much to that. |
| `RelayConstants.LookWhileIdle` | `2 s` | How often the relay looks for the background while no call waits | **Chosen** | Never measured. Nothing waits for it, because the relay answers the first messages of an app by itself. |
| `RelayConstants.IdleCountdown` | `10 min` | How long after its last message a conversation still holds an update | **Chosen** | Never measured. The relay goes on after it. |
| `RelayConstants.FirstListBound` | `30 s` | How long a relay keeps its normal priority when the app does not ask for the tools | **Derived**: the longer of `ClientLimits.CodexStartup` and `ClientLimits.ClaudeCodeStartup` | Follows those rows. |
| `RelayConstants.ToolListTimeToLive` | `0 s` | How long an app may keep the list of tools without asking again | **Chosen** | The next relay can be another version with other tools. Claude Code asked again also when it was told an hour. |
| `RelayConstants.RecordedListBound` | `10 s` | How long the first call of an app that did not ask for the tools waits for the record of the list it had before | **Chosen** | Never measured. The record is one small file, which the relay begins to read before the app's first message. Running out costs the app one refusal, so it is long enough for a disk that other programs keep busy, and leaves the call most of its 45 s. |
| `RelayConstants.LastWordsBound` | `500 ms` | How long a relay that ends waits until what it still had to tell the background is written, and after an update's end until its tool list is recorded | **Chosen** | Never measured. Only a background that hangs lets it run out, and Claude Code ends a server by force [1 to 3 s](ai-apps.md) after it closed its input. |
| `RelayConstants.ActivityReportGap` | `1 s` | The least time between two reports of activity to the background | **Chosen** | The page and the notification count in seconds. |

## The limits of the apps: `ClientLimits`

How to check these, with a stand-in server that answers late, is in [AI apps](ai-apps.md).

| Symbol | Value | Governs | Kind | How to check it |
|---|---|---|---|---|
| `ClientLimits.CodexToolCall` | `300 s` | How long Codex waits for one call | **Upstream** | Hold a call for 330 s: Codex gives it up at 300.0 s and sends `notifications/cancelled`. |
| `ClientLimits.ClaudeCodeToolCall` | `30 min` | How long Claude Code waits for one call | **Upstream** | Never answer a call: it is given up after 1,800 s without an answer or progress. Quicker: set `timeout` in the server's entry to 5,000 and hold a call for 10 s. |
| `ClientLimits.DeepSeekHarnessToolCall` | `60 s` | How long DeepSeek Harness waits for one call, the shortest of the three | **Upstream** | Hold a call for 67 s: it is given up at 60.1 s. In its source it is `DEFAULT_TOOL_CALL_TIMEOUT_MS`. |
| `ClientLimits.StricterToolCall` | `300 s` | What `RelayConstants.HangBound`, `ProcessBounds.PersonStartBound` and `ProcessBounds.PersonStartHungBound` are computed from | **Derived**: the shorter of `ClientLimits.CodexToolCall` and `ClientLimits.ClaudeCodeToolCall` | Follows those rows. DeepSeek Harness is left out, because no call waits for these two bounds. |
| `ClientLimits.CodexStartup` | `30 s` | How long Codex waits for a server to start; it tries twice | **Upstream** | Let a server answer after 15 s and after 35 s: the first is ready and the second fails at 30.0 s. |
| `ClientLimits.ClaudeCodeStartup` | `30 s` | How long Claude Code waits for a server named with `--mcp-config` before its first request | **Upstream** | Let a server take 10 s and 35 s: only the tools of the first are in the first request. |

## Where a sentence changes its unit: `WordingTimes`

| Symbol | Value | Governs | Kind | How to check it |
|---|---|---|---|---|
| `WordingTimes.Minute` | `1 min` | Below it the progress of a download counts in seconds, and from it in minutes and seconds | **Chosen** | It changes only with the wording. |

## Sizes, counts and lengths

These stay in the type that uses them.

| Symbol | Value | Governs | Kind | How to check it |
|---|---|---|---|---|
| `ClientTruncationBudget.Characters` | `2,048` | The longest text about the server or a tool that BrowserAI sends, in UTF-16 characters | **Upstream** | Send Claude Code texts of growing length and read what the model gets. It cuts at 4,096 now, and at 2,048 in older versions; `ModelSurfaceTests` holds the lower one. |
| `ClientTruncationBudget.ErrorResultCharacters` | `10,000` | The longest refusal that BrowserAI writes | **Chosen** | Answer a call with errors of growing length: 11,000 characters pass whole in Claude Code and Codex, and 12,000 are cut. |
| `ScreenshotLimit.LargestFaithfulSide` | `16,384` | The largest side in pixels of a screenshot that Chromium takes whole; a larger one is refused | **Measured** | Take a full-page screenshot of a page 16,384 pixels high and one of 16,385, and look at the lowest line. |
| `ScreenshotLimit.HeadBytes` | `64 KiB` | How much of a picture is read to find its size | **Chosen** | Never measured. A PNG needs 24 bytes, and a JPEG of Chromium a few hundred. |
| `JsonLinesTransport.LongestAnswer` | `128 MiB` | The longest answer that is taken from a browser server; a longer one is thrown away while it is read, and ends its call | **Chosen** | The largest answer that is any use is a picture of a whole page. In the standard window, 1,920 pixels wide, and as high as `ScreenshotLimit.LargestFaithfulSide`, it has 94 MB when nothing in it can be compressed, and 126 MB as text. No answer in the tests has more than a few MiB. |
| `JsonLinesTransport.KeptForTheNextLook` | `256` | How many bytes of a line that is thrown away are looked at again with the next ones, so that an id that two reads cut in half is found | **Chosen** | It has to be longer than an id of a call with its name and quotes, which has about 30. |
| `LineCutter.ReadSize` | `16 KiB` | How much is read at a time from an app, a background or a browser server | **Chosen** | Time a line of 50 MiB from memory through `LineCutter`: 1.1 to 1.6 s in pieces of 4 KiB, 0.05 to 0.07 s in these, and 0.02 to 0.04 s in pieces of 64 KiB. |
| `ViewportSize.Smallest` | `200` | The smallest side of a viewport, in pixels | **Chosen** | Never measured. In a few pixels a page has no layout. |
| `ViewportSize.Largest` | `4,096` | The largest side of a viewport, in pixels | **Chosen** | Never measured. A screenshot is not made smaller, and a model refuses one that is too large. |
| `CanonicalPath.AncestorWalkLimit` | `64` | How many folders up BrowserAI looks for one that exists, to find the real name of a path | **Chosen** | Never measured. Past it the path is used as it is. |
| `VolumeIdentity.SubstitutionChainLimit` | `8` | How many `subst` drives may stand behind one path | **Chosen** | Never measured. Windows lets such drives form a circle, so there has to be an end. |
| `InstallRootScope.AncestorWalkLimit` | `64` | The same walk for the data folder | **Chosen** | As `CanonicalPath.AncestorWalkLimit`; the two are apart on purpose. |
| `ImageSpellings.AncestorWalkLimit` | `64` | The same walk for the path of a browser's program | **Chosen** | As `CanonicalPath.AncestorWalkLimit`; the two are apart on purpose. |
| `PageTools.SanitisedMaximumLength` | `64` | Where Playwright cuts the name of a web page's tool | **Upstream** | Read `sanitizeToolName` in `coreBundle.js`. |
| `SessionErrors.ReplayedPurposeLength` | `300` | How much of a session's purpose a refusal repeats | **Chosen** | Never measured. It limits the answer and not what is kept. |
| `SessionIndex.MaximumEntryBytes` | `128 KiB` | The longest file of the session index that is read | **Chosen** | Never measured. A path has at most about 32,767 characters, and this holds any of them. |
| `SessionInventory.SavedLoginReadLimit` | `32 MiB` | The largest JSON file that is read to see whether it is a saved login | **Chosen** | Save a login and look at its size: 278 bytes for one site with one cookie. |
| `HeadedUserAgent.FailedAsksInARow` | `3` | After how many failures BrowserAI stops asking one Chromium for its user agent | **Chosen** | Never measured. One failure says nothing, and each can cost two minutes. |
| `FolderContents.CountedAtMost` | `1,000` | How many files `browserai_init` counts in a folder that is not empty | **Chosen** | Never measured. It is enough to tell a project from a stray file, and the call waits for it. |
| `ReplacedProgramFolder.HighestNumber` | `100` | The highest number behind the name of a session that is put back beside a taken place | **Chosen** | Never measured. When Windows answers for no name at all, there has to be an end. |
| `NestedSessions.LookedAtMost` | `10,000` | How many files and folders `browserai_init` looks at for other sessions in a folder that is not empty | **Chosen** | Never measured. The call waits for it, and the index knows most of what lies deeper. |
| `NestedSessions.NamedAtMost` | `20` | How many sessions such an answer names one by one; it always counts them all | **Chosen** | Never measured. |
| `SessionStore.MostStatements` | `1,000,000` | How many statements a session's record may hold before it is refused | **Chosen** | Never measured. An opening writes a handful. |
| `SessionStore.MostLogRows` | `100,000,000` | How many calls its log may hold before it is refused | **Chosen** | Never measured. It is a call every second for three years. |
| `SessionStore.MostReadAtOnce` | `256 MiB` | How much text one read of a record returns before it is refused | **Chosen** | Never measured. One failed call can hold a very long error, and this holds any that was seen. |
| `LockFile.LongestFile` | `16 KiB` | The longest `browserai.lock` that is read; a longer one is refused as somebody else's | **Chosen** | Look at the size of one: about a hundred bytes. |
| `SessionAnswers.SurvivorsNamed` | `20` | How many files that could not be removed `browserai_destroy` names; it always counts them all | **Chosen** | Never measured. |
| `CatchUpText.PageSize` | `100` | How many entries of the log one page of `browserai_catch_up` holds, after the first | **Chosen** | Never measured. |
| `CatchUpText.FoldersNamedPerKind` | `3` | How many folders `browserai_catch_up` names for one kind of files | **Chosen** | Never measured. BrowserAI's own tools write one kind into one folder. |
| `CatchUpText.FoldersInTheBreakdown` | `10` | How many folders named by a call or a page get a line of their own | **Chosen** | `CatchUpTests.HundredsOfFoldersAreTheLargestOfThemAndOneLineForTheRest` holds an answer about 300 folders inside what Codex passes on. |
| `CatchUpText.SavedLoginNamesLength` | `1,000` | How many characters go to the names of saved logins | **Chosen** | It is a twelfth of what Codex passes on, about twenty names. |
| `CatchUpText.PageOneLength` | `11,900` | How long the first page of `browserai_catch_up` may be, in characters | **Chosen** | Answer a call in Codex with texts between 11,500 characters, which pass whole, and 12,000, which are cut. Nobody tried a length in between. |
| `CatchUpText.LogOnPageOne` | `4,500` | How much of that page the log gets, the errors of failed calls aside | **Chosen** | Never measured. It is about 25 to 30 entries, and the rest is for the folder. |
| `CatchUpText.FailuresOnPageOne` | `1,000` | The least room the errors of failed calls get on that page before what is said about the folder is shortened for them | **Chosen** | Never measured. |
| `PageGate.MaximumBody` | `64 KiB` | The largest request that changes something on the page | **Chosen** | Never measured, and no reason is known. |
| `PageGate.TokenBytes` | `32` | How many random bytes are in the token of the page | **Chosen** | 256 bits cannot be guessed. |
| `PageGate.TokenCharacters` | `43` | How many characters that token has | **Derived** from `PageGate.TokenBytes` | 256 bits in characters of 6 bits. |
| `PageListener.MaximumConnections` | `64` | How many connections the web server of the page holds, without the streams of open tabs | **Chosen** | Never measured. A browser opens at most 6 to one address: `client_socket_pool_manager.cc` in Chromium. |
| `PageListener.LoggedCharacters` | `200` | How much of a refused request's method and address goes into the log | **Chosen** | Every address that BrowserAI hands out for the page itself is shorter once its token and name are cut. |
| `ProxyLog.LoggedCharacters` | `2,000` | How much of a text that a caller sent goes into one line of the log | **Chosen** | A refusal that quotes nothing long has to fit: the longest texts in `SessionErrors` that this line gets have about 1,100 characters, and a path or two comes with them. |
| `TabStream.MaximumWaitingEvents` | `32` | How many events may wait for one tab of the page before its connection is ended | **Chosen** | A minute of readings of the processor and memory. Never measured. |
| `PageListener.MaximumHeaderBytes` | `32 KiB` | How large the headers of a request to the page may be | **Chosen** | Kestrel's own limit: `MaxRequestHeadersTotalSize` in `KestrelServerLimits.cs` of ASP.NET Core. It leaves room for the cookies that other servers on `127.0.0.1` set. |
| `LinkScheme.LongestLink` | `512` | The longest link of the page that BrowserAI opens | **Chosen** | Never measured. The link to the data folder has 79 characters. |
| `PageAssets.MapMinimumWidth` | `1200` | The narrowest window in which the page draws the map of the conversations | **Chosen** | Add the least widths in the stylesheet up: 1,178 pixels, and the rest is for a scrollbar. |
| `NamedPipes.OutBufferBytes` | `64 KiB` | How much a pipe holds in each direction before the writer waits | **Chosen** | Never measured for what goes through it now. |
| `RollingFileWriter.FilesForEverything` | `12` | How many files of the log a day fills with lines of every level: 96 MiB | **Chosen** | Look at the sizes in the `logs` folder. A day with many agents and the tests of BrowserAI beside them wrote 13 MB. |
| `RollingFileWriter.FilesForWarnings` | `16` | How many files a day takes in all, the last four for warnings and errors: 128 MiB | **Chosen** | Follows the row above. |
| `RollingFileWriter.FilesTried` | `3` | How many files in a row that cannot be opened one line of the log tries | **Chosen** | Never measured. One file is held at a time, by an editor or a backup. |
| `RollingFileWriter.MaxBytesPerFile` | `8 MiB` | At what size the log starts a new file, and the longest line it takes | **Chosen** | Never measured. Small enough to open in an editor. |
| `LockScopes.PerDirectoryHashLength` | `32` | How many characters of the hash of a folder's path name its lock | **Chosen** | 128 bits. Two folders with the same one would only wait for each other. |
| `BackgroundServer.FirstFrameLimit` | `64 KiB` | The longest first message that the background takes | **Chosen** | Never measured. A greeting has a few hundred bytes. |
| `MessageWindows.RestartBudget` | `5` | How often the walk over all windows starts again when a window disappears under it | **Chosen** | Never measured. It has to end on a machine where windows come and go all the time. |
| `RestartManager.MaximumHolders` | `256` | How many programs that have one file open are listed | **Chosen** | Never measured. The normal answer is one. |
| `UpdateCheckStampFile.QuotedLength` | `40` | How much of an unreadable time of the last update check the log quotes | **Chosen** | Never measured, and no reason is known. |
| `ClaudeCodeTitle.Window` | `64 KiB` | How much of the start and the end of a Claude Code record is read for the title | **Upstream** | The session list of the VS Code extension reads as much: look for 65536 in its `extension.js`. |
| `ClaudeCodeTitle.PromptWidth` | `200` | Where a first message that serves as a title is cut | **Upstream** | Read `extension.js` of the VS Code extension. |
| `ClaudeCodeRecords.SlugWidth` | `200` | Where Claude Code cuts the name of a project's folder of records and adds a hash | **Upstream** | Start Claude Code in a folder with a path of more than 200 characters and read the name under `projects`. |
| `ConversationName.TabWidth` | `25` | How much of a title the notification shows | **Upstream** | A tab of the VS Code extension shows as much: read `index.js` of its webview. |
| `CodexThreads.RolloutHead` | `1 MiB` | How much of a Codex record is read for the first message | **Chosen** | Find the first `UserMessage` in some records: it began at about 100,000 bytes, behind the instructions. |
| `UpdateToastContent.NamesSpelledOut` | `2` | How many conversations of one kind the notification names before it counts the rest | **Chosen** | Never measured. Two titles already make a long line. |
| `UpdateToastContent.HoldersLineCharacters` | `54` | The longest line about who holds the update that a notification shows whole | **Measured** | Show a notification with a longer line and read where it is cut. The count holds only for text such as *In use by 3 agents and 2 hidden browsers*. |
| `UpdateToastContent.ReconnectLines` | `3` | How many lines the notification has for how to connect again | **Upstream** | Microsoft gives the texts below the title four lines, and one is taken. `UpdateToastContentTests` holds the sum. |
| `UpdateToastContent.DescriptionLineCharacters` | `50` | How many characters count as one of those lines | **Chosen** | The longest line that was shown whole had 52. `UpdateToastContentTests` measures every line in every run. |
| `BrowserProvisioner.InstallerTailCharacters` | `800` | How much of the end of a failed installer's output is kept, and how much of its error line | **Chosen** | Never measured. The error line is kept beside the end, whatever its place. |
