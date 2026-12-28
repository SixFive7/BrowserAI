# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    The release-validation rule: A VERSION HIGHER THAN THE NEWEST RELEASE, ALWAYS.

.DESCRIPTION
    It is a separate script from New-Release.ps1 for one reason: THE SUITE HAS
    TO BE ABLE TO DRIVE IT. A rule that only exists inside a release script is a
    rule nobody exercises until the day it matters.

    BrowserAI ONLY GOES FORWARD, the maintainer's question 265 of 2026-12-28, in
    his words verbatim: "265*". A lower version is refused, and no switch allows
    it. A release that turns out bad is followed by a repaired one with a higher
    version, and the client has the same rule: `AllowVersionDowngrade` is off in
    src/BrowserAI.Core/Updates/VelopackUpdateClient.cs, so an older version in
    the feed is offered to nobody.

    Corrected 2026-12-28 (previously "MONOTONIC, OR AN EXPLICIT ROLLBACK
    REPUBLISH": a -RollbackRepublish switch let a lower version through, and the
    client went back to it by itself).

.PARAMETER Manifest
    The channel's `releases.<channel>.json`. A path that does not exist means an
    empty channel, and any version is acceptable on one.

.PARAMETER Version
    The version being cut.

.OUTPUTS
    The decision, as a string: `first` or `monotonic`. A refusal is a non-zero
    exit and a message.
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

# The same shape the build derives and the packager accepts. `vpk` rejects
# four-part versions outright, so a fourth part is refused here and not
# discovered at pack time.
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
    Write-Error "'$Version' is not a version this project can cut. Three parts and an optional pre-release suffix, with no leading 'v' (the tag carries that) and no fourth part (vpk rejects four-part versions outright)."
    exit 1
}

if ($Version -match '^0\.0\.0([-+]|$)') {
    Write-Error "'$Version' means the version was derived from no git tag. A binary that does not know what it is cannot be updated or bisected against."
    exit 1
}

if (-not (Test-Path -LiteralPath $Manifest)) {
    # An empty channel is not an error. It is also, from the client's point of
    # view, indistinguishable from a misconfigured feed URL: both answer 404.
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
# WARNING: THIS IS THE STATE THE REPOSITORY IS IN BETWEEN RELEASES. Every gate
# that installs a real installer needs a pack, and a pack is made by running
# New-Release.ps1 on whatever MinVer derives from a commit past the tag -- so
# `Releases/` fills up with `1.0.1-alpha.0.N` packages and a feed manifest naming
# them. Cutting the actual release then looks LOWER than "the published version".
# It is refused like any lower version, and this message says what to clear.
#
# It is narrow on purpose. It fires only when the CANDIDATE is a release and the
# thing above it is a PRE-RELEASE, which cannot be a published state -- nothing
# pre-release is ever uploaded. A lower version than a published release is
# refused below, and a pre-release candidate over the same directory is monotonic
# and unaffected, which is what keeps the gate pack working.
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
