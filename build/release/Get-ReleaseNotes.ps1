# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Prints the unreleased section of CHANGELOG.md, refuses an empty one, and with
    -StampVersion puts it under the version being cut.

.DESCRIPTION
    A release that cannot say what changed is refused. Empty means no list items: a
    section that holds nothing but its `### Added` headings counts as empty.

    The version is given and never worked out here, because the build derives it from the
    git tag. The stamp only inserts a heading below `## [Unreleased]`, so the entries
    become that version's by their position and none is moved or edited. It makes no tag
    and publishes nothing.

.PARAMETER Path
    The changelog. Defaults to CHANGELOG.md at the repository root.

.PARAMETER StampVersion
    The version being cut, without the tag's `v`. The heading is written after the notes
    were read, so a refusal leaves the file as it was.

.PARAMETER Date
    The date of the stamped heading, as yyyy-MM-dd. Defaults to today.

.EXAMPLE
    pwsh -File build/release/Get-ReleaseNotes.ps1

.EXAMPLE
    pwsh -File build/release/Get-ReleaseNotes.ps1 -StampVersion 0.2.0
#>
[CmdletBinding()]
param(
    [string] $Path = (Join-Path $PSScriptRoot '..' '..' 'CHANGELOG.md'),
    [string] $StampVersion,
    [string] $Date
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# No colour codes: this output is read from a file as often as from a screen.
$PSStyle.OutputRendering = 'PlainText'
# The plain error form. The default view draws marks around the script's own line and
# hides the sentence.
$ErrorView = 'NormalView'

$Path = [System.IO.Path]::GetFullPath($Path)

if (-not (Test-Path -LiteralPath $Path)) {
    Write-Error "There is no changelog at '$Path'. A release cannot describe itself without one, and the empty-section check has nothing to be empty of. Create it (Keep a Changelog format, '## [Unreleased]' at the top)."
    exit 1
}

$content = Get-Content -LiteralPath $Path -Raw

# A missing section and an empty one are two failures and get two messages.
$section = [regex]::Match($content, '(?ms)^\#\#[ \t]+\[Unreleased\][ \t]*\r?$(.*?)(?=^\#\#[ \t]|\z)')

if (-not $section.Success) {
    Write-Error "'$Path' has no '## [Unreleased]' heading, so there is nothing to release from and nothing for the empty-section check to read. Restore the heading; do not work around it."
    exit 1
}

$notes = $section.Groups[1].Value.Trim()

# A list item at the start of a line, indented or not.
$items = [regex]::Matches($notes, '(?m)^[ \t]*[-*][ \t]+\S')

if ($items.Count -eq 0) {
    Write-Error "'$Path' has no entries under '## [Unreleased]', so this release cannot say what changed. Write them from the work as it landed, not from the git log now: reconstruction at release time is the failure this check exists to catch."
    exit 1
}

if ($StampVersion) {
    # Three parts, an optional suffix and no leading `v`. 0.0.0 is what a build without a
    # tag derives.
    if ($StampVersion -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
        Write-Error "'$StampVersion' is not a version this project can cut. Three parts and an optional pre-release suffix, with no leading 'v' (the tag carries that) and no fourth part (vpk rejects four-part versions outright)."
        exit 1
    }

    if ($StampVersion -match '^0\.0\.0([-+]|$)') {
        Write-Error "'$StampVersion' means the version was derived from no git tag. A binary that does not know what it is cannot be updated or bisected against, so there is nothing here worth stamping a changelog for."
        exit 1
    }

    if ($content -match ('(?m)^\#\#[ \t]+\[' + [regex]::Escape($StampVersion) + '\]')) {
        Write-Error "'$Path' already has a section for $StampVersion. Cutting the same version twice would leave two sections claiming the same tag."
        exit 1
    }

    $when = if ($Date) { $Date } else { (Get-Date).ToString('yyyy-MM-dd') }

    if ($when -notmatch '^\d{4}-\d{2}-\d{2}$') {
        Write-Error "'$when' is not an ISO 8601 date (yyyy-MM-dd)."
        exit 1
    }

    # Line feeds, because the build compiles this file into the program byte for byte and
    # git would only take a carriage return out at the commit.
    # ChangelogTests.TheStampWritesLineFeedsAndNoCarriageReturn
    $heading = $section.Value.Split("`n")[0].TrimEnd("`r")
    $stamped = $content.Remove($section.Index, $heading.Length).Insert(
        $section.Index,
        ($heading + "`n`n" + '## [' + $StampVersion + '] - ' + $when))

    Set-Content -LiteralPath $Path -Value $stamped -NoNewline -Encoding utf8NoBOM
    Write-Verbose "Stamped $StampVersion into $Path."
}

# The notes go to stdout, last.
$notes
