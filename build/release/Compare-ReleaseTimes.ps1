# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Says which tests took longer in the runs of this release than in those of the last.

.DESCRIPTION
    Every full test run writes the time of each of its tests into .work/suite/times, a run
    that fails and a run of an earlier pack too. For each test this takes the best of the
    runs that count for the release, because a busy PC only adds time, and compares it
    with the best of the release before. How much slower the
    whole was is taken out first, as SuiteTimes does in one run. What is left is a
    ranking for a person: nothing is refused, because no time is wrong by itself.

    The best times of this release are written beside its package in the archive, where
    the next release finds them. They are one PC's, so they are not in the folder with
    the files that are committed.

.PARAMETER Commit
    The commit that is released, in full.

.PARAMETER Version
    The version that is released.

.PARAMETER Ended
    When each run that counts had ended, as the record of the green runs has it.

.PARAMETER Times
    The folder with the times of the runs.

.PARAMETER Archive
    The folder with the packages of the releases, and with their times.

.OUTPUTS
    One line for the whole, and one for each of the ten tests that grew most.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Commit,
    [Parameter(Mandatory)] [semver] $Version,
    [Parameter(Mandatory)] [string[]] $Ended,
    [Parameter(Mandatory)] [string] $Times,
    [Parameter(Mandatory)] [string] $Archive
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# The best time of each test over a number of files. A name that two cases of one run share
# counts with the longest of the two.
function Get-Best([string[]] $Path) {
    $best = [System.Collections.Generic.Dictionary[string, double]]::new([System.StringComparer]::Ordinal)
    foreach ($file in $Path) {
        $run = [System.Collections.Generic.Dictionary[string, double]]::new([System.StringComparer]::Ordinal)
        foreach ($line in [System.IO.File]::ReadAllLines($file)) {
            $fields = $line.Split("`t")
            $took = 0.0
            if ($fields.Count -ne 3 -or -not [double]::TryParse($fields[2], 'AllowDecimalPoint', [cultureinfo]::InvariantCulture, [ref] $took)) { continue }
            if (-not $run.ContainsKey($fields[0]) -or $run[$fields[0]] -lt $took) { $run[$fields[0]] = $took }
        }
        foreach ($test in $run.Keys) {
            if (-not $best.ContainsKey($test) -or $best[$test] -gt $run[$test]) { $best[$test] = $run[$test] }
        }
    }
    return $best
}

function Get-Seconds([double] $Milliseconds) { return ($Milliseconds / 1000).ToString('0.#', [cultureinfo]::InvariantCulture) + ' s' }

# A file has the moment in its name at which the first test of its run began, and a run is recorded once it
# is over. One run at a time is on the PC, so the last file from before that record is the run's own.
$files = @(if (Test-Path -LiteralPath $Times -PathType Container) { Get-ChildItem -LiteralPath $Times -File -Filter "*-$Commit-release.tsv" | Sort-Object -Property Name })
$runs = @(-split $Ended | ForEach-Object {
        $over = $_ -creplace '[-:]', ''
        $files | Where-Object { [string]::CompareOrdinal($_.Name, 0, $over, 0, $over.Length) -le 0 } | Select-Object -Last 1
    } | ForEach-Object FullName | Sort-Object -Unique)
if ($runs.Count -eq 0) {
    Write-Output "The times of this release were not compared: no run of commit $Commit that counts has left any in '$Times'."
    return
}

$mine = Get-Best $runs
$null = New-Item -ItemType Directory -Force -Path $Archive
[System.IO.File]::WriteAllLines(
    (Join-Path $Archive "BrowserAI-$Version-times.tsv"),
    [string[]] (@("test`tstart`tms") + @($mine.Keys | Sort-Object -CaseSensitive | ForEach-Object { "$_`t`t$($mine[$_].ToString('F0', [cultureinfo]::InvariantCulture))" })))

$last = Get-ChildItem -LiteralPath $Archive -File -Filter 'BrowserAI-*-times.tsv' | ForEach-Object {
    $of = $null
    if ([semver]::TryParse(($_.Name -creplace '^BrowserAI-|-times\.tsv$', ''), [ref] $of) -and $of -lt $Version) { [pscustomobject]@{ Version = $of; File = $_.FullName } }
} | Sort-Object -Property Version | Select-Object -Last 1

if (-not $last) {
    Write-Output "The times of this release are kept in '$Archive', and no earlier release has left any there to compare them with."
    return
}

$before = Get-Best @($last.File)
$known = @($mine.Keys | Where-Object { $before.ContainsKey($_) })
$then = ($known | ForEach-Object { $before[$_] } | Measure-Object -Sum).Sum
$now = ($known | ForEach-Object { $mine[$_] } | Measure-Object -Sum).Sum

if (-not $then) {
    Write-Output "The times of this release were not compared: BrowserAI $($last.Version) has no test in common with it."
    return
}

$factor = $now / $then
Write-Output "The best of $($runs.Count) runs took $($factor.ToString('0.00', [cultureinfo]::InvariantCulture)) times what BrowserAI $($last.Version) took, which the rows below leave out:"

$grown = @($known | ForEach-Object { [pscustomobject]@{ Test = $_; More = $mine[$_] - $factor * $before[$_] } } |
    Where-Object More -GT 0 | Sort-Object -Property @{ Expression = 'More'; Descending = $true }, Test | Select-Object -First 10)

foreach ($row in $grown) {
    Write-Output "  +$(Get-Seconds $row.More)  $($row.Test), $(Get-Seconds $mine[$row.Test]) and in $($last.Version) $(Get-Seconds $before[$row.Test])"
}
