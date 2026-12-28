<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 -- What a real client opens with, and what it does at MCP `2026-07-28`

**What it re-establishes.** Which revision Claude Code and Codex open a stdio server
with when nobody tells them, what each asks for after that, what a server that went away
and came back is sent, what a client does with a subscription and its end, with a tool
list that says how long it may be kept and with a result that lacks its `resultType`,
how long it waits for a server that is slow to come up, and which variable makes each
client open the other way. Cited by
[the kb entry](../../kb/mcp/protocol.md#both-revisions-served----measured-2026-12-25).
What the runs of 2026-12-25 and 26 wrote is
[`internals/evidence/2026-12-25-two-revisions`](../../evidence/2026-12-25-two-revisions/README.md).

**What it touches.** Only the folder a run is given. Each run makes `cfg`, `codexhome`
and `proj` in it, points `CLAUDE_CONFIG_DIR` and `CODEX_HOME` at the first two, takes
every variable that says it is started under a client out of the environment, and starts
one client with one server registered. The model is a stub on a free port of `127.0.0.1`,
so no credential is used and no inference happens; `codex` needs no model at all. Every
process is started without a window, and the script ends the ones it started through their
own handles, after `bound` milliseconds if they have not left by then.

## Files

| File | What it does |
|---|---|
| `standin.js` | A stdio MCP server with one tool, `probe`, that answers at either revision or refuses the later one the way BrowserAI did from 2026-10-08, and writes every frame it reads and sends, whole, to a JSON-lines file. Its switches are variables, listed at its head |
| `run.js` | One run of one client: `node run.js <run.json>`. It writes the client's configuration, serves the model stub, and keeps what the client wrote (`client.stdout.log`, `client.debug.log`, `codex.jsonl`), what the model was sent (`model.jsonl`) and the steps (`run.log`) |

## Run it

One JSON file per run, with absolute paths:

```json
{
  "out": "<an empty folder>",
  "client": "claude",
  "exe": "<claude.exe>",
  "server": {
    "command": "<node.exe>",
    "args": ["<this folder>/standin.js"],
    "env": { "STANDIN_LOG": "<out>/wire.jsonl", "STANDIN_MODE": "both", "STANDIN_CHANGED": "1", "STANDIN_DIED": "<out>/died" }
  },
  "steps": ["tool:mcp__probe__probe:{\"word\":\"a\"}", "wait:2500", "tool:mcp__probe__probe:{\"word\":\"b\"}", "text:done"]
}
```

`client` is `claude` for `claude -p`, `stream` for the stream-json transport the VS Code
extension drives, `codex` for `codex app-server` and `exec` for `codex exec`; for `codex`
the steps are `{ "tool": "probe", "args": {} }`, `{ "status": true }`, `{ "reload": true }`
and `{ "sleep": 1500 }`. The first frame in `wire.jsonl` says how the client opened, and
`io.modelcontextprotocol/protocolVersion` in each later one at which revision it went on.

| The question | What to change |
|---|---|
| What a client opens with by itself, and what it asks for | `STANDIN_MODE` `both`, then `pinned` and `legacy` for what it does when `server/discover` is refused |
| A server that went away and came back | `STANDIN_DIE` `1`, `STANDIN_REFUSE` `1` and four steps, with `STANDIN_CHANGED` `1` and without it |
| A subscription the server ends | `STANDIN_CLOSE` with `STANDIN_DIE` `1`, and a `stream` run with `"hold": 90000` for what an idle client does after it: `result` answers the subscription's request, `cancelled` sends `notifications/cancelled` naming it, and `result+cancelled` and `cancelled+result` send both in that order. `1`, in the runs of 2026-12-25, is `result` |
| A list that may be kept for an hour | `STANDIN_TTL` `3600000` with `STANDIN_DIE` `1` |
| A result without its `resultType` | `STANDIN_BARE` `1` |
| How long a client waits for the answer to its opening | `STANDIN_SLOW` `5000`, then `20000`: the time between the two requests `wire.jsonl` holds before its `up` |
| The other opening | `"env": { "MCP_PROTOCOL_NEGOTIATION": "legacy" }` for Claude Code; `CODEX_MCP_PROTOCOL_VERSION` in the server's own `env` for Codex |
| BrowserAI in the stand-in's place | `command` and `args` of the published relay, `--mcp` with a `--data-root` and a `--pipe` of a background started for the run. [`ClientReconnectTests`](../../../tests/BrowserAI.Tests/ClientReconnectTests.cs) does this on every run of the suite |
