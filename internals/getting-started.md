<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

[BrowserAI](../README.md) / [Internals](README.md)

# Build and test BrowserAI

This page takes a developer from a fresh clone to a running program, a run of the tests and an installer.

## What you need

| | What for |
|---|---|
| 64-bit Windows 11 | BrowserAI runs on Windows only |
| A folder for the clone **outside your user profile**, such as `C:\Source` | Some tests take the clone as an example of a folder that is not in the profile, and fail in one below `C:\Users\<you>` |
| The .NET 11 SDK, 11.0.100 or newer | `global.json` takes the newest one that is installed |
| Visual Studio's C++ tools, the workload *Desktop development with C++* | The program is compiled to native code, and its last step is Microsoft's linker. Without it the publish fails with an error that looks like a fault in a library |
| Node.js with npm | To put the browser server together. The Node that ships is another copy, which the build downloads |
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
   pwsh -File build/payload/Build-Payload.ps1 -FromLock
   ```

   This fills the folder `payload`, which git ignores, with the Node, the `@playwright/mcp`, the `playwright-core` and the RegisterAI that this commit records and was reviewed with. It also downloads one Chromium to `%LocalAppData%\BrowserAI\browsers` for the tests; `-SkipBrowser` leaves that out. Run it after cloning, and again when a commit brings other versions. Every working copy has a `payload` of its own.

   Without `-FromLock` the script takes the newest of each and writes their versions into `upstream/payload`. That is the first step of [taking a new version](upstream-review.md), and not of a first build.

2. **Build.**

   ```powershell
   dotnet build BrowserAI.slnx
   ```

   When the payload holds another Playwright than the files in `upstream/snapshots` describe, the build stops here and shows the difference. That comes from step 1 without `-FromLock`. Either [review the new version](upstream-review.md), or go back to that of the commit: look with `git diff upstream/payload` that nothing there is yours to keep, and then

   ```powershell
   git restore upstream/payload
   pwsh -File build/payload/Build-Payload.ps1 -FromLock
   ```

3. **Publish the native program**, which most tests run against.

   ```powershell
   dotnet publish src/BrowserAI/BrowserAI.csproj -c Release -r win-x64 --self-contained
   ```

A warning is an error in every project.

### Start what you built

Only an installed BrowserAI starts its background by itself. [Which process does what](architecture.md#the-processes) is in the architecture. For the program you published, start it yourself, with a data folder of its own:

```powershell
$program = Convert-Path src/BrowserAI/bin/Release/net11.0-windows/win-x64/publish/BrowserAI.exe
$data = "$env:LOCALAPPDATA\BrowserAI-dev"
$background = Start-Process $program "--background --data-root `"$data`"" -PassThru
Start-Process $program "--data-root `"$data`""
```

The last line opens BrowserAI's page in your browser. When a box says that BrowserAI is not running, the background was not ready yet: run that line again.

- **The data folder has to lie in your user profile**, or the background refuses to run. `.work` is therefore no place for it when the clone lies outside the profile.
- **Both starts name the same folder**, because they find each other by it. An installed BrowserAI has another one, and the two do not meet.
- **What goes wrong is in the log**, `logs` in that folder.
- To use it from an AI app, give the app this program with `--mcp --data-root <that folder>`. The page cannot do that for a program that is not installed. The first session downloads its browser into the folder.
- **To end it**, close its sessions and run `Stop-Process -Id $background.Id`. Browsers that are still open end with it, without writing what they hold.

### When to publish again

The publish writes down what it was made from, in `publish-inputs.txt` beside its folder. The tests compare the contents of those files with the tree and refuse a program that was made from others. Publish again after a change to:

- a file under `src/`, except a page (`.md`) or a `BannedSymbols.txt`;
- a build file: `Directory.Build.props`, `Directory.Packages.props`, or a `.props` or `.targets` file under `build/`;
- a file under `third-party/`, `assets/BrowserAI.ico` or `THIRD-PARTY-NOTICES.txt`;
- the payload, which changes `upstream/payload/package-lock.json` or `upstream/payload/registerai.json`. The publish stops, as the build does, when the payload and `upstream/snapshots` differ, because a program made from two that differ opens no session;
- a file that is compiled in: `CHANGELOG.md`, `tool-verdicts.json`, `upstream/snapshots/tools-list.json`.

A commit that changes none of these needs no new publish, except before a release run or a new test pack, which also ask that the program has the version of its commit.

### Versions

The version of BrowserAI comes from the git tags. A build five commits after `v2.0.0` calls itself something like `2.0.1-alpha.0.5`. Such a build does not take updates from GitHub.

The packages float: every restore may take the newest release. The lock files keep what the last one took, until you ask for newer ones:

```powershell
dotnet restore BrowserAI.slnx --force-evaluate
```

Do that after every update of the .NET SDK too, or the product and the tests end up on different versions of it. Every version is in `Directory.Packages.props`, and none of them is a number. [The decisions](decisions/updates.md) say why.

## The MCP servers of this folder

`.mcp.json` names four servers that help an AI agent here: the documentation of Microsoft, Context7, NuGet, and GitHub for reading only. Claude Code asks you before it uses them. The one for GitHub needs a token in the variable `GITHUB_MCP_TOKEN`. Without it that one does not work, and the others do.

## Run the tests

While you work, the quick check gives a first answer in 2 to 3 minutes, when the PC is not full. It compiles the tests, runs those that need nothing else, and [names the tests that your change also asks for](testing.md#while-you-work-the-quick-check). It is no gate.

```powershell
pwsh -File build/test/Invoke-QuickCheck.ps1
```

A change counts as tested after one full run from each shell. [How to run the suite](testing.md#how-to-run-the-suite) has the two commands, and why each runs apart from you. The tests start real browsers, install a copy of BrowserAI under a name of its own, and use the browsers in your own `%LocalAppData%\BrowserAI`. Two runs at the same time disturb each other.

There is no build server. This suite, on a developer's own PC, is all there is.

## Make an installer

`build/release/New-Release.ps1` publishes and packs. A release has [a checklist of its own](releasing.md). With `-TestPackOnly` it packs the copy that the tests install, and nothing else.

### What the installer reads from the environment

The hooks of the installer read three variables, once, while it installs. They exist for tests and for trying an update. An installed BrowserAI reads no variable of its own.

| Variable | What it sets |
|---|---|
| `BROWSERAI_ROOT` | Another data folder than `%LocalAppData%\BrowserAI`. The installer that users download ignores it. The test installer without it takes `%LocalAppData%\BrowserAI.app.test.data` |
| `BROWSERAI_UPDATE_FEED` | Another place to look for updates: a folder or an address. The installer that users download ignores it |
| `BROWSERAI_APP_HOMES` | Other settings folders for all AI apps, so that a test changes nothing in yours. An older test installer calls it `BROWSERAI_HARNESS_HOMES`, and that name is read too. The installer that users download ignores both |

The values are written into the sign-in task as arguments, `--data-root`, `--update-source` and a `--app-home` for each folder. An app's own entry for BrowserAI gets `--data-root` when there is another data folder.

`BROWSERAI_APP_HOMES` is a list of `NAME=full path`, with `|` between them:

```text
CLAUDE_CONFIG_DIR=C:\x\claude|CODEX_HOME=C:\x\codex|DSH_HOME=C:\x\dsh|USERPROFILE=C:\x\home|HOME=C:\x\home|APPDATA=C:\x\home\AppData\Roaming|LOCALAPPDATA=C:\x\home\AppData\Local|TEMP=C:\x\temp|TMP=C:\x\temp
```

- **Name the variable of every AI app.** RegisterAI's `describe` gives them. An app that is left out keeps its real settings, and the test copy changes those.
- **Name all six of the profile too**, `USERPROFILE` to `TMP`, because an app writes files of its own there. When one of them is missing, or a path is not a full one, the test copy sets up no app. The same goes for a test copy that got no list at all.
- In a test, `ScratchHomes` makes the folders, and `AppHomes.InstallerValue` is the list.

---

[All of internals](README.md)
