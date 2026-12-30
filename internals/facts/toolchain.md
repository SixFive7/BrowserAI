<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# The tools the build and the suite run on

This page holds what BrowserAI relies on about the .NET SDK, NuGet, npm, the native build, SQLite, TUnit, PowerShell, git and GitHub. [The page about this folder](README.md) says how a fact is written. [How BrowserAI is built](../getting-started.md) says what to run; this page says why the build scripts and project files are written the way they are.

Nothing pins the SDK or a package, so every fact here can change on a day on which nobody here changed anything.

## MSBuild and versions

### A double hyphen in an XML comment is reported as something else

MSBuild refuses a shared props file whose comment holds two hyphens in a row. The build then says `NETSDK1207`, that ahead-of-time compilation is not supported, or `NU1015` for every package when the file is `Directory.Packages.props`. Neither names the comment.

- **Holds for:** .NET SDK 11.0.101
- **Relied on by:** the comments in `Directory.Build.props`, `Directory.Packages.props` and the project files
- **Check again:** put two hyphens in a comment of `Directory.Build.props`, and run `dotnet build` and `dotnet msbuild <project> -getProperty:TargetFramework`. Only the second names the comment, with `MSB4024`, a line and a position. This is also how to find the cause when the build says `NETSDK1207`.

### `IntermediateOutputPath` is empty in a `.targets` file imported by a project

A file written to it lands beside the project and not under `obj`, and nothing warns. `BaseIntermediateOutputPath` is set in time.

- **Holds for:** .NET SDK 11.0.101
- **Relied on by:** `build/Sqlite.targets`, `build/UpstreamSnapshots.targets`
- **Check again:** set a property to `$(IntermediateOutputPath)probe` in the imported file, outside a target, and let a target `Touch` it. The file lands beside the project.

### The SDK puts the commit behind the version

Without `IncludeSourceRevisionInInformationalVersion` set to `false`, the version reads `2.1.0+<commit>`. The updater compares the version of the program with that of the package, so it would find a difference for ever and install the same version again and again. The release script searches the finished program for a version with such an addition.

- **Holds for:** .NET SDK 11.0.101
- **Relied on by:** `Directory.Build.props`, `build/release/New-Release.ps1`, `BuildVersionTests.TheSdkIsForbiddenFromDecoratingTheVersion`, `BuildVersionTests.TheVersionIsDerivedAndCarriesNoBuildMetadata`
- **Check again:** build with the property set to `true` and read the product version of the executable.

### MinVer takes the version from the nearest tag, and 0.0.0 when it finds none

On the tag `v2.1.0` the version is `2.1.0`. Five commits later it is `2.1.1-alpha.0.5`. In a clone without tags it is `0.0.0-alpha.0.<commits>`, which the build refuses. The assembly version is only the major number, `2.0.0.0`, so nothing may read that one: BrowserAI reads the informational version.

MinVer's target exists only after a restore, so asking for the version alone needs `-restore`. Without it MSBuild says `MSB4057`, that the target `MinVer` does not exist.

- **Holds for:** MinVer 8.0.0, .NET SDK 11.0.101
- **Relied on by:** `RefuseAVersionDerivedFromNoTag` in `build/Version.targets`, `build/release/New-Release.ps1`, `BuildVersion`, `BuildVersionTests.TheBuildRefusesAVersionDerivedFromNoTag`, `BuildVersionTests.TheAssemblyVersionIsMajorOnlyWhichIsWhyNothingReadsIt`
- **Check again:** in a scratch repository, run `dotnet msbuild <project> -restore -t:MinVer -getProperty:MinVerVersion` on a tag, a few commits past it, and without a tag.

### `TreatWarningsAsErrors` is what makes a warning of the native compiler stop a publish

`ILLinkTreatWarningsAsErrors` alone does nothing: the publish prints the `IL2xxx` or `IL3xxx` warning and ends with exit code 0.

- **Holds for:** .NET SDK 10.0.400 with ILC 10.0.11. No later check is on record.
- **Relied on by:** `Directory.Build.props`, `BuildConfigurationTests.WarningsAreErrorsForEveryProject`
- **Check again:** plant a call that warns, such as `JsonArray.Add` without a cast, switch the analyzers off so that only the publish sees it, and publish with one property at a time.

## NuGet

### A floating version moves only in a restore of its own

Every package version here is a pattern such as `*`. `dotnet restore --locked-mode` alone stays green on the old version while a newer one is there. `--force-evaluate` takes the newest and writes the lock files. Both options in one command stop with `NU1512`. So there are two commands: resolve, then restore in locked mode as the check.

- **Holds for:** .NET SDK 11.0.101, NuGet 8.0.1-rc.57104
- **Relied on by:** `Directory.Packages.props`, the lock files, `BuildConfigurationTests.EveryCentrallyManagedPackageVersionFloats`
- **Check again:** make a local feed with version 1.0.0 of a package, restore a project that asks for `*`, add 1.1.0 to the feed, and run the three commands. Read the lock file after each.

### Central package management refuses a floating version unless a property allows it

Without `CentralPackageFloatingVersionsEnabled` the restore stops with `NU1011`.

- **Holds for:** .NET SDK 11.0.101
- **Relied on by:** `Directory.Packages.props`
- **Check again:** take the property out and restore.

### A new patch of the SDK moves every floating package

The SDK asks for `Microsoft.DotNet.ILCompiler` and `Microsoft.NET.ILLink.Tasks` in its own version. A lock file that recorded another version is no longer used, and a plain restore, also the one inside `dotnet publish`, then resolves the whole project again. The product moves and the suite does not, and the build of the suite stops with `CS1705`.

After an SDK update, run `dotnet restore BrowserAI.slnx --force-evaluate` and treat what moved as a new version of each package. `--locked-mode` does see it and stops with `NU1004`.

- **Holds for:** .NET SDK 11.0.101, NuGet 8.0.1-rc.57104
- **Relied on by:** the lock files of all projects
- **Check again:** after an SDK update, publish and read `git diff -- "**/packages.lock.json"` for a changed `requested` range of the two packages.

## npm

### The lock file of npm has an entry with an empty name

It is the root package. `ConvertFrom-Json` refuses such a file without `-AsHashtable`.

- **Holds for:** npm 11.19.0, PowerShell 7
- **Relied on by:** `build/payload/Build-Payload.ps1`, `build/release/Write-ReleaseManifest.ps1`
- **Check again:** pipe any `package-lock.json` through `ConvertFrom-Json` with and without the option.

### `npm ci` leaves the lock file as it is

So the payload build deletes the lock, lets `npm install` take the newest versions, and lets `npm ci` show that the new lock is enough to make the same tree.

- **Holds for:** npm 11.19.0
- **Relied on by:** `build/payload/Build-Payload.ps1`
- **Check again:** compare the bytes of the lock before and after `npm ci`.

## Analyzers

### All files named `BannedSymbols.txt` count together

`BannedApiAnalyzers` reads every additional file with that name. So the list for the whole repository, the list for the product and the list for the suite are three files, and a project gets the ones that are handed to it.

- **Holds for:** BannedApiAnalyzers 5.6.0, .NET SDK 11.0.101
- **Relied on by:** `build/BannedSymbols.txt`, `src/BrowserAI/BannedSymbols.txt`, `tests/BrowserAI.Tests/BannedSymbols.txt`
- **Check again:** plant one banned call from each of two files in one project. One build reports both with `RS0030`. If this ever changes, a list stops working and the build stays green.

### `NoWarn` is stronger than every setting that makes a warning an error

It silences a warning that `WarningsAsErrors` names, and one that `.editorconfig` sets to `error`. The only protection is a test that refuses `NoWarn` in a build file.

- **Holds for:** .NET SDK 11.0.101
- **Relied on by:** `BuildConfigurationTests.NoBuildFileSuppressesWarnings`
- **Check again:** put a statement after a `return`, which is `CS0162`, set it to an error in both ways, and add it to `NoWarn`. Rebuild with `--no-incremental`. The build is clean.

### A severity for a whole category in `.editorconfig` is ignored

That is so as soon as `AnalysisMode` is a property of the project, which it is here. A line for one rule works, so every rule that matters has a line of its own.

- **Holds for:** .NET SDK 11.0.101
- **Relied on by:** `.editorconfig`, `Directory.Build.props`
- **Check again:** set `dotnet_analyzer_diagnostic.category-Performance.severity = none` and see `CA1822` reported all the same.

### An unneeded `using` is found only when the documentation file is made

`IDE0005` runs in a build only with `GenerateDocumentationFile`. That also makes `CS1591` count, so every public member needs a comment.

- **Holds for:** .NET SDK 11.0.101 (dotnet/roslyn issue 41640)
- **Relied on by:** `Directory.Build.props`
- **Check again:** take the property out. The build stops with `EnableGenerateDocumentationFile`.

### `JsonArray.Add` needs a cast to `JsonNode`

Without the cast C# picks the generic `Add<T>`, which needs reflection. Both `dotnet build` and `dotnet publish` then stop with `IL2026` and `IL3050`.

- **Holds for:** .NET SDK 11.0.101, ILC 11.0.1
- **Relied on by:** `SessionToolSurface` and every other place that builds JSON by hand
- **Check again:** add a string to a `JsonArray` without the cast, and build.

## The native build

The published `BrowserAI.exe` is made by ILC, the ahead-of-time compiler of .NET, and Microsoft's `link.exe`. The suite's own test host is an ordinary .NET program, so a fault of the native program shows only in the tests that start the published one.

### A method that can never work does not stop a publish

ILC prints `Method '...' will always throw because: ...`, without a code or a severity, and the publish ends with exit code 0. The release script therefore reads the output of the publish and refuses that line.

The script asks for `-v:normal`. At that level the command line of the C# compiler is in the log as well, with codes such as `IL2121` in its `/nowarn` list. So a warning is matched as `warning IL....` and never by the code alone.

- **Holds for:** .NET SDK 11.0.101, ILC 11.0.1
- **Relied on by:** `build/release/New-Release.ps1`
- **Check again:** publish a small native program that uses a package whose dependency is missing, and look for the line and the exit code.

### The thread pool of Windows can end a native program

A native program does its reads and writes on the thread pool of Windows, unless `UseWindowsThreadPool` is `false`. .NET takes the record for each of them from a list that several threads share, and two threads can get the same record. When many reads and writes run at once, one of them then finds its record gone, and the process ends with a `NullReferenceException` in `Win32ThreadPoolNativeOverlapped.CompleteWithCallback`, exit code `0xC0000409`. No code of ours is in the stack. It ended the background once, while the tests had every session and browser open that BrowserAI is made for. With the property on `false`, .NET's own thread pool is used, and the native compiler leaves the other one out.

- **Holds for:** .NET 11.0.1. [dotnet/runtime#137737](https://github.com/dotnet/runtime/issues/137737) describes the race, with a program that shows it. The repair for .NET 11 is [#137937](https://github.com/dotnet/runtime/pull/137937), in the branch that 11.0.2 is made from. 11.0.1 does not have it.
- **Relied on by:** `BrowserAI.csproj`, `AppBinaryTests.ThePublishedExecutableRunsOnTheThreadPoolOfDotNet`
- **Check again:** read `AllocateNew` in `Win32ThreadPoolNativeOverlapped.cs` at the tag of the newest .NET 11. The race is there as long as it takes the first record of the free list with one `CompareExchange` on a plain pointer.

### A publish with nothing changed does not run the native compiler

MSBuild skips the target `IlcCompile`, and then the log says nothing about a method that always throws. So the release script deletes the compiler's intermediate files first, and a log counts only when it holds the lines `IlcCompile:` and `Generating native code`.

- **Holds for:** .NET SDK 10.0.400, ILC 10.0.12. The script asks for the lines at every release.
- **Relied on by:** `build/release/New-Release.ps1`, `build/release/Test-IlcFullPass.ps1`, `ReleaseScriptTests.APublishLogWithNoIlcPassIsRefusedAndOneWithAPassIsAccepted`
- **Check again:** publish twice at `-v:normal`. The second log says `Skipping target "IlcCompile"`.

### The manifest and every compiled-in file are in the executable, byte for byte

`app.manifest` gives the program long paths, no elevation and the Windows version it is made for. `CHANGELOG.md` is one unbroken run of bytes in the program, so a release run can show that the program carries the text of the release.

Long paths also need the setting `LongPathsEnabled` of Windows, which is off on a new machine. BrowserAI does not look at it.

- **Holds for:** .NET SDK 11.0.101, ILC 11.0.1 for the manifest. The release tests check the changelog at every release.
- **Relied on by:** `src/BrowserAI/app.manifest`, `AppBinaryTests`, `ReleaseCutTests.AReleaseRunGatesTheStampedTaggedCommitAndTheProgramThatShips`
- **Check again:** search the bytes of the published `BrowserAI.exe` for the bytes of the file, and once for a text that is not in it.

### `[STAThread]` has no effect on an asynchronous `Main`

The main thread is then in the multithreaded apartment, before and after the first `await`. The shell calls that open a folder or a question box need the other kind, so they run on a thread that asks for it itself. There the native program does what it is asked.

- **Holds for:** .NET SDK 11.0.101, ILC and runtime 11.0.1
- **Relied on by:** `ShellInterop.OnAShellThreadAsync`, `AppBinaryTests.ThePublishedConfigurationAppRunsInASingleThreadedApartment`
- **Check again:** print `Thread.CurrentThread.GetApartmentState()` in a small program with an asynchronous `Main` that carries the attribute. It says `MTA`.

### The linker writes the full path of the debug file into the executable

That path names a folder of the machine that built it. `/PDBALTPATH:` replaces it by the bare name.

- **Holds for:** ILC 11.0.1 with the linker of Visual Studio 18. A test checks it on every published program.
- **Relied on by:** `src/BrowserAI/BrowserAI.csproj`, `AppBinaryTests`
- **Check again:** publish without the option and search the executable for `.pdb`.

### The native build finds the C compiler, but not in a form we can use

ILC asks `vswhere` for the C++ tools of Visual Studio and keeps the folder of `link.exe` and the variable `LIB`. It does not keep `INCLUDE`, and without that `cl.exe` finds no header. So the build of SQLite asks `vswhere` the same question and calls `vcvarsall.bat` itself. A machine that can publish BrowserAI therefore already has all that SQLite needs.

- **Holds for:** ILC 11.0.1
- **Relied on by:** `build/Sqlite.targets`
- **Check again:** read `_FindVCVarsallCommand` in `Microsoft.NETCore.Native.Windows.targets` of the package `microsoft.dotnet.ilcompiler`.

### A library is linked in only when the project names it outside a target

`DirectPInvoke` and `NativeLibrary` are read before `LinkNative` runs. Named inside a target they come too late: the publish succeeds, and the program looks for an `e_sqlite3.dll` when it first needs SQLite.

- **Holds for:** ILC 11.0.1
- **Relied on by:** `build/Sqlite.targets`, `SqliteTests.ThePublishedBinaryReportsTheStaticallyLinkedSqliteVersion`
- **Check again:** the test does it at every run, on the published program.

## SQLite

### Nobody ships SQLite as a static library for Windows

So its source is in the repository, in `third-party/sqlite`, and the build compiles it into the executable. It is the only dependency that is pinned. `upstream/check.json` holds the version, the hashes and the condition under which this ends: the day that `SourceGear.sqlite3` carries an `e_sqlite3.lib` for win-x64 (SQLitePCL.raw issue 657).

- **Holds for:** SQLite 3.55.0, SourceGear.sqlite3 3.55.0
- **Relied on by:** `build/Sqlite.targets`, `upstream/check.json`, `SqliteTests.ThePinnedVersionIsTheVersionOfTheVendoredSource`
- **Check again:** list the files of the package `SourceGear.sqlite3` and look for a `.lib` under `win-x64`.

### The version and the hash of SQLite stand in a line meant for programs

The page source of sqlite.org/download.html holds `PRODUCT,<version>,<path>,<bytes>,<SHA3-256>`. The table that a person sees is made from it. The files use line feeds only, so git changes nothing in them and their hashes hold in every checkout.

- **Holds for:** SQLite 3.55.0
- **Relied on by:** the `vendored` part of `upstream/check.json`, `SqliteTests`
- **Check again:** fetch the page and search for `PRODUCT,`. Check the SHA3-256 of the archive before unpacking it.

### SQLite must be started by hand, or the program dies

It is compiled with `SQLITE_OMIT_AUTOINIT`. An open without `sqlite3_initialize` before it is then an access violation (`0xC0000005`): no result code and nothing a `catch` can see. Reading the version still works. The suite's own host cannot show this, because it loads the DLL of `SourceGear.sqlite3`, which starts itself.

- **Holds for:** SQLite 3.53.4, compiled as `build/Sqlite.targets` does it. Newer versions run with the call in place.
- **Relied on by:** `Sqlite.EnsureInitialized`, `SqliteTests.ThePublishedBinaryReportsTheStaticallyLinkedSqliteVersion`
- **Check again:** empty `Sqlite.EnsureInitialized`, publish and run the test. The program ends before it answers.

### SQLite tries a file that is refused again for about 1.4 seconds

When Windows refuses a file of a database because another program has it, SQLite tries ten times more by itself, 25 milliseconds later and then each time 25 longer. That comes before BrowserAI's own second try and is not part of the busy timeout.

- **Holds for:** SQLite 3.55.0
- **Relied on by:** `SessionTimes.RecordReopenPatience`
- **Check again:** read `SQLITE_WIN32_IOERR_RETRY` and `winRetryIoerr` in `third-party/sqlite/sqlite3.c`.

### Debug information belongs inside the object file

With `/Zi` the library names a debug file that the linker is never given, and `link.exe` warns with `LNK4099`. `/Z7` keeps the same information inside.

- **Holds for:** Visual Studio 18 (seen with SQLite 3.53.4)
- **Relied on by:** the compile options in `build/Sqlite.targets`
- **Check again:** add `/Zi`, publish and look for `LNK4099`.

## TUnit and the test host

### TUnit runs only on Microsoft.Testing.Platform

`global.json` has to name it as the runner of `dotnet test`. There is no other mode to fall back to. The built `BrowserAI.Tests.exe` runs the same tests without `dotnet test`.

- **Holds for:** TUnit 1.95.10, Microsoft.Testing.Platform 2.5.3
- **Relied on by:** `global.json`, `ForbiddenDependencyTests.NeitherFluentAssertionsNorTheTestSdkIsReferenced`
- **Check again:** take the `test` part out of `global.json` and run `dotnet test`.

### A filter can choose the wrong tests and still report success

In `--treenode-filter` the sign `|` means "or" only inside one part of the path.

| Filter | What it chooses |
|---|---|
| `/*/*/(ATests\|BTests)/*` | both classes |
| `/*/*/ATests/*\|/*/*/BTests/*` | every test there is |
| `/*/*/ATests/*\|BTests/*` | the first class only |

Quote the filter in every shell, because `|` is a pipe there. A filtered run is for work in progress and proves nothing about the rest.

- **Holds for:** TUnit 1.95.10, Microsoft.Testing.Platform 2.5.3
- **Relied on by:** every filtered run
- **Check again:** `BrowserAI.Tests.exe --list-tests --treenode-filter "<filter>"` with the three forms, and compare the counts.

### A test can read the filter that was applied, but not the command line options

TUnit does not hand out `ICommandLineOptions`. `GlobalContext.TestFilter` holds the filter that was applied, by whichever way it came. Every run writes it down, and a release run refuses one.

- **Holds for:** TUnit 1.95.10
- **Relied on by:** `SuiteFilter`, `SuiteCoverageTests.AFilteredChildRunReadsAsFilteredAndIsRefusedAsARelease`
- **Check again:** the test starts a filtered run of its own every time.

### An error in the last hook of a run ends it with exit code 10

A refusal that has to hold for a whole run is thrown from a hook marked `[After(TestSession)]`. No filter can leave a hook out, as it can leave out a test. A run that never starts a session is refused by nothing.

- **Holds for:** TUnit 1.65.0, and the test below in every full run since
- **Relied on by:** `SuiteCoverage`, `WindowWatch`, `WindowWatchTests.AChildRunThatShowsAWindowExitsTenNamesItsClassAndThisRunNeverSeesIt`
- **Check again:** run that test.

### `[NotInParallel]` without a key keeps a test apart from all others

Such tests run one at a time, after the last parallel test has ended. With a key, a test is apart only from the tests with the same key. So a test that changes something of the whole process, such as an environment variable, carries the attribute without a key.

- **Holds for:** TUnit 1.95.10
- **Relied on by:** `HouseRuleTests.EveryArmInAFileThatOverridesTheEnvironmentRunsBesideNothing`, `SaturationTests`
- **Check again:** read the start and end times in the `*.tunit-report.json` that a full run leaves in `TestResults`. No other test overlaps one without a key, and the first of them starts when the last parallel one ends.

### Many tests run at once, so a wait has to be long

TUnit runs at most twice as many tests at once as there are processors, also when a `[ParallelLimiter]` allows more. `--maximum-parallel-tests` and `TUNIT_MAX_PARALLEL_TESTS` change that number. With that many, an exchange inside one process that normally takes milliseconds can take tens of seconds. A bound of thirty seconds then fails on a busy machine and says nothing about a hang. That is why the bounds of the suite are minutes.

- **Holds for:** TUnit 1.96.0 and [its documentation](https://tunit.dev/docs/execution/parallelism); the slow exchanges with TUnit 1.65.0, on 32 processors
- **Relied on by:** `SuiteParallelism.Unbounded`, `TestDefaults`
- **Check again:** the row `test cases` of the coverage block has the highest number that ran at once. For the bounds, set those of `TestDefaults` to 30 seconds and run the suite a few times beside other work.

## PowerShell

### Its output has colour codes, also in a file

They end up inside an error message of the build. `$PSStyle.OutputRendering = 'PlainText'` switches them off, and every build script starts with it.

- **Holds for:** PowerShell 7.7.1
- **Relied on by:** the scripts in `build/`
- **Check again:** redirect the output of an error to a file and count the escape bytes.

### `Get-Command git` finds two programs

Git for Windows puts two folders with a `git.exe` on the path. Take the first; both names together are not a command.

- **Holds for:** PowerShell 7.7.1, Git for Windows 2.56.1
- **Relied on by:** `build/payload/Update-UpstreamSnapshots.ps1`
- **Check again:** `(Get-Command git -CommandType Application).Source`.

### `pwsh -File` cannot hand over a list

`-Keep a,b,c` arrives as one text, and of `-Keep a b c` only `a` arrives. A script that others start takes the form with commas and splits it itself.

- **Holds for:** PowerShell 7, on Windows 11 build 26200
- **Relied on by:** `build/release/Set-UploadAssets.ps1`, `ReleaseScriptTests`
- **Check again:** a script of one line that prints the count of a `[string[]]` parameter.

## git and Git Bash

### git changes line endings of a copy that has to stay the same

`.gitattributes` turns every text file into line feeds. The copies in `upstream/snapshots/` are compared byte for byte with what the build makes again, so they are exempt with `-text`. Without that, the first upstream file with Windows line endings would make every build fail on a difference that is not there.

- **Holds for:** Git for Windows 2.56.1
- **Relied on by:** `.gitattributes`, `build/payload/Update-UpstreamSnapshots.ps1`
- **Check again:** count the carriage returns with `tr -cd '\r' < <file> | wc -c`. `grep -c` counts every line in Git Bash, also in a file that has none.

### Git Bash turns an argument that starts with a slash into a path

`gh api /markdown` asks for `C:/Program Files/Git/markdown`. Leave the slash out: `gh api markdown`. The scripts of the release run ask `cygpath` for the exact form of a path.

- **Holds for:** Git for Windows 2.56.1
- **Relied on by:** `build/test/invoke-ordinary-gate.sh`, `build/release/invoke-release-gate.sh`
- **Check again:** `gh api /markdown` in Git Bash. `gh` names the rewritten path in its error.

## GitHub

### The text of a release holds 125,000 characters

The documentation gives no limit. The refusal does: `body is too long (maximum is 125000 characters)`. The script that writes the text of a release keeps under it and leaves details out when it has to. We never tried it ourselves, because it takes a real release.

- **Holds for:** GitHub's REST API, December 2026
- **Relied on by:** `build/release/New-ReleaseNotes.ps1`, `ChangelogTests`
- **Check again:** in a scratch repository, make a draft release with a longer text and read the answer.

### A link can mark lines of a file, and only a browser shows it

`blob/v<version>/CHANGELOG.md?plain=1#L10-L20` marks lines 10 to 20. The page does that itself after loading, and the HTML that `curl` gets holds only the first thousand lines and no mark.

- **Holds for:** github.com, September 2026
- **Relied on by:** `build/release/New-ReleaseNotes.ps1`, `ChangelogTests`
- **Check again:** open such a link in a browser and count the marked lines.

### An address without an account may read 60 times an hour

Everything behind one internet address shares those 60, so an unsigned read of the build can be refused although the build did nothing wrong. Signed in it is 5,000. `build/payload/Get-RegisterAi.ps1` signs in when `REGISTERAI_GITHUB_TOKEN` is set, and the suite sets it from `gh auth token`.

- **Holds for:** GitHub's REST API, October 2026
- **Relied on by:** `build/payload/Get-RegisterAi.ps1`, `RegisterAiPayloadTests`
- **Check again:** `curl -s https://api.github.com/rate_limit` and `gh api rate_limit`. Neither counts.

## Not known

- **Whether `npm install` moves a version while a lock is there.** The build deletes the lock first, so nothing depends on it.
- **Why `dotnet test` once found no test at all from one shell, and every test from the other, at one commit.** A run without a test writes nothing about itself, and the scripts that run the suite then say that it failed.
