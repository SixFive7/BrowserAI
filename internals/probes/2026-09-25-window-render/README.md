<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-09-25 -- drawing a program's window on a desktop nobody sees

Establishes
[A window on a desktop nobody sees is drawn in full, and a task dialog too tall for its screen scrolls its buttons away](../../kb/windows/detection.md#a-window-on-a-desktop-nobody-sees-is-drawn-in-full-and-a-task-dialog-too-tall-for-its-screen-scrolls-its-buttons-away----measured-2026-09-25).
Evidence:
[`internals/evidence/2026-09-25-window-render/`](../../evidence/2026-09-25-window-render/README.md).

**Why it exists.** Q303 asked what BrowserAI's configuration window looked like in
every state a person could meet, on a machine whose owner was working at it. The tool
starts a program on a desktop of its own, draws its window into a PNG, presses its
buttons by message and closes it, and nothing reaches the screen.

⚠️ **The window it was written for is gone**, deleted in `9a98fc2b` on 2026-10-03. `tool`
draws any program that opens a dialog, a `#32770` top-level window with no owner.
`run-states.ps1` and `synth` need that window: the first starts its published program,
the second loads its types by reflection, and neither runs against a build since that
commit.

## Files

| File | What it does |
|---|---|
| `tool/Program.cs`, `tool/Render.csproj` | The drawing tool. `run <options> -- <steps>` creates a desktop with `CreateDesktopW`, without the right to switch to it, starts the program there suspended and inside a job of its own, waits for its dialog, and takes the steps in order: `shot` draws the window with `PrintWindow`, `click` posts `TDM_CLICK_BUTTON`, `modal` draws a second dialog and cancels it, `children` lists every child window with its text, `close` posts `WM_CLOSE`. `--hang-listener` opens a loopback port that accepts and never answers |
| `run-states.ps1` | The twenty states of the published program: writes each state's client configurations and feeds under its own folder, starts the tool, and runs the program once more with `--report` |
| `synth/Program.cs`, `synth/Synth.csproj`, `synth/app.manifest` | The stand-in for the four states this machine could not make: it builds the product's own page for a client that is not installed, for a click that failed and for forty links, and shows it through the product's own dialog host |
| `Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props` | Keep the repository's own build settings out |

`Synth.csproj` names `BrowserAI.ico`, which is not stored a second time: it was
[`assets/BrowserAI.ico`](../../../assets/BrowserAI.ico), byte for byte.

## What keeps it off the rest of the machine

- **The desktop is never shown.** Its handle has no `DESKTOP_SWITCHDESKTOP`, and the
  program is started with `SW_SHOWNOACTIVATE`.
- **Every client is given scratch homes**: `CLAUDE_CONFIG_DIR`, `CODEX_HOME` and
  `BROWSERAI_ROOT` point into the rig's folder in every state. State 20 lets the real
  Codex write, into that scratch home.
- **Processes are held by a job.** The job ends what is in it when the tool closes it,
  and the tool knows its dialog by the process id it started, never by a name.
- **The folder pickers are only cancelled.** They show the names of the folders on the
  person's own Desktop, so their pictures are not in the evidence.

## Running it

**Nobody ran it when this record was written.**

1. Copy `tool` and the three `Directory.*` files into an empty folder and
   `dotnet build -c Release` in `tool`.
2. `Render.exe run --label <name> --exe <program> --cwd <folder> --log <file> -- wait sleep:1500 dpi shot:<file>.png children close:30000`,
   with `--env NAME=VALUE` and `--unset NAME` for its environment.
3. Read the log: `render desktops remaining in WinSta0: 0` is what says that nothing was
   left behind.

## How the stored copies differ from the ones that ran

The two header lines are added to `run-states.ps1` and both `Program.cs` files. The
profile path in `synth/Program.cs`, three times, is `%USERPROFILE%`, so the page it builds
would print that. Every other file is byte for byte. The digest of each changed one as it ran
is in the evidence batch's `originals.sha256`.
