<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 -- What Claude Code and Codex open with, and what each does at MCP `2026-07-28`

**What this is.** Forty-one runs of a real client against a stand-in server, twenty-nine on
2026-12-25 from 20:52Z to 21:13Z and twelve on 2026-12-26 between 01:51Z and 03:19Z, and seven runs of the same clients against BrowserAI built with both
revisions, on 2026-12-26 from 04:59Z to 05:01Z. Claude Code 2.1.358, as `claude -p` and as the binary the VS Code extension of that
version carries, driven over its stream-json transport; codex-cli 0.180.0-alpha.5.1, as
`codex app-server` and `codex exec`; Windows 11 Pro 10.0.26300. Every client ran under scratch
configuration folders against a local model stub, so no login was read and no inference took place.
[The rig](../../probes/2026-12-25-two-revisions/README.md).

## Cited by

| Record | What it takes from here |
|---|---|
| [kb: protocol](../../../kb/mcp/protocol.md#both-revisions-served----measured-2026-12-25) | Every measurement of the entry |
| [kb: re-verification](../../../kb/re-verification.md) | The row added 2026-12-25, *What Claude Code and Codex open a stdio server with, and do at MCP `2026-07-28`* |
| [`DECISIONS.md`](../../../DECISIONS.md#the-mcp-revision-2026-07-28-served-2026-12-25) | What was offered and what was not |

## The runs against the stand-in

`cc-` is `claude -p`, `st-` the stream-json transport, `cx-` `codex app-server` and `cx-exec`
`codex exec`; the two `idle-st-` runs and `idle-cx-both` are twelve minutes with nothing to do.

| Folder | What the stand-in did |
|---|---|
| `cc-both`, `cx-both`, `cx-both-modern`, `cx-exec`, `cx-exec2`, `idle-st-both`, `idle-cx-both` | Answered at both revisions; `cx-both-modern` with `CODEX_MCP_PROTOCOL_VERSION` naming `2026-07-28`. In `cx-exec` Codex's own approval policy refused both calls, so none reached the stand-in; `cx-exec2` is the same run with the calls approved |
| `cc-pinned`, `cx-pinned`, `cx-exec2-pinned`, `idle-st-pinned`, `st-idle-legacy` | Refused `2026-07-28` with `-32022`, as BrowserAI did from 2026-10-08 |
| `cc-legacy` | Knew no `server/discover`, `-32601` |
| `cc-die-refuse-ch0`, `cc-die-refuse-ch1`, `st-both` | Ended after the first call and refused the first call of the next start before a list, without `tools.listChanged` offered in `-ch0` and with it in the other two |
| `cx-die`, `cx-die2`, `cx-die2-pinned` | The same, for Codex |
| `cc-close`, `st-idle-close`, `st-idle-noclose` | Ended the subscription with a result after its first call, for a client at work and for an idle one, and the idle one without that end |
| `cc-close-result`, `cc-close-cancelled`, `cc-close-both`, `cc-close-both-reversed` | Ended it after the first call with the answer to its request, with `notifications/cancelled` naming it, with both in that order and with both in the other |
| `st-idle-close-cancelled`, `st-idle-close-both`, `st-idle-close-both-reversed` | The same, for a client with nothing to do in the 90 s after it |
| `cc-ttl` | Said a tool list may be kept for an hour, and ended after the first call |
| `cc-bare` | Left `resultType` out of the answer to a call |
| `cc-forced-auto`, `cc-forced-legacy` | Answered at both, with `MCP_PROTOCOL_NEGOTIATION` set |
| `cx-forced-2025-06-18`, `cx-forced-2025-11-25`, `cx-forced-legacy` | Answered at both, with `CODEX_MCP_PROTOCOL_VERSION` set in the server's `env` |
| `cc-slow-2`, `cc-slow-5`, `cc-slow-40`, `cx-slow-5`, `cx-slow-20` | Answered nothing until 2, 5, 20 or 40 s after its start |

Each holds `run.json`, the run as it was asked for with every switch; `run.log`, its steps with their UTC times;
`wire.jsonl`, every frame the stand-in read and sent, whole, with the time, the direction and the
process that saw it; and for Claude Code `client.debug.trimmed.log`, the lines of the client's
debug log that name the server.

## The runs against BrowserAI

One background and its relays, the published binary, each relay started
through [`shim.js`](../../probes/2026-09-24-q261/shim.js), which passes every byte on and ends its
relay after the first call where a run asks for that. Under `browserai/`:

| Folder | Client | Opened at | Its server after the first call |
|---|---|---|---|
| `claude-default-redial` | `claude -p`, left to itself | `2026-07-28` | Ended |
| `claude-legacy-redial` | `claude -p` with `MCP_PROTOCOL_NEGOTIATION=legacy` | `2025-11-25` | Ended |
| `vscode-default-redial` | The VS Code extension's binary, left to itself | `2026-07-28` | Ended |
| `codex-default` | `codex app-server`, left to itself | `2026-07-28` | Kept |
| `codex-default-redial` | The same, with `config/mcpServer/reload` after the call that failed | `2026-07-28` | Ended |
| `codex-legacy` | `codex app-server` with `CODEX_MCP_PROTOCOL_VERSION` at `2025-06-18` | `initialize` at `2025-06-18` | Kept |
| `codex-exec-default` | `codex exec`, left to itself | `2026-07-28` | Kept |

`shim.wire.jsonl` holds what passed, with a tool list written as its names and `shim.launches.log`
the shim's own starts and ends. In `codex-default` and `codex-legacy` the first start is a request
of the rig's own, `mcpServerStatus/list`, which Codex serves from a server it starts and ends for it.

## What was cut, and what was left out

The repository's path is `<repository>`, the folder of the runs `<runs>`, the checkout the runs
were started from `<main checkout>`, its remote `<origin>` and the rest of the user profile's path
`~`, in each spelling of a backslash the files carry. `codex exec` names the checkout and its commit
in the metadata of every call. [`originals.sha256`](originals.sha256) holds the SHA-256, the byte
count and the name here of every file as it was read before that.

Left out: the model stub's requests, 350 to 440 KB a run and the client's own prompt for the most
part, from which the kb entry takes that the model is handed the same at both revisions; the
clients' standard output; and their scratch folders.
