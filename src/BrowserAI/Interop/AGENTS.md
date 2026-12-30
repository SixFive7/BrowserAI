<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# `Interop\`: the calls into Windows

For whoever adds or changes a `[LibraryImport]` declaration. The rules hold for all three folders of this name: this one, `src/BrowserAI.Core/Interop` and `src/BrowserAI.Page/Interop`. Look there first; the call you need may exist. The declarations for SQLite are in [`Storage\`](../Storage/AGENTS.md) and find their library another way.

## Processes

- **A process is its pid and its creation time together.** Windows gives a pid to a new process within seconds, so a pid alone can name a stranger. Compare through `ProcessLiveness`. `ProcessLivenessTests.EveryProcessHandleOpenedInTheProductIsPairedWithACreationTimeRead` fails when a handle is opened by pid with no creation time read beside it. A new way to read that time goes into the test's list `Pairings`; add it only when it says who the process behind the handle is.
- **A browser is found by the full path of its program, never by a name such as `chrome.exe`**, because the user's own browser has that name too. `build/BannedSymbols.txt` and `NeverByImageNameTests` stop the known ways. Neither sees a new native declaration that lists processes by name: that one is up to you.
- **A process that is held open is a `HeldProcess`.** What can be done with it is what `BrowserProcesses` opened it for: one that was opened to end it cannot be waited on, and one that was opened to wait on it cannot be ended.
- **BrowserAI ends only processes in a job it made, or one whose path and creation time it has checked.** `JobObjectTests` and `JobContainmentTests` hold the job.
- **A program is started without a window.** `HouseRuleTests.EveryProcessLaunchInTheTreeSuppressesTheConsoleWindow`.

## Names that another account can take

- **A pipe, a mutex or a task that is found under BrowserAI's name is asked whose it is before it is used**, through `ObjectOwner`. Open a pipe with `NamedPipes.OpenClient` and a mutex with `MachineMutex`, which do so. `ObjectOwnerTests` and `MachineMutexTests` hold these two; nothing sees a third way.

## Declarations

- **Every declaration here carries `[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]`**, so that a DLL of the same name beside the program is never loaded. `HouseRuleTests.EveryNativeDeclarationLooksForItsLibraryInTheOnePlaceItIsIn`.
- **A call into `kernel32.dll` that more than one class makes is declared once, in `Kernel32`**, and used through `using static BrowserAI.Interop.Kernel32;`. A process goes in as a `SafeHandle`.
- **Read `Marshal.GetLastPInvokeError()` in the statement after the call**, and only for a declaration with `SetLastError = true`. A call such as `File.Exists` in between sets it to 0, and without the flag it is 0 or an old value; the log then says that nothing was wrong. `HouseRuleTests.WindowsLastErrorIsReadRightAfterTheNativeCallItIsAbout` sees a call in between, and not a property that makes one.
- **Never wait on a handle with a blocking call.** `HandleWaits.WhenSignaledAsync` waits without holding a thread. `build/BannedSymbols.txt` stops the .NET ways and cannot see a native wait function; `StarvedPoolTests` runs the waiting paths with one worker.
- **A handle goes into a call as its `SafeHandle`, never as its number.** Another thread can close the handle at any moment, and Windows gives the number to something else. Where only a number will do, as in native memory, `DangerousAddRef` and `DangerousRelease` stand around its use. `HouseRuleTests.EveryRawHandleIsRefCounted` sees that a file which reads a number has such a pair, not that it stands in the right place.
- `AllowUnsafeBlocks` is on for the declarations and for handing them a buffer, and for nothing else.

## Structs and interfaces

A wrong field or slot raises no error: the call succeeds and does something else. So have each one compared with Microsoft's own description.

| What you write | What compares it | What you add |
|---|---|---|
| A struct | `InteropLayoutTests.EveryStructHasTheSizeWindowsSaysItHas` and `.TheFieldsThatCarryPaddingSitWhereWindowsPutsThem` | Its name in `tests/BrowserAI.Tests/NativeMethods.txt` and a line in the list `Structs` of that test. A struct that is not in the list is compared with nothing |
| A field or flag of `STARTUPINFO` | `HouseRuleTests.EveryStartupInfoFieldIsPairedWithTheFlagThatMakesWindowsReadIt` | Both halves: a field without its flag is ignored, and a flag without its field promises Windows a value nobody set |
| A COM interface | `InteropLayoutTests.EveryHandWrittenComInterfaceDeclaresWindowsSlotsInWindowsOrder` | Its name in `NativeMethods.txt` and a line in the test |
| A Windows Runtime interface | `ToastInteropTests.EveryWindowsRuntimeInterfaceDeclaresWindowsSlotsInWindowsOrder` | A line in the test |

The declarations stay written by hand. Not taken: CsWin32 in the product; the tests use it as the description to compare with.

## One thing Windows does not document

`MessageWindows` reads the title of Chromium's hidden message window, which is the path of the profile that browser has open. By its documentation `GetWindowTextW` answers nothing for such a window of another process; it does answer. `MessageWindowTests` fails when that ends, and `InternalWindowText` is the documented second way. Never send the window a message for it: a browser that hangs would not answer. Firefox has no such window; `FirefoxProfile` finds its owner through the profile's lock.
