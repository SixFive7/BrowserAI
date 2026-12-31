<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# What Playwright writes, closes and downloads

This page lists what BrowserAI relies on about the files of Playwright's MCP server, `@playwright/mcp`, about its end, and about how it brings a browser to the PC. How the server is set up and what its tools answer is on [the Playwright page](playwright.md), which also says [how to check something here](playwright.md#how-to-check-something-here) and what "0.0.88" means.

## The files it writes

### Generated names and given names land in different folders

A file without a given name goes to `outputDir` as `<prefix>-<moment>.<extension>`. A name the caller gives is resolved against the server's working directory. BrowserAI makes both the session's `output` folder. A path outside the two is refused with `File access denied`. Downloads land in `outputDir` under the name the site gave; `downloadsPath` holds the browser's raw copy. The prefixes are in `upstream/snapshots/tools-list.json` under `artifactPrefixes`.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ChildLaunch.CreateAsync`, `SessionInventory`, `BrowserConfiguration.AllowUnrestrictedFileAccessKey`, `FileAccessRootTests.AWriteOutsideTheSessionIsRefusedAndOneInsideItLands`, `RouteBodyFileTests`
- **Check again:** `checkFile` and `outputFile` in the bundle. The tests ask a real server.

### It follows a file name to the end before it refuses it

`checkFile` asks Windows where a name leads, links included, and only then compares that with the two folders. For a name on another computer, such as `\\server\share\x.png`, that question alone connects to it, and Windows signs in there as the user. So BrowserAI refuses such a name itself. `file:` has no meaning in these arguments, and in an address it is refused without a look at the file.

It writes to the name afterwards, and not to what it looked at. So a folder that becomes a link in between leads the file elsewhere: of 109 calls beside a loop that swapped the folder, three wrote outside `output`.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `FileArguments`, `FileArgumentTests`, `LinkGuard`
- **Check again:** `checkFile` and `resolveSymlinks` in the bundle. When the comparison comes first, the refusal of BrowserAI's own can go. For the write: `resolveClientOutputFile` and `_writeFile`. Swap a folder in `output` for a junction again and again while `browser_evaluate` writes the text `on` to a file in it with `format: "string"`.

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
- It opens at the last action that ended in an error, and at the last action when none did.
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

That folder is the session's `output`, where downloads arrive. Node looks for modules, `package.json` and `.env` files beside the script or on request, and the server reads no settings but the file that BrowserAI names. Its other commands do look in the working folder: `codegen` reads `playwright.env`, and the browser tool for a terminal reads `.playwright/cli.config.json`. The programs it starts, a browser and ffmpeg, get the same working folder. Windows has every library that Node and ffmpeg name in System32 and looks there first. Chromium and Firefox name libraries that Windows does not have, and take none from the working folder: Chromium first makes its own program folder the working folder, and Firefox takes the working folder out of the search, with `SetDllDirectory` and an empty name. Firefox does ask whether files with the names of its loaded libraries are there, and opens none.

A Node that crashes loads no library from there either. Windows then looks there for the symbol files of its own libraries, such as `combase.pdb`, and reads one that it finds as data.

- **Holds for:** `@playwright/mcp` 0.0.88, Node.js 26.15.1, Chromium 160.0.8195.19, Firefox 162.0
- **Relied on by:** `ChildLaunch`, which gives the server that folder
- **Check again:** `OutputFolderTests.NothingInTheOutputFolderIsRunOrLoadedByASession` plants the names that are known. For the others, record Windows' file events (`Microsoft-Windows-Kernel-File`) while a session draws a page and while Node runs `process.abort()` in a folder of its own, and look for `.dll` in the working folder. First ask for a library that is nowhere: the record has to show it. `killProcessTree` in the bundle is the one place that starts a program by its bare name.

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

`INSTALLATION_COMPLETE` in the browser's folder is written last. Every later install looks no further, also when the program beside it is damaged. A damaged `chrome.exe` fails to start with `spawn EFTYPE` or `spawn UNKNOWN`, and only deleting the folder brings a new one. That is what `browserai_reinstall_browser` does. A folder without the marker stays until the new archive is there, and is deleted just before that is unpacked, and also after each of five tries that failed. Both go through `fs.promises.rm`, and the install goes on when that fails, so `installer-guard.cjs` can keep a folder with a session in it. It does not look whether the browser runs, so whoever starts the installer does that first.

- **Holds for:** `@playwright/mcp` 0.0.88 for the marker, `playwright-core` 1.64.0-alpha-1790635538000 for the two errors
- **Relied on by:** `BrowsersManifest.InstallationCompleteMarker`, `BrowserProvisioner.EmptyAsync`, `build/payload/Build-Payload.ps1`, `ProvisioningRemediation.Replacement`, `ReinstallBrowserTests`, `InstallerGuardTests.ASessionMovedInDuringTheDownloadIsThereAfterIt`
- **Check again:** `browserDirectoryToMarkerFilePath` and `removeFolders` in the bundle. In a copy of the browsers folder, replace `chrome.exe` by an empty file, run the install and start it.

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

`PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD` stops the download that npm's own install and upstream's command-line tool would start, and not `install-browser`, so every program that BrowserAI starts from the payload gets it.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ChildEnvironment.Forced`, `build/payload/Build-Payload.ps1`
- **Check again:** search the bundle for the name.

### Chromium has one address to come from, the rest have three

An install tries five times and takes the next address each time. For Chromium there is one, `cdn.playwright.dev`; for Firefox, `ffmpeg` and `winldd` there are three, on that site and on `playwright.download.prss.microsoft.com`. `cdn.playwright.dev` sends every download of Chromium on to `https://storage.googleapis.com/chrome-for-testing-public/`, with code 307. Anybody can have a folder on that site.

`PLAYWRIGHT_DOWNLOAD_HOST` and the three variants for one browser would send the download elsewhere, and only the length of the file is checked, never a checksum. So BrowserAI refuses all four. `HTTPS_PROXY` and `NODE_EXTRA_CA_CERTS` work and are passed on.

**The download believes a proxy.** When a proxy answers `CONNECT` with anything but 200, the download takes that answer for the site's own: it follows a redirect in it, also to plain `http://`, and it takes a whole file when `100 Continue` stands before that. So `installer-guard.cjs`, which Node loads first, lets requests out to the two sites only, and to the exact address where one of them sent the installer. An answer counts only when it came through the encrypted connection that Node checked the certificate of.

The download knows no other proxy than one in the environment, `HTTPS_PROXY` and else `ALL_PROXY`, and Node trusts only its own certificates. A redirect is a new request, for which it looks at the environment again. `NO_PROXY` names the sites that it reaches without the proxy, with commas or white space between them: `*` stands for all, and a name counts for that exact site unless it begins with a full stop or a `*`. So BrowserAI asks Windows for its proxy for each of the three sites, sets `HTTPS_PROXY` to the first one named, adds each site without one to the `NO_PROXY` that is there, and sets `NODE_USE_SYSTEM_CA=1`, with which Node trusts those of Windows as well. A proxy that wants a sign-in answers 407, which `installer-guard.cjs` turns into an error that names the code. A proxy whose address Node cannot read, as with a `#` in the password, is printed whole in the installer's error, so `InstallerNetwork.Quotable` takes it out.

- **Holds for:** `@playwright/mcp` 0.0.88 for the addresses, the names and the proxy; Node 26.15.1 for the certificates and for `--require`, which a process started with `fork` gets too, and for the printed address; December 2026 for where the site sends Chromium
- **Relied on by:** `ChildEnvironment.Refused`, `ChildEnvironment.InheritedWhenSet`, `InstallerNetwork`, `InstallerGuard`, `ProvisioningTests.TheInstallerInheritsNoDownloadHostAndNoStallTimeoutOverride`, `InstallerNetworkTests.EverySiteIsReachedTheWayWindowsHasForIt`
- **Check again:** `InstallerGuardTests` compares the sites and tries the proxy. `InstallerNetworkTests` asks Playwright's own `getProxyForUrl` for the way to each site. For the rest `cftUrl`, `PLAYWRIGHT_CDN_MIRRORS`, `_downloadURLs` and `httpRequest` in the bundle, `shouldProxy` in `utilsBundle.js`, and `curl -I` on an address that the installer prints. For the certificates, count `tls.getCACertificates('default')` in the payload's Node with the variable and without it.

### A silent connection is given up after 30 seconds

`NET_DEFAULT_TIMEOUT` covers each connection of a browser download, unless `PLAYWRIGHT_DOWNLOAD_CONNECTION_TIMEOUT` is set, which BrowserAI never does. So BrowserAI's own limits are for what this one does not see: waiting for the lock and unpacking.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `BrowserProvisioner.UpstreamStallTimeout`, `BrowserProvisioner.UpstreamStallTimeoutVariable`
- **Check again:** `downloadSocketTimeout` in the bundle.

### Firefox does not start without `winldd`

Before a Firefox starts, upstream checks with `winldd` that Windows has the libraries it needs, and remembers a good result for 30 days. Without `winldd` the start fails. Chromium has no such check. `PLAYWRIGHT_SKIP_VALIDATE_HOST_REQUIREMENTS` would switch it off and write a line to standard error at every start, so BrowserAI refuses it.

`install-browser ffmpeg` downloads whichever of `ffmpeg` and `winldd` is missing, so one command repairs both. It touches no browser. `install-browser chromium` looks at Chromium too, and empties its folder when the marker is gone.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `ProvisionedBrowsers.NeededToStart`, `ProvisionedBrowsers.SharedInstallTarget`, `InstallerGuardTests.FetchingTheHelpersLeavesARunningBrowserItsFiles`, `ProvisioningTests.AFirefoxWithoutTheHelperItStartsWithIsNotCalledInstalled`, `ReinstallBrowserTests.TheSharedTargetRemovesAndRebuildsEveryComponentBothFamiliesUse`
- **Check again:** `_validateHostRequirementsForExecutableIfNeeded` in the bundle and which browsers have `_validateHostRequirements`. For the command, `resolveBrowsers`, or run it into an empty folder and expect both.

## The package

### `@playwright/mcp` names one exact `playwright-core`

The version that counts is the one `@playwright/mcp` declares, an alpha build. npm's `latest` for `playwright-core` is another, older line. The build stops when the two differ.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `build/payload/Build-Payload.ps1`, `PayloadTests.TheLockRecordsUpstreamsOwnExactPinOfPlaywrightCore`, `upstream/check.json`
- **Check again:** `npm view @playwright/mcp dependencies`.

### The package holds no Windows program

It is JavaScript and one `.wasm` file. A native file in a new version has to be looked at before it ships.

- **Holds for:** `@playwright/mcp` 0.0.88
- **Relied on by:** `PayloadTests.TheVendoredTreeCarriesNoPlatformNativeBinary`
- **Check again:** the tests read the whole tree.

### Node can call a function of Windows by itself

With `node:ffi` a script calls a function in a DLL, without a native module beside it. No switch is needed for it. Node calls it experimental, so a new version can change it, and says so on stderr at each start that uses it, unless `--disable-warning=ExperimentalWarning` is given.

- **Holds for:** Node 26.15.1
- **Relied on by:** `LinkGuard`, `link-guard.cjs`
- **Check again:** `LinkGuardTests.NoProgramOfASessionWritesThroughALinkThatAnAgentMade`.

### Node's licence is only in its ZIP file

nodejs.org also offers `node.exe` by itself, without the `LICENSE` that has to travel with it. So the build takes the ZIP file and checks it against `SHASUMS256.txt`.

- **Holds for:** Node 26.15.1
- **Relied on by:** `build/payload/Build-Payload.ps1`, `ThirdPartyNoticeTests`
- **Check again:** list `https://nodejs.org/dist/v<version>/win-x64/`: there is a `node.exe` and no licence.

## Not known

- **Whether a browser arrives through a real proxy**, with a sign-in or without one. The names of the variables and the error were read in the code.
- **Whether others may pass on Google's build of Chromium.** No public answer was found. BrowserAI does not: every PC downloads it from Playwright's address.
