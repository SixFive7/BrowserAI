<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# What BrowserAI relies on in Playwright

This page lists the behaviour of Playwright's MCP server, `@playwright/mcp`, that BrowserAI's code depends on, and how to check each point again when a new version comes in.

`@playwright/mcp` 0.0.88 is a thin package around `playwright-core` 1.67.0-alpha-2026-12-17, and almost everything below lives in the second. "0.0.88" on this page means that pair. It drives Chromium 1259 (160.0.8195.19) and Firefox 1588 (162.0) and runs on Node 26.15.1. What the browsers do by themselves is on [the Chromium page](chromium.md) and [the Firefox page](firefox.md); the numbers BrowserAI derives from any of it are in [the numbers index](numbers.md).

## How to check something here

- **Read it.** The whole program is one readable file, `payload\mcp\node_modules\playwright-core\lib\coreBundle.js`. Search it for the word in backticks.
- **Run it.** Start `payload\node\node.exe payload\mcp\node_modules\@playwright\mcp\cli.js --config <file> --sandbox` with `PLAYWRIGHT_BROWSERS_PATH` set to BrowserAI's browsers folder, and write JSON-RPC lines to its standard input: `initialize`, `notifications/initialized`, then `tools/list` or `tools/call`. `browser_get_config` answers with the configuration the server settled on; the JSON stands between the first `{` and the last `}`. It needs the browser's program on disk, although it starts nothing.
- **Let the suite do it.** Where a test is named, a full run checks the fact by itself.

## The configuration file

BrowserAI writes one JSON file for each browser server it starts and passes two or three switches beside it. `BrowserConfiguration` writes the file, `ChildLaunch` the command line, `ChildEnvironment` the environment.

### A key the file misspells is ignored in silence

The file is read with a plain `JSON.parse` and never checked against a schema. An unknown command-line switch is refused with `error: unknown option` and exit code 1. So a key that upstream renames stops working and nothing says so: the only proof that a setting arrived is the server's own `browser_get_config`.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.RequiredSessionOpinions`, `ConfigRoundTripTests.EveryGeneratedOpinionComesBackFromTheChild`
- **Check again:** `parseConfigFile` in the bundle. Or start the server with a misspelt key in the file and see it start, then with a misspelt switch and see it refuse.

### The environment beats the file, and the command line beats both

The order is defaults, file, environment, command line. The bundle reads 56 variables whose names begin with `PLAYWRIGHT_MCP_`, and most of them map to a key BrowserAI writes. So a browser server gets a list of allowed variables and never BrowserAI's own environment, and the ones that would undo a setting are refused by name as well.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ChildEnvironment.InheritedWhenSet`, `ChildEnvironment.Refused`, `ChildEnvironmentTests`
- **Check again:** `resolveCLIConfigForMCP` for the order and `configFromEnv` for the names. A new name that maps to a key in `BrowserConfiguration` belongs in `ChildEnvironment.Refused`.

### A second list of capabilities replaces the first

`--caps` and `PLAYWRIGHT_MCP_CAPS` do not add to the file's `capabilities`: they take its place, so the tools the file asked for are gone without an error. BrowserAI never passes `--caps` and refuses the variable.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.GrantedCapabilities`, `ConfigRoundTripTests.NothingCanReplaceTheCapabilityListOnTheWayIn`
- **Check again:** `mergeConfig` in the bundle. Or start the server with capabilities in the file and `--caps` with one other word, and count the tools in `tools/list`.

### Without a browser name it opens the person's own Google Chrome

A configuration with no `browserName` gets `channel: "chrome"`, the Chrome that is installed on the PC. With a name and no channel, a hidden launch looks for `chromium-headless-shell`, which BrowserAI never downloads. The channel `chrome-for-testing`, the only alias upstream knows for its own Chromium, picks the full browser, hidden or not. So `browserName` and `channel` are always both written. For Firefox the channel is left out.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.Channel`, `HeadlessBinaryTests`, `ConfigRoundTripTests.TheChildResolvesOurChannelAndOurProfileRatherThanADefault`
- **Check again:** `validateBrowserConfig`, `resolveBrowserParam` and `chromiumAliases` in the bundle. With an empty browsers folder a session has to fail; opening a page would mean it found the person's Chrome.

### Hidden or visible, and the sandbox, are always written down

On Windows an unset `headless` means a visible window, so every file has the key. Chromium's sandbox is on by default and `chromiumSandbox` in the file is honoured. Older versions did neither, so BrowserAI passes `--sandbox` as well.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.RequiredSessionOpinions`, `ChildLaunch.SandboxFlag`, `SandboxFlagTests`
- **Check again:** `launchOptions.headless` and `chromiumSandbox` in `resolveCLIConfigForMCP`. The test reads the command lines of a running Chromium; `--no-sandbox` must be on none.

### The profile folder has to be named

Without `userDataDir` upstream makes a profile for each working directory under `%LOCALAPPDATA%\ms-playwright-mcp` and never removes one. With `isolated` beside a `userDataDir` it refuses to start. BrowserAI writes the session's own `profile` folder and never `isolated`.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.RequiredSessionOpinions` (`browser.userDataDir`), `ConfigRoundTripTests.TheChildResolvesOurChannelAndOurProfileRatherThanADefault`
- **Check again:** `validateBrowserConfig` for the refusal. For the default, leave the key out and look in that folder.

### A size limit on the output folder deletes files

`outputMaxSize`, or `PLAYWRIGHT_MCP_OUTPUT_MAX_SIZE`, makes the server delete the oldest files of the output folder after an answer, until the rest fits. There is no limit when neither is set. BrowserAI never sets it and refuses the variable, because the files are the session's.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ChildEnvironment.Refused`
- **Check again:** `_enforceOutputBudget` in the bundle.

### File links are relative unless the file says otherwise

By default an answer names a file relative to the server's working directory, which a reader of the answer does not know. With `filePaths` set to `absolute` every file an answer points at has its full path.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.FilePaths`, `ConfigRoundTripTests.TheChildHonoursFilePathsAndHandsBackAbsoluteWhereUpstreamDefaultsToRelative`, `FileAccessRootTests`
- **Check again:** the first test asks a real server for both values.

### Upstream's idle timer is off when it is written as 0

`timeouts.idle` closes the browser after a time without calls. BrowserAI counts that time itself and says why a browser closed, so it writes 0, which arms nothing. Leaving the key out would arm upstream's default of an hour.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.NoIdleTimeout`, `BrowserIdleTimer`, `ConfigRoundTripTests.EverySessionLaunchCarriesTheBrowsersOwnRestoreAndAHeadedOneNoIdleTimeout`
- **Check again:** `createIdleTimer` and `defaultIdleTimeout` in the bundle.

## What Playwright adds to a browser's start

### It hides that a program drives Chromium, unless an argument stops it

Upstream adds `--disable-blink-features=AutomationControlled`, which keeps `navigator.webdriver` false, but only when no argument of ours already contains `--disable-blink-features`. BrowserAI writes the switch itself, because its own `--enable-automation` would otherwise turn the property on.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.ChromiumArguments`
- **Check again:** `validateBrowserConfig` for the switch; `navigator.webdriver` in a page of a session has to be `false`.

### It names Chromium features of its own

Upstream passes `--enable-features=CDPScreenshotNewSurface,SkipListAccountsWithoutGaiaCookies`. [Only the last such switch counts](chromium.md#only-the-last---enable-features-counts), and ours comes last, so it has to repeat upstream's names beside `WebMCP`.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.WebMcpFeatureSwitch`, `WebMcpLaunchTests.EveryFeaturePlaywrightsOwnSwitchEnablesIsInBrowserAisWebMcpSwitch`
- **Check again:** `enabledFeatures` in the bundle. The test fails when a name is missing.

### It lets every page open windows by itself

Upstream starts Chromium with `--disable-popup-blocking` and sets Firefox's `dom.disable_open_during_load` to false in the `playwright.cfg` that comes with that build. A person's browser blocks such windows. BrowserAI leaves the switch out and sets the preference back.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.PopupsAllowedSwitch`, `BrowserConfiguration.FirefoxPopupBlockingPreference`, `WindowsLookTests.PlaywrightStillLetsEveryPageOpenWindowsByItself`
- **Check again:** the test reads both files. When it fails, BrowserAI's half may go.

### Its own calls count as a click for about five seconds

A call that touches a page gives the page a user gesture that lasts about five seconds. Within that time the page may open a window, as after a person's click. Later the blocker stops it, and no answer says so, which is why `browser_tabs` carries a note about it.

- **Holds for:** `@playwright/mcp` 0.0.88, Chromium 160.0.8195.19 and Firefox 162.0
- **Relied on by:** the note on `browser_tabs` in `tool-verdicts.json`, `WindowsLookTests.APageOfASessionReadsThePersonsScreenAndThemeAndOpensNothingByItself`
- **Check again:** let a page call `window.open` from a timer, once 2 seconds and once 8 seconds after a `browser_click`. Only the first may open.

### A page sees a light theme and a screen of its own size unless told

Without `colorScheme` every page gets the light theme, whatever Windows has. Without `screen` a page reads a screen exactly as large as itself, which no real PC has. Both are passed on as they are given. `browser_resize` sets the screen back to the size of the page.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `WindowsLook`, `MainMonitor`, `BrowserConfiguration.ScreenFor`, `WindowsLookTests.EveryLaunchCarriesTheThemeOfWindowsAndStopsPopUps`
- **Check again:** read `screen.width` and `matchMedia('(prefers-color-scheme: dark)')` in a page, with the two keys and without them.

### A permission Playwright does not know ends the launch

Playwright has a fixed list of names for each browser, and another name stops the start with `Unknown permission`. The list for Firefox is short and has no `clipboard-read`, so BrowserAI writes permissions for Chromium only. Which ones, and why, is on [the Chromium page](chromium.md#a-list-of-permissions-refuses-everything-it-does-not-name).

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.Permissions`, `PagePermissionTests`
- **Check again:** `doGrantPermissions` in the bundle, once for each browser.

### It opens a blank page and waits for the first page to load

A launch with a profile gets `about:blank` as an argument and ends only when the first page of the browser has reported `load`. For Chromium the blank page would be one more empty tab at every resume, so BrowserAI leaves the argument out. For Firefox it has to stay, because [a restored tab may never report it](firefox.md#firefoxs-error-page-never-reports-that-it-loaded).

Tabs that Chromium has reopened by the time Playwright connects are all waited for. When it reopens them later, Playwright waits for the first one only, so the first list of tabs after a start can miss some that come a moment later.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.DefaultPageArgument`, `TabRestore`, `DeviceTests`
- **Check again:** `loadDefaultContextAsIs` in the bundle: it takes the first page and waits for `load`. `_waitForAllPagesToBeInitialized` is the wait at the connection.

### For a phone it closes the first page Chromium opened

A device whose `isMobile` is true has to be set before its page exists, so Playwright opens a page of its own and closes the first one. On a resume that first page is one of the session's tabs. BrowserAI makes the first page [an empty app window](chromium.md#an-app-window-takes-the-place-of-the-sessions-windows), so the tab that goes is ours. Firefox loses no tab. The file has no key for a device: `--device` is a switch, and its options are laid over the file's.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `DeviceTabs`, `DeviceCatalogue`, `ChildLaunch.DeviceFlag`, `DeviceTests.ASessionResumedAsAPhoneComesBackWithEveryTab`
- **Check again:** `loadDefaultContext` in the bundle, where `isMobile` opens a new page and closes the default one.

### A start may take three minutes before it fails

A launch with a profile that never gets its first answer ends after 180 seconds. So BrowserAI looks for the known traps before it starts anything: [a held Firefox profile](firefox.md#a-second-firefox-on-one-profile-hangs-the-start), [a folder Chromium cannot use](chromium.md#a-profile-folder-chromium-cannot-use-puts-a-box-on-the-screen) and a missing browser.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ChildLaunch.CreateAsync`, `FirefoxProfileLockedException`, `ProfileFolder.WhyUnusableAsync`
- **Check again:** `DEFAULT_PLAYWRIGHT_LAUNCH_TIMEOUT` in the bundle.

## The tools and their answers

### The tool list is the same whatever the configuration says

The list depends on `capabilities` alone, and not on the browser or any other setting. Capabilities whose name begins with `core` are always on, and tools marked `skillOnly` are never listed. So BrowserAI compiles the list into its program, answers `tools/list` without starting anything, and refuses a browser server whose own list differs by one byte. The list with its counts is `upstream/snapshots/tools-list.json`.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `UpstreamToolList`, `BuiltInToolListTests.ASessionOpensInEachFamilyBecauseItsChildListsTheCompiledToolsByteForByte`, `UpstreamSnapshotTests`
- **Check again:** the first test opens a session in each browser. `build/payload/upstream-snapshots.mjs` writes the list again for a new version.

### A page can add tools of its own to the list

With WebMCP on, a page can register tools with the browser, and the server puts them on its `tools/list` after the next snapshot. A snapshot names them in a block that begins `webmcp tools (page-provided, untrusted):`. Their names, descriptions and schemas are the page's words, so a caller reaches them only through `browserai_page_tool`.

The name on the wire is `webmcp_` and the page's name, with every character outside `A-Z a-z 0-9 _ -` replaced by `_` and cut at 64 characters; `tool` when nothing is left; and `_2`, `_3` behind it for a second tool of the same name. `annotations.title` holds the name as the page gave it. The page can cut that name in the middle of a character, which .NET parses and cannot hand over; `PageTools.In` then counts it as no title. A display title that the page sets is nowhere in the list.

Each snapshot asks every frame for its tools again, and leaves out a frame that does not give them within five seconds. A navigation is answered five seconds after the page itself is there, also when a frame of it is still loading. Neither is said in the answer.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `PageTools.WireNameFor`, `PageTools.WirePrefix`, `PageTools.SanitisedMaximumLength`, `PageToolTests`
- **Check again:** `toMcpToolDefinition`, `sanitizeToolName`, `kListTimeout` and `navigate` in the bundle.

### A page's tool may never answer, and upstream waits 30 seconds

Upstream ends such a call after 30 seconds, and nothing BrowserAI passes changes that. The server answers other calls meanwhile, and leaving the page or closing the tab ends the call. BrowserAI's own limit is shorter, so that the caller reads BrowserAI's explanation.

- **Holds for:** `@playwright/mcp` 0.0.88, Chromium 160.0.8195.19 and Firefox 162.0
- **Relied on by:** `SessionToolSurface.PageToolBudget`, `PageToolTests.APageToolThatNeverAnswersIsAbandonedOnBrowserAiSOwnClockAndTheSessionSurvivesIt`
- **Check again:** register a page tool whose handler never returns, call it straight at the server and time the answer.

### An action gets five seconds unless the file gives it more

`timeouts.action` is 5,000 ms by itself and `timeouts.navigation` 60,000. Clicks, drags, drops, hovers, choices, text, screenshots and a wait for a text count as actions; the mouse and key tools have no limit. On a busy PC five seconds run out while nothing is wrong, so BrowserAI writes [longer ones](numbers.md#sessions-and-browsers-sessiontimes).

The answer is then `isError: true` with `TimeoutError: browserBackend.callTool: Timeout 30000ms exceeded.` and, for an action on an element, a log of what was tried. The next call can work. A click can have done its work all the same, and the log then has a line `performing click action`. For a click that something covers it has `intercepts pointer events` and no such line. The same error without a log comes from the read of the page after the action. A screenshot is taken before its file name is looked at, so a name that is refused can get this answer too.

No setting changes these limits:

| What | Limit |
|---|---|
| A snapshot, a step of a script without a time of its own, a tool of the page | 30 s |
| A browser that closes, before it is ended | 30 s |
| `browser_wait_for` with a time | 30 s at most |
| After an action: the page that it opened, or the requests that it began | 10 s, or 5 s; the answer comes without them |
| A page that opened, until everything on it is there | 5 s; the answer comes without it |
| [The tools of a page](#a-page-can-add-tools-of-its-own-to-the-list) in a snapshot | 5 s; they are left out |

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `SessionTimes.ActionLimit`, `SessionTimes.NavigationLimit`, `UnfinishedAction`, `ActionLimitTests`, `FirefoxSessionTests.AFirefoxScreenshotThatOutlastsUpstreamsActionTimeoutIsAnsweredWithItAndTheNextIsWhole`, `AskedAgain`, `ToolCalls.CallOkAsync`, `SuspendedBrowser`, `FileAccessRootTests.AWriteOutsideTheSessionIsRefusedAndOneInsideItLands`, `TraceViewerTests.InARealBrowserATraceOpensFromItsLinkAndReplaysWhatTheAgentDid`
- **Check again:** `defaultConfig`, `waitForCompletion`, `closeOrKill` and `navigate` in the bundle. `ActionLimitTests` meets the limit in both browsers.

### A page that goes on to another address while it is asked gives an error

The answer is `isError: true` with `browserBackend.callTool: Execution context was destroyed, most likely because of a navigation`. It says nothing about the page: the same question is answered once the page is there. A page that goes on by itself, as the trace viewer's tab does, can give it at any call.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `AskedAgain.ThePageWentOn`, `TraceViewerTests`, `TabRestoreTests`
- **Check again:** search the bundle for `Execution context was destroyed`.

### A failed call can still carry the page's own words

`isError` says that the answer has an error section. The same answer can also hold the page's title and console lines, which a page can write as it likes. So BrowserAI rewrites one clause only, which it matches whole, and only in an answer with `isError`.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserProxy` (`Remediate`), `ProvisioningRemediationTests.APageQuotingUpstreamsAdviceInASuccessfulAnswerIsForwardedUntouched`
- **Check again:** search the bundle for `isError: true` where an answer is put together from its sections.

### A missing browser is answered with a command that would do harm

The text is `Browser "<name>" is not installed; expected executable at <path>. Run ` followed by `npx @playwright/mcp install-browser <name>` in backticks and `to install`. For a missing recorder it says `FFmpeg` and the target `ffmpeg`. That command would download another version into another folder, so BrowserAI replaces the clause with its own tool.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ProvisioningRemediation.Rewrite`, `ProvisioningRemediationTests.ARealChildWithNoBrowsersStillSaysTheSentenceTheRewriteIsAnchoredOn`
- **Check again:** `throwIfExecutableMissing` in the bundle. The test asks a real server with an empty browsers folder.

### Nothing makes a screenshot smaller

An image in an answer has as many pixels as the page or the element, or as `fullPage` makes it, and whoever reads it pays for all of them. So BrowserAI limits the size of a page at the start, and the screenshot tool carries a note.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.DefaultViewport`, the note on `browser_take_screenshot` in `tool-verdicts.json`, `VerticalSliceTests.AScreenshotComesBackInlineAsWellAsAsAFileWithALegibleName`
- **Check again:** take a screenshot of a page of 2560 by 1440 and read the size in the image's header.

### Coordinates in a snapshot cost half as much text again

`browser_snapshot` returns the whole page as text. With `snapshot.boxes` on, each element carries its place, which made large pages 42 to 77 percent longer. BrowserAI turns it off, and the three mouse tools tell the caller to ask for `boxes: true` in the call that needs it.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `snapshot.boxes` in the file `BrowserConfiguration` writes, `ModelSurfaceTests.EveryCoordinateToolCarriesANoteToAskForBoxesFirst`
- **Check again:** take the snapshot of one large page with `boxes: true` and with `boxes: false` and compare the lengths.

### One answer of `browser_tabs` can hold two lists

The tool writes its own list under `### Result`. When a tab changed before the answer was finished, a second and newer list follows under `### Open tabs`. A tab that is still opening is listed without an address. The current tab carries `(current)`, and the line of a tab in an isolated context ends with `[isolatedContext: name]`. What comes after the lists can hold a page's own text: the message of an open dialog stands under `### Modal state` as the page wrote it, line breaks and headings included. A title and an address stand on the line as the page wrote them, so a page can put the mark between the two into its own title, and then no reading of the line says for certain where the address begins.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `UpstreamTab.ParseList`, `PageTools.CurrentTabUrl`, `TabRestoreTests.TheTabListIsReadTheWayUpstreamWritesIt`
- **Check again:** ask for the list while a page opens tabs, several times, and read the headings.

### Two of its tools wait for a person

`browser_annotate` opens a visible window of a second browser and waits until somebody has drawn on the page; it has no time limit. `browser_resume` lets a paused page go on and then waits for the next pause. In a session nobody watches neither would end, so both are denied.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** the `deny` rows in `tool-verdicts.json`, `SessionPolicyTests`
- **Check again:** read both handlers in the bundle and look for a limit on the wait. A call to `browser_annotate` puts a window on the screen.

### The code tool runs outside the page, and reaches everything

`browser_run_code_unsafe` belongs to `core`, so no setting of Playwright's removes it. Its code runs in the browser server and not in the page: Playwright's own description says that this is like letting somebody run any code on the PC. `page.context().cookies()` in it returns cookies that a page's script cannot read. BrowserAI refuses the tool until the person switches it on, and uses it itself for two small scripts. A caller can also pause its own page with it; the calls after that wait until the session is closed.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `SessionPolicyTests.ASessionPermitsEveryToolItAdvertisesAndTheOneThatWouldHangIsNotAdvertised`, `OwnCodeSwitch`, `TabRestore.RunCodeTool`, `DeviceTabs`
- **Check again:** set an `HttpOnly` cookie from a local server and read it with the tool.

### Every answer uses up what happened since the last one

An answer reports the new title, new console lines and new downloads since the answer before it, and a screenshot or a list of tabs is an answer too. A call that BrowserAI makes between two calls of the agent takes those reports away from the agent. So BrowserAI does its own work in a page before the agent's first call. `browserai_page_tool` with a `page` is the one exception: it asks for the list of tabs first.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `LiveSession.BrowserStartSettled`, `TabRestore.StartFirefoxAsync`, `PageTools.ResolvePageToolAsync`
- **Check again:** let a page start a download by itself, take a screenshot, and see that the call after it no longer names the download.

## Not known

- **What a visible browser shows while its page is paused.** A caller can pause its own page with [the code tool](#the-code-tool-runs-outside-the-page-and-reaches-everything). Every trial was hidden.
