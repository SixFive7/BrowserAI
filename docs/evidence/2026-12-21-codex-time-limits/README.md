<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-21 -- Codex's limits on a server's start and on one tool call, measured to the end

**What this is.** Five runs of
[the rig](../../probes/2026-12-21-codex-time-limits/README.md), taken 2026-12-21 between
05:44Z and 05:56Z, against **codex-cli 0.178.0-alpha.5** and, for the second progress
run alone, **0.179.0-alpha.5.1**, each read off the binary's own `--version` at the head
of its `out.txt`; the binary's path and digest were not recorded. Each run started one
`codex app-server` with a scratch `CODEX_HOME`, `CLAUDE_CONFIG_DIR`, `HOME` and
`USERPROFILE`, no window and below-normal priority, opened one thread and called the
`wait` tool of every stand-in server through `mcpServer/tool/call`, all at once, with no
model turn. The stand-ins are the rig's Python scripts, which Codex started with
`python -I` under Python 3.15. The long run overlapped the first progress run, and the
overlap run the second, each with an app-server and a home of its own.

## Cited by

| Record | What it takes from here |
|---|---|
| [kb: protocol](../../../kb/mcp/protocol.md#a-start-made-twice-and-a-call-given-up-at-300-s----measured-2026-12-21) | Every figure of the entry |
| [kb: numbers](../../../kb/numbers.md#the-clients-limits----clientlimits) | The measurements in the rows of `ClientLimits.CodexToolCall` and `ClientLimits.CodexStartup` |
| [kb: re-verification](../../../kb/re-verification.md) | Rows 148 and 200 |

## The runs

| Folder | Script and third argument | codex-cli | Stand-ins |
|---|---|---|---|
| `short` | `probe.py`, 15 | 0.178.0-alpha.5 | `quick`, `tool5`, `tool_default`, `tool700`, `start_default`, `start60` |
| `long` | `probe.py`, 330 | 0.178.0-alpha.5 | the same |
| `progress` | `probe_progress.py`, not recorded | 0.178.0-alpha.5 | `progress5`, `silent5`, `progress20` |
| `progress-179` | `probe_progress.py`, not recorded | 0.179.0-alpha.5.1 | the same |
| `overlap` | `probe_overlap.py`, not recorded | 0.178.0-alpha.5 | `slow`, `slow4` |

Each folder holds `out.txt`, the probe's report, with the seconds since the probe
started, a line per startup status Codex reported and a `RESULT` line per call with the
seconds from the probe's request to the answer; a log per stand-in, `<name>.log`, every
frame it received with the seconds since it started, or in `overlap` the Unix time and
its process id, with an `alive` line every 0.25 s; `config.trimmed.toml`, the servers
Codex was given, with the delays each stand-in was started with and the limits each
table set; and `stderr.trimmed.txt`, Codex's own error output, whose timestamps are UTC.
The third argument of the short and long runs is the delay of `tool_default` and
`tool700` in their configuration.

## The figures, and the lines they rest on

| Figure | Where |
|---|---|
| With no `tool_timeout_sec`, a call answered after 330 s failed at 300.014 s, *"timed out awaiting tools/call after 300s"* | `long/out.txt` line 19 |
| The stand-in received the call at 0.007 s and `notifications/cancelled` for it, `requestId` 3, at 300.020 s | `long/tool_default.log` lines 7 and 8 |
| With `tool_timeout_sec = 700`, the same call answered at 330.003 s | `long/out.txt` line 20, `long/tool700.log` line 8 |
| With `tool_timeout_sec = 5`, a call answered after 12 s failed at 5.018 s and 5.003 s, and its stand-in received the cancellation at 5.027 s and 5.010 s | `short/out.txt` line 14, `long/out.txt` line 14, `short/tool5.log` and `long/tool5.log` line 8 |
| A server answering `initialize` after 45 s, with no `startup_timeout_sec`, was reported failed with `durationMs` 60056, 60060 and 60031, in Codex's words *"timed out after 30 seconds"* | `short/out.txt` line 19, `long/out.txt` line 17, `overlap/out.txt` line 7 |
| The same failure answered the call with *"timed out handshaking with MCP server after 29.9999996s"*, 29.9999995 s and 29.9999988 s | `short/out.txt` line 20, `long/out.txt` line 18, `overlap/out.txt` line 8 |
| That server was started twice, the first start sent `server/discover` and then `initialize`, the second `initialize` alone | `short/start_default.log` and `long/start_default.log`, lines 1 to 5; `overlap/slow.log` lines 1 to 3, 123 and 124 |
| The second start came 30.026 s after the first, and the first logged its last `alive` 0.143 s before it | `overlap/slow.log` lines 1, 122 and 123 |
| With `startup_timeout_sec = 4` and `initialize` answered after 9 s: two starts 4.022 s apart, the first's last `alive` 0.256 s before the second, `durationMs` 8043, *"timed out after 4 seconds"* | `overlap/slow4.log` lines 1, 18 and 19; `overlap/out.txt` line 5 |
| With `startup_timeout_sec = 60`, a server answering `initialize` after 45 s was ready with `durationMs` 45122 and 45247, one start | `short/out.txt` line 17, `long/out.txt` line 15, `short/start60.log` and `long/start60.log` |
| Codex put `progressToken` 1 in the call's `_meta`; the stand-in sent a `notifications/progress` with it every second, and logged the end of that loop at 11.012 s and 11.018 s | `progress/progress5.log` and `progress-179/progress5.log`, lines 8 and 10 |
| With `tool_timeout_sec = 5`, that call failed at 5.004 s at 0.178.0-alpha.5 and 5.011 s at 0.179.0-alpha.5.1, against 5.012 s and 5.003 s for the same limit with no progress; with `tool_timeout_sec = 20` it answered at 12.003 s and 12.006 s | `progress/out.txt` and `progress-179/out.txt`, lines 9 to 11 |
| Controls: `quick` answered at 2.015 s and 2.002 s; `tool_default`, with nothing set, and `tool700` answered a 15 s call at 15.015 s and 15.016 s | `short/out.txt` lines 13, 15 and 16, `long/out.txt` line 13 |

Every stand-in log's first start opens with `server/discover`, 20 of 20, and each of
the four second starts with `initialize`.

## What was cut, and what was left out

- **`config.trimmed.toml`**: the interpreter's path, which is under the user profile, is
  replaced by `<python>`, the rig's folder by `<rig>` and the run's folder by `<out>`;
  nothing else moved.
- **`stderr.trimmed.txt`**: the terminal's colour escapes are removed, and nothing else.
- **Line endings**: the probe and the stand-ins wrote CRLF, and every file here is
  stored with LF, this repository's.
- [`originals.sha256`](originals.sha256) gives the SHA-256 and byte count of every file
  this batch was cut from, whole or trimmed, as written, CRLF included, and of the six
  scripts of the rig as they ran.
- **Left out by directory**: each run's scratch `home` folder apart from its
  `config.toml`, 378 files and 8,783,449 bytes over the five, which is what Codex
  writes into a new home: its databases, its logs, its bundled skills and its sandbox
  log.
- **Left out one at a time**: an empty `long-run.log` at the top of the run folder,
  listed in [`left-out.sha256`](left-out.sha256).

## Privacy

Nothing here names the user, the user profile or the machine: the one path under the
profile is replaced in the configurations, and the logs, the reports and Codex's error
output carry none. Codex's own databases and logs, which were not read for this, are
left out with the homes.
