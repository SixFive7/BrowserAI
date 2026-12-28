<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 -- what Chromium does with the minidump a crash leaves in a session's profile

Establishes
[A crash's minidump stays in the profile, and nothing sends it anywhere](../../kb/chromium/profiles.md#a-crashs-minidump-stays-in-the-profile-and-nothing-sends-it-anywhere----measured-2026-12-25).
Evidence:
[`internals/evidence/2026-12-25-crash-dump/`](../../evidence/2026-12-25-crash-dump/README.md).

**Why it exists.** A Chromium that crashes writes a minidump into the session's profile
although Playwright passes `--disable-breakpad`, and whether Chromium sends it anywhere was
not checked when that was found, the maintainer's 133 a. This rig crashes a browser of its
own through the published BrowserAI, reads Crashpad's database before the crash, after it
and after the next start in the same profile, and reads every network event of every
process it started from Windows' own trace, by pid.

## What is here

| File | What it does |
|---|---|
| `run.py` | Starts the trace, runs `crash.mjs` in a kill-on-close job on a desktop nobody sees with [`desk.py`](../2026-12-25-browser-parity/desk.py), and stops the trace. With `--read` it reads that trace afterwards and writes `network.json`, every event of a process of the job while that process lived, and `connections.json`, those events added up per process and per address |
| `crash.mjs` | The arms: a hidden session through the published server, the same with a window, then the payload's own child with an upload address of the rig's own, the same with consent written into the database, and one with Chromium's net log on. **It stops with exit code 4 and crashes nothing** when the settings it reads first allow an upload |
| `trace.ps1` | Starts and stops one event trace of TCP, UDP, Winsock and name lookups, elevated |

## What keeps it off the rest of the machine

- **Nothing personal is in a dump.** Every profile is new, every page is the rig's own on
  `127.0.0.1` and blank, and nothing is typed or signed in to.
- **An address is only ever the rig's own.** The two arms that let Crashpad upload send to
  a server this script runs on `127.0.0.1`.
- **No window reaches the screen**: `desk.py` lists every window of the job on both desktops
  four times a second and ends the job at the first one on the visible desktop.
- **It ends what it started and nothing else**, through the job, and stops nothing by name.
- ⚠️ **It elevates, and the trace it takes covers the whole machine.** The `.etl` and its
  decoded form stay in the output folder, which has to be scratch; only events of the job's
  own processes are read out of it.
- ⚠️ **Whoever runs it holds the suite lock**, because it starts browsers, and it wants a copy of the
  pinned browsers under a data root of its own, so that nothing runs from the shared
  browsers root.

## Running it

From Git Bash, with Python 3.12 or later and a published BrowserAI:

```
python -I run.py --exe <publish>\BrowserAI.exe --data-root <scratch root> --scratch <scratch> \
    --out <first folder> --arms product
python -I run.py --read --out <first folder>
python -I run.py ... --out <second folder> --arms url,url-consent,named --config <first folder>\config.json
```

`<scratch root>` is under the user's profile and holds `browsers\chromium-<revision>`, copied
from a provisioned root. Each of the two takes about three minutes, most of it waiting for an
upload that would be late, and leaves a trace of 15 to 95 MB, which can go once it is read. Read each
dump of `<first folder>\dumps` with [`dumpsig.py`](../2026-10-13-stack-profiler/dumpsig.py), which names the
process it was taken of.

**Its controls.** Before anything else the script makes one connection that is answered, one
that is refused and one datagram, and a run whose trace does not hold all three says nothing
about the rest. The arm `url-consent` is the one whose dump has to arrive: a run where it does
not cannot tell a browser that sends nothing from a rig that sees nothing.
