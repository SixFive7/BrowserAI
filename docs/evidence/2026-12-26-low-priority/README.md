<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-26 -- low priority: what Windows answered, and the levels before and after

**What this is.** The output of [the rig](../../probes/2026-12-26-low-priority/README.md) on
Windows 11 Pro 10.0.26300 with Python 3.15.3, at medium integrity without
`SeIncreaseBasePriorityPrivilege`, and the two tables
`LowPriorityTests.EveryProcessAroundABrowserIsLowHoweverHighItsStarterIs` printed: one against the
program published from `79f23a48`, one against the program with the change. And how long a session's
browser took to end, at both levels, before and after a teardown waited for all of it.

## Cited by

| Record | What it takes from here |
|---|---|
| [kb: processes](../../../kb/windows/processes.md#a-process-can-lower-itself-in-both-priorities-and-what-it-starts-inherits-them----measured-2026-12-26) | Every table of the entry |
| [kb: the disk's idle queue](../../../kb/windows/processes.md#low-disk-priority-is-the-disks-idle-queue-and-costs-time-with-nothing-queued----measured-2026-12-26) | Set B of its table, the child set from outside and two of the four runs with the undocumented limit |
| [kb: told to end is not gone](../../../kb/windows/processes.md#what-is-told-to-end-is-not-gone-yet-and-a-browser-can-have-its-files-open-until-it-is----measured-2026-12-26) | Both tables of the entry, and what a debugger can stand in for |
| [kb: how long the ask takes](../../../kb/chromium/fingerprinting.md#how-long-the-ask-takes-at-low-priority-and-what-running-out-of-time-cost----measured-2026-12-26) | Its table |
| [kb: re-verification](../../../kb/re-verification.md) | Rows 242 to 244, and the ones on the end of a browser and on the ask |

## Files

| File | What it holds |
|---|---|
| `win_priority.json` | The second whole run of `win_priority.py`, made with the script as it is filed. The first, about an hour and a half earlier, was ended by its caller's time limit in the nested part, which was then run alone; both gave the answers this one gives |
| `page_priority.txt` | The run of `page_priority.py` |
| `limit_classes.txt` | The run of `limit_classes.py` |
| `limit_classes-elevated.txt` | The same from an elevated process, below the integrity level and the state of the privilege that `whoami` gave for it |
| `disk_priority.txt` | The run of `disk_priority.py`, under half a minute, beside the machine's other work |
| `task_priority.txt` | What `task_priority.ps1` wrote, one line per task priority: the class, the I/O priority and the memory priority (`page`) of the program the task started |
| `levels-before.txt` | One line per process and moment against the program of `79f23a48`: when, whose tree, its process id, what it is, and its class and I/O priority |
| `levels-after.txt` | The same against the program with the change |
| `end-alone.jsonl`, `end-beside.jsonl` | One line per close and destroy of `end_rig.py`, against the program before the repair with low priority on and off: the level, the round, seconds to the answer, to the end of Node, to the end of the browser's last process and to a folder that could be deleted, how many of its processes were still there at the answer, and how many items a destroy left. In the first round of the first file no Firefox opened, so its lines hold nothing but the refusal |
| `end-forced-before.jsonl`, `end-forced-after.jsonl` | The same for destroys alone with the child given 100 ms, before and after the repair. `quiet` in a line is what the kb calls *alone* |
| `ending_process.txt` | The run of `ending_process.py` |
| `ask-alone.txt`, `ask-beside.txt` | One line per ask of `ask_rig.py`: the level, whether the browser's files were in memory (*warm*) or not (*cold*), and the seconds to its answer. The first line of each is the rig's own first start and not in the kb's figures |

A line that ends in *the suite's starter* is the suite's own: the process at Normal that starts the
product, and its console host, which Windows made before that process raised itself.

**What was cut.** The two tables are the lines that hold a reading, each once: the first from the log
of a test host whose arm failed at them, the second from the report the host writes beside its log,
because a passing arm's output is not in the log. The rest of both is not kept. The four files the tasks wrote
are joined in one, each line opening with its task priority, and the empty files that marked their
ends are left out. So is the rig's incomplete first file. **What was not kept**: the output of set A of the disk's
table, a first set of the same reads and writes by another program, whose figures stand in the kb
as they were noted down.
