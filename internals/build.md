<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# Build and test BrowserAI

This page takes a developer from a fresh clone to a running program, an installer and a full run of the tests.

## What you need

- 64-bit Windows 11.
- The **.NET 11 SDK**, 11.0.100 or newer.
- **Visual Studio's C++ tools**, the workload *Desktop development with C++*. The program is compiled to native code, and its last step needs Microsoft's linker. Without it the publish fails with an error that looks like a fault in a library.
- **Node.js with npm**, to put Playwright's browser server together. What ships is another copy, which the build downloads.
- **PowerShell 7** (`pwsh`) for the scripts, and **Git Bash** for the second half of the tests.
- **`vpk`**, the tool of [Velopack](https://github.com/velopack/velopack), for both test gates and for an installer. It has to be the version that `src/BrowserAI/packages.lock.json` has for `Velopack`: `dotnet tool install -g vpk --version <version>`, or `dotnet tool update -g vpk --version <version>` when you have another.
- **The Git tags.** The version comes from them, so a clone without its history builds under the wrong one.

## Build it

1. **Put together what ships beside the program**: the newest long-term release of Node, npm's `latest` of `@playwright/mcp` with the exact `playwright-core` it names, and the latest release of RegisterAI. Run this once after cloning, and again when an upstream moved. It fills the folder `payload`, which Git ignores. It also downloads one Chromium to `%LocalAppData%\BrowserAI\browsers` for the tests; `-SkipBrowser` leaves that out.

   When it finds a newer Playwright than the files in `upstream-snapshots` describe, the build in step 2 stops and shows the difference. That is a review that has not been done yet: follow [`UPSTREAM-REVIEW.md`](../UPSTREAM-REVIEW.md) before you build on it.

   ```powershell
   pwsh -File build/Build-Payload.ps1
   ```

2. **Build**:

   ```powershell
   dotnet build BrowserAI.slnx
   ```

3. **Publish the native program**, which is what most tests run against:

   ```powershell
   dotnet publish src/BrowserAI/BrowserAI.csproj -c Release -r win-x64 --self-contained
   ```

A warning is an error in every project. The versions of the packages float to the newest, and the lock files record what a build took and keep it until `dotnet restore --force-evaluate`: [the build's settings](../STACK.md#the-build-configuration) and [the policy behind it](../DECISIONS.md#versioning-policy-everything-floats-the-build-freezes-it).

A build without a tag of its own has a version like `2.0.1-alpha.0.5`. Such a build does not take updates from GitHub. Installed, it can take them from a folder that was named when it was installed.

## Run the tests

The suite starts real browsers, installs a test copy of BrowserAI under a name of its own, and uses the browsers in your own `%LocalAppData%\BrowserAI`. **Two runs at the same time on one PC disturb each other.** Read [how the suite is run](../TESTING.md#how-the-suite-is-run-detached-teed-and-the-log-polled) before the first one.

Publish first, as above, after every change under `src/`, after a new payload, and after a change to `CHANGELOG.md`, `tool-verdicts.json` or `upstream-snapshots/tools-list.json`. The tests refuse a program older than the code.

For ordinary work the gate is one full run from each shell, because Windows spells a drive letter differently in the two:

```powershell
pwsh -File build/Invoke-OrdinaryGate.ps1
```

```bash
bash build/invoke-ordinary-gate.sh
```

Start each in the background with its output in a file, as the page above describes. A run of a part of the tests is fine while you work and proves nothing: only a full run counts.

There is no build server. The whole gate is this suite on a developer's own PC, and [a release](../RELEASING.md#the-release-gate) takes three runs from each shell. No test may be skipped.

## Make an installer

`build/New-Release.ps1` publishes and packs, with `vpk`. A release has a checklist of its own, [`RELEASING.md`](../RELEASING.md). `-TestPackOnly` packs the test copy that the suite installs.

## Environment variables of the installer

The installer reads three variables, once, while it installs. They are for tests and rigs. An installed BrowserAI reads no `BROWSERAI_` variable.

| Variable | What it does |
|---|---|
| `BROWSERAI_ROOT` | Another data folder than `%LocalAppData%\BrowserAI`. The installer everybody downloads ignores it; the suite's test install takes it |
| `BROWSERAI_UPDATE_FEED` | Another place to look for updates, for a rig with a feed of its own |
| `BROWSERAI_HARNESS_HOMES` | Other settings folders for all AI apps, so that a test sets nothing up in your own. The installer everybody downloads ignores it too |

What they were given is written into the sign-in task as arguments. An app's entry has `--mcp`, and `--data-root` behind it only when the installer was given another data folder.

---

Previous: [For whoever builds BrowserAI](README.md) | Next: [The parts](parts.md) | [All of internals](README.md)
