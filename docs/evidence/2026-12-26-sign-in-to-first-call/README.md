<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-26 -- From the sign-in task to the first answered call, and the first request of a Codex thread

**What this is.** One run of
[the rig](../../probes/2026-12-26-sign-in-to-first-call/README.md) with eight runs of each
part, from 07:04:44Z to 07:06:29Z on 2026-12-26: BrowserAI 2.0.1-alpha.0.185, whose product
sources are those of commit `79f23a48`, installed in scratch from the suite's own pack, with
`@playwright/mcp` 0.0.88, Chrome for Testing 160.0.8195.19 (`chromium-1259`) without a window
and codex-cli 0.180.0-alpha.5.1, on Windows 11 Pro 10.0.26300 and an AMD Ryzen 9 5950X. And one
control of the same day, from 03:25Z: the same Codex and Claude Code 2.1.358 against a server
that answers nothing for 40 s.

**The machine was not quiet.** Three readings of the processor's load in a row under 50 % were
waited for from 01:39Z, 146 of them two minutes apart, and did not come, so at 07:00Z the run was queued as the machine
then was. Every line carries the share of the processor time in use while it was taken: 22 to
51 % in the first two parts and 39 to 94 % in Codex's. Windows could still hand out 15.4 to
17.5 GB of memory.

**This build does not lower its own priority**, and the sign-in task starts it at Normal. The
rig records no process's priority. Nothing in this run was taken with a BrowserAI that lowers its
own.

**A second run, the same day from 10:02:15Z to 10:03:15Z**, on the build that does: BrowserAI
2.0.1-alpha.0.290, commit `b6af71b1`, where every process of it runs at Below Normal, a held call is
looked after every 100 ms and Codex gets the protocol revision it opens with. The rig, the clients,
the payload and the machine are the same ones. The machine was quieter: 10 to 32 % of its processor
time was in use and Windows could hand out 46.1 to 46.6 GB. The install's log names the priority of
each start: the background's is `BelowNormal/Normal`, and the servers' `BelowNormal/Low`, whose Low
disk priority came from what started the rig.

## Cited by

| Record | What it takes from here |
|---|---|
| [kb: provisioning and timings](../../../kb/playwright/provisioning-and-timings.md#from-the-sign-in-task-to-the-first-answered-call----measured-2026-12-26) | Every figure of the entry |
| [kb: re-verification](../../../kb/re-verification.md) | Row 245 |
| [`HAZARDS.md`](../../../HAZARDS.md#hazard-index) | The row on a Codex thread's first turn |

## What it holds

| Path | What it is |
|---|---|
| `measure1/runs.trimmed.jsonl` | The rig's own lines: every run with its figures, the memory and the load beside them, and the spreads at the end |
| `measure1/codex-<case>-<run>` | What each `codex exec` wrote |
| `measure1/logs-browserai-20261226-000.trimmed.log` | The install's own process log over the whole run |
| `measure2/` | The second run, in the same files as the first |
| `derived/figures-2.txt` | What `derived/figures.py.txt` printed over the second run. It stops where it would print Codex's slow group, because that run has none |
| `derived/figures.py.txt`, `derived/figures.txt` | A script over the two above and what it printed: when each background served its pipe and when the relay connected, the two groups of Codex's times, and the time between the two servers of a run |
| `derived/walls.py.txt`, `derived/walls.txt` | The same for the time Codex itself gives for each call to BrowserAI |
| `late-server/server.py.txt`, `late-server/try.py.txt`, `late-server/result.trimmed.txt` | The control: the server that answers after 40 s, the script that starts both clients against it with and without a longer start limit, and what it printed. `offered` lists BrowserAI's tools in a client's first model request, Codex's as a number and Claude Code's by name |

**One line is short by a server.** The rig told the servers apart by pid, and Windows gave the
first server of the eighth `with no background` run the pid of an earlier one, so that line
says one server where the log holds two, 336 ms apart. Its time is counted from the second, as
every other line's is, and is right. The rig tells them apart by pid and creation time since.

## What was cut, and what was left out

A `.trimmed.` file has its paths replaced: the install's folder is `<scratch>`, the rig's
output folder `<out>`, the repository `<repository>` and the user profile `<profile>`. The rig
keeps the first 200 characters of an answer, and where that cut a path in two, what was left
of it is `<a path cut short>`. `late-server/result.trimmed.txt` holds the script's result
lines without the stack traces of two connections the clients closed. The scripts are kept
whole under a name with `.txt` behind it. [`originals.sha256`](originals.sha256) holds the
SHA-256, byte count and path of every file as it was written, the two scripts under `derived`
apart, which are here as they ran.

Left out: the installer's own log of each run, with its digest in [`left-out.sha256`](left-out.sha256); and
without one the two client homes, the update feed, the project folder and the sessions, which
the lines above name.
