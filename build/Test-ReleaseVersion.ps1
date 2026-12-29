# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Refuses a version that is not higher than the newest one in the feed.

.DESCRIPTION
    BrowserAI only goes forward. A lower or equal version is refused and no switch
    allows it: a bad release is followed by a repaired, higher one. The client has the
    same rule, `AllowVersionDowngrade` in
    src/BrowserAI.Core/Updates/VelopackUpdateClient.cs, so an older version in the feed
    reaches nobody.

.PARAMETER Manifest
    The channel's `releases.<channel>.json`. A file that does not exist is an empty
    channel, which takes any version.

.PARAMETER Version
    The version being cut.

.OUTPUTS
    `first` or `monotonic`. A refusal is a non-zero exit and a message.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Manifest,
    [Parameter(Mandatory)] [string] $Version
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSStyle.OutputRendering = 'PlainText'
$ErrorView = 'NormalView'

# Three parts and an optional suffix, which is what the build derives and vpk accepts.
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
    Write-Error "'$Version' is not a version this project can cut. Three parts and an optional pre-release suffix, with no leading 'v' (the tag carries that) and no fourth part (vpk rejects four-part versions outright)."
    exit 1
}

if ($Version -match '^0\.0\.0([-+]|$)') {
    Write-Error "'$Version' means the version was derived from no git tag. A binary that does not know what it is cannot be updated or bisected against."
    exit 1
}

if (-not (Test-Path -LiteralPath $Manifest)) {
    # An empty channel is not an error.
    'first'
    exit 0
}

$feed = Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json

$published = @()
if ($feed.PSObject.Properties.Name -contains 'Assets') {
    $published = @($feed.Assets | Where-Object { $_.Type -eq 'Full' } | ForEach-Object { $_.Version })
}

if ($published.Count -eq 0) {
    'first'
    exit 0
}

$highest = ($published |
    ForEach-Object { [System.Management.Automation.SemanticVersion]::Parse($_) } |
    Sort-Object -Descending |
    Select-Object -First 1)

$candidate = [System.Management.Automation.SemanticVersion]::Parse($Version)

# --- A local feed is not a published feed --------------------------------------
# Packing between releases leaves pre-release packages in Releases/, and the release
# itself is lower than those. Nothing pre-release is ever published, so this case gets
# a message of its own that says which files to clear. A pre-release over the same
# folder passes, so a pack between releases keeps working.
$feedDirectory = Split-Path -Parent $Manifest

if ((-not $candidate.PreReleaseLabel) -and $highest.PreReleaseLabel -and ($highest -gt $candidate)) {
    Write-Error @"
$Version is a RELEASE and the local feed at '$feedDirectory' still holds the pre-release $highest, which is newer. Nothing pre-release is ever published, so this is this machine's own gate packs sitting in the feed the cut reads.

Clear them and cut again. In Releases/, delete:
  *.nupkg
  releases.win.json
  RELEASES
  assets.win.json

KEEP archive/ and test-pack/: the first is the packages of the real releases, the second is the suite's own installer and is never published.
"@
    exit 1
}

if ($candidate -eq $highest) {
    Write-Error "$Version is already the newest release on this channel. Republishing a version over itself would leave two packages claiming one version, and a client cannot tell them apart -- the feed is keyed on the version, not on the bytes."
    exit 1
}

if ($candidate -lt $highest) {
    Write-Error "$Version is older than the published $highest, and BrowserAI only goes forward: no BrowserAI goes back to an older version, and no switch lets one through. Release what $Version would bring back as a repaired version higher than $highest."
    exit 1
}

'monotonic'
exit 0
