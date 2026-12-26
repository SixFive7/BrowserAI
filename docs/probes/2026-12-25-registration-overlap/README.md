<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 -- a background started while the install hook runs

**What it re-establishes.** Whether the install hook's registration pass and a
background's can run at once: the suite's pack is installed twice into one scratch
folder, and the first install's logon task is started the moment the second install's hook
writes its first line. It shows the order of the two passes in the product's own log, and
what Velopack ends after the hook. Cited by
[the kb entry](../../../kb/packaging/velopack.md#a-background-can-start-while-the-install-hook-runs----read-and-run-2026-12-25).

**What it touches.** The machine's one install of the suite's test pack, whatever folder it
is told: the Add/Remove key `BrowserAI.app.test`, the Start Menu shortcut
`BrowserAI (suite).lnk`, a logon task of the test pack's id, an entry of the user PATH, the
toasts' activator class and the `browserai-test` link scheme. Its last step is the pack's own
uninstall, which takes all of them out, and it then lists what is left. **Run it with
`.work\installer.lock` held**, so that no suite run installs the same pack at the same time:
`build/InstallerLock.ps1 -Take -HolderPid $PID` before it and `-Release` after. Claude Code and
Codex are read and written in scratch homes under `-Work`, and `BROWSERAI_ROOT` and the
update feed point there too. It starts nothing with a window. `-Work` is left behind, about
1 MB once the install is gone: both clients' homes, the data root and the empty feed.

## Files

| File | What it does |
|---|---|
| `overlap.ps1` | Installs, installs again, starts the task inside the second hook, lists every process whose image is under the install by its path while the second Setup runs, uninstalls, and writes `events.txt`, `processes.txt`, both Setup logs and the product's log to `-Out` |

## Run it

With PowerShell 7, after `build/New-Release.ps1 -TestPackOnly`:

```powershell
pwsh -NoProfile -File overlap.ps1 `
  -Setup <repository>\Releases\test-pack\BrowserAI.test-installer.exe `
  -Work "$env:LOCALAPPDATA\BrowserAI-test-scratch\overlap" `
  -Out <a folder of your own>
```

**What to read.** In `browserai.log`, the background's line that it waits for another pass
has to stand between the hook's first line and its last, and its own pass, if there is one,
after them. In `processes.txt`, the background's last-seen time shows whether Velopack ended
it once the hook had returned. A run in which the background's first line comes after the
hook's last one says nothing: the task was started too late.
