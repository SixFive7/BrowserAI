<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-21 -- What BrowserAI's registration leaves in Claude Code and Codex, step by step, with RegisterAI 0.4.0

**What this is.** Two runs of 2026-12-21, from 11:12Z and from 11:26Z, of a BrowserAI built
from the sources of commit `619f46bd` before they were committed, on a tree that still carried
`@playwright/mcp` 0.0.85, so that it named itself 2.0.1-alpha.0.131, with RegisterAI 0.4.0 (`RegisterAI.exe` SHA-256
`abb2e0564e16d8103088aaf5a8e789a9fccc48a1001b6feeb2868d12fb731994`) in its payload,
codex-cli 0.166.0-alpha.6 and Claude Code 2.1.353, on Windows 11 Pro 10.0.26300. The first
run's build lacked three of that commit's changes: the log line of a pass that could not
make an app follow, Codex's sentence about a new conversation and the gap under a switch.
Each step started the background from a folder named `current` with `--data-root`,
`--claude-config-dir` and `--codex-home` naming scratch folders, and with
`CLAUDE_CONFIG_DIR` and `CODEX_HOME` naming two other empty folders; it waited for the line
the pass logged at its end, read the files, and stopped the background through its pipe.
Between steps the setup page's switches were turned in a BrowserAI session. Beside them,
one run of `codex mcp list --json` at 12:22Z into a scratch home that held only a
`config.toml`.

## Cited by

| Record | What it takes from here |
|---|---|
| [kb: protocol](../../../kb/mcp/protocol.md#the-approval-registerai-040-writes-and-what-it-takes-away----measured-2026-12-21) | Every figure of the entry |
| [kb: re-verification](../../../kb/re-verification.md) | Row 148 |

## The runs

| Folder | What it holds |
|---|---|
| `run-1`, `run-2` | `rig.log`, the rig's own lines: each background's pid, creation time and arguments, the end line it waited for and the digests it read; and one reading per step, `<step>.json` |
| `codex-list` | `config.toml` as it was seeded, `before.txt` and `after.txt` listing the home either side of the run with each entry's type, size and write time in local time (UTC+1), `when.txt` with the run's UTC start, exit code and end, `list.json` and `list.err` as Codex wrote them, and `version.txt` from a `--version` taken afterwards in another empty home |

A step's reading holds BrowserAI's record and its digest, the settings file, the
`browserai` entry of the scratch `.claude.json` and the `[mcp_servers.browserai]` lines of
the scratch `config.toml` with each file's length, write time and digest, the names of
the files in both scratch homes and in the two folders the variables named, and every
line of the data root's log so far that names the registration, the settings, RegisterAI
or the approval. The steps, in order: `s1-fresh`, a first
start; `s2-again`, a second; `s2-approval-off`, read after the page's approval switch was
turned off; `s3-after-approval-off`, a start after that; `s3-codex-off`, read after the
page's Codex switch was turned off; `s4-after-codex-off`, a start after that; and
`s5-foreign-claude-entry`, a start after another install's entry was written into the
scratch `.claude.json`. In `run-2` the rig waited 180 s at `s5`, because its list of end
lines lacked the one that build logs there; its last line says when that line was written.

## What was cut, and what was left out

Every file is kept whole, with two replacements: the rig's folder under the user profile
is `<rig>`, and the rest of the user profile's path is `~`, in each spelling of a
backslash the file carries. [`originals.sha256`](originals.sha256) holds the SHA-256, byte
count and scratch path of every file as it was read before the replacement. Line endings
are this repository's, LF: the fourteen readings and the two rig logs were written with
CRLF, and their digests are of the files as written.

Left out: the pictures of the page, which show the profile's path; the BrowserAI session's
page snapshots; the two data roots and the four scratch homes, whose files the readings
name; and the timing of the page's reads, which no log records.
