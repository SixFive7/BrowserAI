<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

<h1 align="center"><img src="assets/icon-128.png" alt="The BrowserAI icon: a globe with a reading eye" width="44" height="44" align="absmiddle"> BrowserAI</h1>

<p align="center"><b>A real web browser for the AI agents on your Windows PC.</b><br>
Sign in once and stay signed in. Let another AI take the work over. Read back every step with its reason.</p>

<p align="center"><a href="#install"><b>Install it on Windows 11</b></a>
&nbsp;|&nbsp; <a href="docs/README.md">Documentation</a>
&nbsp;|&nbsp; <a href="CHANGELOG.md">What is new</a></p>

Ask Claude Code, Codex or DeepSeek Harness to open a page, fill in a form, download last month's
invoices or show you your own site as a phone sees it. It does that in a browser of its own, on your
PC, while you go on working in yours.

<p align="center"><picture>
<source media="(prefers-color-scheme: dark)" srcset="assets/page/map-dark.png">
<img src="assets/page/map-light.png" width="640" alt="BrowserAI's own page. On the left three conversations: one in Claude Code, one in Codex and DeepSeek Harness. In the middle BrowserAI. On the right five browser sessions, four hidden and one with a window on the screen, each with the time after which it closes by itself. One of the five is kept: its conversation has ended.">
</picture><br>
<sub>BrowserAI's own page shows which conversation uses which browser. The names in this picture are invented.</sub></p>

## Install

You need 64-bit Windows 11 and an AI app. BrowserAI sets itself up in the three above, and those are the ones it was tried with. In another app that can start a local MCP server [you set it up yourself](docs/guide/ai-apps.md#set-up-another-app). BrowserAI starts with Windows, and your AI apps may use its tools without asking you: read [what to know first](#before-you-install).

1. **Download [`BrowserAI.exe`](https://github.com/SixFive7/BrowserAI/releases/latest/download/BrowserAI.exe) and run it.** The installer is not signed, so Windows may warn. To go on, choose *More info* and then *Run anyway*.
2. **Wait until BrowserAI's page opens in your browser.** It says in which of your AI apps BrowserAI is set up.
3. **Start a new conversation in your AI app and ask:** *Use BrowserAI to open example.com and tell me what is on it.*

The first time, it downloads its own Chromium, 331 MB. [The install page](docs/guide/install.md) has every step and what comes on your PC.

## What you get

- **Logins that stay.** You sign in yourself, in a window on your screen. The login stays in that piece of work's own folder, so the agent can go on there tomorrow. [Sign in to a site](docs/guide/sign-in.md)
- **Work that another AI can take over.** Each piece of browser work is a *session*: a folder with its logins, open tabs, files and log. Codex can go on where Claude Code stopped. [Sessions](docs/guide/sessions.md)
- **A log of every call, with its reason.** With each step the agent has to say why it takes it. You or the next agent can read that back. [Read a session back](docs/guide/sessions.md#read-back-what-was-done)
- **A phone or a tablet when you ask for one.** Pages get the screen, the touch and the browser name of an iPhone 15, a Pixel 7 or an iPad Mini. [Phones and tablets](docs/guide/phones.md)
- **Out of your way.** The browser stays hidden unless you have to do something in it, gives way to your own programs, and usually closes after ten minutes without use. [How it works](docs/guide/how-it-works.md)
- **One installer for all three AI apps, and nothing beside it.** It needs no Node, no .NET, no Chrome and no administrator rights, and it updates itself when nothing uses it. [Updates](docs/guide/updates.md)

Three things you can ask for:

> Open our test site as an iPhone 15 and show me the checkout page.

> Open a window on my supplier's site so I can sign in. Then download the invoices of November.

> Another chat worked in `C:\Work\webshop\sessions\checkout-rounding`. Read back what it did and go on.

## Before you install

- **It runs in the background** from the moment you sign in to Windows, and it starts again by itself after an update, unless you disabled or deleted its task in the Task Scheduler.
- **Your AI apps may use BrowserAI's tools without asking you first.** One switch on BrowserAI's page takes this approval back from Claude Code and Codex. DeepSeek Harness never asks before any tool.
- **One tool runs code that the agent writes, and it is off until you switch it on.** That code can do on your PC what any program of yours can. [The switch](docs/guide/ai-apps.md#change-it-on-browserais-page) is on BrowserAI's page and counts for all your apps at once.
- **The agent can do what you can do** on a site where you signed in for it. What it reads there goes to your AI app, and from there usually to the company whose model it uses.
- **A web page in its Chromium can read and replace what is on your clipboard**, without a question.
- **A session folder holds the logins made in it.** Any program that runs under your Windows account can read them. Have the agent delete the session when the work is done.
- **Deleting a session deletes its whole folder.** Give each session a new one.
- **The installer is not signed.** Smart App Control, or the rules of the organisation that manages your PC, can block it without offering *Run anyway*.
- **The browser is Chrome for Testing and not the Google Chrome you know.** Copy-protected video, such as Netflix, does not play in it, and a site that insists on Google Chrome may refuse it. Some sites also stop automated browsers with a puzzle or a refusal.
- **64-bit Windows 11 only**, on an Intel or AMD processor. It was not tried on Windows 10 or on Arm.

[Privacy and safety](docs/guide/privacy.md) says what is read, kept and sent. [Remove it](docs/guide/remove.md) says how to take it off your PC.

## How it works

```mermaid
flowchart TB
    app["<b>Your AI app</b><br>Claude Code, Codex,<br>DeepSeek Harness"]
    bai["<b>BrowserAI</b><br>in the background"]
    br["<b>Browser</b><br>Chromium or Firefox,<br>driven by Playwright"]
    folder[("<b>Session folder</b><br>logins, tabs,<br>files, log")]
    app -->|asks| bai
    bai -->|passes the call on| br
    bai -->|writes down the call<br>and its reason| folder
    br -->|keeps its logins<br>and tabs| folder
```

AI apps reach other programs through a standard called MCP, and BrowserAI is an MCP server: a program that offers tools to an AI app. It offers 73. Of those, 63 are the tools of Playwright, Microsoft's program for driving browsers, under their own names. The other ten are BrowserAI's own, for sessions. [How it works](docs/guide/how-it-works.md) goes one step deeper.

## Documentation

| Use it | Look it up |
|---|---|
| [Install](docs/guide/install.md) | [The ten tools of BrowserAI](docs/reference/session-tools.md) |
| [Your first session](docs/guide/first-session.md) | [The browser tools](docs/reference/browser-tools.md) |
| [Sign in to a site](docs/guide/sign-in.md) | [Every setting](docs/reference/settings.md) |
| [If something goes wrong](docs/guide/troubleshooting.md) | [Limits and times](docs/reference/limits.md) |

**[All pages](docs/README.md)** are listed on the documentation's home. An AI agent finds its instructions on [one page of its own](docs/reference/for-agents.md), and the whole index in [`llms.txt`](llms.txt).

## Status

BrowserAI is released, and the newest version is [the one GitHub marks Latest](https://github.com/SixFive7/BrowserAI/releases/latest). [The changelog](CHANGELOG.md) says what each version brought. No version is released while a test of its suite fails.

Something does not work, or you miss something? [Tell it on GitHub](https://github.com/SixFive7/BrowserAI/issues). A security hole you report [in private](SECURITY.md).

Do you want to build BrowserAI or change it? Begin at [`internals/README.md`](internals/README.md). [How to send a change in](CONTRIBUTING.md) is on a page of its own.

## License

You may use, change and pass on BrowserAI for every purpose but one: offering it to others in a commercial product or service that competes with it. Five years after a release, that release also comes under the MIT License. [`LICENSE`](LICENSE) holds the terms, a variant of the Functional Source License, and they go before this summary. The programs BrowserAI brings along keep [licences of their own](THIRD-PARTY-NOTICES.txt).

Copyright 2026 Jori Huisman. Playwright is a trademark of Microsoft Corporation, and Chrome and Chromium are trademarks of Google LLC. BrowserAI is not connected with either company.
