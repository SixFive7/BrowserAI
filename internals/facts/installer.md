<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# How the installer and the updates work

This page says what BrowserAI relies on in Velopack, the program that packs, installs, updates and removes it.

Read it before you change a hook, the release script, the update code or where a file is kept. Each heading is a fact or a decision. Under a fact stand the version it was last checked with, what relies on it, and how to check it again. What BrowserAI relies on in Windows itself is in [windows.md](windows.md), and the steps of a release are in [releasing.md](../releasing.md).

The words that come back:

| Word | What it is |
|---|---|
| `vpk` | Velopack's packing tool. It makes the installer, the full package and the feed. |
| Installer | `Setup.exe` in Velopack's words. BrowserAI's is named `BrowserAI.exe`. |
| `Update.exe` | Velopack's own program in the install folder. It applies updates and uninstalls. |
| Feed | `releases.win.json`, the list of packages an installed BrowserAI reads. |
| Hook | A short run of BrowserAI that Velopack starts during an install, an update or an uninstall. |

## Where things are

| Folder | What is in it | What happens to it |
|---|---|---|
| `%LocalAppData%\BrowserAI.app` | `Update.exe`, a small starter named `BrowserAI.exe`, `packages\` and `current\` with the program | replaced by every install and update, removed by an uninstall |
| `%LocalAppData%\BrowserAI` | the browsers, the settings, the logs, and the list of where the sessions are. A session itself is in the folder that its caller named | left alone by Velopack |

### The data must not be in the install folder
An install over an existing one renames the whole folder, makes a new one and deletes the old. An uninstall removes it, and an update replaces `current\`. So the pack id is `BrowserAI.app`, because Velopack names the install folder after it, and the data has the folder `BrowserAI` beside it.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `StandardLocation`, `$packId` in `build/release/New-Release.ps1`
- **Check again:** `RealInstallerTests.InstallingTwiceOverOneRootLeavesTheDataRootByteIdentical` and `UpdateTests.NoDataPathResolvesUnderAnyInstallRoot`.

### The starter in the install folder is not the program
`BrowserAI.exe` beside `Update.exe` starts the one in `current\` and ends at once. An AI app that started it would lose its server. So every registration, the sign-in task and the links name `current\BrowserAI.exe`. Velopack makes such a starter only for the main program of the pack; `node.exe` and `RegisterAI.exe` get none.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `RegistrationTarget`, `SignInTask`, `--mainExe` in `build/release/New-Release.ps1`
- **Check again:** `RealInstallerTests.ThePackNamesTheOneExecutableAsItsMainExeAndCarriesItAlone`. Start the starter by hand and see it end.

### The uninstall entry and the shortcut belong to the pack id and not to the folder
A second install of the same id in another folder takes both over, and the uninstall of either one deletes them. So the suite installs a pack of its own, `BrowserAI.app.test`, and a shipping copy in any other folder than the standard one refuses to set itself up.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `InstallerLock`, `StandardLocation`, `$testPackId` in `build/release/New-Release.ps1`
- **Check again:** `RealInstallerTests.TwoRootsOfOnePackIdShareOneUninstallKeyAndEitherUninstallDeletesIt`.

### Velopack sets the application id for notifications, and no activator
The shortcut and every installed process have the id `velopack.` followed by the pack id. The shortcut is written anew by each update. The program that Windows starts for a click on a notification is registered by BrowserAI itself, in the registry.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `WindowsToastSurface`, `ToastActivatorStep`
- **Check again:** read the id of the installed shortcut and of a running BrowserAI.

## The start of the program

### Velopack has to come first in `Main`
A hook is an ordinary start with an argument that Velopack's `Run` recognises. Anything before it also runs in every hook, and anything written to standard output there breaks the connection to an AI app.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `VelopackStartup`
- **Check again:** `UpdateTests.AutoApplyIsOffAndTheVelopackCallIsStillTheFirstThingMainDoes`.

### Velopack applies a waiting update at the next start, unless that is switched off
The start would then end every process of the install to replace the program, in the middle of the sessions. BrowserAI switches it off with `SetAutoApplyOnStartup` and decides itself when to install.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `VelopackStartup`
- **Check again:** `UpdateTests.AutoApplyIsOffAndTheVelopackCallIsStillTheFirstThingMainDoes` holds that it is off.

### A BrowserAI that is not installed gets an exception where it asks for its version
That is the case for a build and for every test host. BrowserAI answers with "not installed" and checks for no updates. Velopack's own warning about it is written at a lower level, so that it does not read as a fault.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `InstallLocation`, `VelopackStartup`
- **Check again:** `UpdateTests.OnlyTheNotInstalledNoticeIsDemotedAndOnlyWhenNotInstalled` and `BackgroundUpdatesTests.ABuildThatIsNotInstalledNeverChecks`.

### An installer that a person starts opens the program and sets `VELOPACK_FIRSTRUN`
Every process below inherits the variable, so it does not prove that the installer started this one. Velopack clears it in `Run`. So BrowserAI reads it before that call and clears it for what it starts itself. A silent install starts nothing.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `VelopackStartup.StartedByTheInstaller`
- **Check again:** `InstallerHandoffTests.TheInstallersVariablesAreClearedAfterVelopackReadsThemAndBeforeAnythingStarts` and `InstallerHandoffTests.ThePublishedBinaryExitsWhenItsLauncherIsGoneAndStdinIsAConsole`.

## Hooks

### A hook has a fixed time, and is ended when that is over
| Hook | Limit |
|---|---|
| Install | 30 seconds |
| Update, in the new version | 15 seconds |
| Update, in the old version | 15 seconds |
| Uninstall | 60 seconds; Velopack's documentation says 30 |

The numbers are fixed in Velopack's code. A hook that runs out is ended, and the install, the update or the uninstall goes on. Only an install that is not silent shows a warning; otherwise Velopack's log alone says it.

So the update hook registers BrowserAI with no AI app. The background does that at its next start, where there is time. And the hook of an install first does what only a hook does, and registers the AI apps after that: the sign-in task, without which there is no next start, then the notifications, the folder links and the `PATH`. The hook of an uninstall takes the entries out of the AI apps first, because one that stays names a program that is gone. What can wait for others comes last in every hook, with the time that is left: a call that the Task Scheduler did not answer in time, which ends with the hook's process, and the message to the open windows that the `PATH` has changed, each of which may take a second. Every hook counts its time from the creation of its process, because Velopack does: on a busy PC seconds go by before the program's first line.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `ProcessBounds.VelopackInstallHookLimit`, `ProcessBounds.VelopackUpdateHookLimit`, `ProcessBounds.VelopackUninstallHookLimit`, `ProcessBounds.HookMargin`
- **Check again:** find the calls of `run_hook` in Velopack's Rust source at the new tag, and `show_install_hook_warning` beside the one of the install. `RegistrationBudgetTests.EveryHooksLongestPathFitsVelopacksLimitWithTheMargin`, `SignInTaskTests.AnInstallHasItsTaskBeforeItStartsRegisterAiAndAnUninstallKeepsItUntilAfter` and `SignInTaskTests.TheOpenWindowsAreToldWhenEverythingElseIsDone` hold BrowserAI's side.

### A hook callback cannot wait for asynchronous work, and Velopack exits after it
So BrowserAI's callback only notes which hook it is and holds the exit. The work is done after `Run` has returned.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `VelopackStartup.RunAndServeLifecycleHooksAsync`
- **Check again:** read `VelopackApp.Run` in Velopack's C# source at the new tag.

### A hook that fails does not stop the install
The installer completes, reports success, and keeps the files, the shortcut and the uninstall entry. Only its log has the exit code. So a copy that refuses to set itself up ends with a code of its own, and says why in a message box when a person starts it.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `StandardLocation.RefusedExitCode`
- **Check again:** `StandardLocationTests.AnInstallThatSetNothingUpEndsWithItsOwnCodeAndNoOtherHookDoes` holds the code. Install such a copy in a scratch folder with `--installto` for the rest.

### An uninstall deletes the install folder with one try, after it has ended
`Update.exe` empties the folder and cannot delete the file it runs from. It leaves that to a command that waits three seconds and tries once: `choice /T 3 & rmdir /s /q`. When another program has `Update.exe` open at that moment, a folder with that one file stays for good. The next install replaces it.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** the text about uninstalling in `docs/`, and `RealInstallerTests`, which finishes that one try itself
- **Check again:** the last lines of an uninstall in `%LocalAppData%\velopack\velopack_<pack id>.log`, and `RealInstallerTests.TwoRootsOfOnePackIdShareOneUninstallKeyAndEitherUninstallDeletesIt`.

### Velopack ends every process in the install folder, without asking
It does so at an install over an existing one, at an uninstall, right before an update swaps the program, and after each hook. A process gets no message. It is chosen by the path of its program, so the browsers, which are in the data folder, are not among them; they end with the background's job. What a hook starts from the install folder is ended as well, so a hook starts nothing.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `BackgroundUpdates`, which asks every relay before it installs, and `BackgroundStop`
- **Check again:** find `force_stop_package` in Velopack's Rust source and list where it is called.

### A background can start while the hook of an install still runs
The sign-in task and the shortcut of the old install are still there during an install over it, and the hook of any install registers the task before the AI apps. Such a background would register BrowserAI at the same time as the hook, and Velopack ends it up to a few seconds after the hook, in the middle of its work. So both take a lock, the hook writes a file when it ends, and a background registers nothing until ten seconds after that. The same can happen during an update, when an AI app starts BrowserAI.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `RegistrationPassLock`, `HookEnd`, `ProcessBounds.AfterAnotherPass`
- **Check again:** `RegistrationPassLockTests.APassThatBeginsRightAfterAHookStartsNothingBeforeVelopackHasEndedTheInstall`.

### A hook has the priority of the updater, and the updater that of its caller
BrowserAI runs at a low priority. An update it hands over would run its hooks low as well, against the same 15 seconds. So it raises itself for that call.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `VelopackUpdateClient`, `ProcessPriority.AtNormal`
- **Check again:** `LowPriorityTests.TheUpdaterStartsAtNormalSoThatTheHooksOfAnUpdateDo`.

### Velopack's log is outside both folders and stays after an uninstall
It is `%LocalAppData%\velopack\velopack_` followed by the pack id and `.log`. `Update.exe` and the library write to the same file. The lines of a hook reach a log that somebody finds only through Velopack's own logger, so BrowserAI writes them there too. The failed-update notification names this file.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `AfterUpdate.VelopackLogPath`, `VelopackStartup`
- **Check again:** install and look for the hook's lines in the file.

## The feed

BrowserAI reads its feed from the newest release on GitHub. A GitHub Pages site was not taken: it serves a list up to ten minutes old, and a repository that holds every package only grows. A feed that names packages on another server was not taken either, because Velopack does not document it and `vpk` rewrites such a file.

### The channel is a setting of its own and never part of the address
Velopack adds `releases.{channel}.json` to the address itself. An empty channel is not the same as none: it asks for `releases..json`. `vpk` writes the name in small letters and the client does not. Each of these mistakes looks like a feed without updates.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `UpdateFeed`, `UpdateConfiguration`
- **Check again:** `UpdateTests.AFeedUrlCarryingTheChannelIsRefused`, `UpdateTests.AnEmptyChannelIsRefusedBecauseItComposesReleasesDotDotJson`, `UpdateTests.AChannelThatIsNotLowerCaseIsRefused` and `UpdateTests.TheManifestUrlIsComposedTheWayVelopackComposesIt`.

### A wrong address and a channel without releases give the same 404
BrowserAI cannot tell them apart, so it writes a warning to its log and shows the person nothing. So a test asks the real address. An installed BrowserAI asks the address that is built in and no other, so a feed that moves leaves every install behind.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `BackgroundUpdates`
- **Check again:** `UpdateTests.TheProductionFeedUrlResolvesOverHttpAndReturnsAManifest` and `BackgroundUpdatesTests.AFeedThatThrowsCostsThatPassAndTheNextCheckRunsAtItsTime`.

### The highest version in the feed is offered, whatever package it belongs to
A pre-release counts, and the pack id is not compared. So BrowserAI refuses a package of another id itself, and a pre-release build reads a folder only and never the real feed. With `AllowVersionDowngrade` on, Velopack would also offer an older version than the installed one. BrowserAI leaves it off, and the release script refuses a version that is not higher than the last. A bad release is therefore repaired by a new one with a higher number.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `VelopackUpdateClient`, `BackgroundUpdates`, `build/release/Test-ReleaseVersion.ps1`
- **Check again:** `UpdateTests.AnOlderVersionInTheSourceIsNotOfferedAndANewerOneIs`, `BackgroundUpdatesTests.APackageOfAnotherPackIsNeverDownloadedOrHeld` and `BackgroundUpdatesTests.APreReleaseBuildChecksAFolderAndNeverAUrl`.

### Only the feed, the package and the installer are read from a release
Nothing reads `RELEASES` or `assets.win.json` there. `vpk upload` does read the `assets.win.json` on disk, to know what to upload. So the script rewrites that file to the three files and keeps it.
- **Holds for:** Velopack and `vpk` 1.2.161
- **Relied on by:** `$uploadSet` in `build/release/New-Release.ps1`, `build/release/Set-UploadAssets.ps1`
- **Check again:** serve a folder with only those two files to a client: it finds no update. `ReleaseScriptTests.TheUploadSetIsDeclaredOnceAndIsTheInstallerTheFullPackageAndTheFeed` holds the set.

## Checking and downloading

### Velopack never checks by itself, and does not remember when it last did
BrowserAI keeps the time of its last check in a file, so that a restart does not check again at once.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `UpdateCheckStampFile`, `UpdateBudgets.CheckInterval`
- **Check again:** `BackgroundUpdatesTests.TheRecordOfTheLastCheckSurvivesARestartAndNoSecondCheckRunsInsideTheInterval`.

### Nothing in Velopack ends a stalled check or download in reasonable time
The check takes no cancellation. Its limit is 30 minutes and it asks twice, so a server that never answers holds it for an hour. For a download the limit stops at the response headers, so one that drips on has no limit at all. A check that runs out throws `TaskCanceledException`, which looks as if somebody had cancelled it. So BrowserAI has limits of its own around each call: one for a check, one for a download that stands still, one for the whole download.
- **Holds for:** Velopack 1.2.161, .NET 11.0.1
- **Relied on by:** `UpdateBudgets`, `BackgroundUpdates`
- **Check again:** `BackgroundUpdatesTests.ACheckThatNeverAnswersEndsAtItsBudgetAndTheNextCheckRuns`, `BackgroundUpdatesTests.ADownloadThatKeepsMovingOutlivesTheStallBudgetAndOneThatStopsIsAbandonedAtIt` and `HouseRuleTests.NoUpdateCallIsMadeWithAnUnboundedToken`.

### A download already changes the install folder
It writes `Update.exe` anew from the new package and removes the package of the installed version. It writes nothing when the package is already there. So after an update that could not even be started, BrowserAI deletes the package, and the next check downloads it again with a whole `Update.exe`.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `BackgroundUpdates`
- **Check again:** `FailedUpdateTests.ThePackageThatCouldNotBeHandedOverIsDeletedAndNothingElseIs` holds BrowserAI's side. For Velopack, compare the install folder before and after a download that is not applied.

## Installing an update

### The updater waits for one process, for a minute at most
That is the process that asked. After it, every other one in the install folder is ended. The updater's log says "Failed to wait" when the wait went well, and nothing when it ran out. A process that starts after the swap runs the new version.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `VelopackUpdateClient`, `BackgroundUpdates`
- **Check again:** `BackgroundUpdatesTests.WhenEveryRelaySaysYesTheUpdateInstallsWithTheRestartArguments` holds BrowserAI's order, and `RealInstallerTests.AnInstalledBackgroundTakesTheUpdateInItsFeedAndComesBackAsTheNewVersionOverTheSameData` installs a real update. For Velopack, follow `--waitPid` through the Rust source.

### A failed update starts the old version as if it had been updated
It gets the same arguments and `VELOPACK_RESTART=true`. So BrowserAI hands the new version's number over in the arguments, and the start compares it with its own.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `AfterUpdate`
- **Check again:** `AfterUpdateTests.TheSameVersionIsAnInstallAnotherIsAFailureAndTheBackgroundIsAskedForEitherWay`. Hold a file in `current\` open during an update for Velopack's side.

### One open file in the program folder makes the update fail
The updater tries the rename eleven times, one second apart, and gives up with the old version whole. By then the sessions have been closed for nothing. So BrowserAI first looks whether another program has something open there, and waits if so. After a failure it waits longer with each try of the same version.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `InstallFolderLook`, `UpdateTriesFile`, `UpdateBudgets.FailedUpdateFirstWait`, `UpdateBudgets.FailedUpdateLongestWait`
- **Check again:** `InstallFolderLookTests`, `FailedUpdateTests.TheWaitGrowsWithEveryFurtherTryOfTheSameVersion`, and `RealInstallerTests.AnInstalledBackgroundTakesTheUpdateInItsFeedAndComesBackAsTheNewVersionOverTheSameData`, which holds a file open in a real install.

### The old program is still there while the hook of an update or an install runs
The updater moves `current\` to a folder with another name each time under `packages\VelopackTemp`, puts the new one in its place, runs the hook of the new version, and only then deletes the old one. An installer that runs over an install does the same with the whole install folder. It puts 16 random letters and digits in place of the extension of the folder's name, so that `BrowserAI.app` becomes `BrowserAI.k3Xw...` beside it. So the hook can still save something out of the old folder, by moving it back. It knows an old install folder by that name and by one file that only an install has: `Update.exe`, or `BrowserAI.exe` or `sq.version` in `current`. More than one can be there, because Velopack goes on when it cannot delete an old folder. An uninstall has nothing like it.

An installer that fails after its hook, because it cannot write the uninstall entry or start the program, deletes the new folder and puts the old one back. What the hook moved goes with the new one.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `ReplacedProgramFolder`
- **Check again:** read `apply_windows_impl.rs` and `install.rs`. `InstallFolderLookTests.TheHookPutsBackTheSessionsThatWereMovedAwayWithTheOldProgram`, `InstallFolderLookTests.TwoSessionsThatWereAtTheSamePlaceAreBothKept` and `InstallFolderLookTests.AFolderThatAPersonMadeIsNeverTakenForAnOldInstall` hold BrowserAI's side, and `RealInstallerTests.InstallingTwiceOverOneRootLeavesTheDataRootByteIdentical` has a session in a real install.

### If the second rename fails, no program is left
The old `current\` has been moved away and the new one cannot take its place, for example because a virus scanner has a file in it open for more than 30 seconds. Velopack then deletes both. Nothing starts any more and the uninstall refuses. Running the installer again repairs it, and the data is untouched.

The repair for this is in Velopack's own code (pull request 1087) and in no stable release up to 1.2.161. BrowserAI takes only stable releases, so nothing guards against it now.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** the advice in [troubleshooting.md](../../docs/guide/troubleshooting.md#browserai-is-gone) to run the installer again
- **Check again:** with the first stable release after 1.2.161, hold a file open in the new version's folder under `packages\VelopackTemp` during an update of a test pack. The old version has to come back.

### A full disk leaves the old version in place
| Room | What happens |
|---|---|
| Too little for the package | The download fails with error 0x80070070 and leaves nothing behind. |
| Less than about 160 MB | The update fails while it unpacks, before it touches the program. The package is deleted and has to be downloaded again. |
| None at all | The updater takes the folder for one it may not write to, and asks for administrator rights. |

- **Holds for:** Velopack 1.2.161
- **Relied on by:** `UpdateTriesFile`, `UpdateBudgets.FailedUpdateFirstWait`
- **Check again:** install a test pack on a small virtual disk, fill the disk to each of the three, and update.

## The installer itself

### The switches that BrowserAI's scripts and tests use
| Switch | What it does |
|---|---|
| `--silent` | asks nothing and starts nothing afterwards |
| `--installto <folder>` | installs there; the uninstall entry and the shortcut are still the one per pack id |
| `--log <file>` | writes the log there |

Never pass start arguments with `--`. The installer then stops with an error inside, installs nothing and never ends.
- **Holds for:** Velopack 1.2.161 for the switches; the hang was seen with 1.2.0 and not tried again
- **Relied on by:** `RealInstallerTests`
- **Check again:** run the test pack's installer with `-- x` in a scratch folder, and end it after a minute.

### An installer without `--silent` asks before it installs over something
Any folder with a file in it counts. The button says Repair, Update or Downgrade, by the installed version. After five minutes without an answer the window closes. A cancelled install ends with 0, like a good one, so a script has to look at what is installed.
- **Holds for:** Velopack 1.2.161
- **Relied on by:** `RealInstallerTests`, which always installs with `--silent`
- **Check again:** start the test pack's installer twice for one scratch folder.

## Packing

These choices are in `build/release/New-Release.ps1`, and `ReleaseScriptTests.TheFourPackagingDecisionsAreStillInTheReleaseScript` holds them.

| Choice | Why |
|---|---|
| One program, `--mainExe BrowserAI.exe` | It is what the installer starts, what gets the hooks and what the shortcut names. |
| For one user, never `--msi` | An MSI for the whole PC goes to Program Files, and then every update needs administrator rights. |
| `--shortcuts StartMenuRoot` | The default also puts an icon on the desktop. |
| `--delta None` | The default makes difference packages without a word. A full package is about 62 MB, and one kind of update is one kind to test. |
| Downloads renamed to `BrowserAI.exe` and `BrowserAI.zip` | `vpk` puts the pack id and the channel in the names. The package and the feed keep theirs, because the feed names the package. The portable archive is packed and not published. |

### `vpk` and the library have to be the same version
The tool writes the format that the library reads. It has no `--version`; the script reads the version from the first line of its help and refuses a difference.
- **Holds for:** Velopack and `vpk` 1.2.161
- **Relied on by:** `build/release/New-Release.ps1`
- **Check again:** run `vpk --help`.

### `vpk` refuses a version lower than one in its output folder, and removes nothing there
So the test pack is written to a folder of its own, which is emptied first. A version has three parts; `vpk` refuses four.
- **Holds for:** `vpk` 1.2.161
- **Relied on by:** `build/release/Clear-TestPackFeed.ps1`, `build/release/Test-ReleaseVersion.ps1`
- **Check again:** `ReleaseScriptTests.AReleaseCutOverLocalPreReleasePacksIsRefusedAndNamesWhatToClear` and `ReleaseScriptTests.AFourPartVersionAndAZeroVersionAreBothRefused`.

What the script relies on in the compiler and in the version is on [the page of the tools](toolchain.md): [a method that can never work](toolchain.md#a-method-that-can-never-work-does-not-stop-a-publish), [a publish with nothing changed](toolchain.md#a-publish-with-nothing-changed-does-not-run-the-native-compiler), [the version from the nearest tag](toolchain.md#minver-takes-the-version-from-the-nearest-tag-and-000-when-it-finds-none) and [the commit behind the version](toolchain.md#the-sdk-puts-the-commit-behind-the-version).

## What was not taken

- **MSIX.** Windows cannot replace such a package while one of its processes runs, and an AI app keeps BrowserAI running all day.
- **A signed installer.** A certificate costs from 9.99 dollars a month and gives no trust on the first day: Windows SmartScreen builds that up over weeks, by the number of downloads.
- **Updates by BrowserAI's own code.** A running program cannot replace itself, and Velopack's `Update.exe` is the second program that can.

## Not known

Nobody has tried an MSI for the whole PC, a signed pack, or a Windows older than 11. Whether the starter in the install folder passes standard input on has not been looked at either; nothing uses it that way.
