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
    package, people would get something that no run has seen.

.PARAMETER Releases
    The folder with the files. Defaults to Releases at the root.

.OUTPUTS
    The digests in lower case with a comma between them: of the full package, the
    installer and the feed. When more than one full package lies there, the digest of
    each, by name. When a file is missing it writes nothing and exits with 1.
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

if (-not (Test-Path -LiteralPath $Releases -PathType Container)) { exit 1 }

# What $uploadSet of New-Release.ps1 names.
$digests = foreach ($name in 'BrowserAI.app-*-full.nupkg', 'BrowserAI.exe', 'releases.win.json') {
    $files = @(Get-ChildItem -LiteralPath $Releases -File -Filter $name | Sort-Object Name)
    if ($files.Count -eq 0) { exit 1 }
    $files | ForEach-Object { (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
}

$digests -join ','
exit 0
