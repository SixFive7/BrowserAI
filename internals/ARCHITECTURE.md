<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Architecture

How BrowserAI is put together, and which code satisfies which part of it.

[`DECISIONS.md`](DECISIONS.md) says what was decided and why. This file says where each
decision lives in the tree, so that a reader who wants to change something can
find the one place that owns it. [`internals/kb/`](kb/README.md) holds the measurements
behind the choices; [`HAZARDS.md`](HAZARDS.md) holds the failure modes each area
is defending against.

**One rule runs through all of it: BrowserAI is a proxy.** It spawns
`@playwright/mcp` over stdio and forwards JSON-RPC. Every tool schema originates
from the child's own `tools/list`, taken at build time from the same pinned
payload and checked against the live child at run time; no tool definition is
written in C#, and Playwright is never driven directly. *Corrected 2026-10-08
(previously "Every tool schema originates from the child's own `tools/list` at
runtime"), when the list was compiled into the binary:
[the tool list](#the-tool-list-compiled-into-the-binary).* Rewriting the advertised surface --
filtering it, appending to descriptions, injecting a `session` parameter -- is in
scope; renaming, or composing new tools out of several upstream calls, is not.

## The shape, in one pass

A client starts one `BrowserAI.Server.exe` and talks MCP to it over stdio. That
process serves **one** MCP server upward and holds **N** children downward, one
per open session. Each child is a `node.exe` running the vendored
`@playwright/mcp`, in its own job object, against its own session directory.

⚠️ *The name changed on 2026-09-15 (previously `BrowserAI.exe`), and it changed
because the product became two programs, not because anything about this
diagram did. `BrowserAI.exe` is [the configuration app](#the-mcp-server), which
a person launches and no client ever does.*

⚠️ **One file again since 2026-10-08 -- D7 a, the maintainer's words verbatim:
*"d7 a"*.** *Added by addition; the two paragraphs above and the diagrams below
are the record of the two programs.* There is one windowless executable,
`BrowserAI.exe`, and what a start does is its argument's: a client starts
`current\BrowserAI.exe --mcp`, the coordinator starts the session host as
`BrowserAI.exe --host <pipe>`, and a start with no argument is a person's. Read
`BrowserAI.Server.exe` in the diagrams below as `BrowserAI.exe --mcp`.
[The MCP server](#the-mcp-server) maps the modes to the code.

```
MCP client ──stdio──> BrowserAI.Server.exe ──stdio──> node.exe + @playwright/mcp ──> browser
                        (one server)                   (one child per session,
                                                        one job object each)
```

The session directory is the identity, the handle and the lock. Everything else --
the index, the mutex names, the guard file, the store, the sweep -- is derived
from it. *(Corrected 2026-08-26, previously "the index, the mutex names, the
artifact routing, the sweep": artifact routing is deleted, and the two files the
directory carries are what the identity now derives.)*

⚠️ **An installed server is a front since 2026-10-03 -- Q366 b, the maintainer's
words verbatim: *"Q366 b - lets go with a fully build option c."*** The process a
client starts relays its stdio, byte for byte, to a **session host** that the
coordinator started outside every client's tree and job, and the host is what the
diagram above describes. A build that is not installed, or a front that finds no
host within its bound, still serves exactly as drawn.
[The session host](#the-session-host-q366-b) maps it to the code.

```
MCP client ──stdio──> BrowserAI.Server.exe ──pipe──> BrowserAI.Server.exe --host ──stdio──> node.exe ──> browser
                        (the front: relays)          (the session host, in the
                                                      coordinator's own job)
```

⚠️ **One resident background since 2026-10-08 -- S a, the maintainer's words
verbatim: *"s a"*.** *Added by addition; the two diagrams above are the record of the
server and the front.* A client starts a relay, `current\BrowserAI.exe --mcp`, which
answers the handshake and the tool list from the binary and passes every call to the
one background of its user, install root and data root; the background holds every
session, the tab and the update, from sign-in to sign-out, and only the Task
Scheduler starts it. [The background and its relays](#the-background-and-its-relays-s-a)
maps it to the code.

```
MCP client ──stdio──> BrowserAI.exe --mcp ──pipe──> BrowserAI.exe --background ──stdio──> node.exe ──> browser
                        (a relay per client)          (one resident background)
```

**What BrowserAI is, in one sentence:** a session-lifecycle manager and reason
logger wrapped around a verbatim Playwright pipe. Nothing sits between the two
servers except the session system and the reason system, and
[the one exception](#byte-identical-and-the-one-exception) is named, not
implied.

## The runtime it ships

**BrowserAI owns its Node and its Playwright tree.** Nothing on the machine is
assumed and nothing on `PATH` is used.

| Concern | Implemented by |
|---|---|
| Building the payload: Node, the vendored `node_modules`, the provenance stamp | `build/Build-Payload.ps1`, `build/payload/{package.json, package-lock.json}`, the publish-only payload copy in `src/BrowserAI/BrowserAI.csproj` |
| Finding the payload at run time | `src/BrowserAI/Runtime/PayloadLayout.cs` |
| Composing the child's configuration and command line | `src/BrowserAI/Runtime/{BrowserConfiguration, ChildLaunch, HostRegion}.cs` |
| The user agent a hidden Chromium sends, read off the browser, *added 2026-10-04, 6 b*, and off Playwright's device list where the browser cannot be asked, *added 2026-12-28* | `src/BrowserAI/Runtime/HeadedUserAgent.cs`, asked by `SessionManager.HiddenUserAgentAsync` |
| Whether a browser can be started on a session's profile folder, asked before each browser server, and whether a Chromium that runs is on it, asked after its first call, *added 2026-12-28* | `src/BrowserAI/Runtime/ProfileFolder.cs`, asked by `ChildLaunch.CreateAsync` and `LiveSession.ProfileElsewhere` |
| The person's main monitor and the theme of their apps, read for each launch, *added 2026-12-28, 253 a* | `src/BrowserAI/Runtime/WindowsLook.cs`, `src/BrowserAI/Interop/MainMonitor.cs` |
| The devices a session can act as, out of the snapshot of the tool list, *added 2026-12-28, 241 a* | `src/BrowserAI/Runtime/DeviceCatalogue.cs` |
| First-run browser provisioning, and the tool that repairs it | `src/BrowserAI/Runtime/{BrowserProvisioner, BrowsersManifest, InstalledRevisions, MaintenanceLock, ProvisioningRemediation, RevisionPrune}.cs`, `src/BrowserAI.Core/Runtime/TreeDelete.cs`, `src/BrowserAI.Core/Interop/BrowserProcesses.cs` |

**The configuration is generated, never hand-held.** `BrowserConfiguration` writes
`browserName`, an explicit `chrome-for-testing` channel, `headless` from the
call's own `headed` argument, `userDataDir`, `downloadsPath`, `outputDir`,
`capabilities`, `saveSession`, `console.level`, `codegen`, `snapshot.boxes` and a
`contextOptions` block -- `viewport`, `locale`, `timezoneId`,
`ignoreHTTPSErrors`, `permissions`, and `recordHar` with `serviceWorkers` when a
run asked for network capture; and since 2026-12-28 `screen` and `colorScheme`, which are
the person's Windows and no argument. A run that names a `device` has it on the child's
command line, `--device`, and neither a `viewport` nor a `screen` in the file.

**Everything in that block is per-run and none of it is recorded.** `RunOptions`
is what a caller gave one launch; `browserai_init` and `browserai_resume` read it
the same way, so a session created at one viewport is resumed at another without
being destroyed first. **Four opinions are hard-coded and are deliberately not
arguments**: `console.level` is `debug` always -- `error`→`debug` costs **+1
character** on a navigation response, because the events line is a *pointer*
and not the text, and `browser_console_messages` already takes a read level
that can be lowered at the moment of asking; `codegen` is `none`, which strips a
`### Ran Playwright code` block from every response for a feature this product
does not have; `snapshot.boxes` is `false`, upstream's own default, and a model
that needs coordinates passes `boxes: true` to `browser_snapshot` on that call,
as the server instructions tell it to (*since 2026-10-04 a BrowserAI note on each
coordinate tool tells it, with the instructions rewritten down to the rules that
span tools*) -- *corrected 2026-10-03, Q322 a (previously
"`snapshot.boxes` is `true`, whose cost is deferred behind a link and which the
`vision` capability's six coordinate tools are unusable without"): the cost was
paid inline on every `browser_snapshot`, measured in the README's paragraph on
the hard-coded opinions, and three of the six `vision` tools take coordinates*;
and `permissions` is `clipboard-read` with the seven a plain Chromium grants without
asking, `clipboard-write`, `screen-wake-lock`, `accelerometer`, `gyroscope`,
`magnetometer`, `background-sync` and `payment-handler`, because the grant
[refuses whatever it does not name](kb/chromium/fingerprinting.md#what-a-page-of-a-session-may-do-without-being-asked----measured-2026-12-28)
-- *corrected 2026-12-28, 247 a (previously "`permissions` is `["clipboard-read"]`")* --
⚠️ **for Chromium only**, because
Firefox fails at `initializeServer` with `Unknown permission: clipboard-read` and
the browser exits, [measured
2026-08-20](kb/playwright/configuration.md#silent-config-failures). That is the
second key after `channel` whose correct value is *absent for one family*, and
the first whose wrong value is fatal, not an opinion that never arrives.

**`serviceWorkers: "block"` ships with `recordHar` or not at all.** A request
served out of a worker's cache never reaches the network layer the archive is
written from, so without it the capture is silently incomplete -- in the direction
that matters, because a worker serves the repeat requests. **Each launch gets its
own timestamped archive name** under `output\network\`: `recordHar` truncates
whatever path it is given at every context creation, and the config is
regenerated per launch, so the overwrite-on-resume is avoidable, not
documentable. `--sandbox` goes on the **command line** and never in the config
file, because only the command line reaches the browser.
`ConfigRoundTripTests` reads every one of those leaves back out of the running
child, with a named list of required keys, so deleting one from the generator
turns the suite red.

**Provisioning happens on first use and returns immediately.** `init` starts the
download and answers `browserProvisioning: provisioning`; a call of any upstream
tool waits until the marker lands, and the *same* child then runs it with no
restart. *Corrected 2026-12-28 (previously "every upstream tool is refused until the
marker lands"), the maintainer's 260.15 and 260.16:* `SessionManager.WaitForTheBrowserAsync`
holds the call inside everything a slow call has, its open row in the record, the countdown
and the `still_running` answer, and `BrowserProvisioner.WaitUntilUsableAsync` is the wait. It
ends with the browser, the download's failure, the session's close or destroy, or the
client's end, none of which ends the download. A resume as a phone or a tablet whose tabs
the browser has to prepare waits the same way. `DownloadWaitTests` drives each. The installer is upstream's own, out of the payload, inside a job,
watched against **two** caps -- ten minutes with **no progress at all**, and ten
minutes from the moment the browser's directory appears -- with upstream's own
30-second socket stall left alone. *Corrected 2026-08-19 (previously "three caps
-- 45 minutes absolute, 10 minutes from the moment the browser's directory
appears, 60 minutes as a crash tripwire").* **A total-time ceiling can only fire
on a link that is working**: 203,824,344 B in 2,700 s is 0.60 Mbps, so the old
cap stopped a slow-but-moving download and never a dead one, which upstream's own
socket timeout catches twenty times sooner. Progress is now **bytes on disk under
the browsers root**, and it is one number only because BrowserAI points the
installer's `TEMP` at `<browsers root>\.downloads` -- upstream downloads into
`os.tmpdir()`, so without that the root does not grow at all until the unzip
starts ([kb](kb/playwright/provisioning-and-timings.md#what-grows-on-disk-while-an-install-runs-and-when----2026-08-19)).
**Ten minutes is set by upstream's own `__dirlock`**, which legitimately writes
nothing for up to 470 s before giving up by itself. The crash tripwire went with
the absolute cap and its job is now done by the same stall detector, which the
*waiting* process runs against the same bytes. One install per machine, not
per process, through a `Global\` mutex keyed on the browsers root **and**
the family.

**The refusal a browser call meets while that runs is a progress report.** Bytes
written by this attempt against the measured download total, elapsed, the rate
those two give, and the remaining time that is arithmetic on them -- because
`@playwright/mcp` emits no progress notifications at all
([kb](kb/mcp/sdk.md#lossless-passthrough-cancellation-notifications-and-error-frames)),
so the refusal is the whole mechanism. *Changed 2026-08-19 (previously the size,
the destination and "wait about ten seconds", which said the same thing at 8 s in
and at 25 minutes in).*
`INSTALLATION_COMPLETE` is the completeness check upstream never makes at launch;
a run that exits 0 without it is a failure whose partial tree is removed.

⚠️ **A failed install's record and answer quote the installer's error line whole**
-- *added 2026-10-10 by addition, 5 a*. `BrowserProvisioner.Said` gives the last
800 characters of what the installer wrote, and the last line that reads as Node's
or commander's error line in full beside them when the tail does not already hold
it. On 2026-10-08 the tail began inside the stack's first frame, and the line that
named the error, *ENOENT* on the install's own `__dirlock`, was cut from
`BrowserProvisioner[64]`.

## The MCP server

⚠️ **ONE EXECUTABLE AGAIN SINCE 2026-10-08, AND TWO LIBRARIES -- D7 a, the
maintainer's words verbatim: *"d7 a"*.** *Added by addition; the section below is
the record of the two executables of 2026-09-15 and is left as written.*
`src/BrowserAI` builds the one windowless `BrowserAI.exe`; `src/BrowserAI.App` is a
library since that day (the person's start, the coordinator, the tab and the
report), linked into it beside `BrowserAI.Core`. One `Main`, in
`src/BrowserAI/Program.cs`, serves Velopack's four hooks first and then lets the
argument decide:

| Start | Mode | Code |
|---|---|---|
| `--veloapp-install`, `--veloapp-updated`, `--veloapp-obsolete`, `--veloapp-uninstall` | the installer's hooks, served by Velopack's own `Run()`, which exits | `VelopackStartup.RunAndServeLifecycleHooksAsync`; ⚠️ *added 2026-10-10 by addition:* the lines for the installer's log through `VelopackStartup.ThroughVelopacksLog`, Velopack's own logger |
| `--mcp` | a client's server, over stdio; a pipe on standard input is required, and without one it writes `Startup[14]` and exits | `Program.ServeAsync`, `StandardInput.IsAPipe` |
| `--host <pipe>` | the session host the coordinator starts | `Program.RunTheSessionHostAsync` |
| `--sweep` | one stray sweep, for a kb re-verification row | `Program.SweepOnceAsync` |
| anything else, no argument included | the configuration app's: a person's start, `--sessions`, `--report`, the logon task's `--sign-in` | `App.Program.Run` |

⚠️ *Corrected 2026-10-10 by addition: the table above is the build between D7 a and
the steps of the same day that built S a.* Since then `--mcp` starts a client's relay,
`Program.RunTheRelayAsync` in `src/BrowserAI/Program.Relay.cs`; `--background` starts
the one background, `Program.RunTheBackgroundAsync` in `Program.Background.cs`, and so do
`--sign-in`, `--coordinate` and `--start-host`, which a task registered before
2026-10-08 passes until the update hook registers it again (`Program.IsTheTasksStart`);
`--host <pipe>` went with the session host; and everything else, no argument
included, is a person's start, a toast's click, `--after-update` or `--report`
(`App.Program.Run`). The whole table is in [the background and its relays](#the-background-and-its-relays-s-a).
`src/BrowserAI.App` holds the person's start, the tab and the report since then, and the
coordinator it held went to the background.

`Program.ServesStdio` is the decision, and
`AppBinaryTests.TheArgumentChoosesTheModeAndNoArgumentIsAPersonsStart` holds it.
**Why the argument and a pipe, and never the pipe alone:** a windowless start with
no standard handles reads end of input at once, measured 6 of 6 on 2026-10-04, and
a hook whose standard input Velopack pipes would otherwise become a server
([the plan](design/one-binary/README.md#the-modes-and-how-each-is-chosen)).

⚠️ **TWO EXECUTABLES SINCE 2026-09-15, AND ONE LIBRARY.** *(Previously one, and
every path in this document that reads `src/BrowserAI/...` for a moved file has
been re-pointed and not left dangling.)*

| Binary | What it is | Who starts it |
|---|---|---|
| `BrowserAI.Server.exe` | The MCP server this whole document is about: console subsystem, stdio, no window on any path | A **client**, by the absolute path in its own configuration. No installer ever launches it |
| `BrowserAI.exe` | The **configuration app**: Windows subsystem, the coordinator, and the listener behind [the browser tab](#the-browser-tab); `--report` for a headless status file. *Corrected 2026-10-03 (previously "one task dialog"): a person's start opens a tab in the default browser, and the task dialog is deleted with the configuration window* | `Setup.exe` after a non-silent install, the root stub, `Update.exe start`, the Start Menu -- and all four Velopack hooks run on it |
| `BrowserAI.Core.dll` | Neither, and linked into both: the data root, the registration, the update feed, the live census, the log | - |

**The cut is where it is for a measured reason.** Velopack starts `--mainExe`
after a non-silent install with `CREATE_UNICODE_ENVIRONMENT` and nothing else,
and nothing suppresses that start; a console-subsystem binary started that way
from a windowless parent is given a console, which on this machine is a Windows
Terminal window over the user's work. A Windows-subsystem binary is never
allocated one, so the main exe is the app. **One name decides five things** --
the post-install start, the root stub's name, what `Update.exe start` launches,
what every hook runs on, and what the shortcut points at -- which is why the
familiar name went to the binary a person launches.

**What the library does NOT hold is the point of the cut**: no proxy, no
sessions, no browsers, no storage. None of it is reachable from a configuration
dialog, and linking it into a second AOT binary would pay for the SQLite static
library, the MCP SDK and the whole session machinery to compile a window that
shows a version number. Measured after the split: the server is **19,180,032
bytes** and the app **10,382,848**.

**The configuration app is a member of the [live-instance census](#updates) for
as long as its window is open**, and that is not bookkeeping: Velopack's
`run_hook` ends in `force_stop_package`, which kills every process whose **image
path** is under the install root -- the name is never consulted -- so an update
applied by a *server* while the window is open would take the window with it,
mid-click. *Corrected 2026-10-03 (previously as written, of the window): the window is
deleted, and the coordinator is a member for as long as its page serves a tab, so an
update a server applies does not take a tab's process with it.* The server's update lane defers while the census is non-empty; the app's own
apply is `restart: true`, which is the opposite, and the button says what that
costs. *Added 2026-09-25:* the coordinator's apply loop is a member too, from the
first pass that finds a package staged until it stops, so a server finishing its
own update pass counts it and wakes it instead of applying. *Added 2026-10-03:* and so is a coordinator
whose page is serving a tab, for the same reason and for as long as the page serves.
*Corrected 2026-10-10 by addition:* since 2026-10-08 no process joins the census.
`LiveInstances.Join` and `LiveInstances.Census` have no caller in the product, the
background's update core decides when an update installs, and the stray sweep only
reclaims the markers a crash left behind (`LiveInstances.ReclaimStaleMarkersAsync`).
*Corrected later the same day by addition (previously "`LiveInstances.Join` and
`LiveInstances.Census` have no caller in the product"):* the join and the census were
deleted, by the maintainer's decision *"9 a"*, and
[the background's section](#the-background-and-its-relays-s-a) lists what went with them.

| Concern | Implemented by |
|---|---|
| The proxy itself: filters, forwarding, the two methods it serves | `src/BrowserAI/Proxy/{BrowserProxy, ChildConnection, ServerInstructions}.cs` |
| The one successful answer BrowserAI reads: a Chromium screenshot's size, *added 2026-10-04, 9 d* | `src/BrowserAI/Proxy/ScreenshotLimit.cs`, called from `BrowserProxy.AnswerToolsCallAsync` |
| A call that is not done after 45 s, and the result it leaves for later, *added 2026-12-28, 250* | `src/BrowserAI/Proxy/SlowCalls.cs`; see [the section on it](#a-call-that-takes-longer-than-45-seconds) |
| Entry point, wiring, `--sweep` | `src/BrowserAI/Program.cs` |
| The configuration app: modes, state and status report | `src/BrowserAI.App/{Program, AppState, ClientState, StatusReport}.cs` -- *`ClientState` added 2026-09-24: one client's state and every predicate the page asks of it, one per client, so no button acts on both; `ConfigurationDialog` deleted 2026-10-03 with the window* -- *and `Coordinator.cs` added 2026-09-25: the three start modes, the sign-in step and the apply loop, under [Updates](#updates)* -- *corrected 2026-10-10 by addition: since 2026-10-08 `Coordinator.cs` holds `StartModes.ArgumentsFor` alone, the arguments a toast's click opens a page with; its start modes, sign-in step and apply loop went to [the background and its relays](#the-background-and-its-relays-s-a), and a person's start is `PersonStart.cs`* |
| Explorer, opened at a folder | `src/BrowserAI.App/Interop/ShellInterop.cs`, called from `src/BrowserAI.App/Page/DesktopPageHost.cs` and `src/BrowserAI.App/LinkStart.cs` -- *corrected 2026-12-25 (previously "The folder picker and Explorer"), when the picker went, [235](DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25)* -- *the task dialog, `TaskDialogInterop` and `Ui/TaskDialogPage.cs` deleted 2026-10-03 with the window* |
| The browser tab: its listener and the one gate before any route -- **added 2026-10-03, Q315 a, Q340 b, Q334 a and Q335 a** | `src/BrowserAI.App/Page/{PageListener, PageGate}.cs` |
| The tabs: which is newest, which are connected, and the coordinator's minute -- **added 2026-10-03, Q336 a and Q337 a** | `src/BrowserAI.App/Page/PageTabs.cs`, asked by `CoordinatorLoop` through `ICoordinatorPage` in `src/BrowserAI.App/Coordinator.cs` -- *corrected 2026-10-10 by addition (previously asked by `CoordinatorLoop` through `ICoordinatorPage`, both deleted 2026-10-08): the background's loop asks `PageService.TryStopAsync` on every wake, and the minute ends the tab's listener and not the process* |
| What the page says and what its buttons do -- **added 2026-10-03, Q308 a, Q309 b, Q310 a and Q317 c** | `src/BrowserAI.App/Page/{PageService, PageContent, PageAssets, PageModel}.cs` -- *corrected 2026-10-10 by addition: the page's own update check (Q308 a), the package a server had staged with its install button (Q310 a) and the install itself are deleted under the maintainer's "9 a", relayed 2026-10-10 (remove code nothing uses before the build is installed); the status page says what the background holds, and the update page's Install now installs through the update core* |
| The home a Start Menu start opens, and a page behind each of its cards with a way back -- **added 2026-10-11, 40 a** | `src/BrowserAI.App/Page/OverviewContent.cs` for the home; `SetupContent.cs`, `StorageContent.cs` and `InstallContent.cs` for the pages behind its cards, beside `UpdatePageContent.cs` and `ChangelogPageContent.cs`; the frame every page shares, its way back and the parts drawn alike in `PageContent.cs` and `PageParts.cs`, the line icons in `PageIcons.cs`; routed by `PageService.ServeAsync` through `PageNames.OfRoute`, the conversations page with a session chosen by the session's opaque name in `?id=` and the changelog page's release in `?version=` (`PageService.SubjectOf`, `TabStream.Subject`). ⚠️ *Corrected 2026-10-12 by addition (previously "and `SessionPageContent.cs` for the pages behind its cards" and "a session's page by its opaque name in `?id=`"): one session's page is deleted, and its address and every link to a session open the conversations page with that session chosen; the session's lines are in the map's inspector and a folder not open now says what it is on its storage row* |
| The conversations page as a live map, and as a list in a narrow window or on a crowded day -- **added 2026-10-11, 40 a**; *in a narrow window only since 2026-10-13* | `src/BrowserAI.App/Page/ConversationsContent.cs` over `PageBoard.cs`, which joins each session to the conversation that uses it; the lines drawn by the page's script from where the cards are (`PageAssets.Script`); the limits `ConversationsContent.MostMapRows`, `MostMapSessions` and `PageAssets.MapMinimumWidth`. ⚠️ *Added 2026-10-12 by addition, the maintainer's 60:* variant C's named lines, each line's word and glyph and each state's pen drawn by the script, the glyphs from `PageIcons.Inside`; a conversation's strands, one per state its sessions have, from `ConversationsContent.StrandsOf`; and in the inspector a session's CPU and own memory from `UsageContent.SessionLines`. ⚠️ *Changed 2026-10-13 by addition, at the maintainer's request of that day:* the map at every count, its rows a grid of their own that shares its columns (`.map-rows` in `PageAssets.Css`) and BrowserAI's column one card down every row, which the script marks `tall` when it is taller than the window so that BrowserAI's own card stays in view; `ConversationsContent.MostMapRows` and `MostMapSessions` are deleted, and `PageAssets.MapMinimumWidth` is the one limit left |
| A trace opened from the conversations page in Playwright's own trace viewer -- **added 2026-12-25, Q317 c** | `src/BrowserAI.App/Page/TraceViewers.cs`: one `PageListener` for each trace folder, on a port and a token of its own, over the payload's `lib\vite\traceViewer` (`PayloadLayout.TraceViewer`) and the folder's listed files; the `trace` route of `PageService` redirects to it, and `PageGate.OpensFromAnotherPort` is what lets a link on the page's port open a tab there |
| The page's words: a conversation, an app, a session, a browser, set up -- **added 2026-10-11, 42 a** | `src/BrowserAI.App/Page/PageWords.cs`; the sentences after a setup action in `RegistrationNotes`; the sentence said of every app after a change, `RegistrationNotes.ConversationHint`, which only the page says -- *corrected 2026-12-26 (previously the sentence each app says, `RegistrationClient.RestartHint`)* -- *corrected 2026-12-25 (previously "the two sentences each app says after a change, `RegistrationClient.RestartHint` and `ProjectHint`"), [235](DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25)* |
| The three facts the background passes to the page -- **added 2026-10-11, 43 b** | each session folder's size and the folders not open now: `src/BrowserAI/Background/BackgroundPageFolders.cs` over `SessionIndex.PresentAsync` at `SessionIndexDepth.Presence`, behind `IPageFolders`; where updates come from and when BrowserAI last checked: `BackgroundUpdates.Watch`, the record `UpdateWatch` in `src/BrowserAI.Core/Updates/UpdateWatch.cs`, behind `IUpdateHolds.Watch`; when the background started and how: `PageFacts.StartedAt` and `StartedHow`, from `Program.BackgroundStartOf` in `src/BrowserAI/Program.Background.cs` ⚠️ *Corrected 2026-10-12, the maintainer's 80 c*: the session manager makes the one measurement, `SessionManager.Folders`, the page is handed it and `browserai_list` answers from it; a measurement asked for while one runs joins it |
| The conversations and sessions views kept live, and the keyboard focus kept where it was -- **added 2026-10-11, 46 a** | `PageService.Watch`, once a second while a tab is connected over `IPageSessions.Peek` and `ConversationsContent.Signature`, with a measurement when `ConversationsContent.HeldFolders` changes; the focus, the open folds and the card chosen on the map given back by the script's state handler in `PageAssets.Script`, by the ids every control carries; *added 2026-12-28 by addition:* the same handler holds a state back while something is pressed, and puts the inspector back where it was scrolled to |
| The page's seams onto Velopack, the running servers and the desktop | `src/BrowserAI.App/Page/{VelopackPageUpdates, CensusPageSessions, DesktopPageHost}.cs`; the suite's stand-ins are `tests/BrowserAI.Tests/Harness/PageRig.cs` -- *corrected 2026-10-10 by addition: since 2026-10-08 the running servers are the one background, whose `BackgroundPageSessions` answers the page from memory through `CensusPageSessions.Compose`; and corrected 2026-10-10 by addition: `VelopackPageUpdates` and `IPageUpdates` are deleted under the maintainer's "9 a", relayed 2026-10-10 (remove code nothing uses before the build is installed), so the page has no seam onto Velopack of its own* |
| Handing out a tab's address, and a person's start opening it -- **added 2026-10-03, Q334 a** | `CoordinatorPipe` and `CoordinatorProtocol.AddressField` in `src/BrowserAI.Core/Coordination/`, through `CoordinatorStart.Settle`'s `addressFor`; `src/BrowserAI.App/Page/PageOpener.cs`, with `--write-address` for a start that must open nothing -- *corrected 2026-10-10 by addition (previously through `CoordinatorPipe` and `CoordinatorStart.Settle`, deleted 2026-10-08): the background answers a person's `browserai/show` with the address, `BackgroundServer.AnswerShowAsync` over `BackgroundVerbs`, asked by `PersonStart.ShowAsync` through `BackgroundClient`, and `PageOpener.DeliverAsync` opens it; `CoordinatorProtocol.AddressField` was deleted later the same day, by the maintainer's decision "9 a"* |
| Registration in the tab: each client's state, its switch and its set-up -- **added 2026-10-03, Q315 a, Q309 b, Q311 and Q314 b** | `src/BrowserAI.App/Page/PageRegistration.cs` (`IPageRegistration`, `RegisterAiPageRegistration`, `RegistrationNotes`), driven by `PageService` and written by `PageContent`. *Corrected 2026-12-25 (previously "its five actions", with the folder picker of `IPageHost` and what a project's file was told when its registration was not done), when the setup in one project went, [235](DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25)* |
| Removing BrowserAI from a project you pick -- **added 2026-09-24, Q289 b** | The tab's *Remove from a project* button for each client, offered when `ClientState.MayUnregisterFromAProject`, asking `IPageHost.PickFolderAsync` for the folder -- *the window's `ConfigurationSession.UnregisterFromAProject` until 2026-10-03* ⚠️ *Added 2026-12-25 by addition:* **removed that day** with the setup in one project, [235](DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25) |
| Reading what a client has been told, and whose it is | `src/BrowserAI.Core/Registration/{RegistrationReading, RegistrationView}.cs`, through RegisterAI's `status` -- *corrected 2026-10-03 (previously `src/BrowserAI.Core/Registration/McpRegistryView.cs`), when RegisterAI took the reading over: one `status` run for every client's user scope and one per project, read by `RegistrationReader`* |
| Telling a console binary from a window one | `src/BrowserAI.Core/Runtime/PeSubsystem.cs` |
| Registering BrowserAI with the client | `src/BrowserAI.Core/Registration/{RegistrationTarget, RegisterAi, McpRegistrar, RegistrationRecord, HookRegistration}.cs` -- *corrected 2026-10-03 (previously `{McpClientRegistration, RegistrationTarget, IRegistrationCommand, ClientCommandLine, McpRegistrar, RegistrationRecord, HookRegistration}.cs`)*: `RegisterAiTool` runs the RegisterAI the payload carries and `ToolDocuments` reads its schema-1 document; `McpRegistrar` builds the command line and turns each answer into BrowserAI's status and sentence. The program itself is `build/Get-RegisterAi.ps1`'s, checked against its release's `SHA256SUMS` (Q349 a) ⚠️ *Added 2026-10-10 by addition, the texts review's #138 and #139:* the line a person runs by hand, from the arguments the registration was given, `RegistrationClient.ManualCommandFor` and `RegistrationClient.Typed` ⚠️ *Added 2026-10-10 by addition, round 2 of the texts review:* and for a user-scope removal that failed, the line that removes the entry, `RegistrationClient.ManualRemoveCommand`, which `McpRegistrar` reports in place of the add line ⚠️ *Added 2026-10-10 by addition, the maintainer's 30:* a project entry names the bare `BrowserAI.exe` for both clients (`RegistrationClient.ProjectCommandFor`), and the sentence after one says what the name finds (`RegistrationClient.ClaudeProjectNote`, `.CodexProjectNote`); and `RegisterAiTool` reads each pipe on a thread of its own and keeps what it read when the drain bound runs out ⚠️ *Added 2026-11-18 by addition, the maintainer's 174:* the budget of a run is the caller's, `RegistrationBudget` in `McpRegistrar.cs`, the drain is capped by what is left of it (`RegisterAiTool.DrainFor`), and the update's pass is `src/BrowserAI.Core/Registration/AfterUpdateRegistration.cs`, started by `Program.ServeTheBackgroundAsync` when the task started the background after an update ⚠️ *Added 2026-12-21 by addition, the maintainer's 229:* every start of the background follows BrowserAI's settings, `src/BrowserAI.Core/Registration/{RegistrationSettings, SettingsRegistration, SettingsFollower}.cs`, started by `Program.ServeTheBackgroundAsync` once it serves and shared with the page's switches, and `HarnessHomes.cs` decides which settings folders a run of RegisterAI is handed (*`ClientHomes.cs` until 2026-12-26*); `AfterUpdateRegistration.cs` was deleted that day ⚠️ *Added 2026-12-25 by addition:* every run is at user scope since that day (`McpRegistrar.Arguments`), and the project command and its two notes went with the setup in one project, [235](DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25) |
| Registering with every app RegisterAI knows, and the one place that names an app -- **added 2026-12-26** | `src/BrowserAI.Core/Registration/RegistrationRuns.cs`: one `register` without a name, and where a person switched an app off the same one with RegisterAI's `--except-harness` for it, a `describe` before it for the ids RegisterAI knows and an `unregister` after it for an entry of ours that is still there (*corrected 2026-12-27, previously a `status` and the ids of its answer*), and since later that day once for each switch that goes off, whatever is read there, made again until RegisterAI has answered that it is done (`RegistrationSettings.ToTakeOut`, in `settings.json`, settled by `SettingsRegistration.SettleAsync`); an app is `AiApp`, the id and the name of RegisterAI's result (`ToolDocuments`), and `HarnessHomes.cs` holds the settings folders of a test install, which `InstallerSettings` reads once. `NoAppIsNamedTests` refuses an app's name in this path, [the decision](DECISIONS.md#every-ai-app-registerai-knows-and-none-named-decided-2026-12-26) |
| Registering with Codex, and everything that differs between the two clients -- **until 2026-12-26**, when nothing differed any more and the file was deleted | `src/BrowserAI.Core/Registration/RegistrationClient.cs` -- *added 2026-09-24 (Q258), and narrowed 2026-10-03 (previously `{RegistrationClient, CodexRegistration, CodexRegistryView}.cs`)*: how each client is found, asked and written is RegisterAI's; what stays per client is the name, RegisterAI's id, the line to run by hand and the sentences *(until 2026-12-25 also the command a project file was given, [235](DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25))*. The ownership rule is RegisterAI's, once, given this install's root |

**The protocol version is pinned in both directions, for two different reasons.**
`McpServerOptions.ProtocolVersion` is `BrowserProxy.CallerProtocolVersion`,
`2025-11-25`, upward: the newest revision whose answers BrowserAI writes
correctly, so a caller that opens with a later one is refused with `-32022` naming
that revision alone, and Claude Code then falls back to `initialize`
([kb](kb/mcp/protocol.md#the-new-opening-request-and-the-one-revision-browserai-offers----measured-2026-10-08)).
⚠️ *Corrected 2026-10-08 (previously "`McpServerOptions.ProtocolVersion` is `null`
upward -- whatever the caller asks for -- while")*: `null` offered `2026-07-28`
too, which the SDK implements and BrowserAI's own `tools/list` answer does not
satisfy, and 145 of 153 Claude Code connections to the installed 1.1.0 listed no
tool once the client opened with it. ⚠️ *Corrected 2026-12-25 (previously "the newest
revision whose answers BrowserAI writes correctly, so a caller that opens with a later one
is refused")*: BrowserAI serves `2026-07-28` as well since that day
([kb](kb/mcp/protocol.md#both-revisions-served----measured-2026-12-25)). The SDK offers one
revision or all of its own, so the relay runs an SDK server for each,
`BrowserProxy.CallerProtocolVersion` for a caller that opens with `initialize` and
`BrowserProxy.ModernCallerProtocolVersion` for one whose requests name their revision, and
`RelayEngine.AnswerClientAsync` is the one place an answer gets what the later revision asks
for. A request at a revision BrowserAI does not have is refused with both named. The background
and the child stay at `2025-11-25`. `McpClientOptions.ProtocolVersion` is pinned to
the child's ceiling downward. The pair is logged as
`requested=... negotiated=...` and **throws** when they differ, because the child caps
or echoes silently and never rejects, so that assertion is the only place a
mis-negotiation is visible.

**`tools/list` and `tools/call` are answered from the child's own bytes.** The
server carries no typed tool handlers at all: an incoming **message filter**
short-circuits both methods, and the answer is the child's `result` sliced by
`Utf8JsonReader` token offset and written with `WriteRawValue`. That is what makes
passthrough lossless -- an unknown content type, an unmodelled tool member and a
non-ASCII character all survive, none of which a typed round trip preserves.
⚠️ *Corrected 2026-10-08 by addition:* for `tools/list` the child's own bytes are
the ones the payload's child gave the build, compiled into the binary, and no child
is asked at run time; a `tools/call` answer is still the session's child's.

**A call is refused, not forwarded, when the session's child has gone.**
⚠️ *Added 2026-09-17.* `BrowserProxy` asks `ChildConnection.ChildHasGone`
at the door, after the verdict and provisioning and **before** the `why` check,
for the reason provisioning is there: a caller whose session has no browser
server behind it has a more useful thing to be told than that it omitted an
argument. The refusal is `SessionErrors.BrowserServerHasGone`, it names
`browserai_resume`, and the call is recorded as a refused row like every other.
⚠️ *Added 2026-10-10 by addition, round 2 of the texts review:* a call already
forwarded when the child goes is answered with
`SessionErrors.BrowserServerEndedDuringTheCall`, a JSON-RPC error as before, whose words
say part of the call may have happened and name `browserai_resume`; the session's row
records the same words, and the exception goes to the log alone
(`BrowserProxy.AnswerTransportFailureAsync`).
**What it replaces is silence.** Forwarded, such a call is registered in the
SDK's pending-request table and never completed -- that table is faulted once,
as the transport's channel completes, and a request registered afterwards is
faulted by nothing
([kb](kb/mcp/sdk.md#a-pending-request-is-faulted-once-at-the-close-and-never-again----measured-2026-09-17)).
**A call already in flight when the child dies is a different path** and has
always been answered: the SDK faults it as `IOException: The server shut down
unexpectedly`. **No timeout was added**, here or anywhere on the forward path;
the wait was not slow, it was endless.

### The tool list, compiled into the binary

**Step 1 of the [one-binary plan](design/one-binary/README.md), built
2026-10-08.** The maintainer's words of 2026-10-04, verbatim: *"I'd argue that the
relay always answers the tool list from the binary. I see no reason why it would
ever defer to Playwright, as the Playwright version is bound to that binary version
is it not?"* Until then every server, and the session host, started a Playwright
child of its own before it answered its handshake, for one purpose: to be asked
`tools/list`. That child, its configuration (`BrowserConfiguration.ForSurface`)
and its place in the run's directory are deleted, so a server answers its
handshake and its tool list at once and starts a child only for a session.

| Concern | Implemented by |
|---|---|
| The list, compiled in from `upstream-snapshots/tools-list.json`, and the bytes a correctly installed child writes | `src/BrowserAI/Sessions/UpstreamToolList.cs`, embedded by `src/BrowserAI/BrowserAI.csproj` |
| Answering `tools/list` from it, through the rewrite | `BrowserProxy.AnswerToolsListAsync`, `SessionToolSurface.Rewrite` |
| Holding each session's child to it byte for byte, right after its handshake | `UpstreamToolList.CheckSessionChildAsync`, called from `SessionManager.OpenAsync` |
| What a difference answers: a broken install, naming the first tool that differs. ⚠️ *Added 2026-10-10 by addition, 10 b:* and what the person is told, through `IInstallHealth.Broken`; a child that matches again calls `IInstallHealth.IntactAsync` | `SessionErrors.InstallIsBroken`, `InstallIsBrokenException.Difference` |
| The verdicts beside it | `ToolVerdicts.Compiled`, embedded the same way |

**Byte for byte, and measured to hold**: the child writes its list with
`JSON.stringify`, the snapshot generator writes the same value indented, and with
the indentation taken out the two are the same 45,612 bytes under every session
configuration tried, Chromium and Firefox, hidden and headed
([kb](kb/playwright/tools-and-artifacts.md#the-list-compiled-into-the-binary-is-the-childs-own-bytes----measured-2026-10-08)).
The question is asked before any page exists, so a page's own tools never take
part. Q261 b's refusal of a tool list that predates the server is unchanged: it
reads the same compiled list.

### Byte-identical, and the one exception

**A forwarded call goes out byte-identical and its answer comes back
byte-identical.** BrowserAI kind-checks `name`, `session` and `why` at the door --
a wrong JSON type is a named refusal and never a bare `-32603` -- looks the tool up
in [the verdicts file](#the-verdicts-file-and-why-a-tool-nobody-judged-is-refused),
writes the log row `in-flight`, **strips `session` and `why` from a clone of the
request**, and forwards what is left unchanged. Nothing is added to the answer:
no note, no scan of the text for filenames, no path handling, no filename
rewrite. `LosslessPassthroughTests` asserts the property as *byte-identical*,
not as *byte-identical plus exactly one appended block*, which is what it
asserted while artifact routing existed. ⚠️ *Added 2026-10-04 by addition:*
**the door also reads the argument names**, against the tool's schema as this
server's own `tools/list` serves it. A call carrying one the schema does not have
is refused there and never forwarded, by the maintainer's rule of 2026-10-03, so
what is forwarded unchanged is a call whose every name the schema lists
(`ToolSignatures`, `UnrecognisedArgumentTests`). ⚠️ *Corrected 2026-12-28 by
addition, the maintainer's 255:* **while the session's window is on the person's
screen, one text block of BrowserAI's stands behind the browser's own**: *"Window
visible. Resume with headed: false unless the user must act in it or asked to keep it."*
`VisibleWindowReminder` writes it into the child's captured bytes, before the bracket
that closes `content`, so what the child wrote is still byte-identical, and an answer
of a session with no window up is untouched. BrowserAI's own answers and refusals
about such a session end with it as well; the answer that opens the window, a JSON-RPC
error and the session's record do not carry it. ⚠️ *Added 2026-12-28 by addition, 250:*
**a result fetched later is the same bytes as well.** [A call that took longer than 45 s](#a-call-that-takes-longer-than-45-seconds)
keeps the child's answer as it came, and the window's line is added when it is handed over,
if the window is up at that moment. `still_running` itself carries no such line.

⚠️ **THE ONE EXCEPTION, and it is named here so that it stays one: the
provisioning remediation rewrite.** When a child answers a call by telling the
caller to run `npx @playwright/mcp install-browser`, that advice is wrong for a
BrowserAI install -- browsers are ours to provision -- and following it puts a
second browser tree on the machine that nothing here manages.
`ProvisioningRemediation.Rewrite` replaces the advice with
`browserai_reinstall_browser`, keeping upstream's own diagnosis intact, and
`BrowserProxy` logs that the answer was **not** byte-identical when it fires.

**Three things keep the exception from spreading.** It is **anchored on an
identifier**, upstream's `install-browser` CLI subcommand, never on prose. It is
**`isError`-gated**, so a page that merely quotes upstream's advice inside a
successful answer is forwarded untouched --
`ProvisioningRemediationTests.APageQuotingUpstreamsAdviceInASuccessfulAnswerIsForwardedUntouched`.
And it has a **real-child canary**: an empty browsers root, the genuine error
provoked against a real child, and both halves asserted --
`ProvisioningRemediationTests.ARealChildWithNoBrowsersStillSaysTheSentenceTheRewriteIsAnchoredOn`.
If upstream rewords its advice, that is a red build at the next upstream review,
not a rewrite that quietly stopped firing.

**The model is told, on a surface the client does not truncate.** The server
`instructions` carry it: *"BrowserAI manages its own browsers. If a browser is
missing or broken, call browserai_reinstall_browser."* *Corrected 2026-10-04 with
the maintainer's instructions rewrite b (previously "Browsers are managed by
BrowserAI -- never install any yourself (no `npx playwright install`). If the
browser installation is broken, `browserai_reinstall_browser` is the repair.").*
The rewrite above is what keeps upstream's `npx` advice from reaching a model, so
the instructions no longer name the command at all.

**There is one outgoing filter, and it removes a capability the SDK adds behind
our back.** `McpServerImpl` builds its own `ServerCapabilities` and gates
`Tools`, `Prompts`, `Resources` and `Completion` on configuration --
`ConfigureLogging` has no such guard and sets `Logging = new()` unconditionally, so
`initialize` advertised MCP logging that this server has never implemented and
never declared. `BrowserProxy.UnadvertiseLogging` takes it back out of the
`initialize` result on the way to the caller; the property cannot be un-set from
the options object, because the constructor overwrites it and it is
`[Obsolete("MCP9005")]`. What BrowserAI advertises is now byte-identical to what
the child advertises -- `{"tools":{}}` -- and `VerticalSliceTests` asserts the whole
object off the wire against the child's own snapshot. *Added 2026-08-18.*

⚠️ **Registration is RegisterAI's since 2026-10-03, and BrowserAI decides when and
what to say.** The maintainer's decision Q332, verbatim *"Go for only the small
command line program."*: RegisterAI is a program of its own repository, shipped in the
payload at `payload\registerai\RegisterAI.exe`, and BrowserAI runs it once per hook
for both clients, once to read the state the page and `--report` show, and once per
click. It runs the clients' own commands, reads every entry back, and refuses an entry
this install did not write, with this install's root as `--owned-root`. What stays in
BrowserAI is what makes the registration BrowserAI's: `RegistrationTarget`, the hooks,
the record, the PATH writer (Q348) and the sentences. One behaviour changed with it
(Q347 a): an install over an entry of ours that already names this server leaves it as
it is. The paragraphs below describe the code before the switch and are kept as they
were written.

**Registration is one file's decision.** `McpClientRegistration` is the only place
that decides *how* BrowserAI registers, and it carries the three rejected
alternatives and what a replacement must keep. The mechanism is the client's own
`claude mcp add --scope user`; the scope is user, which is the charter's promise
of one registration available in every repository with no per-repo files. Four
properties hold it together: it never registers the execution stub (only
`current\`), it is idempotent because the client is not, it writes a log record
**and** a `mcp-registration.json` into the **data** root on every failure path
(*corrected 2026-09-15, previously "beside the install root"* -- that directory is
emptied by the repair install and the uninstall somebody reads the record after)
and can never throw into the installer, and it survives an update.

**Since 2026-09-24 it is one decision per client, and the ownership rule is still
one.** Codex is registered through its own `codex mcp add`, which has no scope flag:
user scope is the default home and project scope is the same command with
`CODEX_HOME` moved. *Since 2026-12-25 every pass is at user scope and the project verbs below are
gone, [235](DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25).* `RegistrationClient` carries every difference between the two
clients, `HookRegistration` runs one pass per client with one record entry each, and
the window's per-client links go through the same `McpRegistrar` the installer uses
-- including the project verbs, which until that day were a sequence of their own in
the window with no ownership check at all. *The page's per-client buttons since
2026-10-03, through the same registrar.* ⚠️ *Since 2026-11-18, the maintainer's 174*, the
update hook runs no pass: the background's first start after an update ran it, and each
caller hands the registrar a budget sized against what bounds it (`RegistrationBudget`).
*Corrected 2026-12-21 (previously "the background's first start after an update runs it
(`AfterUpdateRegistration`)"), when that class was deleted.*
⚠️ *Since 2026-12-21, the maintainer's 229*, every start of the background runs it,
through `SettingsFollower`: one `status` run, and a `register` or `unregister` run only for
an entry that differs from the settings in the data root, with the approval those settings
ask for ([the decision](DECISIONS.md#the-registration-follows-browserais-settings-decided-2026-12-15-and-2026-12-21)).
⚠️ *Since 2026-12-26 by addition* that pass is one `register` for every app RegisterAI knows, with
nothing read before it, unless a person switched an app off: `RegistrationRuns`, which the install
hook, every start and the page's switches call, and which alone names an app, by an id RegisterAI has just
answered with. *Since 2026-12-27* it names only the app that is off: left out of that one `register`, and
in an `unregister` after it where an entry of ours still stands. `RegistrationClient` is deleted, and what differs between apps is RegisterAI's to know
([the decision](DECISIONS.md#every-ai-app-registerai-knows-and-none-named-decided-2026-12-26)).
⚠️ *Since 2026-12-25* a pass that changes the entries holds
`src/BrowserAI.Core/Registration/RegistrationPassLock.cs`, one per install root and data
root and across processes: `HookRegistration` takes it once the background was asked to
stop, the update hook's steps included, `SettingsFollower` behind its own gate, and each
says what it does when the other pass does not end in time. Whoever takes it waits for a
RegisterAI of the install that a pass before it left running. Installing and updating leave
`hook-ended` in the install root as they end (`Registration/HookEnd.cs`), and no pass of the
background begins within 10 s of it, in which Velopack ends every process of the install. A
`status` read for the page or for `--report` takes no lock.

## Sessions

The largest area, and the one everything else keys on.

| Concern | Implemented by |
|---|---|
| The directory, the guard and the record | `src/BrowserAI/Sessions/{CanonicalPath, SessionLock, SessionRecord}.cs`, `src/BrowserAI.Core/Sessions/{SessionPath, SessionLayout}.cs` over `src/BrowserAI/Storage/{LockFile, SessionStore}.cs` *(`LockRecord.cs` and the whole `browserai.json` serialisation were deleted 2026-08-26; `SessionDirectoryGuard.cs` the same day, into `CanonicalPath`)* |
| The two files themselves, and the SQLite they rest on | `src/BrowserAI/Storage/` -- [its own rules](../src/BrowserAI/Storage/AGENTS.md) |
| The authored tools, and routing a call to a session's child | `src/BrowserAI/Sessions/{SessionToolSurface, ToolVerdicts, SessionManager, SessionEnvironment, LiveSession}.cs` *(`SessionMode.cs` was deleted 2026-08-20; `SessionToolPolicy.cs` 2026-08-26, into `ToolVerdicts` and the file it reads)* |
| The machine-wide inventory | `src/BrowserAI/Sessions/SessionIndex.cs` |
| Lifetime | `src/BrowserAI/Sessions/BrowserIdleTimer.cs`, `src/BrowserAI/Interop/ClientLiveness.cs`; since 2026-10-08 the idle setting in `src/BrowserAI/Sessions/IdleSetting.cs` and the countdowns the update reads in `src/BrowserAI/Sessions/SessionCountdown.cs` |
| A browser that ends with nobody asking, and why every close happened, *added 2026-10-04, 8 b* | `src/BrowserAI/Sessions/BrowserExitWatch.cs` over `BrowserProcesses.HoldTheEarliest` in `src/BrowserAI.Core/Interop/BrowserProcesses.cs`; `LiveSession.TheBrowserEnded` and the `closed` and `opened` statements `SessionLock.AppendLifecycle` writes; `src/BrowserAI/Sessions/CloseReasons.cs` for the sentence every answer gives; `SessionRecord.LastClose` for the reading back. ⚠️ *Added 2026-10-10 by addition, the texts review's #24:* why the background's own end closed each session, said through `SessionManager.ShuttingDownBecause` by `Program.WhySessionsClose` and `BackgroundSessions.CloseAllAsync`, and by `CallerConnection.EndedFor` for a relay the update ended |
| Reclaiming what a crash left behind | `src/BrowserAI/Sessions/StraySweep.cs`, `src/BrowserAI/Interop/MessageWindows.cs`, `src/BrowserAI.Core/Interop/BrowserProcesses.cs` *(corrected 2026-10-10, previously `src/BrowserAI/Interop/{MessageWindows, BrowserProcesses}.cs`)*, `src/BrowserAI/Runtime/ProvisionedBrowsers.cs`, and -- since 2026-08-20 -- `src/BrowserAI.Core/Updates/LiveInstances.cs`'s `ReclaimStaleMarkers`, which the sweep runs at the end of its own pass |
| The model-facing error text | `src/BrowserAI/Sessions/SessionErrors.cs` |

⚠️ **DELETED 2026-08-26, and the paragraph it replaces is summarised, not
kept.** Two paragraphs here described `ArtifactRouter.NoteWhatTheAnswerPublished`
-- the rule that a file the child had named in its own answer was recorded where
it lay instead of being swept into a typed folder, the set being monotone across
calls, the delimited match that replaced an undelimited `Contains`, the eviction
that stopped it being monotone across files, and the provisioning-rewrite path
that used to bypass the whole thing. **All of it is gone with artifact routing.**
Nothing reads the child's answer and nothing moves a file, so a pointer upstream
publishes resolves because the file is still where upstream put it --
*narrowed 2026-10-04 by addition, the maintainer's 9 d: one answer is read, a
Chromium screenshot's size from its image header, and an image past 16,384 px
is refused; the file stays where upstream put it* --
`FileAccessRootTests.EveryPointerARealChildPublishesResolvesBecauseNothingMovesIt`
keeps that measured against a real browser, not assumed. See
[the output directory](#the-sessions-output-directory).

**The session directory is the identity.** One directory holds `browserai.lock`
and `browserai.data` at its root and `profile/`, `output/` and `downloads/`
beneath it. ⚠️ *Added 2026-10-10 by addition, 4.1 a:* and `temp/`, the session
child's `TEMP` and `TMP`, which `ChildLaunch.CreateAsync` makes when the child starts and
where the browser and Playwright keep their temporary files. It is a visible folder
of the session, the maintainer's words verbatim: *"4.1 a - but why hidden? Keep it
visible. It is a legitimate parts of the session."* Until that day it was the run's
own folder in the instance directory, outside every session. There is no central registry, no bearer token, no label and no expiry
timer; all four were designed and then dropped, because the directory already is
all of those things.

⚠️ ***Corrected 2026-08-26 (previously "One directory holds `browserai.json` at
its root ... `browserai.json` is both the lock and the record -- held
`FileAccess.ReadWrite, FileShare.Read`, carrying the schema version and then
browser, purpose, the resolved path, the BrowserAI build and a
`(pid, creationFileTime, clientProcessName)` holder that deliberately outlives its
holder").*** **They are two files, and neither answers the other's question.**
`browserai.lock` says *who owns this directory*: it carries the holder alone --
pid, process-creation FILETIME, and a display-only client name -- it is written
**once**, at acquisition, and its open handle is the whole of ownership.
`browserai.data` says *what happened here*: a SQLite store in WAL mode,
`PRAGMA user_version` 1, with a `statements` table for the browser / directory /
purpose / build histories and a `log` table for every call. The split is not
tidiness -- a transaction cannot be both the lock and the write path, because a
reader only sees committed work and committing ends the transaction, so a store
that tried to be the guard would either hide the log from every reader or lock
them out of it.

**Every field of the record is an ordered list of timestamped statements**, and
that survived the move intact: the record is append-only, not a snapshot,
so it says how a session got here and not only where it is. `created` and
`lastUsed` are not stored because they are exactly the earliest and latest
statement, and a stored copy could only disagree with what it summarises. **A
statement is appended only when the value changes** -- except `holder`, which
dedup cannot bound because `(pid, creationFileTime)` never repeats. ⚠️ *Corrected
2026-08-26 (previously "schema 3, since 2026-08-20", and "each field is capped at
32 statements -- trimmed out of the middle, because `created` is read from the
first one and a trim at the front would move a session's creation date").*
**There is no cap and there is no trim**, anywhere: `created` is the oldest
statement because it is still there, not because a policy protected it.
**There is no converter**, and a directory holding the old `browserai.json` is
refused with the format as the reason and the recovery in the message --
`browserai_destroy` says *"I cannot clean this up -- remove the entire directory
yourself"*, because a converter for a population of zero is a migration path
nobody tests.

**`browserai_resume` no longer refuses a copied directory, and BrowserAI has zero
confirmation flags.** `acknowledgeCopy` existed because the record was a snapshot
-- taking a copy over overwrote the only evidence that it *was* a copy -- and it
went the day the record stopped being one. A resumed copy appends its path to a
`directory` history that still carries the original, and the answer hands the model
that history: where the directory has been, when, and that the recorded purpose
describes the original. A confirmation whose whole content can be returned as fact
is a question that did not need asking.
[`ModelSurfaceTests.NoAuthoredToolAsksTheCallerToConfirmAnything`](../tests/BrowserAI.Tests/ModelSurfaceTests.cs)
keeps the count at zero.

**`browserai_resume` repairs a session whose child has died, and that is the one
way it is not a no-op.** ⚠️ *Added 2026-09-17.* Meeting a directory this process
already owns, it asks `ChildConnection.ChildHasGone` -- the transport's own closed
state, plus the child's process handle where there is one, and never a pid
lookup by name -- and, when the child has gone, starts a replacement through the
same `SessionEnvironment.ConnectChild` seam with the options the session was
opened with (`LiveSession.Launch`), swaps it in under
`LiveSession.ReplaceChildAsync` and disposes the dead one, which is what closes
its job handle and ends anything still alive inside it. **Nothing about the
session's identity moves**: the directory lock is still held, the record is
untouched and the index entry stays, because this replaces the process behind a
session and not the session. The answer carries
`SessionManager.ChildWasRelaunched`, which names what did not survive -- no page,
no tabs -- and a replacement that will not start is
`SessionErrors.BrowserServerCouldNotBeRelaunched`, which says the session is
still open. `DeadChildTests` drives both directions.

⚠️ **Corrected 2026-10-03, by addition: the swap above is gone, and a resume that
needs a new child opens the session again.** The paragraph above is the design of
2026-09-17 and is left as written. Since 2026-10-03 a resume that meets a session
this process holds asks three things -- has it been closed (`LiveSession.Closed`),
has its child gone, and is a browser up (`LiveSession.BrowserIsOpen`). With a
browser up it applies nothing, and refuses by name a per-run argument it was
passed that differs (Q324 a, `SessionErrors.ResumeCannotApplyWhileTheBrowserIsUp`).
Otherwise -- closed, dead, or a child with no browser asked for settings it does
not have -- it tears the whole `LiveSession` down with `LiveSession.TearDownAsync`
and goes on through the ordinary open path, which takes the directory again at
this call's settings, log level and config (Q324 c). That is what replaced
`LiveSession.Launch` and `ReplaceChildAsync`, and it is also why
`BrowserServerCouldNotBeRelaunched` is deleted: a new child that will not start
leaves the directory released, and `SessionErrors.BrowserRuntimeDidNotStart` is
the true sentence. **The one cost** is an instant between the teardown and the
acquisition in which the directory is unheld; a peer that takes it then is
answered by the acquisition's own refusal, and the session is that peer's.
`SessionCloseTests` drives every branch.

⚠️ **Added 2026-10-08, F1 a and F2 d: a resume is compared with the session's last
run, and a difference is held back once.** `init` and `resume` take `headed`,
`transcript`, `captureNetwork` and `idleMinutes` on every call
(`RunSettingNames.Stated`), and a call missing any is refused with
`SessionErrors.SettingsNotStated` before anything is read or created. Every opening
writes the run's settings into the record as a `settings` statement
(`RecordFields.Settings`, through `SessionLock.AppendSettingsAsync`, which adds a row only
when they change), and a resume compares the call with the last run through
`SettingsHoldBack.Differences`: the live session's own `LiveSession.Settings` when
this process holds it, `SessionRecord.LastRunSettings` when it does not, an optional
setting the call left out at its default. A difference is held back once with
`SessionErrors.SettingsHeldBack`, and the call held back just before on the same
connection for the same session goes through (`CallerConnection.HeldBack`, a
`HeldBackCalls`). On a live session whose browser is up that call is the switch:
`LiveSession.CloseForTheAgentAsync`, with `SessionCloseCause.SettingsChanged`, closes
the browser cleanly under the one close cap, and the reopen path above opens the
session at the new settings. The paragraph above's refusal by name is gone with
`ResumeCannotApplyWhileTheBrowserIsUp`. At `init`, and for a record written before
settings were kept, the one thing held back is an idle time longer than the mode's
default, with `SessionErrors.LongerIdleHeldBack`. An answer that opens a visible
window ends with `SettingsHoldBack.HeadedHint`, F5 a. `SettingsHoldBackTests` drives
each branch. ⚠️ *Added 2026-12-28 by addition, 255:* a resume that only takes the
window away, the idle time beside it at most the usual one, goes through at once
(`SettingsHoldBack.OnlyHidesTheWindow`). ⚠️ *Added 2026-12-28 by addition, the maintainer's 258 a:*
an `init` in a folder that already holds files is held back once too, with
`SessionErrors.FolderWithFilesHeldBack`, before anything is made in it: `FolderContents`
counts what is there, up to 1,000, and leaves out the empty folders and the lock an earlier
`init` left when it ended before its record. A longer idle time is said in the same
answer. `FolderHoldBackTests` drives each branch. A folder whose contents cannot be listed is
refused every time, with `SessionErrors.FolderCannotBeRead`, 260.13. ⚠️ *Corrected 2026-12-28
by addition, his 267 (previously the call held back just before went through, and the
connection remembered one call per session and one folder):* `HeldBackCalls` keeps a
`HeldBackCall` for each, which is the tool, the session and what the caller was told, so it
knows the same call by what it does and not by its words. It counts as told once the answer
is on its way out (`CallAnswer.GoesOut`), a repeat that came in before that is held back too,
and it is forgotten when its call has gone through. ⚠️ *Added 2026-10-10 by addition, the maintainer's 23.2 c:* a resume held
back on a session this process holds writes its row and settles it
`SessionStore.HeldBack`, and `browserai_catch_up` lists that row as *HELD BACK* with
what the client was told, where it was settled `failed` until then; the client is told
it did not go through, as before.

**Our own files reject what they do not recognise.** ⚠️ *Corrected 2026-08-26
(previously "`LockRecord.Read` is a hand-written `Utf8JsonReader` parse that
refuses an unknown key at any of the three levels, a missing key, an **empty
statement list**, a schema version it does not know, and a timestamp that is not
round-trippable ISO 8601 ... **The version is checked in a pass of its own, before
anything else is parsed**").* The rule is unchanged and it is enforced in two
places now. `LockFile.Parse` refuses a lock file carrying a property BrowserAI
does not write, one missing the process-creation FILETIME -- **a pid alone is not
an identity, because Windows reuses pids within seconds** -- and one missing the
client name; a lock file that is not ours has to stay a different answer from
*this directory is free*. `SessionStore` refuses a `user_version` it does not
know, **with the version as the reason**, and there is no converter. Each refusal
names a recovery and says that repeating the call will fail identically.

**Eight authored tools, and `session` and `why` are both mandatory.**
⚠️ *Nine since 2026-10-08 (previously eight): `browserai_close`, F1 a, ends a
session's browser and keeps the session.*
⚠️ *Ten since 2026-12-28 (previously nine): `browserai_wait_for_result`, 250, gets the result of
[a call that took longer than 45 s](#a-call-that-takes-longer-than-45-seconds). It takes `call` alone, neither `session`
nor `why`.*
`browserai_init`, `browserai_resume`, `browserai_catch_up`, `browserai_list`,
`browserai_destroy`, `browserai_change_purpose` (*`browserai_set_purpose` until
2026-10-04, renamed with no alias*), `browserai_reinstall_browser` and
[`browserai_page_tool`](#browserai_page_tool-and-how-a-page-tools-name-is-resolved)
*(the eighth, 2026-09-21)*. **Two** parameters are
injected into every upstream tool's raw `inputSchema`, appended in that order so
upstream's own properties keep their positions; a call naming no session is
refused and does not reach the run's own child, and a call naming a session
with no `why` is refused before anything is forwarded. Both are stripped from a
**clone** of the request before it goes to the child, which has never heard of
either -- from a clone because the request object is the SDK's and may still be
read afterwards. *(`why` added 2026-08-20.)*

**`why` is on calls that NAME a session and nowhere else.** Every upstream
browser tool, plus `browserai_resume`, `browserai_destroy`,
`browserai_change_purpose` and, since 2026-10-04 by the maintainer's decision,
`browserai_catch_up`. Not `browserai_list`, which is directory-scoped, nor
`browserai_reinstall_browser`, which is machine-scoped: neither has a session
record to write into. Not `browserai_init`, which asks for `purpose` instead --
two mandatory free-text fields on one call gets one thoughtful answer and one
restatement. *Added 2026-12-28:* nor `browserai_wait_for_result`, which asks after a call that has said
why already and is no row in any record. ⚠️ *The rest of this paragraph is history: since 2026-10-04
`browserai_catch_up` takes a `why`, and since 2026-12-28 every look is a row in the
session's own record, below.* **And not `browserai_catch_up`, which names a session and is the one
exception**: a tool whose whole purpose is to tell you what happened must not
itself become the most recent thing that happened, and writing an entry means
writing to `browserai.data` -- which only the directory's holder may do, and the
reader this tool exists for is by definition not the holder
(⚠️ ***corrected 2026-08-26, previously "writing an entry would mean replacing
`browserai.json` -- which a session another live BrowserAI is driving refuses"***,
itself a correction of 2026-08-24's "taking the per-directory gate -- which a
session another live BrowserAI is driving would refuse". Nothing is replaced now:
an entry is an `INSERT` on a connection the holder already has open, so the second
reason moved from *the write would be refused* to *the write is not this caller's
to make*). `ModelSurfaceTests` carries a row for it, so adding a `why` later is a
red build, not a silent widening.

**`browserai_catch_up` reads the log back against the directory, and the two
routinely disagree.** `SessionInventory` walks the tree -- total size, a breakdown
by folder, the last file written, any `.har`, and whether the profile holds a
cookie store -- and the answer prints it beside the log under two headings so a
reader knows which source each fact came from. **The disagreement that matters is
credentials**: cookies arrive from *navigation*, not from tools, so a
log-only answer would report *"no credential tools were used"* about a directory
holding a live signed-in profile. It is **read-only and takes no lock it can be
refused by**: the store is opened read-only, and the walk opens no file inside the
directory but a `.json` under `output\`, whose contents alone tell a saved login, and shares
that file's deletion, so a session another BrowserAI is driving answers normally.
⚠️ *Corrected 2026-12-28 (previously "the walk opens no file inside the directory", untrue
since the saved logins of 2026-10-04, and that read refused a destroy the file).*
Nothing here reads a cookie database -- the answer a caller acts on is *this may
hold credentials*, which the file's existence settles. ⚠️ *Added 2026-10-10 by
addition, 4.1 a:* the browser's temporary folder is one of the kinds the answer
names, whole and with its size, the way a trace is named as its folder, because a
picture a page served was found in it (`SessionInventory`, `SensitiveKind.Temporary`).
⚠️ *Corrected 2026-12-28 (previously "each of them named by path, ten of a kind and then a
count"), the maintainer's 239.3:* a kind is one line with its folder, how many files and
what can be in them, and a saved login alone is named (`SessionManager.Sensitive`).
*Corrected the same day (previously a line for every folder)*: the breakdown by folder is
BrowserAI's own six, the ten largest of the folders a call or a page named
(`SessionManager.FoldersInTheBreakdown`), and one line for all the others, so that a session
with hundreds of folders stays under what Codex hands its model of one answer.

**Every look leaves one row in the record of the session it read**, the maintainer's
239.2 of 2026-12-28. `SessionManager.CatchUpAsync` asks who has the session open before it
reads, and writes the row after the answer was read, through `SessionStore.RecordLookAsync`:
an open of the store that never makes one, one `INSERT`, and the close, without the
session's lock and whoever holds it. SQLite takes that writer and the holder in turn. Who
looked, who had it open and which entries were read are the JSON of `SessionLook` in the
`look` column, which a record made by 2.0.0 gets with the first look at it; `user_version`
stays 1, because 2.0.0 names every column it uses and refuses any other version.
`SessionStoreConnection.NewestUseAt` passes the rows of looks over, so none of them moves
when the session was last used. A row that cannot be written costs the caller nothing:
`SessionToolLog.LookNotRecorded` puts who, why and the reason in the process log.
`SessionLookTests` drives each case.

**A destroy waits for whoever has the record open**, since 2026-12-28 (*previously it made one
pass and took a refusal for the end of it, so a look at that moment left the folder with the
record in it, under an answer that said the record was gone*). A look and a listing take no
lock, and SQLite opens the record without sharing its deletion, so Windows refuses the delete
for as long as they read ([kb](kb/windows/processes.md)). `SessionManager.RemoveWithItsRecordAsync`
makes the last pass again until none of BrowserAI's own files is left, for up to
`SessionEnvironment.HeldRecordPatience`, inside the directory's gate, so nobody can take the
directory in between. A look that had the record open can still write its row there, and SQLite
makes its two files again for it; they go with the record. No look can make a record or a
folder again. A record that outlasts the wait leaves a session: the index keeps it, and the
answer says that it is not destroyed yet and to ask again. The look reads what is true as well:
a record or a folder that goes while it reads is told as a session that was removed, and an
open that a deletion refuses for its own instant is asked for again (`SessionLock.ReadStoreAsync`).
`DestroyBesideALookTests` makes the two meet.

⚠️ ***Corrected 2026-08-26 (previously "the record is read the way
`browserai_list` reads one -- which since 2026-08-24 means under that directory's
own gate at a zero timeout").*** There is no gate on this path: the listing's
liveness question is one `CreateFile` on `browserai.lock` and never a database
open at all. **And read-only is not the same as side-effect-free, which was
measured, not assumed**: a read-only open against a crashed holder's
uncheckpointed write-ahead log *recovers* the log and answers with the newest
rows, because `SQLITE_OPEN_READONLY` constrains the database file and not the
directory -- and building the wal-index leaves a `-shm` beside the store. It is
refused only where the caller may not create that file. **`browserai_catch_up`'s
own description says so**, because that tool is the reader a caller reaches for.

⚠️ **And the reader was not always a caller: starting the server opened the store
of every session on the machine -- closed 2026-08-26.** *The three places this side
effect was recorded all described a caller-initiated read of the directory the
caller named, and none of them said this.* `Program.Main` starts the stray sweep
in the background; one pass calls `SessionIndex.Sweep`, which followed **every**
entry in the machine-wide index through `SessionLock.ReadRecordAsync`, which is a
`SessionStore.OpenForReadingAsync` (then `OpenForReading`). **One process start was one store open per
registered session on the host**, each leaving a `browserai.data-shm` and a
`browserai.data-wal` in a directory nobody named. Measured through the published
binary: a cleanly-closed session held `[browserai.data, browserai.lock]`; a
second BrowserAI was started and sent nothing but `initialize`, and both files
were back.

**The sweep goes probe-first now, and nothing was given up for it.** The record
was never part of its decision: it read one only to fill an inventory a sweep does
not print, and every removable state it acts on -- `DirectoryMissing`,
`VolumeMissing`, `NotASession` -- is settled by the directory and the guard.
`SessionIndex` walks at a stated **depth**: `Record` for the reporting callers
(`browserai_list`, the sibling-sessions read, the live-set read), `Guard` for the sweep, where
liveness is one `CreateFile` on `browserai.lock` and the fallback is two file
checks. **A server start on a machine of live sessions opens no store at all**,
and the only entry whose record is read in full is the one a pass is about to
act on -- where there is nothing to open, because a removable entry is one whose
`browserai.data` is absent. `SessionIndexTests.ASweepOpensNoSessionsStoreAndLeavesACleanlyClosedOneAtTwoFiles`
asserts the untouched directory, with `Follow` still carrying a record as its
positive control.

**Both answers report the session's output size, and nothing is ever
auto-deleted.** `browserai_list` and `browserai_catch_up` state what the
directory weighs; deletion is `browserai_destroy` and nothing else. *(Q100=e,
2026-08-25.)* **`catch_up` is paged**: an optional `page`, about a hundred
entries a page, numbered **oldest-first** so a page number keeps meaning the same
entries as the log grows, each page stating its number, the total and the call
that fetches the next. The volatile material -- the inventory, the in-use line,
the ages -- appears on page 1 only. ⚠️ *Added 2026-12-28 by addition*: page 1 is
bounded as a whole, `SessionManager.PageOneLength`, because Codex cuts the middle
out of an answer of 12,000 characters. It holds the first entries that fit in
`SessionManager.LogOnPageOne`, counted from the entries alone, so where page 2
starts does not move with what is in the directory, and the pages after it hold a
hundred. The parts beside the log shorten long names and texts only when the page
has no room for them, and say so.

**`purpose` is durable and `why` is disposable, and the schemas have to make that
unmistakable.** A `purpose` is the session's standing description -- what
`browserai_list` shows six weeks later, and what whoever resumes the directory
reads first. A `why` is why you are doing this *right now*, it is one entry in
the log, and nothing shows it in a listing. `browserai_change_purpose` takes both,
which is where they collide, so its two descriptions carry the same example on
both sides of the line: *"the original login bug turned out to be a redirect
loop"* is a `why`; *"tracking the checkout redirect loop on staging"* is a
`purpose`. **If what you are writing would still be true next week it belongs in
`purpose`** -- that sentence is in the schema, not only here.

**One time-ordered log, inside the record.** `browserai_init`'s purpose, every
purpose change, and every browser call the session forwarded **and every call it
refused** are rows in one ordered table in `browserai.data`, written by the
directory's holder, but for the row of a look, which whoever answered it writes
(239.2, 2026-12-28) -- so a reader sees *the human changed the purpose here*
between the calls it explains, instead of merging two streams by timestamp. **A
call whose row cannot be written is refused, not forwarded**, and
`SessionLock.AppendAsync` throws instead of swallowing.

⚠️ ***Corrected 2026-08-26, in four places (previously "entries in one ordered
list in `browserai.json`, under the same session-long lock"; "a call BrowserAI
**refused** never reaches the list at all: this records what the session *did*,
and the refusals are in `browserai.log` beside it"; "the cost is a whole-record
durable write per call"; and "What is stored for an argument -- every name always,
`value` and `text` never, an object or array as a shape, everything else cut at
200 characters -- is `LoggedArgument`'s to say").*** **`browserai.log` is gone**,
so the record is the only place *the agent reached for a tool this build will not
forward* survives at all -- which makes the log replay and not diagnostics, and
is why the refusal is a row. **No argument is recorded**, and `LoggedArgument` is
deleted: the caller's `why` is what the row says the call was for, which is a
better answer to the same question and needs no list of upstream parameter names
to stay honest. **The cost is an `INSERT`**, not a whole-record rewrite.
[QUESTIONS.md §14](QUESTIONS.md#14-the-one-time-ordered-log-lives-inside-browseraijson----decided-by-the-maintainer-over-my-recommendation)
carries the reversal and what survived of the reasoning.

**A row's outcome has three values and a settle time.** It is written `in-flight`
**before** the call is forwarded -- the property the write-before ordering always
existed for, so a call that never returns still leaves a record -- and updated to
`successful` or `failed` with `settled_at`, from which the duration is derivable.
`browserai_catch_up` renders a stale `in-flight` as *"no answer was recorded"*.
**Failure payloads only:** the child's error bytes, its JSON-RPC error or the
transport exception with its stack go into `failure`; a successful call stores no
payload. ⚠️ **The settle happens in a `finally`, after the answer has gone out**,
which is deliberate and has a visible transient -- see
[the hazard index](HAZARDS.md#hazard-index).

`init` takes a required directory and purpose with
no default and no fallback, an optional `browser` defaulting to `chromium`, and
the three per-run booleans `headed`, `transcript` and `debug`; `resume` takes the
same three and reads `browser` from `browserai.data`, **refusing it as an
argument**, because a profile is browser-specific. *Corrected 2026-10-04 by
addition: `transcript` was `tracing` until Q371 c, and `browser` on `resume` is
refused since that day as an argument resume's schema does not have, by the
syntax error every such argument gets, where it had a sentence of its own.* *(Corrected 2026-08-20,
previously "a required directory, purpose and mode ... `resume` reads mode and
browser ... and **refuses them as arguments**": session modes were deleted, and
`browser` is now the only thing `resume` refuses.)*
`browserai_reinstall_browser` takes a **required** `browser` and nothing else --
*changed 2026-08-19 (previously no arguments, "because there is nothing to
name")*, which stopped being true the day a second family could be on disk. Its
accepted values are `ProvisionedBrowsers.ReinstallTargets`, a **superset** of the
families `init` offers: it also takes `shared`, which is `ffmpeg` and `winldd` --
downloaded by both families into one root, each with its own marker, and touched
by neither family's reinstall, so a corrupted `ffmpeg` had no route to repair
through this server. *Added 2026-08-19.* The two lists are deliberately separate
and `FirefoxSessionTests.TheAdvertisedSurfaceOffersBothFamiliesAndMakesReinstallNameOne`
asserts they differ, because a session's browser is a thing that renders web
pages. All three are refused while a session of either family has a browser that is
not closed. *Corrected 2026-12-28 (previously "`shared`'s refusal is wider than a
family's: it refuses while any session is open, of either family, where a family
reinstall counts only sessions of the family it is replacing")*, which stopped being
true on 2026-08-20 with the claim below.

**The browsers root carries a machine-wide READER/WRITER claim: every session
holds it shared until its browser is closed, and a reinstall holds it exclusively
for the whole call.** *Corrected 2026-12-28 (previously "shared for its whole
life"): `LiveSession.EndTheChildAndLetTheBrowsersGoAsync` gives it up once the
child has ended, for every close, and the resume that opens the session again
takes a new one.* *Added 2026-08-19; became reader/writer 2026-08-20, at the
maintainer's decision -- "any init or resume should take a system level lock. No
matter the browser type. These locks are cumulative. And reinstalling the browser
should be an exclusive lock."* The running-process census could never close this:
a reinstall establishes that nothing is running out of the tree and then deletes
it, and a peer's `init` in that window launches a browser into a directory that is
disappearing -- the census was right when it was asked. The claim is
`<browsers root>\reinstall.lock`; `Runtime/MaintenanceLock.cs` opens it
`FileAccess.Read`/`FileShare.Read` for a session and
`FileAccess.ReadWrite`/`FileShare.Read` for a reinstall, and **Windows' sharing
rules give the reader/writer semantics directly** -- an open is refused when its
access is outside an existing handle's share mode *or* when its share mode is
narrower than an existing handle's granted access, which is the check running in
both directions. **A file, not a named mutex** because the
claim spans a 203.8 MB download inside an `async` method and a named mutex is
owned by the thread that waited on it, and **not a named semaphore** because a
semaphore's count is not restored when its holder dies, so one crashed reinstall
would refuse every `init` on the machine until a reboot. Windows closes a file
handle however the process ends.

**It is mutual against itself, it knows nothing about browser families, and it
does not drain.** A second reinstall waits for the first as a session does (*corrected
2026-12-28, previously "is refused for the same reason a session is"*), and a live Firefox session refuses a Chromium reinstall -- the claim is one file at
the root of the browsers directory, so *nothing runs during a reinstall, whatever
family it belongs to*. **The family filter that used to narrow the refusal is
gone**; `SessionManager.LiveSessionsAsync` survives only to name what the caller must
close, and the kernel decides. A reinstall whose exclusive open is refused says so
at once and names the sessions holding it; it publishes **no intent marker**, it
starts no drain, and **writer starvation is accepted** -- a machine that always has
one session open never lets a reinstall through, which is the maintainer's
decision and not a defect to be mitigated. **The lock order is fixed and has
no cycle**: the claim is outermost and the per-family provisioning mutexes are
taken under it, never the other way round, and every acquisition on both sides is
non-blocking, so even an inverted order would produce a refusal, not a
hang.

**What ends by itself is waited for inside the call**, since 2026-12-28, the maintainer's
267 (*previously each of these was a refusal that asked for the same call later*). An `init`
and a resume wait for a reinstall (`SessionManager.OnceTheReinstallIsOverAsync`), and a
reinstall waits for another one, for an install that is running, and for the browser of a
closed session (`BrowsersHeldBy`). They look once a second, `SessionTimes.ProvisioningPoll`,
and hold nothing in between. An open session is refused for, as above. When the claim is
held and none of these holds it, the reinstall looks for a minute more and is then refused,
so nothing waits without an end for a program BrowserAI does not know.

**A call that waits for a reinstall is told how far in it is.** `still_running` carries what
the download staging directory weighs and how long the claim has been held -- both read
off the filesystem, because the peer cannot see the other process's provisioner at all --
and the log quotes the record the writer wrote. Zero staged bytes is reported as
*deleting the old files or unpacking the new ones*, not as a stall, which is the honest
reading of an empty staging directory. *Corrected 2026-12-28 (previously "**A caller refused
by a reinstall is told how far in it is.** The refusal quotes the record").*

⚠️ **Session modes were deleted on 2026-08-20, and the one table with them.**
*Corrected 2026-08-20 (previously "**One table drives six consumers.**
`SessionMode` is the table; the server `instructions`, `init`'s description,
`resume`'s result, the refusal text, the generated child config and the tests all
render from it, and `ModelSurfaceTests` asserts each consumer renders every row. A
mode added to the table alone turns the build red naming the consumers that do not
render it"; and "**A mode is two switches on a real browser, not a permission
set.** `BrowserConfiguration.ForSession` turns `Headed` into upstream's `headless`
and `Storage` into the capability set the session's own child is launched with --
so a session without storage has no cookie tools **in its child at all**, which is
the 'the capability does not exist' form rather than 'our code declines to use
it'".)* Five of the six consumers no longer exist. **The two switches went
different ways:** the window became a per-run argument -- `headed` on `init` and on
`resume`, regenerated at every child launch and never recorded -- and the
capability set became **every capability upstream declares**, in
`BrowserConfiguration.GrantedCapabilities`. Why, and what it cost, is in
[DECISIONS](DECISIONS.md#processes-browsers-and-session-modes).

**Ten tools became reachable in that change**, listed in
`SessionToolSurface.NewlyGrantedTools` and asserted by name in `ModelSurfaceTests`
and `VerticalSliceTests`: upstream's `network`, `pdf` and `testing` capabilities
had never been named in a generated config. The advertised surface is **68 of the
69** a fully-capable child exposes. `browser_run_code_unsafe` is **not** one of
them -- it is `core` and always was.

⚠️ **The tool-permission policy was removed on 2026-08-18.** *Corrected
2026-08-18 (previously "**Enforcement is deny-by-default in two dimensions.**
`SessionToolPolicy` is the single place a call is permitted or refused, with a
**written-down** policy row per mode, not one derived from the table's
flags -- a permission inferred for a mode nobody considered is a security posture
arrived at by accident. A tool it does not classify and a mode it has no row for
both refuse everything.")* Five tool classes, the `(tool, mode)` matrix, both
deny-by-default fallbacks and the `browser_get_config` secrets guard are gone.
**The reason is that it was never a boundary against the caller**, though it was
described as one: the calling agent chooses the session directory, the browser
profile and its cookie database are created inside it, and the agent runs as the
same Windows user -- so DPAPI decrypts for it and any file tool the agent holds
reads what the matrix declined to return. **Measured 2026-08-18**, against a
session this product configured and from a second process as the same user:
`CryptUnprotectData` and AES-256-GCM recovered the cookie with no elevation, and
App-Bound Encryption -- the one mechanism that would have made the argument false
-- is not in force for the provisioned Chromium
([kb](kb/chromium/profiles.md#chromiums-cookie-store-and-what-it-takes-to-read-one----measured-2026-08-18)).
Prompt injection is real and is not
addressed at this layer; a model tricked into wanting the cookies is capable of
opening the file, and a defeated motivation is not answered by more execution
complexity. **Change control moved to [the release gate](TESTING.md#the-upstream-review-gate)**,
where four golden snapshots -- `tools-list.json` with every tool's `inputSchema`,
`cli-help.txt`, `config-schema.d.ts`, `browsers.json` -- are regenerated from the
resolved payload and diffed on every build, and `upstream-review.json` blocks a
release until a human adjudicates what moved. That catches a changed schema and a
new CLI flag, which deny-by-default on a tool *name* never did.

**One argument is mandatory and one tool is withheld; neither is a permission.**
`session` is **mandatory**: a call naming none is refused and never reaches the
run's own child, because that is *routing* -- a proxy holding N children has to be
told which one a call belongs to, and a default would silently pick a session
nobody chose. And `browser_annotate` is **filtered out of `tools/list`**, in every
session, as a **liveness** decision with no security claim attached: it opens the
Playwright Dashboard and blocks until a human draws, with no self-timeout, and the
window belongs to a second non-headless browser under a daemon that writes into
`%TEMP%` and outlives the session. Filtering the surface is in scope by the
charter where renaming is not, and a caller that names the tool anyway is refused
not forwarded -- a model knows upstream's names from everywhere except this
server's list. *Corrected 2026-08-18 (previously "Two refusals survive ...
`browser_annotate` is refused on a mode that opens no window").*

⚠️ **And since 2026-09-15 a second tool is filtered out on the same
ground**: `browser_webmcp_call`, which runs a tool the **page** registers and
waits for it with no timeout -- measured at 45,002 ms against a page whose tool
never answered, against 521 ms for one that did. Upstream bounds the *list* path
at five seconds and bounds the call path at nothing, so `browser_webmcp_list` is
allowed and the call is not. It is the `browser_annotate` shape through a wider
door: that one needed a human at a dashboard, and this one needs only a page.
⚠️ **What the filter does not close is upstream's and is recorded, not
fixed**: `renderTabHeader` writes `- N webmcp tools available on the page`
into every tab header whose count is non-zero, carrying the count and none of the
page's text, whatever the verdicts file says.

⚠️ ***Corrected 2026-08-26 (previously "Implemented by
`SessionToolPolicy.IsWithheldFromTheSurface` and `SessionToolSurface.Rewrite`").***
That type is deleted. **The judgement is a file now** --
[`tool-verdicts.json`](../tool-verdicts.json), one row per tool, shipped inside the
payload it describes and read at startup -- and the sentence above is a fact about
what the file says, not about what the code decides. *Corrected 2026-10-08 by
addition: compiled into the binary beside the tool list since that day, and the
payload carries no copy.* ⚠️ **`browser_annotate` was
the only `deny` this build shipped until 2026-09-15** *(previously "is still the
only `deny` this build ships")*; `browser_webmcp_call` is the second, and the
reasoning that was a doc comment beside a C# constant is now each row's own
`why`, which **is** the refusal a caller reads. *Corrected 2026-10-04 by addition:
eight `deny` rows since that day, and a call naming a denied tool gets the answer
a call naming a tool BrowserAI does not have gets, so the `why` is the record of
the judgement and no caller reads it.* Implemented by `ToolVerdicts`, `SessionToolSurface.Rewrite` and
`BrowserProxy.AnswerToolsCallAsync`; the section below is what the file buys that
a constant could not.

### The verdicts file, and why a tool nobody judged is refused

| Concern | Implemented by |
|---|---|
| What this build knows of every tool, and what it does with a call naming one | [`tool-verdicts.json`](../tool-verdicts.json), tracked at the repository root |
| Reading it, and refusing to serve on one it cannot read | `src/BrowserAI/Sessions/ToolVerdicts.cs`, through `ToolVerdicts.Compiled` |
| Where it lives at run time | Inside the binary, embedded by `src/BrowserAI/BrowserAI.csproj` -- *corrected 2026-10-08 (previously "`PayloadLayout.ToolVerdicts`, `PayloadLayout.Verify`", the payload's copy, and "Getting the tracked copy into the payload: `CopyToolVerdictsIntoThePayload`"); the build removes a copy a payload assembled earlier still holds, `RemoveTheVerdictsLeftInThePayload`* |
| The door, and the advertised list | `BrowserProxy.AnswerToolsCallAsync`, `SessionToolSurface.Rewrite` |
| That it agrees with the golden snapshot, both directions | `ToolVerdictTests` |
| A BrowserAI note appended to an allowed tool's description, *added 2026-10-04* | `ToolVerdicts`, `SessionToolSurface.Rewrite` |
| An argument an allowed tool's row refuses while one of the session's per-run switches is on, *added 2026-11-18, the maintainer's 208 b* | `tool-verdicts.json`'s `refuse` member, read by `ToolVerdicts` into `ArgumentRefusal`, applied in `BrowserProxy.AnswerToolsCallAsync` against `SessionRunSettings.IsOn`, answered with `SessionErrors.ArgumentRefusedWhileOn` |
| A name no list carries, and an argument a schema does not have, refused before anything runs, *added 2026-10-04* | `BrowserProxy.AnswerToolsCallAsync`, `src/BrowserAI/Sessions/ToolSignatures.cs`, `SessionErrors.ToolDoesNotExist`, `SessionErrors.UnrecognisedArguments` -- *added 2026-10-10 by addition: `ToolDoesNotExist` takes the tool list as a required argument, and a `deny` verdict is `ToolDecision.Withheld`, a judgement with no words of its own, which the proxy answers with that refusal* |
| A call that holds half a character or one name twice, which .NET can neither read nor send on, refused before anything runs, *added 2026-12-26* | `WireJson.Fault`, asked first in `BrowserProxy.AnswerToolsCallAsync`, `SessionErrors.CallCannotBeRead` |

**Three verdicts.** `allow` forwards the call to the child of the session it
names, byte-identical. `deny` refuses it at BrowserAI's door **and** drops the
tool from `tools/list` entirely -- dropped, not disabled, because a tool that can
never succeed costs attention and description budget for as long as it is in the
list -- carrying the row's own `why` as the refusal and a `since` as provenance.
⚠️ *Corrected 2026-10-04 by addition, three ways.* **A denied tool is answered
like a name BrowserAI does not have**, *"BrowserAI has no tool '<name>', so
nothing ran. Use the tools in your tool list."* (*"Use one of the tools this BrowserAI
has now, listed below."* since 2026-10-10, from the texts review) with one sentence about a
client's own list going stale after an update, and its `why` stays the human
record; this was proposed to the maintainer and is his to approve. **A name in no
list this server serves, with no row, gets the same answer**, and only a name
that is listed and has no row keeps the defect refusal below. **An `allow` row
may carry a `note`**, BrowserAI's advice about that one tool, appended at run time
after upstream's own description behind `BrowserAI note: `; upstream's text and
schema still come from the child, and a note on a `deny` or `answer` row stops the
server at startup naming the file.
⚠️ *Added 2026-11-18 by addition, the maintainer's 208 b, in his words verbatim: "208 a + b
(until the upstream fix comes in)"*: **an `allow` row may carry `refuse`**, an argument of the
tool's own schema that BrowserAI refuses at its door while one of the session's per-run
switches is on, with the words the caller reads, why, since and until. The first is
`browser_tabs`' `isolatedContext` while `captureNetwork` is on, because Playwright erases an
isolated context's traffic from the session's HTTP Archive at the close; it goes when a
Playwright release keeps it. A refusal on any other row stops the server at startup naming
the file, as a misplaced note does.
`answer` is one of BrowserAI's own, eight when this was written and ten since 2026-12-28. ⚠️ *Corrected 2026-09-21
(previously "`answer` is one of BrowserAI's own seven, which never had a child to
reach").* Seven of the eight never had one and
[`browserai_page_tool`](#browserai_page_tool-and-how-a-page-tools-name-is-resolved)
does: it resolves a name against the session child's live tool list and forwards
a `tools/call` to it. It is still an `answer` row and not an `allow` one
because it is **ours** -- advertised from `SessionToolSurface.Names`, and let past
the door by being in that list, not by anything this file says.

**DENY BY DEFAULT: a name with no row is refused too, and that is the half worth
arguing.** It reverses a decision taken 2026-08-18 -- and it reverses it for a
reason that decision's reasoning does not reach. What went that day was a
`(tool, mode)` **permission** matrix, removed because it was never a boundary
against a caller who owns the session directory; every word of that still holds
and nothing here is a permission. A verdict decides something else: whether a name
this build has never been told about is worth **starting a browser** for. Upstream
creates the browser context *before* it looks a tool name up -- the CLI factory's
`create` at `coreBundle.js:73101`, the name lookup at `:65533` -- so a forwarded
call naming nothing launches a browser to be told there is nothing to run, and
answers by echoing the caller's own string into model-facing text.

**What bounds the cost is a red build, not a promise.** `ToolVerdictTests`
compares the file with `upstream-snapshots/tools-list.json` in **both**
directions on every run: a tool in the snapshot with no row fails, and a row
naming a tool the snapshot does not carry fails. A Playwright bump that adds a
tool therefore reddens the suite in the same pass that reddens the snapshot diff,
and the two are adjudicated together -- the **comparison** is on every build, the
**adjudication** is [`RELEASING.md` item 4](RELEASING.md#4-the-four-snapshots-and-the-verdict-file-adjudicated).

**An unjudged tool is still advertised; a denied one is not.** The asymmetry is
deliberate. A denial is a decision, so there is nothing for a model to weigh; an
absence is a gap, already loud on the same build, so dropping it would add
nothing -- and filtering on *absence* would turn a verdicts file that failed to
load into a silently empty surface. Which is why a missing or malformed file is a
**startup failure naming the file**, never an empty set: under deny-by-default,
empty means refuse everything, and a silent fallback would present as a server
that starts, advertises a full surface and then refuses every call.

**Lifetime is one timer and no expiry.** A ten-minute browser-idle timer closes
the browser and keeps the node child; the relaunch on the next call is upstream's
own lazy creation, so nothing was built for it. Teardown is stdin EOF plus a
client-liveness watcher -- an `OpenProcess` handle signalled on the client's exit,
never a poll and never a ping -- and there is deliberately no close tool.

⚠️ **Corrected 2026-10-03, by addition (the paragraph above is the design until
that day).** The idle timer ends the whole child, `node` included, and only for a
headless session with a browser up (P4 b, Q326 a, Q327 a); `LiveSession` does it
and `BrowserIdleTimer` decides only when. After it, and after the caller's own
`browser_close`, `LiveSession.Closed` is set and `BrowserProxy` refuses every
forwarded call with `SessionErrors.SessionWasClosed` until `browserai_resume`
(P2 a, P3 b); the resume's new child reopens the tabs through the browsers' own
session restore, which `BrowserConfiguration` writes into every launch (P1). A
shutdown sends every open browser its own `browser_close` at once, bounded by
`LiveSession.ShutdownCloseBudget`, before the teardown
(`SessionManager.DisposeAsync`, e2 of P7).

⚠️ **Added 2026-10-03, later the same day, Q367 a.** The idle close asks the
browser to close itself before it ends the child: `LiveSession` marks the session
closed, sends `browser_close` and waits for the answer for at most
`LiveSession.IdleCloseBudget`, thirty seconds, on the session's own clock, and a
teardown that starts meanwhile ends the wait through the idle timer's own
cancellation. Past either, the child is ended as above.

⚠️ **Corrected 2026-10-04, by addition (the two paragraphs above are the design
until that day), D4.1, D4.2 and Q378.** Every clean close takes one cap,
`SessionTimes.BrowserCloseCap`, a minute, declared in the library both
executables read: the idle close, the shutdown's close
(`LiveSession.CloseTheBrowserForShutdownAsync`), the session host's shutdown
before an update, and the caller's own close as anything waiting on it sees it.
**Nothing cuts a clean close short**: every close is recorded as in flight
until it is answered or out of its cap, and a resume (`SessionManager`'s, before
it tears the session down), a release and a shutdown (`LiveSession.TearDownAsync`)
wait for it through `LiveSession.WaitForTheCloseInFlightAsync`; a destroy alone
cuts it short (`LiveSession.CutTheCloseShort`). ⚠️ *Added 2026-12-26 by addition:*
**every teardown ends when the browser's own processes are gone, and not when Node is**
(`ChildProcessSession.DisposeAsync`), because the delete of a destroy, the launch of a
resume and the release of the claim on the browsers all come right after it. The caller's close is marked,
recorded and sent in one step, `LiveSession.SendTheCallersCloseAsync`, with no
token of the caller's, so a caller that stops waiting leaves it to finish.

⚠️ **Corrected 2026-10-08, by addition (the paragraphs above are the design
until that day), D1 and F1 a.** There is a close tool, and it is BrowserAI's
own: `browserai_close`, answered by `SessionManager.CloseAsync`, which claims the
session the way every call naming it does and then hands the close to
`LiveSession.CloseForTheAgentAsync`. Playwright's `browser_close` is a `deny` row
in `tool-verdicts.json`, so it is out of the tool list and a call naming it is
answered at the door like a tool BrowserAI does not have; `BrowserProxy` has no
close of its own any more, and `SendTheCallersCloseAsync` went with it. The
agent's close keeps every rule the caller's had -- marked closed and recorded
before anything is sent, in flight until it is answered or out of the cap, sent
with no token of the caller's -- and it answers its own caller at the cap too, then
ends the browser server. With no browser up it sends nothing, because a close with
no browser up starts one, and ends the browser server all the same, so after it a
session is closed whatever it held. BrowserAI goes on sending `browser_close` to a
session's own child for the idle close, the shutdown and `browserai_close`, and no
verdict is asked about those.

⚠️ **Corrected 2026-10-08, by addition, E2 and F2.** The countdown is per session:
`LiveSession` builds a `BrowserIdleTimer` from the session's own idle setting,
`IdleSetting`, minutes or never, at the scale `SessionEnvironment.IdlePeriodFor`
gives it, so a visible window has one too (Q326 a reversed) and a session set to
never has none. Every call that names a live session restarts it:
`BrowserProxy` calls `SessionManager.NoteActivity` for each call before anything
can refuse it, `LiveSession.NoteActivity` notes the moment and
`BrowserIdleTimer.Touch` re-arms the deadline, and a forwarded call still holds the
countdown through `LiveSession.Driving`. No launch writes upstream's own hour any
more (`BrowserConfiguration.NoIdleTimeout`). The countdowns are read by the update
and the dashboard through `SessionManager.Countdowns`, one `SessionCountdown` per
open session with its deadline (`BrowserIdleTimer.CountdownEndsAt`), and none for a
closed one.

⚠️ **Added 2026-10-08, F4.** A visible session's countdown also restarts on the
person's input in its window. `SessionManager` holds one `VisibleInputWatch` for
the process (`SessionEnvironment.InputWatch`, the product's own
`VisibleInputWatch.ForThisDesktop` unless an environment brings one); a visible
`LiveSession` joins it once its browser is watched, as an `IVisibleWindowOwner`
whose window is the browser's main process that `BrowserExitWatch` holds open
(`IWatchedBrowser`), and leaves it when it closes or is torn down. The check runs on
`Interop/CoalescableTimer`, an auto-reset waitable timer with a tolerable delay the
thread pool waits on, only while a session is in it, and reads the desktop through
`Interop/InputActivity`; a visible session's `BrowserIdleTimer` runs the check once
more before it decides. The in-process rig's desktop is `Harness/RigDesktop`.

⚠️ **Added 2026-10-13, the maintainer's 161.** A resumed Firefox session's browser is
started by its resume and not by its first browser call. `BrowserConfiguration` leaves
Playwright's blank page out of a Chromium launch alone, so a Firefox launch waits for that
page and not for a restored tab, and `SessionManager.OpenAsync`, asked by
`SessionManager.ResumeAsync` for a Firefox session whose browser is installed
(`SessionManager.TheBrowserIsInstalledAsync`), runs `Sessions/FirefoxRestore.StartAsync`
once the session is published: `browser_tabs` lists, which starts the browser, then lists
again on `SessionTimes.FirefoxRestorePoll` until a reopened tab is up and the list has held
for `SessionTimes.FirefoxRestoreQuiet`, bounded by `SessionTimes.FirefoxRestoreWait`, then
selects the first reopened tab and closes the blank page, and `FirefoxRestore.Note` writes
what came back into the resume's answer, reading upstream's tab lines through
`UpstreamTab`; a tab on Firefox's error page is told by its `document.documentURI`, read
for every tab at once through one `browser_run_code_unsafe` call
(`FirefoxRestore.ErrorPageRead`, matched by `FirefoxRestore.Match`), and marked only when the page's code says the address gave no answer (`FirefoxRestore.NothingAnswered`, added 2026-10-13 on a reading of the texts of 161). A profile with none of `FirefoxRestore.SessionFiles` is read once. The start
holds the countdown through `LiveSession.Driving` and arms the browser's watch as a
forwarded call does, and it is a gate: `LiveSession.BeginTheBrowserStart` marks it before
the session is published, `LiveSession.BrowserStartSettled` completes when it ends, and
`BrowserProxy` and `LiveSession.CloseForTheAgentAsync` wait for it before they reach the
child. A Chromium session, and a Firefox one whose browser is still being provisioned,
starts its browser at the first browser call, as before. The whole arrangement waits on
[microsoft/playwright#43341](https://github.com/microsoft/playwright/issues/43341), Firefox's
missing `load` for its error page, and comes out again once a fix is measured, which the watch
item in [`TODO.md`](../TODO.md) carries.

⚠️ **Added 2026-12-28, the maintainer's 241 a.** A resumed Chromium session that acts as a phone or
a tablet (`DeviceTabs.Concern`) is started by its resume as well, and its first page is an app
window's (`DeviceTabs.FirstPageArgument`), which Playwright closes in place of a tab of the
session's. `SessionManager.OpenAsync` first asks whether the profile says to continue where the
person left off (`DeviceTabs.AreKeptAsync`), and where it does not has Chromium write that in a run
of its own without a window (`DeviceTabs.KeepAsync`), with the session's lock held. The tabs are
then waited for by the same loop as Firefox's, `FirefoxRestore.ReopenAsync`.

### `browserai_page_tool`, and how a page tool's name is resolved

| Concern | Implemented by |
|---|---|
| The tool, its parameters and its description | `SessionToolSurface.PageTool`, `SessionToolSurface.Authored` |
| How long BrowserAI waits for a page tool, and why that long | `SessionToolSurface.PageToolBudget` |
| The name rule, the collision rule, and reading the current tab out of a tab listing | `src/BrowserAI/Sessions/PageTools.cs` |
| Resolving one call: list, check the page, match, or refuse | `SessionManager.ResolvePageToolAsync` |
| Forwarding it under BrowserAI's own clock, and the abandonment | `BrowserProxy.AnswerToolsCallAsync` |
| The six refusals | `SessionErrors.PageTool*`, provoked one by one in `ErrorCatalogueTests` |
| The behaviour, against pages that really register tools | `PageToolTests` |

**Since `@playwright/mcp` 0.0.82 a page can put tools on the child's own
`tools/list`** -- the current tab's, collected on every snapshot-bearing call --
and BrowserAI's deny-by-default refuses every one of them at the door, because a
page's names are invented by the page and can have no row.
[The decision](DECISIONS.md#a-web-pages-own-tools-are-reached-through-one-tool-of-ours)
is that they are reachable as a **class**, through this one judged tool.

**The name a caller passes is the one a model can actually have read.** The
snapshot block prints the page's own tool NAME; upstream's wire name is
`webmcp_` plus that name with every character outside `[A-Za-z0-9_-]` replaced by
`_`, cut at 64, and `_2`, `_3` ... appended on a collision. `PageTools.WireNameFor`
reproduces that function and `PageTools.WireNameMatches` reproduces the collision
rule. ⚠️ **`annotations.title` is the cross-check and not the key**: upstream
builds the entry with `title: tool.title || tool.name`, so a page that sets its
own display title puts THAT in the annotations while the snapshot goes on
printing the name -- measured 2026-09-21, and matching on the title would have
made every page tool that sets one uncallable.

**Four questions, in this order, and the order is the reason each answer is
useful.** List the session child's tools; if the caller named a `page`, read the
current tab out of `browser_tabs` and refuse if it has moved; match by wire name;
and only then, if nothing matched but exactly one entry's title is the name the
caller typed, say so -- that is either a page with a display title or upstream
having changed how it builds names, and BrowserAI cannot tell those apart from
here, so the refusal carries both readings. Refusing the moved page **before**
the match matters: a caller whose tab has navigated wants to hear that, not that
the tool it asked for is missing.

**Nothing is cached.** The list covers the current tab only and the same wire
name is a different page's code after a navigation, so a resolution kept between
calls would be a name pointing at whatever the tab happens to be showing now.

**The call is bounded by BrowserAI first.** Upstream awaited a handler the PAGE
supplied with no timeout of its own, so a page could hold a call open forever --
measured silent at 61 s with `@playwright/mcp` 0.0.82. *Corrected 2026-11-17 (previously "The
call is bounded by BrowserAI and by nothing else" and "`PageToolBudget` is sixty seconds"), the
maintainer's 201, in his words verbatim: "201 can we set the playwright limit to 600 sec. so ours comes earlier? If not, go with b."* `playwright-core` 1.66.0-alpha-2026-11-09
ends the call at its default timeout, 30 s, which nothing BrowserAI passes sets, so
`PageToolBudget` is twenty seconds, on a linked token, and when it fires the caller is told what is still running, that the
session goes on working, and that navigating the tab or closing it releases the
abandoned call. All three of those are measurements, not reassurances: a
pending page tool does not block the child, a snapshot answered in 4-7 ms beside
one, and a navigation released one in 11-13 ms.

**`session` and `why` never reach the page.** The object forwarded to the child
is built from the caller's `arguments` member, not stripped out of the
caller's own node, so there is no member for them to survive in -- and upstream
enforces nothing about a page's `inputSchema`, handing the whole object to the
page's handler verbatim.


## Locking, ownership and the sweep

### The guard: six properties, and where each one lives

**`browserai.lock` is the whole of who owns a session directory, and it is a
plain file held open.** It is opened `FileAccess.ReadWrite, FileShare.Read` for
the session's life and written **once**, at acquisition, by
`Storage/LockFile.TakeAndWriteAsync`. The six properties below are the constraint any
storage proposal has to meet; they are listed because they are the reason the
guard did **not** move into SQLite when the record did, and because two of them
live in an argument list where nothing reads like a mechanism.

| # | Property | What produces it |
|---|---|---|
| 1 | **One writer per directory**, across processes | `LockFile.Hold`'s `FileShare.Read`. A second `ReadWrite` open is refused by the kernel -- no registry, no token, no lease |
| 2 | **Readers proceed *and see live data*** | The same share mode admits every reader, and what they read is `browserai.data`, a different file -- so the guard never has to admit anybody to itself |
| 3 | **Held for the session's whole life** | The `FileStream` is a field of `LockFileHold` and nothing closes it. Written once and never rewritten, which is what removes the per-call unheld window the old record opened |
| 4 | **Released by the OS on death, however it dies** | A handle. No expiry, no heartbeat, no reaper -- *stale* and *alive* are distinguishable without guessing because the kernel already knows |
| 5 | **Cheap to observe from a third process** | `LockFile.Probe` -- one `CreateFile` and one `CloseHandle`, measured at **0.035 ms** free and **0.049 ms** held, with no directory walk, no process open and no database. That is what makes `browserai_list` affordable over a whole tree |
| 6 | **It names the holder** | The file's content: pid, process-creation FILETIME, and a display-only client name. Roughly a hundred bytes of indented UTF-8, because a person opens this file |

**Why no database engine can be the guard.** SQLite's own `xOpen` asks Windows
for `FILE_SHARE_READ | FILE_SHARE_WRITE` or for nothing at all. The first makes
property 1 unobservable -- a probe reads a driven session as free; the second
breaks property 2 -- a reader is locked out of the record it came for.
`FileShare.Read` is the one predicate this design needs and the one no engine
offers.

⚠️ **The probe cannot be made harmless, and that is a property, not an
oversight.** To be refused by a holder's `FileShare.Read` it must ask for access
outside `Read` -- so for the instant its handle lives it would refuse a holder's
own re-open. *Detecting an owner and blocking one are the same capability.* Its
share mode is deliberately wider than a holder's, `Delete` included, because a
narrower one would refuse a concurrent `browserai_destroy` for as long as the
handle lived.

**Two literals carry properties 1 and 5, and a scan holds them there.**
`HouseRuleTests.TheSessionGuardsTwoLoadBearingLiteralsAreTheOnesItIsWrittenWith`
reads `LockFile.cs` as text and fails a hold that shares writes or a probe that
asks only to read. Neither perturbation breaks a behavioural test -- both leave a
file that opens -- which is exactly why the rule is written down and not left
to a reviewer. *(Q119, 2026-08-26.)*

### The identity chain

**One canonicalisation function feeds one identity chain, and the chain feeds
three consumers.** `CanonicalPath.Of` answers *what does the filesystem call
this*; `SessionPath` then does `TrimEnd('\')` → `ToUpperInvariant` → SHA-256 →
hex, producing the mutex name, the record file's identity and the index key
alike. ⚠️ *Corrected 2026-08-26 (previously one function beginning with
`GetFullPath`)* -- the split is what lets `browserai_list` ask the first question
about a volume root without asking the second, which it must not, and it is why
that listing stopped answering *no sessions here* about a junction over the tree
they are in. `LockScopes` names the three scopes
*(corrected 2026-12-25 by addition: six, with the live-instance set's, a browser
download's and a registration pass's)*;
`MachineMutex` creates `Global\` names **only** and throws on anything else, with
no `Local\` fallback anywhere and a test that fails the build if any other file in
`src/` constructs a named waitable object.

**Two spellings never reach that function, because every spelling is resolved
into one first.** ⚠️ *Corrected 2026-08-26 (previously "...because two spellings
are refused first. `SessionDirectoryGuard` runs at `browserai_init` and
`browserai_resume`..."). That sentence was false the day it was written*: `destroy`,
`set_purpose`, `catch_up` and every forwarded call reached the identity chain
without the guard, so two spellings did reach it. `Sessions/CanonicalPath` runs
at **every** door, before anything is created and before the gate is taken, and
asks its questions in a fixed order that is itself the design: characters, then
the object manager (`QueryDosDeviceW`, then `GetDriveTypeW` on a letter that is
not a substitution), then one `GetFinalPathNameByHandleW` per level climbed --
which is the only step that opens anything, and the first two exist to ensure
that open is local. A drive letter mapped to a dead hostname was measured at
**22,210 ms for one `File.Exists`**
([kb](kb/windows/detection.md#a-mapped-drive-letter-is-a-network-path-and-costs-the-same-22-seconds)).
The Win32 half is `Interop/VolumeIdentity`; the policy half, including what it
knowingly cannot see, is `Sessions/CanonicalPath` and
[the decision](DECISIONS.md#one-path-function-normalise-what-is-cheap-refuse-what-is-not).
**8.3 short names are not in that list** -- `Path.GetFullPath` expands them, so
they arrive canonical.

**A path BrowserAI stored is checked and never re-resolved**, which is what keeps
the machine-wide read path free: `SessionIndex` follows one entry per session on
the host on every listing, every sibling-sessions read and every sweep, and resolving an alias
there would be a directory open per entry. `PathOrigin.Read` runs the subset of
the same questions that cost nothing, so a stored path that is not the spelling
this build writes is `Unusable`, is swept, and is recorded again canonically by
the next `init` or `resume`.

**Acquisition never waits.** It is zero-timeout and answers contention with the
holder's pid, start time, lock time and purpose. The one bounded wait is the
create-or-take gate, and an `AbandonedMutexException` on it is a distinct
`AcquiredAbandoned` outcome that is logged and proceeded through.

**One process's own two callers are serialised in process, and that is a
different lock from the gate.** `SessionManager` deliberately serialises nothing
-- `_live` is a `ConcurrentDictionary` -- so a `browserai_change_purpose` and a
`browserai_destroy` naming one session reach one `SessionLock` at once.
`Append`, `Settle`, `SettleOpening`, `AppendPurpose`, `ReleaseAndDelete` and
`Dispose` therefore each hold `SessionLock._inProcess` for their whole body,
caller delegates included, so a disposal **waits for** an in-flight mutation
instead of disposing the gate underneath it. ⚠️ *Corrected 2026-10-12 (previously
the sentence above, which held the lock across every statement and, until the
maintainer's 79 c that day, across the destroy's delete)*: since his 82 b every
writer takes `_inProcess` to read the mark and hand its statements to the store's
own thread, and awaits them outside it, and both disposals hand the close over
inside it; the store's thread runs what it is handed in order, so a writer that read
no mark is ahead of the close, and the directory is let go once the close has run. *(Corrected 2026-08-26, previously
"`Rewrite`, `Append`, `ReleaseAndDelete` and `Dispose`" -- `Rewrite` is gone and
three settle paths arrived.)* It carries a second job since the store arrived:
`Append` is an `INSERT` followed by `last_insert_rowid` on **one** connection,
and two threads interleaving there would hand one call the other's row id, after
which a settle lands on somebody else's entry. Without the exclusion the old
rewrite re-opened `browserai.json` into a disposed lock, `_gate.Release()` threw,
and every later `TryAcquire` on that directory answered `Held` naming a pid with
no session for the life of the process --
[the adversarial review](reviews/2026-08-18-adversarial-locking.md)'s B4,
closed 2026-08-24. It is **not** a fourth scope: `LockScopes` still names three
machine-wide objects in one place, and this one has no name and no kernel object.

**A contender probes for the holder in front of that gate, and only in front of
it.** `SessionLock.ProbeForHolderAsync` opens `browserai.lock` before the
per-directory mutex is created: a sharing violation is the kernel's answer to
*who owns this*,
so a peer that only wants to name the holder is answered there and never queues
behind every other peer. Measured against a directory a live holder already had,
the slowest refusal falls from **2,084 ms to 203 ms at 100 contenders** -- the
charter's design point -- and from 4,267 ms to 449 ms at 200
([kb](kb/windows/detection.md#named-mutexes-and-lock-files)). **A probe that says
*looks free* proves nothing and falls through to the unchanged gated path**,
because with the gate skipped on the free path the rename retry loop becomes the
serialiser and two processes end up owning one directory -- the failure
[the adversarial review](reviews/2026-08-18-adversarial-locking.md) found in
the version that replaced the gate instead of fronting it.

⚠️ **And it answers only from a record that names the guard's holder, since
2026-10-12** -- the maintainer's 93 a, in his words verbatim: *"93 a"*. *Added by
addition.* A winner writes and holds the guard before it creates the store and
writes its acquisition's statements, and it lets the gate go only after them, so a
probe in that window met a held guard and a record that did not yet say who held it:
it told the contender the session records no purpose, or quoted the previous
session's purpose beside the new holder's pid. `SessionLock.ProbeForHolderAsync`
sends such a contender to the gate when the record is absent, cannot be read at
once, or names somebody other than the guard's holder last, by pid and creation
time, and the gate answers once the statements are written. The record chooses only
where the refusal is composed; that the directory is held is still the kernel's
sharing violation. What the comparison cannot see is a process taking back a
directory it held itself, whose two acquisitions name one identity, so a contender
in that window is told the purpose the record held before it.

**That same open has a second caller since 2026-08-20, and it reports; it does not
decide.** `SessionLock.ProbeLiveness` is the one opener; `ProbeForHolder` is a
decision built on it and `browserai_list` is a **report** built on it, so the rule
*a sharing violation may be read as owned and nothing else may be read as free*
is stated once. The listing prints **in use: YES / no / UNKNOWN** per entry and
**never names the holder**, because a sharing violation says the file is held and
not by whom -- the record inside can describe a previous one. It costs one
`CreateFile`/`CloseHandle` per entry, measured at 0.035 ms free and 0.049 ms held
against 0.6-2.3 ms for the size walk the same loop already performs
([kb](kb/windows/detection.md#the-pre-gate-probe-as-a-liveness-report----measured-2026-08-20)),
and a session this process is already driving is answered from its own live-session
map without asking the kernel at all.

⚠️ ***Corrected 2026-08-26 (previously a 2026-08-24 correction reading "The rule
did come apart... The report now goes through
`SessionLock.ProbeLivenessUnderTheGate`, which asks the same question with that
directory's gate held at a **zero** timeout ... a mutex create, a zero-timeout
acquire, a release and a close are now in the per-entry cost").*** **The defect
that correction closed no longer exists and neither does the code that closed
it.** It rested on the rewrite: every forwarded call replaced `browserai.json`
whole, dropping the ownership handle and taking it back, so a busy session's
record was periodically *present and unheld* and a bare probe answered `NotHeld`
about a session another agent was driving. `browserai.lock` is written once and
never rewritten, so **an absent guard now genuinely means free**,
`ProbeLivenessUnderTheGate` is deleted, and the per-entry cost is the one
`CreateFile`/`CloseHandle` the figures above measure. **One window is left and it
is pinned, not argued away**: a peer between its own rename and its first
hold, inside the gate, once per session --
`SessionListTests.APeerInsideCreateOrTakeIsTheOneWindowTheListingCanStillMisreport`.

**The listing no longer parses every record on the machine to print a few.** The
subtree filter used to run *after* `SessionIndex.Follow` had opened and strictly
parsed each session's `browserai.json` -- up to 250 log entries and all their
arguments -- and each of those opens inherits `RenameWindow`'s budget, so one
denied or scanner-held record anywhere could add it to a call scoped somewhere
else entirely. The sibling-sessions read did the same on **every `init` and every `resume`**.
`SessionIndex.FollowUnder` applies the prefix above the open instead; the
predicate is unchanged and the reported set is identical.
`HouseRuleTests.NoIndexWalkFiltersBySubtreeAfterFollowingTheEntry` is what keeps
it there; `HouseRuleTests.TheThreeWholeMachineIndexReadersStillTakeTheWholeMachineRead`
names the three that must not move; and `Follow()` stays whole-machine for the
sweep, the reinstall census and the stray sweep.

⚠️ ***Corrected 2026-08-24, same day (previously the paragraph stopped at "the
reported set is identical", with the budget exposure attributed entirely to the
`browserai.json` open).*** **What moved is the strict parse, not the open count.**
`SessionIndex.FollowOneAsync` opens each *index entry file* through
`RenameWindow.WaitOutAsync` before it can read the pointer the prefix is tested
against, so a subtree-scoped call still performs **one such open per index entry
on the machine**, each carrying `RenameWindow`'s whole 30-second budget. One
denied or delete-pending entry file anywhere on the host still adds up to that
budget to a `browserai_list` scoped to an unrelated tree, and to the
sibling-sessions read on every `init` and every `resume`. What is gone is the
*record* open and its parse, which is the larger of the two and the only one this
change touched.

⚠️ ***Corrected 2026-08-29 (previously the caller named in the three paragraphs
above was "the roll-up").*** `browserai-sessions.json` and everything that wrote
it are deleted. The walk is unchanged and so is the exposure: `SessionManager.BeneathAsync`
runs it under the same prefix on every `init` and every `resume`, now for the
sibling-sessions line in the answer alone. **What did go is `destroy`'s walk** --
it followed the index only to rewrite that file.

**The guard's write is durable and atomic, and it happens once.**
`WriteThrough`, asynchronously, + `File.Move(overwrite: true)` ⚠️ *(corrected 2026-10-11,
previously "`WriteThrough` + `Flush(flushToDisk: true)` + `File.Move(overwrite: true)`", by
the maintainer's 63 and 77 a: nothing is flushed to the media after the write)*, with
the temp file in the target's own directory, because a rename is atomic only
within one volume and cheap only within one directory. A rename cannot replace a
file whose handle is open under any share mode, so acquisition is write → rename
→ hold *inside* the per-directory mutex. ⚠️ *Corrected 2026-08-26 (previously
"**Writes** are durable and atomic ... create-or-take is close → rename →
re-open").* **The record's writes are `INSERT`s** and are durable by SQLite's WAL
and not by a rename, so the rename window is paid once per acquisition
instead of once per forwarded call -- and there is no close-and-re-open at all,
which is what dissolved the two hazards that lived in it.

**Never by image name -- structurally, not procedurally.** BrowserAI can terminate
a process only if it belongs to a job BrowserAI created, or if its **full image
path** is a binary BrowserAI provisioned. `build/BannedSymbols.txt` is supplied to
every project from `Directory.Build.props`, so a project added later is covered by
construction; `NeverByImageNameTests` reads the whole tree for what an analyzer
cannot see -- `taskkill`, a WMI query filtered on `Name`, a name-filtered
enumerator.

**The stray sweep needs two guards to agree.** Detection is fully documented and
decides: `EnumProcesses` → `OpenProcess` → `QueryFullProcessImageNameW`, keeping
only processes whose full image path is one of the two binaries BrowserAI
provisioned, composed from the payload's own revision and never spelled out.
Attribution may fail and must fail safe: a class-qualified
`FindWindowExW(HWND_MESSAGE, ...)` walk with `ERROR_INVALID_WINDOW_HANDLE` checked
and the walk restarted, and a candidate no window claims is reported loudly and
never touched. A stray is a process running our binary **whose** attributed
directory holds a `browserai.lock` this sweeper can take itself, without writing
to it -- `SessionLock.TryHoldUnownedAsync`, never `TryAcquire`, because a janitor is
the last party that should be writing a holder row into a crashed session's own
history.

**Both families are offered, and everything below the front door reads the family
from the session's own record.** `browserai_init` accepts `chromium` or
`firefox`; provisioning, the config generator, the launch preflight and the stray
sweep all take it from `browserai.data` instead of assuming one, so a Firefox
record can never be run as Chromium against a Firefox profile. *Corrected 2026-08-19
(previously Firefox was built, measured and not offered.)* The per-family
first-run download sizes a refusal quotes are in
`BrowserProvisioner.FirstRunDownloadSizes`, measured and dated
([kb](kb/playwright/provisioning-and-timings.md#firefox-measured-the-same-way----2026-08-19)).

**Firefox needs a preflight and a second attribution path.** `FirefoxProfile`
opens `<profile>\parent.lock` for write before any Firefox starts and refuses on a
sharing violation -- Playwright's own `isProfileLocked` checks only Chromium's
`lockfile`, so without this a collision puts a native modal on the desktop for up
to three minutes, which is an invisible hang in a background server. Attribution
is `RmStartSession` → `RmRegisterResources` → `RmGetList` via
`src/BrowserAI/Interop/RestartManager.cs`, intersected with the image-path
candidate set and guarded on `ProcessStartTime`, because the Restart Manager
answers about whatever file it is handed and is never actionable alone.

## The background and its relays (S a)

**Decided 2026-10-08 by the maintainer, in his words verbatim:** *"s a"*, one
resident background per user, install root and data root, from sign-in to sign-out;
*"p a"*, one relay per client plus that background; *"R I like option 1 and the call
response"* and *"r ok"*, a background that ends without a clean exit is a recorded
crash that only a person's Start Menu start clears; *"d13 a"*, a person's start goes
through the task; *"d11 a"*, a build that is not installed starts no background;
*"d12 b"*, a disabled task is named and left as it is. The design and every
alternative are in [`internals/design/one-binary`](design/one-binary/README.md). The
background is the coordinator and the session host of the two sections below, made
one process; the relay replaced the front.

```
MCP client ──stdio──> BrowserAI.exe --mcp ──pipe──> BrowserAI.exe --background ──stdio──> node.exe ──> browser
                       (a relay per client)          (one per user, install root and data root;
                                                       the Task Scheduler starts it, nothing else)
```

| Concern | Implemented by |
|---|---|
| Which job a start does: the task's start, a client's relay, one sweep, or everything else, which is a person's start, a toast's click, `--after-update` or `--report` | `src/BrowserAI/Program.cs` (`Main`, `ServesStdio`, `IsTheTasksStart`, `ServeAsync`), `src/BrowserAI.App/Program.cs` (`Run`) |
| The background: its pipe taken first, its record, its hidden window, the one stray sweep, the sessions, the tab, the update core, and a single-threaded apartment that runs the tab's shell calls | `src/BrowserAI/Program.Background.cs` (`RunTheBackground`, `Serve`) |
| The stop: the listener joined before the list of connections is taken, so one accepted while the stop runs is waited for, and how many it waits for recorded; the suite's seam that holds the listener between accepting and serving -- *added 2026-10-10, 9 a* | `BackgroundServer.DisposeAsync`, `BackgroundServer.Accepted` |
| One background per pipe name: `FILE_FLAG_FIRST_PIPE_INSTANCE`, a second start exits; the name keyed to the install root and the data root | `src/BrowserAI/Background/BackgroundServer.cs`, `src/BrowserAI.Core/Coordination/BackgroundPipe.cs` (`NameFor`), `src/BrowserAI.Core/Hosting/RootKey.cs` |
| What a connection is: a relay's greeting judged against the build, the data root and whether an update is installing; a person's `browserai/show`; the uninstall hook's `browserai/stop`. ⚠️ *Added 2026-10-11 by addition, 34 d:* a first message that has not come within 150 s is answered with a refusal of the kind `firstMessage` and a null id, and the connection closed, the bound running on the suite's seam `BackgroundServer.Clock` (*corrected 2026-12-28, previously "within a relay's hold bound": the bound is `RelayConstants.HangBound` since a relay holds a call for 45 s*). ⚠️ *Added 2026-12-26 by addition:* a stop is answered and then done, and done as well when its asker has closed the pipe before the answer was written | `BackgroundServer.ConverseAsync`, `ReadOrRefuseAsync`, `FirstFrameBound`, `Judge`, `AnswerShowAsync`, `AnswerStopAsync`; `src/BrowserAI/Background/BackgroundVerbs.cs` |
| A relay's MCP traffic passed to the session host, and BrowserAI's own messages taken out of it: activity, a withdrawn yes, answers to the background's questions; the calls in flight counted. ⚠️ *Added 2026-12-28 by addition, 250:* and how long the relay had held a call, `browserai/waited`; and a call that answered `still_running` counts until its work ends (`RelayLink.CallInFlight`) | `src/BrowserAI/Background/RelayLink.cs` |
| Every relay, as the update core reads it: countdown, call in flight, the reconnect the relay judged, and the agreement's question, call-off and end. ⚠️ *Added 2026-10-10 by addition, 9 a:* each relay told through one step that records a failure of any kind and goes on, over its connection as `IRelayLink` | `src/BrowserAI/Background/RelayRoster.cs` (`IUpdateRelays`, `IRelayLink`) |
| The sessions as the update core reads them, and the page's sessions from memory | `src/BrowserAI/Background/BackgroundSessions.cs`, `BackgroundPageSessions.cs` |
| The crash record: written at start, marked at a clean end (stop, update, sign-out, the Task Scheduler's End), the exit a relay saw written into it. ⚠️ *Added 2026-10-10 by addition, 9 a:* a refused root written as the refusal with its parts (`BackgroundRecord.RefusedAsync`, `RootRefusal`), and an end this build does not know read as a clean end (`BackgroundEnd.Unrecognised`). ⚠️ *Corrected later that day by addition, 23.3 b:* such an end is judged by the version the record names, a bug when it is the relay's own and an update or a downgrade when it is another (`BackgroundAbsence.UnreadableEnd`, `RelayErrors.UnreadableEnd`, `.UnreadableEndDuringTheCall` and `.EndedByAnotherVersion`) | `src/BrowserAI.Core/Coordination/BackgroundRecord.cs`, `RootRefusal` in `src/BrowserAI.Core/Hosting/InstallRootScope.cs` |
| `WM_QUERYENDSESSION`, `WM_ENDSESSION` and the End command's `WM_CLOSE`, heard on a hidden top-level window of its own thread -- *added 2026-12-28 by addition: at a sign-out or a shutdown every session's browser is closed before the message is answered* | `src/BrowserAI/Interop/SessionEndWindow.cs`, the callback in `Program.ServeTheBackgroundAsync` |
| The relay: the handshake, the tool list and `ping` from the binary; calls held for a background, passed byte for byte, and answered in its place; the hang probe; the activity countdown; the update agreement's relay half | `src/BrowserAI/Program.Relay.cs`, `src/BrowserAI/Relay/RelayEngine*.cs`, `RelayErrors.cs`, `RelayProtocol.cs`, `SdkHandshake.cs` -- *added 2026-10-10 by addition, round 2 of the texts review: a build that is not installed carries the command that starts its own background in `RelayFacts.DeveloperStart`, and every answer that would send an installed build's person to the Start Menu names that command instead; `BackgroundFinder.ExplainAsync` names an installed build with no task name as `TaskState.Unnamed`, whose answer is a reinstall* -- *added 2026-12-28 by addition, 250: no call waits in the relay for longer than 45 s, or 50 s when the background had just answered a probe; [which answer it gets then](#a-call-that-takes-longer-than-45-seconds)* |
| A client at MCP revision `2026-07-28`, which sends no `initialize`: which revision a request is at, settled when it arrives and kept by its id; who the client is, from the first request, and the `initialize` the relay writes for the background from it; `resultType` and the server's name added to a result; subscriptions, which are the relay's own; and nothing more of a call its client cancelled -- *added 2026-12-25* | `src/BrowserAI/Relay/RelayEngine.Revisions.cs`, `RequestEnvelope.cs`, `ModernResult.cs`, `SdkHandshake.cs`; `BrowserProxy.WithoutTheCallersEnvelope` for what a child is not told |
| JSON somebody else wrote that .NET hands over to nobody, half of a surrogate pair or one key twice: read as what is not there, by the relay's loop, the background's pump and the two answers of a child whose text is read -- *added 2026-12-26* | `src/BrowserAI/Protocol/WireJson.cs` |
| Why there is no background, read and never repaired: the updater running, the record, the build not installed, the task's state | `src/BrowserAI/Relay/BackgroundFinder.cs`, `ScheduledTasks.StateOfAsync` in `src/BrowserAI.Core/Registration/LogonTasks.cs` |
| What a client needs after an update, judged by the relay from what it observes (option d, behind `ReadsTheParent`) | `src/BrowserAI/Relay/ClientRecognition.cs` |
| *Added 2026-10-10 (1.1 c to 1.5 a):* the kind of client a relay serves, and where that client keeps the conversation the relay serves: the client's creation time and its own parent, read through one handle on the parent, and four variables of the environment read by name, carried in the greeting under `conversation` and, for a VS Code tab, `window` | `ClientRecognition.KindOf` and `Read`, `ProcessLiveness.ReadParent`, `src/BrowserAI/Relay/ConversationFacts.cs`, `RelayEngine.Greet` |
| Which conversation each relay serves and what the person sees it called, read from the client's own records when the dashboard or a toast is drawn and never held open: Claude Code's file for its process accepted by its `procStart`, then the environment's session, then the command line's, each session named by the VS Code extension's title rule over its record's first and last 64 KB and, *added 2026-12-26*, the file Claude Code keeps for a rename, `<sessionId>\custom-title.json` beside the record; a Codex thread named from Codex's index; and where each was found said in the log, never what | `src/BrowserAI/Clients/` (`ConversationReader`, `ClaudeCodeRecords`, `ClaudeCodeTitle`, `CodexThreads`, `ClientRecordFile`); `RelayRoster.NamedAsync` and `ConnectedWithNames`, which the update core's `Read` asks and its passes and `ReadCountdown` do not |
| A Codex thread the index does not name, called by its first message: the `title` of its row in `state_5.sqlite`, opened so that no file appears beside it, else the first `UserMessage` record in the first 1 MiB of its rollout, on one line and cut past 200 characters (1.4 a's middle step, built later on 2026-10-10) | `CodexState.TitleOfAsync`, on a thread of its own since 2026-10-12 (82 b); `CodexThreads.RolloutOf` and `.FirstMessage`; `ConversationReader`'s Codex half, with the rollout's place kept in `ConversationMemo`; `ClientRecordFile.ReadHeadAsync` and `.FilesUnder`; `ClaudeCodeTitle.CutPrompt` |
| A Codex call's thread, read off the relay's pipe on its way to the session host | `RelayLink.Take` (`ThreadIn`), `RelayRoster.Heard` |
| The names on the sessions page, on the update page and in the ready toast's reconnect line, and a VS Code window's tabs drawn together under the window | `src/BrowserAI.Core/Updates/ConversationNames.cs` (`ConversationName`, `ClientWindow`), `PageContent.ByWindow`, `UpdatePageContent`, `UpdateToastContent.Reconnects`, `BackgroundPageSessions`. ⚠️ *Added 2026-10-10 by addition:* a conversation with no record yet is *unnamed conversation in &lt;folder&gt;* (`ClientFolder.UnnamedConversation`), previously *new conversation in &lt;folder&gt;* |
| One wording for a client on both pages: its name and version, its name alone, or *unnamed client* (item 85 of the texts review, 2026-10-10) | `ClientNames` in `src/BrowserAI.Core/Updates/ConversationNames.cs`, read by `BackgroundUpdates.ClientOf` and `PageContent.ClientOf` -- *corrected 2026-10-11 by addition, the maintainer's 42 a: the page names an app, Claude Code or Codex, with `PageWords.AppWithVersion` and calls one that gave no name an unnamed app; `PageContent.ClientOf` is deleted, and `ClientNames` is the update core's and the toast's* |
| Q261 b's stale-list refusal, which is the relay's: the background's proxy never refuses a relay's first call | `BrowserProxy.ListsThroughTheRelay`, called by `BackgroundServer` |
| ⚠️ *Added 2026-10-13 by addition, the maintainer's 127 c:* the tool list a client process was last answered, recorded under the data root by the relay that answered it, keyed by the client's pid and creation time and the relay's own command line, and read by the next relay that client starts, which refuses a first call before a list only when the record names another list or none; a record of a client that has gone removed by the next relay that writes one | `src/BrowserAI/Relay/ToolListRecord.cs` (`IToolListRecord`, `ToolListRecordFile`, `ToolListDigest`), `RelayEngine.RecordTheList`, `ReadTheRecord` and `RefuseAStaleListAsync`, wired in `src/BrowserAI/Program.Relay.cs`; held by `RelayTests.ToolListRecord.cs` and `ToolListRecordTests`, and against a real Claude Code by a check by hand and by no arm, the maintainer's 151 b, in re-verification row 149 |
| A person's start: `show` with its bound, the task run and registered again from the definition the hooks saved, a recorded crash cleared, a hung background ended by its verified pid. ⚠️ *Added 2026-10-10 by addition, the texts review's #173:* the end goes through `PersonStartSettings.EndProcess`, the suite's seam beside the scheduler's, whose default is the verified end. ⚠️ *Added 2026-12-26 by addition:* a background is judged hung after `PersonStartSettings.HungBound`, 150 s, and the person is told after `PersonStartSettings.HandOutBound`, 10 s, that it has not answered yet, through `PersonStartSettings.TellThePerson`, once per start and once more when no page came (`WaitingBox`); a pipe that stays taken for the whole bound is no answer as well; and the task is asked for a background only once this install's updater has gone, `PersonStartSettings.FindUpdater` | `src/BrowserAI.App/PersonStart.cs` (`PersonStart.EndByItsVerifiedIdentity`), `src/BrowserAI.Core/Coordination/BackgroundClient.cs`, `BrowserProcesses.OpenToEnd` |
| The task: the background's arguments, `IgnoreNew`, the description, the saved definition. ⚠️ *Added 2026-10-10 by addition, the texts review's #144:* a hook changes the task first and its saved copy after, and each fails with a sentence of its own | `src/BrowserAI.Core/Registration/SignInTask.cs` (`ArgumentsFor`, `DefinitionFor`, `SavedDefinition`, `Apply`, `ChangeTheTaskAndItsCopy`) |
| The hooks' one read of the installer's environment, written as arguments into the task's action and the registrations. *Since step 5, 2026-10-08,* nothing else reads a `BROWSERAI_` variable; a hook that has no installer's environment, the update hook under `Update.exe` and the uninstall hook, reads what the install saved, and so does a start handed no `--data-root` | `src/BrowserAI.Core/Registration/InstallerSettings.cs`, `HookRegistration.Run`, `SignInTask.DataRootIn` and `SignInTask.UpdateSourceIn`; held by `HouseRuleTests.NoRunningBrowserAiReadsABrowserAiVariable` and `InstallerSettingsTests` |
| An uninstall stopping the background through its pipe and waiting, never through the task's End | `src/BrowserAI.Core/Coordination/BackgroundStop.cs`, called by `HookRegistration.Run` |
| The toasts' activator registered and removed by the hooks. ⚠️ *Added 2026-10-10 by addition, 9 a:* an uninstall takes the class back only when it starts this install's program | `src/BrowserAI.Core/Registration/ToastActivatorStep.cs`, `ToastActivatorRegistration.Unregister` |
| A broken install told to the person: one toast per background run, and every page of the dashboard saying first how to reinstall while it stands -- *added 2026-10-10, 10 b* | `src/BrowserAI.Core/Updates/InstallToasts.cs` (`IInstallHealth`, `InstallToastContent`, `BrokenInstallNotice`), told by `SessionManager.OpenAsync` through `SessionEnvironment.InstallHealth`, shown by `PageContent.InstallNotice` through `PageService.Install`, wired in `Program.Background.RunTheBackground` and `Serve` |
| The update core, the toasts and the update page wired into the background | `Program.Background.Serve`: `BackgroundUpdates`, `UpdateToasts.ForThisProcess` through `DeferredUpdateHolds`, `PageService.Holds` and `Changelog` |

**Deleted with it, 2026-10-08:** the in-process server in `Program.cs`, the front and
the session host's mode in `Program.Host.cs`, `SessionHostAccess`,
`SessionHostKeeper`, `SessionHostServer`, `CoordinatorWake`, the coordinator's pipe
and client (`CoordinatorPipe`, `CoordinatorClient`, `CoordinatorStart`), its loop and
sign-in step (`CoordinatorLoop`, `SignInStep`), the per-server pipes (`ServerPipe`,
`ServerPipeClient`, `ServerPipeResponder`), the census page sessions' reading, the
foreground grant, and `UpdateService`, a server's own update lane, whose four budgets
moved to `UpdateBudgets` and whose log records to `UpdateLog`.

**Deleted after it, 2026-10-10, by the maintainer's decision *"9 a"***, because nothing a
running BrowserAI does called it once the code above had gone. `ServerPipeProtocol`
whole, with `CallBound` and its value in `ProcessBounds`; the JSON a description was
written as and read from, and its protocol version, on `ServerDescription`, which stays as
the page's model of the background and each relay. The census half of `LiveInstances`:
`Join`, `Census`, `AmIAlone`, the instance, `Liveness`, `LivenessAnswer`, the startup
reclaim, the single-marker probe, its copy of the root's key and the wait both took,
`LockScopes.LiveInstanceGate` and its value in `SessionTimes`, with the census's three log
records, whose ids are retired; `LiveInstances.ReclaimStaleMarkersAsync` stays, run by the stray
sweep for the markers builds before 2026-10-08 left. `BrowserProcesses.HeldUnder` and its
`RootScan`, the coordinator's apply gate, and the updater wait on `WatchedProcess`.
`IStagedUpdates`, and the apply with no restart on `IUpdateClient` and
`VelopackUpdateClient`. Every verb, argument and refusal of `CoordinatorProtocol` but
`HandOutBound` and the three page arguments, and the verbs of `CoordinatorInbox`, which
keeps its wake. And `BrowserProxy`'s update refusals with the table and the door out they
needed, their three log records, whose ids are retired, and the two catalogue rows they
emitted, `UpdateIsBeingInstalled` and `UpdateIsStillInstalling`: after 2026-10-08 only
`ErrorCatalogueTests` called those members, so the catalogue counted two rows nothing real
could say. A call an update meets is the relay's to answer, out of `RelayErrors`. The
arms that drove what went are retired with a `RETIRED` remark where each stood, and one
is carried over to the reclaim
([Testing](TESTING.md#two-executables-and-what-each-half-of-the-suite-can-see)).

**The arms.** `RelayTests` drive the relay in process against hand-written
backgrounds; `BackgroundUpdatesTests`, `AfterUpdateTests` and `UpdateSourceTests` the
update core; `BackgroundProcessTests` the published background and relays against a
real Chromium, a relay killed the way Codex ends a server and one whose input ended,
each session kept and taken over, and a background whose death takes every child with
it and leaves every relay answering with the crash at once. The harness starts a
background beside every published relay it starts, in the relay's own job and on a
pipe of its own (`tests/BrowserAI.Tests/Harness/PublishedBackground.cs`), the way D11 a
says a developer does.

### A call that takes longer than 45 seconds

**Decided 2026-12-28 by the maintainer, 250 and 269**, with
[his words, what the two programs share and the build's choices](DECISIONS.md#a-call-that-takes-longer-than-45-seconds-decided-2026-12-28).
DeepSeek Harness gives a call up after 60 s, the shortest limit of the three apps
([kb](kb/mcp/protocol.md#how-long-each-app-waits-for-one-call----measured-2026-12-28)), so every `tools/call`
has an answer 45 s after it reached the relay: the call's own, or `still_running` with a value
under which `browserai_wait_for_result` gets the call's own once it is there.

**One object stands for each call, and it decides which of the two goes out.** A call is open
until something is written for it. When its answer comes first, that is written. When the 45 s
come first, `still_running` is written, the work goes on, and its answer is kept under the value
when it comes. Both are decided under one lock, so a call never gets both answers and never
neither. Because the object stands round the whole call, it does not matter what the call waits
for: the page, the session's lock, a browser that is starting or closing, a record another
program holds, or a download. None of those needed a limit of its own, and none was given one.
*Added 2026-12-28, 260.15 and 260.16:* a call that waits for something BrowserAI can name says
so, beside the shared words and never in place of them: `CallInHand.WaitsFor`, which every
`still_running` answer of that call reads as it is written.

**The same call sent again joins the first**, since 2026-12-28, [his 267](DECISIONS.md#when-a-call-takes-long-and-when-a-call-is-held-back-decided-2026-12-28).
`SlowCalls` looks at every call as it comes in for one of the same connection, the same tool
and the same arguments but for `why`, compared as parsed and not as text, that had told its
caller `still_running` before this one came. It joins while that one runs, and also when that
one has ended, nobody has its result and its connection made no other call since; a
request for a result and a joined repeat are no such call. The joined call runs nothing. It
answers what the first answers with one sentence more, or `still_running` with the first
one's value after 45 seconds.

| Concern | Implemented by |
|---|---|
| The store of slow calls, one for the background and every connection to it, and the object that stands for one call | `src/BrowserAI/Proxy/SlowCalls.cs` (`SlowCalls`, owned by `SessionHost`; `CallInHand`), round every `tools/call` in `BrowserProxy.OnIncomingAsync` |
| An answer apart from the request it answers, so that it goes out now or is handed to a later request, a browser's own as the bytes it came in; and the text of `still_running` | `src/BrowserAI/Proxy/CallAnswer.cs` (`CallAnswer`, `StillRunningText`) |
| The value: 128 bits from the system's generator as 32 lowercase hexadecimal characters, made when a call becomes slow, and written nowhere but in the answer | `SlowCalls`; the names of the tool and of its one argument are `SessionToolSurface.WaitForResult` and `.CallParameter` |
| Handing a result over once: to every request waiting for it at that moment, released when one of them was still open as it was written, and otherwise an hour after it was ready, on a timer of its own | `SlowCalls`, `SessionTimes.ResultKeptFor` |
| Whether anybody can still want a call, and so whether it holds the session's countdown | `CallInHand`, through `LiveSession.DrivingScope`; asked again when its client goes, when somebody asks for the result and an hour after that |
| A value nobody knows, or no longer | `SessionErrors.NoResultUnderThatCall`, which names no value |
| A repeat that joins the first call, and what its answer says of that | `SlowCalls`, `CallerConnection.LastCall` and `.MadeACall`, `CallAnswer.ForARepeat` |
| What a call waits for, said beside `still_running` | `CallInHand.WaitsFor`, with `SessionErrors.WaitsForTheDownload` and `.WaitsForTheBrowsers` |
| The times: 60 s less 15, the 5 s more a live background gets, and the 20 s after which it counts as silent | `RelayConstants.AnswerWithin`, `.AnswerMargin`, `.AnswerGrace`, `.SilentAfter` and `.HoldBound`, from `ClientLimits.DeepSeekHarnessToolCall` |
| The time a call had waited in the relay before it was passed on, said to the background just before that call and for no other | `browserai/waited`, `RelayProtocol.Waited`, read by `RelayLink` |
| The answers the relay gives in the background's place | `src/BrowserAI/Relay/RelayEngine*.cs`, with the sentences in `RelayErrors.cs` |
| The tests | `SlowCallTests` for the background's half, `DownloadWaitTests` and `ReinstallBrowserTests` for what is waited for, `RelayTests` for the relay's |

**What a slow call holds, and for how long.** While the client that made it is there, the
session's countdown does not run out and an update waits, as for any call. A client that goes
leaves at once, whatever still runs: its connection is off the roster and its session is
nobody's, so the next conversation takes it over (`BackgroundServer.TheClientWent`,
`CallerConnection.End`). The call goes on, and one that reaches its session only after that
leaves it nobody's (`LiveSession.Claim`). From then on it holds the countdown for one hour
after somebody last asked for its result, and with nobody asking it holds nothing: the session's
ordinary countdown runs, and the browser's close at the end of it ends the call. An update
reads the same two things, the client's relay while it is there and the session's countdown.
A result that is ready and that nobody has fetched holds nothing.

**How it ends.** A slow call's row in the session's record settles when the work ends, and a
session's teardown waits for that before it closes the record (`LiveSession.Running`). A session
that is destroyed takes its results with it, but for the answer of the destroy. When the
background ends, it ends the calls that still run before it closes the sessions, and forgets
every result.

**What the relay answers when the background cannot:**

| The call | Answered | Told |
|---|---|---|
| is held, because there is no background or it has not finished its greeting | 45 s after it arrived, or up to 5 s later when the reason is still being looked up | it was not run, and why there is no background or that it is slow to start; a person is sent to end a program that has not opened its pipe only once it is 150 s old |
| came while an update was being agreed | 45 s after it arrived | it was not run |
| was running when the background ended | at once, or as above when the reason is still being looked up | BrowserAI ended during the call |
| was passed on to a background that says nothing any more | after 45 s when no probe was answered for 20 s, otherwise after 50 s | no answer came, the call may have run, and `browserai_catch_up` shows it |
| meets a recorded crash, a refused data root, a build that is not installed or an update being installed | at once, as before | as before |

The hang report stays what it was: probes every 10 s, a background called hung after 150 s of
silence, and nothing ended. What is not a call keeps its own time: the handshake and the tool
list are answered from the program itself, and a connection that sends no first message is
closed after 150 s.

**It never crosses versions.** Since 2.0.0 the background refuses a relay of any other build
(`BackgroundServer.Judge`), so the two always know the same messages. A message under
`browserai/` that a build does not know is dropped, and a call then counts from its arrival at
the background.

## The session host (Q366 b)

⚠️ **Replaced 2026-10-08 by [the background and its relays](#the-background-and-its-relays-s-a)**,
by addition: the session host and the coordinator are one process now, the front is
the relay, and every row of the table below names code that was deleted that day or
that the background took over. The section stays as the record of option c.


**Decided 2026-10-03 by the maintainer, in his words verbatim:** *"Q366 b - lets go
with a fully build option c. If the server crashes and the coordinator loses the
pipe, keep the browser around with the already running activity timeout timer
active."* The design, what was measured before it and the directions it was chosen
from are in [`internals/design/coordinator-owned-browsers`](design/coordinator-owned-browsers/README.md);
the decision of record is [its row](DECISIONS.md#the-zoom-out-of-2026-09-25-and-what-followed-it).

| Concern | Implemented by |
|---|---|
| The front: finding the host, having the coordinator start one, and relaying stdio to its pipe with no parsing | `src/BrowserAI/Program.Host.cs` (`FindTheSessionHost`, `RelayAsync`), `src/BrowserAI.Core/Coordination/SessionHostAccess.cs` |
| The host's mode: everything below the stdio, served over a pipe | `src/BrowserAI/Program.Host.cs` (`RunTheSessionHostAsync`) |
| One set of sessions, any number of connections | `src/BrowserAI/Proxy/{SessionHost, SessionHostServer, CallerConnection}.cs`, `src/BrowserAI/Protocol/PipeServerTransport.cs` |
| The host's pipe: unlimited instances, one per connection, each waited on without a thread | `src/BrowserAI.Core/Interop/NamedPipes.cs` (`CreateStreamServer`, `CreateStreamInstance`, `WaitForClient`) |
| Who drives a session: attached, refused, taken over, or being let go | `src/BrowserAI/Sessions/LiveSession.cs` (`Claim`, `DetachFrom`, `TryBeginRelease`), asked by `src/BrowserAI/Proxy/BrowserProxy.cs` on every call that names a session and by `SessionManager`'s resume, destroy and purpose |
| A connection ending: each session it drove judged, kept or let go | `src/BrowserAI/Sessions/SessionManager.cs` (`DetachAsync`, `JudgeDetachedAsync`, `OnIdleFiredAsync`, `ReleaseDetachedAsync`), and `LiveSession.WatchTheWindowWhileDetached` for a headed one |
| A child's progress going to whoever drives its session now | `SessionManager.OpenAsync`'s relay, through `CallerConnection.RelayAsync` |
| The shutdown's close in the host, the one cap every close takes | `SessionTimes.BrowserCloseCap` in `src/BrowserAI.Core/Sessions/SessionTimes.cs`, read by `LiveSession.CloseTheBrowserForShutdownAsync`. *Corrected 2026-10-04 (previously `SessionEnvironment.ShutdownCloseBudget`, set from `SessionHostProtocol.ShutdownCloseBudget`), D4.2, when the two retired with the per-path caps* |
| The coordinator's hold: the job, the start, the scan's exclusion and the stop for an update | `src/BrowserAI.Core/Coordination/SessionHostKeeper.cs` |
| `host`, answered on the coordinator's pipe thread before it is acknowledged | `src/BrowserAI.Core/Coordination/{CoordinatorPipe, CoordinatorInbox, CoordinatorProtocol}.cs` |
| The coordinator's stay while its host runs, and the stop and second scan before an apply | `src/BrowserAI.App/Coordinator.cs` (`StartMode.StartHost`, `CoordinatorLoop.Host`), wired in `src/BrowserAI.App/Program.cs` |
| The sign-in step applying nothing while the host runs, so only the loop, which closes every browser first, applies | `SignInStep.Run`'s `host` in `src/BrowserAI.App/Coordinator.cs`, handed the keeper by `src/BrowserAI.App/Program.cs` |
| A connection that calls before it lists, refused once in words true of a host that may have served its list | `BrowserProxy`'s stale-list refusal, which asks whether the proxy owns its host, and `SessionErrors.ToolListPredatesThisServer`'s `throughTheSessionHost`. ⚠️ *Corrected 2026-10-13 by addition:* `throughTheSessionHost` went on 2026-10-10 with the second sentence it chose, because every connection to the background is a relay's and the relay lists for it, which `ToolListPredatesThisServer`'s remarks record; `BrowserProxy`'s ownership question now chooses only its log line. The refusal a client meets is the relay's since the one-binary build, `RelayEngine.RefuseAStaleListAsync`, and since 127 c it is made only when the record of the list the client was last answered names another list or none, which the 127 c row of the table of the background and its relays maps |
| Every bound the host added, derived from a named setting with its reason beside it | `SessionHostAccess.ClientStartupAllowance` and `StartBound`, `SessionHostProtocol.StopBound` over `SessionTimes.BrowserCloseCap` (*corrected 2026-10-04, previously `SessionHostProtocol.ShutdownCloseBudget` and `StopBound`*), `SessionHostServer.Linger` and `LingerLook`, `LiveSession.DetachedWindowLook`, `NamedPipes.StreamBufferBytes`; `SessionHostBoundsTests` holds each to what it is derived from, two of them across binaries |

**The arms.** `SessionHostTests` drive the host in process over a fake child;
`SessionHostAccessTests` drive an installed server's search for its host with a
pipe the arm creates and a scheduler that starts nothing;
`SessionHostCoordinatorTests` drive the coordinator's half with a scripted host and
the keeper with windowless stand-ins; `SessionHostProcessTests` drive the published
slice with a real browser, a front killed the way Codex kills one, and a host whose
death takes every child and browser with it. *Added 2026-10-04:* three arms of
`CloseOrderingTests` drive the host in process too, a kept session whose idle close
is in flight meeting the next client and a client that goes during its session's
close, each waiting for the close and never cutting it short.

## Process containment and observability

| Concern | Implemented by |
|---|---|
| The job object, and starting a child inside it | `src/BrowserAI.Core/Interop/{JobObject, JobLauncher, LaunchedProcess}.cs` *(moved 2026-10-03 from `src/BrowserAI/Interop/`, so the coordinator starts the session host with the same launcher the server starts its children with; Q366 b)* |
| Low priority for BrowserAI and everything it starts -- **added 2026-12-26, [the maintainer's requirement of 2026-12-25](DECISIONS.md#browserai-and-everything-around-its-browsers-run-at-low-priority-decided-2026-12-25)** | `src/BrowserAI.Core/Interop/ProcessPriority.cs`, whose `Lower` stands right behind the installer's hooks in `src/BrowserAI/Program.cs`'s `Main` and lowers every start but a client's server in both, the disk since 2026-12-28 (*[his two answers to 246](DECISIONS.md#browserai-and-everything-around-its-browsers-run-at-low-priority-decided-2026-12-25)*); `RelayEngine.GiveWay` in `src/BrowserAI/Relay/RelayEngine.Client.cs`, which does the same for a client's server behind its first answer to `tools/list`, or `RelayConstants.FirstListBound` after its start; `JobObject.CreateKillOnCloseAtLowPriority` for every job the product makes, which `src/BrowserAI/BannedSymbols.txt` holds; `JobObject.LowerTheDiskOf`, which `JobLauncher` calls right after a start in such a job, for the Low disk priority of a browser's Node, a download and the user-agent Chromium where the BrowserAI that starts them could not lower its own; and `ProcessPriority.AtNormal`, through which `ShellInterop.HandOver` in `src/BrowserAI.App/Interop/ShellInterop.cs` gives what only opens for the person Normal in both, and `VelopackUpdateClient` in `src/BrowserAI.Core/Updates/` the updater with the hooks it runs |
| The two custom transports | `src/BrowserAI/Protocol/{DirectStdioClientTransport, ChildProcessSession, DirectStdioServerTransport, JsonLines, JsonLinesTransport, VerbatimPayload, ChildLink, ChildEnvironment}.cs` |
| stdout ownership | `src/BrowserAI/Protocol/StdioChannel.cs`, `src/BrowserAI/BannedSymbols.txt`; the input's thread and, since 2026-10-12 (78 b), the output's one `src/BrowserAI.Core/Runtime/DedicatedThread.cs` for the channel's life, whose bound is one flush's bytes |
| A thread of its own for the calls Windows offers only synchronously -- **added 2026-10-12, the maintainer's 78 b, 80 b, 81 c and 82 b** | `src/BrowserAI.Core/Runtime/DedicatedThread.cs`; the process's one file-system thread, `src/BrowserAI.Core/Runtime/FileSystemThread.cs`, whose `Here` makes every listing, creation, deletion and rename the product makes and which `src/BrowserAI/BannedSymbols.txt` bans everywhere else, and whose `ReplaceFileAsync` moves a record into place and waits out a holder of the file it replaces with the rename window's budget (*added 2026-10-13 by addition, the maintainer's 157 a*; the background's record and the session index keep loops of their own); each session store's own, in `src/BrowserAI/Storage/SessionStore.cs`, whose `SessionStoreConnection` makes every statement; and the Codex state database's read, `CodexState.TitleOfAsync` |
| stderr classification | `src/BrowserAI/Protocol/StandardErrorClassifier.cs` and its pinned reference copy |
| Logging -- one machine-wide file under a cross-process write gate | `src/BrowserAI.Core/Logging/`, `src/BrowserAI.Core/Interop/NativeFile.cs` *(the per-session file went 2026-08-26)* |
| Where files live, installed or not | `src/BrowserAI.Core/Hosting/{IAppPaths, LocalAppDataPaths, BuildVersion}.cs`, `src/BrowserAI.Core/Updates/InstallLocation.cs` |
| Playwright's own server registry, and what older versions left in it -- **added 2026-09-24, T7; changed 2026-12-21** | `src/BrowserAI/Runtime/ServerRegistryResidue.cs`, called from `Sessions/StraySweep.cs` inside the pass that holds the sweep's gate, which every start of the background runs. *Corrected 2026-12-21 (previously "`src/BrowserAI/Runtime/ServerRegistryReap.cs`, started from `Sessions/LiveSession.cs` (a destroy, an idle close, a client going away or a shutdown) and from `Sessions/StraySweep.cs` (a crashed session's browser this pass terminated), through `Interop/JobLauncher.StartDetached`"): `@playwright/mcp` 0.0.88 writes no descriptor for a browser BrowserAI starts, so the reap after a close and its detached launch went.* |
| Refusing to serve out of a root two users could share -- **both roots**, the data one and the install one, since 2026-09-15 | `src/BrowserAI.Core/Hosting/InstallRootScope.cs`, called from `Program.Main` before anything creates state, with `Updates.InstallLocation.RootAppDir` as the second argument and `null` when this process is not an install ⚠️ *Added 2026-10-10 by addition, the maintainer's 21:* and a shipping copy outside `%LocalAppData%\BrowserAI.app` is refused before either, in the words of `src/BrowserAI.Core/Hosting/StandardLocation.cs`, whose judgement the install hook (`HookRegistration`), a person's start (`App.Program`), the relay (`BackgroundFinderSettings.NotSetUp`), the background and the sweep (`InstallRootScope.Judge` with the pack id) all make |

⚠️ ***Corrected 2026-08-26 (previously "Anything attributable to a session is
written to that session's own `browserai.log` and to nothing else; the
machine-wide log keeps only what no session owns ... *Changed 2026-08-24
(previously every session record went to both)*").*** **There is no per-session
log file.** Everything it carried is on stderr, which `ProcessLog.OpenSessionLog`
already wrote to at every level, and what a session itself did is rows in
`browserai.data` -- including, since the same day, the refusals that used to reach
only that file. The console half of `OpenSessionLog` stays and gained
`IncludeScopes`, because it is the only sink left carrying `session=`. **The
machine-wide log is unchanged**: startup, updates, provisioning, the stray sweep,
the server transport, the MCP server, and the proxy refusals that have no session
directory to be written into. **It is written under a lock, not in place of
one**, and that is unchanged too: `NativeFile.TakeGate` takes an exclusive
byte-range claim one byte past any possible end of file -- so no concurrent reader
is ever refused -- and the length read, the write stamp and the bytes all happen
inside it. Write order and timestamp order therefore coincide, the file is sorted
by construction, and rotation happens exactly at the cap, not near it.

⚠️ *Corrected 2026-12-28 by addition, the maintainer's 256 a:* **a session's warnings are in
that machine-wide log, and with its `debug` on every line of it is; stderr has none of them.**
One background holds every session since 2026-10-08 and Windows starts it with no console, so
what a session wrote to stderr was read by nobody. `ProcessLog.OpenSessionLog` now makes the
session's factory over the process's own writer, at Warning, or at Debug with `debug` on, and
its `FileLoggerProvider` writes `session=` on every record itself, because the scope a lock
begins does not reach a timer or the reader of the browser server's stderr.
`src/BrowserAI.Core/Logging/SessionLogText.cs` leaves out what the session's own record does
not hold either: the path of an address, typed text, and the headers of a request, which only
upstream's words can bring.

⚠️ *Corrected 2026-12-21 by addition:* **that launch went that day.** `@playwright/mcp`
0.0.88 writes no descriptor for a browser BrowserAI starts, so there is nothing to reap after
a close; `ServerRegistryReap` and `JobLauncher.StartDetached` were deleted, and what older
versions left in the registry is removed in this process by `ServerRegistryResidue`, inside
the stray sweep's gated pass, with no launch at all
([kb](kb/playwright/tools-and-artifacts.md#every-launched-browser-leaves-a-descriptor-in-localappdatams-playwrightb-and-nothing-reaps-it----measured-2026-09-16)).
The paragraph below is the record of 2026-09-24 to 2026-12-21.

**One launch in this tree is deliberately in no job and inherits nothing**, and
it is the registry reap: `%LOCALAPPDATA%\ms-playwright\b` fills with one
descriptor per browser bind and only upstream's `serverRegistry.list()` unlinks a
dead one, so every close that really put a browser tree down starts one detached
`node` running that call and walks away. A job would kill it -- on the client-exit
path this process is gone moments later -- and inheriting anything would put a
duplicate of **our own `stdout`**, or a sibling launch's pipe ends, inside a process
that may live for minutes. `CREATE_NO_WINDOW` gives it a console nothing reads.
Nothing is awaited, nothing is throttled, and the record at event id 90 naming its
pid and creation time is the only trace
([T7](DECISIONS.md#processes-browsers-and-session-modes),
[kb](kb/playwright/tools-and-artifacts.md#a-session-close-now-starts-upstreams-own-reaper----measured-2026-09-24)).

**One unnamed, non-inheritable job per child**, carrying `KILL_ON_JOB_CLOSE` and,
since 2026-12-26, a limit on the priority class of its members, assigned at creation through `PROC_THREAD_ATTRIBUTE_JOB_LIST`, held
for the child's whole life. **Closing the handle is the only kill path** -- there
is no `Process.Kill(entireProcessTree)` anywhere in the tree, and the analyzer
refuses one.
*Corrected 2026-12-26 (previously "carrying `KILL_ON_JOB_CLOSE` and nothing else"), when the
class limit arrived:* a child inherits Below Normal from BrowserAI, and Chromium's GPU process
raises itself after its start, which the limit is the one thing that holds
([kb](kb/windows/processes.md#a-process-can-lower-itself-in-both-priorities-and-what-it-starts-inherits-them----measured-2026-12-26)).
⚠️ *Added 2026-11-18 by addition, the maintainer's 188 a:* **one launch is assigned just
after creation, and it is a packaged app's.** Windows refuses the job list for an app execution
alias, so `JobLauncher.Start` creates one suspended, with the desktop-app policy that keeps
everything it starts inside, assigns it and resumes it. The product starts no packaged app; the
suite's PowerShell gate-driver arms do, under the Microsoft Store's PowerShell
([kb](kb/windows/processes.md#a-packaged-executable-is-refused-a-job-list-and-what-it-starts-leaves-the-job-unless-the-desktop-app-policy-keeps-it----measured-2026-11-18)).

**stdout is the protocol channel and one type owns it.** Nothing anywhere in the
process may call `Console.WriteLine`, including inside a `catch`; the rule extends
to stdout's *handle*, because a dependency's type initializer counts as our code.
UTF-8, LF, no BOM.

**A child's exit code is cached as an `int` the moment it is available**, because
`Process.ExitCode` throws after `Dispose()` -- and its stderr handler is wired
before `Start()`, not after. A child that is told to end can be gone much later, so
the teardown keeps its handle until the whole tree is gone and reads the code then.

**The stderr classifier is a pinned port.** The two regexes are carried verbatim
from the launcher this project replaces, with those two lines committed beside the
C# as `StandardErrorClassifier.reference.ps1` and compared character by character
on every build, so an edit to either side is red, not a silent behaviour
change. **The classification is the log level:** Debug for the benign
`Session: <path>` line, Warning for an error-shaped one.

## The session's output directory

⚠️ **Rewritten 2026-08-26. This section described artifact routing, and artifact
routing is deleted.** What was here: *three levers, and they only work
together* -- the child's working directory, a `filename` rewritten to an absolute
path in the folder its generator prefix implied, and an answer carrying the
resolved path, the session-relative path, any rename, the session's cumulative
size and an index path -- plus an inline-image restoration, a prefix-set coverage
gate in both directions, a string validator refusing nine path shapes, and a
*never overwrite* rule built on suffixing and an in-flight reservation set.
Around 1,200 lines. **The doctrine that replaced it is one sentence: nothing
between the two servers except the session system and the reason system.**
⚠️ *Narrowed 2026-10-04 by addition, by the maintainer's 9 d, in his words
verbatim: "9 d - and add a todo to the repo to track the progress of the bug for
when to remove our checks. Also, the refusal should mention the chromium bug
link."* One thing more stands between them: `ScreenshotLimit` reads the size of a
Chromium screenshot from its image header and refuses one past 16,384 px, the
line past which Chromium repeats the image. It reads and refuses and never
rewrites or moves, and [`TODO.md`](../TODO.md) names the day it goes.

**`<session>\output\` is flat and BrowserAI adds nothing to it.** The child's
working directory *is* that folder and so is its `outputDir`, so a caller's
plain `login.png` is resolved there by upstream and written there by upstream,
under the name the caller chose. Upstream's own subdirectories appear inside it
when upstream makes them -- `traces\`, `session-<stamp>\` -- because they are
upstream's. The one path BrowserAI still chooses is the HTTP Archive's, because
it is a launch-time config value and not something a tool names, and the
choice it makes is the output root.

**Containment is upstream's file-access roots and nothing else.**
`allowUnrestrictedFileAccess` is written `false` -- explicitly, so the decision is
recorded and `browser_get_config` can read it back -- and upstream's `checkFile`
then refuses any resolved name outside `outputDir` or the working directory.
BrowserAI writes both as the same folder, so the two roots coincide instead of
overlapping, and the refusal is upstream's own sentence forwarded byte-identical:
*File access denied: `<path>` is outside allowed roots.* Measured through the
published binary against a real Chromium, both directions, by
`FileAccessRootTests`.

⚠️ **Two properties were lost with the gate and are open hazard rows, not
oversights.** A second file with a name already taken **overwrites** the first,
because nothing suffixes any more; and a reserved device name or a trailing
space or dot is stored as Windows rewrites it and is not refused. The
`init` answer tells the caller about the first. Both are in the
[hazard index](HAZARDS.md#hazard-index) with what would close them.

✅ **A third property was lost with it and is BACK since 2026-09-17, upstream's
and not ours.** *Added by way of correction; nothing above is retracted.*
The deleted answer named every artifact absolutely in a note of its own, and
what replaced it forwards the child's own bytes -- so from 2026-08-26 until this
date **every pointer in every tool result was relative to the child's working
directory**, which is a directory the reader of a tool result does not have,
because that reader is a model, not a process. That was
[upstream ask #1](../TODO.md#upstream-asks), filed 2026-08-27, granted as
[microsoft/playwright#42673](https://github.com/microsoft/playwright/pull/42673)
and adopted here as `filePaths: "absolute"` in the generated config
(`BrowserConfiguration.FilePaths`, required by `RequiredSessionOpinions`,
`PLAYWRIGHT_MCP_FILE_PATHS` refused so nothing inherited can redirect it).
**Every pointer shape was measured, before and after and end to end**, and all of
them are absolute:
[kb](kb/playwright/tools-and-artifacts.md#every-artifact-pointer-a-tool-result-carries-is-absolute----measured-2026-09-17).
**The fix is upstream's and the doctrine is unchanged** -- nothing between the two
servers except the session system and the reason system; BrowserAI writes a
config key and forwards bytes, which is why this is a correction to a consequence
and not to the sentence that caused it.

| Concern | Implemented by |
|---|---|
| Where the folders are | `src/BrowserAI.Core/Sessions/SessionLayout.cs`, `src/BrowserAI.Core/Hosting/IAppPaths.cs` |
| The child's working directory, `outputDir` and the file-access roots | `src/BrowserAI/Sessions/SessionManager.cs`, `src/BrowserAI/Runtime/{BrowserConfiguration, ChildLaunch}.cs` |
| What else is under this session's root, said in the `init`/`resume` answer | `src/BrowserAI/Sessions/SessionManager.cs` (`Beneath`) |

**`outputMaxSize` is never written, and it matters more now than it did.**
Upstream's `_enforceOutputBudget()` runs on every tool response and unlinks
oldest-first across the whole output tree, sparing only the current response's
own writes -- and a download now lives in that tree permanently and is not
sorted out of it, so it would be the first thing evicted.
`FlatOutputTests.NothingBrowserAiGeneratesCanTurnEvictionOn` holds the config
door and `ChildEnvironmentTests` holds the environment one.

## The browser tab

**Q315 a, the maintainer's words verbatim: *"Q315 a"*: a tab in whatever browser the person
uses replaces the configuration window -- built 2026-10-03, registration included, and the window is
deleted.** The coordinator
owns a `PageService`, which starts a Kestrel listener on `127.0.0.1` the first time an address is
handed out and stops it a minute after the last tab has gone. The address is
`http://127.0.0.1:<port>/<token>/?tab=<n>`: a fresh 256-bit token per listener, handed out only
through the coordinator's pipe, and the next tab number, so the newest tab can tell the older ones
to close. One gate runs before any route and answers everything it does not admit with an empty
404; no cookie is set, no CORS header is sent, and the page carries no inline script or style.
The page is server-rendered HTML, a stylesheet and one short script; the script keeps one event
stream open, replaces the page's main part with each state it is sent, and posts the action a
button names as JSON. A button names what it acts on by a name the page was given, a folder's
role or a digest of a session's directory, and never by a path. What it rests on:
[kb](kb/windows/loopback-page.md#the-products-listener-under-attack----measured-2026-10-03).
*Corrected 2026-10-10 by addition:* since 2026-10-08 (S a) the background owns the
`PageService`, the address is handed out only through the background's pipe, in its
answer to a person's `browserai/show`, and the minute after the last tab ends the
listener and not the process.

*Added 2026-10-08 by addition (T):* **two more pages.** The update page shows what holds a downloaded
update, split into hidden browser sessions, visible windows and the agents' connections, each with a
countdown the page's script counts down from a deadline in the element, and the button that asks the
background to install now; the listener reads what holds the update once a second, while a tab is connected since 2026-12-28, and sends every tab a
new state when it has changed. The changelog page shows the installed version's section of the changelog
embedded in the build, or the unreleased one for a development build, and since 2026-10-12 (56 a) a
sidebar of every release it holds, each at an address of its own, with each link into the repository
opening the file on GitHub at that release's tag (88 c, 92 b), and a file renamed since that release as
it is named today at the build's ref, from the table of renames `ChangelogPageContent.Renamed` (122 b,
*added 2026-10-12 by addition*). The toasts' **Install now** and
**Changelog** open them. *Added 2026-10-09 by addition:* the background builds the page with no feed of
its own, so the status page checks for nothing itself; its update section reads what holds the update
from the same source the update page does, says whether a downloaded update waits, and links to the
update page (`UpdatePageContent.AppendStatusSection`).

*Added 2026-10-11 by addition, the maintainer's "40-46 your recommendations":* **the page is a home
of cards with a page behind each.** The status page's address is the home, which says first what needs
the person and then what runs now; its cards lead to the conversations page, drawn as a live map of
conversations, BrowserAI and browser sessions joined by lines, or as a list in a narrow window or on a
crowded day (*in a narrow window only since 2026-10-13, when the map began to be drawn at every count*), to one session's page (*dropped 2026-10-12, its lines in the map's inspector*), to the setup of Claude Code and Codex, to storage, to this install,
and to the update and changelog pages, each beginning with a way back. The background passes the page
three facts it did not have: each session folder's size, where updates come from with the last check,
and when and how the background started. The watch that kept the update page current keeps the
conversations and sessions current as well, and the script gives the keyboard focus back to the control
that had it. The page deletes nothing. The status page's update section, `UpdatePageContent.AppendStatusSection`,
became the home's update card in `OverviewContent` and is deleted. The rows above name the code; [`internals/design/dashboard-2026-10-11`](design/dashboard-2026-10-11/README.md)
has the directions it was chosen from.

*Added 2026-10-12 by addition, the maintainer's 55 a, 69 d with b and 70 a to 75 a:* **a folder button
is a link, the listener lasts as long as the background, and the address carries no token.** While the
page is drawn with links, `PageContent.Button` draws each control with the action `open-folder` or
`open-session`, and, until 2026-12-25, each setup button that opened Windows' folder picker, as a link of the install's
scheme with the page's token in it (`PageLinks`); an installed build draws with links, its scheme named
from its pack id (`PageOpener`, `LinkScheme.NameFor`), and a build that is not installed draws the
buttons that post. A click starts `BrowserAI.exe --link "<link>"` (`LinkStart`), which asks the
background over its pipe, `browserai/link`, answered by `PageService.LinkAsync`, and opens the folder
itself. *Until 2026-12-25 it showed the picker too and sent the chosen folder back on the same
connection; both went with the setup in one project, [235](DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25).* The install and update hooks register the scheme under
`HKCU\Software\Classes` and the uninstall hook takes it back while its command starts this install's
program (`LinkSchemeStep`). `PageService.TryStopAsync` keeps the listener up while the background runs,
and `PageListenerMemoryFile` keeps the listener's port and its last tab number under the data root, so a
listener that starts again takes that port when it is free and the tabs go on numbering. `PageGate.Admit`
admits a target with no token by the cookie `PageGate.SetCookie` names, and a page opened by the token's
address is answered `303 See Other` with that cookie and the address without the token
(`PageGate.SwapsTheAddress`), so the sentence above that no cookie is set holds for every other answer.
What it rests on:
[kb](kb/windows/loopback-page.md#a-folder-link-comes-to-the-front-when-the-process-the-link-starts-opens-it----measured-2026-10-11).

*Added 2026-12-28 by addition, the maintainer's 260.7 and 260.5:* **a tab's events travel over a
WebSocket, and settings that cannot be read have a way back.** `PageService.StreamAsync` accepts one
for each tab and sends it a text message for each event; it was an event stream, of which a browser
opens six to one address. `PageGate.Admit` asks our own `Origin` of every request that carries an
`Upgrade`, since a browser holds a WebSocket to no origin itself. The page's script opens the stream
again after it ended without a word: it asks for the same address over HTTP first, and is told 426 by a
listener that takes the tab, 404 by one that does not know it, and nothing by one that is gone. On the
setup page *Reset to defaults* goes through `SettingsFollower.ResetAsync`, under the gate and the lock
of every other change there: `RegistrationSettingsFile.SetAsideAsync` renames the file that cannot be
read, and the pass that follows sets every app up by the defaults.

*Added 2026-10-12 by addition, the maintainer's 59 b, 61, 62 a, 65 a, 66 a, 67 and 57 a:* **the home
counts and measures, and says an update once.** The home is the side column of
[the decisions](DECISIONS.md#the-home-its-cpu-and-memory-and-the-after-update-notice-decided-2026-10-11):
five counts and one button where the conversations were listed, the live CPU and memory below them,
and the four cards beside (`OverviewContent`). The figures are the background's:
`BackgroundPageUsage` reads, on a thread of its own, the background itself, each relay through the
`HeldProcess` the roster takes at its connection (`RelayRoster.Processes`), and each held session's
child job (`SessionManager.Jobs`, `ChildConnection.Job`), whose CPU total `JobObject.CpuTicks` keeps
for the ended processes too and whose members `ProcessUsage.ReadMember` reads one by one after a
membership check, a browser told from its server by full image path under the browsers root.
`PageService` takes a reading every `ProcessBounds.PageUsageInterval` while a tab of the home or the
conversations page is connected, folds it into `PageUsage`, which counts each process's CPU against
the reading before, and sends those tabs a `usage` event of words and charts from `UsageContent`,
which the page's script writes into every element that names the figure in `data-usage` or
`data-usage-chart`; `UsageContent.SessionLines` writes a session's lines for the map's inspector. The
after-update notice is the record `UpdateNoticeFile` keeps under the data root, written by the start
after an update (`PageService.PrepareAsync`) and marked seen by the changelog page or the notice's
`dismiss-notice`.

## Updates

⚠️ **Since 2026-10-08 the update is the background's**, *added 2026-10-10 by
addition*: the one resident background checks the source at most every ten minutes
(D9), downloads, waits until nothing holds the update, and installs, and no other
process does any of it. `src/BrowserAI.Core/Updates/BackgroundUpdates.cs` is that
core, with `BackgroundUpdateSeams.cs`, `BackgroundUpdateLog.cs`, `UpdateCheckStamp.cs`,
`UpdateTries.cs`, the record of the last try to install since 2026-12-28,
`UpdateSource.cs` and `AfterUpdate.cs` beside it; [the background and its relays](#the-background-and-its-relays-s-a) has where it is wired. The rows
below marked *deleted 2026-10-08* name code that went that day with the per-server
pipes, the coordinator and the session host, and the three paragraphs after the table
on a server's pipe and the coordinator are the record of that design.

| Concern | Implemented by |
|---|---|
| The update lane | `src/BrowserAI.Core/Updates/{InstallLocation, UpdateFeed, UpdateConfiguration, IUpdateClient, VelopackUpdateClient, UpdateService, LiveInstances, VelopackStartup}.cs` -- *corrected 2026-10-10 by addition: `UpdateService.cs`, a server's own update lane, was deleted 2026-10-08, its budgets moved to `UpdateBudgets` and its log to `UpdateLog`, and the update lane is `BackgroundUpdates.cs` and its neighbours named above the table* |
| Packing, versioning and the resolved-set manifest | `build/{New-Release.ps1, Test-ReleaseVersion.ps1, Write-ReleaseManifest.ps1, Get-ReleaseNotes.ps1}` |
| The install's folder on the user's PATH, and a Codex project entry that names the server alone -- **added 2026-09-24, Q294 b** | `src/BrowserAI.Core/Registration/UserPath.cs` (`UserPath`, `IUserPathStore`, `RegistryUserPathStore`), called from `HookRegistration.Run` for every intent; `src/BrowserAI.Core/Interop/EnvironmentBroadcast.cs`; `RegistrationClient.ProjectCommandFor`, which the configuration window asks, and `RegistrationClient.CodexProjectNote` for the sentence after it -- *corrected 2026-10-03 (previously also "`CodexRegistration.ProjectCommandFor` and `CodexRegistryView.Classify`'s bare-name branch")*: what a bare name finds is RegisterAI's answer now, as `resolvesTo`, and RegisterAI 0.2.0 reports a PATH entry naming a folder that is gone and offers `path add` and `path remove` (Q348, Q370 a) ⚠️ *Added 2026-12-25 by addition:* the entry stays on the PATH for the project files people have, and BrowserAI writes none since that day: the project command and its note are deleted, [235](DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25) |
| The suite's installer, packed from the tree before each gate run -- **added 2026-09-24, Q287 a** | `build/New-Release.ps1 -TestPackOnly`, called by the four gate drivers under `build/InstallerLock.ps1`; the suite's half is `ReleaseLayout.TestPackMismatchAsync` and `ReleaseLayout.ShippingTwinOf` in `tests/BrowserAI.Tests/Harness/ReleaseLayout.cs` |
| Each server's pipe: `describe` answered from memory, `stop` acknowledged and then acted on -- **added 2026-09-24, Q284 a** | `src/BrowserAI.Core/Coordination/{ServerPipe, ServerPipeProtocol, ServerDescription}.cs` and `src/BrowserAI.Core/Interop/NamedPipes.cs`; the server's half is `src/BrowserAI/Proxy/{ServerActivity, ServerPipeResponder}.cs`, `BrowserProxy.HeldSessions` and `SessionManager.Held`, opened by `Program.Main` straight after the live join -- *deleted 2026-10-08 with S a: `ServerPipe`, `ServerPipeResponder` and the pipe per server went; `ServerPipeProtocol` and `ServerDescription` stay, because the page still describes the background's sessions in that shape (`BackgroundPageSessions`), and `ServerPipeProtocol.CallBound` is read by no code since* -- *corrected 2026-10-10 by addition: `ServerPipeProtocol` was deleted that day, by the maintainer's decision "9 a", and `ServerDescription` stays as the page's model, without the JSON the pipe wrote and read and without its protocol field* -- *corrected 2026-10-10 a second time by addition: `ServerActivity` and the proxy's `Activity` and `HeldSessions`, which only that pipe read, were deleted the same day under the same "9 a"; `SessionManager.Held` stays, read by the dashboard through `BackgroundPageSessions`* -- *corrected 2026-10-10 a third time by addition: `ServerDescription.States` keeps `Serving` alone, because `Starting`, `Updating` and `Stopping` had no writer once `ServerActivity` had gone and were deleted under the same "9 a"* -- *corrected 2026-10-10 a fourth time by addition, round 2 of the texts review, found by the final gate: `ServerDescription`'s `Version`, `ImagePath`, `State` and `Started` went, with `States`, because `BackgroundPageSessions` wrote them and nothing read them* |
| Asking a server: the census first, the pipe's owner checked, the whole call bounded | `src/BrowserAI.Core/Coordination/ServerPipeClient.cs` and `LiveInstances.IsMarkerHeld`, which the configuration app links as well -- *deleted 2026-10-08 with S a: `ServerPipeClient` went with the pipes it asked; `LiveInstances.IsMarkerHeld` went on 2026-10-10, by the maintainer's decision "9 a"* |
| What a server does about an update -- **added 2026-09-24, Q286 b**: calls in flight when a stop arrives are refused with a sentence, and a server started while its install's `Update.exe` runs lists its real tools, refuses every call until the updater goes and then serves -- *corrected 2026-10-03, Q296 c (previously "refuses every call, starts nothing and ends when the updater goes", implemented by `Program.ServeWhileUpdatingAsync` over `src/BrowserAI/Proxy/UpdateInProgressServer.cs`, both deleted that day)* | `BrowserProxy.RefuseCallsInFlightForAnUpdateAsync` and its door out, `Program.StopThroughThePipeAsync`, `Program.FindTheUpdater` over `BrowserProcesses.FirstRunning` and `WatchedProcess`, `BrowserProxy.RefuseCallsWhileAnUpdateInstalls` and `BrowserProxy.TheUpdateHasGone`, called from `Program.Main` and from its watch on the updater, and the two catalogue rows `SessionErrors.UpdateIsBeingInstalled` and `SessionErrors.UpdateIsStillInstalling` -- *deleted in part 2026-10-08 with S a: `Program.StopThroughThePipeAsync` and `Program.FindTheUpdater` went, and the three `BrowserProxy` members named here are called by `ErrorCatalogueTests` and by no product code since; how a call meets an update now is the relay's, in [the background and its relays](#the-background-and-its-relays-s-a)* -- *deleted 2026-10-10, by the maintainer's decision "9 a": the three `BrowserProxy` members, their door out, the wait on `WatchedProcess` and the two catalogue rows, with the `ErrorCatalogueTests` arms that drove them; `BrowserProcesses.FirstRunning` and `WatchedProcess` stay, for the relay's finder* |
| The coordinator: which process it is, and a second start handing over -- **added 2026-09-25, Q280 b and Q284 a** | `CoordinatorStart.Settle` and `CoordinatorClient` in `src/BrowserAI.Core/Coordination/CoordinatorClient.cs`, beside `{CoordinatorProtocol, CoordinatorPipe, CoordinatorInbox}.cs`; the app's half is `StartModes` in `src/BrowserAI.App/{Coordinator, Program}.cs`, and `src/BrowserAI.App/Interop/Foreground.cs`, which grants a pid the foreground. *Corrected 2026-10-04 (previously "`StartModes` and `ConfigurationWindow` ... which grants a pid the foreground and raises the window"): the window is deleted, and the raise with it.* *Added 2026-10-03:* a person's start gets a tab's address back and opens it, through `PageOpener` -- *deleted 2026-10-08 with S a: `CoordinatorStart`, `CoordinatorClient`, `CoordinatorPipe` and `Interop/Foreground.cs` went; a person's start is `PersonStart` through `BackgroundClient`, and `Coordinator.cs` keeps `StartModes.ArgumentsFor`* -- *since 2026-10-10 `CoordinatorProtocol` keeps `HandOutBound` and the three page arguments and `CoordinatorInbox` its wake, and the rest of both was deleted that day, by the maintainer's decision "9 a"* |
| The per-user logon task -- **added 2026-09-25, Q282 a** | `src/BrowserAI.Core/Registration/{SignInTask, LogonTasks}.cs` over `src/BrowserAI.Core/Interop/TaskScheduler.cs`, called from `HookRegistration.Run` for every intent and written into the installer's own log by `VelopackStartup.Mirror`; the pack id the task is named for is `InstallLocation.AppId`, and the root's key is `LiveInstances.RootKeyFor` -- *corrected 2026-10-10 by addition: the key is `RootKey.For`'s since 2026-10-08, and `LiveInstances.RootKeyFor` was deleted on 2026-10-10* |
| The sign-in step and the apply loop -- **added 2026-09-25, Q282 a and Q285 a** | `SignInStep` and `CoordinatorLoop` in `src/BrowserAI.App/Coordinator.cs`, over `IStagedUpdates` -- `VelopackUpdateClient` in the product, `NothingStaged` without a feed -- and `BrowserProcesses.HeldUnder`, which returns a `RootScan` of `HeldProcess` handles -- *deleted 2026-10-08 with S a: the task starts the background, and the background's update core decides when an update installs; `BrowserProcesses.HeldUnder` is called by no code since* -- *deleted 2026-10-10, by the maintainer's decision "9 a": `BrowserProcesses.HeldUnder`, its `RootScan`, and `IStagedUpdates` with the apply with no restart* |
| A blocked server waking the coordinator -- **added 2026-09-25, Q283 a** | `src/BrowserAI.Core/Coordination/CoordinatorWake.cs`, which `UpdateService` calls when a pass stages a package it may not apply -- *deleted 2026-10-08 with S a: no server applies or waits for an update any more, so there is nothing to wake* |
| The session host on the sessions page and in a page's install: the host, the servers that relay to it and the sessions it keeps, and an install that stops the host after the servers -- **added 2026-10-04, Q366 b** | `ServerDescription.Role` and `HeldSession`'s attachment in `src/BrowserAI.Core/Coordination/ServerDescription.cs`, filled by `SessionManager.Held` from `LiveSession.AttachedTo` and `BrowserIdleTimer.ClosesAt`, and set by the host and by a relaying server through `ServerPipeResponder.Role`; read by `CensusPageSessions.Compose` and `RelayEntry`, shown by `PageContent.StateOf`; the install's stop is `PageService.SessionHost`, the coordinator's `SessionHostKeeper` -- *corrected 2026-10-10 by addition: the session host and the servers that relayed to it went 2026-10-08; the page's sessions are the background's, from memory, through `BackgroundPageSessions`, and `ServerPipeResponder` and `SessionHostKeeper` are deleted* |
| The session host in the apply: left out of the scan, closed before the apply, and a second scan after -- **added 2026-10-03, Q366 b** | `CoordinatorLoop.Host` in `src/BrowserAI.App/Coordinator.cs`, over `SessionHostKeeper.LeaveOutMine` and `SessionHostKeeper.StopForUpdate` in `src/BrowserAI.Core/Coordination/SessionHostKeeper.cs`; see [the session host](#the-session-host-q366-b) -- *deleted 2026-10-08 with S a, with the coordinator's loop and `SessionHostKeeper`* |
| What holds a downloaded update, at one moment -- **added 2026-10-08, H1** | `UpdateHoldSnapshot`, `HoldingSession`, `HoldingRelay` and `RelayReconnect` in `src/BrowserAI.Core/Updates/UpdateHolds.cs`, with `UpdateHoldSnapshot.WaitAt`, which reads the wait off it; the background implements `IUpdateHolds`, the one seam the toast and the update page read -- *added 2026-12-28 by addition: `UpdateHoldSnapshot.InTheWay`, a program that keeps the program folder from being replaced and when BrowserAI looks again; and `Older` went the same day, because no older version is offered any more ([265](DECISIONS.md#choices-made-in-the-repairs-before-210-2026-12-28))* |
| The look before an update closes anything -- **added 2026-12-28, question 260** | `InstallFolderLook` in `src/BrowserAI.Core/Updates/InstallFolderLook.cs`, on the file-system thread, over `src/BrowserAI.Core/Interop/FileUsers.cs`: every file and folder of `current\`, and a program that is not under the install root or the data root is in the way. `BackgroundUpdates.Evaluate` asks it once nothing holds the update, before the relays are asked, and `InstallNowAsync` before it closes anything; while a program is in the way nothing ends and no try is counted, and it is asked again after `UpdateBudgets.InstallFolderLookAgain` |
| The update toasts -- **added 2026-10-08, T** | `src/BrowserAI.Core/Updates/UpdateToastContent.cs` (the four toasts' XML, the countdown's bound values and the arguments each click carries back), `UpdateToasts.cs` (raising each one, the countdown once a second through `IToastSurface.UpdateAsync`, and the person's wait remembered by `UpdateToastMemoryFile`), `WindowsToastSurface.cs` (the surface that reaches Windows, on a thread of its own) over `src/BrowserAI.Core/Interop/Toasts.cs`, and `ToastActivation.cs`: `ToastActivatorRegistration`, which the install, update and uninstall hooks call, and `ToastActivation`, the mode a click starts. `IUpdateToasts` is what the background and the after-update start call. ⚠️ *Added 2026-10-10 by addition, from the afternoon's on-screen check:* no line of a toast ends inside a command, a version or a title. The reconnect line names the command first and passes over a form that would split a title (`UpdateToastContent.Reconnects`, counting lines at `DescriptionLineCharacters` broken where the banner breaks, `LineStartsAt`), and an older version said so on the second line until 2026-12-28. ⚠️ *Added 2026-10-11 by addition, 49 b:* the update core raises the ready toast only from a look that finds the update waiting (`BackgroundUpdates.Evaluate`, `RaiseReadyOnce`), and the installing toast, with no banner, only for an update it raised the ready toast for (`RaiseInstallingIfItWaited`, `UpdateToasts.Installing`); and by 52 b it hands what each ended relay's client needs to the after-update start, whose installed toast says it (`KeepWhatTheRelaysNeed`, `IUpdateToasts.EndingAsync`, `UpdateToastMemoryFile`'s `update-toast-reconnects.txt`, `UpdateToastContent.Installed`) |
| The dashboard's update and changelog pages -- **added 2026-10-08, T** | `src/BrowserAI.App/Page/{UpdatePageContent, ChangelogPageContent, ShippedChangelog}.cs`, routed by `PageService` and named by `PageNames`; the changelog is `CHANGELOG.md`, embedded in the executable by `BrowserAI.App.csproj`; the toast activator reaches them through `StartModes` with `--update` and `--changelog`, and the pipe's `update` and `changelog` verbs in `CoordinatorProtocol` -- *corrected 2026-10-10 by addition: since 2026-10-08 a page is asked for through the background's `browserai/show` with the page's name (`BackgroundPipe.Show`, `PersonStart.ShowAsync`), and `CoordinatorProtocol`'s `update` and `changelog` verbs are read by no code outside that file* -- *those verbs were deleted later the same day, and `CoordinatorProtocol`'s `--update` and `--changelog` arguments stay* |

**The pipe is named after the live marker, so the census entry is the address --
2026-09-24.** `\\.\pipe\BrowserAI-<pid>-<guid>` for the marker
`<pid>-<guid>.live`: whoever can list the markers can reach every server, and a
marker nobody holds names a pipe nobody serves. One instance, one thread, one
request per connection, a length-prefixed answer, no checksum -- a pipe carries a
snapshot the server built in its own memory, and there is no in-place rewrite
for a reader to catch half done. The DACL admits the current user and nobody
else, `PIPE_REJECT_REMOTE_CLIENTS` refuses other machines, and
`FILE_FLAG_FIRST_PIPE_INSTANCE` refuses a name somebody else created first.
`stop` is `Program.RequestStop`, the same cancellation a client leaving fires, so
there is one graceful path and not two. What each number rests on:
[kb](kb/windows/processes.md#a-per-server-named-pipe-answers-from-memory-and-cannot-tear----measured-2026-09-24).

⚠️ *Corrected 2026-10-03 by addition (previously "One instance, one thread, one
request per connection" in the paragraph above).* A server's pipe serves its
connections in parallel since Q297 b, and the coordinator's since Q368 a: the
listening thread makes the next instance before it hands the connected one to a
thread of its own, so one caller that never finishes holds one instance and one
thread and nobody else's. Every instance is created with
`PIPE_UNLIMITED_INSTANCES`, which is 255 by value and no ceiling by meaning,
measured to 2,000 callers held at once
([kb](kb/windows/processes.md#a-pipe-created-with-pipe_unlimited_instances-holds-more-than-255-callers----measured-2026-10-03)),
and `FILE_FLAG_FIRST_PIPE_INSTANCE` is what keeps a second server, or a second
coordinator, off a name. `ServerPipe` is the one loop for both.

**The coordinator is the configuration app holding one pipe, and holding it is the
whole of being the coordinator -- 2026-09-25.** `\\.\pipe\BrowserAI-Coordinator-<key>`,
where the key is `LiveInstances.RootKeyFor` of the install root -- the key the census
gate and the logon task's name end in too, so one install has one coordinator and two
roots of one pack id have two. Every start of `BrowserAI.exe` that is not a hook or a
report settles it first: it creates the pipe, or it connects, learns the holder's pid,
grants it the foreground when a person made the start, hands over `show` or `recheck`
and exits. *Added 2026-10-03:* `show`, and `sessions` from `--sessions`, are answered with
the address of a new tab, which the start the person made opens. A hidden start -- `--sign-in` from the logon task at sign-in, `--coordinate`
from a blocked server through the same task -- runs the sign-in step once, or the apply
loop until nothing is staged. The loop holds a handle on every process under the
install root and waits on those handles and its own pipe, with no timer, and applies
only on a pass whose scan finds nothing. *Corrected 2026-10-03 by addition:* the page's
minute after its last tab (Q336 a) is the one timer, and it wakes the loop through the inbox. What each number rests on:
[kb](kb/windows/processes.md#the-task-scheduler-from-a-nativeaot-process-through-com----measured-2026-09-24).

Per-user to `%LocalAppData%`, never `--msi`. ⚠️ **`--shortcuts StartMenuRoot`
since 2026-09-15** *(previously `None`, "this is a background stdio server that a
human never launches")* -- true of the only binary there was, false of the one
`--mainExe` now names. `SetAutoApplyOnStartup(false)` is the **first line** of
both `Main`s, before logging; in the configuration app that call also serves the
installer's four hooks, and in the server it deliberately serves none.
*Corrected 2026-10-10 by addition:* one `Main` since D7 a, 2026-10-08, and it serves
the four hooks before anything else, through `VelopackStartup.RunAndServeLifecycleHooksAsync`,
which carries `SetAutoApplyOnStartup(false)`.
⚠️ **`--mainExe BrowserAI.exe` names the CONFIGURATION APP** *(previously the
server, under the same file name)*, and registration names
`current\BrowserAI.Server.exe` -- composed from the app's own directory, checked
for the console subsystem, and never the execution stub beside `current\`.
⚠️ *Corrected 2026-10-08 by addition, D7 a:* `--mainExe BrowserAI.exe` names the
one executable, its one `Main` serves the hooks first whatever the arguments, and
registration names `current\BrowserAI.exe --mcp`, checked for the WINDOWS
subsystem (`RegistrationTarget`), and still never the execution stub beside
`current\`. An entry naming the retired `BrowserAI.Server.exe` is ours and names
a different file, so RegisterAI replaces it at the next install or update hook.

**The channel reaches Velopack through `UpdateOptions.ExplicitChannel` and nowhere
else.** `UpdateFeed.Create` *refuses* the three shapes that 404 silently: a base
URL that already ends in the channel, an empty channel, and a channel that is not
lower-case.

**Two roots, siblings, and neither is inside the other -- 2026-09-15.** The
**install** root is `%LocalAppData%\BrowserAI.app`, chosen by Velopack from the
pack id and moved only by `Setup.exe --installto`; the **data** root is the
constant `%LocalAppData%\BrowserAI`, moved only by `BROWSERAI_ROOT`. ⚠️ *Added
2026-10-10 by addition, the maintainer's 21:* neither moves for the shipping install
since that day. A shipping copy outside `%LocalAppData%\BrowserAI.app` sets nothing up,
and the shipping install reads no `BROWSERAI_ROOT` (`Hosting/StandardLocation.cs`); the
suite's test pack keeps both levers. ⚠️
*Corrected 2026-09-15 (previously "**An installed process takes its root from
`VelopackLocator.Current.RootAppDir`** through `InstallLocation` -- never
`AppContext.BaseDirectory`, and never arithmetic on `%LocalAppData%`, which is a
coincidence that stops holding the moment `Setup.exe --installto` is used").*
That reasoning was sound and its conclusion was upside down: locating the data
beside the binary guaranteed it would be found, and guaranteed it was inside the
one directory the installer destroys. `Setup.exe` renames a non-empty install
root aside and **deletes** it -- which is what a repair or overwrite install *is* --
and uninstall empties it, so every browser, the session index and the log went
with either event. `InstallLocation` no longer feeds `LocalAppDataPaths` at all;
never `AppContext.BaseDirectory`, and never the image path, which moves with
`--installto` and with the portable zip.

**The browsers are outside the install root now, so `force_stop_package` no
longer reaches them -- and nothing was lost by that.** It killed them by image
path before, bypassing our teardown entirely; what takes them down now is the
event that always did the real work: BrowserAI's own death closes the last handle
to its job object, and `KILL_ON_JOB_CLOSE` terminates every process in it. The
job is unnamed and its handle is not inheritable, so ours is the only handle
there is -- `JobContainmentTests.AChildInheritsThisLaunchsPipesAndNoOtherInheritableHandle`
and `BrowserContainmentTests` hold that, every browser process is asserted to be
inside the job with zero escapees, and
`JobContainmentTests.ADescendantTreeIsContainedAndNothingSurvivesTheLauncher`
waits for every recorded pid to be gone after the launcher dies. An apply still
kills the BrowserAI processes under the install root; their browsers go with them
through the job, not through the installer.

**The one thing still keyed to the install root is the live-instance census**,
and it is not data: `LiveInstances` asks *is any other process running out of
this install?*, which is exactly the set `force_stop_package` terminates by image
path. `Program` hands it `InstallLocation.RootAppDir` and hands the stray sweep
the data root, in one expression, so the split is visible at the seam and is not
a fact about a file.

**Uninstall asks about the data root and keeps it by default.** The
`--veloapp-uninstall` hook runs *before* Velopack empties the install root: it
names the directory and its size, `No` is the default, and a `--silent`
uninstall -- which is what `QuietUninstallString` and every scripted uninstall use
-- keeps without asking. Silence is read off `Update.exe`'s own command line,
because Velopack passes a hook neither a flag nor an environment variable for it.
An upgrade never asks and never touches it.

**The apply is gated on being the last instance.** Every run takes a held
`<install root>\live\<pid>-<guid>.live` handle at startup, keyed on the same
canonicalisation sessions use; the installer kills every process under the install
root after each hook returns, so an apply that cannot prove solitude must not
happen. *The install root is load-bearing in that sentence since 2026-09-15: it is
the root whose processes are killed, and an uninstalled BrowserAI -- which has no
install root -- announces itself under its data root instead.* Then `Update.exe apply --silent --norestart --waitPid <ownPid>` and an
ordinary shutdown -- never `Environment.Exit`.

**The census is three-valued and the updater collapses it, which is the point.**
`LiveInstances.Census` answers `Alone`, `NotAlone(n)` or `Undetermined(why)`, and
the third one carries the path, mutex name or exception that stopped it, so a
tool that *repairs* on the strength of it has something to act on. `AmIAlone` is
one expression over that with exactly one `true` arm, and `UpdateService` still
calls only `AmIAlone` -- so an undetermined census is treated precisely as *not
alone* was and is: stage, do not apply.

**A marker is stale only when it is not held, and the reclaim runs where it will
actually happen.** Until 2026-08-20 the only code that removed a dead marker was
the census itself, reached only after an update had been found *and* downloaded;
755 unheld files had accumulated in two days. `ReclaimStaleMarkers` now takes the
same per-root gate at **zero timeout** -- one process reclaims, the rest move on --
and runs from the stray sweep and from startup on a background thread. It is
deliberately *not* inside `Join`'s hold: that hold is on the startup path with
every process on the machine queueing behind it, and a join that times out makes
this process invisible to a peer's census.

⚠️ *Corrected 2026-10-10 by addition:* the paragraph that begins **The one thing still
keyed to the install root** and the three above are the record of the census and the
apply gate. The gate went with `UpdateService` on 2026-10-08, and the background's update
core decides when an update installs; the census, its join, its answers and the
reclaim's run from startup were deleted on 2026-10-10, by the maintainer's decision
*"9 a"*. What is left is `LiveInstances.ReclaimStaleMarkersAsync`, which the stray sweep runs
under the install root, at zero timeout, for the markers builds before 2026-10-08 left.

**Three download timers, off the message loop:** 30 minutes absolute, a 60-second
stall reset on every progress callback, and a 45-minute tripwire deliberately
outside the other two combined.

## The build and the toolchain

Component choices, the SDK deviations, the build-configuration requirements and
where the version comes from are in [`STACK.md`](STACK.md). The short form:

- **NativeAOT, self-contained, win-x64.** Analyzers and `.editorconfig` at error
  severity; a severity is never weakened to make code pass.
- **Every dependency floats to latest at build time and is frozen into the
  artifact.** Version numbers in the documentation are provenance stamps, not
  targets -- the build does not read them.
- **A release takes only the latest of every dependency, checked the day it is cut**
  -- *added 2026-10-10, the maintainer's rule*. `build/New-Release.ps1` runs
  `build/Test-DriftCheck.ps1` before anything else and refuses a release while
  `drift-check.json` was not taken that day or any of its rows, the vendored SQLite
  row included, records a drift; a test pack does not read it.
- **Versions come from git tags** via MinVer, product project only. A version
  derived from no tag fails the build with the remedy in the message, and nothing
  reads `AssemblyVersion`.
- **The MCP SDK is deviated from in nine specific places**, each recorded in
  `STACK.md` with what it costs and what would make it unnecessary.
- **Every number the product tunes has a row in [the numbers index](kb/numbers.md)**
  -- *added 2026-10-09, F3*. Every duration is declared in one of six named classes:
  `SessionTimes` and `ProcessBounds`, `ClientLimits` and `WordingTimes` at the root of
  `src/BrowserAI.Core/`, `UpdateBudgets` in its `Updates/`, and `RelayConstants` in
  `src/BrowserAI/Relay/`. The member that reads a number keeps its name and takes its
  value from the named class, so its remarks still say why the value is what it is.
  Sizes, counts and lengths stay with their owners and have rows too.

## The suite

[`TESTING.md`](TESTING.md) is the argument for the suite's shape -- why it is not
severable from the float, the five cadence layers, why the harness is ours, and
the two gates. What implements it:

| Layer | Implemented by |
|---|---|
| The raw protocol client -- the oracle for everything that talks to a real child | `tests/BrowserAI.Tests/Harness/RawStdioClient.cs` |
| The published-slice rig | `tests/BrowserAI.Tests/Harness/{PublishedSlice, SliceRun, ProcessCommandLine, BrowserAiPaths}.cs` |
| The in-process harness and the scriptable fake child | `tests/BrowserAI.Tests/Harness/{McpTestHarness, FakePlaywrightChild, PipeDuplex, PipeClientTransport, FrameChannel, RawPipeClient, RigSessionEnvironment}.cs` |
| Session-level oracles | `tests/BrowserAI.Tests/Harness/{SessionRun, UpstreamSurface}.cs` |
| Out-of-process probes | `tests/BrowserAI.TestProbe/` |
| The clock the suite advances by hand, so a timer the product arms on its clock is asserted on in steps an arm takes. ⚠️ *Corrected 2026-10-14 (previously "so the one timer in the product is asserted on and never raced")*, the maintainer's 170 a: the update core and its toasts, the relay, the page, the provisioner and a kept window's look arm timers on the clock they are handed as well as the idle countdown, and code under test arms them on threads of its own, so a step can meet an arming, as one did in the gate at `e092de31`: a step the relay's arm took while its relay armed a timer put that timer a whole step late. The relay's rig steps only while its relay is settled, and a step of the clock no longer throws when a timer it chose is disarmed before the move, moves the clock back to a due it had already passed, or loses a re-arm made after its choice | `tests/BrowserAI.Tests/Harness/ManualClock.cs`, `tests/BrowserAI.Tests/ManualClockTests.cs`, `tests/BrowserAI.Tests/Harness/RelayRig.cs` (`StepAsync`), `src/BrowserAI/Sessions/SessionEnvironment.cs` (`Clock`) |
| How wide the suite runs, and the design point run for real: 100 concurrent BrowserAI processes | `tests/BrowserAI.Tests/{SuiteParallelism, SaturationTests}.cs` |
| The capability gate that makes a degraded run visible | `tests/BrowserAI.Tests/Harness/SuiteEnvironment.cs`, `tests/BrowserAI.Tests/SuiteCoverageTests.cs` |
| Whether this machine could have seen a browser take the foreground at all -- read, reported in the coverage block, never repaired | `tests/BrowserAI.Tests/Harness/ForegroundLock.cs`, `tests/BrowserAI.Tests/ForegroundLockTests.cs` |
| The upstream-review gate | `upstream-snapshots/`, `build/upstream-snapshots.mjs`, `build/Update-UpstreamSnapshots.ps1`, `build/UpstreamSnapshots.targets`, `tests/BrowserAI.Tests/{UpstreamSnapshotTests, UpstreamReviewTests, ReVerificationIndexTests, ResolvedVersions}.cs` |
| The documents themselves | `tests/BrowserAI.Tests/{DocumentationLinkTests, HazardIndexTests, ChangelogTests, BuildConfigurationTests}.cs` |
| The numbers index against the code, both ways, and the scan that refuses a literal duration outside the named classes -- **added 2026-10-09, F3** | `tests/BrowserAI.Tests/NumbersIndexTests.cs`, over [`internals/kb/numbers.md`](kb/numbers.md) |
| The two scratch roots and their reclaim, owner-checked over the one every checkout shares -- **added 2026-10-10, 5 a** | `tests/BrowserAI.Tests/Harness/{ScratchRoot, ScratchDirectory, SpawnRecord}.cs`, `tests/BrowserAI.Tests/ScratchReclaimTests.cs` -- *added 2026-10-10 by addition, round 2 of the texts review: a folder that went in part is `ScratchReclaim[2]`, `ScratchReclaimAnnouncement.DeletedPart`* |

**The raw client is mandatory, not a nicety.** With both SDK transports replaced,
an `McpClient` would be testing the code under test using the code under test.
`RawStdioClient` shares no protocol type with the product.

**The harness has two pipe hops where the SDK's fixture has one**, because a proxy
is a server on one side and a client on the other, and the double never touches
the SDK -- so anything the caller sees differently is the proxy's doing. Its
`DisposeAsync` **asserts** that it left no pipe and no task alive.

**Byte-identity is checked with a second reader.** `Harness/JsonSpan.cs` is a
token-offset reader written for the tests, because a byte comparison whose two
spans were both sliced by the product agrees with an off-by-one in the product.

**A run that proves less says so.** Every capability the suite can lack -- the
published slice, the repository payload, a provisioned Chromium, a provisioned
Firefox, a packed `.nupkg`, an MCP client on the machine -- routes through one
gate, and the run ends with a block naming each `PRESENT` / `ABSENT` / `PARTIAL`
and every test that took a degraded path. `BROWSERAI_RELEASE_RUN=1` turns every
such skip into a failure. This exists because the four numbers in a run summary
were once character-identical between a run that launched a real browser and one
that could not.

**And since 2026-08-19 a controlled environment declares *which* it expects to
lack**, because *loud* is not *noticed*. The gate above made an absence visible;
nothing pinned the set, so a fifth capability going absent read exactly like the
four that are absent by design -- green run, one more `ABSENT` line, a handful of
tests skipping instead of running. `BROWSERAI_EXPECTED_ABSENT` names what an
environment expects to lack, and an absence it does not name fails the build -- as
does a name in it that turns out to be `PRESENT`, since a declaration wider than
the truth is standing permission for that capability to disappear later. An unset
variable declares nothing, so a developer machine, whose provisioned set is a fact
about somebody's disk, behaves exactly as before.

⚠️ **Corrected 2026-08-20 (previously "`BROWSERAI_EXPECTED_ABSENT` on the
workflow's test step names what CI expects to lack"): nothing sets it now, so the
mechanism is intact and inert.** Hosted CI was its only consumer and was removed
that day at the maintainer's decision; the third arm that read the workflow file
went with it, because a re-pointed version could have no positive control. What
this leaves unverified, and what has to come back with CI, is
[`TODO.md`](../TODO.md#continuous-integration).
