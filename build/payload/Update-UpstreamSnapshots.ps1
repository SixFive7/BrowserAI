# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Makes the four upstream snapshots again and compares them with the committed ones.

.DESCRIPTION
    The build runs this whenever the payload or a snapshot changed:

        tools-list.json      a tool added, removed or renamed, or a schema changed
        cli-help.txt         a command line switch that came or went
        config-schema.d.ts   a configuration key renamed or removed, which Playwright
                             accepts without a word because it checks no key
        browsers.json        another browser revision

    A difference exits non-zero and prints the diff. Accepting one is taking a new
    upstream version, for which internals/upstream-review.md is the procedure.

    upstream-snapshots.mjs says what upstream says, and this script says whether it is
    what was committed. One program for both could only agree with itself.

.PARAMETER Accept
    Overwrite the committed snapshots, after the review.

.PARAMETER PayloadRoot
    The payload, made by Build-Payload.ps1. Ignored by git.

.PARAMETER SnapshotRoot
    Where the committed snapshots are.

.PARAMETER ScratchRoot
    Where the new copies and the diff are written.

.EXAMPLE
    pwsh -File build/payload/Update-UpstreamSnapshots.ps1

.EXAMPLE
    pwsh -File build/payload/Update-UpstreamSnapshots.ps1 -Accept
#>
[CmdletBinding()]
param(
    [switch] $Accept,
    [string] $PayloadRoot = (Join-Path $PSScriptRoot '..' '..' 'payload'),
    [string] $SnapshotRoot = (Join-Path $PSScriptRoot '..' '..' 'upstream' 'snapshots'),
    [string] $ScratchRoot = (Join-Path $PSScriptRoot '..' '..' '.work' 'upstream-snapshots')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$PSNativeCommandUseErrorActionPreference = $false
# This output becomes the build's error message, where colour codes are noise.
$PSStyle.OutputRendering = 'PlainText'

$PayloadRoot = [System.IO.Path]::GetFullPath($PayloadRoot)
$SnapshotRoot = [System.IO.Path]::GetFullPath($SnapshotRoot)
$ScratchRoot = [System.IO.Path]::GetFullPath($ScratchRoot)

# The four by name; a fifth file in the folder is reported below.
$snapshots = @('tools-list.json', 'cli-help.txt', 'config-schema.d.ts', 'browsers.json')

$nodeExe = Join-Path $PayloadRoot 'node' 'node.exe'
$generator = Join-Path $PSScriptRoot 'upstream-snapshots.mjs'
$generated = Join-Path $ScratchRoot 'generated'

if (-not (Test-Path -LiteralPath $nodeExe)) {
    throw "No payload at $PayloadRoot. Run build/payload/Build-Payload.ps1 -FromLock first; the snapshots are generated from what it resolved, and there is nothing honest to compare without it."
}

New-Item -ItemType Directory -Force -Path $ScratchRoot | Out-Null
Remove-Item -LiteralPath $generated -Recurse -Force -ErrorAction SilentlyContinue

& $nodeExe $generator --payload $PayloadRoot --out $generated --scratch (Join-Path $ScratchRoot 'run')
if ($LASTEXITCODE -ne 0) {
    throw "build/payload/upstream-snapshots.mjs exited $LASTEXITCODE."
}

# ---------------------------------------------------------------------------
# Compare
# ---------------------------------------------------------------------------

function Get-FileSha256 {
    param([Parameter(Mandatory)][string] $Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

# A diff by git where there is one, and a plain comparison where there is none, so that
# a PC without git still gets an answer.
function Get-RenderedDiff {
    param(
        [AllowEmptyString()][string] $Committed = '',
        [Parameter(Mandatory)][string] $Generated)

    if (-not $Committed) {
        return '  (no committed copy exists)'
    }

    # The first one: Git for Windows puts git.exe on the PATH twice.
    $git = Get-Command 'git' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($git) {
        $output = & $git.Source -c 'core.autocrlf=false' diff --no-index --no-color --unified=3 -- $Committed $Generated 2>&1
        if ($output) {
            return ($output | Out-String).TrimEnd()
        }
    }

    $left = Get-Content -LiteralPath $Committed
    $right = Get-Content -LiteralPath $Generated
    return (Compare-Object -ReferenceObject $left -DifferenceObject $right |
        ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" } |
        Out-String).TrimEnd()
}

$differences = @()

foreach ($name in $snapshots) {
    $committedPath = Join-Path $SnapshotRoot $name
    $generatedPath = Join-Path $generated $name

    if (-not (Test-Path -LiteralPath $generatedPath)) {
        throw "The generator produced no $name. That is a defect in build/payload/upstream-snapshots.mjs, not an upstream change."
    }

    if ((Get-FileSha256 $committedPath) -eq (Get-FileSha256 $generatedPath)) {
        continue
    }

    $differences += [pscustomobject]@{
        Name      = $name
        Committed = (Test-Path -LiteralPath $committedPath) ? $committedPath : $null
        Generated = $generatedPath
    }
}

# A file nothing makes is a file nothing compares.
$unexpected = @(Get-ChildItem -LiteralPath $SnapshotRoot -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -notin $snapshots } |
    ForEach-Object { $_.Name })

# ---------------------------------------------------------------------------
# Accept, or fail with the diff
# ---------------------------------------------------------------------------

if ($Accept) {
    New-Item -ItemType Directory -Force -Path $SnapshotRoot | Out-Null
    foreach ($name in $snapshots) {
        Copy-Item -LiteralPath (Join-Path $generated $name) -Destination (Join-Path $SnapshotRoot $name) -Force
    }

    if ($differences.Count -eq 0) {
        Write-Host 'All four snapshots already matched. Nothing was adopted.'
    }
    else {
        Write-Host "Accepted $($differences.Count) changed snapshot(s): $($differences.Name -join ', ')"
        Write-Host 'This is an adoption. internals/upstream-review.md governs what has to be recorded in upstream/upstream-review.json.'
    }
    exit 0
}

if ($differences.Count -eq 0 -and $unexpected.Count -eq 0) {
    Write-Host "Upstream snapshots match ($($snapshots.Count) files)."
    exit 0
}

$report = [System.Text.StringBuilder]::new()
[void]$report.AppendLine('UPSTREAM SNAPSHOT MISMATCH. What the resolved payload produces is not what is committed.')
[void]$report.AppendLine('')
[void]$report.AppendLine('This is an upstream change, not a stale file to overwrite. Read internals/upstream-review.md,')
[void]$report.AppendLine('adjudicate what moved, then: pwsh -File build/payload/Update-UpstreamSnapshots.ps1 -Accept')
[void]$report.AppendLine('')

foreach ($difference in $differences) {
    [void]$report.AppendLine("--- $($difference.Name) ---")
    [void]$report.AppendLine((Get-RenderedDiff -Committed $difference.Committed -Generated $difference.Generated))
    [void]$report.AppendLine('')
}

foreach ($name in $unexpected) {
    [void]$report.AppendLine("--- $name ---")
    [void]$report.AppendLine('  Present in upstream/snapshots/ and produced by nothing. Nothing diffs it, so it is not a snapshot.')
    [void]$report.AppendLine('')
}

$reportPath = Join-Path $ScratchRoot 'diff.txt'
Set-Content -LiteralPath $reportPath -Value $report.ToString() -Encoding utf8NoBOM
[void]$report.AppendLine("Full diff also written to $reportPath")

Write-Output $report.ToString()
exit 1
