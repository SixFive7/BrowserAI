# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Cuts `assets.<channel>.json` down to the files a release uploads, and refuses when
    the file on disk then says something else.

.DESCRIPTION
    `vpk pack` lists everything it made in `assets.<channel>.json`, and
    `vpk upload github` uploads every file in that list. New-Release.ps1 names the
    files a release uploads, so without this step the two would disagree and an upload
    through vpk would publish the portable archive as well.

    `vpk upload github` sends two more files whatever this list says:
    `releases.<channel>.json`, made from the `Full` entries left here, and on the
    default channel an old-format `RELEASES`. A release is therefore published with
    `gh release create` and never with `vpk upload`. Holds for vpk 1.2.

.PARAMETER Path
    The `assets.<channel>.json` to rewrite.

.PARAMETER Keep
    The file names a release uploads. A name the packer did not list, such as
    `releases.<channel>.json`, is no error.

.EXAMPLE
    pwsh -File build/release/Set-UploadAssets.ps1 -Path Releases/assets.win.json -Keep BrowserAI.exe,BrowserAI.app-1.1.0-full.nupkg,releases.win.json
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Path,
    [Parameter(Mandatory)] [string[]] $Keep
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSStyle.OutputRendering = 'PlainText'
$ErrorView = 'NormalView'

if (-not (Test-Path -LiteralPath $Path)) {
    Write-Error "There is no asset list at $Path, so nothing can say which files an upload would publish."
    exit 1
}

try {
    $entries = @(Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json)
}
catch {
    Write-Error "$Path is not readable as JSON, so the upload set cannot be enforced against it: $($_.Exception.Message)"
    exit 1
}

foreach ($entry in $entries) {
    if (-not ($entry.PSObject.Properties.Name -contains 'RelativeFileName')) {
        Write-Error "$Path holds an entry with no RelativeFileName, so what an upload would publish cannot be read from it."
        exit 1
    }
}

# `pwsh -File` hands `a,b,c` over as one string, so it is split here. A real array
# passes through unchanged.
$names = @($Keep | ForEach-Object { $_ -split ',' } | Where-Object { $_.Length -gt 0 })

$kept = @($entries | Where-Object { $names -contains $_.RelativeFileName })
$dropped = @($entries | Where-Object { $names -notcontains $_.RelativeFileName })

# vpk builds the feed from the Full entries, so a list without one would publish a feed
# with nothing in it, which a client reads as "no update".
if (-not @($kept | Where-Object { $_.Type -eq 'Full' })) {
    Write-Error "Rewriting $Path to the declared upload set would leave no entry of type Full, and the release manifest is generated from those, so the result would be a feed advertising nothing."
    exit 1
}

# Line feeds, no byte order mark, and the compact form vpk itself writes.
$json = ($kept | Select-Object RelativeFileName, Type | ConvertTo-Json -Compress -AsArray)
[System.IO.File]::WriteAllText($Path, ($json -replace "`r`n", "`n"), (New-Object System.Text.UTF8Encoding $false))

# Read again from disk, because the file is what an upload reads.
$written = @(Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json)
$strangers = @($written | Where-Object { $names -notcontains $_.RelativeFileName } | ForEach-Object { $_.RelativeFileName })

if ($strangers.Count -gt 0) {
    Write-Error "$Path still names $($strangers -join ', '), which is not in the declared upload set, so an upload from it would publish something this release does not."
    exit 1
}

if ($dropped.Count -gt 0) {
    Write-Host "Dropped from $(Split-Path -Leaf $Path): $(($dropped | ForEach-Object { $_.RelativeFileName }) -join ', ')."
}

Write-Host "$(Split-Path -Leaf $Path) names $($written.Count) file(s), all of them in the declared upload set: $(($written | ForEach-Object { $_.RelativeFileName }) -join ', ')."
