<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Changelog

Everything a user of BrowserAI notices, version by version, the newest first. The format is
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the versions are
[semantic](https://semver.org/spec/v2.0.0.html), in three parts. The versions before 2.0.0 are in
[a file of their own](changelog/1.x.md).

**A version is a git tag.** The build takes its number from the nearest `v*` tag, and no file holds
it. The heading of a section has the bare number, the tag has a `v` before it.

**An entry is written together with the change it describes.** `build/release/Get-ReleaseNotes.ps1` refuses
a release whose `[Unreleased]` section is empty. A published section never changes. Its links name
the files of that release, and some of those have moved since. To follow them, read the section at
[the tag of its version](https://github.com/SixFive7/BrowserAI/tags), or under *What is new* on
BrowserAI's own page.

**An entry is one icon, a bold headline of one sentence, and then the details.** The icon says what
the entry is, also when it stands in another group. [`build/release/New-ReleaseNotes.ps1`](build/release/New-ReleaseNotes.ps1)
puts each headline on the release page, with a link to its details.

| Icon | Meaning | Icon | Meaning |
|---|---|---|---|
| ✨ | new capability | 🐛 | fix |
| 🔧 | behaviour or configuration change | 🔒 | security or permissions |
| 🗑️ | removal or deprecation | 💥 | breaking, or the reader must act |
| 📝 | documentation | ✅ | tests and the gate |
| 📦 | packaging, installer, release pipeline | ⚡ | performance |
| ♻️ | refactor with no behaviour change | ⬆️ | dependency move |

## [Unreleased]

## [2.2.0] - 2026-12-31

This version repairs more than a hundred faults, most of them rare. The whole program was read again
for it, from end to end.

**Two things can need you, once.** BrowserAI's own page has a new address, so a link that you saved to
it no longer opens: open the page from the Start Menu. And an agent can no longer run code of its own
on your PC, outside the web page, until you allow it with the switch *Let agents run their own code on
this PC*, under *Your AI apps*. Everything else that an agent does in the browser works as before.

**BrowserAI goes around a fault in .NET 11**, the software of Microsoft that it is built with. When very
much was going on at once, that fault could end BrowserAI, and every browser with it.

**It takes better care of your sessions.** Other people's accounts on your PC, except administrators,
cannot open the browser profile that BrowserAI makes for a new session, which holds its logins. Most USB
sticks have no such protection, and a recording that an agent asks for lies beside the profile and can hold
a login too, so keep a session in your own user folder. Deleting a session leaves the other sessions in its folder alone.
An agent is stopped once before it opens a session folder that somebody else made.

The browsers are those of 2.1.0, so nothing is downloaded again. Your sessions keep their logins.

### Changed

- 📝 **The documentation is written anew: shorter pages, in plain words, one subject each.**
  [Its home](docs/README.md) lists them all. Two pages now say what can go wrong: a folder of
  BrowserAI's own [can hold a session](docs/reference/files.md#the-data), so look before you delete one,
  and a slow call that is [sent again](docs/guide/slow-calls.md#what-happens) after the app has connected
  again runs a second time.

- 🔒 **A page says how to report a security hole without telling everybody.**
  It is [`SECURITY.md`](SECURITY.md). [`CONTRIBUTING.md`](CONTRIBUTING.md) is new too, for whoever
  wants to send in a change.

- 🔧 **No session can be made in the two folders that BrowserAI empties by itself.**
  They are `browsers` and `instances` in `%LocalAppData%\BrowserAI`. A session in there could disappear
  with them. An agent that names such a folder is told to choose another one. A session that is there
  already, or that you move there, is no longer deleted, also not when a download fails or BrowserAI ends.
  Only removing BrowserAI with all its data takes it along, and the question about that says so.

- 🔒 **BrowserAI's page has a longer address, and a link that you saved to it no longer opens.**
  The new part is a random name that belongs to your PC. Your browser sends the page's cookie to
  addresses with that name only, so no other server on this PC can catch it, not even one that
  another Windows user runs. Open the page from the Start Menu, and do so again whenever a link that you
  saved to it does not open: the key that opens the page is new each time BrowserAI starts.

- 🔒 **The BrowserAI that you download takes its updates from GitHub and from nowhere else.**
  At an install you could name another place, with `BROWSERAI_UPDATE_FEED`. A program that sets such a
  variable for you could have done that too. Only BrowserAI's own test copy still listens to it.

- 🔒 **An agent is stopped once before it opens a session folder that somebody else made.**
  Whoever made such a folder also chose its browser profile, which can hold an add-on or a proxy that
  reads what is typed. BrowserAI sees it when it never opened the folder and the session's record
  names another one, or none. A session of your own that you copied opens as before. One that you moved does so
  until BrowserAI starts again, and is held back once after that. A session in which one of the folders
  that BrowserAI makes there, such as the profile, the output or the downloads, is a link to another place
  is refused.

- 🔒 **An agent cannot run code of its own on your PC until you switch that on.**
  The tool `browser_run_code_unsafe` runs code outside the page, as a program of yours, with all your files
  and the network. Until now an agent could use it without asking you, also in an app that keeps its agent
  in a closed space. It is now refused until you switch on *Let agents run their own code on this PC*, on
  BrowserAI's page under *Your AI apps*. A click works at once, in every open session. Everything else an
  agent does in the browser works as before. An agent that may change any file on your PC can still get
  past the switch.

- 🔒 **A session's browser no longer follows a folder link that was made without administrator rights.**
  Some AI apps let an agent change files in one folder only. With such a link, put in place at the right
  moment, that agent could have BrowserAI write a file anywhere in your user folder. Windows now refuses
  these links to the browser and to all that runs with it. You can meet this yourself, when you save or
  open a file in the window of a session's browser and go through a link that you made: choose the folder
  that it leads to. A session, and BrowserAI's own folders, may still lie behind a link. On a Windows that
  does not have this protection the session opens without it, and BrowserAI's log has a warning.

- 🔧 **An agent is stopped once before it makes a session inside another session's folder, or around one.**
  The answer names the other sessions and their folders. In a folder with more than 10,000 files and
  folders, or with one that Windows does not let BrowserAI list, it says that there can be one it did not
  see. Sent again, the call goes through.

- 🔧 **A line from an AI app with anything behind its message is refused whole.**
  The answer is the error `-32700`, and nothing on that line is run. An app writes one message on a
  line, with nothing but white space behind it.

- 📦 **The licences of .NET and ASP.NET Core come along with BrowserAI.**
  Both are part of the program. Their licences, and those of what they hold of others, are in the folder
  `notices` beside it.

- 📝 **"What is new" has every version since 2.0.0, and a link to the older ones on GitHub.**
  The three versions before it are [in a file of their own](changelog/1.x.md), and no longer part of the
  program.

### Fixed

- 🐛 **A fault in .NET 11 can no longer end BrowserAI when many files and connections are busy at once.**
  A crash ends every browser session on the PC. It is rare: we saw it once, with as many sessions and
  browsers open as BrowserAI is made for. .NET is the software of Microsoft that BrowserAI is built with.
  Microsoft knows [the fault](https://github.com/dotnet/runtime/issues/137737) and has repaired it for a
  next version. Until then BrowserAI uses a part of .NET that does the same work without it.

- 🐛 **A link in the notes of an older release opens the file as it was in that release.**
  This is on BrowserAI's own page. A file that was renamed since opened in its newest form, which may
  say something else.

- 🐛 **An agent that gives a session a new purpose on a resume is told that it replaces the old one.**
  `browserai_resume` said that the text was added to what was there, so an agent could write half a
  sentence, and the list of sessions then showed that half alone.

- 🐛 **A browser is reinstalled or cleaned up only when it is certain that nothing runs from it.**
  A program that Windows does not let BrowserAI look at counted as not running.

- 🐛 **A download does not empty the folder of a browser that still runs.**
  When the file that marks a browser as installed was gone, the next download took its other files away as
  well, and so did one that failed, also while somebody was using the browser. Now nothing is deleted while
  a program runs there that Windows can name. The answer says which one, and the browser is downloaded once
  that has ended.

- 🐛 **Typing and clicking in a visible Firefox counts as use.**
  Its window closed when the session's idle time was over, also while somebody was working in it. A
  visible Chromium was never closed that way. In both, a click or a key at the very moment that the time is
  over now keeps the browser open.

- 🐛 **A session keeps running when a helper of its browser ends.**
  When the first page was still opening, BrowserAI could take a helper program for the browser itself, and
  closed the session when that ended. It could also close one when Windows would not say for a moment which
  programs belong to it.

- 🐛 **A browser can be downloaded behind a company's proxy, or with a company's own certificate.**
  The download now uses the proxy and the certificates that are set in Windows, also a proxy that a script
  chooses, and goes past the proxy where Windows does. It knew neither, so on such a PC no browser arrived
  at all. When the proxy asks for a name and a password, the answer says what to set. A proxy or a network
  that gives another file in the place of the browser is refused, and the answer names it.

- 🔒 **The password of a proxy is not repeated when a browser cannot be downloaded.**
  A password in `HTTPS_PROXY` with a character such as `#` or `/` stopped the download, and the whole
  address stood in the answer and in the log. The answer now says how to write such a password.

- 🐛 **Chromium and Firefox can both be missing without the second download failing.**
  On a slow connection the second one waited behind the first until it gave up, and it could end the
  first as well. Now they are downloaded one after the other. A call that waits says so, and shows how far
  its own browser is.

- 🐛 **A download that was broken off does not spoil the next one.**
  What it had left in the browser's folder counted as unpacking that had begun, and a slow download was then
  stopped after an hour.

- 🐛 **When a download fails, the answer has the whole reason.**
  The last words of the installer could be missing, and those say what went wrong.

- 🐛 **A recording waits for the program that writes the video.**
  In Firefox, and for a `.webm` in Chromium, `browser_start_video` failed while that small program was
  still being downloaded. Now the call waits for it, or says why it cannot be downloaded. And an agent is
  no longer told that Chromium needs it for every video: that writes an `.mp4` itself.

- 🐛 **A browser that a reinstall could not delete whole no longer counts as installed.**
  When another program held one file, the rest of the browser was gone and nothing downloaded it again. Now
  the file that marks it as installed goes first. When that one is held, the browser stays as it was. When
  another one is held, the answer names it, and the browser is downloaded again once it is free.

- 🐛 **A reinstall first looks whether it can start the download, and deletes nothing when it cannot.**
  That is so when Node, or a file that Playwright cannot do without, is missing or empty in BrowserAI's own
  folder, when another program holds a file of Playwright there, when nothing can be made in the folders for
  downloads and for browsers, and when there is a session in a folder that the install empties. The answer
  names the file or the folder. A reinstall that is cancelled before it deletes something leaves the browser
  there too.

- 🐛 **When another program holds the browsers' folder, an agent is told so after a minute.**
  Opening a session waited for as long as that took, and called it a reinstall.

- 🐛 **A session keeps the browser that a resume is starting when its app goes away at that moment.**
  This is about Firefox, and about a session that acts as a phone or a tablet. BrowserAI saw no browser yet,
  and ended the session under the resume. Whoever comes back now finds it open, and is told that the browser
  can still be starting.

- 🐛 **A session that is closed or deleted while it opens is not said to be ready.**
  Nor is one that loses its browser server then. The next call on it was refused. A resume of an open
  session whose browser server ends at that moment now starts a new one. And a `browserai_init` that was
  sent again meanwhile no longer makes the session anew after somebody deleted it.

- 🐛 **A resume that hides the window no longer says that the browser was kept.**
  After a restart of the AI app the answer said that nothing was closed, and also that a new browser server
  had started. The second is true.

- 🐛 **A browser that crashes while it is being closed is no longer said to have closed well.**
  The answer was that no browser had started and nothing was lost. It now says that the last logins may be
  lost, and so does the next resume. A call that comes while the browser is still closing is no longer
  promised that its tabs were kept.

- 🐛 **A session's log says how it ended when an agent stops waiting or its app goes away.**
  An opening that was cancelled stood there as still running. A close that was cancelled before it began
  stood there as done. And a session that BrowserAI ended because nobody used it any more could later be
  called one that a crash had ended.

- 🐛 **One session with a damaged record no longer hides all the others.**
  An agent that asked for the list of sessions got an error without a reason. Every call on the damaged
  session did too, and it can now be opened and deleted like any other. And the list says so when a session
  can be missing, because another program has BrowserAI's own note of it open. When Windows lets BrowserAI
  read none of those notes, the agent is told that too.

- 🐛 **A folder stays usable when BrowserAI is ended in the moment that it makes a session there.**
  A file was left beside the session's record, and every later `browserai_init` in that folder was refused.

- 🐛 **A resume of a session that is open says when it was last used, and what its purpose was.**
  It gave the time of the opening, also after many calls. And of two changes of the purpose at the same moment,
  both named the same earlier one.

- 🐛 **A session no longer opens with other settings unasked when two agents come at the same moment.**
  An agent that asks for other settings than last time is told so once, and has to ask again. That was left
  out when another conversation was just changing the purpose of the session.

- 🐛 **An agent that clears up what a destroy left is told to look for another session in it first.**
  A folder that Windows keeps closed to BrowserAI stays, and nobody could see that a session with logins of
  its own lies in it. The answer said that nothing of what stays is a session. It is now told the same of a
  folder with a session from before 1.0.0, which BrowserAI cannot delete.

- 🐛 **A session shows its last use also after the clock of your PC was set back.**
  The list kept the time from before, until the clock had passed it again. The sizes in that list are as old as it
  says, and on BrowserAI's page the CPU figures stay right, the storage page goes on saying how old its sizes
  are, and a tab still says within seconds that BrowserAI has stopped.

- 🐛 **A refused call keeps its session open in every spelling of the folder.**
  With `C:/work` in the place of `C:\work` the browser could close a moment later, and some of those calls
  were missing from the session's log. A call for the browser with such a spelling was told to resume a
  session that was open. It now hears which spelling to use.

- 🐛 **A session as a phone, made over an existing Chromium profile, opens with that profile's tabs.**
  They were lost when the browser still had to be downloaded. `browserai_init` now waits for the browser
  first, as a resume did.

- 🐛 **A link in a session's folder can no longer bring BrowserAI to a standstill.**
  A program that an agent runs can make a link to a folder, and two that lead back up have no end.
  BrowserAI followed them when it looked at what the session holds, and every other session then waited too.
  What lies behind a link is not counted any more. A hidden file in the folder is.

- 🔒 **A page can no longer make your PC sign in to another computer through a file name.**
  When a page talked an agent into a name such as `\\server\share\x.png`, for a screenshot or an upload,
  Windows connected to that computer and signed in with your account, before the name was refused. Such a
  name is now refused at once, in every tool that takes one. A drive letter of your own for a network folder
  is not affected.

- 🔒 **A text in a session folder from somebody else can no longer pass for BrowserAI's own.**
  Whoever made such a folder could write into its record that you had approved something, and an agent read
  that as a line of BrowserAI's. Each such text now stays inside the line it belongs to. A lock file of some
  gigabytes in such a folder is refused, and no longer read into memory.

- 🐛 **A page's own tool can be called by the address of a tab in an isolated context.**
  An agent can say for which page such a tool is meant, and BrowserAI then checks the address. It could not
  read the address of such a tab, and refused the call.

- 🐛 **A browser that lost its session is found in more cases, and never mistaken for another one's.**
  BrowserAI now also ends one of an earlier version, and a Firefox when the data folder is reached through
  a link. A session inside the `profile` folder of another one no longer costs that one its browser.

- 🐛 **A network recording never takes the place of an older one.**
  Its name had the local time and nothing else, and that comes twice when the clock is set back.

- 🐛 **A session opens also when Windows does not say whether its theme is dark.**
  Some companies close that setting. The browser is then light.

- 🐛 **At a sign-out every browser is asked to close at once.**
  They waited until BrowserAI had written a file of its own, and Windows gives only five seconds. A browser
  that is not closed by then can lose the last half minute of its logins.

- 🐛 **A click that opens nothing now tells you why, and what to do about it.**
  A box comes when BrowserAI cannot open its page, for example because its task is disabled, because an
  update is still being installed or because Windows does not open your browser. There is one too for a
  folder on the page that Explorer does not open, and for a click on a notification that did not arrive.
  Before, nothing happened at all.

- 🐛 **BrowserAI's log can no longer fill your disk.**
  A day takes 128 MB at most, and the last quarter of that is for warnings and errors, so that they
  are not lost when something else writes too much. A program on your PC that keeps sending wrong
  requests to BrowserAI's page gets one line a minute.

- 🐛 **BrowserAI's page opens in a browser that holds many cookies of other local servers.**
  A browser sends them all along, and with more than 8 KB of them it showed its own error page
  instead. There is room for 32 KB now.

- 🐛 **An older tab of BrowserAI's page works again when no newer one is open.**
  One from your browser's history, or one that the browser restored, said that a newer tab had
  replaced it, although that tab was closed long ago.

- 🐛 **The CPU and memory figures on BrowserAI's page no longer stop for good.**
  That could happen when an AI app had just lost its connection to BrowserAI and made a new one: the
  figures and charts then stood still until BrowserAI started again. A page that you open after a while
  no longer starts with old figures either, and the CPU chart shows no peak that was never there. And such
  an app no longer stands on the page twice for a moment, nor in what an update waits for.

- 🐛 **In a narrow window, BrowserAI's page shows the CPU and memory of each session too.**
  *Per session* on the home leads to a list when the window is narrower than 1,200 pixels, and the list
  did not have them. They stand with the folder and the size now: open the line under a session.

- 🐛 **BrowserAI's page tells you about your browser's question where you can see it.**
  Your browser may ask whether the page may open BrowserAI, and a line under the first folder button
  says so beforehand. In a narrow window, or with a session chosen on the map, that line was in a part
  of the page that did not show.

- 🐛 **What BrowserAI's page answers to a click stays until your next one, and stays in view.**
  It stood at the top of the page, out of sight when you had scrolled down, and the next change on the
  page took it away. In a BrowserAI that you built yourself, the page also says there when Windows did
  not open a folder. When *Install now* at the bottom of the **Update** page is refused, the reason
  also stands above that button.

- 🐛 **The map on BrowserAI's page keeps the tabs of one VS Code window together.**
  When another conversation had connected between two of them, the window stood on the map twice. The list
  in a narrow window had it right.

- 🐛 **A conversation no longer stays marked *Working* on BrowserAI's page after its call has ended.**
  That happened when you loaded the page during a call that was over within a second.

- 🐛 **The storage page shows the same folder sizes as an agent is told.**
  When an agent asked for the list of sessions, BrowserAI measured their folders again, and an open page
  went on showing the sizes from before. And a session no longer leaves that page while another program has
  BrowserAI's own note of it open. One that is opened while BrowserAI is still measuring is there at once when
  that is done. An agent is told its size as well, also when it has been closed again by then.

- 🐛 **The storage page says so when BrowserAI could not measure your session folders.**
  It said *Measuring the session folders* for good, without a button to try again. And a single folder
  that BrowserAI could not read counted as empty in the sums. They now say *At least* before the size. So
  does everything that tells the size of a folder with one in it that is closed to you: the page, what an
  agent is told of a session, and the question whether an uninstall may delete BrowserAI's data.
  *Measure again* answers at once, also while BrowserAI is measuring already.

- 🐛 **A session inside another session's folder counts once in the sizes on BrowserAI's page.**
  The sums on the home and on the storage page had its files twice.

- 🐛 **What you have open under *What is new* on BrowserAI's page stays open.**
  Every entry folded shut again when an agent opened or closed a browser. A link in it that you reached with
  the keyboard keeps the keyboard too.

- 🐛 **An open tab of BrowserAI's page follows a conversation that you rename.**
  The new name is there within a minute. Before, it came when you loaded the page again or an agent used
  BrowserAI.

- 🐛 **The update page names your conversations, also when BrowserAI needs long to read the names.**
  Two conversations in one folder looked the same there, and you could not tell which one held the update.

- 🐛 **BrowserAI no longer says that an update installs in a moment when that can take ten minutes.**
  Before it installs, it asks every conversation whether it may. When one does not answer, it asks again some
  ten minutes later, and all that time the home, the **Update** page and the notification said *in a moment*.

- 🐛 **The page about your AI apps no longer says that a change worked everywhere when it did not.**
  It named the app where the change had failed right after that sentence. And a switch that you click in a
  second tab while BrowserAI is still busy with another change now gets the answer that BrowserAI did not
  take it. Before, nothing happened and nothing was said.

- 🐛 **On a PC that is very busy, clicks, typing and screenshots no longer fail after five seconds.**
  They are tried for 30 seconds now, and a page gets 75 seconds to open in place of 60. When an action ran
  out of time and may have been done all the same, the agent is told to look at the page before it does it
  again, and so is a later conversation that reads what happened in the session. When the page is the
  cause, a button that something covers for example, the agent hears that after 30 seconds.
  [Calls that take long](docs/guide/slow-calls.md#other-waits) has all the limits.

- 🐛 **The Start Menu no longer closes the browsers of a slow BrowserAI that gives a sign of life.**
  When its page did not come within two and a half minutes, on a very busy PC for example, BrowserAI was
  taken for stuck and ended, with every browser an agent had open. Now that happens only when your click
  gets no sign of life from it in that time. Otherwise a box says that it gave one, that its browsers stay
  open, and what you can do.

- 🐛 **On a very busy PC an agent no longer loses the way to the result of a slow call.**
  After 45 seconds BrowserAI says that a call still runs, and how to fetch its result. When it was more than
  five seconds late with that, the agent heard only that BrowserAI had not answered, and the result stayed
  behind. BrowserAI may be ten seconds late now as long as it shows that it works, which is still in time
  for every AI app. And the time that a call was on its way to BrowserAI now counts in full.

- 🐛 **A warning that came too late to reach an agent is given again.**
  On a very busy PC a warning, such as the one about other settings for a session, could come too late to
  reach the agent. The same call then went through the next time, without anybody having read it. Now the
  agent gets the warning again.

- 🐛 **After an update on a busy PC an agent no longer says that only you can start BrowserAI.**
  Windows can take minutes to start it then, and BrowserAI goes on asking. The agent now hears that
  BrowserAI may still start by itself, and to call again after a minute.

- 🐛 **BrowserAI opens from the Start Menu on a very busy PC too, and a box says that it is on its way.**
  It got 30 seconds to start, and when it needed longer the click ended without a page and without a word.
  It has two and a half minutes now, and after ten seconds a box says that it is not ready yet. Opened
  while the one before it still closes its browsers, it starts too: Windows leaves such a start out, and
  BrowserAI asks again. It also tries again when the task that starts it is missing and Windows is slow to
  put that back.

- 🐛 **An agent no longer asks you to end a BrowserAI that is only busy.**
  When every place for a new connection was taken for a while, or the PC was too busy to look, the agent was
  told that BrowserAI had never opened its connection, and that you had to end it in Task Manager. That
  would have closed every browser. The agent now hears that BrowserAI is slow, and to call again.

- 🐛 **A link to a folder on BrowserAI's page opens the folder on a busy PC too.**
  When BrowserAI did not answer within ten seconds, the click did nothing, and only the log said so. It
  has 30 seconds now.

- 🐛 **A Firefox session, and one that acts as a phone, comes back with all its tabs on a busy PC too.**
  When the browser was slow to start, the answer could leave out a tab that came up late, or keep a blank
  page beside them. BrowserAI waits longer for the tabs then. When the browser does not answer in time, the
  agent hears what BrowserAI does not know, and to look at the tabs. And when you close that blank page
  yourself just then, BrowserAI no longer closes your first tab in its place.

- 🐛 **A new session is in the list also when a virus scanner is slow to let go of its entry.**
  BrowserAI gave up after half a second, and the session was missing from the list until an agent opened
  it again. It tries for 30 seconds now.

- 🐛 **BrowserAI starts also when Windows does not let it list what its earlier runs left behind.**
  It did not start then, although all it wanted there was to clean up. That waits for the next start now.

- 🐛 **A closed session opens again while a virus scanner still reads the files of its last run.**
  BrowserAI writes two small files for each start of a browser, and used their names again. While another
  program had them open, the session could not be opened. Each start has files of its own now.

- 🐛 **A switch on the page about your AI apps no longer turns back for a moment.**
  Very rarely it showed its old position right after you turned it, until BrowserAI had read the
  apps again.

- 🐛 **A trace that BrowserAI needs a second to find opens.**
  Its tab could say for good that BrowserAI is busy, because BrowserAI began the search anew at each try.

- 🐛 **A browser that stands still no longer makes BrowserAI use more and more memory.**
  When a tab with BrowserAI's page takes nothing in for about a minute, BrowserAI ends the
  connection. The tab connects again by itself once its browser wakes up, and shows how things are then.

- 🐛 **A very long text in a refused call no longer fills BrowserAI's log.**
  One such call could write a line of millions of characters. The log now has the first 2,000
  characters of such a text. No other line is longer than one of the log's files, which is 8 MB: the
  rest is left out, and the line says so.

- 🐛 **BrowserAI's log goes on when one of its files cannot be used.**
  When an editor or a backup keeps today's file for itself, the lines go into the next file; they were
  lost before. Once the others are full or in use themselves, BrowserAI comes back to that one. A
  BrowserAI process that stands still while it writes no longer holds up the others. And one old file
  that is open somewhere no longer keeps the other old files from being removed.

- 🐛 **Your browsers stay open when BrowserAI's page cannot start.**
  Before, the Start Menu waited two and a half minutes for an answer, took BrowserAI for stuck and ended it,
  with every browser an agent had open. Now a box says at once that the page could not start.
  The page also no longer waits for a small file of its own that Windows does not hand over.

- 🔒 **BrowserAI sends nothing to a program of another account that took its place.**
  On a PC that more people use, a program of somebody else could wait under the name of BrowserAI's
  background and receive what your agent sends, passwords included. BrowserAI now looks whose program
  it is before it says anything, and that program can no longer act with your rights either.

- 🐛 **When another Windows account has something under BrowserAI's name, the answer names that account.**
  That can be its background, its sign-in task or the lock of a session's folder. The agent was told
  that BrowserAI was not running, or got an error of Windows. It now hears which account it is, where
  Windows tells that, and what you can do.

- 🐛 **An update leaves BrowserAI's task in the Task Scheduler as you set it.**
  It switched a task on again that you had switched off, and made one again that you had deleted. Without
  that task BrowserAI does not come back by itself after an update. Open it from the Start Menu, and enable
  the task first when you had switched it off.

- 🐛 **BrowserAI notices more programs that would make an update fail, before it closes anything.**
  A virus scanner or a backup service that had one of its files open counted as nobody. Your browsers were
  then closed for an update that failed. The **Update** page now names such a program, and *Install now*
  looks for it too. When BrowserAI cannot look at its whole folder it waits as well, and goes on after the
  third time.

- 🐛 **An install and a removal are complete also when a virus scanner has `BrowserAI.exe` open.**
  An install that met one at the wrong moment left out the task that starts BrowserAI. The Start Menu then
  asked you to install again, and your AI apps got no browser. A removal could leave BrowserAI in your AI
  apps, and its task and its data on your PC. On a slow or busy PC a removal could leave the task as well. It
  now waits for Windows and for your AI apps as long as the uninstaller lets it.

- 🐛 **BrowserAI starts by itself also after an install on a slow or busy PC.**
  The installer gives BrowserAI 30 seconds to set itself up. Your AI apps came first, and when they took
  that long, the task that starts BrowserAI was never made. The Start Menu then asked you to install again,
  and your AI apps got no browser. The task now comes first, and with it what else only the installer does:
  the notifications, the folder links and your PATH. An app that was not reached in time is set up when
  BrowserAI starts. The installer also counts the seconds that a busy PC takes to start a program. If the
  task is missing all the same, opening BrowserAI from the Start Menu makes it.

- 🐛 **An AI app that was too slow while BrowserAI set itself up gets it a little later.**
  On a busy PC an app can take too long to answer. It then had no browser until the next start of
  BrowserAI, which can be days away. BrowserAI now looks again after ten minutes, and then after longer
  pauses, until the app is set up. It does so too after you turned a switch on the page, and when another
  program had BrowserAI's settings open at a start. What a failed click left on the page goes once the app
  is as you asked.

- 🐛 **After an update, BrowserAI starts again by itself on a very busy PC too.**
  It asked Windows for that during one minute, and only after it had shown its notification, which could
  use up most of that minute. It now asks at once, beside the notification, and for ten minutes.

- 🐛 **An update waits for a session that was made inside the program folder that it replaces.**
  An install empties that folder, `%LocalAppData%\BrowserAI.app\current`, and the logins of such a session
  went with it. The **Update** page now names the session's folder. Move that folder to another place, once
  its browser is closed and the conversation that used it has ended, or let an agent destroy the session,
  and the update goes on. Nothing is installed before BrowserAI has looked for such a session in the whole
  folder. BrowserAI 2.1.0 does not look yet, so the update to this version takes such a session along and
  puts it back in its place at once. The installer does the same when you run it over the BrowserAI that is
  there, also to repair one that misses files. When something else has that place, the session gets a folder
  beside it, with a number such as ` (2)` behind its name. Neither can do that in every case, so move a
  session that you know of out of that folder first.

- 🐛 **Your data is no longer left half deleted when you remove BrowserAI.**
  With many files the deletion ran out of time, stopped half way, and nobody was told. BrowserAI now puts
  the folder aside in one step before it deletes it, and a later install deletes what the time did not
  reach. A part that another program has open stays whole where it is, and a box names the folder at once.
  The question itself waits about half a minute, and without an answer everything stays.

- 🐛 **BrowserAI ends when another program asks it to, and a sign-out meanwhile still closes every browser.**
  It wrote down that it had ended and ran on, so a crash after that had no explanation. And at a sign-out
  during a stop, Windows did not wait for the browsers that were being closed.

- 🐛 **An update that installs by itself does not cut off an AI app that has just connected.**
  An app that connected in the last moment before the install lost its first call. *Install now* does not
  ask such an app, but tells it about the update as it tells the others, and gives it the same moment to
  end. Before, that one could still open a browser, and lost it a moment later. The notification after
  the update counts such an app too when it says how many conversations have to connect again.

- 🐛 **An update that installs by itself waits for a call that goes on after its conversation has closed.**
  When you close a conversation while a browser is being reinstalled for it, the reinstall goes on. An
  update could stop it half way. *Install now* still waits for no call.

- 🐛 **What you change on BrowserAI's page while it is being installed stays.**
  When the installer had to wait too long for the page, it wrote back the settings it had read before.

- 🐛 **BrowserAI no longer undoes a change that another program makes to your PATH at the same moment.**
  That could happen at an install and at an uninstall, which add its folder and take it out. A PATH that
  is not stored as text stays as it is too, and a folder with a semicolon in its name is no longer added
  again at each update.

- 🐛 **BrowserAI leaves `browserai:` links alone when they belong to another program by then.**
  Installing and updating took them over, and removing BrowserAI took parts of that program's registration
  away. A folder button on BrowserAI's page may then open nothing: open the folder that stands beside it in
  Explorer yourself. Removing BrowserAI leaves the clicks on notifications alone in the same way.

- 🐛 **An update no longer ends a browser that is still saving what is open in it.**
  *Install now* gave all sessions one minute together, and installed after that whatever still ran. It now
  installs once every session is closed. When that takes more than 15 minutes it installs nothing, and the
  page names the sessions that are still closing. A session that an agent was just opening is not opened any
  more: its browser would have run beside the installer. And an update that installs by itself waits until an
  open browser has closed, also on a PC that is so busy that BrowserAI sees late that you still use its window.

- 🐛 **BrowserAI's home no longer says that it was updated when the update failed.**
  It could say so of the version from before, which had been started again.

- 🐛 **Install now no longer fails when a newer version has just taken the place of the one you see.**
  The older package was gone by then. The click now installs nothing and closes nothing, and the answer
  names the version that waits: click again to install that one.

- 🐛 **A notification of BrowserAI no longer stays or comes back after it stopped being true.**
  *Ready to install* could take the place of the one that says that the install failed. The one that asks
  you to install BrowserAI again stayed after you had done so. And when Windows did not answer for a while,
  one that BrowserAI had removed could still appear.

- 🐛 **Removing BrowserAI waits for the background that is running.**
  When one had just ended and the next one had begun, it took the end of the first for that of the
  second, and removed the program while that one was still closing its browsers. A disk that does not
  answer no longer makes it wait longer than the 45 seconds it has for this.

- 🐛 **BrowserAI goes on looking for updates after your PC's clock was set back.**
  The next look moved as far away as the clock went back.

- 🐛 **After a crash, BrowserAI opens at your first click in the Start Menu.**
  When an AI app was just reading why BrowserAI was gone, that click ended without a page and without a
  word.

- 🐛 **A folder button on BrowserAI's page tells you when BrowserAI did not answer.**
  On a very busy PC the folder could stay away without a word. A box now says so, and that you can choose
  the folder again.

- 🐛 **A click in the Start Menu opens BrowserAI also when Windows is slow to start it.**
  Now and then Windows starts BrowserAI and says so too late. The click then ended with the message that
  Windows did not start it, and a second click worked.

- 🐛 **BrowserAI's page keeps its address when your PC is busy.**
  When the file with that address took more than five seconds to read, the page got another one. A tab that
  was open and a link that you saved then never worked again, and your browser asked anew whether the page
  may open a folder. BrowserAI now waits half a minute for that file.

- 🐛 **The browser calls of one session now run in the order the agent sent them.**
  An agent that sends a click and the typing after it side by side could have the typing done first,
  with two good answers. Calls of different sessions still run beside each other.

- 🐛 **An AI app that speaks an older version of MCP can connect.**
  BrowserAI answered every app at version `2025-11-25`, and an app that did not know it ended the
  connection. It now answers at the version the app asks for, from `2024-11-05` on.

- 🐛 **A request with an id that BrowserAI cannot take gets an answer.**
  An id is a string or a whole number of 64 bits. A request with any other id got no answer, so the
  app waited until its own limit. Now it gets the error `-32600`, with its id when that is a number and
  with `null` otherwise.

- 🐛 **A slow call whose result came at an awkward moment no longer loses it.**
  When BrowserAI's background took a little too long over an answer, the conversation got a sentence in
  its place, and a result that came just after that was thrown away. BrowserAI now keeps a result
  until your AI app has it, so the next `browserai_wait_for_result` gets it, also from another
  conversation. A call that runs while your PC sleeps is no longer given up when the PC wakes. And a
  call that is sent while the session's browser server ends, or whose answer arrives damaged, gets an
  answer: it stayed `still_running` for ever and held updates back.

- 🐛 **A slow call that is sent again gets the right answer, also when another call is sent with it.**
  After `still_running`, an agent could send a navigation and a snapshot side by side and get the
  snapshot from before that navigation. The same went for a snapshot that it asked for again after it had
  sent a snapshot and a navigation in one turn. In the other order, a click could be made twice.

- 🐛 **The result of a slow call is gone once its session is destroyed.**
  A call that had waited long for BrowserAI to start could keep its result for an hour. So could one that
  was still running when the session was destroyed, and one that wrote the session's folder in another way.
  A `browserai_init` or `browserai_resume` no longer says that its session is ready when that was
  destroyed meanwhile.

- 🐛 **After a crash of BrowserAI the agent hears that it crashed, and which log file says so.**
  When your PC had slept since you signed in, the agent was told that BrowserAI was not running. And a
  conversation that was open past midnight named the log file of the day it began. The same goes for the
  sentence that BrowserAI does not answer any more. A conversation that asks days after the crash now
  names the time of the crash too, and no longer the time at which it asked. When no conversation was open
  at the crash, it says that it only knows when BrowserAI was found gone. On a day with more than one
  log file it names them all, also when one in between is missing. And when another program had the file
  open in which BrowserAI notes that it runs, no crash of that BrowserAI was named. It now goes on trying
  to write that file. A conversation that noted a crash late could also do so in the file of the BrowserAI
  that you had started since. It no longer does. And a sign-out is no longer called a crash when another
  program had that file open for a moment.

- 🐛 **A clock that is set back no longer keeps an update waiting.**
  A conversation counted as busy until the clock had caught up with its last call.

- ⚡ **Very large answers of a page arrive sooner.**
  BrowserAI looked for the end of an answer from its first letter again at every piece that came in.
  An answer of 20 MB waited about seven seconds for that, and now it is a fraction of one. And the
  memory that such an answer took is free again once your AI app has it. BrowserAI kept it until the
  conversation ended.

- 🐛 **`browserai_list` and BrowserAI's page give the sessions by the path of their folder.**
  Their order looked random, and on the page it could change when another session opened. The page
  **Storage** still begins with the largest. A `browserai_reinstall_browser` that is refused names the open
  sessions in that order too.

- 🐛 **The log of an open session has the calls to it that BrowserAI refused.**
  A `browserai_close` without its reason, or with an argument it does not take, left no trace there. The
  same went for BrowserAI's other tools, and for a resume, a destroy or a change of the purpose by a chat
  while another one had the session open. So the next agent could not see that somebody had tried.
  A resume that is held back before the session opens, such as one of a session that somebody else made,
  is in BrowserAI's own log alone.

- 🐛 **When a session cannot be opened, the answer and the session's log say the whole reason.**
  The answer could name the program that did not start without what Windows said about it. The log had a
  .NET exception with its stack, and an agent that read the session back got all of that. Both now have
  the reason and what caused it, in words. The exception is in BrowserAI's own log. A resume whose session
  closed while the browser was starting is no longer in the session's log as one that went well.

- 🐛 **What the agent reads about its calls and about who has a session is right.**
  The introduction it gets said that every call takes a reason, `why`. Only the calls to an existing
  session do. An answer about a session that is in use, or the history of one, no longer says which
  program started it: that was a program of Windows. And a question that BrowserAI asks once before it
  goes on, such as whether to use a folder that holds files, counts as asked for the conversation that
  read it. A conversation that takes a session over hears that another one made it, and a resume that
  closed a session and could not open it again says that it is closed now. The description of
  `browser_tabs` says that a session with `captureNetwork` takes no `isolatedContext` but `default`.

- 🐛 **BrowserAI ends at once when a session's browser server has already ended.** At its end, an
  update and an uninstall it asked that server to close the browser, and waited a whole minute for
  an answer that could not come.

- 🐛 **The log names the whole time that BrowserAI waited for its background.** It could say that no
  answer came within 0 seconds.

- 🔒 **A web page can no longer pass for another one through its title when a tool of a page is called.**
  The call is refused when the list of tabs does not say for certain which page is in front.

- 🔒 **Other accounts, except administrators, can no longer open a browser profile that BrowserAI makes.**
  A session in a folder that others can read, such as one made on `C:\`, let them into the browser's
  profile: what sites keep there to know you, and in Firefox the cookies as well. The folder `profile`
  is now open to your account, Windows and the administrators only, on a drive that has permissions. What the
  session writes for the agent, such as screenshots and downloads, keeps the permissions of the folder around
  it. That can be a login too, in a network recording or in a login that an agent saved to a file, so keep
  the whole session in your own user folder when other people use the PC. A session you already have stays as it is, and so does a folder `profile` that was there before the session: to
  protect those logins, copy the session's folder into your own user folder and delete the old one.

- 🐛 **A session on a drive that is not connected stays in the list.**
  So does one whose folder Windows does not show for a while, and no tool says then that there is no session.
  And records that cannot be read hold a list up for two seconds together, no longer each for itself.

- 🐛 **Destroying a session no longer deletes other sessions that lie in its folder.**
  The destroy is refused and names them, also those that BrowserAI's own list does not have, and a
  copy of a session's files without the browser's own folder. One that is moved in while the destroy
  is at work is left as it is, and the answer says so. So is a folder that somebody puts in the place of
  the session's own. A file that a page lets the browser download counts for nothing, whatever its name
  and what is in it. And an answer that the session is not destroyed yet no longer says that all the rest
  is gone.

- 🐛 **No session is made any more in BrowserAI's own program folder, where an update deleted it.**
  The answer says why and asks for another folder. A session that is there already still opens, and
  the answer says to move it.

- 📝 **What you read about moving or deleting a session's folder says when Windows allows it.**
  BrowserAI holds the folder until the session's browser is closed and the conversation that used it has
  ended. The guide, the page and the tools said that a closed browser was enough, or nothing at all.

- 🐛 **When a browser does not confirm that it closed, the answer says so.**
  The next resume and the session's log say it too, so that an agent checks the login it made last.
  Before, a close that failed or was cut short read like any other, also one during which BrowserAI itself
  ended. And a `browserai_close` that comes while the session is closing by itself waits for that and says
  how it ended. It answered at once that the session was closed, while the browser was still saving.

- 🐛 **A stop or an update no longer ends a browser that was just about to save its logins.**
  A session that closed by itself in the same moment could lose what it wrote last.

- 🐛 **A call that had to wait never acts on another session that is in the folder by then.**
  It can wait for a session, for a reinstall or for a browser that is being downloaded. A destroy could
  delete the new session, and a resume or a new purpose could change it. The answer now says that the
  first one is gone. The same goes when a copy of the session has taken its place.

- 🐛 **A session whose making was cut off can be made again or destroyed.**
  A full disk or a crash at that moment left a folder that every call refused. Some of the answers also
  said that its `browserai.data` was missing, while it was there. They now say what is wrong with it, and
  whether a destroy can delete it.

- 🐛 **A file that a page lets the browser download no longer stops `browserai_catch_up`.**
  A `.json` with half a character in it was enough. The answer was "An error occurred." until somebody
  removed the file.

- 🐛 **`browserai_catch_up` says that nothing signed in only when it saw the whole profile.**
  When Windows did not let BrowserAI list a part of the session's folder, it said so all the same, and an
  agent reads that before it destroys a session. The answer now says that it did not see everything.

- 🔒 **The text of a failed call reaches an agent without hidden characters.**
  It can quote a web page. `browserai_catch_up` showed it as it was written down, so a page could hide
  words in it that a person does not see, or begin a line that looked like one of BrowserAI's own. The
  same goes for the name of a file that a page let the browser download: it is shown with such a
  character written out, as `<U+202E>`.

- 🐛 **One odd name no longer blocks all the tools of a page.**
  A page names its own tools, and can cut a name in the middle of a character, such as an emoji.
  `browserai_page_tool` then failed for every tool of that page and said only "An error occurred." Now each
  of them can be called, and a refusal lists the odd one by its name on the wire.

- 🐛 **A tool of a web page no longer waits without end for a tab that hangs.**
  An agent can say which page it means, and BrowserAI then asks the browser what is open. A tab whose
  script never ends kept that question waiting. The agent is now told after 20 seconds, and its next
  calls to the session go on. It also hears that the list of tabs did not come, and to close a tab only
  when it knows that this one hangs.

- 🐛 **An agent no longer hears that a page has no tools when a part of the page was only slow.**
  The answer said so also when the browser had not said which tools there are. The agent is now told to
  look at the page again, and what the browser said.

- 🐛 **`browserai_close` closes the browser also when the session's log cannot be written.**
  On a full disk the close was refused, and the browser stayed open. The answer now says that the
  call is missing from the log. And a closed session never gets a new purpose without the entry in its log
  that says why.

- 🐛 **Opening a session no longer waits without end for a browser server that hangs.**
  After five minutes the answer says so, and what BrowserAI still waited for. A close that waited for it
  goes on, and a session that was not open yet leaves its folder free.

- 🐛 **A chat that takes a session over just as the chat before it ends keeps the browser.**
  Now and then the browser was closed under it.

- 🐛 **A session you moved is no longer called a copy because its old folder exists again.**
  Also not when another session is in that folder by now. And a copy is still called one after its purpose
  was changed. When the drive of the old folder is not connected, or the record there cannot be read, the
  answer says that it can be either.

- 🐛 **The same entries stay on the same page of a session's log.**
  An error that came in later could move entries from page 1 to page 2, so that a reader missed them.
  A very long error is now shortened on page 1, with the number of characters left out. And a page no
  longer shows a call that came after its entries were counted, as in "entries 2-3 of 2".

- 🐛 **A session's last close, last use, purpose and age are right after the PC's clock was set back.**
  And a close that came while the session was still opening no longer reads as a crash of BrowserAI.

- 🐛 **After a crash of BrowserAI, a session that is not free yet says that it will be in a moment.**
  It named a process that no longer runs as the one that has the session.

- 🔒 **A session record that somebody prepared can no longer keep BrowserAI busy without end.**
  One that carries something which runs by itself whenever BrowserAI writes to it is refused as well.

- 🔒 **A web page can no longer fill BrowserAI's memory with one very long answer.**
  All conversations share that memory, and a page decides how long its title or its text is. An answer of
  more than 128 MiB is now thrown away while it arrives. The agent hears how long it was, and the session
  goes on.

## [2.1.0] - 2026-12-29

This version does a few things on your PC without your doing anything.

**It sets itself up in your AI apps**, DeepSeek Harness now among them, and those apps may use its
tools without asking you each time. The setup page, *Your AI apps*, has a switch for each app and
one that takes that approval back. If you had removed BrowserAI from an app with the button on that
page, it is set up there again: turn that app's switch off to keep it out.

**Chromium and Firefox are newer, and each is downloaded again** the first time a session needs it:
Chromium 331.1 MB, Firefox 136.4 MB. Your sessions keep their logins.

**Sites see your real screen size and your light or dark theme.** If your Windows is dark, an AI's
screenshots are dark too, on every site that has a dark version.

**BrowserAI and its browsers give way to your own programs.** They run at low priority now.

If 2.0.0 keeps telling you that this update failed, close Firefox, or whatever else has a folder of
BrowserAI open.

### Added

- ✨ **BrowserAI sets itself up in every AI app it knows, and a switch for each app keeps it out.**
  DeepSeek Harness is new beside Claude Code and Codex. The page *Your AI apps* has a card for each
  app: how it is set up, why a change failed and, where there is one, the command that makes the
  change by hand. When BrowserAI could not set itself up in an app, the home page says so too. After
  an update of BrowserAI, DeepSeek Harness tries to reconnect for about two and a half minutes and
  has to be restarted after that.

  An install, an update and each start of BrowserAI look at its own entry in every app and change it
  only where it differs from the settings on that page. Turn an app's switch off there and
  BrowserAI takes its entry out, with the approval of its tools, and no start puts it back. An entry
  that another install of BrowserAI wrote is never touched. If BrowserAI ever cannot read those
  settings, the page has a button that puts them back to the defaults, and the old file is kept. The
  defaults set BrowserAI up in every app again, also in one you had switched off.

  The switch takes the place of the button that removed BrowserAI from all of an app's projects.
  **If you had used that button, the first start of this version sets the app up again**, with the
  approval of its tools: turn that app's switch off to keep BrowserAI out.

- ✨ **Your AI apps may use every BrowserAI tool without asking, from the first install on.**
  BrowserAI gives that approval where an app's own settings give none. For Claude Code it writes one
  rule, `mcp__browserai__*`, under `permissions.allow` in your own `settings.json`, and leaves the
  rest of that file as it was. The rule goes by the name `browserai` and not by the program, so it
  also covers another server of that name that a project sets up. For Codex it sets one line of
  BrowserAI's own entry. DeepSeek Harness never asks and has no setting for it. The approval goes
  out again with BrowserAI's entry, when you switch the app off and when you uninstall BrowserAI.

  One switch on the setup page, *Let apps use every BrowserAI tool without asking*, takes the
  approval back from Claude Code and Codex while BrowserAI stays set up there, also one you wrote
  yourself. Switched on again, it takes out an `ask` rule you wrote for BrowserAI alone and, in
  Codex, a stricter setting of yours such as `prompt`. Until you use that switch, it takes out
  nothing of yours.

  A rule of your own that refuses BrowserAI's tools, or that makes Claude Code ask before every
  server's, wins, and BrowserAI leaves it there. The setup page says for each app what its settings
  say now, and why when the approval could not be given.

- ✨ **A session can act as a phone or a tablet.**
  `browserai_init` and `browserai_resume` take a device's name as Playwright has it, such as 'Pixel
  7', 'iPhone 15' or 'iPad Mini', in the new setting `device`. Pages then get that device's size,
  sharpness, touch and user agent. The browser is still the session's own Chromium or Firefox, so a
  page that works on an iPhone here can fail in Safari.

  A name Playwright does not have is refused with the nearest ones. `viewport` cannot be given
  beside it, because a device brings its own page size. A session you have can become a phone and an
  ordinary one again, and its tabs come back each time. The first resume as a phone takes a few
  seconds longer.

- ✨ **A call that takes longer than 45 seconds goes on, and the agent gets its result later.**
  An app gives a call up after a time of its own, DeepSeek Harness after 60 seconds, and the agent
  then never heard how it ended. A call that is not done after 45 seconds now answers
  `still_running` with a value and goes on. The new tool `browserai_wait_for_result` returns its
  result for that value, once, and for an hour after it is ready. Such a call is mostly a long script,
  the first use of a browser that is still being downloaded or a browser that is being installed
  again. An agent that sends the same call again after that answer gets the first one's result, and
  nothing runs twice. No time limit has to be set in any app.

  An agent also hears within 50 seconds that BrowserAI is not running or does not answer, and
  whether its call was run. That took two and a half minutes.

- ✨ **An AI gets more from Playwright's tools, such as a tab that does not share the session's logins.**
  That tab is `isolatedContext` of `browser_tabs`. It has cookies and storage of its own, and
  nothing of it is kept when the browser closes. While `captureNetwork` is on, BrowserAI refuses it,
  because Playwright would lose that tab's traffic with nothing saying so, and points to
  `browser_start_tracing`, which records it.

  An AI can also delete a cookie for one domain or path, stop `browser_find` after a number of
  matches, list the requests of earlier pages with `browser_network_requests`, the last 200 of them,
  bound a wait for text with a time, and leave the browser's white background out of a screenshot,
  except in Firefox. `browser_route` can fail a request, answer it with a file from the session's
  output folder or fetch the answer from another server. An action's answer can show what changed on
  the page since the last snapshot, and `browser_evaluate` can return its result as JSON or as text.
  A Chromium video is an `.mp4` file now.

- ✨ **A trace on the conversations page is now a link that opens it in Playwright's trace viewer.**
  An agent records one with `browser_start_tracing`. The link shows every action the agent took, the
  page as it was at each one, its console and its requests. While an agent is still recording,
  following the link again shows what has come in since. BrowserAI serves the viewer to this PC
  only, and stops an hour after the last request; the link starts it again.

- ✨ **The conversations page now says when each browser session was last used.**
  **Last used** stands in a session's panel and, in the list, under the fold that names it: the time
  of the last call that named the session or, for one with a window, of the last time you used the
  keyboard or the mouse in it.

- ✨ **A session's log now shows every chat that read it back, when, why, and who had it open.**
  `browserai_catch_up` leaves a line in the session it read: *LOOKED AT by Codex in invoices while
  another chat, Claude Code in webshop, had it open (page 1, entries 1 to 40)*, with the reason
  that chat gave under it. A look at a closed session and a refused look are recorded as well. A
  look no longer moves the last use that `browserai_list` and `browserai_catch_up` name. In a
  session that is open it does move *Last used* on BrowserAI's page, and an unused browser then
  closes later.

  The answer itself is shorter. It gives sensitive files as one line for each kind and folder, such
  as *212 page snapshots (.yml, 1.2 MiB) in the folder 'output'*, where it gave ten paths and a
  count, and it names only the ten largest folders an agent made. A saved login keeps its name,
  because it looks like any other `.json` file.

- 📝 **BrowserAI has documentation written for the people who use it.**
  The [README](README.md) is one page now: what BrowserAI does for you and how to install it. The
  [documentation](docs/README.md) behind it has a guide for each thing you may want to do, with
  pictures, and a reference. What is for the people and agents who build BrowserAI has a folder of
  its own.

### Changed

- ⬆️ **Chromium moves to 160 and Firefox to 162, and each is downloaded again at its next use.**
  Chromium is 160.0.8195.19, 331.1 MB to download, and Firefox is Playwright's build 1588 of 162.0,
  136.4 MB. They come with Playwright's `@playwright/mcp` 0.0.88, up from 0.0.83, which runs on Node
  v26.15.1. If you install 2.0.0 again by hand, it downloads the older ones, 208.8 MB and 130.9 MB. A Firefox
  session that this version has opened does not open in 2.0.0, and opens again with its logins once
  this version is back. On a PC that belongs to a company or has a work account added to Windows, a
  Chromium session that this version has opened is signed out for good when 2.0.0 opens it.

  Each start of BrowserAI now removes the older browser copies it no longer uses. It did so only
  right after a download, so a copy that a browser still ran from at that moment stayed.

- 🔧 **A site sees your real screen size and your light or dark theme, and pop-ups are blocked.**
  Every page used to read the light theme, most read a screen no larger than the page itself, and
  any page could open a window nobody had clicked for. In your own browser none of that is so, and a
  site could tell the difference. Now a session's browser takes the size of your main monitor and
  Windows' light or dark setting each time it starts, and blocks pop-ups as a normal browser does.

  **Screenshots are dark if your Windows is dark**, on every site that has a dark version, unless
  the AI asks for light with `browser_emulate_media`. A window that a page opens long after a click,
  or a second one from the same click, is stopped, and no answer says so. The page itself is still
  1920 by 1080 unless the session names another size.

- 🔧 **BrowserAI and every browser it drives now run at low priority, so your own programs go first.**
  Processor priority is Below Normal and disk priority is Low, for all of BrowserAI, for Playwright,
  for Chromium and Firefox, and for a browser download and its unpacking. Until now all of it ran at
  Normal. On a PC whose processors are all taken BrowserAI waits for one, and what is not in memory
  yet takes longer to read.

  The part of BrowserAI that an AI app starts gives way only once it has shown its tools, or half a
  minute after its start, because an app sends its first message without the tools of a server that
  takes more than a second or two. The installer's own steps keep the priority they had, and so does
  what BrowserAI opens for you, such as your own browser or a folder.

- 🔧 **While a browser window is visible, every answer reminds the agent to go on without it.**
  An agent opens a window so that a person can sign in, and used to stay in it afterwards: the only
  answer that said so was the one that opened the window. Now every later answer about that session,
  to the chat that uses it, ends with "Window visible. Resume with headed: false unless the user
  must act in it or asked to keep it." A resume that only takes the window away also goes through at
  once, where it was held back once like any other changed setting. One that asks for more than the
  ten minutes a hidden browser usually has is still held back once.

- 🔧 **An agent that starts a session in a folder that already holds files is stopped once first.**
  Such a folder becomes the session, and `browserai_destroy`, which an agent calls when its work is
  done, deletes it with everything in it, your own files too. Now `browserai_init` answers with how
  many files and folders are there and what the destroy will take, and opens the session only if the
  agent sends the same call again. A folder that BrowserAI may not look into is refused, with what
  Windows said.

- 🔧 **A call that needs a browser that is still being downloaded waits for it and then runs.**
  It failed until now, and the agent was asked to make it again once the browser was there. A
  download that takes longer than 45 seconds is answered with `still_running` and with how far it
  is. A session that is opened while a browser is being installed again waits in the same way, and a
  reinstall waits for a download that is running.

- 🔧 **A page in a Chromium session may now replace what is on your clipboard, and do six things more.**
  An AI that presses a Copy button is the case it is for. The six are keeping the screen on, reading
  each of three motion sensors, background sync and a payment handler of its own. A normal Chromium
  allows a page all seven without asking. BrowserAI allows pages to read the clipboard, and Chromium
  then refuses every permission that is not named beside it, so all seven were refused in a session.
  Whatever Chromium would ask a person about, such as the camera or the location, stays refused.
  Firefox sessions are as they were. The notes of 1.0.0 say that a page could write to the clipboard
  already, which was wrong.

- 🔧 **Claude Code and Codex connect to BrowserAI at the first try, and fewer first calls are refused.**
  Both open at the newest revision of MCP, the protocol an app and BrowserAI speak: 2026-07-28.
  BrowserAI 2.0.0 refused it, so Claude Code went back to the older one, and Codex ended the
  BrowserAI it had started and started another. BrowserAI answers at both now, and the tools are the
  same at both.

  2.0.0 also refuses, once, the first call of a connection that has not asked for the tool list,
  because an app that starts a server again calls from the list it took before. Now BrowserAI keeps
  the list it last gave each app, in `%LocalAppData%\BrowserAI\tool-lists`, and refuses that call
  only when its own list is different or none was kept. And the first call after a sign-in, which
  waits until BrowserAI is up, goes on about 0.4 seconds sooner.

- 🔧 **BrowserAI only goes forward: it never installs an older version by itself.**
  Until now it went back when an older release became the latest one on GitHub, and an older version
  can cost you the logins of your browser sessions. A release with a fault is followed by a repaired
  one with a higher number.

- 🔧 **The conversations page now draws its map however many conversations there are.**
  Past eight conversations, or twelve browser sessions, the page used to list them and say there
  were too many to draw. Now it grows longer for them and never wider. On a map taller than the
  window, BrowserAI's own card stays in view as you scroll, beside the details of the card you
  chose. Only a window narrower than 1,200 pixels still shows the list.

- 🔧 **A tool that a page offers has to be registered with the browser, and is given up after 20 seconds.**
  It was 60 seconds. Playwright now stops waiting for such a tool after 30 seconds and answers with
  a bare timeout. BrowserAI gives up first, and its answer says that the page's code may still be
  running, that the session still answers, and that navigating the tab away releases it. A page that
  offers tools through a script object of its own, and not through the browser's own WebMCP, is no
  longer seen.

- 🔧 **A script that reads `mcp-registration.json` or a `BrowserAI.exe --report` file meets a new shape.**
  Both have an entry for every app BrowserAI knows, with what its settings say about the approval,
  and the project fields of the report are gone. Their `schemaVersion` is 4 now.

- ⬆️ **BrowserAI is built with .NET 11.0.1, ModelContextProtocol 2.5.0 and SQLite 3.55.0.**
  They were .NET 10.0.12, ModelContextProtocol 2.2.0 and SQLite 3.54.0. All three are compiled in,
  so nothing has to be installed beside BrowserAI. RegisterAI, the small program in it that writes
  the entries in your AI apps, is at 1.0.1, up from 0.3.0.

### Removed

- 🗑️ **The setup page no longer sets BrowserAI up in one project: it is set up for all your projects.**
  For Claude Code and for Codex the buttons that wrote a project's `.mcp.json` or
  `.codex\config.toml`, and took BrowserAI out of one, are gone. **A project file you already have
  keeps working**, because BrowserAI's own folder stays on your PATH, where the app finds the
  `BrowserAI.exe` that the file names. [Its page](docs/guide/ai-apps.md#project-files-that-name-browserai)
  says how to take BrowserAI out of such a file by hand.

### Fixed

- 🔒 **A file that a website downloads can no longer be started in place of a Windows program.**
  When a browser does not close by itself, Playwright ends it with Windows' own `taskkill`, and
  Windows looked for that program first in the folder a session's downloads go to. So a website could
  start a download with that name, and its file then ran with your rights. This was possible in 2.0.0.
  No program that a browser session starts is looked for in that folder any more.

- 🔒 **A link that opens a session's folder can do nothing else.**
  BrowserAI's pages show such links. A link that somebody else made could hold more than the folder,
  such as another address to get BrowserAI's updates from, and BrowserAI took it when the program you
  clicked it in passed a quote in it on. Now it reads nothing but the link. And when you open BrowserAI
  from the Start Menu, only its own page on this PC can open.

- 🐛 **An update no longer closes your sessions for nothing when another program stops it.**
  A program that has a file or a folder of BrowserAI open stops an update. BrowserAI found that out
  only after it had closed everything, and then tried again about every fifteen seconds, with a
  message each time, so that it was hardly there for an AI app. Now it looks first. While such a
  program is there nothing is closed, the update page and the home page name the program and what it
  has open, and BrowserAI looks again every ten minutes. *Install now* tells you the same at once.

  When a try fails all the same, BrowserAI tells you once, works on as usual and tries again after
  ten minutes, then twenty, forty and so on, at most eight hours. Those pages then say that the last
  try failed and when. *Install now* and a newer version do not wait. The update page says what may
  have stopped it and where the installer's log is.

  **The step from 2.0.0 to this version still runs the old way.** If the message that the update
  failed keeps coming back, close Firefox, or whatever else has a folder in
  `%LocalAppData%\BrowserAI.app` open, such as an Explorer window, a terminal or an editor. Firefox
  can be the one because BrowserAI opened its page in it: a Firefox that was closed until then held
  the program folder for as long as it ran. This version opens the page without that.

  Two rarer faults are gone as well. When a power cut had left half of `Update.exe`, no update could
  be installed and BrowserAI could not be removed; it now downloads the update again, which writes
  that file anew. And when an update could not be handed to the installer after *Install now* had
  closed every session, BrowserAI worked on by halves.

- 🐛 **After an update BrowserAI comes back also when Windows is slow to start it.**
  It asked Windows' Task Scheduler once. When that did not answer within five seconds, or
  BrowserAI's own task was missing, BrowserAI stayed away until you signed in again or opened it. It
  now asks for a minute, and puts a missing task back. An app that connects while an update is being
  installed is told so, where a session it opened then lost its browser.

- 🐛 **Opening BrowserAI from the Start Menu no longer closes its browsers when it is only slow.**
  Such a start gave the running BrowserAI 10 seconds to answer, took silence for a hang and
  restarted it, and the browser of every session went with it. It now waits up to 150 seconds and
  opens the page as soon as the answer comes. After 10 seconds a box says that BrowserAI has not
  answered yet, and what happens if it never does. A start made while BrowserAI is being updated
  waits up to 30 seconds for the update to end; if that takes longer, no page opens, and BrowserAI
  starts again by itself.

  BrowserAI is slow less often too. The page and such a start waited in line while it weighed every
  session's folder or deleted a large session. A page now comes within about half a second, and
  shows the rest once it is read.

- 🐛 **A click on BrowserAI's page counts while an AI works, and what the page says stays true.**
  Every call an AI makes draws an open page again, up to once a second. A button pressed just before
  that and let go just after it did nothing, and the panel beside the map went back to its top. The
  page now waits until you let go, and the panel stays where you scrolled it. A tap on a touch
  screen counts the same way, and text you selected stays selected.

  What the page says follows what is so: the time of the last update check, the age of the folder
  sizes, whether a conversation's browser is open, closing or closed, and an app's card right after
  you changed something on it. An update held back by a session with no browser open no longer asks
  you to close a window. A message about a failed read or an earlier change goes away again, and an
  older view no longer follows a newer one. A Claude Code conversation you renamed keeps its new
  name during a long turn. You can have as many tabs of the page open as you like: from six on, the
  next one stayed blank and no button worked. "Windows on your screen" fits its tile on the home page.

  Times on the page, and on the notice that an update is ready, follow your PC to another time
  zone, where they went on naming the old hours.

- 🐛 **One bad message, cancelled call or failed connection no longer cuts an app off from BrowserAI.**
  An emoji cut in two leaves half a character behind. In some places of a message that ended the
  connection, with every BrowserAI tool of the conversation, or interrupted every call the app had
  running. Such a message is now answered, with an error where it cannot be served, and a tool call
  is told which argument holds it.

  When an app cancelled a call while a long answer to it was being sent, the rest of that answer was
  dropped and the next one arrived stuck to it, where no app could read it. An answer that has begun
  is sent to its end now. And a program that opened a connection to BrowserAI and closed it again at
  the wrong moment could keep every later app out until BrowserAI was restarted.

- 🐛 **After a power cut, the first call waits for BrowserAI and is not told that it crashed.**
  A call made after the next sign-in, before Windows had started BrowserAI again, was told that it
  had crashed and that only you could start it. That call now waits up to 45 seconds for
  BrowserAI, as after any sign-in. If Windows sets the clock back an hour meanwhile, the call no
  longer waits an hour too long.

- 🐛 **A damaged browser can be downloaded again once the sessions have closed theirs.**
  `browserai_reinstall_browser` was refused while any session was open, and one whose browser had
  been closed still counted. To repair a browser you had to end conversations, or delete a session
  that held a login. A close is enough now, by the AI, by you or after the idle time. The sessions
  keep everything, and `browserai_resume` opens them again.

- 🐛 **Destroying a session no longer leaves files behind, and it works on a disk that is full.**
  Windows does not delete a file that something has open: the session's own browser that was still
  ending, or another chat that read the session's record at that moment. `browserai_destroy` then
  left the folder behind, and in the second case said that the record was gone and not to call
  again. It now waits for each, up to 30 seconds. If the record is still open after that, the answer
  says that the session is not destroyed yet and that a second call finishes it. A close, a resume
  and an update wait for the browser's end as well.

  On a full disk it deleted nothing, because it first wrote to the session's folder. A session that
  nobody has open and whose record can be read is now deleted without that.

- 🐛 **BrowserAI no longer tells an AI something untrue about a session it closed, lists or could not save.**
  `browserai_list` left out a session whose record it could not read, and could answer that there
  were no sessions while a profile with logins was there; it now names the session and says why. A
  window that you close is no longer put down to the agent closing its last tab. `browserai_close`
  no longer says that everything was kept when the browser server ended meanwhile. A resume and a
  change of purpose say which record could not be written, on a full disk for example, where they
  said only "An error occurred."

- 🐛 **A session is free as soon as its conversation ends, and a chat keeps the sessions it made.**
  The ended conversation counted as there until its last call was done and in the session's record,
  and a script in a page can run for ever. A next one that used the same session was refused, in
  words that said the ended one *is driving it right now*, the browser was never closed for being
  idle, and no update was installed by itself. Now the call goes on without holding the session.

  And when a resume could not open a session, the next one told the very chat that had made it *"you
  are driving a session this connection did not create"*. A chat that did not make the session is
  still told.

- 🐛 **A Firefox session with default settings now opens its pages on a PC in India or Finland.**
  Every browser call in such a session failed with *"Invalid timezone ID"* on a PC in one of seven
  time zones, unless the session was opened with another `timezone`: those of India, Nepal, Myanmar,
  Argentina, Greenland and Indiana, and the one that Finland, the Baltic states, Ukraine and
  Bulgaria share. Windows' name for them is one that Firefox does not know. A Firefox session in the
  PC's own time zone is now started without that name.

- 🐛 **A session now has the time zone of your own country, and follows your PC when you travel.**
  Windows has one time zone for many countries, and BrowserAI gave a page the one name that stands
  for them all: `Europe/Berlin` on a PC in the Netherlands, where a browser left alone says
  `Europe/Amsterdam`. It now looks at the country set in Windows, as the browsers do.

  BrowserAI also read the time zone and the language only when it started, which can be weeks ago,
  so after a laptop went from Amsterdam to New York a new session was still in Amsterdam.
  Both are read each time a session is opened now. **A session whose default changes in one of these
  ways is held back once, at its next resume**: the answer names the old and the new value, and the
  same call sent again goes through.

  A tab that a resume brings back in Chromium now asks its site in the session's own `locale`. It
  asked in Windows' language, and a site could answer in that.

- 🐛 **A Firefox session resumed after its last page's server stopped no longer waits 3 minutes and fails.**
  The first browser call waited three minutes and then failed with a timeout. Now `browserai_resume`
  starts a Firefox session's browser itself, and its answer lists the tabs Firefox reopened, which
  one browser calls act on, and any tab that shows Firefox's error page because nothing answered at
  its address. A tab that is only just coming up is waited for, for ten seconds at most. A Chromium
  session is unchanged.

- 🐛 **A hidden Chromium session now always gives sites the name that a visible one gives.**
  Chromium without a window calls itself `HeadlessChrome`. BrowserAI asks it once for the name that a
  visible window gives and uses that one. Two kinds of session told every site `HeadlessChrome` all
  the same. One was opened while Chromium was still being downloaded, on a new PC or after an update,
  so there was no browser to ask yet, and it did so until it was resumed. The other came after an ask
  that failed, because a busy PC took longer than 30 seconds or a virus scanner held the new browser
  for a second: that session and every hidden one after it did so until BrowserAI was restarted.

  The ask now has two minutes, and one that failed is made again by the next hidden session, up to
  three in a row. A session that got no answer uses the name that Playwright gives a visible Chromium.

- 🐛 **When a session's profile folder cannot be used, the answer says so.**
  With no rights on that folder an AI read that the browser was already in use, and was advised an
  option BrowserAI does not have. With a file in the folder's place it waited three minutes and read of
  a timeout. Now no browser is started, and the answer has what Windows said and what you can do.

- 🐛 **A Windows policy that moves the browser to another profile no longer goes unnoticed.**
  An administrator can set a folder for Chrome for Testing, `UserDataDir`, which counts for every
  session at once: they would all share one set of logins, and none would have its own. BrowserAI now
  gives no answer from such a browser and names the folder and the policy.

- 🐛 **Signing out of Windows now closes the browsers and no longer cuts them off.**
  A sign-in of the last half minute could be lost, because a browser keeps new cookies in memory for
  that long. BrowserAI now has every open browser close itself in the five seconds Windows allows, and
  the session says afterwards that Windows was signing out.

- 🐛 **A browser download that fails now says why, and a browser that did arrive is kept.**
  After a failure each browser call started the next download at once and read only that it had
  started. So on a full disk an AI that kept asking downloaded the browser again and again, and never
  learned why there was none. The next call now says what failed, and BrowserAI waits five
  minutes before a call starts another.

  BrowserAI also threw away a complete browser when one of the two small programs that come after it
  did not arrive, and a download that had stood still while a laptop slept. Neither happens now.
  Unpacking may take an hour, where it was stopped after ten minutes, because it gives way to your
  own programs; one that writes nothing for ten minutes is still stopped. A browser whose folder was
  removed, by a cleaning program for example, is downloaded again by the next call. And a Firefox
  that waits for one of the two small programs alone is no longer said to be downloaded whole.

  A video recording that cannot find ffmpeg is now answered with the reinstall that repairs it,
  `browserai_reinstall_browser` with `shared`. The answer was Playwright's own advice, a command
  that puts it where BrowserAI does not look.

- 🐛 **Setting BrowserAI up in your AI apps, or taking it out, is no longer cut short on a busy PC.**
  The program that installs an update stops BrowserAI's part after 15 seconds. Setting up the apps
  could take longer, and the steps after it were lost: the PATH entry, the start at sign-in, and
  what a click on a notification or a folder link opens. An update now sets up the apps after it is
  installed.

  An uninstall has 60 seconds, and waiting for the running BrowserAI to end could use them up, so an
  app could keep BrowserAI's entry and Windows the task that starts it at sign-in. That wait is
  shorter now, and a BrowserAI that was asked to end does so also when the uninstaller itself was
  ended. The uninstaller no longer says that the next install has to fetch 768 MB of browsers: each
  is downloaded the first time a session needs it.

- 🐛 **BrowserAI no longer loses a write to a virus scan, or starts a file that is not a program.**
  An antivirus scan or an indexer reading one of BrowserAI's small records at the instant it was
  replaced made the write fail: an update's notice that had been marked as seen came back after the
  next start, and opening a session could fail to take its folder. BrowserAI now waits for the other
  program to let go, for up to 30 seconds.

  A download or an update that was cut short can leave a file that is not a program where RegisterAI
  or Node should be. Windows can answer the start of one with its "Unsupported 16-Bit Application"
  dialog on your screen, and the setup page or the opening of a session waited until somebody closed
  it. BrowserAI reads both first now, and refuses such a file with its path.

- 🐛 **What goes wrong in a browser session can be found afterwards, in BrowserAI's log.**
  Since 2.0.0 BrowserAI runs in the background, and a session's lines went to a console that is not
  there. Its warnings now always go to the log, each with the session's folder named: a file per day
  in `%LocalAppData%\BrowserAI\logs`. When an AI opens a session with `debug` on, everything that
  session logs goes there; an AI is told to leave that off unless you ask for it. Of a web address
  the log keeps the site alone, and typed text, cookies and the headers of a request are left out. A
  file goes after 30 days, and not when its sessions are destroyed.

- 🐛 **An AI is told when a session is only what a deletion that was cut off left behind.**
  When BrowserAI or the PC stopped during a `browserai_destroy`, the rest could be opened again
  without a word, and its logins were gone. An AI now reads when that destroy began, why, and that
  a second one finishes it. A look at a session that is being destroyed at that moment says so,
  where it could say that the session was in use, or that nothing had ever signed in there.

- 🐛 **An AI is told when the recording of a session's network traffic was lost.**
  With `captureNetwork` on, the file is written as the browser closes. A browser that does not
  answer within a minute is ended, and then there is no file. The answer now says so, and so does
  the log for a browser that BrowserAI closed by itself.

- 🐛 **The first page of what was done in a session reaches Codex whole.**
  `browserai_catch_up` gave a hundred calls there beside everything in the folder. Codex takes the
  middle out of an answer that long, and the middle is where the files that can hold a login are
  named. That page now holds as many calls as fit, and the pages after it a hundred. A long folder
  name is shortened where there is no room for it, and the answer says that it was.

- 🐛 **An AI is told what a saved login leaves out, and that a tall screenshot can repeat itself.**
  `browser_storage_state` says that its file leaves a site's IndexedDB out, which the session's own
  folder keeps. The refusal of a Chromium screenshot past 16,384 px says that the picture can repeat
  itself, where it said that it does.

- 🐛 **A session in the root of a disk that is mounted in a folder is found again.**
  Its folder was written down with two backslashes, so deleting it said that it was in use.

- 🐛 **The question when you remove BrowserAI says what happens to sessions inside its own folder.**
  It said that your sessions are never touched. One that was made inside that folder is deleted with
  it when you answer yes, and the question says so now.

## [2.0.0] - 2026-10-13

BrowserAI gives an AI agent a real browser on Windows. It is one program now, and
it runs in the background from the moment you sign in. It holds every session, so
a session outlives the client that drove it. A Start Menu click opens its
dashboard in your own browser. BrowserAI registers itself with Codex as well as
Claude Code.

Since 2026-09-30 Claude Code opens its connections a new way, and 1.1.0 gave
those connections no BrowserAI tools. This version fixes that. It also removes the
configuration window, where clicking a link planted in a project file could run
something.

A project's `.mcp.json` that names `BrowserAI.Server.exe` has to be set up again
from the dashboard. A copy installed outside `%LocalAppData%\BrowserAI.app` sets
nothing up: uninstall it and run the installer again without `--installto`. For an
agent, `browserai_init` and `browserai_resume` require four settings,
`browserai_catch_up` requires a `why`, `tracing` is `transcript`,
`browserai_set_purpose` is `browserai_change_purpose`, and an argument a tool does
not have is refused.

### Added

- ✨ **A Start Menu click opens BrowserAI's dashboard, a page in your own browser.**
  Its home says first whatever needs you, then counts what runs now: the conversations in Claude
  Code and Codex that use BrowserAI, how many of them are working, how many browsers are windows
  on your screen, hidden or not open, and the sessions kept for later. Cards beside it say when a
  waiting update installs, how Claude Code and Codex are set up, how much room the session folders
  take and which are not open now, and where BrowserAI is installed, when it started and where its
  updates come from. Each card leads to a page of its own. The setup page sets up Claude Code and
  Codex each on its own, or removes BrowserAI from one, for all your projects or in a project you
  choose. The conversations page draws every conversation, BrowserAI and every browser session as
  a map joined by lines, each line naming its state in a word and drawn in that state's colour and
  pattern. A click on a card shows beside the map what it is, what it uses and where its folder
  is. The page becomes a list in a narrow window or when it would draw more than eight rows or
  twelve sessions. It and the home follow every change as it happens. The What is new page lists
  every release and marks the one installed, and a file it links to opens on GitHub. The dashboard
  deletes no session folder. It follows Windows' light or dark setting and lives at an address on
  your own machine that keeps its port while BrowserAI runs and, when the port is free, after a
  restart. The key that admits your browser is made for each run and handed to nobody else: after
  the first visit your browser keeps it in a cookie, and the address bar shows the address without
  it. [`DECISIONS.md`](internals/DECISIONS.md#the-management-interface-is-a-tab-in-the-system-browser) has
  [the decision and its redesign](internals/DECISIONS.md#the-dashboard-decided-2026-10-11), and the
  decisions on
  [the map and What is new](internals/DECISIONS.md#the-maps-lines-the-session-page-and-what-is-new-decided-2026-10-11-and-2026-10-12).

- ✨ **The dashboard's folder buttons open the folder in front of your browser.**
  Each is a link your browser hands to BrowserAI, which opens the folder, or Windows' folder
  picker for a project; both come to the front, as measured in Firefox. The first time, your
  browser may ask whether the page may open BrowserAI. If it offers to always allow it, folders
  open at once from then on. A link opens only a folder the dashboard shows, and only with the key
  of the dashboard open now. While BrowserAI is not running, a click opens nothing, and the page
  says to start BrowserAI from the Start Menu.
  [`DECISIONS.md`](internals/DECISIONS.md#the-folder-links-decided-2026-10-11) has the decision.

- ✨ **The dashboard's home shows the CPU and memory BrowserAI's own processes use, as they change.**
  Every two seconds while the home or the conversations page is open, BrowserAI reads its
  background, each conversation's connection and each session's browser with the server that
  drives it. The home gives the CPU as a share of the whole PC and the memory only BrowserAI
  holds, each with a two-minute chart, beside an estimate of the memory its processes share with
  other programs. The conversations page gives each session's CPU and own memory. Nothing is read
  while neither page is open.
  [`DECISIONS.md`](internals/DECISIONS.md#the-home-its-cpu-and-memory-and-the-after-update-notice-decided-2026-10-11)
  has the decision.

- ✨ **After an update, the dashboard's home says so until you have seen what is new.**
  The notice shows in every tab and after a restart until you open What is new or dismiss it, and
  it comes back only when a newer version is installed.

- ✨ **BrowserAI registers itself with Codex as well as Claude Code.**
  The installer registers it with each client for all your projects and the uninstaller removes it
  again, through [RegisterAI](https://github.com/SixFive7/RegisterAI), a small program the
  installer carries that reads every entry back after writing it. The dashboard does the same one
  client at a time, and in a project. A project entry names `BrowserAI.exe` for Claude Code
  and Codex alike, and the installer puts BrowserAI's own folder on your user PATH so each
  finds it: restart a client that was running before the install. Registering in a project
  leaves an entry another install wrote alone, and an update leaves an entry you edited by hand
  as it is.

- ✨ **A downloaded update that has to wait says so in a toast that counts down to its install.**
  BrowserAI downloads an update by itself and installs it once nothing uses it. Until then the
  toast stays on screen, says what still uses BrowserAI and which conversations will need a
  reconnect afterwards, and offers **Install now** and **Wait for inactivity**. Install now opens
  the update page, which lists what keeps the update waiting, each with its countdown, and
  installs at once when asked. Once an update is installed a toast says so, with a button that
  opens the release's changelog, and says what any Claude Code terminal or Codex conversation
  that was connected has to do to get BrowserAI back. An update that installs at once shows only
  that toast. A toast also says when an update failed.

- ✨ **`browserai_close` closes a session's browser and keeps the session.**
  The browser gets up to a minute to write what it holds to disk, and the profile with its logins
  and cookies, the site storage and the tabs with their history stay. Every browser call that
  names the session is then refused, saying who closed it and why, until `browserai_resume` opens
  it again.

- ✨ **Each session's browser closes after its own idle time, which `idleMinutes` sets.**
  Ten minutes without a window and sixty with one are the defaults, and `never` is allowed. Every
  call that names the session starts the countdown again, whatever its answer, and so does a
  person typing or clicking in its visible window. The close keeps the session, and its next
  browser call is refused until `browserai_resume`, where 1.1.0 started a new blank browser
  without a word. An update installs by itself only once every session's browser has closed, so
  a call that sets a time longer than the default is held back once with a warning saying so.

- ✨ **A session outlives the client that drove it, until its own idle close.**
  Restarting VS Code or a Claude Code session no longer takes a session's browser with it.
  BrowserAI keeps the browser with its pages as they were, until its idle time runs out or its
  window is closed, and the next call or `browserai_resume` that names the session takes it over.

- ✨ **Every close of a session's browser is recorded with its reason, and the agent is told it.**
  A person closing the window, the idle close, a close call with the reason it gave, a crash, an
  update or a stop: the refusal that sends an agent to `browserai_resume`, the resume's own answer
  and `browserai_catch_up` all name the last close. A person closing a visible window now closes
  the session, where the next call used to start a new browser on its own.

- ✨ **A resumed session gets its tabs back.**
  Every launch asks Chromium or Firefox to restore its last session. Tabs, history,
  `sessionStorage`, typed text, scroll position and session cookies came back in all 24 measured
  runs, though Firefox's history was one entry short after BrowserAI's own close, and Chromium
  also restores after its browser was killed. References from
  snapshots taken before the close do not come back, so the resume's answer says to take a new
  snapshot first.

- ✨ **A resume that changes a session's settings is held back once, then reopens the browser with them.**
  The answer names each setting that differs with its last and its new value. The same call sent
  again goes through: a live browser is closed cleanly and opened with the new settings, keeping
  logins, cookies, storage, tabs and history. A resume that changes nothing on a live session says
  the session is already live. An answer that opens a visible window ends by saying that resuming
  with `headed: false` afterwards keeps all of that too.

- ✨ **After an update, a client still holding the old tool list is told so once, with what to do.**
  A client that starts the new BrowserAI by itself sends its next call without asking for the
  tool list again, so a tool that was renamed or removed would fail as though the agent were
  wrong. The first such call is refused once, naming the running version and what that client
  needs, and the next goes through. `browserai_resume` and `browserai_catch_up` also say when
  another BrowserAI build last wrote the session.

- ✨ **`browserai_catch_up` names every file in a session that can hold something sensitive.**
  The profile, HTTP Archives, saved logins, traces, transcripts, what the network tools saved,
  logs, page snapshots, screenshots, PDFs, videos, downloads, files saved by name, the browser's
  temporary files and BrowserAI's own record, each kind with what it holds.

- ✨ **A broken install is shown to you in a toast and on every page of the dashboard.**
  A session whose Playwright lists different tools from the ones the build carries is refused as
  a broken install, and the agent is told to stop and say that BrowserAI needs reinstalling. You
  now see the same, with what is wrong and that the sessions are kept, until a later session's
  Playwright matches again.

- ✨ **The dashboard and the toast name each conversation the way its client shows it.**
  A Claude Code conversation is called what its VS Code tab says, a Codex one by its thread's name
  or its first message, and the tabs of one VS Code window are listed together. The names are read
  from the clients' own files when a page or a toast is drawn, and nothing writes a title, a
  prompt or a session id to a log.
  [`DECISIONS.md`](internals/DECISIONS.md#telling-the-clients-conversations-apart-decided-2026-10-10)
  has the decision.

- 📝 **The README says what to do when an update leaves no BrowserAI.**
  Velopack 1.2.161 can delete the old version and start nothing when another program, such as
  antivirus or backup software, holds a file of the new one open during the swap. Running the
  installer again puts the program back and keeps your data. The report and a fix are upstream as
  velopack/velopack#1086 and #1087.

- 📝 **Why BrowserAI does not expose Playwright's own dashboard is written down.**
  Opening that dashboard connects to every browser it lists and runs script in its pages before
  anybody clicks. The risks that decided it are in
  [`DECISIONS.md`](internals/DECISIONS.md#processes-browsers-and-session-modes).

### Changed

- 💥 **BrowserAI is one program, `BrowserAI.exe`, and a client starts it with `--mcp`.**
  1.1.0 had `BrowserAI.Server.exe` for the clients and `BrowserAI.exe` for a person. The first
  update registers the new command with Claude Code and Codex for all your projects, but a
  project's `.mcp.json` that names `BrowserAI.Server.exe` stops working and has to be set up
  again from the dashboard. A client session that kept the old command across the update stops
  working as well. [`HAZARDS.md`](internals/HAZARDS.md#hazard-index) has the rest.

- 💥 **One BrowserAI runs in the background from sign-in, and each client hands its calls to it.**
  The Task Scheduler starts it when you sign in. It holds every session and runs the dashboard and
  the update. It ends at sign-out, at an uninstall or for an update, never for being idle. The
  BrowserAI a client starts answers the handshake itself and holds a call for up to 150 s while the
  background is not running. A call that meets an update is answered with whether it ran and what
  the client needs to reconnect, which in a Claude Code terminal is `/mcp`. If the background
  crashed, every call says when and which log to read until it is started again, and if it refuses
  its data root, every call says what is wrong and how to fix it.
  [`ARCHITECTURE.md`](internals/ARCHITECTURE.md#the-background-and-its-relays-s-a) says how it fits together.

- 💥 **BrowserAI works only when it is installed in `%LocalAppData%\BrowserAI.app`.**
  A copy installed into another folder with `--installto` sets nothing up and says so at every
  start: uninstall that copy, then run `BrowserAI.exe` again without `--installto`. BrowserAI
  keeps its data in `%LocalAppData%\BrowserAI` and no longer reads `BROWSERAI_ROOT`, so that a
  project's registration finds it on every developer's PC.

- 💥 **`browserai_init` and `browserai_resume` require the four settings a person notices.**
  `headed`, `transcript`, `captureNetwork` and `idleMinutes` decide a window on the screen, what is
  written to disk in plain text, and how long a browser stays open and keeps updates waiting. A
  call that leaves one out is refused, naming every one it left out, and nothing is created or
  changed. The other settings keep their defaults.

- 💥 **`browserai_catch_up` requires a `why`, and a call without one is refused.**
  Its `why` is written to the session's log when this BrowserAI holds the session.

- 💥 **`tracing` is `transcript` now, and a call that sends `tracing` is refused.**
  It writes `session.md`, a Markdown transcript of the run: every browser call with its arguments
  and its result, page snapshots and screenshots included, though a call that fails can be
  missing. Text typed into a page, passwords included, is in it as plain text.

- 💥 **An argument a tool does not have is refused, with the tool's whole definition.**
  Until now an unknown argument was dropped without a word and the call ran. The answer opens
  with *Syntax error:*, names each unknown argument and gives the tool's description and every
  argument it does have.

- 💥 **`browserai_set_purpose` is `browserai_change_purpose` now, with no alias.**
  A call that names the old tool is answered as a call to a tool BrowserAI does not have.

- 🔧 **A call to a tool BrowserAI does not have is told so, with a line for every tool it does have.**
  The answer also says that after an update a tool the client's own list does not show needs a
  reconnect or a new conversation.

- 🔧 **The server instructions keep only what spans tools, and six tools carry a BrowserAI note.**
  Advice about one tool follows upstream's own description of it, behind *BrowserAI note:*. The
  notes give the cost of a full-page screenshot, the `boxes: true` snapshot the three coordinate
  mouse tools need first, and the warnings on `browser_route` and `browser_network_state_set`.

- 🔧 **The tool descriptions, the answers and the log were rewritten.**
  A session is a directory in every text, and another conversation is named by its client and its
  folder, never by a process id. A browser call whose browser download failed says so, and no
  answer tells an agent to delete a session's directory. A failed browser download quotes the
  error line of Playwright's installer whole, and the process log says in words what happened,
  with one event id per line.

- 🔧 **Snapshots carry no bounding boxes unless the call asks for them.**
  Over nine pages boxes cost 175,611 tokens against 105,804 without them, counted on 2026-09-25
  with OpenAI's o200k_base tokenizer standing in for Claude's. `browser_snapshot` still takes
  `boxes: true` for the call that needs coordinates.

- 🔧 **`browserai_list` no longer measures every session it names, and says how old its sizes are.**
  It answers from the measurement the dashboard's Storage page shows, and once that is more than
  a minute old it says *"Sizes were measured 3 minutes ago, and are being measured again."* and
  starts a new one. The page says *"Measured at 14:02:09, 5 min ago."* once its measurement is
  that old. A folder that cannot be read is *"could not be measured"* in the listing, as on the
  page, and what a junction inside a session points at is no longer counted in its size.

- ⚡ **The tool list no longer waits for Playwright to start, and none starts until a session opens.**
  It is compiled into BrowserAI, and each session's own Playwright is checked against it before
  any page exists; one that differs refuses the session as a broken install and names the first
  tool that differs.

- 🔒 **A session's browser keeps its temporary files inside the session.**
  They go in the session's own `temp` folder, which `browserai_catch_up` names and
  `browserai_destroy` deletes with the rest, and a killed launch no longer leaves anything in your
  own `%TEMP%`.

- 🔧 **A hidden Chromium sends the user agent a visible one sends.**
  It sent `HeadlessChrome` where a window sends `Chrome`. With its user agent set on the command
  line, Chromium answers the high-entropy client hints with empty values, as
  [`HAZARDS.md`](internals/HAZARDS.md#hazard-index) records.

- 🔧 **The browser no longer offers to save a password, because nobody can answer the offer.**
  Chromium's offer is a window over the page that the snapshot an agent reads does not show, so
  the page stayed covered and the next call answered about something nobody could see. Firefox's
  password saving is off as well.

- 🔧 **Every clean close gives the browser up to a minute to write what it holds.**
  `browserai_close`, the idle close, a shutdown and an update each ask the browser to close itself
  first. The minute is twice Chromium's 30 s cookie interval, and a shutdown asks every open
  browser at once.

- 🔧 **`mcp-registration.json` records one entry per client.**
  Each entry has its own outcome, and every entry that did not register carries the line to run
  by hand.

- ⬆️ **`@playwright/mcp` moves to 0.0.83 with Chromium 155, and Velopack to 1.2.161.**
  Chromium is 155.0.8059.12 and Firefox is Playwright's build 1553, still 156.0. Every machine
  downloads Chromium once more, 208.8 MB, and one that uses Firefox downloads it again, 130.9 MB.
  A rollback to 1.1.0 downloads Chromium 154 again, 207.3 MB, and Firefox build 1549 on a machine
  that uses it, 130.9 MB. Among upstream's fixes: a dialog that opens while a page loads no longer
  costs the navigation timeout, closing a browser while a download runs no longer crashes
  Playwright, and a page's own tools work with Chromium 155.

- ⬆️ **SQLite 3.54.0 is compiled into BrowserAI, up from 3.53.4.**
  Its source was checked against the hash sqlite.org publishes.

- 📦 **A release publishes three files: the installer, the full package and the update feed.**
  The portable `BrowserAI.zip` is no longer published, and `v1.1.0` was trimmed to the same three
  files after the fact.

### Removed

- 🗑️ **The configuration window is gone, and with it a link a project file could use to run something.**
  Everything it did is on the dashboard. In 1.1.0 a window started inside a repository showed its
  project file's command with the links enabled, so a click on one could run what the file
  planted.

- 🗑️ **Eight more of Playwright's tools are no longer offered.**
  `browser_close`, in favour of `browserai_close`; `browser_resume`, Playwright's debugger control,
  whose name is two letters from `browserai_resume`; `browser_set_storage_state`, which wipes a
  profile's cookies and site storage before it loads a saved file; and `browser_generate_locator`
  with the four `browser_verify_*` tools, because BrowserAI drives a browser for tasks and does not
  write tests. A call that names one is answered like a call to a tool BrowserAI does not have.
  BrowserAI offers 63 of the 72 tools upstream exposes, beside nine of its own.

### Fixed

- 🐛 **Claude Code sessions have BrowserAI's tools again.**
  From 2026-09-30 Claude Code opened its servers at MCP revision `2026-07-28`, which BrowserAI
  accepted and did not implement, so 145 of the 153 connections counted from 2026-09-30 to
  2026-10-04 had no BrowserAI tool to call. BrowserAI offers revision `2025-11-25` alone now, and
  Claude Code falls back to the handshake it used before.

- 🐛 **`browserai_catch_up`'s *last file written* leaves out BrowserAI's own record files.**
  Its own read of a closed session's record writes a file beside it, so a closed session read as
  written 0 seconds ago. The lock, the record and the three files SQLite keeps beside it no longer
  count; a file of the same name inside the profile is the browser's and still does.

- 🐛 **A Chromium screenshot past 16,384 px on a side is refused, where it came back repeated.**
  Chromium repeats the image past that line and still reports success. The refusal names
  [Chromium's issue](https://issues.chromium.org/issues/41347676) and what to do instead:
  screenshots of the viewport while scrolling, or a Firefox session, which takes up to 32,767 px.

- 🐛 **A Firefox started while Shift is held no longer stalls in safe mode.**
  Such a launch waited out Playwright's 180 s timeout, as 4 of 133 measured launches did. BrowserAI
  now starts Firefox with its check for a held Shift key switched off.

- 🐛 **A Chromium browser no longer crashes during a full-page screenshot of a long page.**
  Chrome for Testing samples its own threads in its first 30 s and from time to time after that, and
  a sample that met one particular instruction ended the browser. Full-page screenshots of a
  16,384 px page lost the browser in 5 of 10 measured launches. BrowserAI now starts Chromium with
  that sampling switched off.

- 🐛 **A call whose Playwright ends under it is answered with what happened and how to go on.**
  It used to reach the agent as the name of a .NET exception. It says now that part of the call
  may have happened, and that `browserai_resume` starts Playwright again.

- 🐛 **A resume or a shutdown that meets a close in flight waits for it, and what the close saves is kept.**
  The browser used to be killed about a millisecond into its own close. A destroy still cuts the
  close short, because it deletes what the close would save.

- 🐛 **Playwright's own registry of browsers no longer grows without end.**
  Playwright writes one file per browser and removed none for a profile like BrowserAI's: 4,059
  stood on one machine, which slows Playwright's own listing. A session close and every start
  now prune it, without waiting for it.

- 🐛 **The installer's log carries what each install, update and uninstall hook did.**
  None of those lines ever reached a log. They go into the log Velopack's `Update.exe` writes now.

- 🐛 **A failed removal offers the command that removes BrowserAI, where it offered the one that adds it.**
  The uninstaller and the dashboard print it when they cannot remove BrowserAI from a client.

- 🐛 **A browser download that finishes just as BrowserAI checks on it no longer crashes BrowserAI.**
  BrowserAI checks on a browser download once a second, and a check that ran just after the
  download finished ended the process and every session in it. A check that comes that late does
  nothing now.

- 🐛 **A refusal for a session another BrowserAI is opening names that session's purpose.**
  An agent that asked in the moment between that BrowserAI taking the session's folder and writing
  its record was told the session records no purpose, or, when a different BrowserAI had the
  folder before, was given that one's purpose. Such a request is now answered after the record is
  written.

## The versions before 2.0.0

1.1.0, 1.0.0 and 0.1.0 are in [a file of their own](changelog/1.x.md).
