<!-- SPDX-FileCopyrightText: 2026 Jori Huisman -->
<!-- SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr -->

# The build toolchain: MSBuild, NuGet, npm, analyzers and git

**Versions in force** unless an entry says otherwise: Windows 11 Pro 26200 · .NET SDK **10.0.302** and **10.0.400**, runtime **10.0.11** · TUnit **1.65.0** · `Microsoft.Testing.Platform` **2.3.3** · npm **11.19.0** · PowerShell **7** · `Microsoft.CodeAnalysis.BannedApiAnalyzers` as resolved by the build.
Measured on [the reference machine](README.md#the-reference-machine).

Traps in the tooling that builds this kind of product and not in the product
itself. Nothing here is about processes or about browsers; it is here because
every one of these cost a build, and most of them fail quietly.

## MSBuild property evaluation

**A double hyphen in an XML comment in `Directory.Build.props` presents as
`NETSDK1207: Ahead-of-time compilation is not supported for the target
framework`.** Measured twice, 2026-08-16, SDK **10.0.302**: XML forbids `--`
inside a comment, MSBuild then cannot load the file, and the project builds
*without* it -- so `TargetFramework` is never set and the AOT check fails on a
framework nobody chose. **The two entry points disagree, and only one is
useful:** `dotnet build` reports NETSDK1207 from
`Microsoft.NET.Sdk.FrameworkReferenceResolution.targets(120,5)`, while
`dotnet msbuild <project> -getProperty:TargetFramework` reports the real cause,
`MSB4024 ... An XML comment cannot contain '--'`, with the line and column. Reach
for `-getProperty` whenever a shared props file has just been edited and the
error names something unrelated. `[FLOATS]` for the SDK version; `[STABLE]` for
the XML rule.

**`$(IntermediateOutputPath)` is empty in a `.targets` file imported from the
project body.** Measured 2026-08-16 on SDK **10.0.302** while wiring the
upstream-snapshot gate: a stamp written to `$(IntermediateOutputPath)x.stamp`
landed in the **project directory**, not in `obj\`. The property is defined by
`Microsoft.Common.CurrentVersion.targets`, which the SDK imports *after* the
project body, so a `PropertyGroup` in an imported `.targets` evaluates it to
nothing and the path degrades to a bare filename. `$(BaseIntermediateOutputPath)`
comes from `Microsoft.Common.props` at the top and is set. The failure is
quiet in the worst way: the build works, incrementality works, and the only
symptom is an untracked file that `git status --porcelain` reports -- which is
why every build-order step ends by running exactly that. Re-establish by
pointing a `Touch` task at `$(IntermediateOutputPath)` from an imported
`.targets` and looking at where the file lands. `[FLOATS]`

## NuGet: floating versions and central package management

**Floating NuGet is two restore steps, not one.** `dotnet restore
--force-evaluate` resolves the float; a second, locked-mode restore verifies it.
They are mutually exclusive in one invocation: **with a lock file present and no
`--force-evaluate`, NuGet does not re-resolve and the float is silently dead**
([NU1512](https://learn.microsoft.com/nuget/reference/errors-and-warnings/nu1512),
warned by default from the .NET 11 SDK). `git diff --exit-code --
"**/packages.lock.json"` after the resolve is then the cheapest available drift
detector. `[FLOATS]`

**Central package management refuses a floating version by default.** With
`ManagePackageVersionsCentrally` set, a `PackageVersion` of `Version="*"` fails
restore outright: *"NU1011: The following PackageVersion items cannot specify a
floating version"*. The enabling property is
`CentralPackageFloatingVersionsEnabled`, and without it the two properties the
plan named produce a `Directory.Packages.props` that reads exactly like the
float and cannot restore at all. Measured 2026-08-16 on SDK **10.0.302** while
building the skeleton. Re-establish by deleting the property and restoring.
`[FLOATS]`

### A RID-specific restore rewrites a library's lock file, whichever publish asks for it -- measured 2026-09-16

**`dotnet publish -r win-x64` adds an empty `"net10.0-windows7.0/win-x64": {}`
section to a referenced library's `packages.lock.json`**, and it does it on every
publish until that section is committed. Measured on this tree at .NET 10:
`src/BrowserAI/packages.lock.json` and `src/BrowserAI.App/packages.lock.json`
carry the section already, because both projects are published RID-specific;
`src/BrowserAI.Core/packages.lock.json` did not, because it is a library that was
never restored with a RID until the configuration app started being published
with one.

**Both publishes do it, which is the half that was got wrong first.** It was
seen after a standalone `dotnet publish` and reverted in `ac244ff` as *"a restore
artifact nobody asked for rather than a resolution anybody reviewed"*, and the
first note written about it said to route publishes through
[`build/New-Release.ps1`](../../build/New-Release.ps1). That does not avoid it:
watched at 04:05 on 2026-09-16 on a full pack run, and again at 04:33 on the
slice publish `PublishedSlice`'s own refusal prints. The two publishes differ in
where they put the binary -- `artifacts\publish-<exe stem>` against
`src\<project>\bin\` -- and not in what restore does to the lock file.

**The tree's rule is to revert it and not commit it**, and nothing enforces
that: an arm holding the file free of that section would be red for the whole
window between [the publish](../RELEASING.md#7-build-clean) and
[the run](../RELEASING.md#8-run-everything), which is a gate that cannot pass
after doing what the checklist just told it to do. **Two ways it closes and both
are the maintainer's**: accept the section as the honest resolution and commit
it, or restore in locked mode so a restore that would rewrite a lock file fails
instead of doing it quietly.

No marker of its own: this is lock-file semantics under the floating-dependency
policy, which is what [row 35](re-verification.md) already stands for -- and that
row's own re-establish procedure, *resolve and then
`git diff --exit-code -- "**/packages.lock.json"`*, is exactly the command that
sees this.

### An SDK that moves an implicit package's version re-resolves the whole lock, floats included -- measured 2026-12-21

**SDK 11.0.101 asks for `Microsoft.DotNet.ILCompiler` and `Microsoft.NET.ILLink.Tasks`
at `[11.0.1, )`, where the locks written under 11.0.100 recorded `[11.0.0, )`.** A
lock whose recorded request no longer matches its project is not used, and the next
restore of that project resolves it again from nothing, so every floating package in
it moves to the newest version as well. On 2026-12-21 a `dotnet publish` of the
unchanged `a8452e9d` did that to the product's projects:
ModelContextProtocol 2.4.0 -> 2.5.0, Microsoft.Extensions.AI.Abstractions 10.11.0 ->
11.1.0 and the Microsoft.Extensions packages 11.0.0 -> 11.0.1 arrived with the two
implicit ones. The publish does not restore the suite, so the suite's build that
followed stopped at **CS1705**: `BrowserAI` used ModelContextProtocol.Core 2.5.0 and
the suite's own lock still referenced 2.4.0. `dotnet restore BrowserAI.slnx
--force-evaluate` resolved all five locks to the same versions and the suite built
again with no warning.

**So a new SDK patch is a dependency move, and the locks it leaves behind are the
review's input**, the same as a float the daily check found. Re-establish with the
SDK that wrote the committed locks and a newer patch side by side: publish with the
newer one and read `git diff -- "**/packages.lock.json"` for a changed `requested`
range on an implicit package. `[FLOATS]` *Added 2026-12-25 @ SDK 11.0.101:* a restore with
`--locked-mode` stops at such a lock, exit 1 with NU1004, "The package reference
Microsoft.DotNet.ILCompiler version has changed from [11.0.0, ) to [11.0.1, )", so only a
plain restore moves the floats without a word. Measured on one SDK, with the older request set
by property.

## A fresh `DOTNET_CLI_HOME` writes the real user `PATH` -- measured 2026-09-25

`[FLOATS]` **Pointing `DOTNET_CLI_HOME` at a scratch folder does not keep the SDK
off the machine.** A research rig ran `dotnet package search` with it set, to
keep the SDK's state out of the user profile, and the SDK's first-use step
appended `<that folder>\.dotnet\tools` to `HKCU\Environment\Path`, the real
value every process the user starts afterwards reads. A fresh folder is a first
use, so every new one repeats it. Found by a hash of the value taken before and
after; the value was rebuilt, checked against the first hash, written back and
broadcast. Microsoft documents the step: the CLI "tries to add the default
location to the PATH environment variable on its first usage", and
`DOTNET_ADD_GLOBAL_TOOLS_TO_PATH` defaults to `true`
([troubleshooting](https://learn.microsoft.com/dotnet/core/tools/troubleshoot-usage-issues),
[environment variables](https://learn.microsoft.com/dotnet/core/tools/dotnet-environment-variables#net-sdk-and-cli-environment-variables),
read 2026-10-03). **So a rig that sets `DOTNET_CLI_HOME` sets
`DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false` with it, or leaves it unset.** The SDK
version of that day was not recorded. [Evidence](../evidence/2026-09-25-registrar-survey/README.md),
`first-pass/notes/INCIDENTS.md`.

✅ **Run again 2026-12-26 on .NET SDK 11.0.101, with nobody's `PATH` written.** A small program
pointed its own `HKEY_CURRENT_USER` at a scratch key with `RegOverridePredefKey`, proved with a
harmless value and a managed read that the redirect held, and ran the SDK inside its own process
through `hostfxr`.

| `dotnet nuget locals http-cache --list` | The scratch user's `Path` afterwards | Marker files |
|---|---|---|
| first run under a new `DOTNET_CLI_HOME` | `<home>\.dotnet\tools` appended | `11.0.101.dotnetFirstUseSentinel`, `11.0.101.toolpath.sentinel` |
| second run, the same home | unchanged | the same two |
| first run, new home, `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false` | nothing appended | the first only |

The real value's hash was the same before and after every arm. The code the SDK ships says the
same: `DotnetFirstTimeUseConfigurer.Configure` calls `AddPackageExecutablePathToUserPath` when the
switch is on and its marker file is absent, and both the marker and the folder it adds are under
`DOTNET_CLI_HOME` when that is set. **Re-establish it that way**, with the rig in
[the evidence](../evidence/2026-12-25-reverify/README.md), `row-177/`: prove the redirect
first, and hash the real `HKCU\Environment\Path` before and after. *Corrected 2026-12-26
(previously "Re-establish only as a disposable Windows user").*

## npm, for a vendored payload

**npm keys a lock file's root package on the empty string, and PowerShell's
`ConvertFrom-Json` refuses that outright.** Measured 2026-08-16 on npm **11.19.0**
and PowerShell **7**, while building the payload: `package-lock.json`
`lockfileVersion` 3 opens `"packages": { "": { ... } }`, and parsing it raises *"The
provided JSON includes a property whose name is an empty string, this is only
supported using the -AsHashTable switch."* It is a hard parse failure and not
a dropped key, so it surfaces immediately -- but only if something parses the lock
at all, and the natural first version of a payload build does not. Re-establish
by piping any npm lock through `ConvertFrom-Json` with and without
`-AsHashtable`. `[FLOATS]`

**`npm ci` does not rewrite the lock**, verified in the same run by comparing the
file byte for byte either side of the call -- which is what makes it usable as the
npm half of the two-restore pattern above: `npm install` from a **deleted** lock
and an empty `node_modules` resolves the `latest` dist-tag, `npm ci` then proves
the resulting lock reproduces that tree on its own. Deleting the lock first is
what guarantees the re-resolution. **Whether `npm install` re-resolves a dist-tag
dependency with a lock already present was not measured** -- the payload build
never gets into that state, so the question is open, not answered.
`[FLOATS]`

## Analyzers and diagnostic severity

**`BannedApiAnalyzers` merges every additional file named `BannedSymbols.txt`.**
Measured 2026-08-16 by planting one call per project: with
`build/BannedSymbols.txt` supplied to all projects from `Directory.Build.props`
and `src/BrowserAI/BannedSymbols.txt` supplied only to the product, the product
project reports **both** files' bans on the same build. That is what lets the
repository-wide rule and the product-only rules live in separate files instead of
being duplicated. Re-establish by planting a banned call and reading the RS0030
message, which quotes the entry's own text. `[FLOATS]`

### Diagnostic severity: what actually enforces a rule, and what only looks like it

All four measured 2026-08-16 on SDK **10.0.302**, by planting the failure and
rebuilding with `--no-incremental` and not by reading documentation. They
matter here because [a severity is never weakened to make code pass](../../AGENTS.md#rules-a-mechanism-enforces) and a
severity that is quietly inert is the same defect as a config key
`loadConfig` discards.

**`NoWarn` beats `WarningsAsErrors`, and it beats an `.editorconfig` severity
too.** A method holding a statement after a `return` was compiled three ways.
With `TreatWarningsAsErrors` plus `WarningsAsErrors` naming `CS0162`: **1
error**. Adding `<NoWarn>CS0162</NoWarn>`: **0 warnings, 0 errors** -- the
unreachable code compiled. Adding `dotnet_diagnostic.CS0162.severity = error`
on top of that NoWarn, and forcing a full rebuild: still **0 warnings, 0
errors**. So naming a warning in `WarningsAsErrors` does **not** protect it from
a later bulk suppression, which is what
the build order asserted and what this
measurement corrected. What naming it there does buy is survival if
`TreatWarningsAsErrors` is ever turned off -- a smaller claim, and a true one.
The protection that works has to sit outside the compiler's precedence order
entirely, and here it is a test:
`BuildConfigurationTests.NoBuildFileSuppressesWarnings` fails on any `NoWarn` or
`WarningsNotAsErrors` in a project or shared-props file. `[FLOATS]`

**Bulk `.editorconfig` analyzer configuration is ignored once `AnalysisMode` is
set as an MSBuild property.** `dotnet_analyzer_diagnostic.category-<X>.severity`
had no effect at all: set to `none` for the TUnit assertion category, the rule
kept firing at error. The **per-rule** form is honoured in the same build --
`dotnet_diagnostic.TUnitAssertions0002.severity = none` did suppress it. This is
documented behaviour and not a bug, and it is recorded as a measurement because
the failing form fails *silently*: a category line reads as protection, is
ignored, and nothing reports that. Anything in this repository's
`.editorconfig` that must actually hold is therefore written per-rule.
`[FLOATS]`

**IDE0005 will not run on build without `GenerateDocumentationFile`.** With
`EnforceCodeStyleInBuild` on and IDE0005 escalated, the build fails with a
diagnostic named `EnableGenerateDocumentationFile` telling you to set the
property ([dotnet/roslyn#41640](https://github.com/dotnet/roslyn/issues/41640)).
It is an error and not a quiet skip, which is the good outcome; the trap is
that the fix also turns on CS1591, so every publicly visible member then needs
an XML doc comment or the build is red under `TreatWarningsAsErrors`. `[FLOATS]`
*Verified 2026-11-17 @ SDK 11.0.100*: without the property a build with IDE0005 escalated
reports `EnableGenerateDocumentationFile` and IDE0005 does not run; with it IDE0005 reports
the unused `using`. #41640 is still open, with one third-party cross-reference since
2026-10-14.

## PowerShell as a build-script host

**Two PowerShell traps, both measured 2026-08-16 while making a build script's
output into a build error message.** `Get-Command 'git' -CommandType
Application` returns **two** entries on a Git-for-Windows machine --
`cmd\git.exe` and `mingw64\bin\git.exe` are both on `PATH` -- so `$git.Source`
is one string naming two executables and invoking it fails with *"The term
'C:\...\mingw64\bin\git.exe C:\...\cmd\git.exe' is not recognized"*. `Select-Object
-First 1` is required, not tidy. And **PowerShell 7 emits ANSI colour
escapes even when its output is redirected into a pipe**, which arrives in an
MSBuild `<Error>` as line noise around the diff it is supposed to be carrying;
`$PSStyle.OutputRendering = 'PlainText'` is the switch. `[MACHINE]` for the
duplicate git, `[FLOATS]` for the rendering default.

### A `[string[]]` parameter cannot be handed an array through `pwsh -File` -- measured 2026-09-23

**Measured 2026-09-23 @ PowerShell 7 on Windows 11 Pro 26200**, with a
three-line script whose whole body printed `$Keep.Count` and each element:

| Invocation | What the script received |
|---|---|
| `pwsh -NoProfile -File probe.ps1 -Keep a,b,c` | **one** element, the string `a,b,c` |
| `pwsh -NoProfile -File probe.ps1 -Keep a b c` | **one** element, `a` -- `b` and `c` are positional and silently dropped |

**`-File` passes arguments as literal strings and does no array binding at all**,
so a caller outside PowerShell -- a test host, a CI step, anything starting
`pwsh.exe` -- has **no** spelling that produces a two-element array. `-Command`
does, because it parses PowerShell syntax, but a build script run through
`-Command` is a quoting problem in every shell that calls it.

**So a script meant to be driven takes the comma form and splits it itself**, and
says so where the parameter is declared. `build/Set-UploadAssets.ps1` is this
tree's example: `$Keep | ForEach-Object { $_ -split ',' }`, a no-op when
`build/New-Release.ps1` calls it with a real array. It was found the way it
should have been: the first run of the arm driving it failed on a set that
matched nothing, and the binding was probed both ways before the fix was
written and not after.

`[STABLE]` -- a documented property of `pwsh`'s own argument handling and not
a version's behaviour. No re-verification row, for the reason
[the one exemption](re-verification.md#a-floats-entry-with-no-row-the-one-rule)
gives: a change to it makes the script's own driven test go red, which is where
it was found in the first place.

## git line-ending normalisation

**A committed byte copy and its regenerated twin are not governed by the same
line-ending rules, and `git add` is where they diverge.** Measured 2026-08-16
with `git hash-object --path`: a two-line CRLF file hashes to its **raw** bytes
under a path matched by `upstream-snapshots/** -text`, and to the **LF-converted**
form under any other path in this repository, where `* text=auto eol=lf` and
`*.json text` apply. `git add` on the second prints *"CRLF will be replaced by
LF the next time Git touches it"* and stores the converted blob. So a
regenerate-and-diff gate over committed copies of upstream files needs its
directory exempted, or the comparison is between a normalised side and an
unnormalised one -- **permanently red on a difference that is not a difference**,
whose tempting fix (normalise the generator's output too) makes an upstream
line-ending change invisible instead.

> **All four snapshots are LF today** -- `config.d.ts` and
> `playwright-core/browsers.json` as npm installs them, `cli.js --help`'s
> output, and our generated JSON -- so the exemption currently changes nothing
> and is a guard against an upstream that changes its mind. **The conversion it
> guards against is not hypothetical in this repository:** every
> `dotnet restore` prints *"in the working copy of
> `src/BrowserAI/packages.lock.json`, CRLF will be replaced by LF"*, because
> NuGet writes those files CRLF and `*.json text` normalises them on the way in.
> Nothing byte-compares a lock file, so there it is harmless. Re-establish by
> counting CR **bytes**: `tr -cd '\r' < file | wc -c`. **Not** with `grep -c
> $'\r'`, which in Git Bash reported every line of an all-LF file as a match
> and produced a confident wrong answer that survived into four documents
> before a byte count contradicted it. `[FLOATS]`

## `dotnet test` and the test host

**`dotnet test` transiently reported zero tests once, and does not reproduce.**
Observed 2026-08-16 during
the two custom transports on
SDK **10.0.302** / .NET **10.0.11**, TUnit **1.65.0**,
`Microsoft.Testing.Platform` **2.3.3**: exit **5**, *"Zero tests ran"*, in about
250 ms, with `--diagnostic` showing the host's log stopping right after
`Setting PlatformExitProcessOnUnhandledException` and a command line ending
`--server dotnettestcli --dotnet-test-pipe testingplatform.pipe.<guid>` -- the
handshake `dotnet test` alone uses.

> ⚠️ **Corrected 2026-08-16 (previously: "`dotnet test` runs zero tests against
> this suite ... It is not caused by anything in this repository, and that had to
> be proven rather than assumed. A clean `git worktree` of `b8a6553` ... reproduces
> it exactly").** It does not reproduce. Re-run the same day against the same
> machine and the same SDK: `dotnet test BrowserAI.slnx` at `e5f4684` returned
> **51 passed, exit 0**, and a fresh `git worktree --detach` of **`b8a6553`** --
> the exact commit the entry named as its proof -- returned **30 passed, exit 0**.
> The original entry's load-bearing sentence was therefore false, and so was its
> consequence that *"the evidence recorded for every build-order done-test since
> step 1 came from the executable"*: steps 1 and 2 were evidenced with
> `dotnet test` reporting 5 and then 13 passing tests.
>
> **What went wrong is worth more than the entry was.** A single failing
> observation was written up as a standing property of the toolchain, complete
> with a reproduction that had not been re-run at the moment it was cited. That
> is the same shape as the `grep -c $'\r'` error two entries above, and it is the
> failure this whole directory exists to prevent -- the difference between *"I saw
> this once"* and *"this is how it behaves"* is a second run, and it costs
> seconds.

**What to do if it recurs:** run `dotnet test`, then `BrowserAI.Tests.exe`, then
`dotnet test` again. Two disagreeing runs of the same command are a transient;
a stable disagreement between the two commands is the real thing and earns a new
entry with the versions it held under. Do not remove `{ "test": { "runner":
"Microsoft.Testing.Platform" } }` from `global.json` reaching for a fix -- it is
the documented MTP opt-in, TUnit is MTP-only, and there is no VSTest mode to
fall back to. `[MACHINE]` for the single observation; nothing here is
`[FLOATS]`, because no standing behaviour was established.

**It recurred, it is now stable, and the retraction above still stands.**
Measured 2026-08-16 during
lossless passthrough, following
the procedure the paragraph above prescribes. `dotnet test` reports *"Zero tests
ran"*, `error: 1`, exit **5**, in 177-646 ms:

| Run | Result |
|---|---|
| `dotnet test BrowserAI.slnx`, Git Bash, working tree | zero |
| the same, repeated | zero |
| the same, from PowerShell 7 | zero |
| `dotnet test tests/BrowserAI.Tests/BrowserAI.Tests.csproj` | zero |
| `dotnet test BrowserAI.slnx --list-tests` | *"Discovered 0 tests"* |
| the working tree with every step-9 change stashed, i.e. `c9d30d4` | zero |
| **a fresh `git worktree --detach` of `b8a6553`** | **zero** |
| `BrowserAI.Tests.exe` | 106 passed, exit 0 |
| `dotnet BrowserAI.Tests.dll --list-tests` | 88 found *(before the step-9 tests were written)* |

**The last three rows are the whole finding.** The same commit that returned
**30 passed** hours earlier returns zero from a clean worktree, while the same
built assembly run directly finds and runs everything. So **nothing in this
repository causes it**, and the earlier retraction was not wrong. Versions are
identical either side: SDK **10.0.302**, .NET **10.0.11**, and the committed lock
file still resolves TUnit **1.65.0** and `Microsoft.Testing.Platform` **2.3.3**,
so it is not a package float.

> ⚠️ **Corrected 2026-08-16, minutes after the table above was written
> (previously: "It recurred, it is now stable").** It is **not** stable, and the
> variable is not time. Immediately after that entry landed, the same
> `dotnet test BrowserAI.slnx` was run three times in a row from the **main
> session's** shell against the same commit: **106 passed / exit 0**,
> **`Discovered 106 tests`**, **106 passed / exit 0**.
>
> **The discriminator is which shell issues the command, not when.** Every
> zero-test observation on record -- the transient at step 5 and the seven-row
> table above at step 9 -- was made inside a **delegated agent's** shell, by two
> different delegated agents hours apart, including both times a clean worktree of
> `b8a6553` was cited. Every successful run -- 5, 13, 30, 51, 106, 106, 106 -- was
> made in the main session's shell. **Both sets of measurements are real**; what
> was wrong each time was the generalisation from one shell to the toolchain.
>
> This is worth more than the failure it describes. Twice tonight a correct
> observation became a false standing claim by being attributed to the wrong
> subject -- first to the toolchain, then to the machine, when it belongs to the
> execution context. **When a result cannot be reproduced by someone else,
> suspect the environment before the artifact**, and name the environment in the
> entry.

**What is not established**, and must not be written in without measuring: why
the delegated agent's shell differs. Candidates not yet tested include MSBuild node
reuse across many back-to-back builds, a stale build server, and concurrent
`dotnet` processes -- the delegated agents run long build sequences, the main session does
not.

**The practical consequence is small, and it should be stated so nobody
over-reacts to it.** `BrowserAI.Tests.exe` runs the whole suite in every
environment, exit code and all, so the release gate is unaffected: the suite
genuinely runs, and a red test is genuinely red. What a delegated agent must not do is
read a zero-test result as *"the suite has never run"*.

The cause is not established. `--diagnostic` shows the host launched with
`--server dotnettestcli --dotnet-test-pipe testingplatform.pipe.<guid>` and the
log ending immediately after `Setting
PlatformExitProcessOnUnhandledException` -- the same fingerprint as the transient,
which is consistent with a defect in the `dotnet test` ↔ MTP handshake and not
in discovery. **Do not write a cause into this entry without measuring
one.** [`TODO.md`](../../TODO.md) carries the investigation, and build-order
step 9's evidence came from `BrowserAI.Tests.exe`, which is stated on that step
and not left implicit. `[MACHINE]` -- it is a fact about this machine on this
date, and the identical tree behaved differently on the same day.

### Running 419 tests at once: what starves, and by how much

**At `SuiteParallelism.Unbounded` the whole failure population is bounds
expiring, not logic.** Measured 2026-08-17, twenty consecutive runs of the full
suite with the TUnit parallel limiter set to 1024 -- above the test count, so the
scheduler's semaphore never blocks. **Eleven runs of twenty went red**, and every
failure across all eleven was one of three messages:

| Message | Occurrences | The bound behind it |
|---|---|--:|
| `No frame arrived on this pipe within 30 s` | 71 | `TestDefaults.Patience`, applied per frame over an **in-process** pipe |
| `A task was canceled` | 48 | assorted 30 s `CancellationTokenSource`s, carrying no method, no elapsed time and no peer |
| `Initialization timed out` | 46 | the MCP SDK's unset 60 s `InitializationTimeout` ([kb](mcp/sdk.md#driving-the-whole-sdk-aot-passthrough-filters-and-cancellation)) |

**Not one was a logic fault.** The mechanism is thread-pool starvation and it is
arithmetic, not mystery. ***Corrected 2026-08-18*** on the *reason*, not
the conclusion: the injection rate quoted here was *"roughly **one a second**"*
while the same platform fact in
[`windows/processes.md`](windows/processes.md) says *"roughly one thread per
500 ms"* -- **two numbers a factor of two apart, for one behaviour, neither of
them measured** -- and that article goes further and **measures injection away as
the mechanism**: `ThreadPool.SetMinThreads(1024, 1024)` made the same run
*worse*, not better. The starvation is real and the fix was right; what is
**not** established is that hill-climbing injection causes it, and the surviving
explanation is the one that article does measure, plain CPU oversubscription.
Read the rate as `[UNVERIFIED]`. So 419 tests admitted at once --
several of which block a worker in `Thread.Sleep` inside a polling loop, and one
of which (`SaturationTests`) puts a hundred processes on the machine -- leave an
in-process exchange that normally costs single-digit milliseconds waiting
**tens of seconds** for a thread to run its continuation on. A thirty-second
silence between two objects in the same process stops meaning *deadlock* at that
point, which is exactly what those messages claimed it meant.

**The fix was the bounds, not the parallelism.** Re-measured 2026-08-18 with
every promptness assertion removed and every surviving bound sized so a starved
machine cannot reach it (`TestDefaults`: 5 minutes in-process, 10 minutes across
a process, 30 minutes for a real browser): **two separate streaks of 20
consecutive green runs**, 419 tests, 0 failed, 0 skipped. The limiter did not
move.

| Streak | Tree | Wall clock | Machine |
|---|---|---|---|
| first | before the lock-rename work | 66-91 s | quiet |
| final | every fix in | **72-142 s** | three other agents working on it |

**The second is the better number, and the spread is why.** The final streak ran
while other agents were building and testing on the same box -- 14 `claude`
processes, 11 `node`, Defender at 2.5 GB -- and the per-run wall clock moved by a
factor of two across it. Twenty green under a load that varies that much is a
stronger statement about the bounds than twenty green on an idle machine, because
the whole claim being made is that a busy machine cannot reach them.

> ⚠️ **The range here was once written before it was measured, and was wrong.**
> An earlier revision said *78-108 s* on the strength of a handful of runs; the
> twenty it claimed to describe were 66-91 s. Recorded instead of quietly
> overwritten, because a plausible number typed ahead of the measurement is
> indistinguishable from a measured one -- which is the failure this directory's
> first rule exists to prevent, and it happened here.

**Getting there took eight streaks and about 120 runs, and not one of the
failures along the way was a duration.** Every one was a real defect that
four-way parallelism had never surfaced: a rename refused `ERROR_ACCESS_DENIED`
on a destination the test had just released; the same delete-pending window on
the *read* side, throwing out of `SessionLock.ReadRecord` past every handler on
the path; the discovery that `MoveFileEx` leaves the destination name
transiently unbound; and a two-second retry budget that a starved process
exhausted in three attempts
([kb](windows/processes.md#files-durable-writes-and-deletes)). That is the
argument for the limiter being where it is, made by the limiter.

> **One failure in that set was not a defect and is named here, because it is
> the honest limit of this method.** A real Chromium exited with code 1 and no
> output on either stream, once, while three other agents were saturating the
> machine -- a browser that could not start, and not anything the suite
> controls. It did not recur across the 20-run streak that followed on the same
> tree. A suite that runs 419 tests at once on a shared box will occasionally
> measure the box.

**Two shapes are worth carrying off this machine.** First, *the same bound
expressed at two layers, with the tighter one winning invisibly*: a launcher that
waited 60 s under a host advertising 180 s reported a launch that failed at 60 s
as a three-minute timeout, and the SDK's unset 60 s initialization timeout is the
same defect wearing a dependency's clothes. Second, *a promptness assertion
wearing a hang detector's name*: a bound that a busy machine can reach is not
detecting a hang, and every one of them here reported something other than
"this machine is busy". `[MACHINE]` for the counts and the wall clock -- the
reference machine is 32 cores, and a smaller one will starve harder, not
differently.

### A filtered run covers less than it asked for, and reports success anyway -- measured 2026-08-24

**`--treenode-filter` treats `|` as an OR *inside one path segment*. It does not
OR whole path patterns**, and neither the platform nor the summary says so when a
filter means something other than what it looks like. Six class patterns joined
with `|` do not run six classes.

Measured 2026-08-24 on this machine -- SDK **10.0.400**, .NET **10.0.11**, TUnit
**1.65.0**, `Microsoft.Testing.Platform` **2.3.3** -- against six real classes of
this suite, whose sizes were established one at a time first:
`SessionPathTests` **4**, `LockRecordTests` **19**, `ErrorCatalogueTests` **18**,
`ArtifactRoutingTests` **29**, `ConfigRoundTripTests` **5**, `RunOptionTests`
**20**. **The right answer is 95.**

> ✅ **Re-established 2026-08-27 @ TUnit 1.65.63 -- the grammar is UNCHANGED.**
> Same SDK **10.0.400**, .NET **10.0.11** and `Microsoft.Testing.Platform`
> **2.3.3**; only TUnit moved, **1.65.0 → 1.65.63**. Every arrangement below
> behaves exactly as it did, including the decisive control. **The table's
> absolute numbers are the 2026-08-24 ones and are left as measured** -- see
> [the re-measurement](#re-measured-2026-08-27--tunit-16563) under it for what
> those same filters return today and why the totals moved for a reason that has
> nothing to do with the grammar.

| Filter handed to `--treenode-filter` | Discovered | What it actually selected |
|---|--:|---|
| `/*/*/SessionPathTests/*\|/*/*/LockRecordTests/*\|...` -- six whole patterns joined by `\|` | **601** | **the entire suite**: every test in the assembly |
| `/*/*/SessionPathTests/*\|LockRecordTests/*\|...` -- the same six, written without repeating the prefix | **4** | **the first class only** |
| `/*/*/SessionPathTests\|LockRecordTests\|.../*` -- the alternation inside the class segment | **95** | the six classes, and nothing else |
| `/*/*/(SessionPathTests\|LockRecordTests)/*` -- the same, parenthesised | 23 | the two classes named |

**So the correct syntax is one path whose class segment holds the alternation**,
`/<assembly>/<namespace>/<class>/<test>` with `*` for any segment and `|` (with
optional parentheses) *within* a segment. Every other arrangement above is
accepted silently.

**The `|`-joined form does not merely mis-select -- it stops filtering.** The
proof is a pair that individually match nothing:
`/*/*/NoSuchClassAtAll/*` discovers **0** and
`/*/*/AlsoNotAClass/*` discovers **0**, and
`/*/*/NoSuchClassAtAll/*|/*/*/AlsoNotAClass/*` discovers **601**. Two patterns
that select nothing cannot OR into everything, so the `|` is not an OR of paths
at all.

**And it is green-when-broken, which is the whole reason this is written down.**
The same two forms *executed*, minutes apart, against the same tree:

| Filter | `total` | `failed` | `succeeded` | Verdict | Exit |
|---|--:|--:|--:|---|--:|
| the `\|`-joined six, no repeated prefix | 4 | 0 | 4 | **`Passed!`** | 0 |
| the alternation inside the class segment | 95 | **2** | 93 | `Failed!` | 2 |

The first run reports a clean pass over what its author believed were six
classes. Two of the tests it claimed to cover were red at that moment. *(Those
two were `ConfigRoundTripTests` refusing a **stale published binary** -- an
environment state, not a defect in the tree; the point here is the disagreement
between two runs of the same intent, not what the failure was.)*

**How it was caught, and it was not caught by the run.** An agent ran the
`|`-joined form over six classes, read *"16 passed"*, and reported it as evidence
about all six. Nothing in that output was false -- the run genuinely passed what
it genuinely ran -- and nothing in it said the filter had not done what it looked
like. What disagreed was a **positive control on a published count**: a fragment
scan said 794 where the stamp said 785, and only that second number made anybody
re-run anything.

#### Re-measured 2026-08-27 @ TUnit 1.65.63

**The grammar did not move. Every absolute number did, and none of it is the
grammar's doing.** Re-run on the same machine at SDK **10.0.400**, .NET
**10.0.11**, `Microsoft.Testing.Platform` **2.3.3**, TUnit **1.65.63**
*(previously 1.65.0)*.

**Quote the predicate before the number: this is not the same six classes.**
`LockRecordTests` and `ArtifactRoutingTests` **no longer exist in the tree** --
`git ls-files` finds no file declaring either, and the filter naming each returns
**0** while the identical filter shape returns non-zero for the other four, which
is the positive control that says the zero is an absence and not a broken search.
So the six-class figures below are four live classes and two dead ones, and they
are *not* comparable with the 95 above.

| Filter | 2026-08-24 | 2026-08-27 | Held? |
|---|--:|--:|---|
| *(no filter -- the whole assembly)* | 601 | **640** | suite grew |
| six whole patterns joined by `\|`, prefix repeated | 601 | **640** | ✅ **still selects the entire suite** |
| the same six, prefix not repeated | 4 | **5** | ✅ **still the first class only** |
| the alternation inside the class segment | 95 | **50** | ✅ still exactly the classes named |
| the same, parenthesised (two classes) | 23 | **5** | ✅ still exactly the two named |

Class by class: `SessionPathTests` **4 → 5**, `LockRecordTests` **19 → 0
(deleted)**, `ErrorCatalogueTests` **18 → 20**, `ArtifactRoutingTests` **29 → 0
(deleted)**, `ConfigRoundTripTests` **5 → 5**, `RunOptionTests` **20 → 20**. The
sum of the six is **50**, and the in-segment alternation returns exactly 50 -- so
the arrangement that was right is still right.

**The decisive control still holds, and it is the one that proves the `|` is not
an OR of paths at all.** `/*/*/NoSuchClassAtAll/*` discovers **0**,
`/*/*/AlsoNotAClass/*` discovers **0**, and the two joined by `|` discover
**640** -- the whole assembly. Two patterns that select nothing cannot OR into
everything. Identical in shape to 2026-08-24, where the same pair produced 601.

**To re-establish**, from the repository root, with a built test assembly:

```bash
EXE=tests/BrowserAI.Tests/bin/Debug/net10.0-windows/BrowserAI.Tests.exe
for f in '/*/*/SessionPathTests/*' \
         '/*/*/ErrorCatalogueTests/*' \
         '/*/*/SessionPathTests/*|/*/*/ErrorCatalogueTests/*' \
         '/*/*/SessionPathTests|ErrorCatalogueTests/*'; do
  printf '%-52s ' "$f"
  "$EXE" --disable-logo --list-tests --treenode-filter "$f" | grep -o 'found [0-9]* test'
done
```

The first two are the parts, the third is the trap, the fourth is the answer. At
2026-08-27 that prints **5**, **20**, **640**, **25**.

⚠️ ***Corrected 2026-08-27 (previously the second class in this loop was
`LockRecordTests`).*** That class has been deleted, so the procedure as written
returned **5 · 0 · 640 · 5** -- the fourth line, which is supposed to be *the
answer*, had silently become indistinguishable from the first, and a reader
running it would have seen the trap and the answer agree. **A re-establishment
procedure that names a deleted fixture degrades into one that proves nothing**,
and nothing was going to say so: the run exits 0 and prints four numbers either
way. Whoever edits this next should re-check that both classes still exist before
trusting the output.

`--list-tests` is enough and costs a fifth of a second; nothing here needs a run.
`[FLOATS]` -- it is a property of `Microsoft.Testing.Platform`'s filter grammar
and will move when that moves.

> ⚠️ **The shell is a second, independent trap in the same character.** `|` is a
> pipeline operator in both PowerShell and Git Bash, so an **unquoted** filter is
> cut at the first `|` before the test host ever sees it. Measured the same day
> in Git Bash: the second half became a command, bash answered
> `/*/*/LockRecordTests/*: No such file or directory`, and the *first* half still
> ran -- its output going into a pipe whose reader had already failed. **Always
> quote a tree-node filter.** Two different mechanisms, one keystroke, and the
> same outcome: a run that covered less than it was asked for and said nothing.

**The rule this earns: a filtered run is a development convenience, never a
verification.** Only a full run is evidence, which is what
[the gate](../TESTING.md#continuous-integration) already requires in practice and
what [`AGENTS.md`](../../AGENTS.md) now says in the list of rules that need a person.
**It is in that list and not the mechanised one, and honestly so.** A
filtered run is a correct run: every number it prints is true of what it ran.
What is false is the sentence somebody writes underneath it, and no test can read
that sentence. A mechanism that refused filtered runs would forbid the iteration
loop this rule explicitly permits; one that merely flagged them would fire on
every legitimate use and be tuned out within a day.

⚠️ **Corrected 2026-08-24** *(previously "The nearest thing to a mechanism here
is the one that actually caught it -- a published count re-scanned by
`RecordedCountTests` -- and that works by disagreeing about something else
entirely.")*. **The run now states the premise**, which is the half a mechanism
can hold: `SuiteEnvironment.Summary()` carries a **`filter`** row reading
`FULL RUN`, `FILTERED` (with the filter quoted), `UNREAD` or `DISAGREED`, and
`BROWSERAI_RELEASE_RUN=1` turns `FILTERED` and `UNREAD` into failing tests. The
prose rule is unmoved and stays in the list that needs a person, because what is
mechanised is the **premise** and not the sentence written under it -- see
[Testing](../TESTING.md#the-run-says-whether-it-was-filtered-and-a-release-may-not-be).

#### A filter reaches the test host's own command line under `dotnet test` -- measured 2026-08-24

**And reading it from there would still be the wrong instrument.** Measured
2026-08-24 on this machine -- SDK **10.0.400**, TUnit **1.65.0**,
`Microsoft.Testing.Platform` **2.3.3** -- by running
`dotnet test <solution> --treenode-filter '/*/*/SuiteCoverageTests/ARunThatWasFilteredIsNeverARelease'`
and having the selected test print its own `Environment.GetCommandLineArgs()`:

```text
BrowserAI.Tests.dll --treenode-filter /*/*/SuiteCoverageTests/ARunThatWasFilteredIsNeverARelease
                    --server dotnettestcli --dotnet-test-pipe testingplatform.pipe.<guid>
```

So `dotnet test` **forwards the filter to the test host as an argument** and not
by delivering it over the channel it also opens. That answers the question the
`filter` row was designed around and does not change the design, for two reasons
that are visible in that same line. **`--server dotnettestcli` and
`--dotnet-test-pipe` say a channel exists**, and an IDE's uid-list selection
travels a route that has not been measured here at all; and a filter that arrives
as `TestNodeUidListFilter` and not `TreeNodeFilter` is a filter either way.
Reading `GlobalContext.TestFilter` is what the framework **applied**, so it covers
every route by construction, and it is what `SuiteFilter` reads.

⚠️ **`ICommandLineOptions` is unreachable from a test, and that is what forced
the choice.** Established the same day by decompiling the resolved packages, not
by assuming: the platform hands `ICommandLineOptions` to TUnit's
`TUnitServiceProvider`, which is `internal`, keeps it in a plain property, and
never registers it in the `_services` dictionary its own `GetService` reads -- so
the one public seam that surfaces an `IServiceProvider` to user code,
`DataSourceContext.ServiceProvider` (reachable only from a data-source
attribute), answers `null` for it. `TestContext` takes an `IServiceProvider` in
its constructor and exposes no property for it. To re-establish: `ilspycmd -p`
over `TUnit.Engine.dll` and `TUnit.Core.dll` from
`~/.nuget/packages/tunit.{engine,core}/<v>/lib/net9.0/`, then read
`TUnitServiceProvider`'s constructor and `GetService`. The parent entry's own floats marker
covers this too and row 117 covers both halves: it is the same fact family with
the same trigger, an MTP or TUnit bump.

### A keyless `[NotInParallel]` arm runs after every parallel arm, and beside none of them -- measured 2026-10-12

**TUnit runs the arms that carry a keyless `[NotInParallel]` in a phase of their own,
after the last arm that runs in parallel has ended, one at a time.** Read from the TUnit
report of a full run of this suite, 1,360 arms, at `8cdb3ee4` on 2026-10-12 (TUnit
1.73.19, .NET 10.0.12, SDK 10.0.401, Windows 10.0.26300): the 41 arms that no other arm
overlapped were the keyless ones, `InheritedEnvironmentTests` 5, `RealInstallerTests` 10,
`RegistrationTests` 24, `SaturationTests` 1 and `StraySweepTests` 1. The last arm that
overlapped another ended at **+334.0 s** of the run, the first of the 41 started at
**+334.0 s**, and no arm that overlapped another started after it; the 41 then took the
run to +758.4 s. `[FLOATS]`

**What the screenshot limit's real Chromium arm did in that same run**, before it carried
the attribute: +13.6 s to +40.3 s, 26.7 s, overlapped by 535 other arms. The maintainer's
94 c gave it the keyless attribute on 2026-10-12, which moves it into the second phase,
where its whole time alone is added to the run's critical path. **The first run with the
attribute**, a filtered one of 281 arms the same day, ran it from +66.5 s to +70.5 s, 4.0 s,
overlapped by none, starting the moment the last arm that overlapped another ended and as
the only arm of the run that no other overlapped. ⚠️ *Added 2026-10-13 by addition:* the
maintainer's 132 b took the attribute off that arm again, so it runs among the others in the
first phase; what TUnit does with a keyless arm is unchanged.

**To re-establish it**, run the suite and read the report TUnit writes beside it,
`TestResults\BrowserAI.Tests-windows-net10.0.tunit-report.json`: every arm under
`groups[].tests[]` carries a `startTime` and an `endTime`. An arm overlaps another when
each starts before the other ends; the property holds while every arm no other arm
overlaps is keyless, while those arms all start at or after the moment the last
overlapping arm ends, and while a keyless arm added to the tree joins them.

## What a NativeAOT publish emits

**NativeAOT embeds `ApplicationManifest` into the published binary.** Verified by
reading the bytes of a `PublishAot` win-x64 publish: `longPathAware`,
`asInvoker` and the Windows 10/11 `supportedOS` GUID are all present in
`BrowserAI.exe`. This is not inherited from an apphost -- the publish output is
the native exe, a `.pdb` and the XML doc file, with no managed `.dll` beside it.
It matters because the long-path guarantee is otherwise unfalsifiable: session
directories are caller-chosen and unbounded, and a manifest that silently failed
to embed would present as a path failure deep inside a browser profile tree.
`[FLOATS]`

⚠️ **The manifest is only half of what Windows requires, and the other half was
asserted nowhere in this repository until 2026-08-19.** `longPathAware` in the
manifest is necessary and **not sufficient**: Win32 honours it only when
`HKLM\SYSTEM\CurrentControlSet\Control\FileSystem\LongPathsEnabled` is also
`1`, which is a **machine setting an administrator sets and a default install
leaves at `0`**. So every long-path measurement recorded anywhere here is
conditional on a value nobody had written down. Read 2026-08-19 on the reference
machine, Windows 10.0.26200: **`LongPathsEnabled` = `1` (`REG_DWORD`)**. `[MACHINE]`,
and the most consequential `[MACHINE]` stamp in this file -- a reader reproducing
any long-path behaviour on a machine where it is `0` will get the opposite answer
from a correctly-built binary. **What this does not tell you** is what BrowserAI
does on such a machine: nothing here has run against `LongPathsEnabled = 0`, and
the product makes no check and produces no diagnostic that would name it.
Re-establish with `Get-ItemProperty HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem
-Name LongPathsEnabled`.

### `[STAThread]` is honoured under NativeAOT -- measured 2026-09-16

**`Main` really does run in a single-threaded apartment in a `PublishAot`
binary.** It had been assumed since the configuration app was written and was
never measured, and two things depend on it with **no diagnostic if it is
wrong**: `SHBrowseForFolderW`'s `BIF_NEWDIALOGSTYLE` falls back to the pre-Vista
dialog on a thread that is not in an STA -- silently, no error, a different window
-- and the version 6 common controls a task dialog is made of expect one.
*Corrected 2026-10-03 by addition: neither rests on `Main` now. The task dialog
is deleted with the configuration window, and the folder picker runs on a thread
of its own that asks for the apartment itself, which
`HouseRuleTests.EveryFolderPickerRunsOnAThreadThatAsksForASingleThreadedApartment`
holds. Explorer is still opened on the coordinator's own thread, which is
`Main`'s.* *Added 2026-12-25 by addition: the folder picker, its thread and that arm are deleted
with the setup in one project, [235](../DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25).* *Corrected 2026-10-11 by addition: `Main` is asynchronous since the
maintainer's decision 54, and `[STAThread]` on an asynchronous `Main` puts its thread
in no single-threaded apartment ([measured that day](#stathread-on-an-asynchronous-main-leaves-its-thread-in-the-multithreaded-apartment----measured-2026-10-11)),
so Explorer is opened on a thread made for it that asks for one, and the report's
`apartment` field below is read on such a thread since that day. The measurement
below is of `Main`'s thread and is left as measured.*

Measured by running the published `BrowserAI.exe --report <path>` and reading the
field it writes: **`"apartment": "STA"`**, at
`Thread.CurrentThread.GetApartmentState()`, schema 2, on .NET 10 / ILC 10.0.12,
Windows 10.0.26200. `[FLOATS]`

**The suite's own host cannot answer this**, which is why the field exists at
all: `dotnet test` runs an ordinary CoreCLR process whose apartment says nothing
about what ILC did with the attribute.
`AppBinaryTests.ThePublishedConfigurationAppRunsInASingleThreadedApartment`
*(`TaskDialogLayoutTests` until 2026-10-03, when the window was deleted)* runs the
published binary and asserts it, so the answer is re-established on
every release gate and not on a day somebody remembered to look.

Re-establish it by hand with
`src\BrowserAI.App\bin\Release\net10.0-windows\win-x64\publish\BrowserAI.exe --report out.json`
and reading `apartment`.

### `[STAThread]` on an asynchronous `Main` leaves its thread in the multithreaded apartment -- measured 2026-10-11

**The attribute takes effect on a synchronous entry point only.** A console program
of eleven lines, `[STAThread]` on `private static async Task<int> Main()`, printing
`Thread.CurrentThread.GetApartmentState()` and the managed thread id before and after
its first `await Task.Yield()`, read **MTA and MTA** both ways it was run: on thread 1
then thread 2 published with NativeAOT (ILC 10.0.12), and on thread 2 then thread 4
under CoreCLR (`dotnet run -c Release`, runtime 10.0.12), SDK 10.0.401, Windows
10.0.26300. `[FLOATS]`

**Microsoft's own page on single-threaded apartments shows that program as the
correct one**, *"[STAThread] static async Task Main() ... continuation resumes on STA
via SynchronizationContext"* (learn.microsoft.com, windows/win32/com/single-threaded-apartments,
read 2026-10-11), and on .NET 10 the thread is not in an STA before the first await,
and a console program has no `SynchronizationContext` to bring a continuation back to
it. **What BrowserAI does about it**: the maintainer's decision 54 made the one
executable's `Main` asynchronous that day, so every call that needs a single-threaded
apartment runs on a thread made for it that asks for one before it starts
(`Interop/ShellInterop.OnAShellThreadAsync` for Explorer and the browser,
the folder picker's own thread, and the question box's in `Interop/UserPrompt`), and
the status report's `apartment` field is read on such a thread, so
`AppBinaryTests.ThePublishedConfigurationAppRunsInASingleThreadedApartment` still asks
the published binary the question that matters.

**To re-establish it**, run this both ways, `dotnet run -c Release` and
`dotnet publish -c Release -r win-x64 -p:PublishAot=true` then the published
executable; both lines read `MTA` while it holds:

```csharp
internal static class Program
{
    [STAThread]
    private static async Task<int> Main()
    {
        Console.WriteLine("before await: " + Thread.CurrentThread.GetApartmentState() + " thread " + Environment.CurrentManagedThreadId);
        await Task.Yield();
        Console.WriteLine("after await: " + Thread.CurrentThread.GetApartmentState() + " thread " + Environment.CurrentManagedThreadId);
        return 0;
    }
}
```

### The embedded manifest is readable out of the built file -- measured 2026-09-16

**`RT_MANIFEST` at `CREATEPROCESS_MANIFEST_RESOURCE_ID` (1) carries the whole of
`app.manifest`**, and it can be read back out of the binary with
`LoadLibraryExW(LOAD_LIBRARY_AS_IMAGE_RESOURCE | LOAD_LIBRARY_AS_DATAFILE_EXCLUSIVE)`
plus `FindResourceW(1, RT_MANIFEST)` -- no relocation, no entry point, no imports
resolved. `EmbeddedManifest` in the test harness is that reader, and
`TaskDialogLayoutTests.TheAppsEmbeddedManifestDeclaresCommonControlsLongPathsAndPerMonitorV2`
is what now holds the **`Microsoft.Windows.Common-Controls` 6.0.0.0**
dependency -- the one whose absence makes `TaskDialogIndirect` fail at run time
with no compile-time signal, presenting as *the app starts and nothing happens* --
along with `longPathAware`, `PerMonitorV2` and `asInvoker`. *Corrected 2026-10-03
by addition: the class is `AppBinaryTests` since the window was deleted, and with
`TaskDialogIndirect` gone the dependency stays for the folder picker, which draws
its controls with visual styles only from version 6; `app.manifest` says so in
place.* *Added 2026-12-25 by addition: the folder picker is deleted, [235](../DECISIONS.md#the-setup-in-one-project-removed-decided-2026-12-25), and the dependency
stays for the message boxes of `Interop/UserPrompt.cs`; what they look like without it was not
measured.*

**The control is the server**, which carries a manifest of its own and declares no
common controls: a reader that had stopped finding resources reports every
property absent, which is indistinguishable from a binary that declares none.

### A resource the build compiles in is one run of its bytes in the published binary -- measured 2026-10-13

**`CHANGELOG.md`, which the dashboard's What is new page reads, sits in the
published `BrowserAI.exe` exactly as the file holds it**: one contiguous run of its
UTF-8 bytes, which a byte search over the file finds with no reading of the image's
layout. Measured 2026-10-13 on two NativeAOT publishes of one tree, built as
`1.1.1-alpha.0.430` with ILC 10.0.12 on Windows 10.0.26300: the slice under
`src\BrowserAI\bin\Release\net10.0-windows\win-x64\publish\` and the release publish
in `artifacts\publish-release\`, each 27,573,760 bytes, carried all 439,086 bytes of
the changelog at offset 13,841,819, and a string no binary holds was not found in
either, which is the control that the search can come back empty. `EmbeddedResource`
hands the same resource out at run time as one span of the mapped image, which is
the same fact read from the other side.

**Why it is written down**: since the maintainer's 103 e,
`ReleaseCutTests.AReleaseRunGatesTheStampedTaggedCommitAndTheProgramThatShips` holds
every release run to it on both published binaries, so the six runs of a cut check
that the program that ships carries the stamped changelog. A toolchain that stopped
storing a resource this way would turn that arm red at the next cut, and would not
pass it, which is why this entry carries no floats marker: the arm re-establishes it
at every cut.

Re-establish it by hand with the bytes mapped one to one onto characters, so an
ordinal string search is a byte search:

```powershell
$latin = [System.Text.Encoding]::Latin1
$exe = $latin.GetString([System.IO.File]::ReadAllBytes('src\BrowserAI\bin\Release\net10.0-windows\win-x64\publish\BrowserAI.exe'))
$exe.IndexOf($latin.GetString([System.IO.File]::ReadAllBytes('CHANGELOG.md')), [System.StringComparison]::Ordinal)
```

An offset of zero or more is the changelog the binary carries; `-1` is a binary
published before the changelog's last edit, or a toolchain that no longer stores it
whole.

## Compiling a vendored C library into the publish

**The SQLite amalgamation compiles into a static library and links into
`BrowserAI.exe` with no new prerequisite and no new file in the publish
output.** Measured 2026-08-26 on the reference machine, MSVC from Visual Studio
**18** Community, SDK **10.0.400** / ILC **10.0.11**, `win-x64`:

| | |
|---|--:|
| `cl /nologo /c /MT /O2` over `sqlite3.c`, cold | **12.1 s** |
| `sqlite3.obj` | 3,110,519 B |
| `sqlite3.lib` | 3,243,978 B |
| `BrowserAI.exe` before the link | 18,126,336 B |
| `BrowserAI.exe` after it | **19,194,880 B** (+1,068,544, +5.9%) |
| Whole cold publish, native intermediates deleted first | **42.96 s** |
| Publish diagnostics | **0 Warning(s), 0 Error(s)**, exit 0 |
| Files added to the publish directory | **none** |

`[MACHINE]` for every figure. Re-establish by deleting
`src\BrowserAI\obj\sqlite` and `src\BrowserAI\obj\Release\net10.0-windows\win-x64`
and running the publish at `-v normal`.

**The provenance is a SHA3-256 and not a SHA-256, and sqlite.org publishes a
machine-readable line for it.** The rendered download table is not the thing to
read; the page source carries
`PRODUCT,3.53.4,2026/sqlite-amalgamation-3530400.zip,2946650,628a44cfe82c66aed1ccbbe85a562d2e33ebe64b3288981ed76285612227934e`,
whose fields are version, path, bytes and hash. Verified 2026-08-26: the
downloaded archive matched that hash and that byte count exactly. `[STABLE]` --
a released archive's hash cannot move. The pin, the two file hashes and the
re-resolve procedure live in [`drift-check.json`](../../drift-check.json) under
`vendored`, deliberately outside `resolved`, because `resolved` is the six
upstreams the build floats and a name added there has to exist in
`upstream-review.json` too. *(Six since 2026-10-03, previously "the five":
RegisterAI joined them, floating to its newest release.)*

⚠️ **The pin moved to 3.54.0 on 2026-10-10** -- *added by addition, on the maintainer's
13 a of that day*. The drift check had read sqlite.org's line as
`PRODUCT,3.54.0,2026/sqlite-amalgamation-3540000.zip,2990479,7b670a62fdfbd672b75fef004cb703c8a3e87d3a5cc7d675b4a08337004a2d93`
that morning, and it read the same at 00:37:51Z, the page's `Last-Modified` header
Fri, 09 Oct 2026 16:36:04 GMT. The archive downloaded from that path was
**2,990,479 bytes and hashed to exactly that SHA3-256 before it was unzipped**, and
the routine's positive control, the SHA3-256 of no bytes, read
`a7ffc6f8bf1ed76651c14756a061d662f580ff4de43b49fa82d80a4b80f8434a`, as the standard
gives it. Its `sqlite3.c` is 9,580,800 bytes with **271,072 LF and zero CR**, and its
`sqlite3.h` 695,737 bytes with 14,447 LF and zero CR, so they still ship LF and git
rewrites nothing; `SQLITE_VERSION` is `"3.54.0"` and `SQLITE_SOURCE_ID`
`2026-10-09 15:46:58 be8d059e...`. The 3.53.4 pair hashed to the recorded
`b1dd5d74...` and `919e7f2e...` just before it was replaced, which is the control that
the hashing reads what the row records. The next publish compiled the new pair and
printed no warning, and `SqliteTests`' published arms read `sqlite=3.54.0` and
`sqliteBuild=intended` off the binary's own process log the same hour. The pin, the
archive record and the two file hashes are in [`drift-check.json`](../../drift-check.json).

⚠️ **The pin moved to 3.54.1 on 2026-11-17** -- *added by addition, under the maintainer's
13 a of 2026-10-10, that every dependency is on its latest before a release is cut*. The
daily check read sqlite.org's line as
`PRODUCT,3.54.1,2026/sqlite-amalgamation-3540100.zip,2990966,92281c86e2957f9b9305890f9ac04204caa7b677cc868dc326d942689df28e30`
at 14:56:33Z, and the same at 15:25:22Z, the page's `Last-Modified` header Mon, 16 Nov
2026 16:20:48 GMT; the chronology dates 3.54.1 2026-10-16, and its release log names one
fix, a possible heap-buffer overflow on 32-bit builds, which do not include this one, and
other problems users reported in 3.54.0. The archive downloaded from that path was
**2,990,966 bytes and hashed to exactly that SHA3-256 before it was unzipped**, the
routine's positive control read the SHA3-256 of no bytes as the standard gives it, and the
extracted `sqlite3.c` hashed to the SHA3-256 the release log publishes for it,
`e2b869d3003b33c942b7dd7063604fbc53553e1b66609570df39b9b7b558ee81`, a second and independent
check. Its `sqlite3.c` is 9,582,521 bytes with **271,131 LF and zero CR**, and its
`sqlite3.h` 695,729 bytes with 14,447 LF and zero CR; `SQLITE_VERSION` is `"3.54.1"` and
`SQLITE_SOURCE_ID` `2026-10-16 14:45:20 555e07ef...`. The 3.54.0 pair hashed to the recorded
`2da161e3...` and `cd20a287...` just before it was replaced, the control that the hashing
reads what the row records. The publish that followed, with SDK 11.0.100 and ILC 11.0.0,
compiled the new pair and printed no warning, and the published binary's own process log read
`sqlite=3.54.1 sqliteBuild=intended`. With the pair swapped and the row still pinning 3.54.0,
`SqliteTests.ThePinnedVersionIsTheVersionOfTheVendoredSource` was watched red, reading 3.54.1
in `sqlite3.c` against the pin, while the other four arms passed; with the row rewritten, all
five passed.

⚠️ **The pin moved to 3.55.0 on 2026-12-21** -- *added by addition, under the maintainer's
13 a of 2026-10-10, that every dependency is on its latest before a release is cut*. The
daily check read sqlite.org's line as
`PRODUCT,3.55.0,2026/sqlite-amalgamation-3550000.zip,3076745,d1ae05ff834bde94ce8d795034d3727ea12fae09711b96703539ba580b824214`
at 06:57:14Z, and the same at 09:23:03Z and 13:06:44Z, the page's `Last-Modified` header Mon, 14 Dec
2026 18:32:40 GMT; the chronology dates 3.55.0 2026-12-07. The archive downloaded from that path was
**3,076,745 bytes and hashed to exactly that SHA3-256 before it was unzipped**, the routine's
positive control read the SHA3-256 of no bytes as the standard gives it, and the extracted
`sqlite3.c` hashed to the SHA3-256 the release log publishes for it,
`0ec0baba5c3f7d2a1b50193495f90d4336bf218d7d10ee29af0c7dedf16d3156`. Its `sqlite3.c` is
9,796,105 bytes with **276,609 LF and zero CR**, and its `sqlite3.h` 699,967 bytes with 14,527 LF
and zero CR; `SQLITE_VERSION` is `"3.55.0"` and `SQLITE_SOURCE_ID`
`2026-12-07 14:18:39 c63252be...`. The 3.54.1 pair hashed to the recorded `0c657666...` and
`d6c84557...` just before it was replaced. The publish of 12:33:57Z to 12:36:10Z, with SDK 11.0.101
and ILC 11.0.1, compiled the new pair and printed no warning, the archive it left reads `3.55.0`,
and at 13:26Z to 13:34Z `SqliteTests`' published arms read `sqlite=3.55.0` and
`sqliteBuild=intended` off the binary's own process log. With the row pinning 3.54.1 over the new
pair, `SqliteTests.ThePinnedVersionIsTheVersionOfTheVendoredSource` was watched red at 13:20Z to
13:25Z, reading 3.55.0 in `sqlite3.c` against the pin, while the other four arms passed; with the
row put back, all five passed. The suite's own test host loads SourceGear.sqlite3's
`e_sqlite3.dll` at 3.55.0 since the same day's re-resolve, and `CodexStateTests` passed on it.

**The amalgamation ships LF and is warning-clean at `/W4`.** Measured
2026-08-26: `sqlite3.c` carries **269,649 LF and zero CR**, so
`.gitattributes`' `* text=auto eol=lf` rewrites nothing on the way into or out
of the repository -- which matters because a 9 MB file silently renormalised
would change its recorded hash on every checkout. Compiled at `/W4` with the
shipped flag set it emits **zero** warnings, which is why the build does not
raise the warning level for it: the default is already clean, and forcing `/W4`
would only make a future SQLite release noisy in third-party source nobody here
maintains. `[MACHINE]` for the compiler, `[STABLE]` for the line endings.

⚠️ **`Exec` at `StandardOutputImportance="Low"` still raises a canonical warning,
and this needed a control, not an assumption.** The compile is run with
`EchoOff="true"` and its stdout at `Low`, so the *"0 Warning(s)"* above is only
evidence if a `cl` warning would have escaped that. `/W4` could not be used as
the control, because the source is clean at `/W4` and a control that cannot fail
proves nothing. Measured instead on a throwaway project, 2026-08-26: an `Exec`
with exactly those two settings, whose command echoes
`probe.c(42,1): warning C4996: ...` to stdout, surfaced it as a real MSBuild
warning **even at `-v:minimal`**. `ToolTask` matches the canonical format before
importance is applied. `[STABLE]`.

**What it does NOT do is fail the publish.** `TreatWarningsAsErrors` is a
*compiler* property handed to csc and ILC; it does not promote an MSBuild task
warning, and `MSBuildTreatWarningsAsErrors` is not set here. So a `cl` warning
would be counted and printed and the publish would still exit 0 -- which is a
weaker guarantee than the one the ILC output has, and is stated here instead of
implied.

**No `/Zi`, and the reason is a warning, not a size.** A `.lib` compiled
with `/Zi` records a path to a PDB the ILC link is never given, `link.exe`
raises **LNK4099**, and a repository whose publish is expected to print zero
warnings then reports one about a missing debug file. `/Z7` puts the same
information inside the object and is the flag to reach for if it is ever wanted.
Measured 2026-08-26: with `/O2 /MT` and no `/Zi`, **`LNK4099` appears zero times**
in a cold publish log.

**ILC's own toolchain discovery cannot be reused, and the reason is one missing
variable.** `Microsoft.NETCore.Native.Windows.targets` runs `findvcvarsall.bat`,
which asks `vswhere` for `Microsoft.VisualStudio.Component.VC.Tools.x86.x64`,
calls `vcvarsall.bat`, and then echoes **`link.exe`'s directory and `%LIB%`** --
and nothing else. `cl.exe` sits in that same directory, so the compiler is
found; but `%INCLUDE%` is never echoed, and a `cl` with no `INCLUDE` cannot
resolve `stdio.h`. So [`build/Sqlite.targets`](../../build/Sqlite.targets) makes
the same `vswhere` query and calls `vcvarsall.bat` itself, which sets `PATH`,
`INCLUDE` and `LIB` together. `[FLOATS]` -- it reads a private layout of the ILC
package, and re-verification row 118 covers it *(corrected 2026-12-25, previously "row 121")*.
*Corrected 2026-12-25 @ ILC 11.0.1 (previously "`Microsoft.NETCore.Native.Windows.targets`
runs `findvcvarsall.bat`"):* **the package holds no such script since 11.0.0**; 10.0.13 to
10.0.16 still do. Its commands stand inline in that same file, as `_FindVCVarsallCommand` in
`SetupOSSpecificProps`. They still echo `link.exe`'s directory and `%LIB%` and not
`%INCLUDE%`, so what `build/Sqlite.targets` does itself is still needed.

⚠️ **`IntermediateOutputPath` is EMPTY inside a `.targets` imported from the
project body**, and using it there is silent, not loud: the archive lands
at the project root and the `NativeLibrary` item points at a relative path.
`BaseIntermediateOutputPath` is set by `Microsoft.Common.props`, which the SDK
imports *above* the project body, and is therefore the one to compose from;
`IntermediateOutputPath` is set by `Microsoft.Common.CurrentVersion.targets`,
imported *below* it. `[STABLE]`.

⚠️ **`DirectPInvoke` and `NativeLibrary` must be evaluation-time items.**
`DirectPInvoke` is read by `IlcCompile` and `NativeLibrary` by
`SetupOSSpecificProps`, and both run before `LinkNative` -- so declaring either
inside a `BeforeTargets="LinkNative"` target writes it after the only readers
have looked, and the publish then succeeds while binding the module lazily at
run time. `[FLOATS]`, same package layout as above.

⚠️ **`SQLITE_OMIT_AUTOINIT` without `sqlite3_initialize` is an access
violation, not `SQLITE_MISUSE` -- measured 2026-08-26.** sqlite.org says only
that the behaviour of an entry point needing the library initialised is
*undefined* when that flag is set, and the natural reading -- that it answers a
result code the caller can inspect -- is wrong for this build. Measured against
the published `BrowserAI.exe`, 3.53.4 compiled with the flag set, with
`Sqlite.EnsureInitialized`'s body removed: the first `sqlite3_open_v2` **took an
access violation**, `0xC0000005`, and the process exited `-1073741819` having
closed its stdout before answering MCP `initialize`. No result code, no managed
exception, nothing a `catch` can be placed in front of -- a `try`/`catch` written
to make the storage layer's startup report defensive protects against every
failure except this one.

**Two consequences beside it.** The failure is invisible to
`dotnet test`: a CoreCLR host binds the loose `e_sqlite3.dll` from
`SourceGear.sqlite3`, which is built *without* `SQLITE_OMIT_AUTOINIT` and
initialises itself, so the whole class of defect exists only in the artifact.
And `sqlite3_libversion` is unaffected either way -- it returns a string constant
and touches no global state -- so a binary can report its SQLite version
perfectly and then die on the first open.

`[MACHINE]` for the fault, because sqlite.org calls it undefined and an
undefined behaviour is not a contract; `[STABLE]` for the requirement itself,
which is documented. Re-establish by emptying `Sqlite.EnsureInitialized`,
publishing, and running
`SqliteTests.ThePublishedBinaryReportsTheStaticallyLinkedSqliteVersion` -- the
red is *"The peer closed its stdout before answering 'initialize'"* with the exit
code beneath it.

## `gh`, for a release body: the size limit is carried, not measured, and the rendering is checkable -- 2026-09-15

**BrowserAI cuts a GitHub release body at 125,000 characters, and that number
has no source in this repository.** It arrived with the 2026-09-15 release, where
the stamped `1.0.0` section -- 236,567 characters -- was cut at a heading boundary
to **110,225** plus a permalink line, on the stated grounds that it was over
GitHub's limit. GitHub's own REST documentation for *Create a release* was read
on 2026-09-15 and **says nothing about a maximum at all**: the `body` parameter
is documented as *"Text describing the contents of the tag."* and no length is
given. So the number is an **assumption this project acts on**, and it is written
down here as one instead of left to read like a measurement in
[`build/New-ReleaseNotes.ps1`](../../build/New-ReleaseNotes.ps1)'s parameter list.

`[FLOATS]` -- it is GitHub's field and they may move it, in either direction.

*Corrected 2026-12-25 (previously "that number has no source in this repository"):* **the
number is GitHub's own, read from its refusal.** The API answers `Validation Failed` on a
release's `body` with `body is too long (maximum is 125000 characters)`, quoted in
jutzig/github-release-plugin issue 55 of 2024-06-20 and in apache/maven pull request 14212
of 2026-12-01. The documentation still names no maximum, and GitHub's OpenAPI description
gives the field no `maxLength` where 96 other schemas have one. It is cited and not
measured here: no over-length release of our own was made.

**Nothing here tested it, and the reason is stated**: testing it means
publishing a release with an over-length body and reading the refusal, and the
only repository this project may publish to is the real one. A scratch
repository would answer it for the price of creating one.

**What the number is used for is bounded, which is why acting on it is safe
while it is unverified.** Over the limit, `New-ReleaseNotes.ps1` produces
headlines alone instead of headlines plus folded detail, and says which shape it
produced; if the real limit is larger, the only cost is a shorter release page
than GitHub would have accepted, and the folded body is one parameter away.
Measured on the 1.0.0 section: **280,063** characters folded against **19,340**
as headlines alone.

### The body's rendering is checkable without publishing anything

`gh api -X POST markdown -f mode=gfm -F text=@<file>` returns the HTML GitHub
itself would render, so the shape a release body depends on can be asserted
before it is published instead of looked at afterwards. Measured 2026-09-15 @
`gh` on this machine, over a generated body:

```
<li>
<p>✨ <strong>Browser automation for AI agents on Windows, as one MCP server that brings its own everything.</strong></p>
<details><summary>read more</summary>
<p>BrowserAI ships its own Node runtime and its own <code class="notranslate">@playwright/mcp</code>, ...</p>
</details>
</li>
```

Both properties hold: the `<details>` is **inside** the `<li>` and not a
sibling after it, and the headline is a `<strong>`. What makes the difference is
the two-space indent and the blank line on each side of the `<summary>` line --
without the indent the HTML block ends the list, and without the blank lines the
Markdown inside the fold is rendered as literal text.

⚠️ **Omit the leading slash from the endpoint under Git Bash.** `gh api -X POST
/markdown` fails with *"invalid API endpoint: \"C:/Program Files/Git/markdown\".
Your shell might be rewriting URL paths as filesystem paths"* -- MSYS2 path
conversion rewrites the argument before `gh` ever sees it, and `gh`'s own error
message is the thing that says so. `markdown` without the slash works in both
shells. `[STABLE]` for the rewriting, which is MSYS2's documented behaviour;
the endpoint itself is GitHub's.

### A `?plain=1#L<n>-L<m>` link highlights the range, and `curl` cannot show it -- measured 2026-09-16

**A release body's `read more` link is a LINE RANGE into the tagged changelog**,
`blob/v<version>/CHANGELOG.md?plain=1#L<first>-L<last>`, and the highlight that
makes it useful is applied **client-side from the fragment**. Three things were
measured on this repository on 2026-09-16, against
`blob/v1.0.0/CHANGELOG.md?plain=1#L3496-L3532`:

- **`curl -sL` answers 200** (1,178,355 bytes) and the source view carries
  per-line elements -- `id="LC10"`, `data-line-number="10"` -- which are what the
  fragment addresses.
- **Only the first 1,000 lines are in the served HTML**, against a file of 3,682.
  The rest is rendered by the page's own code after load, so a `grep` for a line
  past 1,000 finds nothing and says nothing about whether the link works.
- **The fragment never appears in the HTML at all**, so no amount of reading the
  response establishes the highlight.

**So it was driven in a real browser instead**, which is the only instrument that
can answer it: the page rendered the range -- lines 3496 and 3532 both present --
and **exactly 37 elements carried a highlighted class**, which is
3532 − 3496 + 1. That is the whole claim: the range named is the range marked.

`[FLOATS]` -- the anchor form is GitHub's and the 1,000-line server-render window
is an implementation detail of their blob view, either of which they may change
without notice. **Re-establish it the same way**: open one such link in a browser
and count the highlighted rows against the range. It is covered by
[row 128](re-verification.md), which already stands for this project's readings
of GitHub's release-body surface.

⚠️ **Corrected 2026-09-16: the two sizes above this subsection were measured
against a shape that no longer exists.** *Previously "Measured on the 1.0.0
section: **280,063** characters folded against **19,340** as headlines alone".*
The fold was dropped that day for one shape carrying line ranges (Q197 b).
Re-measured over the section as it then stood: folded is **288,437**, headlines
alone is **19,780**, and **linked is 41,288** -- a third of the carried limit,
with a range on every one of the 227 entries. The number the project acts on is
unchanged and is still nobody's measurement.

## GitHub's REST API from a build script: an address gets 60 calls an hour, a signed-in account 5,000 -- measured 2026-10-14

**GitHub counts an unsigned API read against the address it came from, and a read
signed in with a token against the account.** Its REST documentation, read on
2026-10-14: *"Unauthenticated requests are associated with the originating IP
address, not with the user or application that made the request"*, at *"60 requests
per hour"*, against *"your personal rate limit of 5,000 requests per hour"* signed
in; and of `/rate_limit`, *"Accessing this endpoint does not count against your REST
API rate limit."* Read off that endpoint the same day: at 05:21:58Z, unsigned from this
machine, `core` answered a limit of **60** with 57 left, and signed in through `gh` 2.102.0
with the account the maintainer's `gh` holds, a limit of **5,000** with 4,999 left.
A signed-in read of `repos/SixFive7/RegisterAI/releases/latest` the same morning
carried `X-Ratelimit-Limit: 5000` and `X-Ratelimit-Resource: core` in its own
answer, and `Latest` was still v0.3.0.

**The address's 60 are shared by every unsigned reader behind it**, this machine's
processes and anything else that leaves through the same address.
[`build/Get-RegisterAi.ps1`](../../build/Get-RegisterAi.ps1) read unsigned
until 2026-10-14 and met *"403 (rate limit exceeded)"* in the PowerShell half of
the gate at `24202002`, at 02:58:55Z, with the hour already spent; `/rate_limit`
read at 03:07:50Z gave 58 left and the hour turning over at 03:59:42Z. **What spent
it was not counted.** Two candidates are on record and neither was counted against
that hour: the `codex.exe` of 2026-10-10 the suite finds under
`~\.codex\plugins\.plugin-appserver` carries
`api.github.com/repos/openai/codex/releases/latest` in its bytes, read on
2026-10-14, and a Codex app-server's curated plugin sync was answered 429 by
`api.github.com` on 2026-09-24
([its stderr](../evidence/2026-09-24-codex-expansion/runs/D-proj-untrusted-r1/appserver.stderr.txt)).
And one that is ruled out: one `codex mcp list --json` in a scratch home, the call
RegisterAI makes of Codex, took 0.67 s on 2026-10-14 and spent no call, `/rate_limit`
reading 3 used both before it and after it.

**The suite's read is signed in since 2026-10-14**, the maintainer's 171:
`RegisterAiPayloadTests` asks `gh auth token` and hands the token to the script in
`REGISTERAI_GITHUB_TOKEN`, which `gh` 2.102.0 does not read (`gh help environment`
names `GH_TOKEN`, `GITHUB_TOKEN`, `GH_ENTERPRISE_TOKEN` and
`GITHUB_ENTERPRISE_TOKEN`), and the script names its read and the limit GitHub
answered it with. A payload build handed no token reads unsigned, as before.

`[MACHINE]` -- the two figures are this address's and this account's on that day,
and GitHub may set either differently. Re-establish with
`curl -s https://api.github.com/rate_limit` and `gh api rate_limit`, neither of
which spends a call.
