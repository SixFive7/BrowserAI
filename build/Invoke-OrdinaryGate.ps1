# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    The PowerShell half of the ordinary gate: one full run of the suite with an
    upper-case drive letter.

.DESCRIPTION
    A gate has two halves because a path reaches BrowserAI with either spelling of the
    drive letter. This half gives the test host `C:\...` and declares `upper`; the Git
    Bash half gives it `c:\...` and declares `lower`.
    SuiteCoverageTests.TheRunReportsTheDriveLetterSpellingItActuallyReceived fails a run
    that did not get what it declared. One script for both would run the same half twice,
    so each keeps its own.

    BROWSERAI_RELEASE_RUN stays unset here: Invoke-ReleaseGate.ps1 is the release's.

    Start it detached with its output in a file, and read that file for the `starting`
    line before waiting on it; internals/TESTING.md gives the command and the reason.
    Publish the program first: this script packs and tests a publish and makes none.

.PARAMETER Tag
    Names the logs and the clearance snapshots. Defaults to `ord-ps-1`.

.EXAMPLE
    Start-Process pwsh -WindowStyle Hidden -ArgumentList '-NoProfile','-File','build/Invoke-OrdinaryGate.ps1' -RedirectStandardOutput .work/suite/ord-ps-1-driver.log
#>
[CmdletBinding()]
param([string] $Tag = 'ord-ps-1')

# Not 'Stop': a red run is recorded and its clearance compared like any other.
$ErrorActionPreference = 'Continue'
$PSStyle.OutputRendering = 'PlainText'

$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

# The spelling is forced in an argument, because the test host's own folder follows the
# path `dotnet test` was handed. Changing folder does not do it: Windows answers with
# an upper-case letter.
$forced = $root.Substring(0, 1).ToUpperInvariant() + $root.Substring(1)
$null = New-Item -ItemType Directory -Force -Path (Join-Path $root '.work' 'suite')

# The run writes to a file and this script waits for the run's process. Through a pipe
# it would wait until every process that inherited the pipe has closed it, and one that
# a test left behind would hold the gate for good. GateDriverTests runs each driver
# against a run that leaves one.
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

# Waits for the run's process and copies its log into this script's output as it grows.
function Wait-Run([System.Diagnostics.Process] $Run, [string] $Log) {
    $copied = 0L
    while (-not $Run.HasExited) {
        $copied = Copy-Grown -Path $Log -From $copied
        Start-Sleep -Milliseconds 500
    }
    $null = Copy-Grown -Path $Log -From $copied
}

# Appends a file to the run's log, which a process the run left behind may still hold
# open, so it is shared for everything.
function Add-Shared([string] $Path, [string] $Source) {
    if (-not (Test-Path -LiteralPath $Source)) { return }
    $bytes = [System.IO.File]::ReadAllBytes($Source)
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Append, [System.IO.FileAccess]::Write, [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
    try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
}

# The run goes through cmd.exe, whose redirection hands the open log to it for both
# output streams.
function Start-Run([string] $Command, [string] $Log) {
    $start = [System.Diagnostics.ProcessStartInfo]::new((Join-Path $env:SystemRoot 'System32' 'cmd.exe'))
    $start.Arguments = '/d /s /c "' + $Command + ' > "' + $Log + '" 2>&1"'
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    return [System.Diagnostics.Process]::Start($start)
}

# A red test moves its scratch folder to .work\kept\ (Harness/KeptOnRed.cs), out of
# reach of the clearing at the start of a run. After the run each one is copied to
# .work\suite\<tag>-kept\ and named in the run's log.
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

Write-Host "=== ORDINARY RUN $Tag starting $(Get-Date -Format HH:mm:ss) ==="

# The installer lock, from before the first clearance snapshot to after the last. The
# suite takes the same lock; the token tells the test host who holds it.
$token = & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Take -HolderPid $PID
if ($LASTEXITCODE -ne 0) {
    Write-Host 'ORDINARY-PS-ABORTED-ON-LOCK'
    exit 1
}
$env:BROWSERAI_INSTALLER_LOCK_HELD = $token
Write-Host "installer lock held: $token"

# A PC with something left on it runs nothing. The snapshots before and after a run are
# compared, and something left behind would stand in both and compare equal.
& (Join-Path $PSScriptRoot 'Get-ClearanceSnapshot.ps1') -Tag "$Tag-before" | Out-Null
$flagged = @(Get-Content -LiteralPath (Join-Path $root '.work' 'clearance' "$Tag-before.txt") | Where-Object { $_ -match '<<< MUST BE ABSENT|^\s+remove with: ' })
if ($flagged.Count -gt 0) {
    Write-Host "=== CLEARANCE BEFORE $Tag FLAGS WHAT MUST BE ABSENT - NOTHING RUNS ==="
    $flagged | Write-Host
    & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
    Write-Host 'ORDINARY-PS-REFUSED-ON-CLEARANCE'
    exit 1
}

# The installer tests install Releases\test-pack, so it is packed from the publish this
# run tests.
$packLog = Join-Path $root '.work' 'suite' "$Tag-testpack.log"
# In a process of its own: the release script stops with a terminating error, which
# would end this script as well, before it can say so and let the lock go.
& pwsh -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'New-Release.ps1') -TestPackOnly *> $packLog
if ($LASTEXITCODE -ne 0) {
    Get-Content -LiteralPath $packLog -Tail 20 | Write-Host
    & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
    Write-Host 'ORDINARY-PS-ABORTED-ON-TEST-PACK'
    exit 1
}
Get-Content -LiteralPath $packLog | Where-Object { $_ -match '^vpk pack of .* took' } | Write-Host

$outcome = 'ORDINARY-PS-DONE'

try {
    # A test host that has printed its summary can still hold files open, so the scratch
    # folder is waited for and not the summary.
    $scratch = Join-Path $root '.work' 'test-scratch'
    $waited = 0
    while ((Get-ChildItem $scratch -Force -ErrorAction SilentlyContinue).Count -gt 0 -and $waited -lt 120) {
        Get-ChildItem $scratch -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
        $waited += 2
    }
    Write-Host "scratch released after ${waited}s"

    # What was kept before this run, and a fresh folder for its own copies.
    $keptBefore = @(Get-Kept (Join-Path $root '.work' 'kept'))
    Remove-Item -LiteralPath (Join-Path $root '.work' 'suite' "$Tag-kept") -Recurse -Force -ErrorAction SilentlyContinue

    $log = Join-Path $root '.work' 'suite' "$Tag.log"
    $env:BROWSERAI_DRIVE_CASE = 'upper'
    Wait-Run -Run (Start-Run -Command ('dotnet test "' + (Join-Path $forced 'BrowserAI.slnx') + '"') -Log $log) -Log $log

    # The coverage block goes to .work\suite-coverage.txt and never into the output of
    # `dotnet test`. Appended, so that each run's log holds its own.
    Add-Shared -Path $log -Source (Join-Path $root '.work' 'suite-coverage.txt')
    Copy-Kept -Root $root -Tag $Tag -Before $keptBefore -Log $log

    & (Join-Path $PSScriptRoot 'Get-ClearanceSnapshot.ps1') -Tag "$Tag-after" | Out-Null

    $difference = Compare-Object `
        (Get-Content (Join-Path $root '.work' 'clearance' "$Tag-before.txt")) `
        (Get-Content (Join-Path $root '.work' 'clearance' "$Tag-after.txt"))

    if ($difference) {
        Write-Host "=== CLEARANCE DIFF ON $Tag - STOPPING ==="
        $difference | ForEach-Object { '{0} {1}' -f $_.SideIndicator, $_.InputObject } | Write-Host
        $outcome = 'ORDINARY-PS-ABORTED-ON-CLEARANCE'
    }
    else {
        Write-Host "=== ORDINARY RUN $Tag done $(Get-Date -Format HH:mm:ss), clearance clean ==="
    }
}
finally {
    & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
}

Write-Host $outcome
if ($outcome -ne 'ORDINARY-PS-DONE') { exit 1 }
