<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-28 -- how soon a client's server answers when its program is not in memory and its disk priority is Low

**What it re-establishes.** Whether Low disk priority for BrowserAI's own processes makes the server a
client starts too late for that client: the time from the start of `BrowserAI.exe --mcp` to its answers
to `initialize` and `tools/list`, with none of the program in memory, as after a boot or an update.
Cited by
[the kb entry](../../../kb/windows/processes.md#what-low-disk-priority-does-to-the-start-of-a-clients-server----measured-2026-12-28)
and by row 251 of [the re-verification index](../../../kb/re-verification.md). What the runs of
2026-12-28 answered is [`docs/evidence/2026-12-28-low-disk-start`](../../evidence/2026-12-28-low-disk-start/README.md).

**What it touches.** It starts the two programs it is given, one at a time, with no window, each on a
pipe of its own that nobody serves and with a data folder of its own in the work folder. Such a server
is not installed, so it registers nothing, starts no background and no browser. The rig closes its
standard input and waits until it has gone. It puts no load on the machine and empties no cache: a copy
written past the cache was never in memory, so there is nothing to empty.

## Files

| File | What it does |
|---|---|
| `start_rig.py` | Three kinds of start in turns: `normal`, a build that leaves its disk priority alone; `low-first`, the same build set to Low while it is still suspended, which shows what Low costs under the conditions of the run; and `low-self`, the build that lowers itself, started at Normal as a client starts it. With `--variant` a third program takes the turn of `normal`: `both-later`, a build that lowers nothing of a client's server before its first tool list. Each on a fresh copy, and then once more on the same copy, from memory. One line of JSON per start: the time the creation took, the milliseconds from the first instruction to each answer, the pages Windows had to read from a disk for it, its two priorities before the first instruction, behind the handshake and after the second answer, the processor's load before and during it, and how many reads and writes the drive did meanwhile, whoever made them |

## Run it

```
uv run --no-project python -I start_rig.py --before <BrowserAI.exe of a build before 2026-12-28> \
    --after <BrowserAI.exe of the tree> --work <an empty folder under the user's profile> --out <file.jsonl> \
    [--rounds 12] [--variant <BrowserAI.exe of a build that lowers both behind its first tool list>]
```

Six rounds take a minute and a quarter, and two on a full machine. **`hardFaults` is what says that a start
was cold**: 882 to 1,173 pages of a program of 29.6 MB for a fresh copy, and 0 to 4 for the same copy a
second time. A run that says 0 for both measured memory. **`processorBusy` says what a run can show**: at
100 every kind waits for a processor, and the disk priority hardly tells. At its end the rig removes the copies it made, 30 MB each, and names
any it could not; the servers' data folders stay, with their logs.

**What it cannot show.** Everything of Windows itself is in memory on a machine that is up, where after
a boot part of it is not; and Windows serves Low between the requests of others, so a drive that other
programs keep busy, as in the first minute after a sign-in, holds it up for longer than an ordinary
moment does. The rig makes no such traffic and only counts what there is.
