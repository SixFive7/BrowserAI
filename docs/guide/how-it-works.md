<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# How BrowserAI works

This page shows what runs on your PC, and how a request goes from your AI app to the browser and back.

## How a call reaches the browser

```mermaid
flowchart TB
    subgraph apps ["Your AI apps"]
        a1["Claude Code<br>conversation"]
        a2["Codex<br>conversation"]
    end
    subgraph pc ["BrowserAI"]
        r1["a small connection<br>BrowserAI.exe --mcp"]
        r2["a small connection<br>BrowserAI.exe --mcp"]
        bg["the background<br>one for you, from sign-in to sign-out"]
    end
    subgraph s1 ["Session 1"]
        p1["Playwright's<br>browser server"] --> b1["Chromium"]
    end
    subgraph s2 ["Session 2"]
        p2["Playwright's<br>browser server"] --> b2["Firefox"]
    end
    a1 --> r1 --> bg
    a2 --> r2 --> bg
    bg --> p1
    bg --> p2
```

1. **Your AI app** starts a small BrowserAI process for a conversation and speaks **MCP** with it, the standard by which AI apps use other programs. DeepSeek Harness starts one for all its chats together.
2. That process passes each call to **the background**: one BrowserAI for your Windows user, started when you sign in. It holds the sessions, shows BrowserAI's page and installs updates. A session outlives the conversation that made it because of that.
3. For each open session the background runs **Playwright's own browser server**, `@playwright/mcp`. Playwright is Microsoft's program for driving browsers.
4. That server drives **the browser**, Chromium or Firefox, with the profile in the session's folder.

The answer comes back the same way. Now and then BrowserAI adds a line of its own to it, such as the reminder that a window is still open.

## What BrowserAI adds

Playwright's tools keep their names and do what Playwright makes them do. BrowserAI adds what is around them:

- **A session for every browser call.** Each browser tool asks for `session`, the folder it is about. A call without one is refused and does not reach a browser.
- **A reason for every browser call.** Each asks for `why`. BrowserAI writes it in the session's log before it passes the call on.
- **Ten tools of its own**, for making, resuming, closing, listing, reading back and destroying sessions. [All ten](../reference/session-tools.md).
- **The browsers.** It downloads them, repairs them, and removes old ones.
- **Upkeep**: it closes browsers that nobody uses, keeps the results of [slow calls](slow-calls.md), updates itself, sets itself up in your AI apps, and has a page that shows you all of it.

It leaves out nine of Playwright's tools, for example one that waits until a person draws on the page. [Which and why](../reference/browser-tools.md#tools-that-are-left-out).

## What the browser is told

A session's browser takes three things from your PC each time it starts, so that a site sees what it sees of your own browser: the size of your main screen, the light or dark theme of Windows, and your language and time zone. A main screen that is not larger than the page is [left out](../reference/settings.md#what-is-the-same-in-every-session). It blocks pop-ups that nobody clicked for. The agent can set another language, time zone or [device](phones.md), and a device brings a screen of its own.

If your Windows is dark, screenshots are dark too, on every site that has a dark version. Ask for *a light screenshot* when you want one.

## What it costs your PC

BrowserAI and its browsers run at low priority, so your own programs go first. A browser that is open takes memory as any browser does; BrowserAI's page shows how much, for each session. When nobody uses a browser it closes, and only the background and one small process for each conversation stay.

---

Previous: [Sessions](sessions.md) | Next: [Phones and tablets](phones.md) | [All pages](../README.md)
