<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# BrowserAI's page

This page describes the page that BrowserAI shows in your own browser: what each part tells you, and what you can do there.

Open it with **BrowserAI** in the Start Menu. It also opens by itself when an install is done. It changes nothing unless you click something, and it deletes nothing. The pictures here show invented names.

## Home

<p align="center"><picture>
<source media="(prefers-color-scheme: dark)" srcset="../../assets/page/home-dark.png">
<img src="../../assets/page/home-light.png" width="720" alt="The home of BrowserAI's page. It says that three conversations are using BrowserAI and that a browser window is open on the screen. Below that are cards: Right now with five counts, CPU and memory with a chart, Update, Your AI apps, Storage, and This install.">
</picture></p>

The home says what needs you and what runs now. Each card leads to a page of its own:

| Card | What it says |
|---|---|
| *Right now* | How many conversations use BrowserAI, and how many browsers are open, hidden or on your screen. Leads to [Conversations and browsers](#conversations-and-browsers) |
| *CPU and memory* | What BrowserAI uses on your PC, live. Leads to the same for each session |
| *Update* | Whether an update waits, when it installs, and when BrowserAI last looked for one. [Updates](updates.md) explains it |
| *Your AI apps* | In which apps [BrowserAI is set up](ai-apps.md#change-it-on-browserais-page) |
| *Storage* | How much the [session folders](#storage) take |
| *This install* | The version, since when it runs, and buttons that open its folders. Leads to the paths, and to details for troubleshooting |

## Conversations and browsers

This page shows which conversation has which browser: as a map, or as a list in a window narrower than 1,200 pixels.

<p align="center"><picture>
<source media="(prefers-color-scheme: dark)" srcset="../../assets/page/conversations-dark.png">
<img src="../../assets/page/conversations-light.png" width="720" alt="The page Conversations and browsers. A map draws lines from three conversations through BrowserAI to five browser sessions. The session supplier-invoices is chosen, and a panel beside the map gives its browser, memory, purpose, conversation, folder and size, and a button that opens the folder.">
</picture></p>

The map has your AI apps' conversations on the left and their browser sessions on the right. The line between them says how the browser is there:

| Line | Meaning |
|---|---|
| *On screen* | The browser has a window on your screen |
| *Hidden* | It runs without a window |
| *No browser* | The session is open and its browser is not |
| *Kept* | Its conversation has ended, and the session waits for the next one |

Choose a card to read more: what the session is for, the CPU and memory it uses now, when it was last used, when its browser closes, its folder and its size. In the list, open the line that begins with *CPU, memory* under a session. A trace that an agent recorded is a link there. It opens in Playwright's trace viewer and shows each action with the page as it was.

A Codex conversation has its title here only when Codex keeps its files in the folder `.codex` of your user folder, as it does by itself. With another `CODEX_HOME` the page shows the conversation's folder in place of the title: Codex does not tell BrowserAI where its files are.

Nothing can be closed from this page. An agent closes its own browser, a window closes when you close it, and a hidden browser closes when nobody uses it.

## Storage

<p align="center"><picture>
<source media="(prefers-color-scheme: dark)" srcset="../../assets/page/storage-dark.png">
<img src="../../assets/page/storage-light.png" width="720" alt="The page Storage. It gives the size of all session folders together, of those open now and of those not open, and then lists every folder with its size, the largest first, each with a button that opens it.">
</picture></p>

Every session folder that BrowserAI knows, the largest first, with a button that opens it in Explorer. A copy you made yourself is not among them until an agent has opened it. BrowserAI never deletes one by itself. When nobody needs a session, ask an agent to destroy it. You can also delete its folder in Explorer, once the page no longer says *Open now* beside it: BrowserAI has the folder open until its conversation has ended and its browser is closed. Look first whether another session lies inside it, because that one goes too.

## Your AI apps

A card for each app, with a switch that keeps BrowserAI set up there, one switch for the approval of its tools, and one that lets agents run their own code on this PC. [Your AI apps](ai-apps.md) explains them.

## Update, and What is new

**Update** counts down to the install and lists what holds it back. Its button installs the update without waiting for your agents. [Updates](updates.md) says what that ends. **What is new** has the changelog of the version you run and of every version since 2.0.0, and a link to the older ones.

## Notifications

BrowserAI shows a Windows notification when an update is ready, while it installs, when it is done, and when it failed. The first one has the buttons *Install now*, which opens the update page, and *Wait for inactivity*.

## Who can open the page

The page is on your own PC and not on the internet. The Start Menu opens it with a key that is new each time BrowserAI starts, and without that key it shows nothing. A bookmark therefore stops working after a while: open the page from the Start Menu. That replaces the tabs in which it is open: each closes, or says that you can close it. A copy that you make of a tab stays, and you can make as many as you like; every one stays up to date.

---

Previous: [Your AI apps](ai-apps.md) | Next: [Updates](updates.md) | [All pages](../README.md)
