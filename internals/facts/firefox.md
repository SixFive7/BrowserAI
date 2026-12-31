<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# What BrowserAI relies on in Firefox

This page lists what Firefox does by itself that BrowserAI's code depends on, and how to check each point again when a new version comes in.

The browser is Playwright's own build of Firefox, revision 1588, version 162.0. It is not the Firefox a person installs: Playwright adds a part called Juggler, through which it drives the browser. What Playwright adds on top is on [the Playwright page](playwright.md). A profile of one browser cannot be used by the other, so a session keeps the browser it began with.

## How to check something here

- **Through BrowserAI.** Open a session with `browser: firefox`, let a page run a line of script, close or kill the browser, resume.
- **Through the browser server alone**, as on [the Playwright page](playwright.md#how-to-check-something-here), with other preferences under `browser.launchOptions.firefoxUserPrefs` in the file.
- **In Firefox's source**, at the branch of the version, for a preference and its default. Juggler's source is in Playwright's repository under `browser_patches/firefox`.

## Preferences

### A preference that is read at the start counts only from the second start

Playwright does not write `user.js`. It sends the preferences to the running browser, before the first page. A preference that Firefox reads each time works at once. One that it reads only while it starts works from the next start on, because Firefox has then saved it in the profile's `prefs.js`. So a new preference has to be tried on a second start as well, and one that must work the first time may not work this way at all.

- **Holds for:** `playwright-core` 1.64.0-alpha-1790635538000
- **Relied on by:** `BrowserConfiguration` (`firefoxUserPrefs`), `FirefoxTests.AFirefoxWeLaunchedIsAttributedToItsSessionAndIsNotRegisteredForRestart`
- **Check again:** search the bundle for `Browser.enable` and `userPrefs`. Look for `user.js` in the profile of an open session; there is none.

### The preferences BrowserAI sets

| Preference | Value | What it is for |
|---|---|---|
| `browser.sessionstore.resume_session_once` | true | [The tabs come back](#firefox-reopens-its-last-session-only-when-it-is-told-to) |
| `browser.sessionstore.restore_on_demand` | false | A tab loads without waiting for a click |
| `browser.sessionstore.restore_tabs_lazily` | false | A tab gets its page at once, so Playwright can see it |
| `dom.disable_open_during_load` | true | [Playwright lets every page open windows](playwright.md#it-lets-every-page-open-windows-by-itself); a person's Firefox does not |
| `dom.modelcontext.enabled` | true | [A page can offer tools](#webmcp-needs-two-preferences) |
| `dom.modelcontext.testing.enabled` | true | Playwright can list and call them |
| `toolkit.winRegisterApplicationRestart` | false | [Windows does not start it again](#firefox-asks-windows-to-start-it-again) |
| `signon.rememberSignons` | false | No offer to save a password. Written as a precaution: no box of Firefox was ever seen, with it or without it |

- **Holds for:** Firefox 162.0; `signon.rememberSignons`, 156.0
- **Relied on by:** `BrowserConfiguration.FirefoxSessionRestorePreferences`, `BrowserConfiguration.FirefoxWebMcpPreferences`, `FirefoxProfile`, `PasswordPromptTests.TheFirefoxRememberSignonsPreferenceReachesTheChild`
- **Check again:** `prefs.js` in the profile of a closed session holds each of them that differs from Firefox's default.

### WebMCP needs two preferences

With `dom.modelcontext.enabled` alone a page can register a tool, and Playwright still says "WebMCP is not enabled". It lists and calls a page's tools through `getTools()` and `invokeTool()`, which exist only with `dom.modelcontext.testing.enabled`. The price: every script in the page can list and call the page's tools too.

- **Holds for:** Firefox 162.0
- **Relied on by:** `BrowserConfiguration.FirefoxWebMcpPreferences`, `PageToolTests`
- **Check again:** read `typeof navigator.modelContext.getTools` in a page on a local server, with both preferences and with the first alone.

### Firefox asks Windows to start it again

At its start Firefox registers itself with Windows, with its whole command line. After a restart of the PC, Windows would start it on the session's profile, and BrowserAI would know nothing of it. With `toolkit.winRegisterApplicationRestart` set to false it still registers, and takes that back a moment later. A check directly after the start can therefore see the registration.

- **Holds for:** Firefox 162.0
- **Relied on by:** `FirefoxProfile.RestartRegistrationPreference`, `FirefoxTests.AFirefoxWeLaunchedIsAttributedToItsSessionAndIsNotRegisteredForRestart`
- **Check again:** the test asks Windows with `GetApplicationRestartSettings` until the registration is gone.

## Starting

### A second Firefox on one profile hangs the start

Firefox keeps `parent.lock` in its profile open while it runs. A second Firefox on that profile shows a box, "Firefox is already running, but is not responding", also when it is hidden, and waits behind it. Playwright only knows Chromium's lock file, so its start runs into the limit of three minutes, and its error does not say that the profile is in use. BrowserAI looks at the file first and says which program holds it.

The file stays after Firefox has gone. That it exists says nothing: only a refused attempt to open it shows that somebody has it.

- **Holds for:** Firefox 162.0, `@playwright/mcp` 0.0.88
- **Relied on by:** `FirefoxProfile.Inspect`, `FirefoxProfile.LockFileName`, `FirefoxProfileLockedException`, `FirefoxTests.ThePreflightRefusesAHeldProfileBeforeAnyFirefoxOrWindowExists`
- **Check again:** `isProfileLocked` in the bundle: it has to know `parent.lock` before the check here can go. The box appears on the screen when you start a second one by hand.

### A held Shift key starts it in safe mode, and the start hangs

When Shift is down at the moment Firefox starts, also when it is hidden, it goes into safe mode. It then waits behind a box that asks about safe mode, before its first window, and Playwright's start runs into its three minutes. Somebody who types a capital at that moment is enough. Playwright sets `MOZ_DISABLE_SAFE_MODE_KEY=1`, which switches the key off. It keeps a value that is already in the environment, so an empty one would undo it.

`MOZ_SAFE_MODE_RESTART=1` still forces safe mode. It is how the test makes sure that it would see one: a Firefox in safe mode has a child process with `-safeMode` on its command line.

- **Holds for:** Firefox 162.0, `@playwright/mcp` 0.0.88
- **Relied on by:** `SafeModeKeyTests.AgainstARealFirefoxASessionsBrowserStartsWithItsSafeModeKeySwitchedOff`, `SafeModeWatch`
- **Check again:** the first reads the variable in a running Firefox. In the bundle, search for its name.

### An older Firefox does not open the profile of a newer one

It shows a box, "This profile was last used with a newer version of this application", also when it is hidden, and waits behind it. The newer Firefox opens the profile again with everything in it. `MOZ_ALLOW_DOWNGRADE=1` would let the older one in, and it then deletes the storage of every site that uses the Cache API. So BrowserAI does not set it, and [never goes back to an older version](chromium.md#an-older-chromium-can-sign-a-profile-out-for-good).

- **Holds for:** Firefox 162.0 and then 156.0
- **Relied on by:** `VelopackUpdateClient` (`AllowVersionDowngrade`), `build/release/Test-ReleaseVersion.ps1`
- **Check again:** open a profile with the new Firefox and then with the one before it. The box appears on the screen.

### It knows only one name for each time zone

Playwright's Firefox takes the names in `Intl.supportedValuesOf("timeZone")` and ends the start with `Invalid timezone ID` for any other. 15 of the 331 names that Windows can give are missing, such as `Asia/Calcutta` and `Europe/Kiev`. Chromium takes them all. So when the session's zone is the PC's own, the key is left out, and Firefox finds that zone by itself.

- **Holds for:** Firefox 162.0
- **Relied on by:** `BrowserConfigurationRequest.MachineTimeZone`, `SessionTimeZoneTests.AFirefoxSessionInTheMachinesOwnZoneIsStartedWithoutTheKeyAndEveryOtherSessionWithIt`, `SessionTimeZoneTests.AgainstARealFirefoxADefaultSessionIsInThisMachinesTimeZone`
- **Check again:** open a session with `timezone: Asia/Calcutta` on a PC in another zone.

## Tabs across a resume

### Firefox reopens its last session only when it is told to

With the three `sessionstore` preferences the tabs come back after a clean close, and after a kill too, without a question. Two things differ from Chromium:

- The order can change, and which tab was in front is lost. A tab that was opened with `browser_tabs` is a window of its own.
- A page that was the answer to a form is asked for again with a plain GET.

The tabs arrive after the start has ended, so BrowserAI asks for the list until it stands still for three seconds, or for as long as Firefox needed to start when that was longer, and for thirty seconds at most.

- **Holds for:** Firefox 162.0
- **Relied on by:** `BrowserConfiguration.FirefoxSessionRestorePreferences`, `TabRestore.StartFirefoxAsync`, `SessionTimes.TabRestoreQuiet`, `SessionTimes.TabRestoreWait`
- **Check again:** open three tabs, close the session, resume, and list the tabs every quarter of a second.

### Firefox's error page never reports that it loaded

When a site does not answer, Firefox shows `about:neterror`. Juggler reports `DOMContentLoaded` for that page and never `load`. A start ends only when the first page has reported `load`. If a reopened tab with a dead address were the first page, the start would fail after three minutes, at every resume again.

So the blank page that Playwright asks for stays the first one, and BrowserAI closes it once the reopened tabs are there. Playwright was asked to change this and declined: [issue 43341](https://github.com/microsoft/playwright/issues/43341).

The tab with the dead address keeps that address, and its title does not say what happened. Only `document.documentURI` does: it begins with `about:neterror` and names one of `connectionFailure`, `netTimeout`, `netReset`, `netInterrupt` or `dnsNotFound`. BrowserAI names those tabs in the answer to the resume.

- **Holds for:** Firefox 162.0; the start that fails, 159.0
- **Relied on by:** `BrowserConfiguration.DefaultPageArgument`, `FirefoxErrorPages.ErrorPagePrefix`, `FirefoxErrorPages.NoAnswerCodes`, `TabRestoreTests.AResumedFirefoxSessionWhosePageCannotBeReachedStartsAndSaysSo`
- **Check again:** open a page on a local server, close the session, stop the server and resume. To see the failure, put `about:blank` in `ignoreDefaultArgs` and start the browser server by hand.

### What is on disk when Firefox is killed

A clean close writes everything. A kill keeps what was already written.

| Data | On disk after |
|---|---|
| IndexedDB | At once |
| Cookies | About half a second, sometimes more: in 3 of 26 trials the last ones were lost, once a cookie of 1.65 seconds old |
| Local storage | 5 to 5.5 seconds |
| Which tabs are open, with their session storage | 15 seconds or more. After a start that reopened tabs, a full interval more. Up to an hour when nobody touched the PC for three minutes |

Two preferences would bring the last row down to about two seconds. BrowserAI leaves them alone, because Firefox would then write its session file about every second. A session that is killed on an unattended PC can therefore come back with the tabs of an hour ago.

- **Holds for:** Firefox 162.0
- **Relied on by:** `TabRestore`, `SessionTimes.BrowserCloseCap`
- **Check again:** let a page write a counter to all of them ten times a second, end `firefox.exe` in the Task Manager after a minute, start again and compare the counters. The delays are `network.cookie.db.flushIntervalMs`, `browser.sessionstore.interval` and `browser.sessionstore.interval.idle`.

## What a page sees

### A hidden Firefox has a screen of 1366 by 768

Without a `screen` in the configuration, a hidden Firefox tells every page that its screen is 1366 by 768, also when the page is larger. So a hidden session always gets one. A visible Firefox tells the size of the monitor it is on, and is left alone.

- **Holds for:** Firefox 162.0
- **Relied on by:** `BrowserConfiguration.ScreenFor`, `WindowsLookTests.APageOfASessionReadsThePersonsScreenAndThemeAndOpensNothingByItself`
- **Check again:** read `screen.width` in a page of a hidden Firefox without the key.

### Dark or light comes from Windows

As in Chromium: Firefox reads `AppsUseLightTheme` in the registry, Playwright replaces it by light, and BrowserAI passes the person's own choice on.

- **Holds for:** Firefox 162.0
- **Relied on by:** `WindowsLook`, `WindowsLookTests.EveryLaunchCarriesTheThemeOfWindowsAndStopsPopUps`
- **Check again:** change the setting in Windows, open a new session and read `matchMedia('(prefers-color-scheme: dark)')`.

### A screenshot is whole or refused

Firefox makes a screenshot up to 32,767 pixels on a side, and answers a larger one with an error. It does not repeat the image as [Chromium does](chromium.md#a-screenshot-larger-than-16384-pixels-repeats-itself), so BrowserAI does not check its screenshots and names Firefox as the way out in the refusal for Chromium.

- **Holds for:** Firefox 162.0
- **Relied on by:** `SessionErrors.ScreenshotPastChromiumsLimit`, `ScreenshotLimitTests.AFirefoxSessionsScreenshotIsNeverRead`
- **Check again:** take a full-page screenshot of a page 32,768 pixels high.

## The end of the browser

### Closing the last tab ends Firefox

Chromium stays without a tab. Firefox ends, with code 0, as it does when a person closes the window. BrowserAI therefore remembers whether its last call closed a tab, and says "the last tab was closed" and not "a person closed the window".

- **Holds for:** Firefox 156.0
- **Relied on by:** `LiveSession.TheBrowserEnded`, `SessionCloseCause.LastTabClosed`
- **Check again:** open a session with Firefox, close its one tab with `browser_tabs`, and read the answer.

## Not known

- **Whether a click or a key through Playwright keeps Firefox from writing its tabs only once an hour.** Opening and changing tabs through Playwright does not.
- **What a visible Firefox shows in safe mode.** By its source, a box on the screen. Every trial was hidden.
- **What is left after a power failure**, as [with Chromium](chromium.md#not-known).
