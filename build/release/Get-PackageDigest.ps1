# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Says which package lies in Releases, by the SHA-256 of its bytes.

.DESCRIPTION
    A second pack of the same commit is another program: the native compiler does not
    write the same bytes twice. So the commit does not say what a release run tested. The
    release gates write this digest behind each green run, and Test-ReleaseRuns.ps1 counts
    only the runs of the package that lies there now.

.PARAMETER Releases
    The folder with the package. Defaults to Releases at the root.

.OUTPUTS
    The digest in lower case. When more than one full package lies there, the digest of
    each, by name and with a comma between them. With none it writes nothing and exits
    with 1.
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

$packages = @(if (Test-Path -LiteralPath $Releases -PathType Container) {
        Get-ChildItem -LiteralPath $Releases -File -Filter 'BrowserAI.app-*-full.nupkg' | Sort-Object Name
    })

if ($packages.Count -eq 0) { exit 1 }

@($packages | ForEach-Object { (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }) -join ','
exit 0
