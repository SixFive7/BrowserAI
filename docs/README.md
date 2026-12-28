<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / Documentation

# BrowserAI's documentation

These pages explain how to use BrowserAI and list what it can do. Each page stands on its own.

BrowserAI is a program for Windows 11 that gives an AI agent a real web browser. [The front page](../README.md) says what it does for you and how to install it in three steps.

**Are you an AI agent that has the BrowserAI tools?** [One page](reference/for-agents.md) has all you need.

## Use it

| Page | What it answers |
|---|---|
| [Install](guide/install.md) | What do I need, what happens, and what comes on my PC? |
| [Your first session](guide/first-session.md) | What do I ask, and what will I see? |
| [Sign in to a site](guide/sign-in.md) | How do I let the agent work where I have to log in? |
| [Sessions](guide/sessions.md) | Where is the work kept, and how does another agent go on with it? |
| [How it works](guide/how-it-works.md) | What runs on my PC, and what does BrowserAI add to Playwright? |
| [Phones and tablets](guide/phones.md) | How do I see my site as an iPhone does? |
| [Calls that take long](guide/slow-calls.md) | What does `still_running` mean? |
| [Your AI apps](guide/ai-apps.md) | How is it set up in Claude Code, Codex and DeepSeek Harness, and in another app? |
| [BrowserAI's page](guide/page.md) | What do I see there, and what can I do? |
| [Updates](guide/updates.md) | When does it update, and what do I notice? |
| [Privacy and safety](guide/privacy.md) | What is read, kept and sent, and what is not protected? |
| [If something goes wrong](guide/troubleshooting.md) | What do I do about it? |
| [Remove it](guide/remove.md) | How do I take it off my PC, and what stays? |

## Look it up

| Page | What it lists |
|---|---|
| [For an AI agent](reference/for-agents.md) | All an agent needs to work with BrowserAI, on one page |
| [The ten tools of BrowserAI](reference/session-tools.md) | Making, resuming, closing, reading back and destroying sessions |
| [The browser tools](reference/browser-tools.md) | The 63 tools of Playwright, and the nine that are left out |
| [Tools that a web page offers](reference/page-tools.md) | WebMCP: how to find them, call them and distrust them |
| [Every setting](reference/settings.md) | Of a session, of BrowserAI's page, of the program |
| [Phones and tablets by name](reference/devices.md) | The 107 names that `device` takes, and the 100 on their side |
| [Files and folders](reference/files.md) | Everything on your disk, and what you can delete |
| [Limits](reference/limits.md) | What it cannot do or refuses, and every time after which it stops waiting |

## Words used here

| Word | Meaning |
|---|---|
| **AI app** | The program you talk to: Claude Code, Codex or DeepSeek Harness |
| **Agent** | The AI in that app, at work for you |
| **Conversation** | One chat with it |
| **MCP** | The standard by which AI apps use other programs. BrowserAI is an *MCP server*, a program that offers tools |
| **Tool** | One thing an agent can ask BrowserAI to do, such as `browser_click` |
| **Session** | One piece of browser work, kept in a folder: logins, tabs, files and a log |
| **Profile** | The part of that folder that belongs to the browser: logins, cookies, open tabs |
| **The background** | The one BrowserAI that runs from your sign-in on and holds the sessions |
| **Playwright** | Microsoft's program for driving browsers, which BrowserAI brings along |

An AI that wants the index in one small file finds it in [`llms.txt`](../llms.txt).
