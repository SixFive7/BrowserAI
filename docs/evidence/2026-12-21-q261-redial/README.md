<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-21 -- Q261 on a re-dialled connection at Claude Code 2.1.353

**What this is.** The wire records of seven runs of the real Claude Code arm,
`ClientReconnectTests.ARealClaudeCodeMeetsTheRefusalOnceAndItsRetryGoesThrough`, three of
them through a held copy of it, taken on 2026-12-21 between 07:55Z and 09:27Z. Each is
what `shim.js` of [the Q261 rig](../../probes/2026-09-24-q261/README.md) saw pass between
Claude Code and the published BrowserAI, one line per frame: the time, the pid of the shim
that carried it, which tells the first connection from the re-dialled one, the direction,
and of the frame its `id`, its `method`, the tool a `tools/call` named and the version an
`initialize` answer gave. Nothing else of a frame is recorded, so these files carry the
order and the timing of the frames and none of their content.

The client was Claude Code 2.1.353 through `claude -p`, with its built-in tools switched
off by `--tools ""`, against the rig's local model stub, `apistub.js`, so no model was
called. Its binary was last written on 2026-12-18, the same size as the client's own
2.1.353 copy, and not changed during the runs; `claude --version`, run with
`CLAUDE_CONFIG_DIR` and `CODEX_HOME` in scratch, answered 2.1.353, and the held runs' debug
logs carry `cc_version=2.1.353.08f`. Tool search was off in the held runs: their debug logs
carry *Tool search disabled: ToolSearchTool is not available*, and every request body the
stub captured hands the model all 72 BrowserAI tools with their full definitions and no
ToolSearch tool. The other four runs passed the same arguments, and what their model was
handed was not kept. The server was the published slice of
this repository, 2.0.1-alpha.0.130 for the first three runs and 2.0.1-alpha.0.135 for the
other four, as each record's `initialize` answer says; no file under `src/` differs
between the two, and `CHANGELOG.md`, which is compiled in, does. Each run started a
background of its own over a scratch data root, one run at a time, on Windows 11 Pro
10.0.26300.

## Cited by

| Record | What it takes from here |
|---|---|
| [kb: protocol](../../../kb/mcp/protocol.md#what-q261s-refusal-does-at-the-other-end----measured-2026-09-24) | The addition of 2026-12-21 at Claude Code 2.1.353 to its section on the list-changed notification on a re-dialled connection, and the notes of that day under that section's heading, under the re-launch section's heading and under the narrowing of the notification; and that day's three additions on tool search, under the re-launch section, the section on a failed first `tools/list` and the Q261 section this row links |
| [kb: re-verification](../../../kb/re-verification.md) | Rows 25, 149, 153 and 173, and in rows 153 and 173 the additions on tool search |
| [`HAZARDS.md`](../../../HAZARDS.md#hazard-index) | The two additions to the row on the frozen tool list, which Q261 closed, the second on tool search |
| [`DECISIONS.md`](../../../DECISIONS.md#the-update-lane-the-sessions-that-hold-it-and-the-second-client) | The addition to the row on a re-connected session told its tool list is stale |
| [`RELEASING.md`](../../../RELEASING.md#4-the-four-snapshots-and-the-verdict-file-adjudicated) | The addition to the rule on a renamed or removed tool name |
| [The Q261 rig](../../probes/2026-09-24-q261/README.md) | Why its scripts were not run, and how the runs were |
| `StaleToolListTests` | The addition to its remark on the condition Q261 exists for |

## The runs

In every record the first connection lists before it calls, and the re-dialled one sends
`server/discover`, `initialize`, `notifications/initialized` and `tools/call`, with no
`tools/list` before that call. BrowserAI refuses the call and sends
`notifications/tools/list_changed` with the refusal, and the retry after it is answered.

| Record | First frame | Server | Shape | On the re-dialled connection |
|---|---|---|---|---|
| `suite-cc-84c4944449b.wire.jsonl` | 07:55:22Z | 2.0.1-alpha.0.130 | the arm, not held | the notification 1 ms after the call and `tools/list` 1 ms after it, one list in all; the retry 111 ms after the refusal's answer |
| `suite-cc-3c0c8cfba5e.wire.jsonl` | 08:01:19Z | 2.0.1-alpha.0.130 | the arm, not held | 0 ms and 2 ms, one list; the retry after 33 ms |
| `suite-cc-5924615d464.wire.jsonl` | 08:01:30Z | 2.0.1-alpha.0.130 | the arm, not held | 1 ms and 1 ms, one list; the retry after 42 ms |
| `suite-ccq-aa7a99844f.wire.jsonl` | 08:52:38Z | 2.0.1-alpha.0.135 | held | 0 ms and 1 ms, and a second list 1001 ms after `notifications/initialized`; the retry after 5260 ms |
| `suite-ccq-8db3869b03.wire.jsonl` | 09:06:15Z | 2.0.1-alpha.0.135 | held | 1 ms and 1 ms, a second list after 1001 ms; the retry after 5247 ms |
| `suite-ccq-a9f70d7e5d.wire.jsonl` | 09:07:11Z | 2.0.1-alpha.0.135 | held | 1 ms and 1 ms, a second list after 1002 ms; the retry after 5246 ms |
| `suite-cc-5451e5f5bdc.wire.jsonl` | 09:26:43Z | 2.0.1-alpha.0.135 | the arm after its change | 1 ms and 1 ms, one list; the retry after 75 ms |

- **The arm, not held**, is the arm as it stood that morning, holding the number of
  `tools/list` requests on the re-dialled connection to 0. Each of the three went red on
  that number. A fourth such run, at 08:17Z, is not here: its records were removed before
  they were copied.
- **Held** is a copy of the arm made for the measurement and never committed: the same
  harness with the rig's hold, `STUB_WAITFILE` with `STUB_WAITBEFORE=3` and a go file
  written 5.1 s after the stub received the request of the turn that emits the retry, and
  `--debug-file` passed, as `cc-q261.sh` passes it. It fails on purpose, with the frames in
  its message. A fourth held run, at 09:06Z, is not here, for the same reason as above.
- **The arm after its change** holds that no `tools/list` comes before the re-dialled
  connection's first `tools/call` and allows any number after it, and it passed. It is not
  among the six runs the kb counts.

**What these records do not carry** is everything the kb read out of the other files of
the runs, which are listed below and are not here: the debug lines
`Received tools/list_changed notification, refreshing tools`,
`Synthesized tools refetch (no notification received)` and `Connection established`, the
client's version and what the model was handed, all read in the three held runs, and the
relay's line saying it answered the first call without the background, read in the
server's stderr logs.

## What was left out

- **Every other file of these runs that was copied out of the suite's scratch folder** is
  in [`left-out.sha256`](left-out.sha256) with its SHA-256 and byte count: the held runs'
  debug logs, 73,583 to 74,772 bytes, and the request bodies the stub captured, 982,033
  bytes a run, each the client's whole prompt; the server's stderr log and the stub's events
  log of each run, and the shim's launches log of four; one registration file; and the
  `died-once` and go markers. The debug logs, the request bodies, the logs and the
  registration file carry this machine's paths, and the debug logs its name.
- **The rest of each run's scratch was not copied**, the client's configuration folder and
  output among it: the next test host's sweep of the suite's scratch folder removed it.
  So `left-out.sha256` lists only what was copied.
- [`originals.sha256`](originals.sha256) gives each record's SHA-256 and byte count as
  taken. Each copy here is the same bytes, LF as the shim wrote them.

**Re-establish it** the way [the kb entry](../../../kb/mcp/protocol.md#what-q261s-refusal-does-at-the-other-end----measured-2026-09-24)
says, with `CLAUDE_CONFIG_DIR` and `CODEX_HOME` in scratch. Never against the real client
configuration or the default data root.

## An eighth run, with the client's built-in tools on

*Added 2026-12-21*, to settle what turned tool search off in the runs above. The directory
`toolsearch/` holds one more run of the same harness, at 10:26:27Z, through a copy of the
arm made for it and never committed: the arm's environment and arguments, the stub's
`ANTHROPIC_BASE_URL` of `http://127.0.0.1:<port>` among them, without `--tools ""` and with
`--debug-file`, one scripted call, and a shim that never ends the server, so there is one
connection and no re-dial. The client was 2.1.353 again, `cc_version=2.1.353.08f` in its
debug log, and the server the published slice at 2.0.1-alpha.0.142.

- [`suite-cts-12505a83f0.wire.jsonl`](toolsearch/suite-cts-12505a83f0.wire.jsonl) is its
  wire record, as taken: `server/discover`, `initialize`, `notifications/initialized`,
  `tools/list` 2 ms after it, and the scripted `tools/call` of `browserai_list` 135 ms
  after the list's answer, answered 3 ms later.
- [`debug-lines.txt`](toolsearch/debug-lines.txt) is every line on tool search in the four
  debug logs these runs kept, the three held runs' and this one's. All four carry
  `[ToolSearch:optimistic] mode=tst, ENABLE_TOOL_SEARCH=undefined, result=true`, so the
  stub's base URL did not turn tool search off at 2.1.353. The held runs then log
  *Tool search disabled: ToolSearchTool is not available (may have been disallowed via
  disallowedTools)* and `Dynamic tool loading: 0/0 deferred tools included`, which is
  `--tools ""` at work; this run logs `Dynamic tool loading: 0/84 deferred tools included`,
  twice.
- [`tools-offered.txt`](toolsearch/tools-offered.txt) is what every captured request of
  those four runs offered the model, read out of the request bodies by a script. Each
  request of the held runs offers 73 tools with a definition, BrowserAI's 72 and a
  `DeferredToolPlaceholder`. Both requests of this run offer 14, `ToolSearch` among them
  and none of BrowserAI's, and name BrowserAI's 72 in a message with the role system, by
  name alone.
- [`deferred-tools.txt`](toolsearch/deferred-tools.txt) is that paragraph of the message,
  as sent: twelve of the client's own tools and BrowserAI's 72, *available via
  ToolSearch*, with *calling them directly will fail with InputValidationError*. The
  stub's script called `browserai_list` with no search before it, and the call went out,
  was answered, and its result reached the model in the second request, not marked as an
  error.
- **Left out**, with their digests in [`left-out.sha256`](left-out.sha256) under
  `suite-cts-12505a83f0/`: the run's debug log, 54,709 bytes; its two request bodies,
  271,438 bytes in all; the stub's events log and its standard output and error; the
  shim's launches log; the server's stderr log; and the registration file. All of them
  but the stub's two outputs carry this machine's paths, and the debug log its name.
  [`originals.sha256`](originals.sha256) gives the wire record's SHA-256 and byte count as
  taken.

**One run, not repeated.** Not run: a session against Anthropic's own host, a model that
searches before it calls, the terminal UI, the VS Code extension's stream-json transport, a
re-dialled connection with tool search on, and `ENABLE_TOOL_SEARCH` set either way.
**Re-establish it** by running the arm's harness without `--tools ""` and with
`--debug-file`, then reading the debug log's `ToolSearch` lines and the tools the stub's
first captured request offers.
