<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# The parts of BrowserAI

This page shows a developer which processes BrowserAI consists of, which project holds what, and where in the code to look first.

## One program, started in several ways

There is one executable, `BrowserAI.exe`. What a start does follows from its argument:

| Start | Who starts it | What it does |
|---|---|---|
| `--mcp` | An AI app, one for each conversation. DeepSeek Harness starts one for all its chats | The **relay**: speaks MCP with the app over standard input and output, and passes each call to the background over a named pipe |
| `--background` | Windows, through a task at sign-in | The **background**: one for each user, or more exactly for each pair of an install and a data folder, so that a test install has its own beside yours. Holds the sessions, serves the page, installs updates |
| none | A person, from the Start Menu | Starts the background when it does not run, asks it for the page's address, and opens that in the person's browser |

```mermaid
flowchart LR
    app["AI app"]
    subgraph one ["BrowserAI.exe"]
        relay["relay<br>--mcp"]
        back["background<br>--background"]
    end
    subgraph job ["for each session, in a job object of its own"]
        node["node.exe<br>@playwright/mcp"]
        browser["browser"]
    end
    task["Task Scheduler"]
    page["the person's browser"]
    app -->|standard input and output| relay
    relay -->|named pipe| back
    back -->|standard input and output| node
    node --> browser
    task -->|at sign-in| back
    page -->|127.0.0.1| back
```

**The relay is small on purpose.** It answers `initialize` and the list of tools itself, from what is compiled into it, and starts within an app's time limit. An app may close and start it as it likes. The sessions live in the background. When a relay goes, the background lets go of its sessions that have no browser open and no call running, and keeps the others for the next conversation until their idle time is over.

**Each session's browser runs in a job object of Windows.** However the background ends, Windows then ends the browser and its server with it.

## Where the code is

| Folder | What is in it |
|---|---|
| `src/BrowserAI` | The program: the relay, the background, the sessions, Playwright's server as a child process |
| `src/BrowserAI.Core` | What the other two share: the pipe, updates, the set-up in AI apps, the log, calls into Windows |
| `src/BrowserAI.App` | The page and the start by a person. A library linked into the program |
| `tests/BrowserAI.Tests` | The suite. `Harness/` has its stand-ins for an app, a child and a browser |
| `tests/BrowserAI.TestProbe` | A small program that some tests start as another process |
| `build` | The scripts for the payload, the test runs and a release |
| `payload` | Node, `@playwright/mcp` and RegisterAI, as they ship. Built and not in Git |
| `upstream-snapshots` | What Playwright's server says of itself: its tools, settings and browser versions |
| `third-party/sqlite` | SQLite's source, compiled into the program |

## Where to look first

| You want to change | Begin at |
|---|---|
| The text of a tool of BrowserAI's own | `src/BrowserAI/Sessions/SessionToolSurface.cs` |
| Which tools of Playwright are passed on, or BrowserAI's note on one | [`tool-verdicts.json`](../tool-verdicts.json), the root of the repository |
| What an agent reads when something is refused | `src/BrowserAI/Sessions/SessionErrors.cs`, and `src/BrowserAI/Relay/RelayErrors.cs` for the relay |
| What a session does when it is opened, closed or destroyed | `src/BrowserAI/Sessions/SessionManager.cs` and `LiveSession.cs` |
| The settings Playwright and the browser are started with | `src/BrowserAI/Runtime/BrowserConfiguration.cs` |
| The answer `still_running` | `src/BrowserAI/Proxy/SlowCalls.cs` |
| The download of a browser | `src/BrowserAI/Runtime/BrowserProvisioner.cs` |
| BrowserAI's page | `src/BrowserAI.App/Page/`, one file for each page's content |
| Updates and their notifications | `src/BrowserAI.Core/Updates/` |
| The set-up in the AI apps | `src/BrowserAI.Core/Registration/` |
| A time or another number | [`kb/numbers.md`](../kb/numbers.md) names the member that holds it |

[`ARCHITECTURE.md`](../ARCHITECTURE.md) goes through all of it, area by area.

## Four ideas that explain most of the code

- **It is a proxy.** Every tool of Playwright that is passed on keeps its name, its description and its arguments. BrowserAI adds `session`, `why` and now and then a note, and takes the two off again before it passes a call on. The build compiles Playwright's own list in, and each session's server is held to it. [The scope](scope.md) says where the line runs.
- **A session is its folder.** There is no central store that a session depends on. The open handle on `browserai.lock` is who owns it, and Windows lets go of it however its owner dies. [Sessions](../ARCHITECTURE.md#sessions)
- **A failure is told.** Playwright's server can report success over MCP and carry the error inside the answer. BrowserAI reads that and never hides it. [The founding reasons](../DECISIONS.md)
- **No worker thread waits.** Every wait is asynchronous, and the build refuses the calls that are not. What Windows offers only as a call that waits runs on a thread of its own. [`AGENTS.md`](../AGENTS.md) has the rule.

---

Previous: [Build and test](build.md) | Next: [The scope](scope.md) | [All of internals](README.md)
