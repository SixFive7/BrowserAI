<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# How BrowserAI works

This page explains how the program is put together and where in the code each part is, for somebody who is going to change it.

Why something was chosen is in [the decisions](decisions/README.md). What BrowserAI may do and what it leaves to Playwright is in [the scope](scope.md). Every time and size it is tuned with is in [the numbers](facts/numbers.md).

- [Five ideas that explain most of the code](#five-ideas-that-explain-most-of-the-code)
- [The processes](#the-processes)
- [The projects and their folders](#the-projects-and-their-folders)
- [How the processes find each other](#how-the-processes-find-each-other)
- [The tool list](#the-tool-list)
- [The life of a tool call](#the-life-of-a-tool-call)
- [The life of a session](#the-life-of-a-session)
- [The browsers](#the-browsers)
- [The page](#the-page)
- [Install, update and set-up in the AI apps](#install-update-and-set-up-in-the-ai-apps)
- [Who ends which process](#who-ends-which-process)
- [Which thread does what](#which-thread-does-what)
- [Where state lives](#where-state-lives)
- [Where the MCP library is gone around](#where-the-mcp-library-is-gone-around)
- [You want to change something](#you-want-to-change-something)

## Five ideas that explain most of the code

- **It is a proxy.** Playwright's own MCP server drives the browser. BrowserAI starts one for each session, passes calls to it and hands its answers back byte for byte.
- **A session is its folder.** No central store has to agree with it. Whoever holds the session's lock file open owns the session, and Windows closes that file however its owner dies.
- **The AI app's process is thin.** An app may start and stop it at any moment. All that must live on is in the background, which no app starts or stops.
- **A failure is told.** the browser server can report success and carry an error inside the answer. BrowserAI reads that, records the call as failed and passes the error on. A refusal of its own says what to do next.
- **No worker thread waits.** Every wait is asynchronous, and the build refuses the calls that are not. What Windows or SQLite offers only as a call that waits runs on a thread of its own.

## The processes

There is one program, `BrowserAI.exe`. Its arguments decide what a start does. `Main` is in `src/BrowserAI/Program.cs`.

| Start | Started by | What it does | Ends |
|---|---|---|---|
| `--mcp` | An AI app, for each connection it makes | The **relay**: speaks MCP over standard input and output and passes calls to the background | When the app closes its standard input or is gone, or for an update |
| `--background` | The Task Scheduler: at sign-in, or when another start of BrowserAI runs the task | The **background**: holds the sessions, serves the page, installs updates | At sign-out, for an update, for an uninstall, or when the task is ended |
| none, or `--sessions`, `--update`, `--changelog` | A person, a clicked notification, or the installer when it is done | Asks the background for the page's address and opens it. When there is none, an installed BrowserAI starts it first. A start that gets no page says in a box what is the matter and what to do (`WhyNoPage`): for a copy that is not installed, [how to start its background](getting-started.md#start-what-you-built) | At once, or when its box is closed |
| `--link` | The person's browser, for a `browserai:` link on the page | Opens a session's folder, or says in a box that Windows did not | At once, or when its box is closed |
| `--after-update` | Velopack, when it has replaced the program | Tells the person and starts the new background | Once the background has started and the person is told. While the Task Scheduler starts none, it asks for ten minutes |
| `--veloapp-install` and its kin | Velopack | The hooks of an install, an update and an uninstall | At once |
| `--report`, `--sweep` | A test or a builder | Writes what the program knows of its set-up to a file; makes one pass of [the stray sweep](#browsers-that-lost-their-owner) | At once |

Other arguments go with these:

- `--data-root`, `--update-source` and `--app-home` say where the data, the updates and the settings of the AI apps are. The installer's hooks write them down. In the sign-in task of an older test install the last one is called `--harness-home`, and it is read the same way.
- `--started-by` comes from the sign-in task and says who asked for the start.
- `-ToastActivated` and `-Embedding` come from Windows, after a click on a notification.
- `--pipe` and `--write-address` are for tests: a pipe of their own, and a file that gets the page's address in place of a tab.
- `--sign-in`, `--coordinate` and `--start-host` come from the sign-in task of version 1.1.0 or older, and mean the same as `--background`.

```mermaid
flowchart LR
    app["AI app"]
    person["the person's browser"]
    task["Task Scheduler"]
    subgraph one ["BrowserAI.exe"]
        relay["relay<br>--mcp"]
        back["background<br>--background"]
    end
    subgraph job ["one job object for each session"]
        node["node.exe<br>@playwright/mcp"]
        browser["Chromium or Firefox"]
    end
    app -->|standard input and output| relay
    relay -->|named pipe| back
    task -->|starts| back
    person -->|127.0.0.1| back
    back -->|standard input and output| node
    node --> browser
```

**Only the Task Scheduler starts a background.** An app may end everything that its MCP server has started when it closes that server. A background that a relay had started would then go too, with every session in it. So a relay that finds none holds the call, says so when the wait is over, and never starts one.

Every start but a relay and an installer's hook lowers its processor and disk priority at once, and a relay follows when it has answered the tool list (`ProcessPriority`). What is handed over to the person, such as opening a page, is started at normal priority.

## The projects and their folders

| Folder | What is in it |
|---|---|
| **`src/BrowserAI`** | The program |
| `src/BrowserAI/Relay` | The relay: `RelayEngine`, how it finds the background, what it answers by itself |
| `src/BrowserAI/Background` | The background's side of the pipe, and what it tells the page and the updates about sessions and relays |
| `src/BrowserAI/Proxy` | A tool call inside the background: `BrowserProxy`, slow calls, the connection to the browser server |
| `src/BrowserAI/Protocol` | The transports: the browser server, the pipe, standard input and output, and the raw bytes of an answer |
| `src/BrowserAI/Sessions` | Sessions, BrowserAI's own tools, the verdict on each tool, every refusal |
| `src/BrowserAI/Storage` | The session's two files, and SQLite |
| `src/BrowserAI/Runtime` | The payload, the browsers and their download, the configuration of the browser server |
| `src/BrowserAI/Clients` | Reads the name of a conversation from the AI app's own files |
| `src/BrowserAI/Interop` | Calls into Windows that only the program needs |
| **`src/BrowserAI.Core`** | What the program and the page share |
| `src/BrowserAI.Core/Background` | The pipe's name, the background's record, asking and stopping a background |
| `src/BrowserAI.Core/Hosting` | The two root folders and who may use them, the version |
| `src/BrowserAI.Core/Registration` | Set-up in the AI apps, the task, the user's `PATH`, the installer's hooks |
| `src/BrowserAI.Core/Updates` | Checking, holding and installing an update, and the notifications |
| `src/BrowserAI.Core/Interop`, `Logging`, `Runtime`, `Sessions`, `Proxy`, `Protocol` | Job objects, processes and pipes; the log; the file-system thread and the one recursive delete; a session's file names and mutex, and the switch for an agent's own code; the names of the known AI apps; the reading of JSON that somebody else wrote |
| **`src/BrowserAI.Page`** | A library linked into the program: the page, and a person's start in `Start` |
| **`tests/BrowserAI.Tests`** | The suite. `Harness` holds its stand-ins for an app, a browser server and an installer |
| **`tests/BrowserAI.TestProbe`** | A small program that some tests start as another process |
| `build` | What every build of the program takes in: `Version.targets`, `Sqlite.targets`, `UpstreamSnapshots.targets` |
| `build/payload` | The scripts that make the payload and compare Playwright with what was reviewed. You start `Build-Payload.ps1` yourself |
| `build/test` | The two ordinary gates and the quick check, which you start yourself, and what they call |
| `build/release` | The scripts for a release |
| `build/pictures` | What takes [the pictures of the page](../assets/README.md): `build/pictures/render.ps1` with `build/pictures/Render.cs`, `build/pictures/shoot.js`, `palette.py` |
| `payload` | Node, `@playwright/mcp` and RegisterAI as they ship. Built, and not in Git |
| `upstream` | What BrowserAI takes from others. `check.json`: the last look for something newer. `upstream-review.json`: the versions that were read. `payload`: what the payload was made from. `snapshots`: what the Playwright that ships says of itself, its tools, its options and its browser versions |
| `third-party/sqlite` | SQLite's source, compiled into the program by `build/Sqlite.targets` |

`Interop`, `Runtime`, `Sessions` and `Storage` under `src/BrowserAI` each have an `AGENTS.md` with rules of their own, which hold for the folders of the same name in the other projects too. Read it before you change a file there.

Every call into Windows is a hand-written `[LibraryImport]` declaration in one of the three `Interop` folders. The layouts are checked against Microsoft's own metadata in `InteropLayoutTests`.

## How the processes find each other

**The pipe's name follows from the two root folders.** `BackgroundPipe.NameFor` makes `\\.\pipe\BrowserAI-Background-<key>-<key>` from the install root and the data root. So there is one background for each pair of the two, and a test install has its own beside yours. The pipe is open to its own user only. A name can be taken by another account first, so whoever connects looks at the owner before it sends anything (`NamedPipes.OpenClient`, `ObjectOwner`); the locks and the sign-in task are looked at the same way.

**The first background wins.** It creates the pipe before anything else. A second one is refused that name by Windows, logs it and exits. It never takes a session from the first.

**The first message on a connection says what it is for** (`BackgroundServer`):

| First message | From | Answer |
|---|---|---|
| `browserai/hello` | A relay, with its build, data root, client and conversation | The connection carries MCP from then on |
| `browserai/show` | A person's start | The page's address |
| `browserai/alive` | A person's start whose page is slow to come | That the background answers |
| `browserai/link` | A clicked folder link | The folder to open, or a refusal |
| `browserai/stop` | An uninstall | The background ends |

A relay of another build or another data root is refused, and so is any relay while an update installs or the background stops. Our own messages between relay and background start with `browserai/` (`RelayProtocol`). `RelayLink` takes them out on the background's side before the MCP library sees the stream.

**The background's record says why there is no background.** `BackgroundRecord` writes `background\<pipe name>.json` in the data root when a background starts and when it ends cleanly. While another program holds that file at the start, the background serves and goes on trying (`BackgroundEnding`). Each change is made under the record's lock. A background that does not get it in time writes its start all the same and looks once more later; a relay then writes nothing. A relay whose pipe closes looks at once, because only one that was connected can read from Windows when the background ended and with what code, and it writes both into the record. A relay that finds no pipe reads the record, and `BackgroundFinder.ExplainAsync` tells a crash from a sign-out, an update, a refused root folder and a task that is disabled or missing. It asks the person to end a background without a pipe only after it looked for the pipe itself and found none. A pipe that is there is a slow background's, and the agent is told to call again. So it is for some minutes after an update, while BrowserAI still asks for the next background.

**Two root folders** (`StandardLocation`, `LocalAppDataPaths`). The program is installed in `%LocalAppData%\BrowserAI.app` and keeps its data in `%LocalAppData%\BrowserAI`. The shipping install accepts no other place. A test install and a developer's build are handed theirs with `--data-root`. `InstallRootScope` refuses a root that two Windows users could share, because the second user's background would find the pipe's name taken.

**Settings are arguments.** The installer's hooks read the `BROWSERAI_` variables once (`InstallerSettings`) and write them as arguments into the task and into each AI app's entry. No running process reads one, because a process that the Task Scheduler starts never sees the installer's environment.

## The tool list

The build compiles Playwright's own list, `upstream/snapshots/tools-list.json`, into the program. A relay answers `tools/list` from it at once, without a background and without a browser server. `SessionToolSurface.Rewrite` makes what the agent sees:

1. It leaves out every tool that [`tool-verdicts.json`](../tool-verdicts.json) does not allow. That file has a verdict for each of Playwright's tools, and a tool without one is refused.
2. It adds the arguments `session` and `why` to each tool that is left.
3. It adds the note of a verdict, behind `BrowserAI note:`, after Playwright's own description.
4. It adds BrowserAI's own tools, whose names start with `browserai_`.

Names, order and everything else of Playwright's stay as they are. When a session opens, `UpstreamToolList.CheckSessionChildAsync` compares the list of its server with the compiled one. Any difference means that the install is a mix of two versions: the session does not open, and the person is told to reinstall.

**An app that restarts its server may go on with an old list.** The relay records which list it last gave to which app process (`ToolListRecordFile`). When a first call comes without a list and no equal record exists, the call is held back once, together with the message that the list has changed. An app that speaks `2026-07-28` gets that message only when it subscribed to it.

## The life of a tool call

```mermaid
sequenceDiagram
    participant A as AI app
    participant R as relay
    participant B as background
    participant P as the browser server
    A->>R: tools/call
    Note over R: holds it while there is no background
    R->>B: the same call over the pipe
    Note over B: checks it, writes a row in the session's log
    B->>P: the call without session and why
    P-->>B: the answer
    Note over B: settles the row
    B-->>R: the answer, byte for byte
    R-->>A: the answer
```

### In the relay

`RelayEngine` is one loop over one queue. A message of the app, a message of the background and a timer that went off are all events in it, so nothing in the relay needs a lock. Its parts are in files of their own: `Client` (what the app sends), `Background` (the link), `Holding` (calls without a background), `Guard` (an answer in time), `Update` and `Revisions` (the two versions of MCP it speaks).

- It answers `initialize`, `ping` and `tools/list` itself, and passes `tools/call` on.
- **No background:** the call is held for `RelayConstants.HoldBound` and answered with why there is none. When waiting cannot help, such as after a crash or when another account has the pipe's name, it is answered at once.
- **A silent background:** while a call runs, the relay pings. Without any sign of life for `RelayConstants.HangBound`, it answers every waiting call with that and lets go of the background.
- **A background that keeps no promise:** when an answer is due and does not come, the relay answers itself a few seconds later.

### In the background

`BrowserProxy.AnswerToolsCallAsync` checks a call in this order, and the first check that fails is the answer: the JSON can be read; the tool exists; its arguments are known; the session is named, open and driven by this conversation; the tool is allowed, and the person has switched it on when it is one that waits for that (`OwnCodeSwitch`); its arguments are allowed with this session's settings; the browser was not closed; the browser is installed (a running download is waited for); its server lives; the browser runs on this session's profile; `why` is given.

BrowserAI's own tools leave that path early, for [`SessionManager.InvokeAsync`](#the-life-of-a-session). `browserai_page_tool` keeps to it, because it ends in a call to the browser server: it runs a tool that the open page itself offers.

What passes goes to `BrowserProxy.ForwardAsync`, in `BrowserProxy.Forwarding.cs`: the call is written to the session's log, sent on under a request id of our own, judged, and its row settled. The library handles every message on the thread pool, so what depends on the order of the calls is settled as they arrive (`CallerConnection.Arrived`): whether a call repeats an earlier one, and its turn. `CallTurns` has the order of a session's calls, and each is sent on after the one before it. A call whose browser is there and that still waits for a program only it needs steps out of that order, and goes on behind the calls that came after it. A later call that needs the same program goes behind that one, also when it finds the program there. **The row is written before the call is sent.** A call that cannot be recorded is not made, and a call that was cut off shows as one without an answer.

**The answer goes back as the bytes that came in** (`VerbatimPayload`). Six things are exceptions:

| What | Where |
|---|---|
| Playwright's advice to install a browser names a command that would install it in the wrong folder | `ProvisioningRemediation` |
| A Chromium screenshot past the size where Chromium repeats the image is refused | `ScreenshotLimit` |
| An answer from a browser that turns out to run on another profile is refused, because it comes from other logins | `SessionErrors.BrowserRunsOnAnotherProfile` |
| A line that reminds the agent of a visible window it left open | `VisibleWindowReminder` |
| A line that says the answer belongs to an earlier, equal call | `CallAnswer` |
| A line that says an action that ran out of time may have been done all the same | `UnfinishedAction` |

### Calls that take long

Apps give a tool call up after a time of their own, and an agent that is told "timed out" does the work again. So no call waits longer than `RelayConstants.AnswerWithin`, which stays under the strictest app.

`CallInHand` is one call until its answer has gone, and `SlowCalls` has all of them. The time counts from the moment the call reached the relay, which the relay says of each call (`RelayProtocol.Arrived`) on a clock that every process of the PC reads. When it is over, the caller gets `still_running` with a value, and the work goes on. `browserai_wait_for_result` with that value returns the result, or `still_running` again. A result is handed over once and kept for `SessionTimes.ResultKeptFor`. It is let go when the relay says that the app has it (`RelayProtocol.KeptResult` and `RelayProtocol.ResultReceived`), so an answer that the relay had to drop costs nothing. A warning that holds a call back counts as given in the same way. Those who wait for it at that moment all get it. When an agent sends the same call again on the same connection in place of waiting, it joins the first one, unless that has ended and another call came after it (`CallInHand.CanBeRepeated`). A result goes with its session: a delete lets go of what is kept about it, and of what the calls that still run would keep. An app's cancel ends the work only as long as the call has not turned slow.

## The life of a session

| State | What is there | How it gets there |
|---|---|---|
| Open, no browser yet | The lock, a `node.exe`, no browser | `browserai_init`, or `browserai_resume` of a closed one |
| Open, browser up | The same, and a browser | The first browser call |
| Closed, still held | The lock and the log. No process | `browserai_close`, the idle time, the person closed the window, the browser ended |
| Closed, let go | The folder on disk | Its conversation went away, or the background ended |
| Destroyed | Nothing | `browserai_destroy` |

**Where it is done.** `SessionManager` has the open sessions, takes a call of one of BrowserAI's own tools and reads its arguments with `CallArguments`. Three larger tools are a type each: `CatchUpTool`, `ReinstallTool` and `DestroyTool`. One open session is a `LiveSession`, and its files are named after what they hold: `Driver` (which conversation drives it), `Calls` (what runs on it), `Browser` (its start, the watch on it and its end) and `Closing` (every close, and what the record says of it). `SessionClaims` says which conversation drives a session, and `BrowserReadiness` waits for a browser that is still being installed. What a tool answers is written in `SessionAnswers` and `CatchUpText`, and every refusal in `SessionErrors`.

**Opening** (`SessionOpening.OpenAsync`). In this order: a shared claim on the browsers folder, so that no reinstall runs under it; the lock; the configuration for the browser server (`BrowserConfiguration`); `node.exe` in a job object of its own; the check of its tool list; the entry in the index. What fails half-way is undone in the reverse order. The browser starts at the first browser call. A resumed session gets its tabs back; for that, Firefox and a session with a device are started right away (`TabRestore`, `DeviceTabs`).

Six calls are held back once, with a question to the agent, and get past that question when they come again: one for a folder that already holds files (`SessionErrors.FolderWithFilesHeldBack`), one for a folder inside or around another session (`SessionErrors.SessionBesideOthersHeldBack`), a resume of a session that somebody else made (`SessionErrors.SessionFromElsewhereHeldBack`), one with a longer idle time than usual (`SessionErrors.LongerIdleHeldBack`), a resume with other settings (`SessionErrors.SettingsHeldBack`), and the first call of a connection that never asked for [the tool list](#the-tool-list) (`SessionErrors.ToolListPredatesThisServer`). The relay holds the last one back, `HeldBackCall` the others. The relay asks first, before the background sees the call, so that one call can be held back a second time, about the session.

**Idle.** `BrowserIdleTimer` closes a browser after a time without a call, longer for a visible window than for a hidden one. A person who uses the window counts as activity (`VisibleInputWatch`). The browser is asked to close first, so that it writes its cookies, and only then its server is ended.

**One conversation drives a session.** A conversation is one connection of a relay (`CallerConnection`). `LiveSession.Claim` refuses a call from another one while the first is still connected. When a relay goes away, `SessionClaims` lets go of its sessions that have no browser up and no call running. The others keep their browser until it is idle or its window is closed, and the next conversation that calls takes them over.

**Destroying** deletes the folder and nothing outside it. It refuses a folder that holds no record of a session, and one in which another session lies (`NestedSessions`). It is about the session that was there when the call came, and it asks again about each folder as it comes to it: what it cannot tell from a session stays, and the answer says so. The record is deleted last, so that a delete that was cut short is still a session and can be destroyed again.

Why a browser closed is one value, `SessionCloseCause`, and `CloseReasons` turns it into the sentence that the next call reads.

### On disk

| In the session's folder | What it is |
|---|---|
| `browserai.lock` | Who owns the session: process id, start time, app. Written once when it is taken. **The open handle is the ownership**, and the text only names the owner |
| `browserai.data` | A SQLite database: `statements` (purpose, browser, settings, closes; never changed, only added to) and `log` (every call with its `why`, its outcome and its error) |
| `profile` | The browser's profile. It has rights of its own (`FolderRights`): the user, Windows and the administrators. The other folders take theirs from the folder around the session |
| `output` | What Playwright's tools write: screenshots, traces, videos, snapshots |
| `downloads` | A download that is still on its way. A finished one goes to `output` |
| `temp` | The temporary folder of the session's processes |

The two files are apart on purpose. A lock inside the database would keep readers out, or let go at each commit.

Taking and creating a session is one step at a time for each folder, under a mutex named after the folder's real path (`MachineMutex`, `SessionPath`). `CanonicalPath` finds that path, so that two spellings of one folder are one session. A session is known by the time of its first statement and by the file that statement stands in (`SessionRecord.Origin`, `FileIdentity`), so a copy is another session: a call that waited for the folder and finds another session there does nothing and says so.

The index (`SessionIndex`) is a folder of small files, each holding the path of one session, so that `browserai_list` can find them. It is a help and never the truth: a session missing from it still opens, and an entry without a session is swept away.

### Browsers that lost their owner

A job object ends a session's browser with its background, so a stray browser should not exist. `StraySweep` runs after each start of a background for the case that one does. It looks only at processes whose program file is a browser in BrowserAI's own folder, finds the profile each one runs on, and ends it only while it holds that session's lock itself. A browser that it cannot tie to a session is logged and left alone.

## The browsers

Playwright's `browsers.json` in the payload says which build of each browser belongs to it, and nothing else in the code names one. `BrowserProvisioner` downloads a missing browser into `browsers` in the data root, with Playwright's own installer. The archive goes to `browsers\.downloads` first. A browser counts as installed when Playwright's completion marker is in its folder, and what a failed download leaves without one is removed, unless a program runs from it. The install is in `BrowserProvisioner.Install.cs` and the reinstall in `BrowserProvisioner.Reinstall.cs`. `NodeInstallerRun` is one run of Playwright's installer, and `RootWeight` weighs the browsers folder, which tells a slow download from one that stands still.

- One installer at a time works in a browsers folder, across processes, by mutex. It goes out through the proxy and with the certificates that are set in Windows (`InstallerNetwork`), and only to the sites that Playwright names (`InstallerGuard`).
- `MaintenanceLock` is the claim on the whole folder: shared by each session with a live server, exclusive for `browserai_reinstall_browser`.
- `RevisionPrune` removes older builds after a start of the background. It keeps what a running browser uses and what the installed BrowserAI needs.

`ChildLaunch` starts the browser server: `node.exe` by full path, the configuration file, the browser's sandbox on, and an environment that is built up from a list (`ChildEnvironment`) and not inherited. Node first loads a small module with which Windows refuses it, and the browser it starts, every link that was made without administrator rights (`LinkGuard`).

## The page

The background serves the page on `127.0.0.1`, on a port that Windows picks and that is remembered for the next time. `PageService.HandOutAsync` starts the listener for the first tab and answers `browserai/show` with an address that carries a random token. The browser trades the token for a cookie at the first request. Behind the token every address has the listener's name, and the cookie is for that path only, so that no server on another port is sent it. The name is remembered with the port.

`PageGate` decides on every request, before anything else: the method, the exact host name and port, the token, the listener's name, and where the request came from. That keeps other sites in the person's browser away from the page. A tab that is open gets each change over a web socket. The listener stays until the background ends.

`PageService` has the listener, the addresses and the stream. What the page shows of the sessions, the update, the figures, the folder sizes, the set-up and the switch for an agent's own code each has a type of its own (`ShownSessions`, `ShownHolds`, `ShownFigures`, `ShownFolders`, `PageSetup`, `PageOwnCode`).

Each page has its own file in `src/BrowserAI.Page`: `OverviewContent`, `ConversationsContent`, `SetupContent`, `StorageContent`, `UsageContent`, `UpdatePageContent`, `ChangelogPageContent`. They write HTML in the background, and the script only puts it in place. The style and the script are `page.css` and `page.js`, compiled in; `PageAssets` fills in their values. A trace opens in Playwright's own trace viewer, on a listener of its own (`TraceViewers`).

## Install, update and set-up in the AI apps

**Velopack makes the installer and replaces the program.** `VelopackStartup` runs first in every start and serves its hooks; `HookRegistration` does the work of each.

| Hook | What it does |
|---|---|
| Install | Registers BrowserAI with each AI app, adds it to the user's `PATH`, registers the task, the notifications and the `browserai:` links |
| Update | Renews the same things except the AI apps, which the next background does |
| Uninstall | Stops the background, takes everything out again, and asks the person whether the data goes too |

**RegisterAI writes to the AI apps' files.** BrowserAI runs it as a program (`McpRegistrar`, `RegisterAiTool`) and never edits an app's settings itself. The person's choices are in `settings.json` in the data root, and `SettingsFollower` makes each app follow them after a start of the background and after a change on the page. An app that such a pass missed because the PC was busy, or settings that another program had open, are looked at again after ten minutes, and then after ever longer pauses. `RegistrationPassLock` allows one such pass at a time.

**Updates are the background's alone** (`BackgroundUpdates`). It checks GitHub's latest release, downloads, and waits until nothing is in use. It waits for each session until its idle time is over and an open browser has closed, for each conversation until it has been quiet for ten minutes, and for every call that is under way, also one whose app has gone (`SlowCalls.Running`). When another program has a file of the install open, it names that program and looks again later. Then it asks every relay whether it may end. One "no" calls it off. When all agree, the relays end, the sessions close, and Velopack replaces the program and starts `--after-update`. "Install now" on the page skips the waiting and closes the sessions, and nothing is handed to Velopack before every one of them is closed. From the moment they are taken until the install is called off, no opening publishes its session (`OpeningsUnderWay`). The button with the same name in a notification only opens that page.

The files of `BackgroundUpdates` follow that way: `Checking` (asking and downloading), `InTheWay` (what holds a file), `Asking` (the question to the relays), `Installing`, and `LastTry` (an update that failed is tried again after a wait that grows, `UpdateTries`). `Snapshot` is what the page and the notifications are told meanwhile. An app starts a new relay when it needs one, and that one is of the new version.

## Who ends which process

BrowserAI never ends a process by its name. It ends what is in a job object it made, or a process whose id, start time and program file it has checked.

| Process | Started by | Ends with |
|---|---|---|
| A session's `node.exe` and its browser | The background, in a job object that ends its processes when its last handle closes (`JobObject`) | The session: its standard input is closed, then the job after `SessionTimes.ChildShutdown`. When the background dies in any way, Windows closes the job |
| Playwright's browser installer | The background, in a job object too | The download |
| RegisterAI | A hook or the background, outside any job, because an AI app's program it starts may have to live on | Itself, by a time limit of its own |
| The relay | An AI app | The app: `ClientLivenessWatcher` sees that it is gone, also when the pipe stays open |
| The background | The Task Scheduler | `browserai/stop`, an update, or `BackgroundEnding`, which Windows tells through `SessionEndWindow` of a sign-out, of the task's End and of any other request to close |
| A hung background | | Only a person's start ends it, after `ProcessBounds.PersonStartHungBound` without an answer to anything, once its id, start time and place match the record |

## Which thread does what

[`AGENTS.md`](../AGENTS.md) has the rule, and `build/BannedSymbols.txt` refuses the calls that wait.

| Work | Where it runs |
|---|---|
| Everything that awaits | The thread pool |
| Listing, creating, deleting and renaming files | One thread for the process, through `FileSystemThread` |
| Reading and writing a file | The pool, through files opened for asynchronous use |
| Statements on a session's database | One thread for each open session (`SessionStore.RunAsync`) |
| Reading Codex's database, reading processor and memory figures | A thread each, `CodexState` and `BackgroundPageUsage` |
| The relay's standard input and output | A thread each, in `StdioChannel` |
| Holding a mutex | A thread for as long as it is held, because a mutex belongs to its thread (`MachineMutex.HoldAsync`) |
| The Task Scheduler, notifications, opening a page or folder, a message box | A thread for the call, because they are COM or show a window |
| Waiting for a process or another kernel handle | No thread of ours: `HandleWaits` |

The session's lock object is never held across a statement on its database, so a slow disk holds up one call and not the others.

## Where state lives

| Place | What is in it | When it is gone |
|---|---|---|
| A session's folder | All that a session is | The session is gone |
| `index` in the data root | Where the sessions are | `browserai_list` misses sessions until they are opened again |
| `browsers` | The downloaded browsers, with the claim `reinstall.lock` | They are downloaded again |
| `instances` | The configuration files of one run of the background | Made again; the next start clears what is left |
| `background`, `tool-lists` | The background's record; the list each app process was last given | Made again |
| `settings.json`, `mcp-registration.json`, `own-code.txt` | Which AI apps the person wants BrowserAI in; what the last pass did there; whether agents may run code of their own | Back to the defaults: every app that is found, and no code of an agent's own |
| `last-update-check.txt`, `update-tries.txt`, `update-toast-wait.txt`, `update-toast-reconnects.txt`, `update-notice.txt`, `page-listener.txt` | Small memories of the updates and the page | Made again |
| `logs` | One log for each day, which all processes write to together, in files of up to 8 MB. A day takes twelve of them, and four more for warnings and errors. Kept for `ProcessBounds.ProcessLogRetentionDays` days. A session's lines carry its folder | Made again |
| The install root | The program in `current`, the task's saved copy `background-task.xml`, Velopack's packages | Install again |
| Windows, for this user | The task, the `PATH` entry, the keys for notifications and links under `Software\Classes` | A person's start registers a missing task again; the rest takes a new install |
| The background's memory | Which conversation drives which session, running calls, results not yet fetched, idle times | The browsers end. The sessions stay, closed |

A file that another process may be reading is written beside itself and moved into place through `FileSystemThread.ReplaceFileAsync`, which waits for a reader to let go. A reader goes through the product's own reader for that file.

## Where the MCP library is gone around

BrowserAI uses the C# MCP library for the handshake, the message types and the request ids. Its typed tool classes are not used on the way of a call, because they drop what they do not know. Leave these as they are unless the test named beside them goes red:

| What we do ourselves | Because the library | Held by |
|---|---|---|
| `DirectStdioClientTransport` starts the browser server | starts it through `cmd.exe`, outside our job object | `SdkStdioClientTransportTests` |
| `BrowserProxy` answers `tools/call` in a message filter | drops unknown members of an answer and throws on an unknown kind of content | `LosslessPassthroughTests` |
| `PipeServerTransport` writes the messages to a relay | escapes characters that the browser server does not, so the bytes would differ | `PipeServerTransportTests` |
| `ChildLink` keeps the raw bytes of each answer | hands over a parsed answer only | `LosslessPassthroughTests` |
| `JsonLinesTransport` passes notifications on in the order they came | handles them at the same time | `LosslessPassthroughTests` |
| A call that failed in the browser server is answered from that server's own error | puts words of its own before the message | `SdkErrorShapeTests`, in `LosslessPassthroughTests.cs` |

The program is compiled ahead of time. Reflection that the compiler cannot follow is a build error, so JSON goes through `JsonNode`, a reader or a writer, or a source-generated type.

## You want to change something

| You want to change | Begin at | Tests |
|---|---|---|
| The text or arguments of a `browserai_` tool | [`SessionToolSurface.cs`](../src/BrowserAI/Sessions/SessionToolSurface.cs) | `ModelSurfaceTests`, `SessionToolTests` |
| Which of Playwright's tools pass, a note on one, an argument refused with a setting | [`tool-verdicts.json`](../tool-verdicts.json) | `ToolVerdictTests` |
| The person's switch for an agent's own code | [`OwnCodeSwitch.cs`](../src/BrowserAI.Core/Sessions/OwnCodeSwitch.cs), [`PageOwnCode.cs`](../src/BrowserAI.Page/PageOwnCode.cs) | `OwnCodeSwitchTests` |
| What the server tells an agent at the start | [`ServerInstructions.cs`](../src/BrowserAI/Proxy/ServerInstructions.cs) | `ModelSurfaceTests` |
| What an agent reads when something is refused | [`SessionErrors.cs`](../src/BrowserAI/Sessions/SessionErrors.cs), and [`RelayErrors.cs`](../src/BrowserAI/Relay/RelayErrors.cs) for the relay | `ErrorCatalogueTests`, `RelayTests` |
| The order of the checks on a call, or what is done to an answer | [`BrowserProxy.cs`](../src/BrowserAI/Proxy/BrowserProxy.cs) for the checks, [`BrowserProxy.Forwarding.cs`](../src/BrowserAI/Proxy/BrowserProxy.Forwarding.cs) for the answer | `SessionPolicyTests`, `LosslessPassthroughTests` |
| Slow calls and `still_running` | [`SlowCalls.cs`](../src/BrowserAI/Proxy/SlowCalls.cs), [`CallInHand.cs`](../src/BrowserAI/Proxy/CallInHand.cs) | `SlowCallTests` |
| What the relay does without a background, or with a silent one | [`RelayEngine.Holding.cs`](../src/BrowserAI/Relay/RelayEngine.Holding.cs), [`RelayEngine.Guard.cs`](../src/BrowserAI/Relay/RelayEngine.Guard.cs), [`BackgroundFinder.cs`](../src/BrowserAI/Relay/BackgroundFinder.cs) | `RelayTests`, `BackgroundFinderTests` |
| A message between relay and background | [`RelayProtocol.cs`](../src/BrowserAI/Relay/RelayProtocol.cs), [`BackgroundServer.cs`](../src/BrowserAI/Background/BackgroundServer.cs) | `BackgroundServerTests`, `RelayTests` |
| How an AI app or its conversation is recognised | [`ClientRecognition.cs`](../src/BrowserAI/Relay/ClientRecognition.cs), [`ConversationReader.cs`](../src/BrowserAI/Clients/ConversationReader.cs) | `ClientRecognitionTests`, `ConversationReaderTests` |
| Opening, resuming, closing or listing a session | [`SessionManager.cs`](../src/BrowserAI/Sessions/SessionManager.cs), [`SessionOpening.cs`](../src/BrowserAI/Sessions/SessionOpening.cs) | `SessionToolTests`, `SessionListTests` |
| Destroying a session | [`DestroyTool.cs`](../src/BrowserAI/Sessions/DestroyTool.cs) | `SessionDestroyTests` |
| What an agent reads when it takes up a session | [`CatchUpTool.cs`](../src/BrowserAI/Sessions/CatchUpTool.cs), [`CatchUpText.cs`](../src/BrowserAI/Sessions/CatchUpText.cs) | `CatchUpTests` |
| The tabs that a resume brings back | [`TabRestore.cs`](../src/BrowserAI/Sessions/TabRestore.cs), [`DeviceTabs.cs`](../src/BrowserAI/Sessions/DeviceTabs.cs) | `TabRestoreTests`, `DeviceTests` |
| Closing, idle time, takeover | [`LiveSession.Closing.cs`](../src/BrowserAI/Sessions/LiveSession.Closing.cs), [`BrowserIdleTimer.cs`](../src/BrowserAI/Sessions/BrowserIdleTimer.cs), [`LiveSession.Driver.cs`](../src/BrowserAI/Sessions/LiveSession.Driver.cs), [`SessionClaims.cs`](../src/BrowserAI/Sessions/SessionClaims.cs) | `SessionCloseTests`, `BrowserIdleTimerTests`, `SessionHostTests` |
| The lock, or what a session records | [`SessionLock.cs`](../src/BrowserAI/Sessions/SessionLock.cs), [`SessionStore.cs`](../src/BrowserAI/Storage/SessionStore.cs) | `SessionLockTests`, `SqliteStorageTests`, `SessionRecordTests` |
| The settings Playwright and the browser start with | [`BrowserConfiguration.cs`](../src/BrowserAI/Runtime/BrowserConfiguration.cs), [`ChildLaunch.cs`](../src/BrowserAI/Runtime/ChildLaunch.cs) | `ConfigRoundTripTests`, `RunOptionTests` |
| The environment of the browser server | [`ChildEnvironment.cs`](../src/BrowserAI/Protocol/ChildEnvironment.cs) | `ChildEnvironmentTests` |
| Downloading, reinstalling or pruning a browser | [`BrowserProvisioner.Install.cs`](../src/BrowserAI/Runtime/BrowserProvisioner.Install.cs), [`ReinstallTool.cs`](../src/BrowserAI/Sessions/ReinstallTool.cs), [`RevisionPrune.cs`](../src/BrowserAI/Runtime/RevisionPrune.cs) | `ProvisioningTests`, `ReinstallBrowserTests`, `RevisionPruneTests` |
| How a process is started or ended | [`JobLauncher.cs`](../src/BrowserAI.Core/Interop/JobLauncher.cs), [`JobObject.cs`](../src/BrowserAI.Core/Interop/JobObject.cs) | `JobObjectTests`, `JobContainmentTests`, `BrowserContainmentTests` |
| Whose a pipe, a lock or a task is | [`ObjectOwner.cs`](../src/BrowserAI.Core/Interop/ObjectOwner.cs) | `ObjectOwnerTests`, `MachineMutexTests` |
| Who may open a session's profile | [`FolderRights.cs`](../src/BrowserAI.Core/Runtime/FolderRights.cs) | `ProfileFolderTests` |
| The stray sweep | [`StraySweep.cs`](../src/BrowserAI/Sessions/StraySweep.cs) | `StraySweepTests`, `FirefoxTests` |
| A person's start, and what it says without a page | [`PersonStart.cs`](../src/BrowserAI.Page/Start/PersonStart.cs), [`WhyNoPage.cs`](../src/BrowserAI.Page/Start/WhyNoPage.cs) | `PersonStartTests` |
| A page's content | [`src/BrowserAI.Page`](../src/BrowserAI.Page) | `HomeTests`, `ConversationsMapTests`, `PageRegistrationTests`, `UsageTests`, `UpdatePageTests` |
| The style or the script of the page | [`page.css`](../src/BrowserAI.Page/page.css), [`page.js`](../src/BrowserAI.Page/page.js) | `PageAssetsTests`, `PageBrowserTests` |
| Who may read the page | [`PageGate.cs`](../src/BrowserAI.Page/PageGate.cs) | `PageListenerTests` |
| When an update installs | [`BackgroundUpdates.cs`](../src/BrowserAI.Core/Updates/BackgroundUpdates.cs), [`BackgroundUpdates.Asking.cs`](../src/BrowserAI.Core/Updates/BackgroundUpdates.Asking.cs) | `BackgroundUpdatesTests`, `RelayTests` |
| A notification | [`UpdateToastContent.cs`](../src/BrowserAI.Core/Updates/UpdateToastContent.cs), [`UpdateToasts.cs`](../src/BrowserAI.Core/Updates/UpdateToasts.cs) | `UpdateToastContentTests`, `UpdateToastsTests` |
| What an install or uninstall does | [`HookRegistration.cs`](../src/BrowserAI.Core/Registration/HookRegistration.cs), [`SignInTask.cs`](../src/BrowserAI.Core/Registration/SignInTask.cs) | `RegistrationTests`, `SignInTaskTests`, `RealInstallerTests` |
| The set-up in the AI apps | [`McpRegistrar.cs`](../src/BrowserAI.Core/Registration/McpRegistrar.cs), [`SettingsFollower.cs`](../src/BrowserAI.Core/Registration/SettingsFollower.cs) | `RegisterAiTests`, `SettingsRegistrationTests` |
| A time or a size | [The numbers](facts/numbers.md) name the member that holds it | `NumbersIndexTests` |
| The log | [`RollingFileWriter.cs`](../src/BrowserAI.Core/Logging/RollingFileWriter.cs) | `ProcessLogTests` |

---

[All of internals](README.md)
