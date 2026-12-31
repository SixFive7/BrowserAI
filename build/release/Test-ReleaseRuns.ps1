# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Refuses to push a release whose commit and files do not have three green test runs
    from each shell.

.DESCRIPTION
    The two release gates write a line for each green run into
    .work/suite/release-runs.txt: the commit, the shell, the name of the run, the time,
    the counts, the digests of the files in Releases that the release publishes, and the
    name of the file with the times of its tests, when it could keep them. This script
    counts the whole lines of one commit and of the files that lie there now. A run
    of another commit says nothing about this one, and neither does a run of an earlier
    pack of the same commit, which is another program: Get-PackageDigest.ps1.

    When the runs are there it also says which tests took longer than in the release
    before, with Compare-ReleaseTimes.ps1. That refuses nothing.

    It stands in front of the push in internals/releasing.md, because no run can count
    itself: the last of the six ends after its own tests. A pushed tag stays, so it also
    says which of the files is missing. The package has to be there under the name that
    the feed has for it, which is the name that it is uploaded and asked for by.

.PARAMETER Commit
    The commit that is released, in full. Defaults to HEAD.

.PARAMETER Record
    The file to read. Defaults to .work/suite/release-runs.txt.

.PARAMETER Releases
    The folder with the files that are released. Defaults to Releases at the root.

.OUTPUTS
    The runs it counted, when the release may go on. A refusal is a non-zero exit and a
    message with every reason.
#>
[CmdletBinding()]
param([string] $Commit, [string] $Record, [string] $Releases)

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

if (-not $Releases) { $Releases = Join-Path $root 'Releases' }

$feed = Join-Path $Releases 'releases.win.json'
$packages = @(if (Test-Path -LiteralPath $feed -PathType Leaf) { (Get-Content -LiteralPath $feed -Raw | ConvertFrom-Json).Assets.FileName })

foreach ($name in @('BrowserAI.exe', 'releases.win.json') + $packages) {
    if (-not (Test-Path -LiteralPath (Join-Path $Releases $name) -PathType Leaf)) {
        Write-Error "$name is not in '$Releases', and the release publishes it. Step 4 of internals/releasing.md makes it, with a new package, which needs six test runs of its own."
        exit 1
    }
}

$package = & (Join-Path $PSScriptRoot 'Get-PackageDigest.ps1') -Releases $Releases

if (-not $package) {
    Write-Error "There is no full package in '$Releases', so there is nothing that a test run could have tested. Step 4 of internals/releasing.md makes it."
    exit 1
}

# Every line once: a run that was written down twice is one run.
$lines = @(if (Test-Path -LiteralPath $Record -PathType Leaf) { Get-Content -LiteralPath $Record | Sort-Object -Unique -CaseSensitive })
$short = [System.Collections.Generic.List[string]]::new()
$times = [System.Collections.Generic.List[string]]::new()

foreach ($shell in 'PowerShell', 'GitBash') {
    $runs = @($lines | Where-Object { $_ -cmatch "^$Commit $shell \S+ \S+Z total \d+ failed 0 skipped 0 package $package( times \S+)?$" })
    $runs | Write-Output
    $runs | ForEach-Object { if ($_ -cmatch ' times (\S+)$') { $times.Add($Matches[1]) } }
    if ($runs.Count -lt 3) { $short.Add("$($runs.Count) of 3 from $shell") }
}

if ($short.Count -gt 0) {
    Write-Error "Commit $Commit does not have its six green test runs: $($short -join ', '), by '$Record'. Only runs with the very files that are in '$Releases' now count. Push nothing before it has them: step 5 of internals/releasing.md says how they are made."
    exit 1
}

# A comparison that fails holds no release up: it is for reading.
try {
    $version = $packages | ForEach-Object { if ($_ -cmatch '-(\d+\.\d+\.\d+.*)-full\.nupkg$') { $Matches[1] } } | Select-Object -First 1
    & (Join-Path $PSScriptRoot 'Compare-ReleaseTimes.ps1') -Commit $Commit -Version $version -Files $times `
        -Times (Join-Path (Split-Path -Path $Record) 'times') -Archive (Join-Path $Releases 'archive')
}
catch { Write-Output "The times of this release were not compared: $($_.Exception.Message)" }

exit 0
