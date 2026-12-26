<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 - what Chromium does with the minidump a crash leaves in a session's profile

**Four runs of [the rig](../../probes/2026-12-25-crash-dump/README.md)**, between 21:04Z and
2026-12-26 04:39Z, against a BrowserAI published from `79f23a48` with `@playwright/mcp` **0.0.88**,
`playwright-core` **1.67.0-alpha-2026-12-17**, Chrome for Testing **160.0.8195.19**
(`chromium-1259`) and node **v26.15.1**, on Windows 11 Pro 10.0.26300. The browsers ran from a
copy under a scratch data root, every session was hidden but the one of `product-window/`,
whose window was on a desktop that was never on the screen, every profile was new and every page
was blank and the rig's own.

Cited by [the kb](../../../kb/chromium/profiles.md#a-crashs-minidump-stays-in-the-profile-and-nothing-sends-it-anywhere----measured-2026-12-25),
[re-verification row 238](../../../kb/re-verification.md) and
[the hazard index](../../../HAZARDS.md#hazard-index).

## What is here

| Folder | What it is |
|---|---|
| `product/` | The run the kb's table is read from, 22:34Z: a session through the published BrowserAI, its browser process crashed and later its page. `state-*.json` is Crashpad's settings and database with every handler and browser process at each step; `watch-*.json` the database at each change in between; `connections.json` every network event of the run's own processes, added up per process and address; `processes.jsonl` every process of the job with its command line and life; `events.jsonl` and `outcome.json` every call and every request that reached the rig's server; `dumps.jsonl` what [`dumpsig.py`](../../probes/2026-10-13-stack-profiler/dumpsig.py) reads in the two dumps |
| `product-window/` | The same for a session with a window, 04:36Z on 2026-12-26. The machine had 6.7 GB of memory left to hand out at that moment; both dumps were made in the second the rig asked for the crash, so they are the crashes that were asked for |
| `controls/` | The payload's own child with an upload address of the rig's own, without the database's consent and with it, and one with no address and Chromium's net log on, 03:23Z; the net log is in `outcome.json` as the addresses asked for and the bytes sent |
| `earlier/` | The first run, 21:04Z, the same arms as `product/` and the first two controls: its states and its requests. Its network trace is not used, because it was not stopped when the run ended |

⚠️ **`product/watch-product-3-next-start.json` counts two crash handlers alive at its second 3, and
one of them was probably not a crash handler.** The rig asked only whether a pid was alive, and the
first handler's, 7032, had ended before the next start, so the number had probably been given to
another process; the count fell to one at second 6, and `processes.jsonl` holds one handler for each
start. The rig asks its own list of processes since 2026-12-26.

## What was changed and what was left out

- `%USERPROFILE%` stands for the home folder, `<tree>` and `<scratch>` for the folders the run
  worked in, `<resolver>` for the network's name server, and
  `<region locale>` and `<time zone>` for the two the machine gave.
- `originals.sha256` holds the digest of each file as the run wrote it.
- **The minidumps are not here**, because a dump is memory of a process: `left-out.sha256` holds
  their digests, sizes and the names they had, and those of the raw traces and their decoded
  form.
