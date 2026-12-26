<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-09-24 -- how a Codex app-server ends a BrowserAI server

**What this is.** Four runs of a real `codex app-server`, **codex-cli
0.155.0-alpha.9.2** on Windows 10.0.26200, with the published BrowserAI server
registered through `codex mcp add` in a scratch `CODEX_HOME`: one `browserai_list`,
then the app-server's stdin is ended. In the three timed rounds nothing is killed for
ten seconds; the driver of the first run ended two seconds after its last step. Taken
2026-09-24 between 08:32Z and 08:35Z. The entry it carries was written that day and
these logs stayed out of the tree; they were filed on 2026-12-25, unchanged but for
the cuts below.

## Cited by

| Record | What it takes from here |
|---|---|
| [kb: protocol](../../../kb/mcp/protocol.md) | The table under *Codex ends a server by TERMINATING it, not by closing its stdin, 3/3* |

## The runs

Times are read off each log as the difference with the line `DONE -- ending the
app-server stdin now`; the last column is the driver's own figure, from a poll every
100 ms.

| Files | App-server exit | Its exit code | BrowserAI server gone |
|---|--:|--:|--:|
| `runs/round-1.*` | 56 ms | 0 | 101 ms |
| `runs/round-2.*` | 50 ms | 0 | 115 ms |
| `runs/round-3.*` | 47 ms | 0 | 100 ms |

`runs/first.*` is the run before those three, with a driver that did not watch the
server's pid yet, so it has no time in it. The `401 Unauthorized` line in every log is
Codex trying its model endpoint with no login in the scratch home; the call to
BrowserAI goes through `mcpServer/tool/call`, which needs no model.

## The rig

`rig/appserver-slow.js.txt` is the driver, a copy of
[`appserver.js`](../../probes/2026-09-24-q261/appserver.js) that reads the server's pid
off its log and polls it; `rig/probe.sh.trimmed.txt` is one run. The script names the
server's build output and Codex's own copy of its CLI as they stood that day, so
another run names its own.

## What was cut, and what was left out

- **Cut in the four driver logs:** the machine's name, Codex's installation id and
  every thread and session id, each replaced by `[cut: ...]`, and the colour codes of
  Codex's tracing line. The driver itself cuts a long line at 400 to 900 characters.
- **Cut in `round-1.list.trimmed.json` and the script:** the home folder, as
  `%USERPROFILE%`.
- [`originals.sha256`](originals.sha256) has the digest of every file here as taken, and
  its name then. The five it lists beside the six cut ones are here byte for byte.
- **Left out, listed in [`left-out.sha256`](left-out.sha256):** the other three runs'
  `list.json`, equal to round 1's but for the run's name; the four `add.txt`, equal to one
  another, two lines saying that `codex mcp add` exited 0; and four files with the run's
  name and its two folders.
- **Left out by directory:** the four scratch `CODEX_HOME` folders, nearly all of them
  a clone of Codex's plugin repository each. The server's own logs and the live markers
  the entry describes were under the scratch app roots and are gone, so those two
  sentences of the entry rest on the entry alone.
