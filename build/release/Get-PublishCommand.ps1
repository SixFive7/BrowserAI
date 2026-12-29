# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Gives the one line that publishes a packed release on GitHub, ready to run.

.DESCRIPTION
    Nothing is left to fill in: a person copies this line at the only step that cannot
    be taken back. `--verify-tag` makes `gh` stop when the tag is not on GitHub.
    Without it `gh` makes the tag itself, on the newest commit of the default branch.

    New-Release.ps1 prints what this returns. It runs nothing itself.

.PARAMETER Version
    The version, as a plain `major.minor.patch`. Anything else is not a release.

.PARAMETER NotesFile
    The text of the release.

.PARAMETER Files
    The files to publish.

.EXAMPLE
    pwsh -File build/release/Get-PublishCommand.ps1 -Version 2.2.0 -NotesFile body.md -Files Releases/BrowserAI.exe,Releases/releases.win.json
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $NotesFile,
    [Parameter(Mandatory)] [string[]] $Files
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSStyle.OutputRendering = 'PlainText'
$ErrorView = 'NormalView'

if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    Write-Error "$Version is not a plain major.minor.patch, so it is not published and there is no command for it."
    exit 1
}

# `pwsh -File` hands a list over as one text with commas. A list from a script is left as it is.
$paths = @(if ($Files.Count -eq 1) { $Files[0] -split ',' } else { $Files })

# In single quotes PowerShell reads nothing but the quote itself.
$quoted = @(@($NotesFile) + $paths | ForEach-Object { "'" + $_.Replace("'", "''") + "'" })

"gh release create v$Version --verify-tag --title $Version --notes-file $($quoted -join ' ')"
