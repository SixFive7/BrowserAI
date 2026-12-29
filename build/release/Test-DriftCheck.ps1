# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Refuses a release while a dependency is not at its latest version.

.DESCRIPTION
    AGENTS.md describes the daily drift check: somebody looks up every upstream the
    way the build resolves it and writes the answers into upstream/check.json. That
    needs the network and judgement, so it is not repeated here. This script refuses
    unless the file

      * is stamped today, by the local clock,
      * has no row in `resolved` or `vendored` that records a drift, and
      * names in each of those rows the version upstream is at and the one the tree
        has, `reviewed` or `pinned`, and the two are the same.

    A drift is taken through internals/upstream-review.md, or for the vendored SQLite
    through the steps in the row's own `how`, and the check is then taken again.

.PARAMETER DriftCheck
    The file to read. Defaults to upstream/check.json at the repository root.

.PARAMETER Today
    The day `lastChecked` has to be, as yyyy-MM-dd. Defaults to today by the local
    clock.

.OUTPUTS
    `current` when the release may go on. A refusal is a non-zero exit and a message
    with every reason.
#>
[CmdletBinding()]
param(
    [string] $DriftCheck,
    [string] $Today
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSStyle.OutputRendering = 'PlainText'
$ErrorView = 'NormalView'

if (-not $DriftCheck) {
    $DriftCheck = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..' '..' 'upstream' 'check.json'))
}

if (-not $Today) {
    $Today = (Get-Date).ToString('yyyy-MM-dd', [System.Globalization.CultureInfo]::InvariantCulture)
}

if (-not (Test-Path -LiteralPath $DriftCheck -PathType Leaf)) {
    Write-Error "There is no drift check at '$DriftCheck', so nothing says the dependencies are the latest. Take the daily drift check AGENTS.md describes, write it there, and cut again."
    exit 1
}

try {
    $record = Get-Content -LiteralPath $DriftCheck -Raw | ConvertFrom-Json -DateKind String
}
catch {
    Write-Error "'$DriftCheck' could not be read as JSON ($($_.Exception.Message)), so nothing says the dependencies are the latest. Take the daily drift check AGENTS.md describes, write it there, and cut again."
    exit 1
}

$reasons = [System.Collections.Generic.List[string]]::new()
$names = $record.PSObject.Properties.Name

$stamped = if ($names -contains 'lastChecked') { [string] $record.lastChecked } else { '' }

if ($stamped -ne $Today) {
    $said = if ($stamped) { "was last taken on $stamped" } else { 'carries no lastChecked' }
    $reasons.Add("The drift check $said and today is $Today. Take it again today, every upstream and the vendored row, before cutting.")
}

$rows = 0

# The field with the version the tree has, for each section.
$ownVersion = [ordered]@{ resolved = 'reviewed'; vendored = 'pinned' }

# The message's first line names the file, so the reasons do not repeat it.
foreach ($section in $ownVersion.Keys) {
    if ($names -notcontains $section) {
        $reasons.Add("There is no '$section' section, so its rows were never read.")
        continue
    }

    foreach ($row in $record.$section.PSObject.Properties) {
        $rows++
        $fields = $row.Value.PSObject.Properties.Name

        if ($fields -notcontains 'drift' -or $row.Value.drift -isnot [bool]) {
            $reasons.Add("The $section row '$($row.Name)' does not say whether it drifted, as true or false, so it says nothing about being the latest.")
            continue
        }

        $own = $ownVersion[$section]
        $upstream = if ($fields -contains 'resolved') { [string] $row.Value.resolved } else { '' }
        $tree = if ($fields -contains $own) { [string] $row.Value.$own } else { '' }

        # A row without the two versions still gives a whole sentence.
        $known = [System.Collections.Generic.List[string]]::new()
        if ($upstream) { $known.Add("upstream is at $upstream") }
        if ($tree) { $known.Add("the tree is $own at $tree") }

        if ($row.Value.drift) {
            $said = if ($known.Count -gt 0) { ": " + ($known -join ', ') } else { ', and names neither the version upstream is at nor the one the tree has' }
            $reasons.Add("The $section row '$($row.Name)' records a drift$said. Adopt it first: internals/upstream-review.md for an upstream, the row's own 'how' for the vendored source.")
        }
        elseif (-not $upstream -or -not $tree) {
            $reasons.Add("The $section row '$($row.Name)' says it did not drift and leaves out a version: it needs 'resolved' and '$own'.")
        }
        elseif ([string]::CompareOrdinal($upstream, $tree) -ne 0) {
            $reasons.Add("The $section row '$($row.Name)' says it did not drift, and it names two versions: $($known -join ', '). Look again, and adopt the newer one or correct the row.")
        }
    }
}

if ($rows -eq 0) {
    $reasons.Add("There are no rows at all, so nothing was checked.")
}

if ($reasons.Count -gt 0) {
    Write-Error ("A release needs every dependency at its latest version, and '$DriftCheck' does not show that they are:`n  " + ($reasons -join "`n  "))
    exit 1
}

'current'

# An explicit exit code: the caller reads $LASTEXITCODE under StrictMode, which fails
# on a variable no program has set yet.
exit 0
