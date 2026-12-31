<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Decisions on the AI apps

[The page on the decisions](README.md) says how to read this, and what stands on the other pages.

## The background, the relay and the AI apps

- **There is one small relay for each conversation and one background for the user.** The app starts `BrowserAI.exe --mcp`, which answers the opening and the tool list itself and passes calls on. The background has the sessions, the browsers, the page and the updates. An app ends what it started when it closes, so nothing that must live on may be a child of it.
- **The background is started by the Windows Task Scheduler and by nothing else**, for the same reason. A copy that is not installed starts none by itself.
- **A relay and the background are always of the same build.** Between two versions nobody could say what a call means.
- **One background holds every browser, so its crash ends every session.** That is the price of sessions that outlive their app, and it is accepted. What a crash can cost is the last half minute of new cookies.
- **After a crash nothing starts the background again but the person, from the Start Menu.** Every call is answered at once with what happened. A program that restarts itself after a crash can do so all night. A crash from before the last sign-in to Windows no longer counts, because the sign-in starts a background again. Sleep does not end a sign-in, and a start with Fast Startup is a new one.
- **A sign-in task that a person switched off stays off, also through an update, and the answer names it.** A task that a person deleted comes back when they open BrowserAI from the Start Menu, and not by an update. Only a first task, which the hook of an update could not register, is made by the start after that update.
- **A background that hangs is reported after 150 seconds, and only a person ends it**, by starting BrowserAI once more. *Not taken:* a relay that ends it, which would take the browsers of all other conversations with it. That start ends only a background that answered nothing at all in those 150 seconds, not even `browserai/alive`, which is asked beside the page. On a busy PC the page alone can be slow while every browser works, and then nothing is ended and the person is told so.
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
