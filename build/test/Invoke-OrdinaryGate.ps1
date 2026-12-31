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
    line before waiting on it; internals/testing.md gives the command and the reason.
    Publish the program first: this script packs and tests a publish and makes none.

.PARAMETER Tag
    Names the logs and the clearance snapshots. Defaults to `ord-ps-1`.

.EXAMPLE
    Start-Process pwsh -WindowStyle Hidden -ArgumentList '-NoProfile','-File','build/test/Invoke-OrdinaryGate.ps1' -RedirectStandardOutput .work/suite/ord-ps-1-driver.log
#>
[CmdletBinding()]
param([string] $Tag = 'ord-ps-1')

# Not 'Stop': a red run is recorded and its clearance compared like any other, before this
# script says that it failed.
$ErrorActionPreference = 'Continue'
$PSStyle.OutputRendering = 'PlainText'

$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..' '..'))

# The spelling is forced in an argument, because the test host's own folder follows the
# path `dotnet test` was handed. Changing folder does not do it: Windows answers with
# an upper-case letter.
$forced = $root.Substring(0, 1).ToUpperInvariant() + $root.Substring(1)
$null = New-Item -ItemType Directory -Force -Path (Join-Path $root '.work' 'suite')
$coverage = Join-Path $root '.work' 'suite-coverage.txt'

# The run writes to a file and this script waits for the run's process. Through a pipe
# it would wait until every process that inherited the pipe has closed it, and one that
# a test left behind would hold the gate for good. GateDriverTests runs each driver
# against a run that leaves one.
function Copy-Grown([string] $Path, [long] $From, [string] $To) {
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
        $log = [System.IO.File]::Open($To, [System.IO.FileMode]::Append, [System.IO.FileAccess]::Write, [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
        try { $log.Write($bytes, 0, $read) } finally { $log.Dispose() }
        return $From + $read
    }
    finally {
        $stream.Dispose()
    }
}

# Waits for the run's process and copies what it writes into its log and into this
# script's output as it comes.
function Wait-Run([System.Diagnostics.Process] $Run, [string] $Output, [string] $Log) {
    $copied = 0L
    while (-not $Run.HasExited) {
        $copied = Copy-Grown -Path $Output -From $copied -To $Log
        Start-Sleep -Milliseconds 500
    }
    $null = Copy-Grown -Path $Output -From $copied -To $Log
}

# Appends a file to the run's log, which somebody may be reading.
function Add-Shared([string] $Path, [string] $Source) {
    if (-not (Test-Path -LiteralPath $Source)) { return }
    $bytes = [System.IO.File]::ReadAllBytes($Source)
    $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Append, [System.IO.FileAccess]::Write, [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
    try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
}

# The run goes through cmd.exe, whose redirection hands the open file to it for both
# output streams. While any process holds that file, nobody else can write to it. So it
# is not the run's log: this script adds to the log after the run, when a process the
# run left behind may still be there.
function Start-Run([string] $Command, [string] $Output) {
    $start = [System.Diagnostics.ProcessStartInfo]::new((Join-Path $env:SystemRoot 'System32' 'cmd.exe'))
    $start.Arguments = '/d /s /c "' + $Command + ' > "' + $Output + '" 2>&1"'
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

# One reading of this PC, as its text, or $null when it was not made. In a process of its
# own, whose exit code says so. What it says about that goes to its standard error, and the
# log of this script has only what stands on standard output.
function Read-Clearance([string] $Tag) {
    $said = @(& pwsh -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'Get-ClearanceSnapshot.ps1') -Tag $Tag 2>&1 | Where-Object { $_ -is [System.Management.Automation.ErrorRecord] })
    if ($LASTEXITCODE -ne 0) {
        $said | ForEach-Object { Write-Host "$_" }
        return $null
    }
    try { $text = [System.IO.File]::ReadAllText((Join-Path $root '.work' 'clearance' "$Tag.txt")) } catch { return $null }
    if ($text.Trim().Length -eq 0) { return $null }
    return $text
}

# Why nothing may run after a before snapshot, as lines, or nothing. The snapshots before
# and after a run are compared, and something left behind would stand in both and compare
# equal.
function Get-Refusal([string] $Tag, $Text) {
    if ($null -eq $Text) { return "=== CLEARANCE BEFORE $Tag COULD NOT BE READ - NOTHING RUNS ===" }
    $flagged = @($Text -split "`n" | Where-Object { $_ -match '<<< MUST BE ABSENT|^\s+remove with: ' })
    if ($flagged.Count -gt 0) {
        "=== CLEARANCE BEFORE $Tag FLAGS WHAT MUST BE ABSENT - NOTHING RUNS ==="
        $flagged
    }
}

# What a run changed, as lines, or nothing. The two snapshots are compared as they are, in
# case and in order; Compare-Object alone overlooks both and only shows where.
function Get-Difference([string] $Tag, $Before, $After) {
    if ($null -eq $After) { return "=== CLEARANCE AFTER $Tag COULD NOT BE READ - STOPPING ===" }
    if ([string]::Equals($Before, $After, [System.StringComparison]::Ordinal)) { return }
    "=== CLEARANCE DIFF ON $Tag - STOPPING ==="
    $lines = @(Compare-Object ($Before -split "`n") ($After -split "`n") -CaseSensitive)
    if ($lines.Count -eq 0) { $lines = @(Compare-Object ($Before -split "`n") ($After -split "`n") -CaseSensitive -SyncWindow 0) }
    $lines | ForEach-Object { '{0} {1}' -f $_.SideIndicator, $_.InputObject }
}

# Removes the coverage block of an earlier run, which would otherwise end up in the log of
# a run that wrote none. The answer is why it could not, or nothing.
function Remove-Coverage {
    try { [System.IO.File]::Delete($coverage) }
    catch { "=== THE COVERAGE BLOCK OF AN EARLIER RUN COULD NOT BE REMOVED - NOTHING RUNS: $($_.Exception.GetBaseException().Message) ===" }
}

# Whether the coverage block is there and is a whole run's. A test starts test hosts of its
# own, which run one test each and write such a block too. This row tells theirs from the run's.
function Test-Coverage {
    try { return [System.IO.File]::ReadAllText($coverage) -cmatch '(?m)^  filter +FULL RUN ' } catch { return $false }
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

# A PC with something left on it runs nothing.
$before = Read-Clearance "$Tag-before"
$refusal = @(Get-Refusal $Tag $before)
if ($refusal.Count -gt 0) {
    $refusal | Write-Host
    & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
    Write-Host 'ORDINARY-PS-REFUSED-ON-CLEARANCE'
    exit 1
}

# The installer tests install Releases\test-pack, so it is packed from the publish this
# run tests.
$packLog = Join-Path $root '.work' 'suite' "$Tag-testpack.log"
# In a process of its own: the release script stops with a terminating error, which
# would end this script as well, before it can say so and let the lock go.
& pwsh -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot '..' 'release' 'New-Release.ps1') -TestPackOnly *> $packLog
if ($LASTEXITCODE -ne 0) {
    Get-Content -LiteralPath $packLog -Tail 20 | Write-Host
    & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
    Write-Host 'ORDINARY-PS-ABORTED-ON-TEST-PACK'
    exit 1
}
Get-Content -LiteralPath $packLog | Where-Object { $_ -match '^vpk pack of .* took' } | Write-Host

$stopped = @()
$ended = $false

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

    $stale = @(Remove-Coverage)
    if ($stale.Count -gt 0) {
        $stale | Write-Host
        $stopped += 'ORDINARY-PS-ABORTED-ON-COVERAGE'
    }
    else {
        $log = Join-Path $root '.work' 'suite' "$Tag.log"
        $output = Join-Path $root '.work' 'suite' "$Tag-output.txt"
        $null = New-Item -ItemType File -Force -Path $log
        # What an earlier run under this tag wrote would be copied before cmd.exe empties it.
        [System.IO.File]::Delete($output)
        $env:BROWSERAI_DRIVE_CASE = 'upper'
        $run = Start-Run -Command ('dotnet test "' + (Join-Path $forced 'BrowserAI.slnx') + '"') -Output $output
        Wait-Run -Run $run -Output $output -Log $log

        # The coverage block goes to .work\suite-coverage.txt and never into the output of
        # `dotnet test`. Appended, so that each run's log holds its own.
        Add-Shared -Path $log -Source $coverage
        # What was slow and still green stands in the block. It is shown here too, because nobody opens the
        # log of a green run. No run is red because of it.
        Select-String -LiteralPath $coverage -Pattern '^  (asked again|longest waits|grew most) ' -CaseSensitive -ErrorAction SilentlyContinue |
            ForEach-Object { $_.Line } | Write-Host
        Copy-Kept -Root $root -Tag $Tag -Before $keptBefore -Log $log

        # Whatever the run did, its records are kept and the PC is looked at first.
        if ($run.ExitCode -ne 0) {
            Write-Host "=== ORDINARY RUN $Tag FAILED: dotnet test ended with exit code $($run.ExitCode) ==="
            $stopped += 'ORDINARY-PS-FAILED'
        }
        elseif (-not (Test-Coverage)) {
            Write-Host "=== ORDINARY RUN $Tag FAILED: it left no coverage block of a whole run ==="
            $stopped += 'ORDINARY-PS-FAILED'
        }

        $difference = @(Get-Difference $Tag $before (Read-Clearance "$Tag-after"))
        if ($difference.Count -gt 0) {
            $difference | Write-Host
            $stopped += 'ORDINARY-PS-ABORTED-ON-CLEARANCE'
        }

        if ($stopped.Count -eq 0) {
            Write-Host "=== ORDINARY RUN $Tag done $(Get-Date -Format HH:mm:ss), clearance clean ==="
        }
    }
    $ended = $true
}
finally {
    & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
}

# An error in this script leaves the block above early, and this script goes on after it.
if (-not $ended) { $stopped += 'ORDINARY-PS-ABORTED-ON-ERROR' }

if ($stopped.Count -gt 0) {
    $stopped | Write-Host
    exit 1
}
Write-Host 'ORDINARY-PS-DONE'
