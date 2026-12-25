<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# 2026-12-25 -- what Velopack's update check offers, one feed at a time

Establishes
[What a check offers, one feed at a time](../../../kb/packaging/velopack.md#what-a-check-offers-one-feed-at-a-time----measured-2026-12-25),
and is what row 235 of [the re-verification index](../../../kb/re-verification.md) says to run.

**Why it exists.** Q308 asked why the feed would ever offer an older version. Eight runs
answered it on 2026-09-25 at Velopack 1.2.158, and their rig was not kept: only the
session's [ledger](../../ledger/README.md) had what they found. This one was written on
2026-12-25 to take the measurement again and to have something to run at the next version.

## Files

| File | What it does |
|---|---|
| `FeedOffer/Program.cs` | Eight pairs of an installed version and a feed, each with `AllowVersionDowngrade` off and on. Writes each feed as a folder under the output folder it is given, asks `UpdateManager.CheckForUpdatesAsync` through a `SimpleFileSource`, and prints the answer with Velopack's own log lines about the feed |
| `FeedOffer/FeedOffer.csproj` | Its project, on the newest Velopack |
| `Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props` | Keep the repository's own build settings out |

## What keeps it off the rest of the machine

- **Nothing is installed.** The installed application is a `TestVelopackLocator`, which is
  given an id and a version, and a packages folder under the output folder.
- **Nothing is fetched.** Every feed is a folder the program writes, the packages its
  manifests name do not exist, and nothing is downloaded or applied.
- It starts no process and looks for none.

## Running it

1. Copy this folder into an empty one and `dotnet build -c Release` in `FeedOffer`.
2. `dotnet FeedOffer.dll <an empty folder>`. The first line names the Velopack it ran on.
3. Compare the 16 lines that are not indented with the ones below.

## What it printed on 2026-12-25

At Velopack 1.2.161 (`1.2.161+92d6a1c`) and .NET 11.0.1, on Windows 11 Pro 10.0.26300, SDK
11.0.101. Three runs, identical but for the output folder's name.

```
a newer release | installed 2.0.0 | AllowVersionDowngrade=False | 2.1.0, IsDowngrade=False, deltas=0
a newer release | installed 2.0.0 | AllowVersionDowngrade=True | 2.1.0, IsDowngrade=False, deltas=0
the installed version | installed 2.0.0 | AllowVersionDowngrade=False | nothing
the installed version | installed 2.0.0 | AllowVersionDowngrade=True | nothing
an older release | installed 2.0.0 | AllowVersionDowngrade=False | nothing
an older release | installed 2.0.0 | AllowVersionDowngrade=True | 1.1.0, IsDowngrade=True, deltas=0
two older releases | installed 2.0.0 | AllowVersionDowngrade=False | nothing
two older releases | installed 2.0.0 | AllowVersionDowngrade=True | 1.1.0, IsDowngrade=True, deltas=0
an older and a newer release | installed 2.0.0 | AllowVersionDowngrade=False | 2.1.0, IsDowngrade=False, deltas=0
an older and a newer release | installed 2.0.0 | AllowVersionDowngrade=True | 2.1.0, IsDowngrade=False, deltas=0
installed pre-release above the latest | installed 2.1.0-alpha.0.5 | AllowVersionDowngrade=False | nothing
installed pre-release above the latest | installed 2.1.0-alpha.0.5 | AllowVersionDowngrade=True | 2.0.0, IsDowngrade=True, deltas=0
a manifest that lists nothing | installed 2.0.0 | AllowVersionDowngrade=False | nothing
a manifest that lists nothing | installed 2.0.0 | AllowVersionDowngrade=True | nothing
no manifest and no package | installed 2.0.0 | AllowVersionDowngrade=False | nothing
no manifest and no package | installed 2.0.0 | AllowVersionDowngrade=True | nothing
```

The older feed with the option off is the control: the same feed, the same installed version,
and no offer.
