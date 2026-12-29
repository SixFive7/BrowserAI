<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Decisions on sessions

[The page on the decisions](README.md) says how to read this, and what stands on the other pages.

## Sessions, their folders and logins

### The folder is the session

- **A session is a folder, and its path is its name.** There is no number or handle to remember: a model can lose a handle in a long conversation, and a path it can always write again. There is no default folder. The caller names one, in full.
- **Any local folder is accepted, and one that already holds files is held back once.** `browserai_destroy` deletes all of the folder, so an agent that names a person's project folder has to say so twice. A folder that Windows does not let BrowserAI list is refused every time, because then nobody can say what a destroy would take.
- **A new session in BrowserAI's own program folder is refused**, under every spelling of it. An install empties that folder and an uninstall deletes it. A session that an older version made there still opens, the resume says to move it, and an update waits for it.
- **A session inside another one's folder, or around one, is held back once, with the paths.** It is sometimes meant, and a separate folder is nearly always better. An `init` looks at up to 10,000 files and folders, the nearest first, and at the index, so that it answers soon in a folder of any size, and says when it did not see everything.
- **A destroy never deletes another session.** It refuses and names those that lie in the folder. That is a refusal and no hold-back, because what goes with them is their logins. It looks at the whole folder, which costs less than the delete that follows. The delete can wait after that look, for a program that reads the record, so nothing that was found earlier decides. It asks about each folder again when it comes to it, by the names in it: what can be a session stays, and so does the record of the one around it. It holds the folder of the session itself all that time, so that nobody can put another in its place. A file that is only named like a record goes first and by itself, while it is held open. *Not taken:* remembering which folders were found to be none, because a session can be at that path by then.
- **A record among the downloads is no session.** A page chooses the name of a file that it lets the browser download, and what is in it, so a whole record in `output` or `downloads` would keep the session around it for ever. One of a session's own folders beside it shows a session all the same, because no page can make a folder there.
- **A copy is another session, also for a call that waited.** It begins at the same time as its original, so a call knows its session by the file of the record as well.
- **A resume of a session from elsewhere is held back once**: the folder is not in this install's index, and its record names another folder, one that the index does not know either. Whoever made it chose the browser profile it brings, with add-ons, a proxy and tabs. A person's own session that was copied is not held back, because the index knows the original's folder. One that was moved is not either, until the sweep at the next start removes the entry of the folder that is gone. *Not taken:* a sign of its own in each record, which a person's own sessions on a second PC would lack as well.
- **A session's own folders may not be links.** What the browser saves would land somewhere else, and a destroy would leave it there. Such a session is refused.
- **All paths go through `CanonicalPath`.** One folder has one name, however it was written: a substituted drive, a junction, a short name and the `\\?\` prefix are all resolved. Refused are:
  - a network folder or a mapped network drive, because one share that does not answer holds up every session on the PC;
  - a name Windows cannot keep: one that ends in a dot or a space, a device name, a stream, a wildcard.

  A path is judged when it is named, and not again later. A path read back from a record is compared as text and never asks the disk.
- **Nothing expires and nothing is cleaned up.** Only the agent deletes a session, with `browserai_destroy`, or the person does in Explorer. The agent that made a session is told to destroy it when the work is done, and at once when it held a login. BrowserAI cannot know that nobody needs a session any more, and a wrong guess deletes somebody's login.
- **A destroy takes everything else in the folder**, screenshots and downloads too, and says so in its description. It first writes into the record that it began, waits until the last process of the session is gone, and when something is left it names what. If the record itself is still open somewhere, the answer is that the session was not destroyed yet.
- **A folder that was moved is repaired at the next resume. One that was copied is resumed too, and told that it is a copy**, because its purpose and its logins are those of the original. When the drive of the old folder is not there, nobody can tell which of the two it is, and the answer says that. A network path out of a record is not looked at: Windows would sign in to that server.
- **What BrowserAI keeps of the work is in two places only**: its own data folder and the session folders that callers named. What an install changes in Windows and in the AI apps is on [the files page](../../docs/reference/files.md).

### Who may use it, and what is written down

- **One conversation uses a session at a time.** The others are refused for as long as that conversation's app is connected, and are told which one has it. When it is gone, whoever names the session next takes it over.
- **The lock is an open file, `browserai.lock`**, and Windows releases it when the process ends, however it ends. Taking a session never waits: the answer says at once who holds it. Named locks are always `Global\`, for the whole PC. A fallback to `Local\` would give two sign-ins two different locks for one folder, and neither would notice.
- **The list of sessions needs no lock.** It is one small file for each session, written beside and moved into place, and one that points at nothing is passed over.
- **Every call is a row in the session's own record**, with its reason and how it ended. Its arguments and its answer are left out, except that a call that failed keeps the error. A caller that stops waiting is an ending too, and the row says what became of the work. A look with `browserai_catch_up` is a row too, also while another conversation has the session, so that the record shows who read what. A look starts the idle time anew, as every call does, and does not change when the session was last used.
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
- **Tabs come back through the browser's own way of restoring them, in both browsers.** BrowserAI keeps no list of tabs. Chromium is told to continue where it left off, and is started with `--hide-crash-restore-bubble`, so that the tabs also return after a browser was killed. For Firefox a resume starts the browser at once, waits until the reopened tabs have settled, closes the blank page that Playwright opens, and says which tabs came back (`TabRestore`). A browser server that gives no answer is waited for no longer than five minutes, counted from the beginning of the opening: one that hangs before the session is open would otherwise hold its folder, and no close could reach it. Playwright by itself waits three minutes on a restored page that is dead. This part comes out when Playwright handles it.
- **The profile folder is checked before a browser starts.** A Chromium that a policy of Windows sends to another profile folder is refused, because the session's logins would then lie in a folder that nobody knows of.

### Closing

- **There is one tool to close, `browserai_close`, and after any close the session is closed until a resume.** A browser call never opens it again by itself: the caller would work on in an empty browser and not know why. The refusal gives the cause of the close.
- **Every end of a session is recorded with its cause** (`CloseReasons`): a call, no use for a time, a person who closed the window, a crash, a Windows sign-out, an update, or an app that went away with no browser open. "The browser is gone" is no answer to a model that has to choose what to do next.
- **A browser is asked to close and gets up to a minute for it**, twice the time in which Chromium writes its cookies to disk. Whoever meets a close that is under way waits for it, and only a destroy cuts it short, after it has looked for another session in the folder that would stop it. A browser that is killed loses the last login. When the browser does not confirm that it closed, also because it ended on its own at that moment, the answer, the record and the next resume say that something may be lost. The record says so from before the browser is asked, and takes it back when the browser has answered, because BrowserAI itself can end in between.
- **An unused browser closes after 10 minutes when it is hidden, and after 60 when it is visible.** The agent sets another number of whole minutes, or `never`, with `idleMinutes`. Longer than usual is held back once. Every call that names the session starts the time anew, and so does a person who types or clicks in the window. One check looks at all visible windows together, without a hook in the keyboard or the mouse (`VisibleInputWatch`). Playwright's own idle time is switched off, because it would end the browser and tell nobody.
- **A session outlives the app that opened it**, also while a call or a resume is still starting its browser. An app that crashes or restarts would otherwise take the work with it. The idle time ends what nobody comes back for.
- **While a window is visible, nearly every answer about its session ends with a reminder** to resume without it, unless the person must act in it or asked to keep it (`VisibleWindowReminder`). A window that stays open is in somebody's way.
- **At a Windows sign-out every browser is asked to close**, within the 5 seconds Windows gives. When a person ends the task in the Task Scheduler, Windows gives nothing, and the browsers end with the job.
- **A browser that dies under a session is repaired by a resume**, and by nothing before it.
