# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    The PowerShell half of the RELEASE gate: three full runs under
    `BROWSERAI_RELEASE_RUN`, each forcing an UPPER-case drive letter and
    declaring it.

.DESCRIPTION
    internals/RELEASING.md item 8 owns when this is run; internals/TESTING.md owns how. It is
    `Invoke-OrdinaryGate.ps1` three times with the release variable set, and the
    two differences are the whole point:

      - THREE RUNS, because the repetition buys the flake that appears once in
        three. That is how the probe-report race was found on 2026-08-19. On an
        intermediate batch it buys nothing, which is why the ordinary gate is a
        separate file and not a switch.
      - BROWSERAI_RELEASE_RUN=1, which turns every capability skip into a
        failure and makes a filtered run refuse itself from the session hook.

    ⚠️ NOT THE SHARED WRAPPER AGENTS.md FORBIDS, for the reason
    `Invoke-OrdinaryGate.ps1` gives: the Git Bash half forces the other spelling
    and is a different instrument, and nothing here stands in for it.

    ⚠️ IT STOPS ON THE FIRST CLEARANCE DIFFERENCE and does not run the rest. A
    run that disturbed the maintainer's Add/Remove entry, registration or Start
    Menu shortcut is a run whose successors would be measuring a changed
    machine.

.PARAMETER Runs
    How many. Three is the gate; the parameter exists so a re-run of one can be
    driven without editing this file.

.PARAMETER Prefix
    Names the logs and the clearance snapshots. Defaults to `rel-ps`.

.EXAMPLE
    Start-Process pwsh -WindowStyle Hidden -ArgumentList '-NoProfile','-File','build/Invoke-ReleaseGate.ps1' -RedirectStandardOutput .work/suite/rel-ps-driver.log
#>
[CmdletBinding()]
param([int] $Runs = 3, [string] $Prefix = 'rel-ps')

$ErrorActionPreference = 'Continue'
$PSStyle.OutputRendering = 'PlainText'

$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

# The forced spelling, as an argument and not a `cd` -- see
# Invoke-OrdinaryGate.ps1 for why that is the only place it can be forced.
$forced = $root.Substring(0, 1).ToUpperInvariant() + $root.Substring(1)
$null = New-Item -ItemType Directory -Force -Path (Join-Path $root '.work' 'suite')
$scratch = Join-Path $root '.work' 'test-scratch'

# ⚠️ A RUN WRITES TO A FILE, AND THIS DRIVER WAITS FOR THE RUN'S PROCESS -- 64 c, the
# maintainer's words verbatim: "64 c now". Until 2026-10-11 a run was read through a
# pipe into Tee-Object, and a pipe ends only once every process holding its write end
# has closed it. Twice that day a frozen child of a test host held it after the run had
# printed its summary, a suspended git (pid 102292) and a suspended cmd.exe (pid
# 23920), and the driver waited on them with nothing in any log to say why. The run's
# cmd.exe opens the run's log and hands that FILE to `dotnet test`, so a child that
# inherits it holds nothing up; the driver waits for the cmd.exe it started, and the
# functions below copy what the run wrote into the driver's own output as the file
# grows. GateDriverTests runs each driver against a run that leaves such a child behind.
function Copy-Grown([string] $Path, [long] $From) {
    if (-not (Test-Path -LiteralPath $Path)) { return $From }
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
    try {
        $grown = $stream.Length - $From
        if ($grown -le 0) { return $From }
        $bytes = [byte[]]::new($grown)
        $null = $stream.Seek($From, [System.IO.SeekOrigin]::Begin)
        $read = $stream.Read($bytes, 0, $bytes.Length)
        [Console]::Out.Flush()
        $out = [Console]::OpenStandardOutput()
        $out.Write($bytes, 0, $read)
        $out.Flush()
        return $From + $read
    }
    finally {
        $stream.Dispose()
    }
}

# Waits for the run's process, never for the end of a pipe, copying the run's log as
# it grows; then copies the rest.
function Wait-Run([System.Diagnostics.Process] $Run, [string] $Log) {
    $copied = 0L
    while (-not $Run.HasExited) {
        $copied = Copy-Grown -Path $Log -From $copied
        Start-Sleep -Milliseconds 500
    }
    $null = Copy-Grown -Path $Log -From $copied
}

# Appends one file to a run's log while a child the run left behind may still hold the
# log open: shared for reading, writing and deletion, as the run's own handle is.
function Add-Shared([string] $Path, [string] $Source) {
    if (-not (Test-Path -LiteralPath $Source)) { return }
    $bytes = [System.IO.File]::ReadAllBytes($Source)
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Append, [System.IO.FileAccess]::Write, [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
    try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
}

# The run itself, through cmd.exe, whose redirection opens the log and hands its handle
# to the run for both of its output streams.
function Start-Run([string] $Command, [string] $Log) {
    $start = [System.Diagnostics.ProcessStartInfo]::new((Join-Path $env:SystemRoot 'System32' 'cmd.exe'))
    $start.Arguments = '/d /s /c "' + $Command + ' > "' + $Log + '" 2>&1"'
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    return [System.Diagnostics.Process]::Start($start)
}

# ⚠️ EVERY FOLDER UNDER .work\kept\ GOES INTO EACH RUN'S RECORDS, BESIDE ITS LOG -- 119, the
# maintainer's words verbatim: "119 your recommendation". See Invoke-OrdinaryGate.ps1: after
# each run and before its clearance comparison, each one is copied into
# .work\suite\<tag>-kept\, made fresh for the run, and named in the run's log and in this
# driver's output, with whether that run kept it. A folder the first run kept is copied
# again by the second and the third, which name it as kept before them.
function Get-Kept([string] $Kept) {
    if (-not (Test-Path -LiteralPath $Kept)) { return @() }
    return @(Get-ChildItem -LiteralPath $Kept -Directory -Force | ForEach-Object { $_.Name } | Sort-Object)
}

function Copy-Kept([string] $Root, [string] $Tag, [string[]] $Before, [string] $Log) {
    $kept = Join-Path $Root '.work' 'kept'
    $records = Join-Path '.work' 'suite' "$Tag-kept"
    $names = @(Get-Kept $kept)
    $said = [System.Collections.Generic.List[string]]::new()

    if ($names.Count -eq 0) {
        $said.Add("kept folders: none under $(Join-Path '.work' 'kept')")
    }
    else {
        $null = New-Item -ItemType Directory -Force -Path (Join-Path $Root $records)
        foreach ($name in $names) {
            $when = if ($Before -contains $name) { 'kept before this run' } else { 'kept during this run' }
            $failed = $null
            Copy-Item -LiteralPath (Join-Path $kept $name) -Destination (Join-Path $Root $records) -Recurse -Force -ErrorAction SilentlyContinue -ErrorVariable failed
            if ($failed) {
                $said.Add("kept folder $name, $when, could not be copied whole to $(Join-Path $records $name): $($failed[0].Exception.Message)")
            }
            else {
                $said.Add("kept folder copied: $name, $when, to $(Join-Path $records $name)")
            }
        }
    }

    $said | Write-Host
    $bytes = [System.Text.Encoding]::UTF8.GetBytes(($said -join "`n") + "`n")
    $stream = [System.IO.File]::Open($Log, [System.IO.FileMode]::Append, [System.IO.FileAccess]::Write, [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
    try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
}

# ⚠️ THE INSTALLER LOCK, BEFORE THE FIRST RUN'S CLEARANCE SNAPSHOT AND LET GO AFTER
# THE LAST -- Q291, the maintainer's words verbatim: "Q291 a". Held across all
# three runs, so no other holder can slip in between two of them; see
# Invoke-OrdinaryGate.ps1 for the rest.
$token = & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Take -HolderPid $PID
if ($LASTEXITCODE -ne 0) {
    Write-Host 'RELEASE-PS-ABORTED-ON-LOCK'
    exit 1
}
$env:BROWSERAI_INSTALLER_LOCK_HELD = $token
Write-Host "installer lock held: $token"

# ⚠️ A MACHINE THAT IS NOT CLEAN RUNS NOTHING -- 212 c, the maintainer's words
# verbatim: "212 c". See Invoke-OrdinaryGate.ps1. One snapshot before the test pack,
# under the gate's own prefix; each run still takes its own before and after. A
# reading it flags as one that must be absent stops the gate with the command that
# removes it, which the snapshot prints beside the reading.
& (Join-Path $PSScriptRoot 'Get-ClearanceSnapshot.ps1') -Tag "$Prefix-before" | Out-Null
$flagged = @(Get-Content -LiteralPath (Join-Path $root '.work' 'clearance' "$Prefix-before.txt") | Where-Object { $_ -match '<<< MUST BE ABSENT|^\s+remove with: ' })
if ($flagged.Count -gt 0) {
    Write-Host "=== CLEARANCE BEFORE $Prefix FLAGS WHAT MUST BE ABSENT - NOTHING RUNS ==="
    $flagged | Write-Host
    & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
    Write-Host 'RELEASE-PS-REFUSED-ON-CLEARANCE'
    exit 1
}

# ⚠️ THE SUITE'S INSTALLER, PACKED FROM THIS TREE UNDER THE LOCK AND BEFORE THE
# FIRST RUN -- Q287, the maintainer's words verbatim: "Q287 a". The real-installer
# arms install Releases\test-pack, which only a release cut used to write, so
# they ran the last release's hooks. `-TestPackOnly` packs it from the two
# publishes this run tests, refuses a publish that is not the tree's version,
# and touches nothing a release is made of; the release installer capability
# refuses a pack that is not those bytes. Publish the slice before starting a
# gate: this reads the publish and does not make it. Once and not three
# times, because the three runs test one publish.
#
# ⚠️ FROM THE RELEASE PUBLISH, `-FromReleasePublish` -- Q305, 2026-09-25, the
# maintainer's words: "Q305 a". A release gate follows release checklist item 7,
# which publishes the one executable (both projects until 2026-10-08) into artifacts\publish-release; the test pack is
# packed from those bytes, so the real-installer arms install what the release
# ships. The slice arms still drive the dev publishes. An ordinary gate packs from
# the dev publishes and must not pass this.
$packLog = Join-Path $root '.work' 'suite' "$Prefix-testpack.log"
# ⚠️ IN A PWSH OF ITS OWN, as the Git Bash drivers run it -- added 2026-10-11. The
# release script stops with a terminating error, and run here with `&` that error
# ended this driver as well, before the test of the exit code below and outside the
# `finally` that lets the lock go: the log had no abort line, and the lock named a pid
# that was gone until the next take found it stale.
& pwsh -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'New-Release.ps1') -TestPackOnly -FromReleasePublish *> $packLog
if ($LASTEXITCODE -ne 0) {
    Get-Content -LiteralPath $packLog -Tail 20 | Write-Host
    & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
    Write-Host 'RELEASE-PS-ABORTED-ON-TEST-PACK'
    exit 1
}
Get-Content -LiteralPath $packLog | Where-Object { $_ -match '^vpk pack of .* took' } | Write-Host

$outcome = 'RELEASE-PS-DONE'

try {
    foreach ($n in 1..$Runs) {
        $tag = "$Prefix-$n"
        Write-Host "=== RELEASE RUN $tag starting $(Get-Date -Format HH:mm:ss) ==="

        & (Join-Path $PSScriptRoot 'Get-ClearanceSnapshot.ps1') -Tag "$tag-before" | Out-Null

        $waited = 0
        while ((Get-ChildItem $scratch -Force -ErrorAction SilentlyContinue).Count -gt 0 -and $waited -lt 120) {
            Get-ChildItem $scratch -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 2
            $waited += 2
        }
        Write-Host "scratch released after ${waited}s"

        # The kept folders there before the run, and the run's copy of them made fresh, 119.
        $keptBefore = @(Get-Kept (Join-Path $root '.work' 'kept'))
        Remove-Item -LiteralPath (Join-Path $root '.work' 'suite' "$tag-kept") -Recurse -Force -ErrorAction SilentlyContinue

        $log = Join-Path $root '.work' 'suite' "$tag.log"
        $env:BROWSERAI_RELEASE_RUN = '1'
        $env:BROWSERAI_DRIVE_CASE = 'upper'
        Wait-Run -Run (Start-Run -Command ('dotnet test "' + (Join-Path $forced 'BrowserAI.slnx') + '"') -Log $log) -Log $log
        Add-Shared -Path $log -Source (Join-Path $root '.work' 'suite-coverage.txt')
        Copy-Kept -Root $root -Tag $tag -Before $keptBefore -Log $log

        & (Join-Path $PSScriptRoot 'Get-ClearanceSnapshot.ps1') -Tag "$tag-after" | Out-Null

        $difference = Compare-Object `
            (Get-Content (Join-Path $root '.work' 'clearance' "$tag-before.txt")) `
            (Get-Content (Join-Path $root '.work' 'clearance' "$tag-after.txt"))

        if ($difference) {
            Write-Host "=== CLEARANCE DIFF ON $tag - STOPPING ==="
            $difference | ForEach-Object { '{0} {1}' -f $_.SideIndicator, $_.InputObject } | Write-Host
            $outcome = 'RELEASE-PS-ABORTED-ON-CLEARANCE'
            break
        }

        Write-Host "=== RELEASE RUN $tag done $(Get-Date -Format HH:mm:ss), clearance clean ==="
    }
}
finally {
    & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
}

Write-Host $outcome
if ($outcome -ne 'RELEASE-PS-DONE') { exit 1 }
