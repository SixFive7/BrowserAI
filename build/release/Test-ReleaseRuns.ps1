# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Refuses to push a release whose commit does not have three green test runs from
    each shell.

.DESCRIPTION
    The two release gates write a line for each green run into
    .work/suite/release-runs.txt: the commit, the shell, the name of the run, the time
    and the counts. This script counts the lines of one commit. A run of another commit
    says nothing about this one.

    It stands in front of the push in internals/releasing.md, because no run can count
    itself: the last of the six ends after its own tests.

.PARAMETER Commit
    The commit that is released, in full. Defaults to HEAD.

.PARAMETER Record
    The file to read. Defaults to .work/suite/release-runs.txt.

.OUTPUTS
    The runs it counted, when the release may go on. A refusal is a non-zero exit and a
    message with every reason.
#>
[CmdletBinding()]
param([string] $Commit, [string] $Record)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSStyle.OutputRendering = 'PlainText'
$ErrorView = 'NormalView'

$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..' '..'))

if (-not $Commit) {
    $Commit = & git -C $root rev-parse HEAD
    if ($LASTEXITCODE -ne 0) {
        Write-Error "git could not say which commit '$root' is at, so the test runs of this release cannot be counted."
        exit 1
    }
}

if (-not $Record) {
    $Record = Join-Path $root '.work' 'suite' 'release-runs.txt'
}

$lines = @(if (Test-Path -LiteralPath $Record -PathType Leaf) { Get-Content -LiteralPath $Record })
$short = [System.Collections.Generic.List[string]]::new()

foreach ($shell in 'PowerShell', 'GitBash') {
    $runs = @($lines | Where-Object { $_.StartsWith("$Commit $shell ", [System.StringComparison]::Ordinal) })
    $runs | Write-Output
    if ($runs.Count -lt 3) { $short.Add("$($runs.Count) of 3 from $shell") }
}

if ($short.Count -gt 0) {
    Write-Error "Commit $Commit does not have its six green test runs: $($short -join ', '), by '$Record'. Push nothing before it has them: step 5 of internals/releasing.md says how they are made."
    exit 1
}

exit 0
