<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# Build and test BrowserAI

This page takes a developer from a fresh clone to a running program, a run of the tests and an installer.

## What you need

| | What for |
|---|---|
| 64-bit Windows 11 | BrowserAI runs on Windows only |
| The .NET 11 SDK, 11.0.100 or newer | `global.json` takes the newest one that is installed |
| Visual Studio's C++ tools, the workload *Desktop development with C++* | The program is compiled to native code, and its last step is Microsoft's linker. Without it the publish fails with an error that looks like a fault in a library |
| Node.js with npm | To put Playwright's server together. The Node that ships is another copy, which the build downloads |
| PowerShell 7 (`pwsh`) and Git Bash | The build scripts, and the two halves of a test run |
| `vpk`, the tool of [Velopack](https://github.com/velopack/velopack) | Packs the installer, also the one the tests install |
| The git tags | The version of a build comes from the nearest tag. A clone without tags does not build |

`vpk` has to be the version that `src/BrowserAI/packages.lock.json` names for `Velopack`:

```powershell
dotnet tool install -g vpk --version <version>
```

Use `dotnet tool update` in its place when you have another version.

## Build the program

1. **Put together what ships beside the program.**

   ```powershell
   pwsh -File build/Build-Payload.ps1
   ```

   This fills the folder `payload`, which git ignores, with the newest long-term release of Node, npm's `latest` of `@playwright/mcp` with the exact `playwright-core` it asks for, and the newest release of RegisterAI. It also downloads one Chromium to `%LocalAppData%\BrowserAI\browsers` for the tests; `-SkipBrowser` leaves that out. Run it after cloning, and again when one of these has a new version.

2. **Build.**

   ```powershell
   dotnet build BrowserAI.slnx
   ```

   When the payload holds a newer Playwright than the files in `upstream-snapshots` describe, the build stops here and shows the difference. Then a review is due: [Taking a new version of an upstream](UPSTREAM-REVIEW.md).

3. **Publish the native program**, which most tests run against.

   ```powershell
   dotnet publish src/BrowserAI/BrowserAI.csproj -c Release -r win-x64 --self-contained
   ```

A warning is an error in every project.

### When to publish again

The tests refuse a published program that is older than what it is made from. Publish again after a change to:

- anything under `src/`;
- the payload;
- `third-party/sqlite` or `build/Sqlite.targets`;
- a file that is compiled in: `CHANGELOG.md`, `tool-verdicts.json`, `upstream-snapshots/tools-list.json`.

### Versions

The version of BrowserAI comes from the git tags. A build five commits after `v2.0.0` calls itself something like `2.0.1-alpha.0.5`. Such a build does not take updates from GitHub.

The packages float: every restore may take the newest release. The lock files keep what the last one took, until you ask for newer ones:

```powershell
dotnet restore BrowserAI.slnx --force-evaluate
```

Do that after every update of the .NET SDK too, or the product and the tests end up on different versions of it. Every version is in `Directory.Packages.props`, and none of them is a number. [Decisions](DECISIONS.md) says why.

## Run the tests

For ordinary work a change counts as tested after one full run from each shell:

```powershell
pwsh -File build/Invoke-OrdinaryGate.ps1
```

```bash
bash build/invoke-ordinary-gate.sh
```

Read [how the tests are run](TESTING.md#how-to-run-the-suite) before the first one. The tests start real browsers, install a copy of BrowserAI under a name of its own, and use the browsers in your own `%LocalAppData%\BrowserAI`. Two runs at the same time disturb each other.

There is no build server. This suite, on a developer's own PC, is all there is.

## Make an installer

`build/New-Release.ps1` publishes and packs. A release has [a checklist of its own](RELEASING.md). With `-TestPackOnly` it packs the copy that the tests install, and nothing else.

### What the installer reads from the environment

The hooks of the installer read three variables, once, while it installs. They exist for tests and for trying an update. An installed BrowserAI reads no variable of its own.

| Variable | What it sets |
|---|---|
| `BROWSERAI_ROOT` | Another data folder than `%LocalAppData%\BrowserAI`. The installer that users download ignores it |
| `BROWSERAI_UPDATE_FEED` | Another place to look for updates: a folder or an address |
| `BROWSERAI_HARNESS_HOMES` | Other settings folders for all AI apps, so that a test changes nothing in yours. The installer that users download ignores it |

The values are written into the sign-in task as arguments, `--data-root` and `--update-source`. An app's own entry for BrowserAI gets `--data-root` when there is another data folder.

---

Next: [Testing](TESTING.md) | [All of internals](README.md)
