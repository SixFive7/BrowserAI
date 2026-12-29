<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# What BrowserAI knows about other programs

This folder holds the facts about other people's programs that BrowserAI is built on, so that somebody can see what a new version of such a program may break.

A fact is here because our code, a build script or a test relies on it. What BrowserAI itself does stands in the code and in [Architecture](../architecture.md), and why it does so in [the decisions](../decisions/README.md).

## Which page is about which program

| Page | Programs |
|---|---|
| [Playwright](playwright.md) | `@playwright/mcp`: its settings, how it starts a browser, its tools and their answers |
| [What Playwright writes, closes and downloads](playwright-files.md) | `@playwright/mcp` and `playwright-core`: files, the end, the download of a browser, the package, Node |
| [Chromium](chromium.md) | Chromium, as Playwright ships it |
| [Firefox](firefox.md) | Firefox, as Playwright ships it |
| [Windows](windows.md) | Windows: files and paths, windows and input, notifications, the address of the page |
| [Windows: processes](windows-processes.md) | Windows: starting and ending programs, priority, mutexes, pipes, scheduled tasks, signing out; .NET on Windows |
| [The installer](installer.md) | Velopack and its tool `vpk` |
| [MCP](mcp.md) | the protocol, and the .NET library `ModelContextProtocol` |
| [AI apps](ai-apps.md) | Claude Code, Codex, DeepSeek Harness, RegisterAI |
| [Toolchain](toolchain.md) | the .NET SDK, the native compiler, NuGet, npm, TUnit, SQLite, PowerShell, git, GitHub |
| [Numbers](numbers.md) | every time, size and count that BrowserAI tunes, those that others set included |

Four words come back on every page:

- **The relay** is the BrowserAI process that an app starts for one conversation. It speaks with the app over standard input and output.
- **The background** is the one BrowserAI process of a user that has the sessions. The relay passes calls on to it.
- **The browser server** is Playwright's MCP server, `@playwright/mcp`: a `node.exe` for each open session. The background starts it, and it starts the browser.
- **The suite** is the tests under `tests/`. Where **Check again** names a test, that test holds the fact on every run.

## How a fact is written

```markdown
### DeepSeek Harness gives a tool call up after 60 seconds

One or two sentences on what follows from it, where the heading does not say it all.

- **Holds for:** DeepSeek Harness 0.4.0-rc.1
- **Relied on by:** `RelayConstants.AnswerWithin`
- **Check again:** let a server answer a call after 67 seconds. The app gives up after 60 and says so to the server.
```

- **The heading** is the fact itself, as a sentence.
- **Holds for** is the newest version with which somebody checked it. It is never a guess, and it is not the version that BrowserAI uses today.
- **Relied on by** names the type, the script or the test that would be wrong if the fact changed. When nothing of ours relies on it any more, take the fact out.
- **Check again** says what to do and what to see, so that somebody without the old scripts can do it.

## When a program gets a new version

1. Go through every fact whose *Holds for* names that program. A search for the name in this folder finds them.
2. Do what *Check again* says. Where it names a test, the test is the check.
3. When the fact still holds, write the new version in *Holds for*.
4. When it does not, correct the fact and the code that relies on it in one commit.

Leave the old version standing for what you did not check, so that the page stays honest. [The upstream review](../upstream-review.md) says when a new version is taken and what else it needs.

## Rules

- Never change a fact by thinking about it. Check it again, or take it out together with what relies on it.
- Read a fact off the program itself: run it, or read its code. Documentation alone is good enough only where the fact says so.
- When a check finds nothing, show first that it can find something.
- A check never touches the settings, the browser or the sign-in of the person who uses the computer. Give the program a folder of its own.
- **A fact stands on one page.** Another page that needs it links to it. Written twice, one of the two is forgotten at the next check.
- Every page except the numbers ends with **Not known**: what somebody looked for and did not find, or could not try, with one line for each question that still matters.
- A new fact goes on the page of its program. A new number goes in [Numbers](numbers.md) as well when BrowserAI tunes something by it.
