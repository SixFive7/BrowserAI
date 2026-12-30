<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# Your AI apps

This page explains how BrowserAI is set up in Claude Code, Codex and DeepSeek Harness, how to change that, and how to set up another app by hand.

## What BrowserAI sets up

The installer looks for each app it knows and writes two things in that app's own settings, for all your projects:

1. **One entry named `browserai`**, which tells the app how to start BrowserAI.
2. **The approval of BrowserAI's tools**, so that the app does not ask you before each call.

An app you do not have is skipped. BrowserAI writes both with [RegisterAI](https://github.com/SixFive7/RegisterAI), a small program by the same author that comes with it.

Each time BrowserAI starts it looks at its entry in each app and puts back what is missing or out of date. So an app that you install later is set up the next time you sign in to Windows. An app that you switched off stays off.

## Change it on BrowserAI's page

Open **BrowserAI** from the Start Menu and choose **Your AI apps**.

<p align="center"><picture>
<source media="(prefers-color-scheme: dark)" srcset="../../assets/page/apps-dark.png">
<img src="../../assets/page/apps-light.png" width="720" alt="The page Your AI apps. At the top the switch Let apps use every BrowserAI tool without asking. Below it the card Code outside the page, with the switch Let agents run their own code on this PC, which is off. Then a card for Claude Code, set up for all your projects, with the switch Keep BrowserAI set up for all my Claude Code projects and the button Set up again for all my Claude Code projects.">
</picture></p>

- **A switch for each app**, for example *Keep BrowserAI set up for all my Claude Code projects*. Switch it off and BrowserAI takes its entry for all your projects and its approval out of that app, and stays out. The card says so if that did not work. An entry in [a project's own file](#project-files-that-name-browserai) is yours to take out.
- **A button for each app** that writes the entry again after you changed it.
- **One switch for the approval**, *Let apps use every BrowserAI tool without asking*.
- **One switch for code outside the page**, *Let agents run their own code on this PC*. It is off until you switch it on. On lets an agent use `browser_run_code_unsafe`, which [can do on your PC what a program of yours can](privacy.md#what-an-agent-may-do). A click counts at once, in every open session.
- **Why it failed**, on the app's card, when BrowserAI could not set itself up there. Where the app has a command for it, the card shows the exact line for your PC.

## Let it ask you first

Switch off *Let apps use every BrowserAI tool without asking*. BrowserAI then takes its approval back from Claude Code and Codex, and each asks you or not by its own settings, as it does for any other tool. The app's card says what those settings come to. DeepSeek Harness asks before no tool at all and has no setting for it.

What the approval is, in each app:

| App | What BrowserAI writes |
|---|---|
| Claude Code | The rule `mcp__browserai__*` under `permissions.allow` in your own `settings.json` |
| Codex | The line `default_tools_approval_mode = "approve"` in BrowserAI's own entry in your `config.toml` |
| DeepSeek Harness | Nothing; it never asks |

The approval and your own rules can meet:

- The rule in Claude Code goes by the name `browserai`. It also covers another server of that name, for example one that a project sets up.
- Switching the approval off also removes the rule when you wrote it yourself. Switching it on again takes out a rule of yours that made Claude Code ask for BrowserAI alone, and a stricter setting for BrowserAI in Codex.
- A rule of your own that refuses BrowserAI's tools, or that makes Claude Code ask before every server's tools, wins over BrowserAI's. BrowserAI leaves such a rule where it is.

## After an update of BrowserAI

An update ends the connection of every open conversation. Claude Code in VS Code connects again by itself. In a terminal, in Codex and in DeepSeek Harness it can take a step of yours: [After an update](updates.md#after-an-update) has it for each app.

## Set up an app by hand

When BrowserAI could not write its entry, the app's card on **Your AI apps** shows the line for your PC. It looks like this, for PowerShell:

```powershell
claude mcp add browserai --scope user '--' "$env:LOCALAPPDATA\BrowserAI.app\current\BrowserAI.exe" --mcp
codex mcp add browserai '--' "$env:LOCALAPPDATA\BrowserAI.app\current\BrowserAI.exe" --mcp
```

Keep the quotes round `--`. PowerShell takes a bare one away when the app's command is a script, which is how npm installs it.

Codex from the Microsoft Store does not put `codex` on your PATH, so PowerShell may not know the command. Put this in the file `config.toml` in the folder `.codex` of your user folder instead:

```toml
[mcp_servers.browserai]
command = 'C:\Users\<you>\AppData\Local\BrowserAI.app\current\BrowserAI.exe'
args = ["--mcp"]
```

DeepSeek Harness has no such command. Add a server in its settings as described next.

## Set up another app

Any app that can start a local MCP server, also called a *stdio* server, can use BrowserAI. BrowserAI was tried with the three apps above and with no other. In that app's settings, add a server with:

| Setting | Value |
|---|---|
| Name | `browserai` |
| Program or command | `C:\Users\<you>\AppData\Local\BrowserAI.app\current\BrowserAI.exe`, with your own user name |
| Arguments | `--mcp` |

Many apps keep this in a JSON file, in this shape. Mind the two backslashes:

```json
{
  "mcpServers": {
    "browserai": {
      "command": "C:\\Users\\<you>\\AppData\\Local\\BrowserAI.app\\current\\BrowserAI.exe",
      "args": ["--mcp"]
    }
  }
}
```

BrowserAI speaks MCP at the versions `2024-11-05`, `2025-03-26`, `2025-06-18`, `2025-11-25` and `2026-07-28`, and answers an app at the one it asks for. It does not read several requests in one message, which only `2025-03-26` allows.

## Where BrowserAI looks for the apps

If your app is not found, compare where it is with this list.

| App | Places |
|---|---|
| Claude Code | `PATH`; `~\.local\bin`; an npm global install; each `PATH` folder that holds `claude.cmd`; `%AppData%\npm`; the VS Code extension's folder under `~\.vscode\extensions` |
| Codex | `PATH`; `~\.local\bin`; the Microsoft Store app's own `codex.exe`; that app's list under `%LocalAppData%\OpenAI\Codex`; `%AppData%\npm` |
| DeepSeek Harness | `PATH`; `~\.local\bin`; its desktop app's own folder; `%AppData%\npm` |

A set-up that fails never stops the install. Each change and each failure is written in BrowserAI's log and in `%LocalAppData%\BrowserAI\mcp-registration.json`.

## Project files that name BrowserAI

BrowserAI writes no file in your projects. Version 2.0.0 and older could do that from their page: it wrote a `.mcp.json` for Claude Code or a `.codex\config.toml` for Codex.

**Such a file keeps working.** It names `BrowserAI.exe` with `--mcp` and no folder, and the app finds that name on the PATH. An app that was already running when you installed BrowserAI finds it after a restart, when `%LocalAppData%\BrowserAI.app\current` is on your PATH. The install puts it there. If it is missing, add it yourself: in Windows, open **Edit environment variables for your account** and choose **Path**. That does not work when the path of the folder has a semicolon in it, because a semicolon separates two folders there, and the install leaves such a folder out. Put the full path of `BrowserAI.exe` in the project's file then, or take BrowserAI out of the project. Codex reads a project's own file only in a project you have trusted.

**To take BrowserAI out of a project**, delete its entry from the file by hand: in `.mcp.json` the entry `"browserai"` inside `"mcpServers"`, and in `.codex\config.toml` the table `[mcp_servers.browserai]` with the lines under it. The app then uses the entry for all your projects, if there is one.

**A file that names `BrowserAI.Server.exe`** comes from BrowserAI 1 and starts nothing any more. Put `BrowserAI.exe` with the argument `--mcp` there, or delete the entry.

While BrowserAI is set up in Claude Code for all your projects, its approval also covers the `browserai` of such a project file. That follows from how RegisterAI describes the approval and was not measured.

---

Previous: [Calls that take long](slow-calls.md) | Next: [BrowserAI's page](page.md) | [All pages](../README.md)
