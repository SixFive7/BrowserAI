<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# Decisions on the product

[The page on the decisions](README.md) says how to read this, and what stands on the other pages.

## What BrowserAI is and is not

- **One install for each Windows user, which all their projects share, with one way to update.** [Where things are](../facts/installer.md#where-things-are) has the folders. The alternative is a script that is copied into each project: a fix reaches one copy, every start fetches a version nobody tested, a wrong setting is dropped without a word, and a relative path loses a login. In BrowserAI what was tested is what runs, and nothing is resolved from the internet on the user's PC but the browsers, at a revision the build fixed.
- **A failure is always told.** To the model in the answer, to the person on the page or in a notification, and to a builder in the log. The failure that nobody can see is the one that costs days.
- **It is a proxy and not an implementation.** Playwright's MCP server does the browser work. BrowserAI adds what is around it: sessions, their lifetime and record, the browsers, the AI apps and the updates. So there is no `Microsoft.Playwright` package, no snapshot system of our own, no schema written by hand for a Playwright tool, and no tool made of several Playwright calls. Whatever is built beside Playwright has to follow it for ever.
- **Playwright is the only engine.** Others offer fewer tools, and a second one doubles every review.
- **Chromium by default, Firefox beside it, no WebKit.** Most people use a Chromium browser, so that is what a site is most often made for. A session keeps the browser family it was made with, because a profile belongs to the browser that wrote it.
- **One Node process for each session**, started as Playwright's own `cli.js`. *Not taken:* one Node process for several sessions through Playwright's `createConnection`, which needs JavaScript of our own between BrowserAI and Playwright.
- **C# compiled with NativeAOT, and nothing needed on the PC.** No Node, .NET or Chrome has to be installed. BrowserAI must end exactly the processes it started, and Windows gives job objects and named mutexes for that, which Node offers no way to.
- **One windowless `BrowserAI.exe`, and its arguments choose the job.** The installer starts the program after an install, where a console program would show a console window, and an AI app always gives a server its pipes. One file also means that no part can be of another version than the rest.
- **The AI does not work in a browser that the person has open.** Whoever wants an AI to go on where they are signed in asks for a session with a visible window and signs in there, which works in both browsers. *Not taken:* Playwright's extension, an add-on of our own, and a Firefox restarted in remote mode. Each hands an AI the logins of the person's whole browser or needs code in it that we would have to maintain.
- **Playwright's dashboard is not offered.** It reaches every browser on the PC, past BrowserAI's lock, reasons and records, and it can stop a browser that an agent is using. It does not see BrowserAI's browsers when a person starts it from a Playwright of their own, because BrowserAI does not ask Playwright to [list them](../facts/playwright-files.md#a-browser-is-listed-for-other-programs-only-on-request). A picture of a hidden session on BrowserAI's own page is not offered either: a picture taken through the session's browser server uses up events that belong in the agent's next answer.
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

## Security and privacy

- **BrowserAI steers an honest agent and does not hold a hostile one.** An agent runs as the same Windows user and can read the cookies from the disk itself, so a wall inside BrowserAI would only look like one. A mistake is refused all the same, and a defect is still repaired. When somebody proposes a new refusal, the question is which honest mistake it prevents.
- **A session's `profile` folder is closed to other accounts, and the other folders are not.** An agent chooses where a session lives, and in a folder on `C:\` every account of the PC can read. Codex 0.166 can run an agent's commands on Windows under an account of its own, so `output` has to stay readable, with the recordings in it. *Not taken:* closing the whole session, and changing a `profile` folder that is already there, whose rights somebody may have set on purpose.
- **A session folder holds logins, and is treated as a password would be.** The texts of `browserai_init`, `browserai_catch_up` and the tools that save logins say so, because the text a model reads is the only place where a warning reaches it.
- **BrowserAI itself sends nothing to anybody.** It goes out only to ask for an update, and to download one or a browser.
- **There is one log for the program, in the data folder, kept 30 days**, and none for each session. Without `debug` it has only a session's warnings. A page's address is cut down to the site, and typed text, headers and the value of a slow call never come into it.
- **What a new Playwright changes in the tools is read by a person before it ships.** The tests compare it with a snapshot of the tool list, the configuration, the command line and the browsers, and each difference needs a verdict or a review ([how](../upstream-review.md)).

## The licence

- **The source is open to read and use, and not to compete with**, and each version becomes MIT after five years. It is the Functional Source License with five years in place of two, which is why every file names it `LicenseRef-BrowserAI-FSL-1.1-MIT-5yr`: the published name `FSL-1.1-MIT` means the two years.
- **The repository is public**, so that anyone can read what runs on their PC.
- *Not taken:* Apache-2.0 or MIT from the start, with which anyone may sell it the next day, and AGPL, whose rule for services does nothing for a program that runs on the user's own PC.
- **Code that a generator makes from somebody's data may ship**, with that data's notice beside it.
- **What BrowserAI ships of others keeps its own licence**, and [the list of it](../third-party.md) says what each asks.
