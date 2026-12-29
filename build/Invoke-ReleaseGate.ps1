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

    It stops at the first difference in the clearance: a run that changed something of
    this user's install leaves the next one a changed PC to test on.

    internals/RELEASING.md says when it runs and internals/TESTING.md how.

.PARAMETER Runs
    How many. Three is the gate; one is for a run that is made again.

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

# Forced in an argument; see Invoke-OrdinaryGate.ps1.
$forced = $root.Substring(0, 1).ToUpperInvariant() + $root.Substring(1)
$null = New-Item -ItemType Directory -Force -Path (Join-Path $root '.work' 'suite')
$scratch = Join-Path $root '.work' 'test-scratch'

# The run writes to a file and this script waits for the run's process, never for the
# end of a pipe; see Invoke-OrdinaryGate.ps1.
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

# The installer lock, held across all runs so that nobody installs between two of them.
$token = & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Take -HolderPid $PID
if ($LASTEXITCODE -ne 0) {
    Write-Host 'RELEASE-PS-ABORTED-ON-LOCK'
    exit 1
}
$env:BROWSERAI_INSTALLER_LOCK_HELD = $token
Write-Host "installer lock held: $token"

# A PC with something left on it runs nothing; see Invoke-OrdinaryGate.ps1. Each run
# still takes its own snapshots.
& (Join-Path $PSScriptRoot 'Get-ClearanceSnapshot.ps1') -Tag "$Prefix-before" | Out-Null
$flagged = @(Get-Content -LiteralPath (Join-Path $root '.work' 'clearance' "$Prefix-before.txt") | Where-Object { $_ -match '<<< MUST BE ABSENT|^\s+remove with: ' })
if ($flagged.Count -gt 0) {
    Write-Host "=== CLEARANCE BEFORE $Prefix FLAGS WHAT MUST BE ABSENT - NOTHING RUNS ==="
    $flagged | Write-Host
    & (Join-Path $PSScriptRoot 'InstallerLock.ps1') -Release -HolderPid $PID | Out-Null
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

        # What was kept before this run, and a fresh folder for its own copies.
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
