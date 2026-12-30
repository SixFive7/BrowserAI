<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# Sessions

This page explains the one idea BrowserAI is built on: a session, which is a folder that holds everything about one piece of browser work.

## What is in one

An agent makes a session for a piece of work and names a folder for it, such as `C:\Work\webshop\sessions\checkout-rounding`. That folder **is** the session. It holds:

- the browser's profile: logins, cookies, open tabs, site data;
- the files the agent made or downloaded: screenshots, PDFs, videos, downloads;
- a line that says what the session is for;
- a log of every call, each with the reason the agent gave.

There is no number to remember and no date on which it ends. Whoever knows the folder can go on with the session: the same agent tomorrow, or another one in another app.

```mermaid
stateDiagram-v2
    direction LR
    [*] --> Open: browserai_init
    Open --> Closed: its idle time is over,<br>or browserai_close
    Closed --> Open: browserai_resume
    Open --> [*]: browserai_destroy
    Closed --> [*]: browserai_destroy
    note right of Closed
        The folder stays, with its
        logins, tabs, files and log
    end note
```

## Let another agent take it over

Give the next agent the folder and ask it to read back first:

> Another chat worked in `C:\Work\webshop\sessions\checkout-rounding`. Read back what it did with BrowserAI and go on.

One conversation uses a session at a time. While another one is using it, the next is told so, and which app has it. As soon as that conversation ends, the next call takes the session over.

All chats of DeepSeek Harness share one connection, and BrowserAI cannot tell them apart. Two of them can use the same session at once, and ending one does not free it. Give each chat there a session of its own.

The page **Conversations and browsers** shows which conversation has which session. One marked *Kept, no conversation* belongs to a conversation that ended, and waits for the next.

## Read back what was done

Ask the agent to *catch up on the session*. It then reads two things together:

- **The log**: every call to the session in order, whether it worked, and the reason the agent wrote down for it. A call that BrowserAI refused is in it too, when it named an open session.
- **The folder as it is now**: how old and how big it is, what kinds of files are there, and which of them can hold a login or a password.

The log keeps the name of the tool and the reason. Of a call that worked it does not keep what was typed, which button was clicked or which address was opened, unless the agent wrote that in its reason. Of a call that failed it also keeps the error, which can say such things.

Reading back leaves a line of its own in the log: who looked, when, why, and who had the session open at that moment.

## Find a session again

Ask for a list: *List the BrowserAI sessions under `C:\Work`.* The answer gives each session's folder, browser, purpose, size, when it was made and last used, and whether it is in use. BrowserAI's **Storage** page lists every session folder it knows, with its size. A folder you moved or copied yourself is known again once an agent has opened it there.

## Close it, delete it

**A session's browser closes by itself** when nobody uses it: after 10 minutes when it is hidden and 60 when it has a window, or after the time the agent set. Closing keeps the session. When it opens again, its tabs come back with their history. A page that was the answer to a form you sent does not come back as it was.

**BrowserAI never deletes a session.** Not after a time and not at a size. The agent that made it destroys it when the work is done, and you can ask for that: *Destroy the session.* That deletes the folder with everything in it, so have the files you want to keep moved out first.

You can also delete the folder yourself in Explorer, once its browser is closed and the conversation that used it has ended. Until then BrowserAI holds the folder, and Windows does not let it go. All chats of DeepSeek Harness share one connection, so close that app first. Look also whether another session lies inside the folder: Explorer deletes that one too, and does not warn you.

**Give a session a new or an empty folder.** A folder that already holds files becomes part of the session, and is deleted with it. An agent that names such a folder is stopped once and told how many files are there.

**Keep sessions side by side, not one inside another.** An agent that makes one inside another session's folder is stopped once and told where the other lies. BrowserAI does not destroy a session in which others lie until those are gone or moved out. Explorer does.

## Move it, but do not copy it

You can move a session's folder once its browser is closed and the conversation that used it has ended. Until then BrowserAI holds the folder, and Windows does not move it. In DeepSeek Harness, close the app first. Then tell the agent the new place: it resumes the session there, and BrowserAI corrects its record.

A copy holds the same logins a second time, in a folder nobody keeps an eye on. BrowserAI has no copy tool for that reason. When an agent opens a copy, the answer says that it is one.

**Be careful with a session folder that you got from somebody else.** Its browser can have an add-on or a proxy that reads what you type, and its log can hold text that is written to mislead an agent. The first time an agent opens such a folder, BrowserAI stops it once and says so, unless the folder names itself as its own place. Let it go on only when you trust whoever made it.

## What a session cannot be

- **A folder on a network drive, or in BrowserAI's own program folder.** [Limits](../reference/limits.md#folders-it-refuses) says which folders are refused.
- **Two browsers.** A session is made with Chromium or with Firefox and keeps that one. Everything else, such as the window, the size and the language, can change each time it is opened.
- **Your own Chrome profile.** BrowserAI does not use the logins in it. An agent that names the folder of a real browser is stopped once, as with every folder that holds files, and not a second time. BrowserAI then makes a profile of its own inside, and destroying the session deletes the whole folder, with your own browser's data. Do not ask for it.

---

Previous: [Sign in to a site](sign-in.md) | Next: [How it works](how-it-works.md) | [All pages](../README.md)
