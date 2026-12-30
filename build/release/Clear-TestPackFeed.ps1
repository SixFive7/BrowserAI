# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Clears the feed of the suite's own installer, `Releases/test-pack/`, or that of its twin
    in the folder `twin` under it.

.DESCRIPTION
    vpk refuses to pack a version that is not higher than what a feed holds. Every gate
    packs a pre-release into this feed, so when a release is cut it holds versions above
    the release, and the pack would stop after the release itself was built.

    It deletes, by name, exactly the files the next pack writes again, and never the
    folder, in which somebody may have left something. It is handed the folder and never
    works out the shipping feed or `archive/`, so a wrong argument cannot reach them. An
    absent or empty folder is no error.

.PARAMETER Directory
    The feed's folder, `Releases/test-pack` or `Releases/test-pack/twin` in a normal run.

.PARAMETER PackId
    The pack id of what is packed there: `BrowserAI.app.test`, or `BrowserAI.app` for the twin.

.PARAMETER DownloadId
    The name the two renamed files carry: `BrowserAI.test`, or `BrowserAI` for the twin.

.PARAMETER Channel
    The Velopack channel, which is part of two of the names.

.EXAMPLE
    ./Clear-TestPackFeed.ps1 -Directory ./Releases/test-pack -PackId BrowserAI.app.test -DownloadId BrowserAI.test -Channel win
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $Directory,

    [Parameter(Mandatory = $true)]
    [string] $PackId,

    [Parameter(Mandatory = $true)]
    [string] $DownloadId,

    [string] $Channel = 'win'
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Directory -PathType Container)) {
    Write-Host "Nothing to clear: $Directory does not exist yet, so the next pack into test-pack starts from an empty feed."
    exit 0
}

# The `-Setup.exe` and `-Portable.zip` names are the ones before the rename: a run that
# stopped between the pack and the rename leaves those.
$regenerated = @(
    "$PackId-*.nupkg"
    "releases.$Channel.json"
    'RELEASES'
    "assets.$Channel.json"
    "$DownloadId-installer.exe"
    "$DownloadId-portable.zip"
    "$PackId-$Channel-Setup.exe"
    "$PackId-$Channel-Portable.zip"
)

$removed = @()

foreach ($pattern in $regenerated) {
    # Files only, so nothing here ever needs a recursive delete.
    $matched = Get-ChildItem -LiteralPath $Directory -Filter $pattern -File -Force -ErrorAction SilentlyContinue

    foreach ($file in $matched) {
        Remove-Item -LiteralPath $file.FullName -Force
        $removed += $file.Name
    }
}

if ($removed.Count -eq 0) {
    Write-Host "Nothing to clear in $Directory : the test-pack feed holds none of the files the next pack regenerates."
    exit 0
}

Write-Host "Cleared $($removed.Count) file(s) from the suite's own test-pack feed at $Directory so that vpk cannot refuse this cut over a pre-release nobody published: $($removed -join ', ')."
exit 0
