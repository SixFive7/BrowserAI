<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Reference

# Every setting

This page lists what can be set in BrowserAI: by an agent for a session, by you on BrowserAI's page, and at the start of the program.

## Settings of a session

An agent gives these to `browserai_init` when it makes a session, and to `browserai_resume` each time it opens one again. Only `browser` stays the same for good. You can ask for any of them in your own words.

| Setting | Default | What it does |
|---|---|---|
| `headed` | none, the agent must say it | `true` gives the browser a window on your screen, `false` hides it. Chromium's window comes to the front and takes the keyboard when it opens, and Firefox's may |
| `idleMinutes` | none, the agent must say it | After how many minutes without use the browser closes: a whole number from 1, or `"never"`. The usual values are 10 hidden and 60 with a window. A longer time is held back once with a warning, because it keeps updates waiting |
| `transcript` | none, the agent must say it | `true` writes `session.md`, with every call, everything typed and every answer, in a new `output\session-<time>` folder. **Passwords are in it as plain text.** A call that failed can be missing |
| `captureNetwork` | none, the agent must say it | `true` writes every request and answer to an HTTP Archive, a `.har` file in `output`, one for each run. **Login cookies are in it as plain text.** [More below](#network-capture) |
| `browser` | `chromium` | `chromium` or `firefox`. Only `browserai_init` takes it, because a profile belongs to the browser that made it |
| `viewport` | `1920x1080` | The size of the page, written as `"1280x720"`, from 200 to 4096 on each side. It also decides what a screenshot costs |
| `device` | none | A phone or a tablet to act as, by [Playwright's name](devices.md). It brings its own size, so `viewport` beside it is refused |
| `locale` | that of your PC | The language pages are asked in, such as `en-GB` |
| `timezone` | that of your PC | The time zone pages see, such as `Europe/Amsterdam` |
| `ignoreHTTPSErrors` | `false` | `true` goes on when a certificate is not valid, on every site of the session. For a test site of your own |
| `debug` | `false` | `true` writes everything the session logs in BrowserAI's own log. It is only for finding a fault in BrowserAI itself, when you ask for it |

`browserai_resume` counts a setting with a default that is left out as that default, and not as what the session had before.

What starts the idle time again: every call that names the session, whatever its answer, and your own input in a visible window.

### What a screenshot costs

BrowserAI does not make a picture smaller on the way to the agent. As Claude counts images:

| Size | Tokens |
|---|---|
| 1280x720 | 1,196 |
| 1920x1080 | 2,691 |
| 2560x1440 | 4,784, which is the most one picture can cost |

### Network capture

- It begins when the browser starts and has nothing from before that.
- The file is written when the browser closes properly. A browser that is killed loses it, and the answer says so when BrowserAI itself had to end it.
- The site's service workers are blocked while it is on, because their traffic would be missing from the file. A site that works offline behaves differently then.
- A tab with an `isolatedContext` other than `"default"` is refused while it is on, because Playwright would leave its traffic out.

### What is the same in every session

These are not settings:

- Everything a page writes to its console is kept, and the agent chooses how much it reads.
- The theme a page sees is that of Windows. An agent can ask for light or dark with `browser_emulate_media`.
- The screen a page is told of is your main screen, when that is wider and higher than the `viewport`. When it is not, the page is told of a screen as large as the `viewport`. Two cases differ: Firefox with a window always tells of your screen, and a `device` has a screen of its own. To see how a page looks on a small screen, set the `viewport`.
- Both are read from Windows each time the browser starts.
- Pop-ups that nobody clicked for are stopped. A window that an agent's click opens still opens.
- [What a page may do without asking](../guide/privacy.md#what-a-web-page-may-do) is fixed.
- A browser tool can read and write files only in the session's `output` folder. `browser_run_code_unsafe` is outside this, once you [switched it on](#settings-on-browserais-page).

## Settings on BrowserAI's page

| Setting | Where | What it does |
|---|---|---|
| *Let apps use every BrowserAI tool without asking* | Your AI apps | Gives the approval in Claude Code and Codex, or takes it back |
| *Keep BrowserAI set up for all my ... projects* | Your AI apps, a switch for each app | Off takes BrowserAI out of that app and keeps it out |
| *Let agents run their own code on this PC* | Your AI apps | On lets an agent use `browser_run_code_unsafe`, [which can do what a program of yours can](../guide/privacy.md#what-an-agent-may-do). It is off until you switch it on |

The first two are kept in `%LocalAppData%\BrowserAI\settings.json`. Delete that file to go back to what a new install has: every app on, with the approval, also one you had switched off. When BrowserAI cannot read the file, the page has the button *Reset to defaults*, which does the same and keeps the old file.

The last one is a file of its own beside it, `own-code.txt`. A click on it works at once, in every open session, and code that runs already goes on to its end. When the file is missing, damaged or held by another program, the switch is off.

Automatic updates, the start at sign-in and the ten minutes that a quiet conversation holds an update have no setting.

## Starting the program

`BrowserAI.exe`, the installer:

| Argument | What it does |
|---|---|
| none | Installs, with a window |
| `--silent` | Installs without a window or a question |

`--installto` is an argument of the installer's own maker. A copy that you install to another folder with it is not set up in any app and says so at each start.

`%LocalAppData%\BrowserAI.app\current\BrowserAI.exe`, the program:

| Argument | What it does |
|---|---|
| none | Opens BrowserAI's page, and starts BrowserAI when it does not run |
| `--mcp` | What an AI app starts: a connection between that app and BrowserAI |
| `--report <file>` | Writes a report of the install and of each AI app's set-up to a JSON file, and stops |

The other arguments are for BrowserAI's own use. It has no environment variable of its own for you to set.

---

Previous: [Tools that a web page offers](page-tools.md) | Next: [Phones and tablets by name](devices.md) | [All pages](../README.md)
