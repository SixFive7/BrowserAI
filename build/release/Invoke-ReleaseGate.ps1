# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    The PowerShell half of the release gate: three full runs of the suite with an
    upper-case drive letter.

.DESCRIPTION
    Invoke-OrdinaryGate.ps1 with two differences:

      - three runs, which find a failure that shows up once in a few runs;
      - BROWSERAI_RELEASE_RUN=1, which turns every test that would skip for a missing
        capability into a failure and refuses a filtered run.

    It stops after the first run that fails, and at the first difference in the clearance:
    a run that changed something of this user's install leaves the next one a changed PC
    to test on.

    Each green run gets a line in .work/suite/release-runs.txt, with its commit, the
    package that lay in Releases and the name of the file with the times of its tests,
    which build/release/Test-ReleaseRuns.ps1 counts before a release is pushed.

    internals/releasing.md says when it runs and internals/testing.md how.

.PARAMETER Runs
    How many. Three is the gate; one is for a run that is made again.

.PARAMETER Prefix
    Names the logs, the clearance snapshots and the runs in the record, so it is one word.
    Defaults to `rel-ps`.

.EXAMPLE
    Start-Process pwsh -WindowStyle Hidden -ArgumentList '-NoProfile','-File','build/release/Invoke-ReleaseGate.ps1' -RedirectStandardOutput .work/suite/rel-ps-driver.log
#>
[CmdletBinding()]
param([int] $Runs = 3, [string] $Prefix = 'rel-ps')

$ErrorActionPreference = 'Continue'
$PSStyle.OutputRendering = 'PlainText'

if ($Prefix -match '\s') {
    "The prefix '$Prefix' is not one word, and Test-ReleaseRuns.ps1 would count none of its runs."
    exit 1
}

$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..' '..'))

# Forced in an argument; see Invoke-OrdinaryGate.ps1.
$forced = $root.Substring(0, 1).ToUpperInvariant() + $root.Substring(1)
$null = New-Item -ItemType Directory -Force -Path (Join-Path $root '.work' 'suite')
$scratch = Join-Path $root '.work' 'test-scratch'
$coverage = Join-Path $root '.work' 'suite-coverage.txt'

# The run writes to a file and this script waits for the run's process, never for the
# end of a pipe; see Invoke-OrdinaryGate.ps1.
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

# The scratch folders of red tests; see Invoke-OrdinaryGate.ps1. A folder an earlier
# run kept is copied again and named as kept before.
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

# Writes down a run that ended with 0, when its summary says too that nothing failed and
# nothing was skipped, and every file of a release was there. Of any other it says that it
# does not count.
function Add-GreenRun([string] $Commit, [string] $Package, [string] $Tag, [string] $Log) {
    $counts = @{}
    foreach ($line in Get-Content -LiteralPath $Log) {
        if ($line -match '^\s+(total|failed|skipped): (\d+)\s*$') { $counts[$Matches[1]] = $Matches[2] }
    }
    $said = "total $($counts['total']) failed $($counts['failed']) skipped $($counts['skipped'])"
    if ($counts['failed'] -ne '0' -or $counts['skipped'] -ne '0') {
        Write-Host "run $Tag does not count for the release: $said"
        return
    }
    if (-not $Package) {
        Write-Host "run $Tag does not count for the release: the package, the installer and the feed were not all in Releases when it started"
        return
    }
    # The run says itself which file has the times of its tests. One that could not keep them says none.
    $kept = Select-String -LiteralPath $coverage -Pattern '^  times kept +(\S+\.tsv)\s*$' -CaseSensitive | Select-Object -Last 1
    $times = if ($kept) { " times $($kept.Matches[0].Groups[1].Value)" }
    $at = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture)
    $record = Join-Path $root '.work' 'suite' 'release-runs.txt'
    # On a line of its own, also behind one that was never finished: only whole lines count.
    $end = if ([System.IO.File]::Exists($record) -and [System.IO.File]::ReadAllText($record) -notmatch '(^|\n)\z') { "`r`n" }
    # A line that cannot be written stops the gate, where Add-Content would let it go on.
    [System.IO.File]::AppendAllText($record, "$end$Commit PowerShell $Tag $at $said package $Package$times`r`n")
}

# The clearance and the coverage block; see Invoke-OrdinaryGate.ps1.
function Read-Clearance([string] $Tag) {
    $said = @(& pwsh -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot '..' 'test' 'Get-ClearanceSnapshot.ps1') -Tag $Tag 2>&1 | Where-Object { $_ -is [System.Management.Automation.ErrorRecord] })
    if ($LASTEXITCODE -ne 0) {
        $said | ForEach-Object { Write-Host "$_" }
        return $null
    }
    try { $text = [System.IO.File]::ReadAllText((Join-Path $root '.work' 'clearance' "$Tag.txt")) } catch { return $null }
    if ($text.Trim().Length -eq 0) { return $null }
    return $text
}

function Get-Refusal([string] $Tag, $Text) {
    if ($null -eq $Text) { return "=== CLEARANCE BEFORE $Tag COULD NOT BE READ - NOTHING RUNS ===" }
    $flagged = @($Text -split "`n" | Where-Object { $_ -match '<<< MUST BE ABSENT|^\s+remove with: ' })
    if ($flagged.Count -gt 0) {
        "=== CLEARANCE BEFORE $Tag FLAGS WHAT MUST BE ABSENT - NOTHING RUNS ==="
        $flagged
    }
}

function Get-Difference([string] $Tag, $Before, $After) {
    if ($null -eq $After) { return "=== CLEARANCE AFTER $Tag COULD NOT BE READ - STOPPING ===" }
    if ([string]::Equals($Before, $After, [System.StringComparison]::Ordinal)) { return }
    "=== CLEARANCE DIFF ON $Tag - STOPPING ==="
    $lines = @(Compare-Object ($Before -split "`n") ($After -split "`n") -CaseSensitive)
    if ($lines.Count -eq 0) { $lines = @(Compare-Object ($Before -split "`n") ($After -split "`n") -CaseSensitive -SyncWindow 0) }
    $lines | ForEach-Object { '{0} {1}' -f $_.SideIndicator, $_.InputObject }
}

function Remove-Coverage {
    try { [System.IO.File]::Delete($coverage) }
    catch { "=== THE COVERAGE BLOCK OF AN EARLIER RUN COULD NOT BE REMOVED - NOTHING RUNS: $($_.Exception.GetBaseException().Message) ===" }
}

function Test-Coverage {
    try { return [System.IO.File]::ReadAllText($coverage) -cmatch '(?m)^  filter +FULL RUN ' } catch { return $false }
}

# A run counts for the package in Releases, so the tests may look at no other one.
foreach ($elsewhere in 'BROWSERAI_RELEASE_FEED', 'BROWSERAI_RELEASE_PACKAGE') {
    if ([Environment]::GetEnvironmentVariable($elsewhere)) {
        Write-Host "$elsewhere is set, so the tests would look at another package than the one in Releases, which the runs are counted for. Unset it."
        Write-Host 'RELEASE-PS-REFUSED-ON-ENVIRONMENT'
        exit 1
    }
}

# The installer lock, held across all runs so that nobody installs between two of them.
$token = & (Join-Path $PSScriptRoot '..' 'test' 'InstallerLock.ps1') -Take -HolderPid $PID
if ($LASTEXITCODE -ne 0) {
    Write-Host 'RELEASE-PS-ABORTED-ON-LOCK'
    exit 1
}
$env:BROWSERAI_INSTALLER_LOCK_HELD = $token
Write-Host "installer lock held: $token"

# A PC with something left on it runs nothing. Each run still takes its own snapshots.
$refusal = @(Get-Refusal $Prefix (Read-Clearance "$Prefix-before"))
if ($refusal.Count -gt 0) {
    $refusal | Write-Host
    & (Join-Path $PSScriptRoot '..' 'test' 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
    Write-Host 'RELEASE-PS-REFUSED-ON-CLEARANCE'
    exit 1
}

# Packed from the release publish, so the installer tests install the bytes that ship.
# Once, because all runs test one publish.
$packLog = Join-Path $root '.work' 'suite' "$Prefix-testpack.log"
# In a process of its own: the release script stops with a terminating error, which
# would end this script as well, before it can say so and let the lock go.
& pwsh -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'New-Release.ps1') -TestPackOnly -FromReleasePublish *> $packLog
if ($LASTEXITCODE -ne 0) {
    Get-Content -LiteralPath $packLog -Tail 20 | Write-Host
    & (Join-Path $PSScriptRoot '..' 'test' 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
    Write-Host 'RELEASE-PS-ABORTED-ON-TEST-PACK'
    exit 1
}
Get-Content -LiteralPath $packLog | Where-Object { $_ -match '^vpk pack of .* took' } | Write-Host

$stopped = @()
$ended = $false

try {
    foreach ($n in 1..$Runs) {
        $tag = "$Prefix-$n"
        Write-Host "=== RELEASE RUN $tag starting $(Get-Date -Format HH:mm:ss) ==="

        $before = Read-Clearance "$tag-before"
        $refusal = @(Get-Refusal $tag $before)
        if ($refusal.Count -gt 0) {
            $refusal | Write-Host
            $stopped += 'RELEASE-PS-REFUSED-ON-CLEARANCE'
            break
        }

        $waited = 0
        while ((Get-ChildItem $scratch -Force -ErrorAction SilentlyContinue).Count -gt 0 -and $waited -lt 120) {
            Get-ChildItem $scratch -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 2
            $waited += 2
        }
        Write-Host "scratch released after ${waited}s"

        # What was kept before this run, and a fresh folder for its own copies.
        $keptBefore = @(Get-Kept (Join-Path $root '.work' 'kept'))
        Remove-Item -LiteralPath (Join-Path $root '.work' 'suite' "$tag-kept") -Recurse -Force -ErrorAction SilentlyContinue

        $stale = @(Remove-Coverage)
        if ($stale.Count -gt 0) {
            $stale | Write-Host
            $stopped += 'RELEASE-PS-ABORTED-ON-COVERAGE'
            break
        }

        $commit = & git -C $root rev-parse HEAD
        $package = & pwsh -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'Get-PackageDigest.ps1')
        $log = Join-Path $root '.work' 'suite' "$tag.log"
        $output = Join-Path $root '.work' 'suite' "$tag-output.txt"
        $null = New-Item -ItemType File -Force -Path $log
        # What an earlier run under this tag wrote would be copied before cmd.exe empties it.
        [System.IO.File]::Delete($output)
        $env:BROWSERAI_RELEASE_RUN = '1'
        $env:BROWSERAI_DRIVE_CASE = 'upper'
        $run = Start-Run -Command ('dotnet test "' + (Join-Path $forced 'BrowserAI.slnx') + '"') -Output $output
        Wait-Run -Run $run -Output $output -Log $log
        Add-Shared -Path $log -Source $coverage
        # What was slow and still green stands in the block. It is shown here too, because nobody opens the
        # log of a green run. No run is red because of it.
        Select-String -LiteralPath $coverage -Pattern '^  (asked again|longest waits|grew most) ' -CaseSensitive -ErrorAction SilentlyContinue |
            ForEach-Object { $_.Line } | Write-Host
        Copy-Kept -Root $root -Tag $tag -Before $keptBefore -Log $log

        # Whatever the run did, its records are kept and the PC is looked at first.
        if ($run.ExitCode -ne 0) {
            Write-Host "=== RELEASE RUN $tag FAILED: dotnet test ended with exit code $($run.ExitCode) ==="
            $stopped += 'RELEASE-PS-FAILED'
        }
        elseif (-not (Test-Coverage)) {
            Write-Host "=== RELEASE RUN $tag FAILED: it left no coverage block of a whole run ==="
            $stopped += 'RELEASE-PS-FAILED'
        }

        $difference = @(Get-Difference $tag $before (Read-Clearance "$tag-after"))
        if ($difference.Count -gt 0) {
            $difference | Write-Host
            $stopped += 'RELEASE-PS-ABORTED-ON-CLEARANCE'
        }

        if ($stopped.Count -gt 0) { break }

        Write-Host "=== RELEASE RUN $tag done $(Get-Date -Format HH:mm:ss), clearance clean ==="
        Add-GreenRun -Commit $commit -Package $package -Tag $tag -Log $log
    }
    $ended = $true
}
finally {
    & (Join-Path $PSScriptRoot '..' 'test' 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
}

# An error in this script leaves the block above early, and this script goes on after it.
if (-not $ended) { $stopped += 'RELEASE-PS-ABORTED-ON-ERROR' }

if ($stopped.Count -gt 0) {
    $stopped | Write-Host
    exit 1
}
Write-Host 'RELEASE-PS-DONE'
