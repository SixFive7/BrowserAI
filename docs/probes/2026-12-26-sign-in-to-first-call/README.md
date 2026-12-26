<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-26 -- From the sign-in task to the first answered call, and the first request of a Codex thread

**What it re-establishes.** How long a client's first call waits when an installed
BrowserAI's background starts at the same moment as the client, which is what a sign-in
that reopens an editor does; how soon the server a client starts answers the handshake
and the tool list with no background at all; and when a Codex thread's first model
request goes out, counted from the start of the BrowserAI it started, and whether
BrowserAI's tools are in it. Cited by
[the kb entry](../../../kb/playwright/provisioning-and-timings.md#from-the-sign-in-task-to-the-first-answered-call----measured-2026-12-26),
by [the re-verification index](../../../kb/re-verification.md) and by
[the hazard index](../../../HAZARDS.md#hazard-index)'s row on a Codex thread's first turn.
What the runs of 2026-12-26 wrote is
[`docs/evidence/2026-12-26-sign-in-to-first-call`](../../evidence/2026-12-26-sign-in-to-first-call/README.md).

**What it touches.** **It installs the suite's own pack, `BrowserAI.app.test`, and
takes it off again.** For as long as it runs there is an Add/Remove entry under that id, a
sign-in task named after it, the scratch install's folder on the user's `PATH`, a Start
Menu shortcut and the pack's activator class, exactly what
`RealInstallerTests` leaves for the length of an arm. It takes `.work/installer.lock`
through [`build/InstallerLock.ps1`](../../../build/InstallerLock.ps1) before the install and
lets it go after the uninstall. The install and its data root are in a folder of its own
under `%LOCALAPPDATA%\BrowserAI-test-scratch`, which it removes at the end; the client
homes, the empty update feed, the sessions and everything it records are in the output
folder. The person's own client configurations are never read or written: the installer
gets `CLAUDE_CONFIG_DIR`, `CODEX_HOME`, `BROWSERAI_ROOT` and `BROWSERAI_UPDATE_FEED`, all
four in scratch. Nothing opens a window, every browser is headless, and no request leaves
the machine for a model: Codex's model provider is a loopback endpoint of the rig.

**What it cannot do is sign in.** It runs the task through `schtasks /run`, which hands the
scheduler the same definition with nothing in place of its `$(Arg0)`, as the sign-in
trigger does. The machine is up and its disk cache is warm, so a figure from here is the
product's part of a sign-in and not a sign-in's.

## What it does

| Phase | Per run |
|---|---|
| `relay alone` | Starts the server the way the installer registered it, with no background running, and times the answers to `initialize` and `tools/list` from the creation time of the server's process |
| `cold path` | With no background running, asks the scheduler to run the task and in the same moment starts the server; greets it, calls `browserai_list`, opens a session and loads a page, each timed from the moment the task was asked for. Reads the background's creation time from its record. Then destroys the session and stops the background through its pipe |
| `codex` | `codex exec` over the home the installer registered BrowserAI in, with a scripted model: with no background, with one that is up, and with the task run in the same moment. Reads when the first request reached the model, counted from the creation time of the server Codex started, which that server's own log line carries; how many of BrowserAI's tools it offered; and, where the model calls `browserai_list`, when the request with the answer arrived |

`runs.jsonl` holds one line per run with every figure and the share of the machine's
processor time that was in use while it was taken, whatever used it; the rig cannot keep a
machine quiet, and a figure is read beside that share. A line of minimum, median and maximum
per figure stands at the end; `codex-<case>-<run>.txt` holds what each Codex wrote;
`logs` is the install's own process log. The last line before the spreads, `clearance`,
says whether the folder, the Add/Remove entry or a task was left.

## Run it

With a test pack built from the tree (`build/New-Release.ps1 -TestPackOnly`), a codex-cli
binary, the browser folder the suite's own BrowserAI provisioned and an output folder that
does not exist yet, and with no other browser rig or suite run on the machine:

```
uv run --no-project python -I docs/probes/2026-12-26-sign-in-to-first-call/measure.py <repository> <codex.exe> <chromium folder> <out> <runs>
```

Read [`build/Get-ClearanceSnapshot.ps1`](../../../build/Get-ClearanceSnapshot.ps1) before and
after, as a gate does.
