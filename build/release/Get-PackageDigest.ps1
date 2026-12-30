# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Says which release lies in Releases, by the SHA-256 of each file that it publishes.

.DESCRIPTION
    A second pack of the same commit is another program: the native compiler does not
    write the same bytes twice. So the commit does not say what a release run tested. The
    release gates write these digests behind each green run, and Test-ReleaseRuns.ps1
    counts only the runs of the files that lie there now.

    The installer and the feed count too: with those of another pack beside the tested
    package, people would get something that no run has seen. The package is the one that
    the feed names: another beside it, kept to compare with, is not published.

.PARAMETER Releases
    The folder with the files. Defaults to Releases at the root.

.OUTPUTS
    The digests in lower case with a comma between them: of the full package, the
    installer and the feed. When a file is missing it writes nothing and exits with 1.
#>
[CmdletBinding()]
param([string] $Releases)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSStyle.OutputRendering = 'PlainText'
$ErrorView = 'NormalView'

if (-not $Releases) {
    $Releases = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..' '..' 'Releases'))
}

$feed = Join-Path $Releases 'releases.win.json'
if (-not (Test-Path -LiteralPath $feed -PathType Leaf)) { exit 1 }

# What $uploadSet of New-Release.ps1 names.
$digests = foreach ($name in @((Get-Content -LiteralPath $feed -Raw | ConvertFrom-Json).Assets.FileName) + @('BrowserAI.exe', 'releases.win.json')) {
    $file = Join-Path $Releases $name
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { exit 1 }
    (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
}

$digests -join ','
exit 0
