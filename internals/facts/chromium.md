<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# What BrowserAI relies on in Chromium

This page lists what Chromium does by itself that BrowserAI's code depends on, and how to check each point again when a new version comes in.

The browser is Google's build for testing, "Chrome for Testing", which Playwright downloads: revision 1259, version 160.0.8195.19. Its program is `chrome.exe`, hidden and visible alike. What Playwright adds on top is on [the Playwright page](playwright.md), and what Windows shows of a running Chromium is on [the Windows page](windows.md).

## How to check something here

- **Through BrowserAI.** Open a session, let a page run a line of script, close or kill the browser, resume. Most facts below need no more.
- **Without BrowserAI.** Start `chrome.exe` from the browsers folder with `--user-data-dir=<an empty folder>` and the switches in question, and compare with a start without them. Never use a profile that matters.
- **A local server** that prints the headers of each request shows what a website sees.

## The switches BrowserAI passes

`BrowserConfiguration.ChromiumArguments` holds the list. Everything else on the command line is Playwright's.

| Switch | What it is for |
|---|---|
| `--enable-automation` | No password box after a sign-in |
| `--disable-blink-features=AutomationControlled` | Keeps `navigator.webdriver` false beside the first |
| `--restore-last-session` | The tabs come back at a resume |
| `--hide-crash-restore-bubble` | They come back after a kill too |
| `--enable-aggressive-domstorage-flushing` | Local storage reaches the disk after one second |
| `--enable-features=WebMCP,...` | A page can offer tools |
| `--accept-lang=<locale>` | Every tab asks in the session's language |
| `--user-agent=<text>` | Hidden sessions only: no `HeadlessChrome` |

## Tabs across a resume

### Chromium reopens the last session only when it is told to

With `--restore-last-session` a start brings back the tabs with their history, session storage, typed text and scroll position, and the cookies that end with the browser. It does not bring back which tab was in front, and the element references of the last snapshot are worthless. A page that was the answer to a form comes back as an error page, because Chromium does not send the form again.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `BrowserConfiguration.RestoreLastSessionSwitch`, `SessionCloseTests.AResumeReopensTheTabsThatWereOpenWhenTheBrowserWasClosed`
- **Check again:** open two tabs, write into `sessionStorage`, close, resume and read them.

### After a kill it asks a person first

A Chromium that did not end cleanly shows a "Restore pages?" bubble and waits for a click, and `--restore-last-session` alone brings back nothing. With `--hide-crash-restore-bubble` the tabs come back without it. A profile that was killed before Chromium first wrote its preferences, in the first ten seconds of its life, brings back nothing at all.

- **Holds for:** Chromium 160.0.8195.19; the profile of a few seconds old, 155.0.8059.12
- **Relied on by:** `BrowserConfiguration.HideCrashRestoreBubbleSwitch`, `SessionCloseTests.AResumeAfterTheBrowserWasKilledReopensTheTabsItHadOnDisk`
- **Check again:** open a tab, wait a minute, end `chrome.exe` in the Task Manager, and start it on the same profile with the switch and without it.

### What is on disk when a browser is killed

A clean close writes everything. A kill keeps only what was already written, and each kind of data has its own delay.

| Data | On disk after | |
|---|---|---|
| IndexedDB, the Cache API | at once | |
| Local storage | about 1 second | 5 seconds without `--enable-aggressive-domstorage-flushing` |
| Which tabs are open, with their session storage | 2.5 seconds | Session storage comes back only inside its own tab |
| Preferences | 10 seconds | |
| Index of the page cache | 20 seconds | |
| Cookies | 30 seconds | No switch shortens it |

The switch costs a write a second while a page keeps writing. The cookies set the pace for everything else: a sign-in is lost when the browser is killed within half a minute. So a close that BrowserAI makes waits up to twice that long for the browser to answer before anything is ended.

- **Holds for:** Chromium 160.0.8195.19 for cookies, local storage and IndexedDB, 155.0.8059.12 for the others
- **Relied on by:** `BrowserConfiguration.AggressiveDomStorageFlushingSwitch`, `SessionTimes.ChromiumCookieCommitInterval`, `SessionTimes.BrowserCloseCap`, `CloseBoundsTests.EveryCleanCloseTakesOneCapOfTwiceTheLongestCommitWindowMeasured`
- **Check again:** let a page write a counter to all of them ten times a second, end `chrome.exe` in the Task Manager after a minute, start again and compare the counters.

### An app window takes the place of the session's windows

When a session acts as a phone, Playwright [closes the first page](playwright.md#for-a-phone-it-closes-the-first-page-chromium-opened), which would be one of the session's tabs. So that page has to be one of BrowserAI's. With `--app=data:text/html,` Chromium opens one empty app window and does not reopen the last session. The page that Playwright then makes is the first in an ordinary window, and at that moment Chromium reopens the tabs into it, if the profile says "continue where you left off".

- `--app=about:blank` does not count as an app, so the tab is lost.
- `--restore-last-session` is read only while the browser starts and does nothing here. The setting that counts is `session.restore_on_startup` with the value 1 in `Default\Secure Preferences`.

That file is signed, and Chromium puts back a value that another program wrote. So BrowserAI starts the session's browser once, hidden, and lets Chromium's own settings page write it.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `DeviceTabs.FirstPageArgument`, `DeviceTabs.KeepAsync`, `DeviceTests.ASessionResumedAsAPhoneComesBackWithEveryTab`
- **Check again:** the test resumes a session with several tabs as a phone and counts them.

## What a website sees

### A hidden Chromium calls itself `HeadlessChrome`

Some sites turn such a browser away. `--user-agent` changes the name in every request from the first one on. The setting Playwright offers for it, `userAgent`, misses the script of a service worker and the tabs that Chromium reopens, so BrowserAI does not use it.

The name has to fit the browser. BrowserAI asks the browser itself once, with `chrome.exe --headless --dump-dom`, puts `Chrome` where `HeadlessChrome` stood, and keeps the answer beside the browser. When it cannot ask, it sends the name that Playwright's list of devices gives for a desktop Chrome, with the version cut to `<major>.0.0.0`, as Chromium itself does.

The price: with this switch Chromium leaves the detailed client hints empty, such as `Sec-CH-UA-Full-Version-List`. A site that asks for them can see that.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `HeadedUserAgent`, `HeadedUserAgentTests.AgainstARealChromiumAHiddenSessionSendsTheHeadedUserAgent`, `HeadedUserAgentTests.AgainstARealChromiumTheExpectedUserAgentIsTheOneItSends`
- **Check again:** the tests read the header at a local server. For the reopened tabs, resume a hidden session and look at the request of a tab that came back.

### Asking a browser its name can take 20 seconds

The answer usually comes within seconds. On a very busy PC it took 21.5. A limit that is too short gives a hidden session the wrong name, so the limit is two minutes, and three failures in a row end the asking for that process.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `SessionTimes.HeadedUserAgentAskBound`, `HeadedUserAgent.FailedAsksInARow`
- **Check again:** run the command while the test suite runs beside it, and time it.

### Reopened tabs ask in the language of the PC

Playwright sets a page's language when it takes the page over. Tabs that Chromium reopens have asked their servers by then, so 14 of 15 asked in the PC's language. `--accept-lang` sets it for the whole browser, before any tab. One gap is left: the first script of a reopened tab can still read the PC's own language and time zone from `Intl`.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `BrowserConfiguration.AcceptLanguageSwitch`, `RestoredTabLanguageTests.AgainstARealChromiumATabAResumeBringsBackAsksItsServerInTheSessionsLanguage`
- **Check again:** the test reads `Accept-Language` at a local server after a resume in another language.

### A list of permissions refuses everything it does not name

As soon as Playwright grants a page one permission, Chromium refuses every other, also the ones that a plain Chromium gives without asking. So BrowserAI names those seven beside `clipboard-read`: `clipboard-write`, `screen-wake-lock`, `accelerometer`, `gyroscope`, `magnetometer`, `background-sync` and `payment-handler`. Whatever would ask a person stays refused, because nobody can answer in a hidden browser. `background-fetch`, `keyboard-lock` and `pointer-lock` stay refused too, because Playwright has no name for them.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `BrowserConfiguration.Permissions`, `PagePermissionTests.APageOfAChromiumSessionMayDoWhatAPlainChromiumAllowsWithoutAsking`
- **Check again:** ask `navigator.permissions.query` for every name, in a session and in a Chromium started by hand, and compare the answers.

### Dark or light comes from Windows

Chromium reads the person's choice for apps, `AppsUseLightTheme` in the registry. Playwright replaces it by light, so BrowserAI reads the same value and passes it on.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `WindowsLook`, `WindowsLookTests.EveryLaunchCarriesTheThemeOfWindowsAndStopsPopUps`
- **Check again:** change the setting in Windows, open a new session and read `matchMedia('(prefers-color-scheme: dark)')`.

### The name of the time zone depends on the country set in Windows

Windows has one name for a zone, such as `W. Europe Standard Time`. A browser turns it into `Europe/Amsterdam` or `Europe/Berlin`, by the country that is set in Windows. Both browsers do it the same way. BrowserAI converts with that country as well, so that a session has the zone the person's own browser has.

- **Holds for:** Chromium 160.0.8195.19 and Firefox 162.0
- **Relied on by:** `BrowserConfiguration.HostTimeZone`, `BrowserConfiguration.IanaNameOf`, `SessionTimeZoneTests`
- **Check again:** compare `Intl.DateTimeFormat().resolvedOptions().timeZone` in a browser started by hand with the default of `timezone` in the description of `browserai_init`.

## Features and prompts

### Only the last `--enable-features` counts

Chromium does not add two such switches together. The last one replaces the others in silence, so every feature that is wanted has to stand in one list, [Playwright's own among them](playwright.md#it-names-chromium-features-of-its-own-and-only-the-last-list-counts).

- **Holds for:** Chromium 158.0.8127.18
- **Relied on by:** `BrowserConfiguration.WebMcpFeatureSwitch`, `WebMcpLaunchTests.AgainstARealChromiumASessionsBrowserRunsWebMcpBesidePlaywrightsOwnFeatures`
- **Check again:** start `chrome.exe` with two switches that name different features and look in a page whether both work.

### WebMCP has to be on when the browser starts

Without the feature `WebMCP`, `document.modelContext` does not exist, a page cannot offer a tool, and nothing can switch it on in a running browser.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `BrowserConfiguration.WebMcpFeatureSwitch`, `PageToolTests`
- **Check again:** read `typeof document.modelContext` in a page on a local server, with the feature and without it.

### A sign-in opens a box that asks to save the password

After a form with a password was sent, Chromium opens a window of its own, also when it is hidden. The window would appear on the person's screen. `--enable-automation` stops it. The preference `profile.password_manager_enabled` does not. The switch changes nothing that a page or a server can see, once `navigator.webdriver` is held false.

- **Holds for:** Chromium 160.0.8195.19 for the switch, 154.0.8037.0 for the preference
- **Relied on by:** `BrowserConfiguration.ChromiumArguments`, `PasswordPromptTests.NoWindowOpensOnASignInPostAndAControlChildProvesTheProbeCanSeeOne`
- **Check again:** the test signs in at a local server with the switch and without it and looks for the window.

### Its own profiler can crash it

A build for testing samples its own threads, and on Windows that sampler can end the browser with 0xC0000005. Playwright passes `--disable-stack-profiler`, so BrowserAI does not. When a new Playwright stops doing that, a test says so.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `StackProfilerTests.AgainstARealChromiumASessionsBrowserStartsNoStackSamplingProfiler`
- **Check again:** the test looks for a thread named `StackSamplingProfiler` in the browser's main process.

### Some of its processes run outside the sandbox

The process that does Chromium's network traffic has no sandbox on Windows: its command line says `--service-sandbox-type=none`. A few helpers have none either, such as the one that imports another browser's bookmarks. That is Chromium's own default, with BrowserAI and without it. The processes that show pages do have one. So a test may ask that no process carries `--no-sandbox`, and not that each has a sandbox.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `SandboxFlagTests.NoProcessOfOurBrowserRunsWithTheSandboxDisabled`
- **Check again:** read the command line of the process with `--utility-sub-type=network.mojom.NetworkService`. Chromium's source has the default in `sandbox/policy/features.cc`, as `kNetworkServiceSandbox`.

### A screenshot larger than 16,384 pixels repeats itself

Past 16,384 pixels on a side, a PNG or JPEG has the size that was asked for and shows its first 16,384 pixels again. The answer calls it a success. It happens for a page and for one element, hidden and visible. BrowserAI reads the size in the image's header and refuses such an answer. A WebP past 16,383 pixels fails with an error of its own, `Unable to encode screenshot`.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `ScreenshotLimit.LargestFaithfulSide`, `SessionErrors.ScreenshotPastChromiumsLimit`, `ScreenshotLimitTests.AgainstARealChromiumAPageOnePixelPastTheLineIsRefusedAndOneAtItIsNot`
- **Check again:** the test, on a PC whose graphics card draws the page: it fails when the last row of the taller page is no longer the first one again. Drawn in software, as over Remote Desktop, the fault does not show. The check can go when Chromium's issue [41347676](https://issues.chromium.org/issues/41347676) is fixed; [Playwright's issue 32373](https://github.com/microsoft/playwright/issues/32373) points to it.

## The profile folder

### Two browsers on one profile: the second is refused

A second Chromium on a profile in use ends within about five seconds, and Playwright's answer names the cause. The small `chrome-headless-shell` does not look: it would run beside the first and damage the profile. That is one more reason to use the full browser for hidden sessions.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `BrowserConfiguration.Channel`, `HeadlessBinaryTests`
- **Check again:** start `chrome.exe` twice with the same `--user-data-dir` and `--headless`.

### A file named `lockfile` says that a Chromium runs on the folder

Chromium opens `lockfile` in its profile folder so that Windows deletes it when the browser ends, however it ends. So the file is there as long as a Chromium runs on that folder. Only a power failure can leave one behind, because then nobody deletes it.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `ProfileFolder.ChromiumLockFileName`, `ProfileFolder.HoldsAChromium`, `ProfileFolderTests.AgainstARealChromiumASessionsBrowserIsOnTheSessionsOwnProfile`
- **Check again:** look for the file while a session is open and after its `chrome.exe` was ended in the Task Manager.

### A profile folder Chromium cannot use puts a box on the screen

When the folder cannot be made, for example because a file has its name, Chromium shows "Failed to create data directory" and waits behind the box, also when it is hidden. `--noerrdialogs` does not stop it. The start runs into Playwright's limit of three minutes. When somebody closes the box, Chromium goes on in its default folder, `%LOCALAPPDATA%\Google\Chrome for Testing\User Data`, which every such session would share. When the folder is there and refuses the user, it ends with code 21, which Playwright calls "Browser is already in use". So BrowserAI makes a file in the folder before it starts anything.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `ProfileFolder.WhyUnusableAsync`, `ErrorCatalogueTests.TheUnusableProfileRowIsEmittedByAResumeWhoseProfileFolderRefusesTheAccount`
- **Check again:** start `chrome.exe` with `--user-data-dir` pointing at a file. This shows a box.

### A company's policy can move the profile

The policy `UserDataDir`, under `SOFTWARE\Policies\Google\Chrome for Testing`, takes the place of `--user-data-dir` without a word. The session would then run on a profile it shares with others. So after a start BrowserAI looks for `lockfile` in the session's folder, and when it is missing, reads the folder that Chromium [names in the title of a hidden window](windows.md#chromium-names-its-profile-in-the-title-of-a-hidden-window). When that is another folder, every call is refused with the name of the folder and of the policy. This was read in Chromium's code. No PC with such a policy was tried.

- **Holds for:** Chromium 160.0.8195.19 for the title
- **Relied on by:** `ProfileFolder.OfTheChromium`, `LiveSession.ProfileElsewhere`, `ErrorCatalogueTests.TheOtherProfileRowIsEmittedByAChromiumThatNamesAnotherFolder`
- **Check again:** on a PC for tests, set the policy, open a session and read the refusal. The policy is described on `chromeenterprise.google/policies`.

### An older Chromium can sign a profile out for good

On a PC with a work account in Windows, or one that a company manages, a new Chromium first copies part of the profile, without cookies and storage. An older one that meets this profile afterwards puts that copy in the profile's place, and every login is gone. On any other PC it opens the profile as it stands. Going forward costs nothing. That is one reason why BrowserAI never goes back to an older version, and why a bad release is followed by a repaired one with a higher number.

- **Holds for:** Chromium 160.0.8195.19 and then 155.0.8059.12, on a PC with a work account; the others were read in Chromium's code
- **Relied on by:** `VelopackUpdateClient` (`AllowVersionDowngrade`), `build/Test-ReleaseVersion.ps1`
- **Check again:** on such a PC, sign in at a local server with the old browser, open the profile with the new one, then with the old one, and look for the cookie.

### Any program of the user can read the cookies

Cookies in a profile of this build are encrypted with Windows' DPAPI alone, which every program of the same user can undo. The extra key that ties cookies to an installed Google Chrome is not there. So a session's folder is as secret as the person's Windows account, and refusing the cookie tools would protect nothing.

- **Holds for:** Chromium 155.0.8059.12
- **Relied on by:** `SessionPolicyTests.ASessionPermitsEveryToolItAdvertisesAndTheOneThatWouldHangIsNotAdvertised`
- **Check again:** in `Local State` of a profile, `os_crypt` has `encrypted_key` and no `app_bound_encrypted_key`.

### A crash leaves its record in the profile and sends nothing

A crash writes a dump into `profile\Crashpad\reports`, although Playwright passes `--disable-breakpad`. A dump can hold what was in memory, a login included. No address to send it to is on the command line, and `Crashpad\settings.dat` has uploading off. The variable `CHROME_CRASHPAD_SERVER_URL` could name an address, and a browser server's environment does not pass it on.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `CrashUploadTests.AgainstARealChromiumACrashsMinidumpHasNowhereToGo`
- **Check again:** open `chrome://crash` in a session and look in the folder. The test reads the command line of the crash handler.

## The end of the browser

### Its exit code does not say who ended it

| What happened | What BrowserAI sees |
|---|---|
| A person closes the window, or Playwright closes the browser | Code 0 |
| Another program kills it | The code that program gave |
| The last tab is closed through Playwright | Chromium stays, without a tab |

So a visible browser that ends with code 0, without a close of BrowserAI's own, is taken for a window that a person closed, and any other code for a crash.

- **Holds for:** Chromium 160.0.8195.19 for the first row, 155.0.8059.12 for the others
- **Relied on by:** `BrowserExitWatch`, `LiveSession.TheBrowserEnded`
- **Check again:** close a visible session's window by hand and read the answer to the next call.

### Windows cannot start it again after a restart

Chromium asks Windows to start it again after an update or a crash, with the same command line. Windows refuses a command line longer than 1,023 characters, and Playwright's is several hundred longer. A shorter one would bring back a browser that BrowserAI knows nothing of.

- **Holds for:** Chromium 160.0.8195.19
- **Relied on by:** `BrowserContainmentTests.AChromiumTreeIsContainedAndItsProfileDeletesCleanly`
- **Check again:** the test asks Windows for the registration of the running browser and expects none.

## Not known

- **What is left after a power failure or a crash of Windows.** Every trial ended processes, and Windows then still wrote what it had in memory. After a power failure less can be on the disk than [the table](#what-is-on-disk-when-a-browser-is-killed) says. By how Windows deletes such a file, `lockfile` stays behind as well, although no Chromium runs.
- **Whether a page that crashes the browser is opened again at every start.** Chromium leaves the tabs out after a crash to prevent just that, and `--hide-crash-restore-bubble` takes that away.
- **What a step back to an older Chromium does on a PC without a work account, or on one that a company manages.** Both were read in Chromium's code only.
- **What `--enable-aggressive-domstorage-flushing` costs in a long session.** Over a minute it was one write a second.
