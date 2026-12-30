# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Publishes BrowserAI ahead of time, checks what no build property checks, and
    packs a Velopack release, or only the suite's installer.

.DESCRIPTION
    Does the following in this order, and stops at the first thing that is wrong.

      0. Every dependency is the latest, checked today: Test-DriftCheck.ps1.
      1. `vpk` and the Velopack library are the same version. `vpk` writes the
         format the library reads, and it is a global tool, so no lock file
         records it.
      2. The version comes from the git tag through MinVer. 0.0.0 is refused, and
         so is a pre-release suffix unless -AllowPreRelease is given.
      3. The version is higher than what the feed and the archive hold, or is that of
         a release that was cut and never published: Test-ReleaseVersion.ps1.
      4. The native compiler ran (Test-IlcFullPass.ps1) and said nothing. ILC
         reports a method that always throws as plain text, neither a warning nor
         an error, so no build property fails on it and this script reads the log.
      5. The linked binary carries no `<version>+<sha>` of its own. The updater
         compares versions for equality, so a decorated copy would download the
         program it already runs, again and again.
      6. `vpk pack`, per user, full packages only.
      7. The full package is copied to the archive.
      8. The resolved set is written beside it: Write-ReleaseManifest.ps1.
      9. The release body is written from the changelog: New-ReleaseNotes.ps1.
     10. The files a release uploads are named, and Get-PublishCommand.ps1 gives the
         `gh release create` line that publishes them.

    It does not push, tag or publish. internals/releasing.md is the order around it.

.PARAMETER Channel
    The Velopack channel, in lower case: `vpk pack` writes the manifest's name in
    lower case and the client asks for it as spelled, which a case-sensitive
    server answers with a 404.

.PARAMETER OutputDir
    Where vpk writes the release. Defaults to `Releases/` at the repository root.

.PARAMETER ArchiveDir
    Where full packages are kept. Defaults to `Releases/archive`.

.PARAMETER PackDir
    With -SkipPublish, the publish to pack; nothing in it is changed. Without it, the
    folder this script gathers what it packs in, which has to be empty or not there,
    now and when the publish is done. Nothing in a folder that is named here is ever
    deleted or written over. So it is not taken when it is one that the script empties,
    or lies in one or around one: `artifacts`, `src\BrowserAI\obj` and `test-pack`.
    The same holds for -OutputDir and -ArchiveDir.

.PARAMETER AllowPreRelease
    Permits a version with a pre-release suffix, for trying the update path.
    Never for a release.

.PARAMETER SkipPublish
    Packs the existing -PackDir. The compiler and version-string checks are
    skipped with the publish, and the script says so. Not with -TestPackOnly, which
    chooses the publish it packs itself.

.PARAMETER PackVersion
    The version to pack in place of the one derived from the tag.

.PARAMETER TestPackOnly
    Packs the suite's installer and nothing that could be released, from the
    publish under src\BrowserAI\bin\Release that the published-program tests drive.
    Every gate driver runs this before its first run, so the installer tests install
    this tree's program. It refuses a program whose version is not the tree's and
    writes `Releases\test-pack\` only. Beside that pack it makes a twin of it under
    the shipping id in `Releases\test-pack\twin\`, which
    RealInstallerTests.TheSuitesPackAndTheShippingPackDifferOnlyWhereTheIdAppears
    compares with it.

.PARAMETER FromReleasePublish
    With -TestPackOnly: packs from the release publish, `artifacts\publish-release`.
    The release drivers pass it, so the installer tests of a release install the
    bytes that ship. GateDriverTests.ADriverHoldsTheLockFromItsFirstReadingToItsLast
    holds that the release drivers pass it and the ordinary ones do not.

.PARAMETER DriftCheckFile
    The drift check to read. Defaults to upstream/check.json; the suite hands over a
    copy to see the refusal.

.PARAMETER DriftCheckToday
    The day the drift check has to carry, as yyyy-MM-dd. Defaults to today by the
    local clock.

.EXAMPLE
    pwsh -File build/release/New-Release.ps1

.EXAMPLE
    pwsh -File build/release/New-Release.ps1 -TestPackOnly

.EXAMPLE
    pwsh -File build/release/New-Release.ps1 -TestPackOnly -FromReleasePublish
#>
[CmdletBinding()]
param(
    [string] $Channel = 'win',
    [string] $OutputDir,
    [string] $ArchiveDir,
    [string] $PackDir,
    [switch] $AllowPreRelease,
    [switch] $SkipPublish,
    [string] $PackVersion,
    [switch] $TestPackOnly,
    [switch] $FromReleasePublish,
    [string] $DriftCheckFile,
    [string] $DriftCheckToday
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSStyle.OutputRendering = 'PlainText'
$ErrorView = 'NormalView'

$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..' '..'))

# --- What was asked for goes together ------------------------------------------
# Before anything is done: what goes into a folder that somebody named goes in minutes
# later, after a publish. Add-ToPack looks at it again then.
if ($FromReleasePublish -and -not $TestPackOnly) {
    Write-Error "-FromReleasePublish chooses where a TEST pack is packed from, and means nothing without -TestPackOnly. A release packs from its own publish already."
    exit 1
}

if ($TestPackOnly -and $SkipPublish) {
    Write-Error "-SkipPublish packs the publish in -PackDir, and -TestPackOnly packs the publish that the tests drive, or the release's with -FromReleasePublish. Give one of the two. Nothing was deleted."
    exit 1
}

$named = [bool] $PackDir
if ($named) { $PackDir = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($PackDir) }
if (-not $OutputDir) { $OutputDir = Join-Path $root 'Releases' }
if (-not $ArchiveDir) { $ArchiveDir = Join-Path $OutputDir 'archive' }
$testOutputDir = Join-Path $OutputDir 'test-pack'

# The folders this script empties. What somebody named and put there would go with them, also when it came in
# after a look at whether the folder is empty.
$built = @((Join-Path $root 'artifacts'), (Join-Path $root 'src' 'BrowserAI' 'obj'))

function Get-WholePath([string] $Path) {
    [System.IO.Path]::GetFullPath($PSCmdlet.GetUnresolvedProviderPathFromPSPath($Path)).TrimEnd('\', '/') + '\'
}

$folders = @(
    @{ Switch = '-OutputDir'; Path = $OutputDir; Emptied = $built }
    @{ Switch = '-ArchiveDir'; Path = $ArchiveDir; Emptied = $built + $testOutputDir }

    # With -SkipPublish nothing is built, and an earlier publish under `artifacts` is what it packs.
    if ($named) { @{ Switch = '-PackDir'; Path = $PackDir; Emptied = @(if (-not $SkipPublish) { $built }) + $testOutputDir } }
)

foreach ($folder in $folders) {
    $whole = Get-WholePath $folder.Path

    foreach ($emptied in $folder.Emptied) {
        $other = Get-WholePath $emptied

        if ($whole.StartsWith($other, [System.StringComparison]::OrdinalIgnoreCase) -or $other.StartsWith($whole, [System.StringComparison]::OrdinalIgnoreCase)) {
            Write-Error "$($folder.Switch) '$($folder.Path)' is a folder that this script empties, or lies in one or around one: '$emptied'. Name another folder. Nothing was deleted."
            exit 1
        }
    }
}

$notEmpty = "'$PackDir' is not empty, and this script would gather there what it packs. Name a folder that is empty or not there yet, or pass -SkipPublish to pack what is in it. Nothing in it was changed."

function Test-HoldsAnything([string] $Folder) {
    (Test-Path -LiteralPath $Folder) -and @(Get-ChildItem -LiteralPath $Folder -Force | Select-Object -First 1).Count -gt 0
}

if ($named -and -not $SkipPublish -and (Test-HoldsAnything $PackDir)) {
    Write-Error $notEmpty
    exit 1
}

# --- 0. Every dependency is the latest, checked today --------------------------
# First, so that a refusal costs nothing. Each rule of this script that can refuse
# has a script of its own, so that the suite can drive it.
if ($TestPackOnly) {
    Write-Host "Test pack only: the drift check is for a release, and was not read."
}
else {
    if (-not $DriftCheckFile) { $DriftCheckFile = Join-Path $root 'upstream' 'check.json' }

    $driftArguments = @{ DriftCheck = $DriftCheckFile }
    if ($DriftCheckToday) { $driftArguments.Today = $DriftCheckToday }

    # The check refuses with Write-Error, which 'Stop' turns into a terminating error.
    # It is caught so that the line saying no release was cut still follows.
    $driftRefusal = $null

    try {
        $null = & (Join-Path $PSScriptRoot 'Test-DriftCheck.ps1') @driftArguments
    }
    catch {
        $driftRefusal = $_.Exception.Message
    }

    # Each of the check's reasons says what to do. Only an exit code without a reason
    # needs the general sentence.
    if ($null -ne $driftRefusal -or $LASTEXITCODE -ne 0) {
        if ($driftRefusal) {
            Write-Error "$driftRefusal`nNo release was cut."
        }
        else {
            Write-Error "No release was cut. Take the daily drift check AGENTS.md describes, adopt every drift it finds through internals/upstream-review.md, and cut again."
        }
        exit 1
    }

    Write-Host "Drift check: every dependency is the latest, read today from $DriftCheckFile."
}

# One program ships. The steps below walk a list so that a second program would pass
# every guard as well.
$project = Join-Path $root 'src' 'BrowserAI' 'BrowserAI.csproj'
$publishes = @(
    @{ Project = $project; Exe = 'BrowserAI.exe'; What = 'one executable' }
)

# The icon of the installer, the Add/Remove entry, the Start Menu entry and the
# program. ReleaseScriptTests.TheShippedIconIsTheChosenOne holds it.
$icon = Join-Path $root 'assets' 'BrowserAI.ico'

# Velopack takes the install folder from the pack id and from nothing else:
# %LocalAppData%\<packId>. The `.app` keeps the install beside the data folder
# %LocalAppData%\BrowserAI and not on top of it: Setup.exe moves an install folder
# that is not empty aside and deletes it, and an uninstall empties it.
$packId = 'BrowserAI.app'

# The two files a person downloads carry this name. The .nupkg names stay as vpk
# writes them: the client finds a package by the name in releases.<channel>.json.
$downloadId = 'BrowserAI'

# The installer the suite installs. Velopack keeps one Add/Remove entry per pack id
# and user, whatever folder the install went to, and an uninstall deletes that entry
# without comparing the folder. A test install under the shipping id would therefore
# delete a real install's entry. The suite's pack is the shipping one with the id,
# the title and the output folder replaced, and nothing else, so the tests exercise
# the same installer.
$testPackId = 'BrowserAI.app.test'

# The suite reads this value out of this file, so it is a variable and not typed into
# $packArgs.
$packTitle = 'BrowserAI'

# The title differs as well: Velopack names the Start Menu entry `<title>.lnk` and
# removes entries by what they point at. Under one title the suite's install would
# take over a real install's Start Menu entry and its uninstall would delete it.
$testPackTitle = 'BrowserAI (suite)'

# These files lie one folder below the ones a person downloads, so the name says
# they are the suite's.
$testDownloadId = 'BrowserAI.test'

# The download names leave out the default channel and keep any other, so two
# channels packed into one folder do not overwrite each other. Renaming the
# installer is safe: Velopack's Setup finds its package at the end of the executable
# and does not read its own file name.
$defaultChannel = 'win'
$downloadSuffix = if ($Channel -eq $defaultChannel) { '' } else { "-$Channel" }

# --- 1. vpk and Velopack must agree ------------------------------------------
# The library's version comes from the lock file; Directory.Packages.props says `*`.
$lock = Get-Content -LiteralPath (Join-Path $root 'src' 'BrowserAI' 'packages.lock.json') -Raw | ConvertFrom-Json
$velopack = $lock.dependencies.PSObject.Properties.Value |
    ForEach-Object { $_.PSObject.Properties['Velopack'] } |
    Where-Object { $_ } |
    Select-Object -First 1

if (-not $velopack) {
    Write-Error "The Velopack package is not in src/BrowserAI/packages.lock.json, so there is nothing to check the vpk tool against. Restore first."
    exit 1
}

$libraryVersion = $velopack.Value.resolved

# vpk has no --version switch. The first line of its help states the version.
$banner = (& vpk --help --legacyConsole 2>&1 | Out-String)
$toolVersion = ([regex]::Match($banner, 'Velopack CLI\s+(?<v>\d+\.\d+\.\d+[0-9A-Za-z.\-]*)')).Groups['v'].Value

if (-not $toolVersion) {
    Write-Error "Could not read the vpk tool version from its own help banner. Is it installed? 'dotnet tool install -g vpk --version $libraryVersion'."
    exit 1
}

if ($toolVersion -ne $libraryVersion) {
    Write-Error "The vpk tool is $toolVersion and the Velopack library resolved to $libraryVersion. The CLI writes the package format the library reads, so a mismatch produces a package the client cannot read, and it is discovered on a user's machine, not here. Run: dotnet tool update -g vpk --version $libraryVersion"
    exit 1
}

Write-Host "vpk $toolVersion matches Velopack $libraryVersion."

# --- 2. The version is derived ------------------------------------------------
if (-not $PackVersion) {
    # -restore, because MinVer's target arrives with the restore: in a fresh checkout the
    # query fails with MSB4057 without it.
    $derived = & dotnet msbuild $project -restore -t:MinVer -getProperty:MinVerVersion -v:quiet 2>&1 | Out-String
    $PackVersion = ([regex]::Match($derived, '(?m)^\s*(?<v>\d+\.\d+\.\d+[0-9A-Za-z.\-+]*)\s*$')).Groups['v'].Value
}

if (-not $PackVersion) {
    # An msbuild that failed is told apart from a checkout without tags.
    $failed = ([regex]::Match($derived, '(?m)error [A-Z]+\d+:[^\r\n]*')).Value

    if ($failed) {
        Write-Error "Could not derive a version, because msbuild failed before MinVer could answer: $failed"
    }
    else {
        Write-Error "Could not derive a version. MinVer answers this from the nearest git tag; a checkout with no tags produces nothing here and a shallow clone produces 0.0.0. 'git fetch --tags', or set fetch-depth to 0."
    }

    exit 1
}

if ($PackVersion -match '^0\.0\.0([-+]|$)') {
    Write-Error "The build derived $PackVersion, which means MinVer found no 'v*' tag. A binary that does not know what it is cannot be updated or bisected against."
    exit 1
}

if ($PackVersion -match '\+') {
    Write-Error "The derived version $PackVersion carries build metadata. The update path MATCHES the served version against the reported one, and a decorated copy can never equal an undecorated one -- this is the observed hourly-restart failure a shipped product suffered fleet-wide. IncludeSourceRevisionInInformationalVersion must stay false."
    exit 1
}

# A test pack is never a release, and a gate runs on commits past a tag.
if (($PackVersion -match '-') -and -not $AllowPreRelease -and -not $TestPackOnly) {
    Write-Error "The derived version $PackVersion carries a pre-release suffix, which means HEAD is not on a tag. Never self-update from a build that is not a release. Tag it, or pass -AllowPreRelease to exercise the update lane."
    exit 1
}

Write-Host "Packing version $PackVersion on channel $Channel."

# --- 3. Always higher than the newest release ----------------------------------
# A test pack does not read the shipping feed at all.
if ($TestPackOnly) {
    Write-Host "Test pack only: the shipping feed in $OutputDir is neither read nor written."
}
else {
    $feedManifest = Join-Path $OutputDir "releases.$Channel.json"
    $decision = & (Join-Path $PSScriptRoot 'Test-ReleaseVersion.ps1') `
        -Manifest $feedManifest -Archive $ArchiveDir -Version $PackVersion

    if ($LASTEXITCODE -ne 0) { exit 1 }

    Write-Host "Release validation: $decision."
}

# --- 4/5. Publish, read the compiler's output, and scan the linked binary ------
if (-not $PackDir) {
    $PackDir = Join-Path $root 'artifacts' $(if ($TestPackOnly) { 'publish-test-pack' } else { 'publish-release' })
}

# Copies a publish into the folder that is packed. One that somebody named is looked at
# again before the first copy, because a file can have come into it since this script
# began, and a copy into it never takes the place of a file.
$gathered = $false

function Add-ToPack([string] $From) {
    if (-not $named) {
        $null = New-Item -ItemType Directory -Force -Path $PackDir
        Copy-Item -Path (Join-Path $From '*') -Destination $PackDir -Recurse -Force
        return
    }

    if (-not $script:gathered -and (Test-HoldsAnything $PackDir)) {
        Write-Error $notEmpty
        exit 1
    }

    $script:gathered = $true

    foreach ($file in Get-ChildItem -LiteralPath $From -Recurse -File) {
        $to = Join-Path $PackDir ([System.IO.Path]::GetRelativePath($From, $file.FullName))
        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $to)
        [System.IO.File]::Copy($file.FullName, $to, $false)
    }
}

if ($TestPackOnly) {
    # The publish the published-program tests drive, and not a new one: ILC does not
    # write the same bytes twice from one tree, so a publish made here would be a
    # program no test ran.
    if (-not $named -and (Test-Path -LiteralPath $PackDir)) { Remove-Item -LiteralPath $PackDir -Recurse -Force }

    # A release gate packs from the release publish, so that the installer tests
    # install the bytes the release ships.
    $releasePublish = Join-Path $root 'artifacts' 'publish-release'

    foreach ($publish in $publishes) {
        if ($FromReleasePublish) {
            $found = Get-Item -LiteralPath (Join-Path $releasePublish $publish.Exe) -ErrorAction SilentlyContinue

            if (-not $found) {
                Write-Error "There is no $($publish.Exe) in $releasePublish, which a release gate packs the suite's installer from. Publish the release first: pwsh -File build/release/New-Release.ps1."
                exit 1
            }
        }
        else {
            $bin = Join-Path (Split-Path -Parent $publish.Project) 'bin' 'Release'
            $found = Get-ChildItem -Path $bin -Filter $publish.Exe -Recurse -File -ErrorAction SilentlyContinue |
                Where-Object { $_.DirectoryName -like '*\win-x64\publish' } |
                Sort-Object LastWriteTimeUtc -Descending |
                Select-Object -First 1

            if (-not $found) {
                Write-Error "There is no published $($publish.Exe) under $bin. Publish it first: dotnet publish $($publish.Project) -c Release -r win-x64 --self-contained"
                exit 1
            }
        }

        # A commit between the publish and the gate moves the tree's version and leaves the
        # program behind; a pack of that program would install an older tree's hooks.
        $baked = $found.VersionInfo.ProductVersion
        if ($baked -ne $PackVersion) {
            Write-Error "$($found.FullName) was built as $baked and the tree is $PackVersion. Publish again before packing, or the test pack installs another build's hooks."
            exit 1
        }

        Add-ToPack $found.Directory.FullName
        Write-Host "Copied the $($publish.What), $baked, from $($found.Directory.FullName)."
    }

    Write-Warning "-TestPackOnly: the ILC output check and the decorated-version-string scan are the release's, and did NOT run here; the gate reads each publish's log."
}
elseif (-not $SkipPublish) {
    if (-not $named -and (Test-Path -LiteralPath $PackDir)) { Remove-Item -LiteralPath $PackDir -Recurse -Force }

    # The native object files go as well. `IlcCompile` is an incremental target, so a
    # publish whose assemblies did not change skips it and links the old object file.
    # The log then holds nothing of ILC's, and the scan below would pass without having
    # read a compilation. Found by folder name, because the framework's name in the path
    # changes with the SDK.
    foreach ($publish in $publishes) {
        $obj = Join-Path (Split-Path -Parent $publish.Project) 'obj' 'Release'

        foreach ($native in Get-ChildItem -Path $obj -Filter 'native' -Recurse -Directory -ErrorAction SilentlyContinue) {
            Write-Host "Removing ILC intermediates at $($native.FullName) so the publish cannot reuse last run's native object."
            Remove-Item -LiteralPath $native.FullName -Recurse -Force
        }
    }

    $null = New-Item -ItemType Directory -Force -Path (Join-Path $root '.work')

    # Each publish is read behind its own compiler pass.
    foreach ($publish in $publishes) {
        $ilcLog = Join-Path $root '.work' ("release-publish-" + [System.IO.Path]::GetFileNameWithoutExtension($publish.Exe) + ".log")

        # A folder of its own per publish, copied into the pack folder afterwards: a publish
        # clears its output folder, so two publishes into one folder lose the first program.
        $stage = Join-Path $root 'artifacts' ("publish-" + [System.IO.Path]::GetFileNameWithoutExtension($publish.Exe))

        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }

        Write-Host "Publishing the $($publish.What) (NativeAOT) to $stage ..."

        # A named version goes to the publish as well, so the package and the program inside
        # it carry the same one.
        $publishArgs = @($publish.Project, '-c', 'Release', '-r', 'win-x64', '--self-contained', '-o', $stage, '-v:normal')
        if ($PSBoundParameters.ContainsKey('PackVersion')) {
            $publishArgs += "-p:MinVerVersionOverride=$PackVersion"
        }

        # -v:normal shows ILC's own lines whatever the default is. cmd.exe gives the publish the
        # log itself as its output. PowerShell reads a program through a pipe, with `*>` as well,
        # and a process the publish leaves behind keeps that pipe open after the publish ended.
        $start = [System.Diagnostics.ProcessStartInfo]::new((Join-Path $env:SystemRoot 'System32' 'cmd.exe'))
        $start.Arguments = '/d /s /c "dotnet publish ' + (($publishArgs | ForEach-Object { '"' + $_ + '"' }) -join ' ') + ' > "' + $ilcLog + '" 2>&1"'
        $start.WorkingDirectory = (Get-Location).ProviderPath
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $publishRun = [System.Diagnostics.Process]::Start($start)
        $publishRun.WaitForExit()
        $publishExit = $publishRun.ExitCode

        $ilc = Get-Content -LiteralPath $ilcLog

        if ($publishExit -ne 0) {
            Write-Error "The publish of the $($publish.What) failed with exit code $publishExit. Its output is in $ilcLog."
            exit 1
        }

        # A log without a compiler pass would pass the scan below, so the pass is checked
        # first.
        & (Join-Path $PSScriptRoot 'Test-IlcFullPass.ps1') -Log $ilcLog
        if ($LASTEXITCODE -ne 0) {
            Write-Error "The publish log for the $($publish.What) shows no full ILC pass, so the checks below would be reading a compilation that did not happen."
            exit 1
        }

        # The severity word is needed beside the code: the log also holds the compiler's
        # command line, whose /nowarn list names IL codes.
        $ilcComplaints = $ilc | Where-Object {
            $_ -match 'will always throw' -or
            $_ -match '(?i)\b(warning|error)\s+IL[0-9]{4}\b' -or
            $_ -match '\bAOT analysis warning\b' -or
            $_ -match '\bTrim analysis warning\b'
        }

        if ($ilcComplaints) {
            Write-Error ("ILC's output for the $($publish.What) is not empty, and a publish that emits any of these can still exit 0 with an artifact:`n" +
                ($ilcComplaints -join "`n") + "`nFull output: $ilcLog")
            exit 1
        }

        Write-Host "ILC output for the $($publish.What) is clean ($($ilc.Count) lines read, 0 complaints)."

        Add-ToPack $stage

        Write-Host "Copied the $($publish.What) into $PackDir."
    }

    # The scan covers the whole binary, because the decorated string can come from any
    # project linked into it.
    $text = ''

    foreach ($publish in $publishes) {
        $binary = Join-Path $PackDir $publish.Exe

        if (-not (Test-Path -LiteralPath $binary)) {
            Write-Error "The publish produced no $binary."
            exit 1
        }

        $bytes = [System.IO.File]::ReadAllBytes($binary)
        $text += [System.Text.Encoding]::Unicode.GetString($bytes) + "`n" + [System.Text.Encoding]::ASCII.GetString($bytes) + "`n"
    }

    # `<version>+<sha>`, or with a full stop where the version already carries metadata.
    $decorated = @([regex]::Matches($text, '\d+\.\d+\.\d+(?:-[0-9A-Za-z.\-]+)?\+[0-9a-f]{7,40}') |
        ForEach-Object { $_.Value } | Sort-Object -Unique)

    # Only a string whose version is the one being packed counts. Packages that are
    # linked in carry decorated versions of their own, which nothing compares.
    $ours = $decorated | Where-Object { $_ -like "$PackVersion+*" -or $_ -like "$PackVersion.*" }

    if ($ours) {
        Write-Error ("A linked binary reports THIS build's version in decorated form:`n" +
            ($ours -join "`n") + "`nThe updater MATCHES the served version against the reported one, so a decorated copy can never equal it -- this is the hourly restart loop a shipped product ran fleet-wide. Find the project that set SourceRevisionId; IncludeSourceRevisionInInformationalVersion is false repository-wide in Directory.Build.props.")
        exit 1
    }

    Write-Host "No decorated version string for $PackVersion in the program ($($decorated.Count) third-party decorations present and inert)."
} else {
    Write-Warning "-SkipPublish: the ILC output check and the decorated-version-string scan did NOT run for this pack."
}

# By name: a pack folder without the program is an installer with nothing to start.
foreach ($publish in $publishes) {
    if (-not (Test-Path -LiteralPath (Join-Path $PackDir $publish.Exe))) {
        Write-Error "There is no $($publish.Exe) in $PackDir, so the $($publish.What) is missing and there is nothing releasable to pack."
        exit 1
    }
}

# --- 6. Pack -------------------------------------------------------------------
$null = New-Item -ItemType Directory -Force -Path $OutputDir

$packArgs = @(
    'pack'
    '--packId', $packId
    '--packVersion', $PackVersion
    '--packDir', $PackDir
    '--packTitle', $packTitle
    '--packAuthors', 'Jori Huisman'
    '--channel', $Channel
    '--outputDir', $OutputDir
    # See $icon above.
    '--icon', $icon
    # Velopack starts this file after an install, runs its four hooks on it, and points
    # the Start Menu entry and the root stub at it. It is a program without a console, so
    # none of those starts puts a terminal window on the screen.
    '--mainExe', 'BrowserAI.exe'
    # A Start Menu entry, because it is how a person opens BrowserAI's page. The default
    # would add a desktop icon as well.
    '--shortcuts', 'StartMenuRoot'
    # Full packages only: they are small enough, and a delta needs a second path that
    # has to be tested. Without this argument vpk makes deltas (default BestSpeed)
    # whenever the output folder holds an older package.
    # ReleaseScriptTests.EveryReleasePacksFullPackagesOnlyAndTheFeedCarriesNoDeltaRow
    '--delta', 'None'
    # --msi is never passed: a machine-wide install makes the updater ask for
    # administrator rights, and a program in the background cannot answer that prompt.
)

# A test pack makes the suite's installer and its twin below, and nothing of a
# release.
if (-not $TestPackOnly) {
    Write-Host "vpk $($packArgs -join ' ')"
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    & vpk @packArgs
    if ($LASTEXITCODE -ne 0) {
        Write-Error "vpk pack failed with exit code $LASTEXITCODE."
        exit 1
    }

    Write-Host "vpk pack of $packId took $([math]::Round($clock.Elapsed.TotalSeconds, 1)) s."

    # --- 6b. The downloads are called BrowserAI.exe and BrowserAI.zip --------------
    # Only the files a person downloads are renamed. The packages and
    # releases.<channel>.json keep the id, because the client asks for those names.
    $downloads = @(
        @{ Packed = "$packId-$Channel-Setup.exe";    Download = "$downloadId$downloadSuffix.exe"; What = 'installer'; Required = $true }
        @{ Packed = "$packId-$Channel-Portable.zip"; Download = "$downloadId$downloadSuffix.zip"; What = 'portable archive'; Required = $true }
    )

    $assets = Join-Path $OutputDir "assets.$Channel.json"
    $assetText = if (Test-Path -LiteralPath $assets) { Get-Content -LiteralPath $assets -Raw } else { $null }
    $rewritten = $assetText

    foreach ($download in $downloads) {
        $packedPath = Join-Path $OutputDir $download.Packed
        $downloadPath = Join-Path $OutputDir $download.Download

        if (-not (Test-Path -LiteralPath $packedPath)) {
            if ($download.Required) {
                Write-Error "vpk did not produce $packedPath, so there is no $($download.What) to rename or to publish."
                exit 1
            }

            continue
        }

        Move-Item -LiteralPath $packedPath -Destination $downloadPath -Force
        Write-Host "Renamed the $($download.What) to $(Split-Path -Leaf $downloadPath)."

        # The asset list names the same files, so it follows the rename.
        if ($null -ne $rewritten) {
            $rewritten = $rewritten.Replace($download.Packed, $download.Download)
        }
    }

    $setup = Join-Path $OutputDir "$downloadId$downloadSuffix.exe"
    $portable = Join-Path $OutputDir "$downloadId$downloadSuffix.zip"

    if (($null -ne $rewritten) -and ($rewritten -ne $assetText)) {
        # Line feeds and no byte order mark, like every file here.
        [System.IO.File]::WriteAllText($assets, ($rewritten -replace "`r`n", "`n"), (New-Object System.Text.UTF8Encoding $false))
        Write-Host "Rewrote the download names in $(Split-Path -Leaf $assets)."
    }
}

# --- 6c. The suite's installer, same publish, test id --------------------------
# In a folder of its own, so that nothing that picks files out of Releases/ finds it.
# Made from $packArgs with three values replaced, the id, the title and the output
# folder, so a packing choice above reaches both packs.
$null = New-Item -ItemType Directory -Force -Path $testOutputDir

# What is made from here on is beside the release and may touch none of its files.
$releaseFiles = & (Join-Path $PSScriptRoot 'Test-ShippingFiles.ps1') -Directory $OutputDir
if ($LASTEXITCODE -ne 0) { exit 1 }

# --- 6c-i. Clear the second feed before packing into it ------------------------
# The test-pack folder is a feed, and vpk refuses to pack a version that is not
# higher than what a feed holds. Every gate packs a pre-release into it, so at a
# release it holds versions above the release, and the pack would stop here after the
# release itself was built. Clearing it is safe: each gate makes it again and nothing
# publishes it.
& (Join-Path $PSScriptRoot 'Clear-TestPackFeed.ps1') `
    -Directory $testOutputDir -PackId $testPackId -DownloadId $testDownloadId -Channel $Channel

if ($LASTEXITCODE -ne 0) {
    Write-Error "Clearing the suite's own test-pack feed failed with exit code $LASTEXITCODE, so vpk would be packing into a feed that may already hold a newer pre-release and would refuse this cut after the release itself had been built."
    exit 1
}

$testPackArgs = @()
for ($i = 0; $i -lt $packArgs.Count; $i++) {
    switch ($packArgs[$i]) {
        '--packId'    { $testPackArgs += $packArgs[$i]; $testPackArgs += $testPackId;    $i++; continue }
        '--packTitle' { $testPackArgs += $packArgs[$i]; $testPackArgs += $testPackTitle; $i++; continue }
        '--outputDir' { $testPackArgs += $packArgs[$i]; $testPackArgs += $testOutputDir; $i++; continue }
        default       { $testPackArgs += $packArgs[$i] }
    }
}

Write-Host "vpk $($testPackArgs -join ' ')"
$testClock = [System.Diagnostics.Stopwatch]::StartNew()
& vpk @testPackArgs
if ($LASTEXITCODE -ne 0) {
    Write-Error "vpk pack failed for the test pack with exit code $LASTEXITCODE, so the suite has no installer it may run."
    exit 1
}

$testPackSeconds = [math]::Round($testClock.Elapsed.TotalSeconds, 1)
Write-Host "vpk pack of $testPackId took $testPackSeconds s."

$testDownloads = @(
    @{ Packed = "$testPackId-$Channel-Setup.exe";    Download = "$testDownloadId-installer.exe" }
    @{ Packed = "$testPackId-$Channel-Portable.zip"; Download = "$testDownloadId-portable.zip" }
)

foreach ($download in $testDownloads) {
    $packedPath = Join-Path $testOutputDir $download.Packed
    $downloadPath = Join-Path $testOutputDir $download.Download

    if (-not (Test-Path -LiteralPath $packedPath)) {
        Write-Error "vpk did not produce $packedPath, so the suite has no installer it may run."
        exit 1
    }

    Move-Item -LiteralPath $packedPath -Destination $downloadPath -Force
}

Write-Host "Packed the suite's own installer as $testDownloadId-installer.exe under $testOutputDir (pack id $testPackId). It is NEVER published."

# --- 6d. A test pack's twin, and the end of a test pack ------------------------
# The same folder under the shipping id, so that a test can compare two packs of one
# publish. Its installer and archive are deleted at once: an installer under the
# shipping id must not lie about after a gate.
if ($TestPackOnly) {
    $twinOutputDir = Join-Path $testOutputDir 'twin'
    # A feed of its own, so cleared like the one above it: by the names that a pack writes. None
    # of them is a download's, because the twin's two are deleted below and never renamed.
    $twinFeed = @{ Directory = $twinOutputDir; PackId = $packId; Channel = $Channel }
    & (Join-Path $PSScriptRoot 'Clear-TestPackFeed.ps1') @twinFeed

    $twinPackArgs = @()
    for ($i = 0; $i -lt $packArgs.Count; $i++) {
        switch ($packArgs[$i]) {
            '--outputDir' { $twinPackArgs += $packArgs[$i]; $twinPackArgs += $twinOutputDir; $i++; continue }
            default       { $twinPackArgs += $packArgs[$i] }
        }
    }

    Write-Host "vpk $($twinPackArgs -join ' ')"
    $twinClock = [System.Diagnostics.Stopwatch]::StartNew()
    & vpk @twinPackArgs
    if ($LASTEXITCODE -ne 0) {
        Write-Error "vpk pack failed for the test pack's twin with exit code $LASTEXITCODE, so there is nothing to compare the suite's installer against."
        exit 1
    }

    $twinPackSeconds = [math]::Round($twinClock.Elapsed.TotalSeconds, 1)
    Write-Host "vpk pack of the twin took $twinPackSeconds s."

    foreach ($name in @("$packId-$Channel-Setup.exe", "$packId-$Channel-Portable.zip")) {
        $path = Join-Path $twinOutputDir $name
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    }

    & (Join-Path $PSScriptRoot 'Test-ShippingFiles.ps1') -Directory $OutputDir -Before $releaseFiles
    if ($LASTEXITCODE -ne 0) {
        # The suite takes a pack without its twin for one that was never finished, so it does
        # not count this one as proof that a release is left alone.
        & (Join-Path $PSScriptRoot 'Clear-TestPackFeed.ps1') @twinFeed
        exit 1
    }

    [pscustomobject]@{
        Version         = $PackVersion
        Channel         = $Channel
        TestSetup       = Join-Path $testOutputDir "$testDownloadId-installer.exe"
        TestPackage     = Join-Path $testOutputDir "$testPackId-$PackVersion-full.nupkg"
        TwinPackage     = Join-Path $twinOutputDir "$packId-$PackVersion-full.nupkg"
        TestPackSeconds = $testPackSeconds
        TwinPackSeconds = $twinPackSeconds
    }

    exit 0
}

& (Join-Path $PSScriptRoot 'Test-ShippingFiles.ps1') -Directory $OutputDir -Before $releaseFiles
if ($LASTEXITCODE -ne 0) { exit 1 }

# --- 7. Archive the full package ----------------------------------------------
$null = New-Item -ItemType Directory -Force -Path $ArchiveDir
$full = Join-Path $OutputDir "$packId-$PackVersion-full.nupkg"
$delta = Join-Path $OutputDir "$packId-$PackVersion-delta.nupkg"

if (-not (Test-Path -LiteralPath $full)) {
    Write-Error "vpk did not produce $full, so there is nothing to archive and nothing to publish for this release."
    exit 1
}

Copy-Item -LiteralPath $full -Destination $ArchiveDir -Force

$fullSize = (Get-Item -LiteralPath $full).Length
$allFiles = Get-ChildItem -LiteralPath $PackDir -Recurse -File
$packDirSize = ($allFiles | Measure-Object -Property Length -Sum).Sum

# Measured against what ships: vpk leaves the .pdb out, and it is a large part of
# the publish folder.
$shipped = ($allFiles | Where-Object { $_.Extension -ne '.pdb' } | Measure-Object -Property Length -Sum).Sum
$deltaSize = if (Test-Path -LiteralPath $delta) { (Get-Item -LiteralPath $delta).Length } else { $null }

# --- 8. Record the resolved set beside the archive -----------------------------
# A failure here stops the release: a release that cannot say what went into it
# cannot be compared with a later one.
$manifestDir = Join-Path $ArchiveDir "$downloadId-$PackVersion-manifest"
$manifest = & (Join-Path $PSScriptRoot 'Write-ReleaseManifest.ps1') `
    -Root $root -Destination $manifestDir -Version $PackVersion -Channel $Channel -Package $full

if ($LASTEXITCODE -ne 0) { exit 1 }

# --- 9. The GitHub release body, generated from the section being cut ----------
# Written from the changelog and beside the manifest, so that anybody can make it
# again. A pre-release has no changelog section and gets none.
$bodyFile = $null
$bodyShape = $null

if ($PackVersion -match '-') {
    Write-Host "No release body for ${PackVersion}: it carries a pre-release suffix, so there is no changelog section for it and this pack is not a release."
}
else {
    $bodyFile = Join-Path $manifestDir "$downloadId-$PackVersion-release-body.md"
    $bodyReport = & (Join-Path $PSScriptRoot 'New-ReleaseNotes.ps1') `
        -Version $PackVersion -Destination $bodyFile

    if ($LASTEXITCODE -ne 0) { exit 1 }

    $bodyShape = ($bodyReport | Select-Object -Last 1)
}

# --- 10. What a release publishes, declared once -------------------------------
# These three files and no other:
#   - the installer, which a person downloads;
#   - the full package, which every update fetches;
#   - releases.<channel>.json, the feed and the only file a client reads.
#
# Kept on disk and not published: BrowserAI.zip; the manifest folder; RELEASES and
# assets.<channel>.json, which no client reads from a release.
#
# A file added to Releases/ has to be placed in
# ReleaseScriptTests.NothingElseInTheReleaseDirectoryIsPublished as well.
$uploadSet = @(
    "$downloadId$downloadSuffix.exe"
    "$packId-$PackVersion-full.nupkg"
    "releases.$Channel.json"
)

# A name with no file stops the script. @( ) keeps a list of one a list.
$uploadPaths = @(foreach ($name in $uploadSet) {
    $path = Join-Path $OutputDir $name

    if (-not (Test-Path -LiteralPath $path)) {
        Write-Error "The upload set names $name and $path does not exist, so this release cannot be published as declared."
        exit 1
    }

    $path
})

# `vpk upload` sends every file that assets.<channel>.json names, so the list is cut
# to the set above and the two cannot disagree. The file itself stays: vpk needs it.
& (Join-Path $PSScriptRoot 'Set-UploadAssets.ps1') -Path $assets -Keep $uploadSet

if ($LASTEXITCODE -ne 0) {
    Write-Error "The packer's own asset list could not be brought in line with the declared upload set, so an upload from it would publish something this release does not."
    exit 1
}

Write-Host ''
Write-Host "This release publishes $($uploadSet.Count) assets and no others:"
foreach ($path in $uploadPaths) {
    Write-Host ("  {0}  {1:N0} bytes" -f (Split-Path -Leaf $path), (Get-Item -LiteralPath $path).Length)
}

# Printed ready to run. The tag, the push and the publication are a person's.
Write-Host ''
if ($bodyFile) {
    $publish = & (Join-Path $PSScriptRoot 'Get-PublishCommand.ps1') -Version $PackVersion -NotesFile $bodyFile -Files $uploadPaths

    if ($LASTEXITCODE -ne 0) { exit 1 }

    Write-Host $publish
}
else {
    Write-Host "Nothing to publish: $PackVersion is a pre-release."
}
Write-Host ''

[pscustomobject]@{
    Version          = $PackVersion
    Channel          = $Channel
    PackDirBytes     = $packDirSize
    ShippedBytes     = $shipped
    FullPackageBytes = $fullSize
    DeltaPackageBytes = $deltaSize
    CompressionRatio = [math]::Round($fullSize / $shipped, 4)
    FullPackage      = $full
    DeltaPackage     = if ($deltaSize) { $delta } else { $null }
    Archived         = (Join-Path $ArchiveDir (Split-Path -Leaf $full))
    Setup            = $setup
    Portable         = $portable
    Manifest         = (Join-Path $OutputDir "releases.$Channel.json")
    ResolvedSet      = ($manifest | Select-Object -Last 1)
    ReleaseBody      = $bodyFile
    ReleaseBodyShape = $bodyShape
    Upload           = $uploadPaths
}
