# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Puts together what BrowserAI ships beside its program, and downloads one Chromium
    for the suite.

.DESCRIPTION
    1. The payload, which ships: node.exe of the newest Node LTS with its licence, the
       newest @playwright/mcp from npm with its own playwright-core, and the newest
       RegisterAI. Everything is resolved from nothing on every run, so an old lock file
       cannot hold a version back. The lock that comes out is copied to
       upstream/payload/package-lock.json and committed, which records what was taken.
    2. A Chromium for the suite, which does not ship. BrowserAI downloads its browsers
       itself the first time it runs.

    No version is written down here. npm's `latest` and nodejs.org's list decide.

    With -FromLock the versions come from the commit that is checked out: the npm packages
    from upstream/payload/package-lock.json, Node from upstream/snapshots/tools-list.json and
    RegisterAI from upstream/payload/registerai.json. That is the payload to build an older
    commit with. No committed file changes then.

.PARAMETER PayloadRoot
    Where the payload is put together. Ignored by git.

.PARAMETER BrowsersPath
    The browsers folder for the suite, as a full path: Playwright reads a relative one
    against INIT_CWD, which any npm process above can have set.

.PARAMETER SeedBrowsersFrom
    An existing Playwright browsers folder to copy matching revisions from first, which
    saves a download. The installer still runs and decides.

.PARAMETER SkipBrowser
    Build the payload only.

.PARAMETER RegisterAiFrom
    A folder with RegisterAI.exe and SHA256SUMS, used in place of the newest release; see
    Get-RegisterAi.ps1.

.PARAMETER FromLock
    Take the versions the commit records, in place of the newest ones.

.EXAMPLE
    pwsh -File build/payload/Build-Payload.ps1 -SeedBrowsersFrom "$env:LOCALAPPDATA\ms-playwright"
.EXAMPLE
    pwsh -File build/payload/Build-Payload.ps1 -FromLock
#>
[CmdletBinding()]
param(
    [string] $PayloadRoot = (Join-Path $PSScriptRoot '..' '..' 'payload'),
    [string] $BrowsersPath = (Join-Path $env:LOCALAPPDATA 'BrowserAI' 'browsers'),
    [string] $SeedBrowsersFrom = '',
    [switch] $SkipBrowser,
    [string] $RegisterAiFrom = '',
    [switch] $FromLock
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
# Exit codes are checked by name below, so that a failure says which step failed.
$PSNativeCommandUseErrorActionPreference = $false

function Assert-ExitCode {
    param([Parameter(Mandatory)][string] $What)

    if ($LASTEXITCODE -ne 0) {
        throw "$What exited $LASTEXITCODE."
    }
}

function Write-Step {
    param([Parameter(Mandatory)][string] $Message)

    Write-Host ''
    Write-Host "==> $Message"
}

function Get-TreeSize {
    param([Parameter(Mandatory)][string] $Path)

    $measured = Get-ChildItem -LiteralPath $Path -Recurse -File -Force |
        Measure-Object -Property Length -Sum
    return [int64]($measured.Sum ?? 0)
}

$PayloadRoot = [System.IO.Path]::GetFullPath($PayloadRoot)
$BrowsersPath = [System.IO.Path]::GetFullPath($BrowsersPath)
$sourceDir = Join-Path $PSScriptRoot '..' '..' 'upstream' 'payload'
$mcpDir = Join-Path $PayloadRoot 'mcp'
$nodeDir = Join-Path $PayloadRoot 'node'
$cacheDir = Join-Path $PayloadRoot '.cache'
$startedUtc = [datetime]::UtcNow

Write-Host "BrowserAI payload build"
Write-Host "  payload root : $PayloadRoot"
Write-Host "  browsers root: $BrowsersPath"

# ---------------------------------------------------------------------------
# 1. The JavaScript tree, resolved from nothing, or from the lock with -FromLock.
# ---------------------------------------------------------------------------

Write-Step ($FromLock ? 'Taking the npm packages of the committed lock' : 'Resolving @playwright/mcp from the npm `latest` dist-tag')

$npm = (Get-Command 'npm.cmd' -CommandType Application -TotalCount 1).Source
Write-Host "npm: $npm"

New-Item -ItemType Directory -Force -Path $mcpDir | Out-Null
Remove-Item -LiteralPath (Join-Path $mcpDir 'node_modules') -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath (Join-Path $mcpDir 'package-lock.json') -Force -ErrorAction SilentlyContinue
Copy-Item -LiteralPath (Join-Path $sourceDir 'package.json') -Destination $mcpDir -Force

$committedLock = Join-Path $sourceDir 'package-lock.json'
if ($FromLock) {
    Copy-Item -LiteralPath $committedLock -Destination $mcpDir -Force
}

# For everything of upstream's that runs below.
#   - No browser download by anything but the install-browser call below, which downloads
#     with this variable set as well, checked with playwright-core 1.63. If that changes, the
#     check for chrome.exe fails.
#   - No collection of old browsers: Playwright's collector deletes every browser folder
#     it has no `.links` entry for, also one another program put there. The product sets
#     the same variable on every child (ChildEnvironment.Forced).
$env:PLAYWRIGHT_BROWSERS_PATH = $BrowsersPath
$env:PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD = '1'
$env:PLAYWRIGHT_SKIP_BROWSER_GC = '1'

Push-Location $mcpDir
try {
    & $npm install --omit=dev --ignore-scripts --no-audit --no-fund
    Assert-ExitCode 'npm install'
}
finally {
    Pop-Location
}

$lockPath = Join-Path $mcpDir 'package-lock.json'
if ($FromLock) {
    # `npm install` can write a lock anew in the form of its own npm. `npm ci` below installs
    # from exactly the committed one.
    Copy-Item -LiteralPath $committedLock -Destination $lockPath -Force
}

$resolvedLock = Get-Content -LiteralPath $lockPath -Raw
# -AsHashtable, because npm keys the root project on the empty string.
$lock = $resolvedLock | ConvertFrom-Json -AsHashtable

$packages = $lock['packages']
if (-not $packages.ContainsKey('node_modules/@playwright/mcp') -or -not $packages.ContainsKey('node_modules/playwright-core')) {
    throw 'The resolved lock does not contain both @playwright/mcp and playwright-core.'
}

$mcpEntry = $packages['node_modules/@playwright/mcp']
$mcpVersion = $mcpEntry['version']
$coreVersion = $packages['node_modules/playwright-core']['version']
$declaredCore = if ($mcpEntry.ContainsKey('dependencies')) { $mcpEntry['dependencies']['playwright-core'] } else { $null }

# playwright-core comes from @playwright/mcp's own exact pin and is never resolved by
# itself. The two versions are compared as text, for being equal and never for order.
if ($declaredCore -ne $coreVersion) {
    throw "@playwright/mcp $mcpVersion declares playwright-core '$declaredCore' but the tree resolved $coreVersion. Upstream's pin is no longer exact; see internals/upstream-review.md before proceeding."
}

# No install script ran, because of --ignore-scripts, so a package that has one may miss what
# the script makes. A tree that brings one is a decision for internals/upstream-review.md. The
# lock also names the optional packages for other systems, which npm did not put on the disk.
$scripted = @($packages.GetEnumerator() |
    Where-Object {
        $entry = $_.Value
        $entry.ContainsKey('hasInstallScript') -and
        $entry['hasInstallScript'] -and
        (Test-Path -LiteralPath (Join-Path $mcpDir $_.Key))
    } |
    ForEach-Object { $_.Key })

if ($scripted.Count -gt 0) {
    throw "The resolved tree declares install scripts in: $($scripted -join ', '). Adjudicate that in internals/upstream-review.md before vendoring it."
}

Write-Host "@playwright/mcp: $mcpVersion"
Write-Host "playwright-core: $coreVersion (@playwright/mcp's own exact dependency, not npm latest)"

Write-Step 'Verifying the lock reproduces the tree on its own'

Push-Location $mcpDir
try {
    & $npm ci --omit=dev --ignore-scripts --no-audit --no-fund
    Assert-ExitCode 'npm ci'
}
finally {
    Pop-Location
}

if ((Get-Content -LiteralPath $lockPath -Raw) -ne $resolvedLock) {
    throw 'npm ci rewrote package-lock.json, so the lock did not describe the tree it produced.'
}

if (-not $FromLock) {
    Copy-Item -LiteralPath $lockPath -Destination $committedLock -Force
}

# `.links` holds full paths of the PC that installed a browser. playwright-core writes it
# into the browsers folder only; this holds the payload free of it if that changes.
$strays = @(Get-ChildItem -LiteralPath $PayloadRoot -Recurse -Force -Directory -Filter '.links' -ErrorAction SilentlyContinue)
foreach ($stray in $strays) {
    Write-Host "Stripping $($stray.FullName)"
    Remove-Item -LiteralPath $stray.FullName -Recurse -Force
}

$browsersJson = Join-Path $mcpDir 'node_modules' 'playwright-core' 'browsers.json'
$browsers = (Get-Content -LiteralPath $browsersJson -Raw | ConvertFrom-Json).browsers
$chromium = $browsers | Where-Object { $_.name -ceq 'chromium' } | Select-Object -First 1

# The outer folder has underscores where the browser's name has dashes; the inner one
# has dashes.
function Get-BrowserDirectoryName {
    param([Parameter(Mandatory)][pscustomobject] $Browser)

    return "$($Browser.name -replace '-', '_')-$($Browser.revision)"
}

# Playwright's installer deletes the folder of a browser that is not marked as complete, also
# while something runs from it. The program asks the same before its own downloads
# (BrowserProvisioner.EmptyAsync). Asked here, because Node and the browser take long to come.
$chromiumDir = Join-Path $BrowsersPath (Get-BrowserDirectoryName -Browser $chromium)
if (-not $SkipBrowser -and -not (Test-Path -LiteralPath (Join-Path $chromiumDir 'INSTALLATION_COMPLETE'))) {
    $running = @(Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith("$chromiumDir\", [System.StringComparison]::OrdinalIgnoreCase) })

    if ($running.Count -gt 0) {
        throw "'$chromiumDir' is not marked as complete, and something runs from it (pid $($running.Id -join ', ')). The install of the browser would delete that folder. Close what runs there, and start this build again."
    }
}

# ---------------------------------------------------------------------------
# 2. node.exe, and Node's full LICENSE.
# ---------------------------------------------------------------------------

$recordedNode = $null
if ($FromLock) {
    $snapshot = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..' '..' 'upstream' 'snapshots' 'tools-list.json') -Raw | ConvertFrom-Json -AsHashtable
    $recordedNode = $snapshot['resolvedFrom']['node']
    Write-Step "Taking Node $recordedNode, which upstream/snapshots/tools-list.json records"
}
else {
    Write-Step 'Resolving the newest Node LTS'
}

$index = Invoke-RestMethod -Uri 'https://nodejs.org/dist/index.json'
$release = $index |
    Where-Object { $_.PSObject.Properties['lts'] -and $_.lts -and (-not $FromLock -or $_.version -ceq $recordedNode) } |
    Select-Object -First 1

if ($null -eq $release) {
    throw ($FromLock ? "nodejs.org/dist/index.json holds no LTS release '$recordedNode'." : 'nodejs.org/dist/index.json returned no entry carrying an lts field.')
}

$nodeVersion = $release.version
Write-Host "node: $nodeVersion ($($release.lts), released $($release.date))"

# The zip and not the bare node.exe on the same server, because only the zip brings
# Node's LICENSE, which has to ship with it.
$archiveName = "node-$nodeVersion-win-x64.zip"
$archivePath = Join-Path $cacheDir $archiveName
New-Item -ItemType Directory -Force -Path $cacheDir | Out-Null

$sums = Invoke-RestMethod -Uri "https://nodejs.org/dist/$nodeVersion/SHASUMS256.txt"
$expected = ($sums -split "`n" |
    Where-Object { $_ -match "^([0-9a-f]{64})\s+$([regex]::Escape($archiveName))\s*$" } |
    ForEach-Object { $Matches[1] } |
    Select-Object -First 1)

if (-not $expected) {
    throw "SHASUMS256.txt for $nodeVersion carries no entry for $archiveName."
}

$haveCached = (Test-Path -LiteralPath $archivePath) -and
    ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -ieq $expected)

if ($haveCached) {
    Write-Host "Using cached $archiveName"
}
else {
    Write-Host "Downloading $archiveName"
    Invoke-WebRequest -Uri "https://nodejs.org/dist/$nodeVersion/$archiveName" -OutFile $archivePath
    $actual = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash
    if ($actual -ine $expected) {
        Remove-Item -LiteralPath $archivePath -Force
        throw "$archiveName hashed $actual, expected $expected. Deleted."
    }
}

Write-Host "sha256: $($expected.ToLowerInvariant())"

Remove-Item -LiteralPath $nodeDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $nodeDir | Out-Null

$archive = [System.IO.Compression.ZipFile]::OpenRead($archivePath)
try {
    foreach ($wanted in @('node.exe', 'LICENSE')) {
        $entryName = "node-$nodeVersion-win-x64/$wanted"
        $entry = $archive.Entries | Where-Object { $_.FullName -ceq $entryName } | Select-Object -First 1
        if ($null -eq $entry) {
            throw "$archiveName contains no entry '$entryName'."
        }

        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $nodeDir $wanted), $true)
    }
}
finally {
    $archive.Dispose()
}

$nodeExe = Join-Path $nodeDir 'node.exe'
$reported = (& $nodeExe --version)
Assert-ExitCode 'node --version'

if ($reported -ne $nodeVersion) {
    throw "The extracted node.exe reports $reported, but the resolver returned $nodeVersion."
}

Write-Host "node.exe --version: $reported"

# ---------------------------------------------------------------------------
# 3. The suite's browser. The product downloads its own.
# ---------------------------------------------------------------------------

if ($SkipBrowser) {
    Write-Step 'Skipping the browser install (-SkipBrowser)'
}
else {
    Write-Step "Provisioning chromium $($chromium.revision) ($($chromium.browserVersion)) for the test rig"

    New-Item -ItemType Directory -Force -Path $BrowsersPath | Out-Null

    if ($SeedBrowsersFrom) {
        $seedRoot = [System.IO.Path]::GetFullPath($SeedBrowsersFrom)
        foreach ($browser in $browsers | Where-Object { $_.name -cin @('chromium', 'ffmpeg', 'winldd') }) {
            $name = Get-BrowserDirectoryName -Browser $browser
            $from = Join-Path $seedRoot $name
            $to = Join-Path $BrowsersPath $name

            if ((Test-Path -LiteralPath $from) -and -not (Test-Path -LiteralPath $to)) {
                Write-Host "Seeding $name from $seedRoot"
                Copy-Item -LiteralPath $from -Destination $to -Recurse -Force
            }
        }
    }

    # The guard that the program loads as well: a download comes from Playwright's own sites,
    # and a folder with a session in it stays.
    $guard = Join-Path $PSScriptRoot '..' '..' 'src' 'BrowserAI' 'Runtime' 'installer-guard.cjs' -Resolve

    # --no-shell: BrowserAI runs the full Chromium in every mode and never the headless
    # shell.
    & $nodeExe --require $guard (Join-Path $mcpDir 'node_modules' '@playwright' 'mcp' 'cli.js') install-browser chromium --no-shell --no-progress
    Assert-ExitCode 'install-browser chromium'

    $chromeExe = Join-Path $BrowsersPath (Get-BrowserDirectoryName -Browser $chromium) 'chrome-win64' 'chrome.exe'
    if (-not (Test-Path -LiteralPath $chromeExe)) {
        throw "The installer reported success but $chromeExe does not exist."
    }

    $shell = $browsers | Where-Object { $_.name -ceq 'chromium-headless-shell' } | Select-Object -First 1
    $shellDir = Join-Path $BrowsersPath (Get-BrowserDirectoryName -Browser $shell)
    if (Test-Path -LiteralPath $shellDir) {
        throw "$shellDir exists. --no-shell did not hold, and every mode-selection assumption downstream rests on it."
    }

    Write-Host "chrome.exe: $chromeExe"
}

# ---------------------------------------------------------------------------
# 4. What was built.
# ---------------------------------------------------------------------------

Write-Step 'Payload'

$manifest = [ordered]@{
    '_what_this_is'  = 'What the last payload build resolved. A build artifact, not a target: nothing reads it back to pin anything.'
    builtUtc         = $startedUtc.ToString('o')
    node             = [ordered]@{
        version = $nodeVersion
        lts     = $release.lts
        date    = $release.date
        archive = $archiveName
        sha256  = $expected.ToLowerInvariant()
        bytes   = (Get-Item -LiteralPath $nodeExe).Length
    }
    npm              = [ordered]@{
        '@playwright/mcp' = $mcpVersion
        'playwright-core' = $coreVersion
        bytes             = Get-TreeSize -Path $mcpDir
    }
    # No folder of this PC: this file goes to every user, and into the record of a release.
    browsers         = [ordered]@{
        installed = -not $SkipBrowser.IsPresent
        chromium  = [ordered]@{
            revision       = $chromium.revision
            browserVersion = $chromium.browserVersion
            directory      = Get-BrowserDirectoryName -Browser $chromium
        }
    }
}

$manifestPath = Join-Path $PayloadRoot 'payload.json'
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM

# ---------------------------------------------------------------------------
# 5. RegisterAI, which registers BrowserAI with the AI apps.
# ---------------------------------------------------------------------------

Write-Step 'Fetching RegisterAI and checking it against its release''s SHA256SUMS'

# After payload.json is written, because the script adds a block to it. A file that does
# not match its list stops this build.
& (Join-Path $PSScriptRoot 'Get-RegisterAi.ps1') -PayloadRoot $PayloadRoot -From $RegisterAiFrom -FromLock:$FromLock

$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
$manifest | ConvertTo-Json -Depth 6 | Write-Host
Write-Host ''
Write-Host "Manifest: $manifestPath"
Write-Host "Lock: $committedLock"
Write-Host "Elapsed: $([int]([datetime]::UtcNow - $startedUtc).TotalSeconds)s"
