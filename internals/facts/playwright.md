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

The order is defaults, file, environment, command line. The bundle reads 56 variables whose names begin with `PLAYWRIGHT_MCP_`, and most of them map to a key BrowserAI writes. So a child gets a list of allowed variables and never BrowserAI's own environment, and the ones that would undo a setting are refused by name as well.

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

### It names Chromium features of its own, and only the last list counts

Upstream passes `--enable-features=CDPScreenshotNewSurface,SkipListAccountsWithoutGaiaCookies`. Chromium reads only the last `--enable-features` on its command line, and ours comes last, so BrowserAI's switch has to repeat upstream's names beside `WebMCP`.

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

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration.DefaultPageArgument`, `FirefoxRestore`
- **Check again:** `loadDefaultContextAsIs` in the bundle: it takes the first page and waits for `load`.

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

The list depends on `capabilities` alone, and not on the browser or any other setting. Capabilities whose name begins with `core` are always on, and tools marked `skillOnly` are never listed. So BrowserAI compiles the list into its program, answers `tools/list` without starting anything, and refuses a browser server whose own list differs by one byte. The list with its counts is `upstream-snapshots/tools-list.json`.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `UpstreamToolList`, `BuiltInToolListTests.ASessionOpensInEachFamilyBecauseItsChildListsTheCompiledToolsByteForByte`, `UpstreamSnapshotTests`
- **Check again:** the first test opens a session in each browser. `build/upstream-snapshots.mjs` writes the list again for a new version.

### A page can add tools of its own to the list

With WebMCP on, a page can register tools with the browser, and the server puts them on its `tools/list` after the next snapshot. A snapshot names them in a block that begins `webmcp tools (page-provided, untrusted):`. Their names, descriptions and schemas are the page's words, so a caller reaches them only through `browserai_page_tool`.

The name on the wire is `webmcp_` and the page's name, with every character outside `A-Z a-z 0-9 _ -` replaced by `_` and cut at 64 characters; `tool` when nothing is left; and `_2`, `_3` behind it for a second tool of the same name. `annotations.title` holds the name as the page gave it. A display title that the page sets is nowhere in the list.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `PageTools.WireNameFor`, `PageTools.WirePrefix`, `PageTools.SanitisedMaximumLength`, `PageToolTests`
- **Check again:** `toMcpToolDefinition` and `sanitizeToolName` in the bundle.

### A page's tool may never answer, and upstream waits 30 seconds

Upstream ends such a call after 30 seconds, and nothing BrowserAI passes changes that. The server answers other calls meanwhile, and leaving the page or closing the tab ends the call. BrowserAI's own limit is shorter, so that the caller reads BrowserAI's explanation.

- **Holds for:** `@playwright/mcp` 0.0.88, Chromium 160.0.8195.19 and Firefox 162.0
- **Relied on by:** `SessionToolSurface.PageToolBudget`, `PageToolTests.APageToolThatNeverAnswersIsAbandonedOnBrowserAiSOwnClockAndTheSessionSurvivesIt`
- **Check again:** register a page tool whose handler never returns, call it straight at the server and time the answer.

### An action gets five seconds, a screenshot too

`timeouts.action` is 5,000 ms unless the file says otherwise, and BrowserAI leaves it. A screenshot counts as an action, and on a busy PC it can answer `isError: true` with `TimeoutError: browserBackend.callTool: Timeout 5000ms exceeded.` The next one is whole. A navigation gets 60 seconds, and after every action the server waits 500 ms for the page to settle.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `FirefoxSessionTests.AFirefoxScreenshotThatOutlastsUpstreamsActionTimeoutIsAnsweredWithItAndTheNextIsWhole`, `AskedAgain`, `SuspendedBrowser`
- **Check again:** `defaultConfig` in the bundle. The test suspends a real Firefox and reads the answer.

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

The tool writes its own list under `### Result`. When a tab changed before the answer was finished, a second and newer list follows under `### Open tabs`. A tab that is still opening is listed without an address. The current tab carries `(current)`. A title and an address stand on the line as the page wrote them, so a page can put the mark between the two into its own title, and then no reading of the line says for certain where the address begins.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `FirefoxRestore`, `PageTools.CurrentTabUrl`, `FirefoxRestoreTests.TheTabListIsReadTheWayUpstreamWritesIt`
- **Check again:** ask for the list while a page opens tabs, several times, and read the headings.

### Two of its tools wait for a person

`browser_annotate` opens a visible window of a second browser and waits until somebody has drawn on the page; it has no time limit. `browser_resume` lets a paused page go on and then waits for the next pause. In a session nobody watches neither would end, so both are denied.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** the `deny` rows in `tool-verdicts.json`, `SessionPolicyTests`
- **Check again:** read both handlers in the bundle and look for a limit on the wait. A call to `browser_annotate` puts a window on the screen.

### The code tool reaches everything the other tools reach

`browser_run_code_unsafe` belongs to `core`, so no setting removes it, and `page.context().cookies()` in it returns cookies that a page's script cannot read. So refusing the cookie and storage tools would protect nothing. BrowserAI uses the tool itself, for two small scripts. A caller can also pause its own page with it; the calls after that wait until the session is closed.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `SessionPolicyTests.ASessionPermitsEveryToolItAdvertisesAndTheOneThatWouldHangIsNotAdvertised`, `FirefoxRestore.RunCodeTool`, `DeviceTabs`
- **Check again:** set an `HttpOnly` cookie from a local server and read it with the tool.

### Every answer uses up what happened since the last one

An answer reports the new title, new console lines and new downloads since the answer before it, and a screenshot or a list of tabs is an answer too. A call that BrowserAI makes between two calls of the agent takes those reports away from the agent. So BrowserAI does its own work in a page before the agent's first call. `browserai_page_tool` with a `page` is the one exception: it asks for the list of tabs first.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `LiveSession.BrowserStartSettled`, `FirefoxRestore.StartAsync`, `SessionManager.ResolvePageToolAsync`
- **Check again:** let a page start a download by itself, take a screenshot, and see that the call after it no longer names the download.

## The files it writes

### Generated names and given names land in different folders

A file without a given name goes to `outputDir` as `<prefix>-<moment>.<extension>`. A name the caller gives is resolved against the server's working directory. BrowserAI makes both the session's `output` folder. A path outside the two is refused with `File access denied`. Downloads land in `outputDir` under the name the site gave; `downloadsPath` holds the browser's raw copy. The prefixes are in `upstream-snapshots/tools-list.json` under `artifactPrefixes`.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ChildLaunch.CreateAsync`, `SessionInventory`, `BrowserConfiguration.AllowUnrestrictedFileAccessKey`, `FileAccessRootTests.AWriteOutsideTheSessionIsRefusedAndOneInsideItLands`, `RouteBodyFileTests`
- **Check again:** `checkFile` and `outputFile` in the bundle. The tests ask a real server.

### Several of its files hold logins in plain text

`SessionInventory` names these to whoever asks what a session holds.

| File | What is in it |
|---|---|
| `storage-state-*.json`, from `browser_storage_state` | Cookies and local storage. IndexedDB is left out |
| A trace, in `traces\` | Typed text in the action log, cookies in the network log |
| `session-<ms>\session.md`, the transcript | Every call that succeeded, with its arguments and result; typed passwords |
| `*.har`, the capture | Every request and answer with its headers |
| `page-*.yml`, a snapshot in a file | What stands in the fields of the page |
| `request-*` and `response-*` | One request or answer |

A video without a file name is `.mp4` in Chromium and `.webm` in Firefox. Chromium writes an `.mp4` itself; every `.webm` needs `ffmpeg`, also the one of a Chromium that was given such a name.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `SessionInventory`, `ProvisionedBrowsers.NeededBy`, `CatchUpTests.EveryFileThatHoldsLoginDataInClearTextIsNamed`
- **Check again:** type a word into a password field, let a local server set a cookie, make one of each file and search them for both. A new prefix in `artifactPrefixes` needs a place in `SessionInventory`.

### The transcript is `saveSession`, and it leaves failures out

`saveSession` is the only key that writes a record of a whole session. It holds each call that succeeded and none that failed. With it on, the server writes `Session: <folder>` to its standard error as it starts, which is no error.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** the `transcript` argument, `StandardErrorClassifierTests.ARealHealthyStartPrintsTheBenignSessionLineAndIsNotWarnedAbout`
- **Check again:** `SessionLog` in the bundle.

### A capture is written only by a clean close

`recordHar` writes its file when the browser context closes, and empties the file first. So a killed browser, or a server whose input simply ended, leaves no capture, and a second run with the same name would destroy the first one's. BrowserAI gives every start a name of its own, asks the browser to close before it ends the server, and says when a capture was lost. Requests of a service worker would be missing, so service workers are blocked while a capture runs.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserConfiguration`, `RunOptionTests.NetworkCaptureWritesAHarAndBlocksServiceWorkers`, `CloseOrderingTests.ACloseNoCallerMadeSaysInTheLogThatTheRunsCaptureIsLost`
- **Check again:** `HarRecorder` in the bundle. End one server after `browser_close` and one by closing its input, and look for the file.

### A capture misses tabs in an isolated context

`browser_tabs` can open a tab in an isolated context. All contexts write to the one capture file, and the last one wins, which is the default context. Upstream has said that this stays. BrowserAI refuses `isolatedContext` while a capture runs and points to tracing, which gives each context a trace and a network log of its own. An isolated context starts without cookies and leaves nothing in the profile.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** the `refuse` entry of `browser_tabs` in `tool-verdicts.json`, `ToolVerdicts`, `IsolatedContextTracingTests.ATabInAnIsolatedContextIsTracedOnItsOwn`
- **Check again:** `_createIsolatedContext` in the bundle: while it hands on the session's own `recordHar`, nothing has changed. Upstream's issue is microsoft/playwright#44199.

### The trace viewer is a folder of files

`playwright-core\lib\vite\traceViewer` needs a server with two routes: its own files and the files of one trace.

- It opens a trace that is not a ZIP file only under the name `<trace>.json`. That file does not exist: the server answers the name with a list, `{"entries":[{"name","path"}]}`, of the trace and the files in the folders beside it.
- Its service worker keeps what it read under the whole address, so each opening gets a new address.
- Its own requests, passed on by that worker, say `Sec-Fetch-Dest: empty` in Chromium where a tab's opening says `document`. Firefox calls an opening that came through the page's own reload `cross-site`. The gate lets both through.
- It shows an empty `data:` page in a frame where an action has no picture, so its content policy has to allow `frame-src data:`.
- It replays the recorded page in a frame of its own origin, so a trace is served on a port of its own and never on the port of BrowserAI's page.

Upstream's own `show-trace` would be one more process to end before an update.

- **Holds for:** `@playwright/mcp` 0.0.88, Chromium 160.0.8195.19 and Firefox 162.0
- **Relied on by:** `TraceViewers`, `PageGate`, `TraceViewerTests.InARealBrowserATraceOpensFromItsLinkAndReplaysWhatTheAgentDid`
- **Check again:** the test makes a trace and opens it in both browsers.

### Every start leaves a folder behind when it is killed

A launch makes a `playwright-artifacts-*` folder in the temporary folder and removes it only at a clean close. Each session has a temporary folder of its own, so the remains go when the session goes.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ChildLaunch.CreateAsync` (`temporaryDirectory`), `SessionLayout.TemporaryFolderName`, `SessionCloseTests.ASessionChildsTemporaryFolderIsAVisibleFolderOfItsSession`
- **Check again:** search the bundle for `playwright-artifacts-`.

## Closing and ending

### `browser_close` ends the browser, and the next call starts a new one

The server stays up, and the next browser call starts another browser on a blank page without a word. `browser_close` with no browser open even starts one in order to close it. So BrowserAI denies the tool to callers, sends it itself, and refuses every later call until the session is resumed, which starts a new server.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `LiveSession.BrowserCloseTool`, `SessionCloseTests.BrowserAiCloseWithNoBrowserUpClosesTheSessionWithoutStartingOne`
- **Check again:** send `browser_close` and then `browser_snapshot` straight to a server, and count the browser's processes.

### The answer to `browser_close` can be an error although the browser closed

The answer lists the errors that a page threw since the last one, and is then marked as an error. The code that was run stands in it as well, with the line `await browser.close();`. Without that line the tool failed before it came to the close, and the browser is still open.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `LiveSession.Confirms`, `SessionCloseTests.ACloseSaysWhetherTheBrowserConfirmedIt`
- **Check again:** let a page throw an error in a timer, close the browser, and read the answer.

### A browser that ends by itself is not reported

When a person closes the window or the browser crashes, the server says nothing on the wire. BrowserAI watches the browser's process instead.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserExitWatch`, `LiveSession.TheBrowserEnded`
- **Check again:** end the browser of a running server and read its output: no line arrives.

### The end of its input closes it, a second close kills

Closing the server's standard input closes the browser cleanly and ends the server; after 15 seconds it ends the browser's processes with `taskkill /T /F` and exits. When the input ends while a `browser_close` is still at work, the second close counts as impatience and the browser is killed at once, with what it had not yet written. So BrowserAI sends `browser_close`, waits for the answer as long as [Chromium's cookies](chromium.md#what-is-on-disk-when-a-browser-is-killed) can need, and only then closes the input.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ChildProcessSession`, `SessionTimes.BrowserCloseCap`, `SessionTimes.ChildShutdown`, `CloseOrderingTests.AgainstARealBrowserAResumeDuringASlowCloseWaitsAndTheWriteBeforeItSurvives`
- **Check again:** `setupExitWatchdog` and `gracefullyClose` in the bundle.

### Its server runs and loads nothing from its working folder

That folder is the session's `output`, where downloads arrive. Node looks for modules, `package.json` and `.env` files beside the script or on request, and the server reads no settings but the file that BrowserAI names. Its other commands do look in the working folder: `codegen` reads `playwright.env`, and the browser tool for a terminal reads `.playwright/cli.config.json`. The programs it starts, a browser and ffmpeg, get the same working folder. Windows has every library that Node and ffmpeg name in System32 and looks there first. Chromium and Firefox name libraries that Windows does not have, and take none from the working folder.

- **Holds for:** `@playwright/mcp` 0.0.88, Node.js 26.15.1, Chromium 160.0.8195.19, Firefox 162.0
- **Relied on by:** `ChildLaunch`, which gives the server that folder
- **Check again:** `OutputFolderTests.NothingInTheOutputFolderIsRunOrLoadedByASession`. `killProcessTree` in the bundle is the one place that starts a program by its bare name.

### A browser is listed for other programs only on request

With `browser.bind` or `PLAYWRIGHT_MCP_BIND` the server writes a file about the browser into `%LOCALAPPDATA%\ms-playwright\b`, through which any program of the same user can drive it. BrowserAI sets neither, so nothing is written. Older BrowserAI versions carried a Playwright that always wrote one. The background removes those files, which have the title `BrowserAI` or `BrowserAI (2)`, once their browser is gone.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ServerRegistryResidue`, `PlaywrightRegistryTests.ABrowserASessionOpensIsNotListedInPlaywrightsRegistry`
- **Check again:** `bindOptionsFromConfig` in the bundle. The test looks in the folder while a session is open.

### Its standard error is quiet when all is well

A healthy start writes nothing there, except the transcript's `Session:` line. A refused switch or a broken configuration does reach it. What the browser itself says goes into the text of a failed start under `Browser logs:`.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `StandardErrorClassifier`, `StandardErrorClassifierTests.AStartupDiagnosticFromARealChildReachesTheLogAtAWarning`
- **Check again:** the two tests with a real server, one healthy and one refused.

## Downloading a browser

BrowserAI runs `cli.js install-browser <family> --no-shell --no-progress` with the browsers folder in `PLAYWRIGHT_BROWSERS_PATH`. `BrowserProvisioner` watches it.

### The first download of each browser

A person is told these figures while they wait. `ffmpeg` and `winldd` come with the first family and serve both.

**Chromium, by exact `content-length` from the CDN: 331.1 MB down.** `chrome-win64.zip` 329,271,858 B, `ffmpeg-win64.zip` 1,663,577 B and `winldd-win64.zip` 128,684 B = **331,064,119 B**.

| Firefox | Bytes down |
|---|---:|
| `firefox-win64.zip` | 134,618,278 B |
| `ffmpeg-win64.zip` | 1,663,577 B |
| `winldd-win64.zip` | 128,684 B |
| **total** | **136,410,539 B = 136.4 MB** |

- **Holds for:** `@playwright/mcp` 0.0.88: Chromium 1259, Firefox 1588, `ffmpeg` 1013, `winldd` 1007
- **Relied on by:** `BrowserProvisioner.FirstRunDownloadBytes`, `FirstRunCache`, `ProvisioningTests.TheQuotedFirstRunDownloadSizeIsTheFigureTheKnowledgeBasePublishes`, which reads the two totals from this page
- **Check again:** ask each address for its `content-length` with `curl -sI`. Chromium is at `https://cdn.playwright.dev/builds/cft/<version>/win64/chrome-win64.zip`; the paths of the others are in `DOWNLOAD_PATHS` in the bundle, their numbers in `playwright-core\browsers.json`.

### The archive goes to the temporary folder

Upstream downloads into `%TEMP%\playwright-download-*` and makes the browser's own folder only when it begins to unpack. Nothing reports progress on a pipe, so bytes on disk are the only sign of life. BrowserAI points `TEMP` and `TMP` at a folder for each family inside the browsers folder, so that one measurement sees the download and the unpacking. What a killed install leaves there, the next one removes first.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserProvisioner.DownloadDirectoryName`, `ProvisioningTimers.StallCap`, `ProvisioningTests.TheStallCapStopsADownloadThatNeverProgresses`
- **Check again:** run an install into an empty folder with `TEMP` set and watch both folders grow.

### Two installs into one folder wait for each other

Upstream takes the lock `<browsers folder>\__dirlock` before it writes anything. A second install waits, writes nothing for up to 470 seconds, and then fails: on a slow connection that is less than a download of Chromium takes. A lock that has not been renewed for 10 seconds, as a killed install leaves it, is taken over, and the install it was taken from then ends with an error about it. So BrowserAI starts one installer at a time for a browsers folder, and the limit on an install without progress is longer than the 470 seconds.

- **Holds for:** `@playwright/mcp` 0.0.88, Node 26.15.1
- **Relied on by:** `BrowserProvisioner.InstallerTurn`, `SessionTimes.ProvisioningStallCap`, `PayloadTests.UpstreamStillSerialisesEveryInstallOnOneLockOverTheWholeBrowsersRoot`
- **Check again:** the retry numbers beside `__dirlock` in the bundle. To time it, start a second install while the first runs on a slow connection.

### A browser counts as installed when its marker file is there

`INSTALLATION_COMPLETE` in the browser's folder is written last. Every later install looks no further, also when the program beside it is damaged. A damaged `chrome.exe` fails to start with `spawn EFTYPE` or `spawn UNKNOWN`, and only deleting the folder brings a new one. That is what `browserai_reinstall_browser` does. A folder without the marker stays until the new archive is there, and is deleted just before that is unpacked.

- **Holds for:** `@playwright/mcp` 0.0.88 for the marker, `playwright-core` 1.64.0-alpha-1790635538000 for the two errors
- **Relied on by:** `BrowsersManifest.InstallationCompleteMarker`, `ProvisioningRemediation.Replacement`, `ReinstallBrowserTests`
- **Check again:** `browserDirectoryToMarkerFilePath` in the bundle. In a copy of the browsers folder, replace `chrome.exe` by an empty file, run the install and start it.

### The folder names come from `browsers.json`

A browser lives in `<name>-<revision>`, with every `-` in the name turned into `_`, so `chromium-1259` and `chromium_headless_shell-1259`. The programs are `chrome-win64\chrome.exe` and `firefox\firefox.exe` in it. `PLAYWRIGHT_BROWSERS_PATH` has to be absolute: a relative one is resolved against `INIT_CWD` first.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowsersManifest`, `BrowserRevision.DirectoryName`, `ProvisionedBrowsers.ExecutableWithin`, `ChildLaunch.CreateAsync`, `RevisionPruneTests.TheDirectoryNameIsSpelledTheWayUpstreamSpellsIt`
- **Check again:** `readDescriptors`, `EXECUTABLE_PATHS` and `registryDirectory` in the bundle.

### Upstream deletes browsers it thinks nobody uses

An install removes every browser folder that no file in `.links` accounts for, unless `PLAYWRIGHT_SKIP_BROWSER_GC` is set. A browser of another BrowserAI version, in use at that moment, is such a folder. BrowserAI forces the variable and removes old revisions itself, after it has checked that nothing runs from them. The command `uninstall` deletes the variable and then cleans up, so nothing here may ever run it.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ChildEnvironment.Forced`, `RevisionPrune`, `PlaywrightCommandLineTests.NothingHandsPlaywrightTheVerbThatRemovesEveryBrowser`
- **Check again:** `_validateInstallationCache` and `uninstallBrowsers` in the bundle.

### One variable stops downloads nobody asked for

`PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD` stops the download that npm's own install and upstream's command-line tool would start, and not `install-browser`, so every child gets it.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ChildEnvironment.Forced`, `build/Build-Payload.ps1`
- **Check again:** search the bundle for the name.

### Chromium has one address to come from, the rest have three

An install tries five times and takes the next address each time. For Chromium there is one, `cdn.playwright.dev`; for Firefox, `ffmpeg` and `winldd` there are three. `PLAYWRIGHT_DOWNLOAD_HOST` and the three variants for one browser would send the download elsewhere, and only the length of the file is checked, never a checksum. So BrowserAI refuses all four. `HTTPS_PROXY` and `NODE_EXTRA_CA_CERTS` work and are passed on.

The download knows no other proxy than one in the environment, `HTTPS_PROXY` and else `ALL_PROXY`, and Node trusts only its own certificates. So BrowserAI asks Windows for its proxy and sets `HTTPS_PROXY` to that, and sets `NODE_USE_SYSTEM_CA=1`, with which Node trusts those of Windows as well. A proxy that wants a sign-in answers 407, and the error of the installer then has `server returned code 407`.

- **Holds for:** `@playwright/mcp` 0.0.88 for the addresses, the names and the proxy; Node 26.15.1 for the certificates. No real proxy was tried.
- **Relied on by:** `ChildEnvironment.Refused`, `ChildEnvironment.InheritedWhenSet`, `InstallerNetwork`, `ProvisioningTests.TheInstallerInheritsNoDownloadHostAndNoStallTimeoutOverride`
- **Check again:** `cftUrl`, `PLAYWRIGHT_CDN_MIRRORS`, `_downloadURLs` and `getProxyForUrl` in the bundle. For the certificates, count `tls.getCACertificates('default')` in the payload's Node with the variable and without it.

### A silent connection is given up after 30 seconds

`NET_DEFAULT_TIMEOUT` covers each connection of a browser download, unless `PLAYWRIGHT_DOWNLOAD_CONNECTION_TIMEOUT` is set, which BrowserAI never does. So BrowserAI's own limits are for what this one does not see: waiting for the lock and unpacking.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserProvisioner.UpstreamStallTimeout`, `BrowserProvisioner.UpstreamStallTimeoutVariable`
- **Check again:** `downloadSocketTimeout` in the bundle.

### Firefox does not start without `winldd`

Before a Firefox starts, upstream checks with `winldd` that Windows has the libraries it needs, and remembers a good result for 30 days. Without `winldd` the start fails. Chromium has no such check. `PLAYWRIGHT_SKIP_VALIDATE_HOST_REQUIREMENTS` would switch it off and write a line to standard error at every start, so BrowserAI refuses it.

`install-browser ffmpeg` downloads whichever of `ffmpeg` and `winldd` is missing, so one command repairs both.

- **Holds for:** `@playwright/mcp` 0.0.88 for the check, 0.0.79 for the command
- **Relied on by:** `ProvisionedBrowsers.NeededToStart`, `ProvisionedBrowsers.SharedInstallTarget`, `ProvisioningTests.AFirefoxWithoutTheHelperItStartsWithIsNotCalledInstalled`, `ReinstallBrowserTests.TheSharedTargetRemovesAndRebuildsEveryComponentBothFamiliesUse`
- **Check again:** `_validateHostRequirementsForExecutableIfNeeded` in the bundle and which browsers have `_validateHostRequirements`. For the command, run it into an empty folder and expect both.

## The package

### `@playwright/mcp` names one exact `playwright-core`

The version that counts is the one `@playwright/mcp` declares, an alpha build. npm's `latest` for `playwright-core` is another, older line. The build stops when the two differ.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `build/Build-Payload.ps1`, `PayloadTests.TheLockRecordsUpstreamsOwnExactPinOfPlaywrightCore`, `drift-check.json`
- **Check again:** `npm view @playwright/mcp dependencies`.

### The package holds no Windows program

It is JavaScript and one `.wasm` file. A native file in a new version has to be looked at before it ships.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `PayloadTests.TheVendoredTreeCarriesNoPlatformNativeBinary`
- **Check again:** the tests read the whole tree.

### Node's licence is only in its ZIP file

nodejs.org also offers `node.exe` by itself, without the `LICENSE` that has to travel with it. So the build takes the ZIP file and checks it against `SHASUMS256.txt`.

- **Holds for:** Node 26.15.1
- **Relied on by:** `build/Build-Payload.ps1`, `ThirdPartyNoticeTests`
- **Check again:** list `https://nodejs.org/dist/v<version>/win-x64/`: there is a `node.exe` and no licence.
