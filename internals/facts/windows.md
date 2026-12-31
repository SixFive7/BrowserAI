<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# What BrowserAI relies on in Windows

This page lists how Windows behaves where BrowserAI's code or tests depend on it, so that a builder does not undo a choice whose reason cannot be seen in the code.

Each heading is a fact. Under it stand the version it was last checked with, what relies on it, and how to check it again. The installer has a page of its own, [installer.md](installer.md).

[The page about this folder](README.md) explains the words. "Build 26300" is Windows 11 build 26300.

## Files and folders

### A rename over a file is refused while anyone has that file open, whatever they share
.NET throws `UnauthorizedAccessException`, which is not an `IOException`. A virus scanner or a reader passing by is enough. During the rename an open can be refused as well, and for a moment the name can be absent. So the rename is tried again until the holder has gone, and a reader does not take one absence for a deletion.
- **Holds for:** build 26300, .NET 11.0.1
- **Relied on by:** `FileSystemThread.ReplaceFileAsync`, `TextRecord.ReadAsync`, `RenameWindow`, `SessionIndexEntryState.RecordInFlight`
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
- **Relied on by:** `InstallFolderLook`, `FileUsers`, `MaintenanceLock.IsHeldByAReinstallAsync`, `FileIdentity.Hold`
- **Check again:** `InstallFolderLookTests`, which holds each answer beside a real rename, and `FileIdentityTests`.

### A running browser keeps its folder from being renamed or deleted
That holds for the revision's folder and for the folder of all browsers. The `ffmpeg` and `winldd` folders are held by nobody. So removing or reinstalling a browser waits until no process runs from it.
- **Holds for:** build 26300.10253, Chromium 160.0.8195.19, Firefox 162.0
- **Relied on by:** `BrowserProcesses.RunningFrom`, `MaintenanceLock`, `RevisionPrune`
- **Check again:** start a downloaded browser with its current folder elsewhere, and try to rename the folder its program is in and the one above.

### A folder that is made again has a new creation time, and a file has the old one
Windows gives a file that is deleted and made again under its name within seconds the creation time of the one before it. It does not do so for a folder. So the creation time of a folder tells an old one from the one that took its place.
- **Holds for:** build 26300, on NTFS
- **Relied on by:** `BrowserProvisioner`, which sees by it that Playwright has begun to unpack
- **Check again:** `ProvisioningTests.AFolderMadeAnewBetweenTwoLooksStartsTheTimeForUnpacking` for the folder. For a file: delete one, make it again at once, and read its creation time.

### A file keeps its number when a folder above it is moved, and a copy has another
`GetFileInformationByHandle` gives the number of a file or a folder on its volume. It stays when the file is written to and when a folder above it is moved on that volume. A copy has another one, and so has a file that is made again under its name. No other program's share mode refuses the question when the file is opened without any access. Microsoft says that a number can change on a FAT volume, and that on ReFS two files can have the same.
- **Holds for:** build 26300, on NTFS
- **Relied on by:** `FileIdentity`, and through it `SessionRecord.Origin` and `DestroyTool`
- **Check again:** `FileIdentityTests`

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
- **Relied on by:** `VolumeIdentity.Of`, `VolumeIdentity.Through`, `StraySweep.IsRootedLocalDriveLetterPath`, `RollingFileWriter`
- **Check again:** map a letter to an address that does not answer, `subst` another onto it, and time the first `File.Exists`, `GetDriveTypeW` and `QueryDosDeviceW` on each. `StraySweepTests.ATitleOnALetterSubstitutedOntoAMappedDriveIsRefusedToo` holds BrowserAI's side.

### Windows and a process spell the same path differently
Windows gives a process's image path with a capital drive letter and with junctions followed. The process itself keeps the spelling it was started with. So paths are compared without regard to case, against both spellings of a folder. So the suite tries both spellings of the drive letter.
- **Holds for:** build 26300
- **Relied on by:** `ImageSpellings.OfDirectory`, `BrowserProcesses.ScanFor`, `DriveLetterCase`
- **Check again:** `StraySweepTests.DetectionSeesABinaryThroughAJunctionedRootAndStillSeesNothingElseInIt`.

### A program can have Windows refuse it every link that was made without administrator rights
`SetProcessMitigationPolicy` with `ProcessRedirectionTrustPolicy` (16) and the first bit of its flags does that for the calling process and for what it starts from then on. Opening a name behind such a junction or symbolic link then fails with 448, `ERROR_UNTRUSTED_MOUNT_POINT`, which Node reports as `UNKNOWN: unknown error`. A link that was made with those rights is followed, and a `subst` letter is no link. A process cannot switch it off again. The console host of a program is started with it, so it does not have what that program switches on.
- **Holds for:** build 26300
- **Relied on by:** `LinkGuard`, `link-guard.cjs`
- **Check again:** `LinkGuardTests`. For a link made with administrator rights, make one in an elevated shell and write through it under the guard.

### A running program keeps the `Path` it was started with
A new program gets the machine's entries followed by the user's. After BrowserAI has changed the user's `Path` it sends `WM_SETTINGCHANGE`. Explorer acts on that message, so what it starts next has the new `Path`. A program that does not act on it, and all that it starts, keep the old one until it is started again.
- **Holds for:** build 26200
- **Relied on by:** `EnvironmentBroadcast`, `RegistryUserPathStore`
- **Check again:** add an entry to the user's `Path`, send the message, and read `Path` in the open terminal and in a new one.

### A transaction makes a change to one registry key fail when another program wrote to that key
Windows has no lock for a value such as the user's `Path`, and a value that is read and then written can lose what somebody else wrote in between. In a transaction it cannot: whatever any other program writes to that key after the first write in the transaction goes through, and ends the transaction. That holds for another value of the key, for a value that is deleted, and for a key that was open before. The commit then fails with 6704, a further write with 6701, and a write while another transaction has written with 6800. A read in the transaction does not protect: what others write between that read and the write is overwritten. So the value is read outside the transaction, after the write and before the commit. `RegNotifyChangeKeyValue` only says afterwards that something changed. Windows gives no transaction while its own log of them is damaged, which makes Windows Update fail too, with [0x80071A91](https://learn.microsoft.com/troubleshoot/windows-client/installing-updates-features-roles/troubleshoot-windows-update-error-0x80071a91). BrowserAI then leaves the value alone and says so in its log.
- **Holds for:** build 26300, .NET 11.0.1
- **Relied on by:** `TransactedKey`, `RegistryUserPathStore`
- **Check again:** `UserPathTests.WhatAnotherProgramWritesAtTheLastMomentStaysInTheRegistry` and `UserPathTests.WithoutATransactionThePathIsLeftAsItIs`.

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
- **Holds for:** Microsoft's documentation, December 2026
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

### Windows picks a port from 49152 and up
A program that names no port gets one from there, and so does every connection that goes out. A port in that range that nobody holds can go to another program at any moment. An administrator can move the range.
- **Holds for:** build 26300
- **Relied on by:** `PageServiceTests.TheListenerStaysUpWhileTheBackgroundRunsAndARestartTakesItsLastPortAgain`, which stops a listener and wants its port back, and so takes one below the range
- **Check again:** `netsh int ipv4 show dynamicport tcp`.

### Letting go of a WebSocket read resets the connection
What was sent last is then lost. So the page's stream sends its goodbye and waits for the browser's before it stops reading.
- **Holds for:** .NET 11.0.1, seen in BrowserAI and read in the source
- **Relied on by:** `TabSocket`
- **Check again:** let `TabSocket.SendUntilItGoesAsync` cancel its read right after the last send and run `PageServiceTests`.

### A tab may close itself only while it has one entry in its history
That holds for a tab that a browser opened from its command line. Once a link in it was followed, `window.close()` does nothing. So a tab that a newer one has replaced asks to close, and also says that it was replaced and can be closed.
- **Holds for:** Chromium 160.0.8195.19, Firefox 162.0
- **Relied on by:** `PageAssets`, `PageTabs`
- **Check again:** `PageBrowserTests.InARealBrowserThePageConnectsPostsThroughTheGateAndAsksToCloseWhenReplaced` holds that it asks. Open a page from the command line, follow a link in it and call `window.close()` for the rest.

## Not known

- **From which build on Windows has the guard against links.** Microsoft's page on the policy names Windows 8.1 for the whole structure, and it was tried on one build only.
- **Whether a folder that the background opens comes to the front.** [One did not](#a-link-of-browserais-page-is-started-by-explorer-and-a-folder-it-opens-comes-to-the-front), and why was not found.
- **What the size of the main screen reads as on a screen with a scale.** It was read in Microsoft's documentation only.
- **What another user of the same PC can do with the page's port.** By its design that user is refused without the token, and can take the port once BrowserAI has let it go. It takes a second account to try.
- **What happens to a session in a folder whose path is longer than 260 characters when Windows has `LongPathsEnabled` off**, as a new PC has it. BrowserAI does not look at that setting, and a trial takes a PC where it is off.
