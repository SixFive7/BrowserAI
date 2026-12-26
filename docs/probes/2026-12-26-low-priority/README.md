<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-26 -- what Windows does with a processor priority and a disk priority

**What it re-establishes.** Whether an ordinary process can lower and raise itself in both,
who inherits which of them, what a job's limit on the priority class holds and what it does not,
what a program handed to the shell gets, and what the Task Scheduler starts a program at for each
task priority. Cited by
[the kb entry](../../../kb/windows/processes.md#a-process-can-lower-itself-in-both-priorities-and-what-it-starts-inherits-them----measured-2026-12-26)
and by its row in [the re-verification index](../../../kb/re-verification.md). What the runs of
2026-12-26 answered is [`docs/evidence/2026-12-26-low-priority`](../../evidence/2026-12-26-low-priority/README.md).

**What it touches.** Nothing of BrowserAI and nothing that already runs. The Python rigs start
only copies of their own interpreter, with no window, one of them through `ShellExecuteW`, and act
on nothing else; the memory of the priorities is the processes' own and goes with them.
`task_priority.ps1` registers one task per priority under a name that opens with
`BrowserAI-priority-rig-`, runs it, and deletes it, and says at the end how many are left. None of
them puts load on the machine.

## Files

| File | What it does |
|---|---|
| `win_priority.py` | The class and the I/O priority: a process that lowers and raises itself, its child and grandchild, a child asked for as Normal, background mode, a program handed to the shell from three levels, a job with the limit, a member that raises itself in it, and jobs nested inside it. Prints one JSON object. `--nested-only` makes the nested part alone |
| `page_priority.py` | Whether a child inherits its starter's memory priority |
| `limit_classes.py` | Which classes Windows takes as a job's limit from a process without the privilege, and what it makes of a number that names none. Starts no process |
| `task_priority.ps1` | What the Task Scheduler gives a program at task priorities 5 to 8 |

## Run it

```
uv run --no-project python -I win_priority.py > out.json
uv run --no-project python -I page_priority.py
uv run --no-project python -I limit_classes.py
pwsh -NoProfile -File task_priority.ps1 -PythonW <path to pythonw.exe> -Out <an empty folder>
```

Give it time on a busy machine: the nested part starts eleven interpreters one after the other
and took nine and a half minutes on 2026-12-26, beside other work, started at Below Normal itself.
That day's first run was ended by the caller's own time limit in the nested part, which is why
`--nested-only` exists.

The files are as they ran, but for an unused parameter and an unused line taken out of
`win_priority.py` afterwards; the evidence batch says which run was made with which.
