<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-28 -- what Codex's own setting does for the first turn

**What this is.** 88 runs of codex-cli 0.180.0-alpha.5.1, the program inside the Codex desktop app of
that day, between 01:36:59Z and 01:54Z: whether a conversation's first request to the model carries the
tool of a stand-in server, with `mcp_optional_startup_grace_ms` left out, at 5000 and at 0. The model
was a local script, every run had a scratch home and no login, no window was shown, and BrowserAI was
in none of them. The machine's processors were all busy with other work, so the times of the requests
are upper readings; Codex's own log gives how long it waited.

## Cited by

| Record | What it takes from here |
|---|---|
| [kb: the MCP protocol](../../../kb/mcp/protocol.md#codexs-own-setting-for-the-first-turn-and-what-it-does----measured-2026-12-28) | Every figure of the entry |
| [kb: the numbers index](../../../kb/numbers.md) | `ClientLimits.CodexFirstTurnGrace` |
| [kb: re-verification](../../../kb/re-verification.md) | Row 200 |

## Files

| File | What it holds |
|---|---|
| `summary.txt` | One block per run: when each request went out, which stand-in tool it carried, each wait of Codex's own log with its outcome, and when the server started and answered |
| `rig/fm.py.txt` | The driver and the model's stand-in: `fm.py <out.jsonl> <how many at once> <case:round> ...` |
| `rig/server.py.txt` | The stand-in server, silent until a set time after its own start |
| `rig/summary.py.txt` | Makes `summary.txt` out of the driver's file |

The names of the runs: `q1` is a server that needs 3 s, `q2` one that needs 0.3 s, `q3` one that needs
8 s, `q4` a server at once beside one that never answers, `q5` a second conversation in the same process
and one after a restart, `q6` the setting in other places; `exec` and `app` are `codex exec` and
`codex app-server`, and the last word is the setting, `absent`, `5000` or `0`.

⚠️ `q3-step` 1 to 3 and `q5-soon` 1 to 3 do not count: the scripted model called a tool that was not
offered, and the server was ready before the second conversation began.

**What was cut.** `results.jsonl`, 130,927 bytes, one line per run and the source of `summary.txt`, sha256
`0a2a18bf052703ac3d2272cf0dc26e600114caf812324cbf04e5283e973a2f7c`; the folder of each run; and 35 runs of
another app's client made in the same batch, which no record here uses.
