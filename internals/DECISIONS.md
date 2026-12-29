<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Decisions

This page says what BrowserAI does and does not do by decision, and why, so that nobody has to find it out or decide it again.

**Every decision on this page is the owner's. Ask before you change one.** When one changes, change its text here in the same commit. The page holds what is so now, and git keeps what was so before.

The sentence in bold is the decision, and what follows it is why. *Not taken* names a way that somebody is likely to propose again, with what speaks against it.

How the parts work together is in [the architecture](architecture.md), the line between BrowserAI and Playwright in [the scope](scope.md), the open risks in [the hazards](hazards.md), every number with its reason in [the numbers](facts/numbers.md), and what is decided and not built yet in [the to-do list](../TODO.md).

| Subject | |
|---|---|
| The product | [What BrowserAI is and is not](#what-browserai-is-and-is-not) |
| What a model meets | [The tools and their texts](#the-tools-and-their-texts), [sessions](#sessions-their-folders-and-logins), [opening and closing](#opening-closing-and-ending), [slow calls and held-back calls](#slow-calls-and-calls-held-back) |
| What runs | [The browsers](#the-browsers-and-their-settings), [the background and the relay](#the-background-the-relay-and-the-ai-apps) |
| What a person meets | [Setting itself up in the AI apps](#setting-itself-up-in-the-ai-apps), [the page](#the-page), [updates and releases](#updates-and-releases) |
| How it is kept | [Security and privacy](#security-and-privacy), [the code and its tests](#the-code-and-its-tests), [the licence](#the-licence) |

## What BrowserAI is and is not

- **One install for the whole PC, with one way to update.** The alternative is a script that is copied into each project: a fix reaches one copy, every start fetches a version nobody tested, a wrong setting is dropped without a word, and a relative path loses a login. In BrowserAI what was tested is what runs, and nothing is resolved from the internet on the user's PC but the browsers, at a revision the build fixed.
- **A failure is always told.** To the model in the answer, to the person on the page or in a notification, and to a builder in the log. The failure that nobody can see is the one that costs days.
- **It is a proxy and not an implementation.** Playwright's MCP server does the browser work. BrowserAI adds what is around it: sessions, their lifetime and record, the browsers, the AI apps and the updates. So there is no `Microsoft.Playwright` package, no snapshot system of our own, no schema written by hand for a Playwright tool, and no tool made of several Playwright calls. Whatever is built beside Playwright has to follow it for ever.
- **Playwright is the only engine.** Others offer fewer tools, and a second one doubles every review.
- **Chromium by default, Firefox beside it, no WebKit.** Most people use a Chromium browser, so that is what a site is most often made for. A session keeps the browser family it was made with, because a profile belongs to the browser that wrote it.
- **One Node process for each session**, started as Playwright's own `cli.js`. *Not taken:* one Node process for several sessions through Playwright's `createConnection`, which needs JavaScript of our own between BrowserAI and Playwright.
- **C# compiled with NativeAOT, and nothing needed on the PC.** No Node, .NET or Chrome has to be installed. BrowserAI must end exactly the processes it started, and Windows gives job objects and named mutexes for that, which Node offers no way to.
- **One windowless `BrowserAI.exe`, and its arguments choose the job.** The installer starts the program after an install, where a console program would show a console window, and an AI app always gives a server its pipes. One file also means that no part can be of another version than the rest.
- **The AI does not work in a browser that the person has open.** Whoever wants an AI to go on where they are signed in asks for a session with a visible window and signs in there, which works in both browsers. *Not taken:* Playwright's extension, an add-on of our own, and a Firefox restarted in remote mode. Each hands an AI the logins of the person's whole browser or needs code in it that we would have to maintain.
- **Playwright's dashboard is not offered.** It reaches every browser on the PC, past BrowserAI's lock, reasons and records, and it can stop a browser that an agent is using. It does not see BrowserAI's browsers when a person starts it from a Playwright of their own, because BrowserAI does not ask Playwright to [list them](facts/playwright.md#a-browser-is-listed-for-other-programs-only-on-request). A picture of a hidden session on BrowserAI's own page is not offered either: a picture taken through the session's browser server uses up events that belong in the agent's next answer.
- **Saving tokens is no reason for a design.** An app that loads tool descriptions on demand gains next to nothing from a shorter list.
- **Not offered, each looked at and turned down:**

| Not offered | Why |
|---|---|
| Playwright's lists of allowed and blocked sites | They look like a protection and are none: a redirect is not covered, and a script can take them away. One site can be blocked with `browser_route`. |
| Playwright's file of secrets | The app that must not see the secrets can read the file, and the masking also changes other text that happens to hold the same letters. A person signs in once and the session keeps the login. |
| Playwright's command line tools | They cannot reach a session and leave no record, and nearly all of them do what a tool here already does. |
| A tool that moves a session | Its folder is moved with ordinary file tools, and a resume at the new place repairs the record. |
| A tool that copies a session | A copy doubles every login in it, into a folder that nobody keeps track of. |
| A look at the free space on the disk | A full disk shows itself in the failure, which is told. |
| Anything about git | Whether a session folder is in a repository, and ignored there, is for the caller to decide. |

## The tools and their texts

### Playwright's tools pass through

- **Names, descriptions, schemas and answers are Playwright's, byte for byte.** A tool is never renamed: people have rules and hooks that name a tool, and a table of renames would have to be reviewed at every new Playwright. BrowserAI's own tools carry the prefix `browserai_`. When a tool of ours gets a better name, the old name is not kept as an alias.
- **The tool list is compiled into the program**, from `upstream-snapshots/tools-list.json`, which the build takes from the Playwright it ships. So the relay answers the list at once, before any browser server runs, and no web page can change it. After its handshake each session's browser server is asked for its list, and one byte that differs makes the open fail as a broken install (`UpstreamToolList`). The person hears of it in one notification for each run of the background, and on the page.
- **Every tool has a verdict in `tool-verdicts.json`, and a tool without one is refused.** `allow` passes it on, `deny` keeps it out of the list and refuses it, `answer` is a tool of ours. A missing or damaged file stops the start. A verdict is a judgement about usefulness and safety for honest use, and not a wall against a hostile caller.
- **A denied tool is answered like a tool BrowserAI does not have**: that there is no such tool, and the name of every tool there is with one line each. The whole list is not sent along, because the apps cut an error that long. No denied tool gets an answer of its own.
- **Nine of Playwright's tools are denied:**

| Tool | Why |
|---|---|
| `browser_close` | `browserai_close` replaces it. Its text speaks of a page, and in a session it ends the whole browser. |
| `browser_resume` | It waits for Playwright's debugger, which in a session may never come, and its name is almost that of `browserai_resume`. |
| `browser_annotate` | It opens a second, visible browser outside the session and waits without limit until a person draws. |
| `browser_set_storage_state` | It wipes the session's newer logins before it loads a saved file. |
| `browser_generate_locator` and the four `browser_verify_` tools | They help to write tests, and BrowserAI drives a browser for a task. |

- **Every session gets every capability Playwright has**, and there are no kinds of sessions with fewer tools. An agent can open the files of a session itself, so a missing tool protected nothing and only stood in the way. `browser_run_code_unsafe` stays for the same reason.
- **A default of Playwright's is changed only by a decision about that one default.** There is no rule for all of them. Element boxes in snapshots are off, because they cost much and are asked for with `boxes: true`. The wait after an action is Playwright's own.
- **An answer passes unchanged**, with the few exceptions that [the architecture](architecture.md#in-the-background) lists. Text of BrowserAI's own that has to go with an answer is a block of its own at the end.

### What BrowserAI adds

- **An advice about one tool is a note on that tool**, behind `BrowserAI note:` after Playwright's own text, and a row in `tool-verdicts.json`. The server's instructions hold only what goes for all tools, because a model may read a tool's text at the moment it uses it and the instructions long before.
- **A row can refuse one argument while a setting is on.** There is one such refusal: a tab in an isolated context while `captureNetwork` is on. Playwright leaves that tab out of the network archive, says nothing, and does not mean to change it. The answer names tracing, which does record it.
- **An argument that a tool does not have is a mistake that is told**, with the tool's whole definition. Nothing is translated or dropped, because a dropped argument is a call that did something else than was asked.
- **Every text a model reads fits in 2,048 characters**, each description by itself (`ClientTruncationBudget`), and an error in 10,000. An app cuts a longer one and tells nobody.
- **Every call on a session gives its reason in `why`**, `browserai_catch_up` too, and `browserai_init` gives the session's `purpose`. The reason is what the next agent reads, and the call itself cannot tell it. Three tools ask for none, because they change no session: `browserai_list`, `browserai_reinstall_browser` and `browserai_wait_for_result`.
- **The tools that a web page offers are reached through `browserai_page_tool`**, and never put in the list. Their names and texts are written by the page, so no verdict can be given on them beforehand. The name is looked up again on the page at every call, so that a page that has gone on cannot answer for the one the model saw. The call is given up after 20 seconds, before Playwright's own 30, so that the answer is ours and says what happened. *Not taken:* letting every name with Playwright's prefix through, and telling the app that the list changed.
- **`debug` is described as something to leave out** unless the person asks for it. It finds faults in BrowserAI, and a model takes a switch with that name for a good idea.

### How the protocol is spoken

- **The app chooses the MCP revision.** An `initialize` is answered at the revision it asks for: `2024-11-05`, `2025-03-26`, `2025-06-18` or `2025-11-25`, and any other gets the last of these. An app whose library knows only an older one closes the connection when it is answered with a newer one, and what the later ones added is only members that an older app ignores. A request that names `2026-07-28` is answered at that, and a refusal of another revision names all five. The background and the browser servers speak only `2025-11-25`, and the relay adds what `2026-07-28` asks for. *Not taken:* the batch of requests, which only `2025-03-26` has, because all of the relay counts on one message in a line.
- **The calls of one session reach its browser in the order the app sent them.** A click that overtakes the navigation before it lands on the wrong page. A call of another session never waits for that.
- **A change of the tool list is offered only at `2026-07-28`**, where an app subscribes to it and an update answers the subscription. At `2025-11-25` it is not offered, because the list cannot change while a relay runs, and an app remembers what it was offered. It is sent there all the same in one case: together with the refusal of a first call that came without a list.
- **A list may be kept by the app for no time at all**, because the next relay it starts can be another version.
- **The first call on a connection that never asked for the list is held back once**, when the list that app process was last given is another one, or when nothing says which it was given (`ToolListRecordFile`). After an update an app can go on with a list of the version before, and the call would then fail in ways it cannot explain.

## Sessions, their folders and logins

### The folder is the session

- **A session is a folder, and its path is its name.** There is no number or handle to remember: a model can lose a handle in a long conversation, and a path it can always write again. There is no default folder. The caller names one, in full.
- **Any local folder is accepted, and one that already holds files is held back once.** `browserai_destroy` deletes all of the folder, so an agent that names a person's project folder has to say so twice. A folder that Windows does not let BrowserAI list is refused every time, because then nobody can say what a destroy would take.
- **A new session in BrowserAI's own program folder is refused**, under every spelling of it. An install empties that folder and an uninstall deletes it. A session that an older version made there still opens, the resume says to move it, and an update waits for it.
- **A session inside another one's folder, or around one, is held back once, with the paths.** It is sometimes meant, and a separate folder is nearly always better. An `init` looks at up to 10,000 files and folders, the nearest first, and at the index, so that it answers soon in a folder of any size, and says when it did not see everything.
- **A destroy never deletes another session.** It refuses and names those that lie in the folder. That is a refusal and no hold-back, because what goes with them is their logins. It looks at the whole folder, which costs less than the delete that follows.
- **A resume of a session from elsewhere is held back once**: the folder is not in this install's index, and its record names another folder, one that the index does not know either. Whoever made it chose the browser profile it brings, with add-ons, a proxy and tabs. A person's own session that was copied is not held back, because the index knows the original's folder. One that was moved is not either, until the sweep at the next start removes the entry of the folder that is gone. *Not taken:* a sign of its own in each record, which a person's own sessions on a second PC would lack as well.
- **A session's own folders may not be links.** What the browser saves would land somewhere else, and a destroy would leave it there. Such a session is refused.
- **All paths go through `CanonicalPath`.** One folder has one name, however it was written: a substituted drive, a junction, a short name and the `\\?\` prefix are all resolved. Refused are:
  - a network folder or a mapped network drive, because one share that does not answer holds up every session on the PC;
  - a name Windows cannot keep: one that ends in a dot or a space, a device name, a stream, a wildcard.

  A path is judged when it is named, and not again later. A path read back from a record is compared as text and never asks the disk.
- **Nothing expires and nothing is cleaned up.** Only the agent deletes a session, with `browserai_destroy`, or the person does in Explorer. The agent that made a session is told to destroy it when the work is done, and at once when it held a login. BrowserAI cannot know that nobody needs a session any more, and a wrong guess deletes somebody's login.
- **A destroy takes everything else in the folder**, screenshots and downloads too, and says so in its description. It first writes into the record that it began, waits until the last process of the session is gone, and when something is left it names what. If the record itself is still open somewhere, the answer is that the session was not destroyed yet.
- **A folder that was moved is repaired at the next resume. One that was copied is resumed too, and told that it is a copy**, because its purpose and its logins are those of the original. When the drive of the old folder is not there, nobody can tell which of the two it is, and the answer says that. A network path out of a record is not looked at: Windows would sign in to that server.
- **What BrowserAI keeps of the work is in two places only**: its own data folder and the session folders that callers named. What an install changes in Windows and in the AI apps is on [the files page](../docs/reference/files.md).

### Who may use it, and what is written down

- **One conversation uses a session at a time.** The others are refused for as long as that conversation's app is connected, and are told which one has it. When it is gone, whoever names the session next takes it over.
- **The lock is an open file, `browserai.lock`**, and Windows releases it when the process ends, however it ends. Taking a session never waits: the answer says at once who holds it. Named locks are always `Global\`, for the whole PC. A fallback to `Local\` would give two sign-ins two different locks for one folder, and neither would notice.
- **The list of sessions needs no lock.** It is one small file for each session, written beside and moved into place, and one that points at nothing is passed over.
- **Every call is a row in the session's own record**, with its reason and how it ended. Its arguments and its answer are left out, except that a call that failed keeps the error. A look with `browserai_catch_up` is a row too, also while another conversation has the session, so that the record shows who read what. A look starts the idle time anew, as every call does, and does not change when the session was last used.
- **`browserai_close` goes on without its row** when the record cannot be written, on a full disk for example, and says so. Every other call is refused then.
- **What a record says is read as somebody else's words.** A record that holds anything but plain tables is refused, and a read stops at a size that no session reaches.
- **`browserai_catch_up` names kinds of sensitive files, with their folder and number, and not every file.** Only a saved login is named by itself, since it looks like any other `.json`. What the session typed or sent is marked `PLAINTEXT CREDENTIALS`, and what a page showed or served `SENSITIVE`. Its first page holds as many rows as fit in what an app passes on, and the pages after it a hundred. Which rows those are never changes: the error of a failed call can come later, so it is not counted, and it is shortened when the page has no room for it.
- **The record keeps the version of BrowserAI that last served it**, and a resume says when that is another one than now. It is a courtesy and never a refusal.
- **No purpose is lost.** A new one, from a resume or from `browserai_change_purpose`, is from then on what the session is for, and the ones before it stay in the record.

### Files

- **Playwright's file tools read and write only in the session's `output` folder.** To upload a file the agent first copies it there. *Not taken:* opening the project's folder to every tool, which removes a border that an agent would otherwise not cross by mistake, and copying the file for the agent, which hides that there is a copy.
- **`output` is flat, and BrowserAI sorts nothing in it.** A file is where the call put it, and Playwright gives its full path.
- **The browser's temporary files are in a visible `temp` folder in the session**, so that they go when the session goes.
- **`browserai_list` and the page show one and the same measurement of the sizes.** It is taken again when it is older than a minute, and says its age. Adding up a large profile takes long, and two measurements side by side would never agree.
- **The transcript setting is called `transcript`.** It writes `session.md`, a text of what was done. It is not a trace, and an agent that is told "tracing" goes looking for one.

## Opening, closing and ending

### Opening

- **`browserai_init` and `browserai_resume` ask for four settings every time**: `headed`, `transcript`, `captureNetwork` and `idleMinutes`. A setting left to a default is one that nobody thought about, and these four decide what a person sees, what is written down and when the browser ends.
- **A resume of a session that is open already, with the settings it has, changes nothing** and answers that the session is live.
- **With other settings it is held back once, and then BrowserAI closes and opens the browser itself.** Closing loses what is on the page, so the caller hears that first. Only taking the window away goes through at once, because it gives the person their screen back.
- **A session can be a phone or a tablet**, by the name Playwright gives the device, in `device`. A `viewport` beside it is refused, since the two contradict each other, and a name that does not exist is refused with the nearest ones. It is Playwright's imitation in the session's own browser: an iPhone here is not Safari.
- **Tabs come back through the browser's own way of restoring them, in both browsers.** BrowserAI keeps no list of tabs. Chromium is told to continue where it left off, and is started with `--hide-crash-restore-bubble`, so that the tabs also return after a browser was killed. For Firefox a resume starts the browser at once, waits until the reopened tabs have settled, closes the blank page that Playwright opens, and says which tabs came back (`FirefoxRestore`). A browser server that gives no answer is waited for no longer than five minutes. Playwright by itself waits three minutes on a restored page that is dead. This part comes out when Playwright handles it.
- **The profile folder is checked before a browser starts.** A Chromium that a policy of Windows sends to another profile folder is refused, because the session's logins would then lie in a folder that nobody knows of.

### Closing

- **There is one tool to close, `browserai_close`, and after any close the session is closed until a resume.** A browser call never opens it again by itself: the caller would work on in an empty browser and not know why. The refusal gives the cause of the close.
- **Every close is recorded with its cause** (`CloseReasons`): a call, no use for a time, a person who closed the window, a crash, a Windows sign-out, an update. "The browser is gone" is no answer to a model that has to choose what to do next.
- **A browser is asked to close and gets up to a minute for it**, twice the time in which Chromium writes its cookies to disk. Whoever meets a close that is under way waits for it, and only a destroy cuts it short. A browser that is killed loses the last login. When the browser does not confirm that it closed, the answer, the record and the next resume say that something may be lost.
- **An unused browser closes after 10 minutes when it is hidden, and after 60 when it is visible.** The agent sets another number of whole minutes, or `never`, with `idleMinutes`. Longer than usual is held back once. Every call that names the session starts the time anew, and so does a person who types or clicks in the window. One check looks at all visible windows together, without a hook in the keyboard or the mouse (`VisibleInputWatch`). Playwright's own idle time is switched off, because it would end the browser and tell nobody.
- **A session outlives the app that opened it.** An app that crashes or restarts would otherwise take the work with it. The idle time ends what nobody comes back for.
- **While a window is visible, nearly every answer about its session ends with a reminder** to resume without it, unless the person must act in it or asked to keep it (`VisibleWindowReminder`). A window that stays open is in somebody's way.
- **At a Windows sign-out every browser is asked to close**, within the 5 seconds Windows gives. When a person ends the task in the Task Scheduler, Windows gives nothing, and the browsers end with the job.
- **A browser that dies under a session is repaired by a resume**, and by nothing before it.

## Slow calls and calls held back

These two rules are shared word for word with another program that serves the same AI apps, so that a model meets one behaviour. The sentences are in the code (`SlowCalls`, `SettingsHoldBack`), and they and their numbers change only for both programs together, which only the owner can arrange.

### A slow call

- **Every call has an answer within 45 seconds.** The strictest AI app gives up after 60, and an app that gives up tells the model nothing. No app's own limit is changed: some cannot be, and it is the person's setting.
- **A call that takes longer answers `still_running` with a value for `call`**, and goes on. `browserai_wait_for_result` fetches the answer with that value, once. What BrowserAI can wait for itself, a close that is under way or a download, it waits for inside the call.
- **The result is held in memory for an hour, and never on disk**, because an answer can hold a login. The value is 128 random bits and is in no log.
- **The same call sent again on the same connection joins the first one**, while that runs, and afterwards until its result is fetched or the caller makes another call. A model that saw `still_running` often repeats the call, and a second click on "Pay" is not what it meant. Two equal calls that do not follow a `still_running` both run.
- **The work belongs to BrowserAI and not to the conversation.** It holds its session as long as its app is there, or for an hour after somebody last asked for it, and its row in the record gets its end when the work ends.
- **When the background itself does not answer, the relay does**, a few seconds later, and says whether the call was carried out.
- *Not taken:* MCP's progress messages, which do not extend the limit of every app, and MCP's tasks, which the apps do not speak.

### A call held back

- **Only a valid call that a person could regret is held back**, once, before anything is changed. It steers an agent that did not think of something, and stops nobody.
- **The answer opens and ends with fixed sentences and names every reason at once.** To go on, the agent sends exactly the same call again. When it first has to read or ask something, the ending says that instead.
- **The same call is the same tool with the same deciding arguments.** Another wording in `why` makes no difference. When what the call acts on can change, a folder's files for example, its content counts too; of a folder with more than a thousand entries only that it holds more than that.
- **A repeat counts only when it came after the answer went out**, so two calls sent side by side do not confirm each other. A connection remembers what it held back for as long as it lives, and forgets it when the call has gone through.
- **A held-back call is no failure in the session's record**, though the app gets it as an error, so that the model stops and reads it.
- **A refusal is something else.** It says what has to change, and never uses the words of a call held back.

## The browsers and their settings

### Where they come from

- **The full Chrome for Testing always, also for a hidden session**, and Playwright's own Firefox. The headless shell is a different program: it does not even stop a second one from opening the same profile, and it would be a second way for everything to behave. *Not taken:* the person's own Chrome or Edge (`channel: chrome`), whose version moves without us and whose policies are not ours.
- **A browser is downloaded at its first use, once for the PC, and is not in the installer.** Not everybody needs both, and one browser is larger than all the rest together. The revision is the one that belongs to the Playwright shipped. A call waits for the download.
- **A download ends when it stands still, and not when it is slow.** A failed one is told before the next is tried, with a pause of five minutes between, so that a full disk or a blocked address does not become a loop.
- **A whole browser is kept when only a helper program beside it is missing.** What is missing is fetched by itself.
- **`browserai_reinstall_browser` must be told which**: `chromium`, `firefox` or `shared`. It refuses while any session is open and has no way to force it, because the sessions belong to other conversations.
- **Older revisions are removed at each start of the background, and never a newer one** (`RevisionPrune`). A test build beside the installed program would otherwise delete the browsers of the version that a person uses.

### How they run

- **Each session's processes are in a job object of their own**, from the moment they are created, and Windows ends the job when BrowserAI goes. Nothing is ever ended by its name: a `chrome.exe` can be the person's.
- **BrowserAI, its relays, the browsers and the downloads run at a lower priority**, Below Normal for the processor and Low for the disk. What opens for the person, a page or a folder, is at the normal one, and so is an update. An AI's work is not to be felt by whoever sits at the PC.
- **Chromium's sandbox is on**, because an agent visits sites that nobody chose. It is asked for with `--sandbox` on the command line, because an older Playwright ignored the key for it in the configuration.
- **The browser server gets a chosen list of environment variables and not all of them.** A `PLAYWRIGHT_MCP_` variable somewhere on the PC overrules the configuration without a word.
- **Three options of Playwright's are never used.** `--isolated` puts the profile in a folder that goes when the browser closes. `--output-max-size` deletes the oldest files in a folder that the agent chose. `--caps` on the command line overrules the configuration, where every capability is named.
- **The console of a page is kept with its `debug` messages**, which Playwright leaves out by default. They are often what an agent looks for.
- **The configuration is generated for each start, and every key that differs from Playwright's default is written out**, so that a changed default at Playwright changes nothing here.
- **Windows does not open a session's browser again after a restart.** Chromium is started so that it does not ask Windows for that, and in Firefox a setting switches it off. The person's own setting for restarting apps is not touched.
- **A login is written to disk at the browser's own pace.** *Not taken:* shorter times for Chromium's cookies and Firefox's session file, which cost more disk work the whole day for a gain only a crash would show.

### How a site sees them

- **A hidden Chromium names itself as the visible one does.** Its user agent is read off the browser itself (`HeadedUserAgent`). By itself a hidden one says that it is headless, and sites answer it differently.
- **Screen size, theme, language, time zone and pop-up blocking are those of the person's Windows and browser**, because a site should show an AI what it shows the person.
- **A page in Chromium may do what a plain Chromium allows without asking**, as far as Playwright has a name for it, and read the clipboard. Whatever would ask the person is refused, since in a hidden browser nobody can answer. Firefox keeps its own rules, because Playwright cannot set them there.
- **Chromium does not offer to save a password.** It is a window of its own that no agent can answer (`--enable-automation`).
- **`captureNetwork` blocks service workers for that session**, as they fetch past the archive. The setting's description says so.

## The background, the relay and the AI apps

- **There is one small relay for each conversation and one background for the user.** The app starts `BrowserAI.exe --mcp`, which answers the opening and the tool list itself and passes calls on. The background has the sessions, the browsers, the page and the updates. An app ends what it started when it closes, so nothing that must live on may be a child of it.
- **The background is started by the Windows Task Scheduler and by nothing else**, for the same reason. A copy that is not installed starts none by itself.
- **A relay and the background are always of the same build.** Between two versions nobody could say what a call means.
- **One background holds every browser, so its crash ends every session.** That is the price of sessions that outlive their app, and it is accepted. What a crash can cost is the last half minute of new cookies.
- **After a crash nothing starts the background again but the person, from the Start Menu.** Every call is answered at once with what happened. A program that restarts itself after a crash can do so all night. A crash from before the last sign-in to Windows no longer counts, because the sign-in starts a background again. Sleep does not end a sign-in, and a start with Fast Startup is a new one.
- **A sign-in task that a person switched off stays off, also through an update, and the answer names it.** A task that a person deleted comes back when they open BrowserAI from the Start Menu, and not by an update. One that is missing for another reason is made again.
- **A background that hangs is reported after 150 seconds, and only a person ends it**, by starting BrowserAI once more. *Not taken:* a relay that ends it, which would take the browsers of all other conversations with it.
- **They speak over a named pipe that only the same Windows user can open, and whoever connects first looks whose the pipe is.** Windows gives a name to the first who asks for it, so another account can take BrowserAI's. It is then told nothing, and the answer names that account. Which program of the user is at the other end is not checked, as a program of the same user can do everything BrowserAI can.
- **A setting is an argument of the process that uses it, and never an environment variable.** The Task Scheduler starts a process that sees nothing of the installer's environment. Only the installer's own steps read `BROWSERAI_` variables, once, and write them into what they register.
- **The page shows a conversation by its title in the app.** For Claude Code and Codex it is read from the files those apps keep, read only and only while a page shows it (`ConversationReader`). A relay never reads them, and no log names a title.
- **To a model, another conversation is named by its app and its folder**, never by its title or a process number. A title can say what somebody else is working on.

## Setting itself up in the AI apps

- **RegisterAI does it**, a separate program that knows how each app is told of a server. BrowserAI ships its newest release and writes no app's settings itself. The code that asks for it names no app (`NoAppIsNamedTests`), so an app that RegisterAI learns is supported with BrowserAI's next release.
- **An install sets BrowserAI up in every app it finds, for the user.** The page *Your AI apps* can switch an app off, and only that is written down. At each start of the background the apps are brought in line with that choice.
- **There is no setup for one project.** It put a file in a repository that then named a program on somebody else's PC. A project that wants it can name `BrowserAI.exe` in a file of its own, and for that the program's folder is on the user's `PATH`.
- **An entry that is not BrowserAI's own is never touched.**
- **Tools can be approved beforehand, and the person chooses.** While nobody chose, a tool without a rule is approved and a person's own rule stays. Switched on, all are approved, also over a stricter rule; switched off, BrowserAI's approvals are taken away. An app that does not keep an approval is asked once and not again.
- **Settings that cannot be read change nothing in any app.** The page *Your AI apps* then offers to put them back to their defaults, and keeps the file under another name.
- **What RegisterAI answers is shown on that app's card in its own words**, and a failure on the first page too. Nobody has to open a log to learn that an app was not set up.
- **An app's own time limits are never written.** They are the person's.
- **Program and data are in two folders.** An update replaces the whole program folder, and a login in it would be gone. An uninstall asks whether the data goes too, and keeps it when nobody answers.
- **The installed BrowserAI is in one place only**, below the user's local application data, and refuses to run from another (`StandardLocation`). A second copy would have its own sign-in task and its own background beside the first.

## The page

### What it is

- **BrowserAI's page is a tab in the person's own browser.** *Not taken:* a window of our own, and a web view in one. Each has to be built, styled and kept up beside the page, and a browser is there already.
- **It is served by Kestrel without the rest of ASP.NET Core**: an empty builder, handlers written by hand, on `127.0.0.1` only and as long as the background runs. *Not taken:* minimal APIs, controllers and OpenAPI, which add code and memory for a page that nobody else calls.
- **Only the Windows user it belongs to can read it.** The address carries a token that a person's start gets over the named pipe, and the first visit exchanges it for a cookie (`PageGate`). A request with another `Host`, from another site or of another kind than the page sends is refused. The cookie is for one path, which begins with a random name (`PageGate.Name`), and every address of the page is below it: a browser sends the cookies of `127.0.0.1` to every port, so a cookie for all paths would also go to a server that another Windows user runs on the same PC. The name stays with the port, so that an address in a tab or in the history opens again after a restart. *Not taken:* a new name at each start with the last one kept in the browser. Nothing of the page is stored there.
- **Opening the page anew replaces the tabs of an older address.** No page can bring its own tab to the front, so a new tab opens and the old ones stop. Tabs of one and the same address live side by side, as many as the person wants.
- **After an update a notification says so, and no tab opens by itself.** The page shows the notice once. The page of changes lists every release, and its links lead to the files as they were in that release.
- **A folder opens in front of the browser through a `browserai:` link**, which starts `BrowserAI.exe` for a moment. Windows does not let the background bring a window of its own to the front. Such a link carries a token of the running background and never starts one.
- **The trace viewer is Playwright's own, from the program's folder**, on a port and a token of its own. It replays pages that an agent visited, and what runs in them must not reach BrowserAI's page.

### What it shows

- **It shows, and it neither closes nor deletes a session.** To close or delete one is the agent's work, and to delete one by hand is Explorer's. A button for it would end the work of an agent that is not looking.
- **The reasons that agents give are not shown.** They were written for the next agent.
- **It uses four words**: conversation, app, session and browser. Relay and child are the builder's words. Process numbers and command lines are folded away under the details.
- **An error is one sentence that says what to do**, with the raw text under "Show details".
- **The map shows every conversation, however many there are**, with BrowserAI's own card always in view. Below 1,200 pixels it is a list. *Not taken:* a map that shows the first so many and hides the rest: what one looks for is then what is hidden.
- **Processor and memory use is read only while a tab shows it**, so that watching does not become the load. Memory that belongs to one process is exact. Memory that processes share is counted once, and marked "about".
- **Light or dark follows the browser, and nothing is stored in it.** What the page updates by itself leaves the focus and the folded parts as the person had them.

## Updates and releases

### Updating the user

- **Only the background looks for an update, and at most every 10 minutes**, also over a restart. It asks the address that is built in. Only the test pack takes another one at install (`BROWSERAI_UPDATE_FEED`). A development copy looks for none.
- **An update waits** for each session until its idle time is over, for each conversation until it has been quiet for ten minutes, and for every call that is under way. Then every relay is asked, and can say no. **Install now** on the page goes before all of that. The button with the same name in the notification only opens that page.
- **Before anything is ended, BrowserAI looks which programs have its folder open.** One such program makes the installer fail after it has stopped BrowserAI, so the update waits and names the program. **Install now** then closes nothing and names it too: the person closes the program and presses again. A look that did not get to its end counts as such a program, and the third in a row lets the update go on.
- **A session inside BrowserAI's own program folder keeps an update waiting**, because the update would delete it. The page names the folder.
- **An update that failed is tried again later, each time later**, up to 8 hours, and counted for that version alone. A package that could not be handed over is deleted, as a damaged one would fail for ever.
- **There are four notifications**, ready, installing, installed and failed, and each replaces the one before of its kind. Nothing else interrupts a person, except the broken install above.
- **While an update installs, only a new relay is refused**, with the sentence that it is a matter of seconds.
- **The first start after an update sets right what the update cannot**: a sign-in task that the update could not register, and the AI apps.

### Making a release

- **Everything we depend on floats to its newest release, and the build freezes what it took.** The tests decide whether a release goes out, and not whether an update comes in. What a new version breaks is repaired here. *Not taken:* fixed versions that somebody raises now and then, which is how a project comes to be years behind. Only the owner can decide to ship an older Playwright.
- **SQLite is the only fixed version**, since nobody publishes it as a library for Windows that can be linked in. Its source is in `third-party/sqlite` and compiled with the program (`build/Sqlite.targets`). When somebody does publish one, this ends.
- **A release holds only the newest of everything, checked on the day it is cut.** `build/New-Release.ps1` refuses otherwise.
- **A newer Chromium is proposed as a release within a week**, because an AI visits sites with it that nobody chose, and a user gets it only with a new BrowserAI.
- **There is one channel and no test version for users.** A second one needs people who run it, and doubles what is tested.
- **Every package is a full one.** A package of differences saves a download and adds a way to fail that is seldom tested.
- **A release is three files on GitHub**: the installer, the package and the list that the installed programs read. The packages are downloaded where GitHub serves them, and nobody has to keep a server.
- **A version comes from the git tag**, by the rules of semantic versioning. In a clone without tags it would be `0.0.0`, and the build refuses that.
- **The version is final before it is tested.** The changelog is stamped and the commit tagged first, and then the tests run six times, three from each shell, against the very program that ships. One failure stops the release, and after the repair all six run again.
- **The owner gives each release its go, on the day it is cut**, after somebody else has read the text of the release. Nothing publishes by itself, and there is no build server.
- **Only forward.** An older browser throws away a profile that a newer one wrote, and with it the logins. A bad release is followed by a better one.
- **The installer is not signed**, and the README says that Windows may warn. A certificate costs money every year and takes the warning away only after many downloads.

## Security and privacy

- **BrowserAI steers an honest agent and does not hold a hostile one.** An agent runs as the same Windows user and can read the cookies from the disk itself, so a wall inside BrowserAI would only look like one. A mistake is refused all the same, and a defect is still repaired. When somebody proposes a new refusal, the question is which honest mistake it prevents.
- **A session's `profile` folder is closed to other accounts, and the other folders are not.** An agent chooses where a session lives, and in a folder on `C:\` every account of the PC can read. Codex 0.166 can run an agent's commands on Windows under an account of its own, so `output` has to stay readable, with the recordings in it. *Not taken:* closing the whole session, and changing a `profile` folder that is already there, whose rights somebody may have set on purpose.
- **A session folder holds logins, and is treated as a password would be.** The texts of `browserai_init`, `browserai_catch_up` and the tools that save logins say so, because the text a model reads is the only place where a warning reaches it.
- **BrowserAI itself sends nothing to anybody.** It goes out only to ask for an update, and to download one or a browser.
- **There is one log for the program, in the data folder, kept 30 days**, and none for each session. Without `debug` it has only a session's warnings. A page's address is cut down to the site, and typed text, headers and the value of a slow call never come into it.
- **What a new Playwright changes in the tools is read by a person before it ships.** The tests compare it with a snapshot of the tool list, the configuration, the command line and the browsers, and each difference needs a verdict or a review ([how](upstream-review.md)).

## The code and its tests

- **No thread waits.** Every wait is asynchronous, for processes, pipes, locks and files. The few places where Windows offers nothing else have a thread of their own, and are listed with their reason in `build/BannedSymbols.txt`. A new one needs the owner's yes.
- **Whatever lists, creates, deletes or renames files runs on one thread made for it** (`FileSystemThread`), and every statement on a session's record on a thread of that record (`SessionStore`). Windows and SQLite offer these only as calls that wait, and a slow disk would otherwise stop everything else. The lock of a session is never held during a statement.
- **What must survive a crash is written through to the disk**, without flushing the disk itself. A power cut can cost the last rows, and that is accepted, because the conversation is gone then too.
- **A file that is replaced is written beside it and moved over it, and the move waits for a reader to let go.** Windows refuses the move while anyone has the old file open.
- **A folder is deleted through `TreeDelete` only**, which does not follow a link out of the folder and names what it could not remove.
- **A rule that a test or an analyzer can hold is held by one.** The other rules are in [AGENTS.md](../AGENTS.md).
- **TUnit, with a test bench of our own.** The MCP library's test classes know a client and a server, and not a program in between.
- **A switch that only a test or a builder uses is an exception, and is named here**: the other desktop of `JobLauncher.Start`, which keeps the tests' windows off the person's screen, and the arguments `--pipe`, `--write-address`, `--harness-home`, `--report` and `--sweep`. The installed BrowserAI ignores `--harness-home`.
- **The tests install the real installer under another name**, `BrowserAI.app.test`, so that the installed BrowserAI of whoever runs them stays as it is. They show no notification.
- **Every number that somebody chose has a line in [the numbers](facts/numbers.md)**, with its reason and how to check it. A number without one cannot be judged again. Every time stands in one of six classes; a size or a count stays where it is used.
- **The way to the browser server and to the app is our own code** and not the MCP library's. The library starts a server through `cmd.exe`, which spoils arguments and stands between BrowserAI and the process it has to own, and its typed answers drop what they do not know.
- **The newest .NET that is released, also one with short support.** The program carries its .NET with it, so its support ends with our next release and not with Microsoft's date.
- **`docs/` is for whoever uses BrowserAI, and `internals/` for whoever builds it.** A page for users says what is so and links to nothing in `internals/`.

## The licence

- **The source is open to read and use, and not to compete with**, and each version becomes MIT after five years. It is the Functional Source License with five years in place of two, which is why every file names it `LicenseRef-BrowserAI-FSL-1.1-MIT-5yr`: the published name `FSL-1.1-MIT` means the two years.
- **The repository is public**, so that anyone can read what runs on their PC.
- *Not taken:* Apache-2.0 or MIT from the start, with which anyone may sell it the next day, and AGPL, whose rule for services does nothing for a program that runs on the user's own PC.
- **Code that a generator makes from somebody's data may ship**, with that data's notice beside it.
- **What BrowserAI ships of others keeps its own licence**, and [the list of it](third-party.md) says what each asks.
