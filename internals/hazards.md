<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# What can still go wrong

This page lists what can still go wrong with BrowserAI, so that a builder knows it before touching that part and does not have to find it out from a user.

Every risk has the same four points: what somebody notices, when it happens, why it stays, and what softens it. "Accepted" means that the owner knows it and chose to live with it; ask before you build something against it. Where a risk waits for another project, [the to-do list](../TODO.md) says what to look for.

**Keep it up to date.** When a change takes a risk away, take it off this page in the same change. When you find a new one that stays, add it here with the same four points. What a test already prevents does not belong here.

The five that can cost a user the most:

- [A failed update can delete BrowserAI](#a-failed-update-can-delete-browserai)
- [A browser that is killed loses what it wrote last](#a-browser-that-is-killed-loses-what-it-wrote-last)
- [When the background crashes, every session ends at once](#when-the-background-crashes-every-session-ends-at-once)
- [A web page can put its own words in front of the model](#a-web-page-can-put-its-own-words-in-front-of-the-model)
- [A second file with the same name replaces the first](#a-second-file-with-the-same-name-replaces-the-first)

| Subject | |
|---|---|
| For users | [Updates and installing](#updates-and-installing), [AI apps](#ai-apps), [what is lost when something ends](#what-is-lost-when-something-ends), [web pages](#web-pages), [files](#files) |
| On the PC | [Windows on the screen, and other accounts](#windows-on-the-screen-and-other-accounts), [session folders and locks](#session-folders-and-locks) |
| For builders | [Building and testing](#building-and-testing) |

## Updates and installing

### A failed update can delete BrowserAI

- **You notice:** no AI app can start BrowserAI any more, and `%LocalAppData%\BrowserAI.app\current` is gone. An uninstall fails too.
- **When:** another program holds a file of the new version for more than about 30 seconds while the update puts it in place. A virus scanner or a backup can do that. Velopack has moved the old version aside by then, and deletes it when it gives up.
- **Why it stays:** the fault is in Velopack 1.2.161. The repair is merged there, and no stable release has it yet.
- **What softens it:** `InstallFolderLook` first looks for programs that hold something in the program folder, before anything is ended, and the page names them. Running the installer again puts BrowserAI back, with the sessions, logins and settings that were there. [The guide](../docs/guide/troubleshooting.md#browserai-is-gone) tells a user so.

### A fix for a browser waits for a new BrowserAI

- **You notice:** nothing. The browser that an AI visits sites with has a known hole for longer than the user's own browser.
- **When:** after every security release of Chromium or Firefox, until a BrowserAI with a newer Playwright is out and installed.
- **Why it stays:** each Playwright version works with exactly one build of each browser, so BrowserAI cannot take a newer browser alone.
- **What softens it:** the daily look at the upstreams proposes a release within a week of a newer Chromium. An installed BrowserAI looks for an update every ten minutes and installs it as soon as nobody uses it. A session that never closes by itself, or a call that runs, holds it back; then the page offers to install it now.

### A downloaded browser is known by its site and not by its content

- **You notice:** nothing. The browser works, and it is another one than Playwright made.
- **When:** somebody broke into a site that the browsers come from, or a program made Windows trust a certificate of its own and sits between the PC and that site.
- **Why it stays:** Playwright names no checksum for its downloads, and BrowserAI records none.
- **What softens it:** `installer-guard.cjs` takes a download only from the sites that Playwright names, or from the address where one of them sends it, and only through an encrypted connection. So a stranger's network or proxy cannot do this.

### On a full disk an update asks for administrator rights

- **You notice:** a Windows prompt for administrator rights that makes no sense. Both answers leave the old version in place.
- **When:** the update was downloaded while there was room, and the disk is full when it is put in place.
- **Why it stays:** Velopack 1.2.161 takes "the disk is full" for "I may not write here". BrowserAI does not ask how much room there is, by decision.
- **What softens it:** nothing is lost, and the update can go on once there is room.

### Going back to an older version can cost logins

- **You notice:** after going back, sites in Chromium sessions ask for a login again, or a Firefox session does not open.
- **When:** somebody installs an older BrowserAI by hand, with browsers older than the ones that last used the sessions. Chromium signs out for good, on a PC that a company manages or that has a work account in Windows. A Firefox session opens again once the newer version is back.
- **Why it stays:** accepted. A browser does not read what a newer version of itself wrote.
- **What softens it:** no update ever goes back by itself: `VelopackUpdateClient` refuses a lower version and so does `build/release/Test-ReleaseVersion.ps1`. To take something back, the old code goes out under a higher number. [The guide](../docs/guide/updates.md#go-back-to-an-older-version) warns a user.

### A conversation that starts during an install can be without BrowserAI

- **You notice:** the agent has no BrowserAI tools, or the app shows the server as failed.
- **When:** the conversation starts in the seconds in which an install or an update replaces the program. The program folder can be gone for up to about 30 seconds.
- **Why it stays:** there is no program to start in that moment, and most AI apps do not try again by themselves.
- **What softens it:** a relay that does start gives the tool list without the background, and answers a call at once with the news that an update is being installed. A new conversation has the tools; in Claude Code `/mcp` and *Reconnect* does it too.

### A second copy in another folder breaks the entry in Windows' list of apps

- **You notice:** after one of the two is uninstalled, the other is no longer among Windows' installed apps.
- **When:** somebody installs BrowserAI a second time with `--installto` and another folder.
- **Why it stays:** Velopack keeps one entry for each app id, and both copies have the same one. One copy for each user is the only supported form.
- **What softens it:** a copy in another folder is set up in no app, and says so at each start. The installer of the test suite has an app id of its own, `BrowserAI.app.test`, so a test run never touches a real install.

### After a release GitHub can serve the old update feed for some minutes

- **You notice:** a PC that looks for an update finds none, or a check of the release passes on the feed of the version before.
- **When:** in the first minutes after publishing. The answer has status 200, so only its content tells the two apart.
- **Why it stays:** it is GitHub's cache.
- **What softens it:** every PC looks again ten minutes later. The release check reads the feed until it names the new version, as [the release page](releasing.md) says.

## AI apps

### Codex does not start BrowserAI again after an update or a crash

- **You notice:** in a Codex conversation that was open, every call to BrowserAI answers `Transport closed`, for the rest of that conversation.
- **When:** the relay of that conversation ends: at an update, or when it is ended from outside.
- **Why it stays:** Codex [starts a server again](facts/ai-apps.md#it-does-not-start-an-ended-server-again-in-the-same-thread) only at a reload or in a new conversation. BrowserAI cannot reach a conversation whose relay is gone.
- **What softens it:** an update waits until a conversation has been quiet for ten minutes. The page and the message after an update say to start a new conversation (`RelayReconnect.NewConversation`). The session is not lost: the new conversation resumes it.

### A project's own file that names BrowserAI can start nothing

- **You notice:** BrowserAI is missing in one project and works in all others.
- **When:** either the file names `BrowserAI.Server.exe`, a program that no longer exists; or it names plain `BrowserAI.exe`, and the AI app was already running when BrowserAI was installed, so it does not know the new search path yet.
- **Why it stays:** BrowserAI does not change a file in somebody's project. The case with the search path was read in the code and not tried.
- **What softens it:** [the guide](../docs/guide/ai-apps.md#project-files-that-name-browserai) says what to write in the file. Closing the app and opening it again gives it the search path.

### The result of a slow call can be lost when the app stops waiting

- **You notice:** the agent asks for the result of a slow call and is told that there is none.
- **When:** the app gives the call up in the moment in which the result is being delivered, and does not cancel it. A result can be fetched once.
- **Why it stays:** MCP has no receipt. The relay tells the background what it wrote to the app (`RelayProtocol.ResultReceived`), and cannot know that the app still read it.
- **What softens it:** the work itself is done, and the session's log, which `browserai_catch_up` reads, says how the call ended.

### Setting BrowserAI up in Codex can drop a comment from the person's settings

- **You notice:** a comment that stood beside a server in Codex's `config.toml` is gone.
- **When:** BrowserAI makes its entry for the first time, or takes one over. Codex's own command writes it and rewrites the tables of the servers.
- **Why it stays:** it is what Codex does with `codex mcp add`. Writing the file ourselves would mean keeping up with its format.
- **What softens it:** later changes go another way, through Codex's app server, and keep everything but a comment inside BrowserAI's own `args` or `env`.

### Claude Code that exists only as a VS Code extension was never tried

- **You notice:** perhaps that Claude Code is not found, although its extension is there.
- **When:** on a PC that has the extension and not the program.
- **Why it stays:** it needs a PC or a Windows account with only the extension, and there was none.
- **What softens it:** RegisterAI, the program that BrowserAI sets itself up with, looks in the folder of the extension, and its own tests cover that.

## What is lost when something ends

### A browser that is killed loses what it wrote last

- **You notice:** a site asks for a login again that was made just before.
- **When:** the browser is ended without being asked to close: BrowserAI crashes, somebody ends it in the Task Manager or the Task Scheduler, the power fails, a close takes longer than its minute, or BrowserAI is uninstalled or installed over while the browser is open. Velopack ends every process of the program folder before BrowserAI's own part of an uninstall or an install starts, so nothing of BrowserAI's can close the browser first. The table was measured with browsers that were ended. A power failure can take more, and was not tried.

| What | Chromium | Firefox |
|---|---|---|
| Cookies | of the last 30 seconds | of the last 2 seconds |
| `localStorage` | of the last second | of the last 5 seconds |
| IndexedDB | nothing | nothing |

- **Why it stays:** the browsers write in their own rhythm. For Chromium's `localStorage` a switch makes it faster (`BrowserConfiguration.AggressiveDomStorageFlushingSwitch`), for its cookies there is none.
- **What softens it:** every ordinary end asks the browser to close first: a close, a countdown, a resume with other settings, an update, signing out of Windows. The times are in `SessionTimes`. When the browser did not confirm its close, or had already gone, the answer and the next resume say what may be lost. One that crashes after it was asked, and whose browser server then answers as if all went well, is still said to have closed.

### A new Chromium session that is killed in its first ten seconds loses its tabs

- **You notice:** the session comes back with an empty window.
- **When:** the browser is killed before Chromium has written its settings file for the first time. Without that file it takes the profile for a new one.
- **Why it stays:** accepted. Writing the file ourselves would mean making up what Chromium puts in it.
- **What softens it:** nothing that was already on the disk is lost, so a login stays. Afterwards the tabs do come back, which `SessionCloseTests.AResumeAfterTheBrowserWasKilledReopensTheTabsItHadOnDisk` holds.

### When the background crashes, every session ends at once

- **You notice:** all browsers of all conversations are gone, and every call answers that BrowserAI crashed and that only a person can start it again.
- **When:** the one background process ends unexpectedly or is ended by hand.
- **Why it stays:** accepted. One process holds everything, so that nothing is ever left behind: its job objects end every Node and every browser with it. It does not start itself again, because a program that crashes at every start would then go on all night.
- **What softens it:** sessions can be resumed after a start from the Start Menu, with the loss of [the section above](#a-browser-that-is-killed-loses-what-it-wrote-last). When Windows signs out, the background closes its browsers first, in the five seconds Windows gives it. That was tested with the message Windows sends and not with a real sign-out.

### A browser that is set never to close stays after its conversation

- **You notice:** a browser window, or a hidden browser, that belongs to a conversation of long ago. It takes memory, keeps its session in use, and holds updates back.
- **When:** only for a session opened with `idleMinutes` set to `"never"`.
- **Why it stays:** it is what was asked for: somebody may be working in that window.
- **What softens it:** BrowserAI looks every 15 seconds whether the browser is still there, and lets the session go when it is closed. The next conversation can take the session over. The page shows what holds an update back, and *Install now* goes past it.

## Web pages

### A web page can put its own words in front of the model

- **You notice:** an agent that does what a web page says instead of what it was asked.
- **When:** at any page. The text of a page is part of what an agent reads, and a page can also offer tools of its own, whose names and descriptions the page writes.
- **Why it stays:** accepted. An agent that may not read the page can do nothing with it, and BrowserAI does not judge text.
- **What softens it:** a page's tools stand in the snapshot under "page-provided, untrusted". They never become tools of BrowserAI: only `browserai_page_tool` calls them, one at a time. [What a user should know](../docs/reference/page-tools.md#do-not-trust-it) is in the documentation.

### The same page tool can be another page's after a navigation

- **You notice:** a page tool that does something else than the agent read about.
- **When:** the tab went to another page between the snapshot and the call, and both pages have a tool of that name.
- **Why it stays:** the name is looked up at the moment of the call, which is the only thing Playwright offers.
- **What softens it:** the argument `page` of `browserai_page_tool` refuses the call when the tab is elsewhere. An agent that leaves it out has no such check.

### A page's tool can go on after BrowserAI gave up on it

- **You notice:** the call is answered with a refusal after 20 seconds, and the page does the work later all the same.
- **When:** a page tool takes longer than `SessionTimes.PageToolBudget`.
- **Why it stays:** nothing can stop a page's own code but leaving the page or closing the tab.
- **What softens it:** the answer says that the tool may still be running, and what ends it. The session can be used on.

### A site can tell a hidden Chromium from a visible one

- **You notice:** a site that refuses a hidden browser and accepts a visible one.
- **When:** the site asks for the detailed client hints. The full version list, the platform version and the architecture come back empty in a hidden session.
- **Why it stays:** accepted. A hidden Chromium would name itself `HeadlessChrome`, so BrowserAI gives it the user agent of a visible one, and that switch empties the detailed hints (checked with Chromium 160).
- **What softens it:** the user agent and the ordinary hints are the same in both, which `HeadedUserAgentTests.AgainstARealChromiumAHiddenSessionSendsTheHeadedUserAgent` holds. A session can be opened with a visible window.

### A page that a resume brings back can first see the PC's own time zone or language

- **You notice:** a site that shows the wrong time or language after a resume.
- **When:** the session names a `timezone` or a `locale`, and a page's first script runs before Playwright has put it in place. In a test that was so for 6 of 30 pages.
- **Why it stays:** Chromium 160 has no switch that sets either from the start.
- **What softens it:** the language that a site gets in the request is right from the start (`BrowserConfiguration.AcceptLanguageSwitch`), and a reload puts the rest right.

### Chromium's network process runs without its sandbox

- **You notice:** nothing. A fault in Chromium's network code would reach further than it could with that sandbox.
- **When:** always. Playwright starts Chromium with `--disable-field-trial-config`, which leaves this one sandbox off. An ordinary Chrome has it off as well by default.
- **Why it stays:** accepted. If Playwright drops the switch, or Chromium turns the sandbox on by default, act: the browser's folder then needs read rights for the two groups *All application packages* and *All restricted application packages*. Without them Chromium goes on without the sandbox and says nothing.
- **What softens it:** the sandbox around the pages themselves is on. [The page on Chromium](facts/chromium.md) has what is known about it.

## Files

### A second file with the same name replaces the first

- **You notice:** an earlier screenshot, PDF or download is gone.
- **When:** an agent gives the same `filename` twice in one session.
- **Why it stays:** accepted. BrowserAI passes arguments on as they are, and Playwright declined an option that keeps both ([microsoft/playwright#42496](https://github.com/microsoft/playwright/issues/42496)).
- **What softens it:** the answer of `browserai_init` says that a name that exists is overwritten. `FlatOutputTests.ASecondFileWithTheSameNameOverwritesTheFirstAndNothingSuffixesIt` shows how it goes.

### A file name that Windows does not keep is reported as written

- **You notice:** the answer says that the file was saved, and there is no file, or it has another name.
- **When:** `filename` is the name of a device, such as `NUL.png` or `COM1.txt`, or ends in a dot or a space.
- **Why it stays:** the same decision as above: the argument goes to Playwright as it is.
- **What softens it:** nothing for a file. The folder of a session is checked for these names.

## Windows on the screen, and other accounts

### A visible browser window takes the keyboard

- **You notice:** while you type in another program, a browser comes to the front and your keys go into it.
- **When:** an agent opens a session with a visible window: with Chromium every time, with Firefox now and then.
- **Why it stays:** Node starts the browser, not BrowserAI, and asks for an ordinary window. Playwright has no setting for it, and Firefox 162 has none either.
- **What softens it:** sessions are hidden unless somebody asks for a window, and the description of `headed` tells the agent what a window does.

### Another account on the PC can reach the port of BrowserAI's page

- **You notice:** nothing.
- **When:** more people have an account on one PC, or a program runs under another account. The page listens on `127.0.0.1`, which every account can reach. A program there can use up its 64 connections, so that the page does not open. And while BrowserAI does not run, it can take the page's port. Somebody who then reloads an old tab of the page gets that program's page, which can read BrowserAI's page and press its buttons once BrowserAI has the port again.
- **Why it stays:** accepted. Asking Windows which account is at the other end of a connection was considered and not taken. The page keeps its port because a browser remembers *Always allow* for one address, port included.
- **What softens it:** without the page's token there is no answer but "not found" (`PageGate`). Only the user's own account can get the token, and it is a new one at every start of BrowserAI. A browser does not send the page's cookie to a server on another port, because the cookie is for a path that nobody else knows. BrowserAI starts when the user signs in. None of this gives anyone a way to drive a browser.

### Another account on the PC can keep BrowserAI from working

- **You notice:** every call is answered with the name of another Windows account, and BrowserAI does not start. Or one session does not open, with that name in the answer.
- **When:** a program of another account makes the pipe, the sign-in task or a session's lock under BrowserAI's name before BrowserAI does. Windows gives a name to whoever comes first, and names are no secret.
- **Why it stays:** two processes of BrowserAI have to find each other by a name, and any other program can find that name too.
- **What softens it:** the other program is told nothing, and only learns which account called (`NamedPipes.OpenClient`, `ObjectOwner`). A pipe that its maker keeps busy cannot be asked whose it is: a call then ends after the ordinary wait for a background.

### Another account can read and change what a session wrote

- **You notice:** nothing.
- **When:** a session lies in a folder that other accounts can read, which is so for a folder somebody made on `C:\`. They can then read the screenshots, downloads, page snapshots, transcripts, network recordings and traces in `output`, and some of those hold a login. On `C:\` they can also put files there, and move the whole session folder away and another one in its place.
- **Why it stays:** accepted. Codex 0.166 can run an agent's commands on Windows under an account of its own, and that account has to read `output`.
- **What softens it:** the logins themselves are in `profile`, and one that BrowserAI makes is closed to other accounts (`FolderRights`). One that was there already keeps the rights it had, because somebody may have given them on purpose: that of an older version, of a copied session, or of a folder that held a `profile` before the session. A drive without permissions closes none. [The guide](../docs/guide/privacy.md#what-a-session-folder-holds) tells a user where to keep sessions.

### A browser dies at its start when Windows' room for windows is used up

- **You notice:** a session does not open, and the answer has no reason. Memory, disk and processor look healthy.
- **When:** something on the PC has used up the *desktop heap*, a small piece of memory that all windows of a desktop share. A program that makes windows and never closes them does that. Chromium needs about ten kilobytes of it, and without them it ends with `0x80000003` and writes nothing.
- **Why it stays:** nothing in the program looks for it. Making a window after such a failure would show it, which is what the test suite does (`DesktopHeapProbe`).
- **What softens it:** nothing. Ending the program that took the room, or signing out of Windows, gives it back.

## Session folders and locks

### A slow disk holds up others who open the same session

- **You notice:** after two minutes, the answer that the session is being opened or closed by another BrowserAI.
- **When:** two conversations open one session folder at the same moment, and the disk takes very long over the small lock file.
- **Why it stays:** the lock file has to be on the disk before the next one may look, and Windows gives no way to stop such a write.
- **What softens it:** only that one folder waits. Folders on a network are refused before it comes to this.

### A session follows when its drive letter or link is moved

- **You notice:** files of an open session arrive in another folder, or every call becomes very slow.
- **When:** somebody points a drive letter (`subst`) or a folder link at another place while a session under it is open. When the new place is a server that is gone, each file operation can take 22 seconds.
- **Why it stays:** the folder is checked when a call names it, and not again. Holding the folder open for the whole life of a session would prevent it, and nobody could then delete or rename that folder.
- **What softens it:** the next call that names the folder is checked again.

### A link to a server that is gone makes a call wait

- **You notice:** a call that names a session folder answers after a minute or more.
- **When:** a link somewhere in a local path leads to a network share that does not answer. Windows can take about 22 seconds for each look at a folder or a file under it, and one call looks more than once.
- **Why it stays:** BrowserAI looks at the drive letter, which is local, and has to open the folders to find out more. Looking at every level for a link first would cost every ordinary call.
- **What softens it:** no other call waits for it, though it keeps one of the program's threads until Windows answers. After 45 seconds it answers `still_running`.

### A link in a session's folder can make Windows sign in to another computer

- **You notice:** nothing. Windows signs in to that computer with your account.
- **When:** a folder link inside the session's folder leads to a network share, and a tool is given a name behind that link. Making one takes administrator rights or Windows' developer mode, and a web page cannot do it. With developer mode on, any program that may write in that folder can, also one that its AI app keeps away from the network.
- **Why it stays:** Playwright follows the links in a name before it says whether the file may be used. BrowserAI refuses a name that begins with two slashes by its characters alone (`FileArguments`), and would have to look at every folder in every other name to find a link.
- **What softens it:** a session's folder that came from somebody else is held back once, before it opens.

### An agent in a closed space can write outside it through BrowserAI

- **You notice:** nothing. A file of the agent's own making stands in a folder that its app keeps it out of. That can be the file of the switch for `browser_run_code_unsafe`, or a script that Windows runs at the next sign-in.
- **When:** an AI app lets its agent run commands that may write in the session's folder and in little else. The agent asks a tool for a file in a folder under `output`, and puts a folder link in the place of that folder after Playwright has checked the name and before it writes. It may try as often as it likes. Making such a link takes no special right, and no second account is needed: Codex 0.166 can run them under an account of its own, and an app that takes rights away from the person's own account gives the same.
- **Why it stays:** Playwright checks where a name leads and then opens the file by that name again. A look by BrowserAI before the call would only make the moment shorter.
- **What softens it:** an agent that has only BrowserAI's tools cannot make a link, and neither can a web page. `output` itself cannot be replaced while the session is open, because its Node stands in it.

### A link in a folder that BrowserAI may not open is not seen

- **You notice:** two conversations work in one session folder without knowing of each other.
- **When:** they use two spellings of one folder, and the difference is a link in a folder above it that this account may not open.
- **Why it stays:** refusing such a path would refuse ordinary PCs on which an administrator has closed a folder higher up.
- **What softens it:** the answers of `browserai_init` and `browserai_resume` say that the folder could not be checked. The code calls it `PathVerdict.Unestablished`.

### Two folders whose names differ only in capitals are one session

- **You notice:** a call on one of them is answered about the other, or a resume says that the session is in use.
- **When:** somebody has made Windows tell capitals apart in a folder (`fsutil file setCaseSensitiveInfo`, which also WSL and some developer tools do), and two sessions lie in it as `Test` and `test`.
- **Why it stays:** everywhere else the two spellings are one folder, and an app sends now one and now the other. BrowserAI compares paths without capitals in every place, the lock's name included.
- **What softens it:** it takes both the setting and two such names. Give one of the two another name.

### A session folder from somebody else can bring a prepared browser

- **You notice:** nothing. The browser has an add-on or a proxy that reads what is typed, or it opens pages by itself.
- **When:** an agent resumes a session folder that somebody handed over, and its record names exactly the folder it now lies in, or the folder of a session that this BrowserAI has opened.
- **Why it stays:** the record is an ordinary file, and whoever makes one can write any path into it. BrowserAI cannot tell a profile that was prepared from one that was used.
- **What softens it:** when the record names another folder, or does not say where the session was, the resume is held back once and says what such a session can bring. A folder inside it that is a link is refused, and so is a record that runs something of its own. An agent reads the log and the purpose as somebody else's words.

### A session in the program folder goes with an uninstall

- **You notice:** a session is gone, with its logins and files.
- **When:** BrowserAI 2.1.0 or older made it inside `%LocalAppData%\BrowserAI.app`, and somebody uninstalls BrowserAI or runs the installer of 2.1.0 or older. Or a newer installer or the update from 2.1.0 replaces the program, and the session, or a folder around it that also looks like one, is a folder that the new version has too, such as `current` itself, or one that Windows does not let the hook read in its few seconds, or the installer fails after the hook, or Windows does not start the new program for the hook, or the old one had lost `Update.exe`, `BrowserAI.exe` and `sq.version`, all three.
- **Why it stays:** an uninstall and an installer empty that folder, and the hook has no other place to put a session.
- **What softens it:** no new session is made there, a resume of an old one says to move its folder, and an update that BrowserAI makes by itself waits for it (`InstallFolderLook`). An installer and 2.1.0 do not look. The hook of the new version puts back what they took, tries again what Windows refuses, and names in the log what it could not put back (`ReplacedProgramFolder`).

### A session that arrives in BrowserAI's own folders at the wrong moment can lose files

- **You notice:** a session that somebody moved into `browsers` or `instances` in `%LocalAppData%\BrowserAI` misses files.
- **When:** BrowserAI empties the folder around it while the session still arrives file by file from another drive, and its record is not there yet. Or the move falls into the few milliseconds between the last look of `installer-guard.cjs` and Playwright's own delete.
- **Why it stays:** a folder is known as a session by the files at its root. Until they are there it looks like any other.
- **What softens it:** no session is made there, and a move on one drive is a single step. Every delete looks again at each folder when it comes to it.

### A long job on files holds up every other

- **You notice:** opening a session, or a tab of the page, takes seconds longer than usual.
- **When:** a large session is being deleted. All lists, creations, deletions and renames run one after the other on one thread.
- **Why it stays:** accepted. On one thread a slow disk never holds up the rest of the program. How long the wait can get was not measured.
- **What softens it:** the page does not wait for more than half a second (`ProcessBounds.PageReadPatience`) and then draws with what it has. Measuring the size of folders is cut into pieces, so that other work comes between.

### A session that is moved into a folder in the moment of its delete can lose files

- **You notice:** a session that somebody moved while another one was being destroyed has lost files. Or the destroy was stopped by it, and the last login of the session that was to go is lost too.
- **When:** a person moves a folder in the milliseconds between the look at the names in it and the deletion of the files directly in it, and puts another in its place. Or a session comes in file by file, as a copy or from another drive, and its record is not there yet. The login goes when a session is moved in after the first look: the destroy has cut the browser's close short by then.
- **Why it stays:** Windows has no call that deletes a file only while its folder is still the same one. Holding every folder in turn would need a walk of its own beside the one that all deletes share, for the milliseconds of one folder.
- **What softens it:** `DestroyTool` asks about each folder as it comes to it and keeps every one that has a record's name in it. Nobody can move the folder of the session itself while it deletes, because it holds that one. A copy's original is still there. A destroy that was stopped says that it had closed the browser.

## Building and testing

### A review of an upstream can be signed without a judgement

- **You notice:** nothing, until a changed tool does harm that somebody was meant to see.
- **When:** somebody fills in `upstream/upstream-review.json` without reading what changed.
- **Why it stays:** accepted. `UpstreamReviewTests` and `UpstreamSnapshotTests` fail on a change that nobody wrote about. No test can see whether a person meant it.
- **What softens it:** [the review page](upstream-review.md) says what to look at and what to write down.

### A note of ours can contradict a text of Playwright

- **You notice:** a tool description that says two things that do not agree.
- **When:** Playwright rewords the description of a tool to which `tool-verdicts.json` adds a `note`.
- **Why it stays:** a test can see that a text changed and not that the note no longer fits it.
- **What softens it:** the snapshot shows every changed description, and `ModelSurfaceTests.EveryLoadBearingUpstreamPhraseSurvivesOurRewrite` holds the phrases that matter. Read the notes at every review.

### The tests cannot always see a browser that takes the focus

- **You notice:** the row `foreground lock` in the summary of a test run says that this run did not answer it.
- **When:** the PC has a very long time set in which no program may come to the front.
- **Why it stays:** the setting belongs to the person at the PC, and a test does not change it.
- **What softens it:** the summary says so on every run (`ForegroundLockTests`). Check a change to how browsers are started on a PC with Windows' default.

### Claude Code could open its sign-in page during a test run

- **You notice:** a browser window with Claude's sign-in page, in the middle of a test run.
- **When:** a new version of Claude Code reads another setting than `hasCompletedOnboarding` to know that it was set up. Tests start it with an empty folder for its settings (checked with Claude Code 2.1.278).
- **Why it stays:** the setting is not documented, and showing the page on purpose to test it would put it on somebody's screen.
- **What softens it:** `OnboardedClientConfig.SeedAsync` writes the setting before each start, and `HouseRuleTests.EveryScratchClientConfigurationIsSeededAsOnboardedBeforeTheClientRuns` holds that no test forgets it.

### Small things to know

| What | Why, and what to do |
|---|---|
| `coverlet` reports no coverage at all | It does not work with the Microsoft Testing Platform, which TUnit uses. If you want coverage, use `Microsoft.Testing.Extensions.CodeCoverage`, which TUnit already brings in. |
| JetBrains Rider shows no tests | Turn on *Testing Platform support* in its settings for unit testing, and build the tests once. Visual Studio and `dotnet test` need nothing. |
| The payload holds a package that is not used, `playwright`, of 5 MB | Taking it out would make the payload differ from its lock file, and `build/payload/Build-Payload.ps1` refuses that. It stays. |
| The official MCP conformance tests do not run against BrowserAI | They need a server that speaks HTTP. A bridge would add faults of its own. `RawStdioClient` and `RawPipeClient` in the tests check the wire instead. |
| The command line of the MCP Inspector cannot start `npx` or another `.cmd` file on Windows | Give it `node` and the full path of the `cli.js` you want to start. |
| Firefox's crash reporter and background tasks log "access denied" | They ask to leave BrowserAI's job and may not. That is meant: whatever may leave the job outlives BrowserAI. Do not allow it. |
| One answer of a page can take several times 128 MiB of memory for a moment | A page decides how long an answer is, and the memory is that of all conversations. A longer one is thrown away while it is read (`JsonLinesTransport.LongestAnswer`), and a shorter one is copied on its way to the app. The limit leaves room for a picture of a whole page. |
| A damaged answer of a browser server that names no call leaves its call running | Nothing says whose it was, and a guess could end another call. The caller hears `still_running`, and closing the session ends the call. A damaged answer that names its call ends it at once. |
| The first start of Firefox, and one each month, takes a third of a second longer | Playwright checks the files of Firefox then, and remembers it for 30 days. |
| A BrowserAI process that is suspended while it writes the last log file for ordinary lines keeps those lines of every other process out of the log for the rest of that day | It holds the file's lock. Trying again would cost every line two seconds. Warnings and errors still go into the files behind it. End or resume the process. |
| A sign-in task that you deleted can come back with an update | Only when the first background of that install could not make the folder `background` in the data, because that folder is all that says that a background has run (`SignInTask.NeverHadOne`). Delete the task again. |
| Every version of Firefox leaves five values under `HKCU\Software\Mozilla\Firefox\Launcher` | Firefox writes them, for each folder it was started from. They are small, and the key is not BrowserAI's to clean. |
| The answer that a session is in use can give the purpose it had before | For the moment in which the same BrowserAI process takes the session again. The holder it names is right. Closing it would take a time stamp on the holder's record that matches the lock file. Ask again. |
| `browserai_catch_up` can show a call as `in-flight` that was just answered | The log is written after the answer. The other order would write down a success for an answer that never arrived. A moment later it is right. |
| The last use of a session can lie in the future | The PC's clock was set back while a call ran, and another call on that session was refused during it. The refusal is the newest row of the log, with the time from before. The next call that is written down puts it right. |
| A browser does not arrive where a proxy script of Windows names two different proxies for its download | Playwright's installer takes one proxy for all sites, so BrowserAI gives it the first (`InstallerNetwork`). When that one refuses the other site, the answer names both. Set `HTTPS_PROXY` to a proxy that lets `cdn.playwright.dev` and `storage.googleapis.com` through. |
| `browser_stop_video` can overtake a recording that still waits for `ffmpeg` | Other calls go on while that small program is downloaded, once for each version of it. The stop then answers that no video was recorded, and the recording begins after it. Making the stop wait as well would hold up the end of a recording that runs. Stop it again once `browser_start_video` has answered. |
| A folder beside `%LocalAppData%\BrowserAI` whose name is `BrowserAI.deleting-` and an id of 32 digits is deleted at the next start, without a question | An uninstall gives that name to the data that a person said yes to deleting, and the name is all that tells (`DataRootDisposal`). A mark inside would be gone once a deletion was cut off halfway. Give no folder of your own that name. |
| After an uninstall `%LocalAppData%\BrowserAI.app` can still be there with only `Update.exe` in it | Velopack deletes it with one try, three seconds after it has ended, and a virus scanner or a busy PC can hold the file at that moment. BrowserAI is gone by then. Delete the folder yourself; a new install does it too. |
| A script or test program outside this repository's code can put a terminal window on the screen, also from a hidden desktop | Windows Terminal shows the window of a console program that was started without `CREATE_NO_WINDOW` on the visible desktop. `HouseRuleTests.EveryProcessLaunchInTheTreeSuppressesTheConsoleWindow` reads only what git holds, so set the flag yourself. |
| A test run that is cut off can leave a `pwsh.exe` that never runs and holds a folder | A PowerShell from the Microsoft Store is made first and put in the job after that (`JobLauncher`), because Windows does not start a Store program directly in one. End it by its process id. BrowserAI itself starts no Store programs. |
