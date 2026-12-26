<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 -- a background started while the install hook of a second install runs

**What this is.** Three runs of
[the rig](../../probes/2026-12-25-registration-overlap/README.md), taken 2026-12-25 between
22:20Z and 22:46Z on Windows 11 Pro 10.0.26300, with Velopack and `vpk` 1.2.161 and the
suite's own test pack at 2.0.1-alpha.0.177. Each run installed the pack twice with
`--silent` into one scratch folder with a scratch data root and scratch client homes,
started the first install's logon task while the second install's hook ran, and uninstalled.
The three packs differ in the registration lock alone:

| Folder | The pack |
|---|---|
| `without-the-lock` | The install hook takes no lock before it sets the clients up, a plant made for this run |
| `with-the-lock` | `RegistrationPassLock` around both passes, and a background's pass begins as soon as it has the lock |
| `with-the-lock-and-the-wait` | The same, and a pass that waited for another begins `ProcessBounds.AfterAnotherPass` later: the tree as committed that day, 2026-12-25 |

## Cited by

| Record | What it takes from here |
|---|---|
| [kb: Velopack](../../../kb/packaging/velopack.md#a-background-can-start-while-the-install-hook-runs----read-and-run-2026-12-25) | Every time and count of its three runs |
| [kb: numbers](../../../kb/numbers.md) | How long Setup looked through the processes, in the row of `ProcessBounds.AfterAnotherPass` |
| [kb: re-verification](../../../kb/re-verification.md) | Row 236 |
| [`HAZARDS.md`](../../../HAZARDS.md#hazard-index) | The row on two passes that could set the clients up at once |

## What each folder holds

- `events.txt`: what the rig did, and when, UTC.
- `processes.txt`: every process of the install's folder the rig saw between the second
  install's start and its end, with its parent, its creation time and when it was last seen,
  UTC. The rig lists about every 50 ms and records a creation time from the process itself,
  so a process shorter than that can be missing, and one listed once can carry a last-seen
  time before its creation.
- `browserai.log`: the product's own log of the run, UTC, hooks and background alike.
- `setup-2.log`: what the second install's `Setup.exe --log` wrote, in local time, an hour
  ahead of UTC.

**The bytes are not the bytes as taken in two ways**: the user's name in a path is written
`<user>` and the checkout's path `<checkout>`, and line endings are LF. `originals.sha256`
holds the digest and the length of each file before that.

## The figures, and the lines they rest on

| Figure | Where |
|---|---|
| Without the lock, the hook's RegisterAI (68348) created 22:20:42.127Z and the background's (88768) 22:20:42.501Z | `without-the-lock/processes.txt` lines 2 and 4 |
| The hook's RegisterAI had answered by 22:20:43.161Z, and the background's by 22:20:43.546Z | `without-the-lock/browserai.log` lines 22 and 30 |
| With the lock, the background (54624) logged at 22:21:22.123Z that it waits, for at most 60 s | `with-the-lock/browserai.log` line 18 |
| Its RegisterAI (79900) created 22:21:24.730Z, 5 ms after the hook's last line | `with-the-lock/processes.txt` line 4, `with-the-lock/browserai.log` line 30 |
| Setup ended both after the hook: 934 processes inspected in 997 ms, 2 in the folder | `with-the-lock/setup-2.log` lines 68 to 70 |
| With the wait, the background (69152) logged at 22:45:41.936Z that it waits, and the log holds no pass of its own | `with-the-lock-and-the-wait/browserai.log` lines 18 to 30 |
| Setup found the background alone: 931 processes inspected in 328 ms, 1 in the folder | `with-the-lock-and-the-wait/setup-2.log` lines 68 and 69 |
| The same look in the first run: 923 processes in 2,395 ms | `without-the-lock/setup-2.log` line 68 |
