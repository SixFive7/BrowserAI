<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# internals/probes

**The rigs that produced a measurement.** Where a kb entry, a hazard row or a
re-verification row says *re-establish it with ...*, this is the thing it names.
One directory per measurement, named `<date>-<name>`, each with a `README.md`
saying what it re-establishes and which row cites it. What they produced is in
[`internals/evidence/`](../evidence/README.md).

⚠️ **A rig is the shape that produced a number, never the authority for it.**
Every entry these support is written to stand on its own procedure; read the
entry first. A rig that no longer runs does not weaken the measurement, and
editing one to make it run again does not re-take it -- only a run does that, and
a run gets a date.

⚠️ **Several of these touch machine-wide state**: the shared provisioned
browsers root, the real Add/Remove key, the real client registration. Each
README says so where it applies. Read it before running anything.

⚠️ **A hidden desktop does not hold a console window.** *Added 2026-12-26.* A console program
started without `CREATE_NO_WINDOW` can get its window on the screen of the person at the
machine, also when it was started on a window station nobody sees:
[measured that day](../kb/windows/processes.md#redirecting-a-childs-streams-does-not-suppress-its-console-window----measured-2026-08-23).
A rig that relies on a hidden desktop, `HiddenDesktop.ps1` in
[`2026-10-04-lifetime`](2026-10-04-lifetime/README.md) and
[`2026-10-04-behave`](2026-10-04-behave/README.md) among them, sets the flag, or Node's
`windowsHide: true`, on every console program it starts. Its leak check finds windows by the
process ids of its job, and the terminal's window belongs to no process of the job.

## Why this is under `docs/` and not under `build/`

⚠️ **ONE FILE KEEPS THESE HERE NOW, AND IT IS A REAL VIOLATION -- *corrected
2026-09-17 (previously "**Because `build/` is code this repository builds and
runs, and everything under it is read by the tree-as-text scans that govern
product code.** These rigs are scratch from before several of those rules, and
**7 of the 14 directories hold at least one file that would trip
`NeverByImageNameTests`** -- the predicate being a file among the extensions that
scan reads (`.cs`, `.ps1`, `.psm1`, `.mjs`, `.js`) containing one of its five
forbidden needles. `Get-Process` in 10 files, `Win32_Process` in 7, and in
`2026-09-14-firstrun/observe.ps1` a real `GetProcessesByName`; `taskkill` and
`szExeFile` appear in none", and "⚠️ **Every one of those uses is by pid or by
parent pid, and not one matches on an image name**, so the rigs satisfy the RULE
-- *never match, count or terminate by name* -- and fail the SCAN, which is a
substring scan that cannot tell the two apart")*.**

**The scan reads the FILTER, not the API, from 2026-09-17** -- **Q203**,
implemented in
[`ProcessSelection`](../../tests/BrowserAI.Tests/Harness/ProcessSelection.cs) with
synthetic controls pointing both ways -- so the fourteen false positives are gone.
**Re-measured through the real scan on the day it landed**, the predicate being
*a file among the extensions the scan reads whose code text selects a process by
its image name*:

| | Files flagged | Rigs flagged |
|---|--:|--:|
| **Old**, five substrings anywhere in the file | **15 of 36** | **7 of 14** |
| **New**, a name FILTER and not the API | **1 of 36** | **1 of 14** |

⚠️ **The denominators are the 2026-09-17 measurement and are left as measured.**
*Added 2026-09-21, when a fifteenth rig arrived* --
[`2026-09-21-webmcp`](2026-09-21-webmcp/README.md), two `.mjs` files taken during
the `@playwright/mcp` 0.0.82 review. **The NUMERATORS are what the decision below
rests on and neither moved**: that rig selects no process at all, by name or
otherwise, so the blind spot is still **one file wide** and it is still
`2026-09-14-firstrun/observe.ps1`. Re-counting the denominators would mean
re-running the whole scan over the whole directory, which is what a dated row is
for; incrementing them would be adjusting a measurement instead of taking one.
**A second true positive would be a new decision, not a precedent**, and
this rig is not one.

⚠️ *Added 2026-10-01, when
[`2026-09-25-dashboard-exposure`](2026-09-25-dashboard-exposure/README.md)
arrived* -- four `.cjs` files taken during the research into Playwright's
dashboard. **It selects no process either, so the blind spot is still one file
wide.** That was searched for and not run through the scan, whose corpus is
`src`, `tests` and `build` as it always was: no file in any of the five rigs
added since the 2026-09-17 measurement carries one of the eight spellings
`ProcessSelection` keys on, and the same search finds one in
`2026-09-14-firstrun/observe.ps1`. The five are `2026-09-17-file-paths`,
`2026-09-21-webmcp`, `2026-09-24-playwright-dashboard`, `2026-09-24-q261` and
this one. **The directory holds nineteen rigs now, counted as its
subdirectories**, eighteen before this one. The table further down lists
eighteen of them, because `2026-09-21-webmcp` never had a row there.

⚠️ *Corrected 2026-10-03 by addition (previously "The directory holds nineteen
rigs now").* **Twenty-one**, counted as its subdirectories when
[`2026-09-25-firefox-safe-mode`](2026-09-25-firefox-safe-mode/README.md) and
[`2026-10-03-client-exit`](2026-10-03-client-exit/README.md) arrived. Neither
selects a process by image name, and that was put to the real scan and not only
searched for: both rigs were copied under `build/`, `NeverByImageNameTests` was
run, and the copy was removed, with `observe.ps1` copied beside them as the
positive control, which the scan named. **The first rig passed. The second was
flagged in two files, and both are false positives of the scan's own wording**:
`ExitRig/Harness.cs` spells `taskkill` on lines that carry no `/PID` (a role
label for a process the harness found by parent pid, a method name and two case
labels, while the one launch passes `/PID` on the next line), and
`ExitRig/Native.cs` declares the `szExeFile` field of the toolhelp struct, which
nothing in the rig reads. ⚠️ **So the blind spot is still one TRUE positive
wide, and the scan would now flag three files here, not one.** Editing the rig
to quiet the scan would make it no longer the thing that ran, which the warning
at the top forbids. Whether these two false positives change the 2026-09-17
decision is the rule owner's to say; they are recorded here and not decided.

⚠️ *Added 2026-10-03, later the same night.* **Twenty-four**, counted as its
subdirectories, when
[`2026-10-03-hard-kill`](2026-10-03-hard-kill/README.md),
[`2026-10-03-state-across-close`](2026-10-03-state-across-close/README.md) and
[`2026-10-03-debugger-tools`](2026-10-03-debugger-tools/README.md) arrived. They
went through the same real scan, copied under `build/` with `observe.ps1` as the
positive control and removed after. **The second and third passed. The first was
flagged in three files, all false positives of the same kind**: `hk.cs` declares
the `szExeFile` field for a parent-pid walk; `orchestrate.ps1` spells `taskkill`
on lines without `/PID` while its one launch passes `/T /F /PID` with the root
it holds; and `reap-test.ps1` compares `Name -like` on a directory listing, not
on a process. **The scan would now flag six files across the two rigs here and
`observe.ps1`, and only `observe.ps1` selects a process by name.**

⚠️ *Added 2026-10-03, later still.* **Twenty-six**, counted as its subdirectories,
when [`2026-09-25-client-behaviour`](2026-09-25-client-behaviour/README.md) and
[`2026-10-03-upstream-reports`](2026-10-03-upstream-reports/README.md) arrived.
The first went through the real scan the same way and was flagged in two files,
both false positives: `appdrv.js` compares a JSON-RPC notification's server
`name`, and `q304-helpers.ps1` compares scheduled tasks' `Name`, neither a
process. The second, whose only spelling of the eight is a `Win32_Process` walk by
parent pid, passed. **The scan would now flag eight files, and still only
`observe.ps1` selects a process by name.**

⚠️ *Added 2026-10-03, last of the night.* **Twenty-eight**, counted as its
subdirectories, when [`2026-09-25-stagehand`](2026-09-25-stagehand/README.md)
and [`2026-09-25-registrar-survey`](2026-09-25-registrar-survey/README.md)
arrived. The first went through the real scan the same way and was flagged in
one file, a false positive: `bench-mem.mjs` names each process of a tree it
launched by its image for a memory breakdown, after finding the tree by parent
pid. The second carries none of the eight spellings, by a search that found
them in the first, so the scan has nothing to read in it. **The scan would now
flag nine files, and still only `observe.ps1` selects a process by name.**

⚠️ *Added 2026-10-03, after that.* **Twenty-nine**, counted as its
subdirectories, when
[`2026-09-25-management-interface`](2026-09-25-management-interface/README.md)
arrived. It went through the real scan the same way and passed: the scan named
`observe.ps1`, the positive control, and nothing of the rig. **The scan would
still flag nine files, and only `observe.ps1` selects a process by name.**

⚠️ *Added 2026-10-03, during the day.* **Thirty**, counted as its subdirectories,
when [`2026-10-03-pipe-instances`](2026-10-03-pipe-instances/README.md) arrived.
It carries none of the eight spellings, by a search that found one in
`observe.ps1`, the positive control, so the scan has nothing to read in it and it
was not put to the scan. **The scan would still flag nine files, and only
`observe.ps1` selects a process by name.**

⚠️ *Added 2026-10-03, in the evening.* **Thirty-one**, counted as its
subdirectories, when [`2026-10-03-durability`](2026-10-03-durability/README.md)
arrived. It went through the real scan the same way, copied under `build/` with
`observe.ps1` beside it as the positive control and removed after, and was
flagged in one file, a false positive: `hk.cs`, copied from the hard-kill rig,
declares the `szExeFile` field of the toolhelp struct for a parent-pid walk.
**The scan would now flag ten files, and still only `observe.ps1` selects a
process by name.**

⚠️ *Added 2026-10-03, later in the evening.* **Thirty-two**, counted as its
subdirectories, when
[`2026-10-03-coordinator-survival`](2026-10-03-coordinator-survival/README.md)
arrived with option c. A search found four of the eight spellings in it, so it
went through the real scan the same way, copied under `build/` with
`observe.ps1` beside it as the positive control and removed after: the scan named
`observe.ps1`, and in the rig one file, `ExitRig/Harness.cs`, on nine lines. **All
nine are the false positives recorded above for `2026-10-03-client-exit`**, which
the rig copied that file from and left those lines unchanged: a role label for a
process the harness found by parent pid, a method name, case labels and log event
names, while the one launch passes `/PID` on the next line. **The scan would now
flag eleven files, and still only `observe.ps1` selects a process by name.**

⚠️ *Added 2026-10-04.* **Thirty-three**, counted as its subdirectories,
when [`2026-10-03-look`](2026-10-03-look/README.md) arrived. It went through the
real scan the same way, copied under `build/` with `observe.ps1` beside it as the
positive control and removed after: the scan named `observe.ps1` and no file of the
rig. **The scan would still flag eleven files, and only `observe.ps1` selects a
process by name.**

⚠️ *Added 2026-10-04, later the same day.* **Thirty-four**, counted as its
subdirectories, when [`2026-10-04-lifetime`](2026-10-04-lifetime/README.md)
arrived with the lifetime review. It went through the real scan the same way,
its seven script files copied under `build/` with `observe.ps1` beside them as
the positive control and removed after: the scan named `observe.ps1` and no file
of the rig. **The scan would still flag eleven files, and only `observe.ps1`
selects a process by name.**

⚠️ *Added 2026-10-08.* **Thirty-six**, counted as its subdirectories, when
[`2026-10-08-protocol-pin`](2026-10-08-protocol-pin/README.md) arrived with the
pin to one protocol revision. The count read thirty-five before it, one more than
the paragraph above says, because [`2026-10-04-behave`](2026-10-04-behave/README.md)
arrived without a paragraph or a row; neither is written here for it. The new rig
holds Python and Markdown only, which the scan does not read, and selects no
process. **The scan would still flag eleven files, and only `observe.ps1` selects
a process by name.**

⚠️ *Added 2026-10-08, later the same day.* **Thirty-seven**, counted as its
subdirectories, when [`2026-10-08-input-check`](2026-10-08-input-check/README.md)
arrived with the visible-input check. The new rig carries none of the eight
spellings `ProcessSelection` keys on, by a search that found two in `observe.ps1`,
the positive control, so the scan has nothing to read in it and it was not put to
the scan. **It adds nothing to what the scan would flag.**

⚠️ *Added 2026-10-08, later again.* **Thirty-eight**, counted as its
subdirectories, when [`2026-10-08-built-in-tool-list`](2026-10-08-built-in-tool-list/README.md)
arrived with the tool list compiled into the binary. It holds Python and Markdown
only, and starts the payload's child by its path. **The scan would still flag
eleven files, and only `observe.ps1` selects a process by name.**

⚠️ *Added 2026-10-09.* **Still thirty-eight**, and
[`2026-10-04-behave`](2026-10-04-behave/README.md) has the paragraph and the row
the thirty-six paragraph above found missing. Its four PowerShell and five
JavaScript files went through the real scan, copied under `build/` with
`observe.ps1` beside them as the positive control and removed after: the scan
named `observe.ps1` and no file of the rig. Its one spelling of the eight,
`Win32_Process` in `mcp.mjs`, walks the descendants of a pid by parent-pid lineage
and selects nothing by name. **The scan would still flag eleven files, and only
`observe.ps1` selects a process by name.**

⚠️ *Added 2026-10-11.* **Thirty-nine**, counted as its subdirectories, when
[`2026-10-11-reopen`](2026-10-11-reopen/README.md) arrived with the maintainer's 76 b.
Its one spelling of the eight, `Process.GetProcesses` in `Program.cs`, lists every
process to keep those whose full image path is the installed `BrowserAI.exe`, so it went
through the real scan, its two files copied under `build/` with `observe.ps1` beside them
as the positive control and moved out after: the scan named `observe.ps1` and no file of
the rig. **The scan would still flag eleven files, and only `observe.ps1` selects a
process by name.**

⚠️ *Added 2026-10-12.* **Forty**, counted as its subdirectories, when
[`2026-10-11-link-start`](2026-10-11-link-start/README.md) arrived with the maintainer's 55.
Two spellings of the eight in its run, `Get-Process` in `stop.ps1`, which looks up a pid the
run recorded by `-Id`, and `Win32_Process` in `close-probe-windows.ps1`, sent it through the
real scan on 2026-10-12 at `3cf9d289`: its five script files and that sixth copied under
`build/` with `observe.ps1` beside them as the positive control, and moved out after. The scan
named `observe.ps1` and `close-probe-windows.ps1`, whose WMI query is filtered on the image
name `LinkProbe.exe`, and no file of the stored rig. **That second true positive is held out
of this directory**, with its digest in the rig's evidence batch, because a second is a new
decision and the paragraph below says to ask; the question is the maintainer's. **The scan
would still flag eleven files, and only `observe.ps1` selects a process by name.**
⚠️ *Added 2026-10-12, later the same day, by addition.* **He answered it, 115, in his words
verbatim: "115 your recommendation"**: the file's exact bytes are kept as
`close-probe-windows.ps1.txt` in
[the rig's evidence batch](../evidence/2026-10-11-link-start/README.md), which no scan of
process selection reads, and this directory still holds one file that selects by name.

⚠️ *Added 2026-10-12, later.* **Forty-one**, counted as its subdirectories, when
[`2026-10-12-usage`](2026-10-12-usage/README.md) arrived with the maintainer's 59 b. Its
four code files carry none of the eight spellings `ProcessSelection` keys on, by a search
that found one line of them in `observe.ps1`, the positive control, so the scan has nothing
to read in it and it was not put to the scan: it reads its own jobs' members and nothing
else. **It adds nothing to what the scan would flag.**

⚠️ *Added 2026-10-13.* **Forty-two**, counted as its subdirectories, when
[`2026-10-13-stack-profiler`](2026-10-13-stack-profiler/README.md) arrived with the maintainer's
129 a. Its eight code files carry none of the eight spellings `ProcessSelection` keys on, by a
search that found `GetProcessesByName` in `observe.ps1`, the positive control, so the scan has
nothing to read in it and it was not put to the scan: it reads the threads of a pid its own
browser reported over CDP, and the dumps its own profiles hold. **It adds nothing to what the
scan would flag.**

⚠️ *Added 2026-10-13, later.* **Forty-three**, counted as its subdirectories, when
[`2026-10-13-127c-redial`](2026-10-13-127c-redial/README.md) arrived with the maintainer's
151 b. Its `run.ps1` carries two of the spellings `ProcessSelection` keys on, `Get-Process`
with `-Id` and `System.Diagnostics.Process` for its starts, so it was put to the scan: a copy
of the rig under `build/`, with `observe.ps1` beside it as the positive control, run through
`NeverByImageNameTests` in a filtered run on 2026-10-13, named the control alone, by its
`GetProcessesByName`, and no file of the rig; the copy was removed after. **It adds nothing to
what the scan would flag.**

⚠️ *Added 2026-10-13, later the same day.* **Forty-four**, counted as its subdirectories, when
[`2026-10-13-restore-stall`](2026-10-13-restore-stall/README.md) arrived with the maintainer's
125 b, written before it ran. Its six code files carry none of the eight spellings
`ProcessSelection` keys on, by a search that found `GetProcessesByName` in `observe.ps1`, the
positive control, so the scan has nothing to read in it and it was not put to the scan: it reads
the members of the job objects it creates and nothing else. **It adds nothing to what the scan
would flag.** ⚠️ *Added 2026-10-13 by addition, after it ran:* seven code files since `cut.mjs`
joined them, and the same search over the seven, with the same control, found none again.

⚠️ *Added 2026-10-13, later the same day.* **Forty-five**, counted as its subdirectories, when
[`2026-10-13-blank-page`](2026-10-13-blank-page/README.md) arrived with the maintainer's
161, written before it ran. Its four code files carry none of the eight spellings
`ProcessSelection` keys on, by a search that found two lines of them in `observe.ps1`, the
positive control, so the scan has nothing to read in it and it was not put to the scan: it
reads the members of the job objects it creates, through the restore-stall rig's `RigJob.cs`,
and nothing else. **It adds nothing to what the scan would flag.** ⚠️ *Added 2026-10-13 by
addition, after it ran:* nine code files since `navigate.mjs`, `go.mjs`, `cut.mjs` and the two
scripts of `issue/` joined them, and the same search over the nine, with the same control,
found none again. What it found in the control is two of the spellings on one line, line 152,
*corrected 2026-10-13 (previously "two lines of them")*.

*Added 2026-12-21.* **Forty-six**, counted as its subdirectories, when
[`2026-12-21-codex-time-limits`](2026-12-21-codex-time-limits/README.md) arrived with the
measurement of Codex's limits on a server's start and on one tool call. It holds Python and
Markdown only, which the scan does not read, and its six scripts carry none of the eight
spellings `ProcessSelection` keys on, by a search that found two of them on line 152 of
`observe.ps1`, the positive control: it starts Codex by the path it is given, and Codex starts
the stand-ins. **It adds nothing to what the scan would flag.**

*Added 2026-12-25.* **Forty-eight**, counted as its subdirectories, when
[`2026-09-25-window-render`](2026-09-25-window-render/README.md) arrived from the scratch folder
it had stood in since 2026-09-25, and
[`2026-12-25-feed-offer`](2026-12-25-feed-offer/README.md) with the measurement of what an update
check offers. Their four code files carry none of the eight spellings `ProcessSelection` keys
on, by a search that found two of them in `observe.ps1`, the positive control, so the scan has
nothing to read in them and they were not put to the scan: the first knows its window by the
process id it started, and the second starts nothing. **They add nothing to what the scan would
flag.**

*Added 2026-12-25.* **Forty-nine**, when
[`2026-12-25-registration-overlap`](2026-12-25-registration-overlap/README.md) arrived with
the run of an install's hook beside a background's pass. It went through the real scan the
way the rigs above did, copied under `build/` with `observe.ps1` as the positive control:
the scan named `observe.ps1` and nothing of the rig, which chooses every process by its full
image path. **It adds nothing to what the scan would flag.**

*Added 2026-12-25.* **Fifty**, when
[`2026-12-25-two-revisions`](2026-12-25-two-revisions/README.md) arrived with
the measurement of what Claude Code and Codex open with and do at MCP revision `2026-07-28`. Its
two scripts are of an extension the scan reads and carry none of the spellings
`ProcessSelection` keys on, by a search that found one in `observe.ps1`, the positive control:
they start a client by the path they are given and end it by its own handle. **It adds nothing to
what the scan would flag.**

*Added 2026-12-26.* **Fifty-one**, when
[`2026-12-26-sign-in-to-first-call`](2026-12-26-sign-in-to-first-call/README.md) arrived, the
rig that times an installed BrowserAI from its sign-in task to the first answered call. It holds one Python script and its README, which the
scan does not read, and the script carries none of the eight spellings `ProcessSelection`
keys on, by a search that found two of them on line 152 of `observe.ps1`, the positive
control: it finds the background by the pid and the creation time in the background's own
record, a client's server by the server's own log line, and what an install left running by
the full path of its own folder, and it ends the background through its pipe. **It adds
nothing to what the scan would flag.**

*Added 2026-12-26.* **Fifty-three**: two more arrived with two open items of the maintainer's:
[`2026-12-25-crash-dump`](2026-12-25-crash-dump/README.md) and
[`2026-12-25-browser-parity`](2026-12-25-browser-parity/README.md). The first carries none of the
eight spellings `ProcessSelection` keys on. The second carries one, `taskkill`, in `parity.mjs`
and in `desk.py`, each call with `/PID` and the pid of a process the rig started, by a search that
found `GetProcessesByName` on line 152 of `observe.ps1`, the positive control. Both were then put
to the scan as well: a copy of their code files under `build/`, without the Python, which it does
not read, and with `observe.ps1` beside them, run through `NeverByImageNameTests` on 2026-12-26,
named `observe.ps1` and nothing else. **They add nothing to what the scan would flag.**

*Added 2026-12-26.* **Fifty-five**, when
[`2026-12-25-trace-viewer`](2026-12-25-trace-viewer/README.md) and
[`2026-12-25-replaced-tab`](2026-12-25-replaced-tab/README.md) arrived with the work on the
conversations page's trace link and on the tab a Start Menu click opens. The first holds one
Python script, which the scan does not read, and the second one `.mjs` file, which it does.
The `.mjs` file carries none of the eight spellings `ProcessSelection` keys on, by a search
that found line 152 of `observe.ps1`, the positive control: it ends the browser it started by
its own handle. In the Python script the same search found one line, which assigns a file's
name to a variable, and the script starts nothing. **They add nothing to what the scan would
flag.** *Added later that day:* `handover.mjs` and `handover.py` joined the second, and the same
search over both, with the same control, found none: the browser and every start after it are
children of the script, and the job they are in ends them.

*Added 2026-12-26.* **Fifty-six**, counted as its subdirectories, when
[`2026-12-26-low-priority`](2026-12-26-low-priority/README.md) arrived with the requirement that
BrowserAI and its browsers run at low priority. It holds four Python scripts, which the scan does
not read, and one PowerShell script, which it does. None of the five carries one of the spellings
`ProcessSelection` keys on, by a search that found them in `observe.ps1`, the positive control:
each reads only itself and the processes it started, and the scheduled tasks it makes go by a name
of its own. **It adds nothing to what the scan would flag.** *Added the same day by addition:* three
more Python scripts came into it. `end_rig.py` reads the list of the machine's processes and follows
the parents' ids down from the background it started; inside that tree, and nowhere else, it tells
Node from the browser by the program's name, to say which of them ended when. What it ends it started
itself, by handle. The other two act on the one process they start.

*Added 2026-12-28.* **Fifty-seven**, counted as its subdirectories, when
[`2026-12-28-low-disk-start`](2026-12-28-low-disk-start/README.md) arrived with the maintainer's 246 b.
It holds one Python script, which the scan does not read, and the script carries none of the spellings
`ProcessSelection` keys on, by a search that found them in `observe.ps1`, the positive control: it
acts on the one process it started, by handle. **It adds nothing to what the scan would flag.**

*Added 2026-12-28.* **Fifty-eight**, counted as its subdirectories, when
[`2026-12-28-desktop-rows`](2026-12-28-desktop-rows/README.md) arrived with the run of rows 114, 115 and
218. It carries none of the spellings `ProcessSelection` keys on, by a search that found line 152 of
`observe.ps1`, the positive control: what it ends it ends by pid, with the path of the program read
first, and it finds the processes above its own by their ids. The scan itself was not run over it.

*Added 2026-12-28.* **Fifty-nine**, counted as its subdirectories, when
[`2026-12-28-page-settings`](2026-12-28-page-settings/README.md) arrived with the maintainer's 253 a and
241 a. It holds one Python script, which the scan does not read, and one JavaScript module, which it does.
Neither carries one of the spellings `ProcessSelection` keys on, by a search that found line 152 of
`observe.ps1`, the positive control: the module ends the child it started, and the job they are in ends
the rest. The scan itself was not run over it.

*Added 2026-12-28.* **Sixty**, counted as its subdirectories, when
[`2026-12-28-step-back`](2026-12-28-step-back/README.md) arrived with the measurement of what a profile
keeps when BrowserAI goes back to an older browser. It holds eight Python scripts, which the scan does not
read, and one PowerShell script, which it does. None of the nine carries one of the spellings
`ProcessSelection` keys on, by a search that found line 152 of `observe.ps1`, the positive control: the
Python ones end what is in their own job, or a pid they started, and the PowerShell one starts and ends
nothing. The scan itself was not run over it.

*Added 2026-12-28.* **Sixty-one**, counted as its subdirectories, when
[`2026-12-28-full-disk`](2026-12-28-full-disk/README.md) arrived with the measurement of a full disk that two
hazard rows had waited for. It holds one PowerShell script, which the scan reads, and one probe in C# as text,
which it does not. Neither carries one of the spellings `ProcessSelection` keys on, by a search that found
line 152 of `observe.ps1`, the positive control. The scan itself was not run over it.

*Added 2026-12-28.* **Sixty-two**, counted as its subdirectories, when
[`2026-12-28-page-pictures`](2026-12-28-page-pictures/README.md) arrived with the pictures of the page that
the documentation shows. It holds one C# file, one PowerShell script and one JavaScript file, which the scan
reads, and one Python script, which it does not. None carries one of the spellings `ProcessSelection` keys
on, by a search that found line 152 of `observe.ps1`, the positive control: it starts and ends no process.
The scan itself was not run over it.

**Fourteen of the fifteen were false positives and the fifteenth is not.**
[`2026-09-14-firstrun/observe.ps1`](2026-09-14-firstrun/README.md) really does
call `GetProcessesByName`, over a literal watch list, which is *matching and
counting by name* -- the thing
[the rule's own remark](../../tests/BrowserAI.Tests/NeverByImageNameTests.cs)
forbids, as against the *observing* it permits. The previous sentence here said
every use was by pid or parent pid; that was true of fourteen files and false of
this one.

⚠️ **And it cannot be re-spelled pid-keyed without changing what the rig
measured.** Its watch list is `conhost`, `OpenConsole`, `WindowsTerminal`,
`node`, `chrome`, `firefox`, `headless_shell` and four install names -- it is
watching for a **console host appearing anywhere on the machine**, which is the
whole finding, and no pid or path form expresses that. Editing it to satisfy the
scan would make the record no longer the thing that was run, which this file's own
warning above forbids: *only a run re-takes a measurement, and a run gets a date.*

**So the boundary being kept here is code-we-run against records-of-what-was-run,
and it is the boundary the scan already draws** -- `RepositoryLayout.SourceAndScriptFiles`
is `src`, `tests` and `build`, and has never read `docs/`. Nothing here is built,
nothing in the suite invokes it, and a rig is not sanctioned to be re-run
unaltered. **This is not a hiding place and must not become one**, and it is now
one file wide, not seven rigs wide. *Placed here 2026-09-16, when the
scratch directory was retired; `build/probes/` existed for one commit, `bc68db0`,
and went red on exactly this.* **The move to `build/probes/` was performed and
reverted on 2026-09-17** -- thirteen rigs pass the new scan and `observe.ps1` does
not.

⚠️ **DECIDED 2026-09-17: ALL FOURTEEN STAY HERE.** *Corrected the same day
(previously "splitting the collection across two homes, or rewriting the rig, are
both decisions for whoever owns the rule rather than for the batch that improved
the scan")* -- it was put to whoever owns the rule and the answer was (a), leave
them. **The reason is that the blind spot is now one file wide instead of seven
rigs wide**, and the two alternatives each cost more than that: splitting
thirteen rigs into `build/probes/` and leaving one behind under `docs/` makes a
collection you have to look for in two places, and rewriting `observe.ps1` to be
pid-keyed falsifies the record of method for a scan's benefit, which is the thing
the warning at the top of this file forbids. **`observe.ps1` is the one true
positive and is named here so that it stays one** -- if a second rig ever trips
the scan, that is a new decision and not a precedent, and the honest move at
that point is to ask again instead of widening this paragraph.

| Probe | Re-establishes | Trips the scan |
|---|---|:-:|
| [`2026-08-18-truncation`](2026-08-18-truncation/README.md) | The client's silent per-string truncation budget | |
| [`2026-08-19-rename-under-browser`](2026-08-19-rename-under-browser/README.md) | What a running browser refuses to let you rename |  |
| [`2026-08-27-desktop-heap`](2026-08-27-desktop-heap/README.md) | The desktop-heap ceiling nothing reports |  |
| [`2026-09-14-firstrun`](2026-09-14-firstrun/README.md) | A non-silent install starting the app in a console window | yes |
| [`2026-09-14-webp-ask`](2026-09-14-webp-ask/README.md) | A WebP screenshot past 16,383 px coming back empty |  |
| [`2026-09-15-consoleprobe`](2026-09-15-consoleprobe/README.md) | A parked read on stdin that nothing wakes | |
| [`2026-09-15-corpse`](2026-09-15-corpse/README.md) | An app still alive long past logging that it is exiting |  |
| [`2026-09-15-install`](2026-09-15-install/README.md) | Installing the published release and watching it | |
| [`2026-09-16-garbage`](2026-09-16-garbage/README.md) | What old versions and old install paths leave on a machine | |
| [`2026-09-16-icon`](2026-09-16-icon/README.md) | Rendering the shipped assets, and reading the icon back out | |
| [`2026-09-16-provisioning`](2026-09-16-provisioning/README.md) | What a first-run browser download costs on the wire, on disk and on the clock | |
| [`2026-09-16-release`](2026-09-16-release/README.md) | What Setup asks before installing over an install | |
| [`2026-09-16-resume`](2026-09-16-resume/README.md) | What a resume costs and which stores survive it |  |
| [`2026-09-17-cost-ratios`](2026-09-17-cost-ratios/README.md) | Firefox against Chromium on RAM, first paint, idle CPU and profile disk |  |
| [`2026-09-17-file-paths`](2026-09-17-file-paths/README.md) | Which artifact pointers in a tool result `filePaths: "absolute"` reaches |  |
| [`2026-09-24-playwright-dashboard`](2026-09-24-playwright-dashboard/README.md) | Playwright's own dashboard over a scratch registry, and the reload that hangs its session list. ⚠️ *Corrected 2026-10-01 by addition: the rig never reloads, and a reload did not hang when it was measured on 2026-09-25. The rig's README says what it does show* | |
| [`2026-09-24-q261`](2026-09-24-q261/README.md) | Q261's refusal at the other end: a real client's re-dial, the sentence the model got, and what the notification did | |
| [`2026-09-25-dashboard-exposure`](2026-09-25-dashboard-exposure/README.md) | What Playwright's dashboard does to a browser it did not launch: listing, control, a pause left behind, a close, its port, its singleton, and the trace viewer beside it | |
| [`2026-09-25-firefox-safe-mode`](2026-09-25-firefox-safe-mode/README.md) | A headless Firefox launch stalling at 180 s when Shift is held as it starts, and the arms that rule out load, memory and CPU | |
| [`2026-10-03-client-exit`](2026-10-03-client-exit/README.md) | What Claude Code and Codex do to a stdio server when a session ends: whether it gets end of file, when it is killed, and how long it has | false positives |
| [`2026-10-03-hard-kill`](2026-10-03-hard-kill/README.md) | How old a browser's writes must be before a hard kill keeps them, and what an `@playwright/mcp` child does to its browser when its stdin ends | false positives |
| [`2026-10-03-state-across-close`](2026-10-03-state-across-close/README.md) | What a session keeps across a browser close, what the browsers' restore options bring back, and a close with no browser | |
| [`2026-10-03-debugger-tools`](2026-10-03-debugger-tools/README.md) | A pause armed from inside a session, and what each tool does to the call it parks | |
| [`2026-09-25-client-behaviour`](2026-09-25-client-behaviour/README.md) | Real clients against a stand-in for an updating server, and a Codex started on either side of an install | false positives |
| [`2026-10-03-upstream-reports`](2026-10-03-upstream-reports/README.md) | The reproductions behind the three upstream posts: Firefox safe mode at two more builds, closed shadow roots, add-mcp and `CLAUDE_CONFIG_DIR`, and the attach by name | |
| [`2026-09-25-stagehand`](2026-09-25-stagehand/README.md) | One Chrome for Testing driven by Playwright in BrowserAI's configuration and by Stagehand: snapshot tokens and time, the settle wait, launch, memory, actions and the debugging port | a false positive |
| [`2026-09-25-registrar-survey`](2026-09-25-registrar-survey/README.md) | The clients' own registration commands and three registrars against a seeded sandbox home, with a copy of every configuration file after each step | |
| [`2026-09-25-management-interface`](2026-09-25-management-interface/README.md) | Five listeners on `127.0.0.1` and what each answers by default, WebView2 and Avalonia from NativeAOT, a listener with one gate attacked from two browsers, and the provisioned Chromium as a window over a DevTools pipe | |
| [`2026-10-03-pipe-instances`](2026-10-03-pipe-instances/README.md) | How many callers one pipe created the way BrowserAI creates its pipes holds at once, past the 255 its instances are created with | |
| [`2026-10-03-durability`](2026-10-03-durability/README.md) | How soon each store of each browser reaches disk with and without every lever found, what a hard kill does to session restore, what the levers cost, and what a job's I/O counters count | a false positive |
| [`2026-10-03-coordinator-survival`](2026-10-03-coordinator-survival/README.md) | The client-exit rig with a coordinator stand-in started by a scratch logon task, a host in that coordinator's job and browsers nested below it: whether they outlive every way a client ends its server, and whether the coordinator's death ends them | false positives |
| [`2026-10-03-look`](2026-10-03-look/README.md) | A picture of a headless session taken beside an agent's call: what it takes from the agent's next answer, what it leaves in the session's folder, and what one picture costs in each family | |
| [`2026-10-04-lifetime`](2026-10-04-lifetime/README.md) | A desktop of the rig's own for a headed browser, with a window census over both desktops, row 152's headed arms run on it, and a 50,000 px page screenshotted full-page through the published server | |
| [`2026-10-04-behave`](2026-10-04-behave/README.md) | What a hidden Chromium's user agent is to a server and a page, the exact size at which a Chromium screenshot starts to repeat, and the exit code a browser leaves for each way it can end, through the published server | |
| [`2026-10-08-protocol-pin`](2026-10-08-protocol-pin/README.md) | The opening Claude Code sends since 2026-09-30, sent to a BrowserAI server by hand, and Claude Code's own logs and transcripts counted, read-only, for which opening each connection took and what came of it | |
| [`2026-10-08-input-check`](2026-10-08-input-check/README.md) | What the visible-input check costs: each read and the product's whole check in tight loops, and the shipped coalescable timer over twelve minutes beside the same timer with no tolerance, a timer that wakes for nothing and a process with no timer | |
| [`2026-10-08-built-in-tool-list`](2026-10-08-built-in-tool-list/README.md) | The payload's own child asked for its tools under five session configurations, its answer compared byte for byte with the snapshot BrowserAI compiles in, and an older snapshot as the control | |
| [`2026-10-11-reopen`](2026-10-11-reopen/README.md) | Whether a relay's standard handles can be reopened overlapped: each handle kind a stdio server can be handed, made the way its source makes it, and what Claude Code and Codex hand, read out of running relays | |
| [`2026-10-11-link-start`](2026-10-11-link-start/README.md) | What comes to the front when a folder link is clicked: a link's start that opens the folder or Windows' folder picker itself, against a stand-in for the background with and without the right to come forward, in Firefox 157.0.1 with a scratch profile | the held-out `close-probe-windows.ps1` would, a true positive |
| [`2026-10-12-usage`](2026-10-12-usage/README.md) | What a reading of BrowserAI's CPU and memory costs: headless Chromiums in jobs of their own, read the way the background reads a session's job, hot and at the shipped pace of one reading every two seconds against the same wait with no reading, and what each member's working set, private working set, shared working set and shared commit are | |
| [`2026-10-13-stack-profiler`](2026-10-13-stack-profiler/README.md) | Chrome for Testing's own stack sampling profiler and the browser it crashes: full-page captures of a 16,384 px page for the first 28 s of each launch, with BrowserAI's launch arguments and with `--disable-stack-profiler` added, each launch's thread names, and every Crashpad dump read for its fault site | |
| [`2026-10-13-127c-redial`](2026-10-13-127c-redial/README.md) | A real Claude Code starting the published relay again, the maintainer's 151 b: a stand-in background ends the first relay after its first call, and the second relay is let through when its client's record names its own list and refused once when the record names another | |
| [`2026-10-13-restore-stall`](2026-10-13-restore-stall/README.md) | A session resumed through BrowserAI after the local server of its last page ended: how often and how long its first start waits, in Firefox and in Chromium, beside a resume whose server still answers, and where a stalled start waits, read from Playwright's protocol log and Firefox's own logs in a replay of the profile it started from. Written 2026-10-13 and not yet run. ⚠️ *Added 2026-10-13 by addition:* run the same day, three measuring batches and two of replays, with [the evidence](../evidence/2026-10-13-restore-stall/README.md) | |
| [`2026-10-13-blank-page`](2026-10-13-blank-page/README.md) | A Firefox profile resumed with Playwright's blank page kept, the maintainer's 161: which tab Firefox selects, when each reopened tab is listed, whether closing the blank page leaves the reopened tabs and a context that answers, and what the next resume reopens; and the reproduction for the report to Playwright, through `playwright-core` alone, with the report's two scripts run as written, [microsoft/playwright#43341](https://github.com/microsoft/playwright/issues/43341) ([evidence](../evidence/2026-10-13-blank-page/README.md)) | |
| [`2026-12-21-codex-time-limits`](2026-12-21-codex-time-limits/README.md) | Codex's limits through `codex app-server` against stand-ins that answer late: a call held past the default limit and the cancellation that follows it, both limits raised and lowered, progress against a set limit, and a server slow to start, started twice, with a heartbeat that tells the two starts apart | |
| [`2026-09-25-window-render`](2026-09-25-window-render/README.md) | A program's window drawn on a private desktop: started there in a job, drawn with `PrintWindow`, pressed and closed by message, with every child window listed; and the 24 states of the configuration window it was written for, deleted on 2026-10-03 | |
| [`2026-12-25-feed-offer`](2026-12-25-feed-offer/README.md) | What Velopack's update check offers an installed version, one folder feed at a time, with `AllowVersionDowngrade` off and on: a newer, an equal and an older release, a pre-release above the latest one, an empty manifest and no manifest | |
| [`2026-12-25-registration-overlap`](2026-12-25-registration-overlap/README.md) | Whether an install hook's registration pass and a background's run at once: the suite's pack installed twice into one scratch folder, the first install's logon task started while the second install's hook runs, the order of the two passes in the product's own log, and which processes of the install Velopack ends after the hook | |
| [`2026-12-25-trace-viewer`](2026-12-25-trace-viewer/README.md) | Which routes Playwright's trace viewer needs, and under which name it opens a trace that is not a ZIP archive: a server of the viewer's own files and one trace folder, with every request it gets logged | |
| [`2026-12-25-two-revisions`](2026-12-25-two-revisions/README.md) | What a real Claude Code and a real Codex open a stdio server with, and what each does at MCP `2026-07-28`: a server that went away and came back, a subscription and its end, a list that says how long it may be kept, a result without its type, and twelve minutes with nothing to do, against a stand-in that writes every frame down | |
| [`2026-12-25-crash-dump`](2026-12-25-crash-dump/README.md) | What Chromium does with the minidump a crash leaves in a session's profile, the maintainer's 133 a: a session through the published server, its browser process crashed through the protocol and later its page, Crashpad's settings and database read at each step, and every network event of every process it started read by pid out of an elevated trace, with an upload to an address of its own as the control ([evidence](../evidence/2026-12-25-crash-dump/README.md)) | |
| [`2026-12-25-browser-parity`](2026-12-25-browser-parity/README.md) | What a server and a page can tell between BrowserAI's browser and the same browser started plainly, the open item on fingerprint parity: one page and three listeners on `127.0.0.1` read every channel out of each browser in turn, a session's with a window and without, a plain start, the payload's own child with one cause taken out, and row 152's arms; one command for the part that needs a screen, and a page for a browser a person opens themselves ([evidence](../evidence/2026-12-25-browser-parity/README.md)) | |
| [`2026-12-28-desktop-rows`](2026-12-28-desktop-rows/README.md) | The three re-verification rows that need a person's desktop, 114, 115 and 218, in one command of under two minutes that puts windows on the screen, sends no input and puts everything back: a console child with and without `CREATE_NO_WINDOW`, four browser starts with a window of the rig's in front, and five folder links in a copy of the installed Firefox ([evidence](../evidence/2026-12-28-desktop-rows/README.md)) | |
| [`2026-12-25-replaced-tab`](2026-12-25-replaced-tab/README.md) | Whether a browser closes a tab once the page in it calls `window.close()`, with the page left alone and with one of its links followed first: a tab an address on Chromium's own command line opened, headless, and since 2026-12-26 a tab a second start handed to a running Chromium or Firefox, with windows on a desktop nobody sees | |
| [`2026-12-26-low-priority`](2026-12-26-low-priority/README.md) | What Windows does with a process that lowers itself: which of the processor, disk and memory priorities a child inherits, what `ShellExecuteW` starts a program at, what a job's limit on the class does to a member that raises itself, to one that is there already and in a nested job, and which classes Windows takes as such a limit without a privilege, and what the Task Scheduler gives at task priorities 5 to 8; how long a session's browser takes to end at both levels, and the ask for its user agent to answer; and what Windows says of a process that was told to end ([evidence](../evidence/2026-12-26-low-priority/README.md)) | |
| [`2026-12-26-sign-in-to-first-call`](2026-12-26-sign-in-to-first-call/README.md) | An installed BrowserAI from its sign-in task to the first answered call, with the suite's own pack in scratch: what the server a client starts answers with no background at all, what a client that starts at the same moment as the background waits for its first call, its first session and its first page, and when a Codex thread's first model request goes out and whether BrowserAI's tools are in it. Run 2026-12-26, eight runs of each part: [the evidence](../evidence/2026-12-26-sign-in-to-first-call/README.md) | |
| [`2026-12-28-full-disk`](2026-12-28-full-disk/README.md) | What `browserai_destroy` does with a session whose volume has no room, and what a Velopack download and apply leave where the new version does not fit: the suite's test pack and three sessions on two small virtual disks without a drive letter ([sessions](../kb/windows/processes.md#a-session-on-a-full-volume----measured-2026-12-28), [updates](../kb/packaging/velopack.md#an-update-on-a-disk-without-room-leaves-the-old-version----measured-2026-12-28)) | |
| [`2026-12-28-low-disk-start`](2026-12-28-low-disk-start/README.md) | How soon the server a client starts answers `initialize` and `tools/list` when its program is not in memory, at Normal and at Low disk priority: a copy of its own for each start, written past the cache, and the same copy once more from memory, with the pages read from the disk, the drive's reads and the processor's load beside each ([evidence](../evidence/2026-12-28-low-disk-start/README.md)) | |
| [`2026-12-28-page-settings`](2026-12-28-page-settings/README.md) | What a page reads as its screen, its theme and its pop-ups with keys added to the config BrowserAI writes, and which of three tabs come back when the payload's own child is started again as a Pixel 7 or an iPhone 15: every arm in a job on a desktop nobody sees ([evidence](../evidence/2026-12-28-page-settings/README.md)) | |
| [`2026-12-28-step-back`](2026-12-28-step-back/README.md) | What is left of a profile when an older Chromium or Firefox opens it after a newer one, and what keeps the logins: the two browsers of 2.0.0 and of 2.1.0 started by themselves in turns, as they are and with one switch, one variable or one deleted file, on four sites of the rig's own and a desktop without a screen ([evidence](../evidence/2026-12-28-step-back/README.md)) | |
| [`2026-12-28-page-pictures`](2026-12-28-page-pictures/README.md) | The ten pictures of BrowserAI's own page that the front page and the guide show: a made-up state, the product's own composers, and a hidden Chromium that takes each page light and dark at twice its size. It measures nothing and is kept so that the pictures can be taken again when the page changes | |
