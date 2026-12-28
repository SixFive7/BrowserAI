<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-28 -- a session and an update on a full volume

**What it re-establishes.** What `browserai_destroy` does with a session whose volume has no room left,
and what Velopack's download and apply leave behind where the new version does not fit. Cited by
[the kb entry on sessions](../../../kb/windows/processes.md#a-session-on-a-full-volume----measured-2026-12-28),
by [the one on updates](../../../kb/packaging/velopack.md#an-update-on-a-disk-without-room-leaves-the-old-version----measured-2026-12-28),
and by the hazard rows both of them close.

**What it touches.** Two virtual disks of its own, 100 MB and 1000 MB, each on an empty folder and
without a drive letter, so that no window and no notice of Windows appears. The installer is the suite's
test pack, `BrowserAI.app.test`, installed on the larger disk with the sandbox the real-installer arms
use, and removed at the end; nothing of `BrowserAI.app` is touched, and the probe reads its uninstall
key, the Start Menu and the PATH before and after to say so.

## Files

| File | What it does |
|---|---|
| `disk.ps1` | Makes the two disks, or takes them off their folders and detaches them. Needs administrator rights |
| `RealInstallerTests.FullDisk.cs.txt` | Two tests, as text, because they are a probe and no part of the suite. `ProbeDestroyOnAFullVolume` fills the smaller disk and destroys a closed session, an open one and one with an unread log. `ProbeUpdateOnAFullVolume` downloads and applies on the larger one with less and less room, halving between an amount that fails and one that is enough |

## Run it

1. Start `disk.ps1 -What make -Folder <a folder of its own under your profile>` with administrator
   rights and a hidden window, and read `disk-make.log` there: `attached True` twice.
2. Have two test packs of different versions: `build/New-Release.ps1 -TestPack`, in clones at two
   commits. Fill the folders and the two versions in at the head of the probe and put it, as `.cs`, in
   `tests/BrowserAI.Tests`.
3. Build, publish the slice, and run the two tests one after the other under the suite's lock, with
   `--treenode-filter '/*/*/RealInstallerTests/Probe*'`. They write `destroy.txt` and `update.txt`, and
   Velopack's own lines of each apply, into the folder.
4. Take the probe out of the tree, start `disk.ps1 -What end` the same way, and read `attached False`
   twice in `disk-end.log`.

**Do not apply with nothing free, unless you want what it does.** Velopack then takes the folder for one
it may not write to and starts itself again as administrator, which asks the person at the machine for
consent. That arm was run once and taken out of the probe.

**What it cannot show.** A volume that another program fills and empties while BrowserAI works; and what
BrowserAI tells a person after such an apply, because the probe starts `Update.exe` itself and with
`--norestart`, so the old version is not started again.
