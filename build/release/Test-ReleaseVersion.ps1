# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Refuses a version that is not higher than the newest one in the feed or the archive.

.DESCRIPTION
    BrowserAI only goes forward. A lower or equal version is refused and no switch
    allows it: a bad release is followed by a repaired, higher one. The client has the
    same rule, `AllowVersionDowngrade` in
    src/BrowserAI.Core/Updates/VelopackUpdateClient.cs, so an older version in the feed
    reaches nobody.

    The feed alone cannot say what was released: it is emptied before every release. The
    archive keeps the package of each one, so the higher of the two is what counts.

    A version whose package is in the archive is allowed once more, because a cut that a
    red test stopped is made again under the same number. After its release was published
    it is refused: the archive holds the only record of what that release was made from,
    and a second cut writes over it. The tag tells the two apart. It is pushed as the
    first step of publishing and is never moved after that, so a version whose tag is at
    `origin` is a published one.

.PARAMETER Manifest
    The channel's `releases.<channel>.json`. A file that does not exist is an empty feed.

.PARAMETER Archive
    The folder that keeps the full package of every release. Only the names are read, and
    a name with a pre-release suffix is left out, because nothing pre-release is ever
    published. Without a feed and with nothing in the archive, any version is taken.

.PARAMETER Version
    The version being cut.

.PARAMETER Repository
    The checkout whose `origin` is asked for the tag, and only when the archive holds
    the package of this very version. Defaults to the one this script is in.

.OUTPUTS
    `first` or `monotonic`. A refusal is a non-zero exit and a message.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Manifest,
    [Parameter(Mandatory)] [string] $Archive,
    [Parameter(Mandatory)] [string] $Version,
    [string] $Repository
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

function Get-Highest([string[]] $Versions) {
    $Versions |
        ForEach-Object { [System.Management.Automation.SemanticVersion]::Parse($_) } |
        Sort-Object -Descending |
        Select-Object -First 1
}

$candidate = [System.Management.Automation.SemanticVersion]::Parse($Version)

$released = @()
if (Test-Path -LiteralPath $Archive) {
    $released = @(Get-ChildItem -LiteralPath $Archive -File |
        ForEach-Object { [regex]::Match($_.Name, '-(?<v>\d+\.\d+\.\d+)-full\.nupkg$') } |
        Where-Object { $_.Success } |
        ForEach-Object { $_.Groups['v'].Value })
}

$highestReleased = Get-Highest $released

if ($null -ne $highestReleased -and $candidate -lt $highestReleased) {
    Write-Error "$Version is older than $highestReleased, whose package is in '$Archive', and BrowserAI only goes forward: no BrowserAI goes back to an older version, and no switch lets one through. Release what $Version would bring back as a repaired version higher than $highestReleased."
    exit 1
}

if ($null -ne $highestReleased -and $candidate -eq $highestReleased) {
    if (-not $Repository) { $Repository = Join-Path $PSScriptRoot '..' '..' }

    # With --exit-code git ends with 0 for a tag that is there, with 2 for one that is
    # not, and with something else when it could not ask.
    $answer = & git -C $Repository ls-remote --exit-code --tags origin "refs/tags/v$Version" 2>&1 | Out-String

    if ($LASTEXITCODE -eq 0) {
        Write-Error "$Version is published: its tag v$Version is at origin. Its package and the record of what it was made from are in '$Archive', and cutting it again would write over both. Release a repaired version higher than $Version."
        exit 1
    }

    if ($LASTEXITCODE -ne 2) {
        Write-Error "The package of $Version is in '$Archive', and origin could not be asked whether $Version is published. Cutting a published version again would write over its record, so nothing goes on without the answer. Repair that and cut again. Git said: $($answer.Trim())"
        exit 1
    }
}

$published = @()
if (Test-Path -LiteralPath $Manifest) {
    $feed = Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json

    if ($feed.PSObject.Properties.Name -contains 'Assets') {
        $published = @($feed.Assets | Where-Object { $_.Type -eq 'Full' } | ForEach-Object { $_.Version })
    }
}

if ($published.Count -eq 0) {
    if ($null -eq $highestReleased) { 'first' } else { 'monotonic' }
    exit 0
}

$highest = Get-Highest $published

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
