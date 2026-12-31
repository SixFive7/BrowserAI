# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Puts RegisterAI.exe into the payload, checked against its release's SHA256SUMS.

.DESCRIPTION
    BrowserAI registers itself with the AI apps by running RegisterAI, a program with a
    repository and releases of its own. The build takes it the way it takes Node: the
    newest release, refused unless its bytes match the list published beside it.

    The release is read from GitHub without a sign-in. With a token in
    REGISTERAI_GITHUB_TOKEN the read is signed in, which GitHub allows far more often in
    an hour than an unsigned one. The token is taken out of the environment before
    anything is started and goes on that one read; the downloads are never signed.

    In order:
      1. The file must hash to its line in SHA256SUMS, or nothing is written.
      2. `RegisterAI.exe --version` must print a version, and for a release that is the
         release's tag. It starts with every app's settings folder and the profile
         pointed at scratch folders, because RegisterAI writes the apps' settings.
      3. The file goes to <PayloadRoot>\registerai\RegisterAI.exe and is hashed again.
      4. payload.json, when it exists, gains a registerai block, and the committed record
         upstream/payload/registerai.json is written.

.PARAMETER PayloadRoot
    The payload being put together. Ignored by git.

.PARAMETER From
    A folder with RegisterAI.exe and SHA256SUMS, used in place of the newest release: for
    a build without a network, or to try a RegisterAI that is not released. The files are
    checked in the same way.

.PARAMETER Repository
    The GitHub repository the release is read from.

.PARAMETER StampPath
    The committed record of what was taken.

.PARAMETER FromLock
    Take the release that StampPath names, in place of the newest one, and refuse a file
    with another hash than it names. StampPath is not written then.

.EXAMPLE
    pwsh -File build/payload/Get-RegisterAi.ps1
.EXAMPLE
    pwsh -File build/payload/Get-RegisterAi.ps1 -From C:\src\RegisterAI\artifacts\release
#>
[CmdletBinding()]
param(
    [string] $PayloadRoot = (Join-Path $PSScriptRoot '..' '..' 'payload'),
    [string] $From = '',
    [string] $Repository = 'SixFive7/RegisterAI',
    [string] $StampPath = (Join-Path $PSScriptRoot '..' '..' 'upstream' 'payload' 'registerai.json'),
    [switch] $FromLock
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$PSNativeCommandUseErrorActionPreference = $false

$fileName = 'RegisterAI.exe'
$sumsName = 'SHA256SUMS'
$PayloadRoot = [System.IO.Path]::GetFullPath($PayloadRoot)
$StampPath = [System.IO.Path]::GetFullPath($StampPath)
$recorded = $FromLock ? (Get-Content -LiteralPath $StampPath -Raw | ConvertFrom-Json -AsHashtable) : $null

# Taken out of the environment at once, so that nothing started below inherits it.
$token = $env:REGISTERAI_GITHUB_TOKEN
Remove-Item -LiteralPath Env:REGISTERAI_GITHUB_TOKEN -ErrorAction SilentlyContinue

# ---------------------------------------------------------------------------
# 1. Where the two files come from.
# ---------------------------------------------------------------------------

if ($From) {
    $folder = [System.IO.Path]::GetFullPath($From)
    $tag = $null
    $release = $null
    $source = 'folder'
    Write-Host "RegisterAI from the folder $folder"
}
else {
    # Unsigned unless a token was handed over. The downloads below are always unsigned.
    $api = "https://api.github.com/repos/$Repository/releases/$($FromLock ? "tags/$($recorded['tag'])" : 'latest')"
    $headers = @{ Accept = 'application/vnd.github+json' }
    $how = 'with no sign-in'

    if ($token) {
        $headers['Authorization'] = "Bearer $token"
        $how = 'signed in with the token handed in REGISTERAI_GITHUB_TOKEN'
    }

    # Asked again after an error, here and for the two files: one bad answer of a busy server would end the whole build.
    try {
        $latest = Invoke-RestMethod -Uri $api -Headers $headers -ResponseHeadersVariable answered -MaximumRetryCount 3
    }
    catch {
        throw "Reading $api $how failed: $($_.Exception.Message) The read needs the network, and GitHub allows 60 unauthenticated API calls an hour from one address and 5,000 to a signed-in account. Or pass -From with a folder holding $fileName and $sumsName."
    }

    # The hourly limit GitHub answered this read with, which tells whether it was signed in.
    $limit = $answered.Keys | Where-Object { $_ -ieq 'X-RateLimit-Limit' } | ForEach-Object { $answered[$_] } | Select-Object -First 1

    if ($limit) {
        Write-Host "GitHub API read $how; GitHub answered it with an hourly limit of $limit."
    }
    else {
        Write-Host "GitHub API read $how; GitHub's answer named no hourly limit."
    }

    $tag = $latest.tag_name
    $release = $latest.html_url
    $source = 'release'

    if (-not $tag -or -not $release) {
        throw "$api answered without a tag_name and an html_url, so there is no release to take. Nothing was put in the payload."
    }

    $folder = Join-Path $PayloadRoot '.cache' "registerai-$tag"
    New-Item -ItemType Directory -Force -Path $folder | Out-Null

    foreach ($name in @($fileName, $sumsName)) {
        $asset = @($latest.assets | Where-Object { $_.name -ceq $name })
        if ($asset.Count -ne 1) {
            throw "Release $tag of $Repository carries $($asset.Count) assets named $name, and the build takes exactly one. Nothing was put in the payload."
        }

        Invoke-WebRequest -Uri $asset[0].browser_download_url -OutFile (Join-Path $folder $name) -MaximumRetryCount 3
    }

    Write-Host "RegisterAI $tag from $release"
}

$exe = Join-Path $folder $fileName
$sums = Join-Path $folder $sumsName

foreach ($required in @($exe, $sums)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw "'$required' is not there. A RegisterAI release carries $fileName and $sumsName, and both are needed."
    }
}

# ---------------------------------------------------------------------------
# 2. The bytes, against the release's own list.
# ---------------------------------------------------------------------------

$expected = Get-Content -LiteralPath $sums |
    Where-Object { $_ -match "^([0-9a-fA-F]{64})\s+\*?$([regex]::Escape($fileName))\s*$" } |
    ForEach-Object { $Matches[1].ToLowerInvariant() } |
    Select-Object -First 1

if (-not $expected) {
    throw "$sums carries no line for $fileName, so there is nothing to check it against. Nothing was put in the payload."
}

$actual = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actual -ne $expected) {
    throw "$exe hashed $actual and $sumsName says $expected. Nothing was put in the payload."
}

if ($FromLock -and $actual -ne $recorded['sha256']) {
    throw "$exe hashed $actual and $StampPath says $($recorded['sha256']). Nothing was put in the payload."
}

Write-Host "sha256: $actual (matches $sumsName)"

# ---------------------------------------------------------------------------
# 3. What it says it is.
# ---------------------------------------------------------------------------

# Scratch homes for this one start, and the caller's own put back after it.
# AppHomesTests holds that every app this RegisterAI knows is among them.
$homes = @{}
foreach ($name in 'CLAUDE_CONFIG_DIR', 'CODEX_HOME', 'DSH_HOME', 'USERPROFILE', 'HOME', 'APPDATA', 'LOCALAPPDATA', 'TEMP', 'TMP') {
    $homes[$name] = [Environment]::GetEnvironmentVariable($name)
}
$env:CLAUDE_CONFIG_DIR = Join-Path $PayloadRoot '.cache' 'registerai-homes' 'claude'
$env:CODEX_HOME = Join-Path $PayloadRoot '.cache' 'registerai-homes' 'codex'
$env:DSH_HOME = Join-Path $PayloadRoot '.cache' 'registerai-homes' 'dsh'
$env:USERPROFILE = Join-Path $PayloadRoot '.cache' 'registerai-homes' 'profile'
$env:HOME = Join-Path $PayloadRoot '.cache' 'registerai-homes' 'profile'
$env:APPDATA = Join-Path $PayloadRoot '.cache' 'registerai-homes' 'profile' 'AppData' 'Roaming'
$env:LOCALAPPDATA = Join-Path $PayloadRoot '.cache' 'registerai-homes' 'profile' 'AppData' 'Local'
$env:TEMP = Join-Path $PayloadRoot '.cache' 'registerai-homes' 'profile' 'AppData' 'Local' 'Temp'
$env:TMP = Join-Path $PayloadRoot '.cache' 'registerai-homes' 'profile' 'AppData' 'Local' 'Temp'
try {
    New-Item -ItemType Directory -Force -Path $env:CLAUDE_CONFIG_DIR, $env:CODEX_HOME, $env:DSH_HOME, $env:APPDATA, $env:TEMP | Out-Null
    $printed = (& $exe --version | Out-String).Trim()
    $exited = $LASTEXITCODE
}
finally {
    foreach ($name in $homes.Keys) {
        if ($null -eq $homes[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
        else { Set-Item -LiteralPath "Env:$name" -Value $homes[$name] }
    }
}

if ($exited -ne 0 -or $printed -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
    throw "$exe --version exited $exited and printed '$printed', which is not a version."
}

if ($tag -and "v$printed" -ne $tag) {
    throw "$exe says it is $printed and the release is tagged $tag."
}

Write-Host "version: $printed"

# ---------------------------------------------------------------------------
# 4. Into the payload, and on the record.
# ---------------------------------------------------------------------------

$targetDir = Join-Path $PayloadRoot 'registerai'
$target = Join-Path $targetDir $fileName

New-Item -ItemType Directory -Force -Path $targetDir | Out-Null
Copy-Item -LiteralPath $exe -Destination $target -Force

if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected) {
    Remove-Item -LiteralPath $target -Force
    throw "The copy at $target does not hash to $expected, so it was deleted."
}

$record = [ordered]@{
    version    = $printed
    tag        = $tag
    source     = $source
    repository = $Repository
    release    = $release
    sha256     = $expected
    bytes      = (Get-Item -LiteralPath $target).Length
}

$manifestPath = Join-Path $PayloadRoot 'payload.json'
if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
    $manifest['registerai'] = $record
    $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
}

$stamp = [ordered]@{
    '_what_this_is' = 'What the last payload build put at payload\registerai\RegisterAI.exe, written by build/payload/Get-RegisterAi.ps1. A record like package-lock.json beside it, which holds no version back: only a build with -FromLock reads it.'
    '_license'      = 'LicenseRef-BrowserAI-FSL-1.1-MIT-5yr, Copyright 2026 Jori Huisman'
}

foreach ($key in $record.Keys) {
    $stamp[$key] = $record[$key]
}

if (-not $FromLock) {
    $stamp | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StampPath -Encoding utf8NoBOM
}

Write-Host "RegisterAI.exe: $target"
Write-Host "Stamp: $StampPath"
