<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../../README.md) / [Documentation](../README.md) / Guide

# Calls that take long

This page explains the answer `still_running`, which an AI agent gets when a browser call takes more than 45 seconds.

## Why there is such an answer

An AI app does not wait for a tool for ever. When its time is up it drops the call, and the agent never hears how it ended. With the settings each app has by itself:

| App | Gives a call up after |
|---|---|
| DeepSeek Harness | 60 seconds |
| Codex | 300 seconds |
| Claude Code | 30 minutes |

So BrowserAI answers before the shortest of these. You do not have to set a time limit in any app.

## What happens

1. The agent makes a call that needs long. In practice that is a long script in the page, the first use of a browser that is still being downloaded, or a browser that is being installed again.
2. After 45 seconds BrowserAI answers `still_running`, with a value that stands for this call. The work goes on. When it waits for a download, the answer says how far that is.
3. The agent calls `browserai_wait_for_result` with that value. It gets the result as soon as it is ready, or `still_running` again after another 45 seconds.

**The same call sent again after `still_running` joins the first one.** Nothing runs twice then: the agent gets the first one's result, with a sentence that says so. It has to be the same tool with the same arguments, though the reason may differ, and it has to come from the same conversation over the same connection. That holds while the first still runs, and after it has ended as long as nobody fetched its result and the agent made no other call after the first one, not even in the same turn. A `browserai_wait_for_result` is no other call here, and neither is a repeat that joined a call. In every other case the call runs a second time, also in the same conversation when the app has connected to BrowserAI again in between. The value does not depend on the conversation or the connection, so an agent does best to use that and not to send the call again.

```mermaid
sequenceDiagram
    participant Agent
    participant BrowserAI
    Agent->>BrowserAI: browser_evaluate, a long script
    BrowserAI-->>Agent: still_running, call: "..."
    Agent->>BrowserAI: browserai_wait_for_result, that call
    BrowserAI-->>Agent: the script's own answer
```

You do not have to do anything. If an agent stops at `still_running`, tell it to call `browserai_wait_for_result`.

## How long a result is kept

A result can be fetched once, and for an hour after it is ready. It stays until the AI app has it: when an answer to the app came too late, the next request gets the result. Requests that wait for it at the same moment all get it, and after that it is gone. Whoever has the value can fetch it, so an agent gives that to nobody else. BrowserAI keeps it in memory and nowhere else, so it is also gone when BrowserAI closes, for example for an update. It goes with its session as well: when the session is destroyed, there is no result any more, also not of a call that was still running then.

## Other waits

- A click, some text, a screenshot or another action on a page is tried for 30 seconds, and a page gets 75 seconds to open. That is long enough for a PC that is very busy. When the time is over, the agent hears what was in the way, for example that something covers the button. When the action may have been done all the same, the answer says so, and the agent has to look at the page before it does it again.
- A tool that [a web page offers itself](../reference/page-tools.md) gets 20 seconds.
- If BrowserAI is not running or does not answer, the agent hears that within 50 seconds. The answer says that the call was not run, or that it may have been. In that second case the agent has to look at the page and in the session's log before it does the same thing again.

---

Previous: [Phones and tablets](phones.md) | Next: [Your AI apps](ai-apps.md) | [All pages](../README.md)
