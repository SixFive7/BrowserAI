# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Writes down what went into a release, beside its archived package.

.DESCRIPTION
    Every lock file, the payload's own lists, Playwright's list of browsers, the tool
    verdicts and upstream/check.json, which names the SQLite source, are copied, and manifest.json states the version, the tag, the package
    with its SHA-256, and the versions the copied files hold. Nothing is typed: every
    number is read from a file. That is what makes it possible to say later which
    dependency changed between a good release and a bad one.

    `override` says whether a person held a dependency back. It is null when nobody did.
    `pulledForward` says whether an npm `overrides` entry in upstream/payload/package.json
    ships a dependency newer than the packages around it ask for. Both keys are always
    there, because a missing key says nothing.

    A missing file stops the script and is named: a manifest that lacks a
    file looks complete to somebody who reads it a year later. A file that names a user's
    folder stops it too, because the .json files of this folder are committed as
    internals/releases/<version>.

.PARAMETER Root
    The repository root the files are read from. Defaults to this script's parent.

.PARAMETER Destination
    The manifest's folder.

.PARAMETER Version
    The version this release was packed at.

.PARAMETER Tag
    The output of `git describe --tags --long`. Read from git when left out, and written
    as null when git gives none.

.PARAMETER Channel
    The Velopack channel.

.PARAMETER Package
    The full .nupkg, recorded with its size and SHA-256.

.PARAMETER OverriddenPackage
    The dependency a person held back for this release. The five Override parameters go
    together or not at all, and an agent never decides on one.

.PARAMETER OverrideHeldAt
    The version that ships.

.PARAMETER OverrideNewest
    The newest version, which this release does not take.

.PARAMETER OverrideReason
    What broke.

.PARAMETER OverrideDecidedBy
    The person who decided.

.EXAMPLE
    pwsh -File build/release/Write-ReleaseManifest.ps1 -Destination Releases/archive/0.1.1-manifest -Version 0.1.1
#>
[CmdletBinding()]
param(
    [string] $Root,
    [Parameter(Mandatory = $true)][string] $Destination,
    [Parameter(Mandatory = $true)][string] $Version,
    [string] $Tag,
    [string] $Channel = 'win',
    [string] $Package,
    [string] $OverriddenPackage,
    [string] $OverrideHeldAt,
    [string] $OverrideNewest,
    [string] $OverrideReason,
    [string] $OverrideDecidedBy
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSStyle.OutputRendering = 'PlainText'

if (-not $Root) { $Root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..' '..')) }

# tool-verdicts.json is in the set because it decides which tools the build forwards.
# upstream/payload/package.json is, because npm writes no `overrides` into a lock: the lock
# gives a version and not that somebody chose it.
$wanted = [ordered]@{
    'src-BrowserAI.packages.lock.json'            = 'src/BrowserAI/packages.lock.json'
    'src-BrowserAI.Page.packages.lock.json'        = 'src/BrowserAI.Page/packages.lock.json'
    'src-BrowserAI.Core.packages.lock.json'       = 'src/BrowserAI.Core/packages.lock.json'
    'tests-BrowserAI.Tests.packages.lock.json'    = 'tests/BrowserAI.Tests/packages.lock.json'
    'tests-BrowserAI.TestProbe.packages.lock.json' = 'tests/BrowserAI.TestProbe/packages.lock.json'
    'payload.package-lock.json'                   = 'upstream/payload/package-lock.json'
    'payload.package.json'                        = 'upstream/payload/package.json'
    'payload.json'                                = 'payload/payload.json'
    'browsers.json'                               = 'upstream/snapshots/browsers.json'
    'tool-verdicts.json'                          = 'tool-verdicts.json'
    'drift-check.json'                            = 'upstream/check.json'
}

# --- A dependency held back: all five parts or none --------------------------
# Half a statement would read like a whole one, so it is refused.
$overrideParts = [ordered]@{
    OverriddenPackage = $OverriddenPackage
    OverrideHeldAt    = $OverrideHeldAt
    OverrideNewest    = $OverrideNewest
    OverrideReason    = $OverrideReason
    OverrideDecidedBy = $OverrideDecidedBy
}

$statedParts = @($overrideParts.GetEnumerator() | Where-Object { $_.Value })
$blankParts = @($overrideParts.GetEnumerator() | Where-Object { -not $_.Value } | ForEach-Object { "-$($_.Key)" })

if ($statedParts.Count -gt 0 -and $blankParts.Count -gt 0) {
    Write-Error ("A crunch override is stated in full or not at all, and " + ($blankParts -join ', ') + " " + $(if ($blankParts.Count -eq 1) { 'is' } else { 'are' }) + " missing. internals/decisions/updates.md requires the manifest to say what was held, at what version, against what newest version, why, and the name of the human who took the decision -- an agent may never take it. A block carrying some of those reads like a complete account of the decision to whoever opens it a year from now, so this refuses instead of writing one.")
    exit 1
}

$missing = @()
foreach ($entry in $wanted.GetEnumerator()) {
    if (-not (Test-Path -LiteralPath (Join-Path $Root $entry.Value))) { $missing += $entry.Value }
}

if ($missing) {
    Write-Error ("The resolved set cannot be recorded: " + ($missing -join ', ') + " is missing from $Root. A manifest that lacks a file reads exactly like a complete one to whoever opens it a year from now, so this refuses instead of writing a partial. If payload/payload.json is the missing one, run build/payload/Build-Payload.ps1 -FromLock first: a release cut without a payload is not a release.")
    exit 1
}

# Read before anything is copied, so that a refusal leaves no folder behind.
$payloadRecord = Get-Content -LiteralPath (Join-Path $Root 'payload/payload.json') -Raw | ConvertFrom-Json
if (-not ($payloadRecord.PSObject.Properties.Name -contains 'registerai')) {
    Write-Error "payload/payload.json carries no registerai block, so the RegisterAI this release carries cannot be recorded. Run build/payload/Build-Payload.ps1 -FromLock, which takes it with build/payload/Get-RegisterAi.ps1."
    exit 1
}

$personal = @($wanted.Values | Where-Object {
    (Get-Content -LiteralPath (Join-Path $Root $_) -Raw) -match '\b[a-z]:?[\\/]+users[\\/]'
})
if ($personal) {
    Write-Error (($personal -join ', ') + " names a user's folder, and the manifest goes into the repository. The payload is built anew with build/payload/Build-Payload.ps1 -FromLock, which writes no such folder.")
    exit 1
}

$null = New-Item -ItemType Directory -Force -Path $Destination
$destination = [System.IO.Path]::GetFullPath($Destination)

$files = [ordered]@{}
foreach ($entry in $wanted.GetEnumerator()) {
    $source = Join-Path $Root $entry.Value
    Copy-Item -LiteralPath $source -Destination (Join-Path $destination $entry.Key) -Force
    $files[$entry.Key] = [ordered]@{
        from  = $entry.Value
        bytes = (Get-Item -LiteralPath $source).Length
    }
}

# --- What each copied file states ---------------------------------------------
# Read from the copies, so the manifest says what it holds.
function Get-LockVersion([string] $lockFile, [string] $package) {
    $lock = Get-Content -LiteralPath (Join-Path $destination $lockFile) -Raw | ConvertFrom-Json
    $found = $lock.dependencies.PSObject.Properties.Value | ForEach-Object {
        $_.PSObject.Properties | Where-Object Name -eq $package
    } | Select-Object -First 1

    if ($found) { $found.Value.resolved } else { $null }
}

# -AsHashtable: npm keys the root project on the empty string, which ConvertFrom-Json
# refuses without it.
$npm = Get-Content -LiteralPath (Join-Path $destination 'payload.package-lock.json') -Raw | ConvertFrom-Json -AsHashtable
$payload = Get-Content -LiteralPath (Join-Path $destination 'payload.json') -Raw | ConvertFrom-Json
$browsers = Get-Content -LiteralPath (Join-Path $destination 'browsers.json') -Raw | ConvertFrom-Json
$verdicts = Get-Content -LiteralPath (Join-Path $destination 'tool-verdicts.json') -Raw | ConvertFrom-Json
$sqlite = (Get-Content -LiteralPath (Join-Path $destination 'drift-check.json') -Raw | ConvertFrom-Json).vendored.'sqlite-amalgamation'

$npmVersion = {
    param($name)
    if ($npm.packages.ContainsKey("node_modules/$name")) { $npm.packages["node_modules/$name"].version } else { $null }
}

# --- Dependencies that are newer than their neighbours ask for ----------------
# `shipped` is what the lock resolved, `pinnedTo` what the override asked for, and
# `declaredBy` what each package in the lock asks for itself. Once every one of those
# reaches the pin, the override can go. The root project is left out: it asks for
# `latest`.
$pulledForward = $null
$payloadManifest = Get-Content -LiteralPath (Join-Path $destination 'payload.package.json') -Raw | ConvertFrom-Json -AsHashtable

if ($payloadManifest.ContainsKey('overrides') -and $payloadManifest.overrides.Keys.Count -gt 0) {
    $pulledForward = [ordered]@{}

    foreach ($name in ($payloadManifest.overrides.Keys | Sort-Object)) {
        $declaredBy = [ordered]@{}

        # Not `$package`: names are case-insensitive, so that would assign to the [string]
        # parameter -Package and turn the table into text.
        foreach ($entry in ($npm.packages.Keys | Sort-Object)) {
            if ([string]::IsNullOrEmpty($entry)) { continue }

            $lockEntry = $npm.packages[$entry]

            if ($lockEntry.ContainsKey('dependencies') -and $lockEntry.dependencies.ContainsKey($name)) {
                $declaredBy[($entry -replace '^node_modules/', '')] = $lockEntry.dependencies[$name]
            }
        }

        $pulledForward[$name] = [ordered]@{
            shipped    = & $npmVersion $name
            pinnedTo   = $payloadManifest.overrides[$name]
            declaredBy = $declaredBy
        }
    }
}

if (-not $Tag) {
    # Null when git gives no tag, and never made up.
    $described = & git -C $Root describe --tags --long 2>$null
    if ($LASTEXITCODE -eq 0 -and $described) { $Tag = $described.Trim() }
}

$packageRecord = $null
if ($Package -and (Test-Path -LiteralPath $Package)) {
    $item = Get-Item -LiteralPath $Package
    $packageRecord = [ordered]@{
        name   = $item.Name
        bytes  = $item.Length
        sha256 = (Get-FileHash -LiteralPath $Package -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}

$overrideRecord = $null
if ($statedParts.Count -eq 5) {
    $overrideRecord = [ordered]@{
        package   = $OverriddenPackage
        heldAt    = $OverrideHeldAt
        newest    = $OverrideNewest
        reason    = $OverrideReason
        decidedBy = $OverrideDecidedBy
    }
}

$manifest = [ordered]@{
    '_what_this_is' = 'The versions this release was made from. Copied, never typed over: every version below was read back out of the file beside it.'
    '_override'     = 'null means this release took the newest resolve. A block means a HUMAN held an upstream back -- internals/decisions/updates.md. The key is always present, because an absent key is not a statement.'
    '_pulledForward' = 'THE OPPOSITE OF `override`, and the two are never the same thing. `override` is a dependency HELD BACK from what a resolve returned; this is a dependency the payload ships PULLED FORWARD of what the packages in it declare for themselves, which is what an npm `overrides` entry in upstream/payload/package.json does. null means no override was in force. A block names, per overridden package, the version that SHIPPED (read from payload.package-lock.json), the version the override PINNED TO (read from payload.package.json) and what each package in the lock DECLARES for itself -- and a declared version at or above the pin is the exit condition, the day the override is deleted. The key is always present, for the same reason `override` is. npm writes no `overrides` block into the lock it produces, so the copied payload.package.json beside this file is the only record that one was in force.'
    writtenUtc      = (Get-Date).ToUniversalTime().ToString('o')
    version         = $Version
    tag             = $Tag
    channel         = $Channel
    package         = $packageRecord
    override        = $overrideRecord
    pulledForward   = $pulledForward
    files           = $files
    resolved        = [ordered]@{
        nuget    = [ordered]@{
            ModelContextProtocol = Get-LockVersion 'src-BrowserAI.packages.lock.json' 'ModelContextProtocol'
            Velopack             = Get-LockVersion 'src-BrowserAI.packages.lock.json' 'Velopack'
            MinVer               = Get-LockVersion 'src-BrowserAI.packages.lock.json' 'MinVer'
            TUnit                = Get-LockVersion 'tests-BrowserAI.Tests.packages.lock.json' 'TUnit'
        }
        npm      = [ordered]@{
            '@playwright/mcp' = & $npmVersion '@playwright/mcp'
            'playwright-core' = & $npmVersion 'playwright-core'
        }
        node     = [ordered]@{
            version = $payload.node.version
            lts     = $payload.node.lts
            sha256  = $payload.node.sha256
        }
        # The release the payload took and the hash it was checked against.
        registerai = [ordered]@{
            version = $payload.registerai.version
            tag     = $payload.registerai.tag
            source  = $payload.registerai.source
            sha256  = $payload.registerai.sha256
        }
        # Compiled into the program from source in this repository, so no lock file has it.
        # The package of the same name in the tests' lock is for the tests.
        sqlite = [ordered]@{
            version = $sqlite.pinned
            files   = $sqlite.files
        }
        # The versions the verdicts were judged against.
        toolVerdicts = [ordered]@{
            schemaVersion = $verdicts.schemaVersion
            judgedAgainst = $verdicts.judgedAgainst
        }
        browsers = [ordered]@{}
    }
}

foreach ($browser in $browsers.browsers) {
    $manifest.resolved.browsers[$browser.name] = [ordered]@{
        revision       = $browser.revision
        browserVersion = if ($browser.PSObject.Properties.Name -contains 'browserVersion') { $browser.browserVersion } else { $null }
    }
}

$manifestFile = Join-Path $destination 'manifest.json'
$manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestFile -Encoding utf8NoBOM

Write-Host "Resolved-set manifest: $destination ($($wanted.Count) files + manifest.json)"
$destination
