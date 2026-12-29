# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Turns one version's section of CHANGELOG.md into the body of a GitHub release.

.DESCRIPTION
    Each entry of the changelog reads

        - <icon> **One-sentence headline.** the whole of what happened

    and becomes its headline with a `read more` link to the entry's own lines in the
    tagged changelog. The body stays one page however much a release holds, and the
    detail stays in one place.

    The line numbers are true of one file only, so the script refuses when the changelog
    differs from HEAD, or when the tag `v<version>` exists and is not at HEAD. A change
    elsewhere in the tree is reported and not refused: it cannot move a line of this file.

    GitHub accepts a body of 125,000 characters and refuses a longer one. Above that the
    links are left out and only the headlines remain; the script says which of the two it
    wrote. When the headlines alone are too long as well, it refuses and writes nothing.
    Check the limit again by sending a longer body with `gh release create --draft`
    in a repository of your own.

    The link to the section uses the heading's anchor by GitHub's rule, the same one
    DocumentationLinkTests applies to every link here. ChangelogTests holds the two
    against each other.

.PARAMETER Path
    The changelog. Defaults to CHANGELOG.md at the repository root.

.PARAMETER Version
    The version whose section becomes the body, without the tag's `v`.

.PARAMETER Destination
    Where the body is written, as UTF-8 without a byte order mark and with line feeds.

.PARAMETER Limit
    The size above which the links are left out, and the largest body that is written.
    Defaults to 125,000.

.PARAMETER Repository
    The repository the links point into.

.EXAMPLE
    pwsh -File build/release/New-ReleaseNotes.ps1 -Version 1.0.0 -Destination .work/body.md
#>
[CmdletBinding()]
param(
    [string] $Path = (Join-Path $PSScriptRoot '..' '..' 'CHANGELOG.md'),
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $Destination,
    [int] $Limit = 125000,
    [string] $Repository = 'https://github.com/SixFive7/BrowserAI'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# No colour codes and the plain error form, as in every script here.
$PSStyle.OutputRendering = 'PlainText'
$ErrorView = 'NormalView'

$Path = [System.IO.Path]::GetFullPath($Path)

if (-not (Test-Path -LiteralPath $Path)) {
    Write-Error "There is no changelog at '$Path', so there is nothing to make a release body out of."
    exit 1
}

# --- The line numbers have to be the tag's ------------------------------------
# A body made from another changelog points at the wrong lines, and the links still
# open and still mark something. Outside a repository there is nothing to compare, and
# the script says so.
function Invoke-Git {
    param([Parameter(Mandatory)] [string[]] $Arguments)

    $output = & git @Arguments 2>&1
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = (($output | Out-String).Trim()) }
}

$directory = Split-Path -Parent $Path
$inRepository = $false
$provenance = "'$Path' is not in a git repository, so nothing here pins these line numbers to a tag."

if (Get-Command git -CommandType Application -ErrorAction SilentlyContinue) {
    $inside = Invoke-Git @('-C', $directory, 'rev-parse', '--is-inside-work-tree')
    $inRepository = ($inside.ExitCode -eq 0) -and ($inside.Output -eq 'true')
}

if ($inRepository) {
    $relative = (Invoke-Git @('-C', $directory, 'ls-files', '--full-name', '--error-unmatch', $Path))

    # An untracked changelog, such as a test's, has no committed version to compare with.
    # That is said and not refused.
    if ($relative.ExitCode -ne 0) {
        $inRepository = $false
        $provenance = "'$Path' is not tracked by the repository it sits in, so nothing here pins these line numbers to a tag."
    }
}

if ($inRepository) {

    $head = (Invoke-Git @('-C', $directory, 'rev-parse', 'HEAD')).Output
    $tagged = Invoke-Git @('-C', $directory, 'rev-parse', '--verify', '--quiet', "refs/tags/v$Version^{commit}")
    $modified = Invoke-Git @('-C', $directory, 'diff', '--quiet', 'HEAD', '--', $Path)
    $dirty = (Invoke-Git @('-C', $directory, 'status', '--porcelain')).Output

    if ($modified.ExitCode -ne 0) {
        Write-Error ("Every entry link in this body is a line range into '$($relative.Output)' as the tag carries it, and the working copy of that file differs from HEAD ($head)." +
            " The numbers would be computed from one document and read against another -- the links would resolve and highlight the wrong lines." +
            " Commit the changelog first." +
            " The tag 'v$Version' " + $(if ($tagged.ExitCode -eq 0) { "is at $($tagged.Output)." } else { 'does not exist yet.' }))
        exit 1
    }

    if (($tagged.ExitCode -eq 0) -and ($tagged.Output -ne $head)) {
        Write-Error ("The tag 'v$Version' points at $($tagged.Output) and HEAD is $head, so the changelog this reads is not the changelog that tag carries." +
            " Every entry link would be a line range into a file this run never saw." +
            " Move the tag onto the commit being released, 'git tag -f v$Version <sha>', and only when it was never pushed: a pushed tag stays where it is, and what comes after it gets a higher version. internals/releasing.md has the order.")
        exit 1
    }

    $provenance = if ($tagged.ExitCode -eq 0) {
        "The line ranges are '$($relative.Output)' at v$Version ($head), which is HEAD."
    }
    else {
        "The line ranges are '$($relative.Output)' at HEAD ($head); the tag v$Version does not exist yet, so nothing has pinned them."
    }

    if ($dirty) {
        $provenance += ' The working tree has uncommitted changes elsewhere, which cannot move a line number in a file that matches HEAD: ' +
            (($dirty -split "`n" | ForEach-Object { $_.Trim() }) -join '; ') + '.'
    }
}

$content = (Get-Content -LiteralPath $Path -Raw) -replace "`r`n", "`n"

# --- The version's section -----------------------------------------------------
$heading = [regex]::Match(
    $content,
    '(?m)^\#\#[ \t]+\[' + [regex]::Escape($Version) + '\][^\n]*$')

if (-not $heading.Success) {
    Write-Error "'$Path' has no '## [$Version]' section. The body is generated from the section the release is cut from, so a missing section is a missing release note, not an empty one."
    exit 1
}

# The heading's own line number, from which every range is counted.
$headingLine = ([regex]::Matches($content.Substring(0, $heading.Index), "`n")).Count + 1

$rest = $content.Substring($heading.Index + $heading.Length)
$next = [regex]::Match($rest, '(?m)^\#\#[ \t]')
$section = if ($next.Success) { $rest.Substring(0, $next.Index) } else { $rest }

# --- The legend, read out of the changelog and not written here ----------------
# The legend has to be a table, and its lines are copied as they are. Any other shape is
# refused, because a release page would show it as one unbroken line.
$head = $content.Substring(0, [regex]::Match($content, '(?m)^\#\#[ \t]').Index)
$legendBlock = ($head -split "`n`n" | Where-Object {
        $rows = @($_ -split "`n" | Where-Object { $_.Trim().Length -gt 0 })
        ($rows.Count -ge 3) -and (@($rows | Where-Object { -not $_.TrimStart().StartsWith('|') }).Count -eq 0)
    } | Select-Object -Last 1)

if (-not $legendBlock) {
    Write-Error "'$Path' carries no palette legend table before its first version heading, so the release body has no legend to end with. The legend is a Markdown table of icons and their meanings -- a heading row, a delimiter row, and one row per pair of icons -- and a legend written as a paragraph is refused, not flattened into a single line."
    exit 1
}

$legend = (($legendBlock -split "`n" | ForEach-Object { $_.Trim() } | Where-Object { $_.Length -gt 0 }) -join "`n")

# --- The anchor, by GitHub's rule ----------------------------------------------
function Get-GitHubAnchor {
    param([Parameter(Mandatory)] [string] $Heading)

    # Code spans first: `<args>` in a span is text, and the step that removes tags would
    # take it out.
    $text = [regex]::Replace($Heading, '`([^`]*)`', {
        param($match)
        $match.Groups[1].Value -replace '[<>]', ''
    })

    $text = [regex]::Replace($text, '\[([^\]]*)\]\([^)]*\)', '$1')   # a link is its own text
    $text = [regex]::Replace($text, '<[^>]*>', '')                   # inline HTML disappears
    # The backtick and the asterisk only: GitHub keeps an underscore in an anchor.
    $text = [regex]::Replace($text, '[`*]', '')                      # emphasis and code markers

    $slug = [System.Text.StringBuilder]::new()

    foreach ($character in $text.Trim().ToCharArray()) {
        if ([char]::IsLetterOrDigit($character) -or $character -eq '-' -or $character -eq '_') {
            $null = $slug.Append([char]::ToLowerInvariant($character))
        }
        elseif ($character -eq ' ' -or $character -eq "`t") {
            $null = $slug.Append('-')
        }
        else {
            $category = [System.Globalization.CharUnicodeInfo]::GetUnicodeCategory($character)
            if ($category -eq [System.Globalization.UnicodeCategory]::NonSpacingMark -or
                $category -eq [System.Globalization.UnicodeCategory]::SpacingCombiningMark -or
                $category -eq [System.Globalization.UnicodeCategory]::EnclosingMark) {
                $null = $slug.Append($character)
            }
        }
    }

    return $slug.ToString()
}

# The links always point at the repository's own changelog, whatever file was handed in.
$ChangelogName = 'CHANGELOG.md'

$anchor = Get-GitHubAnchor -Heading ($heading.Value -replace '^\#\#[ \t]+', '')
$permalink = "$Repository/blob/v$Version/$ChangelogName#$anchor"

# --- The section's own parts ---------------------------------------------------
$lines = $section -split "`n"
$preamble = [System.Collections.Generic.List[string]]::new()
$groups = [System.Collections.Generic.List[object]]::new()
$group = $null
$entry = $null

function Complete-Entry {
    if ($null -eq $script:entry) { return }

    # The body is made per group, so an entry above the first '### ' heading has no place in
    # it. Refused here with a sentence, where StrictMode would name a null variable.
    if ($null -eq $script:group) {
        Write-Error "The [$Version] section has an entry before its first '### ' group heading: '$($script:entry.Lines[0].Trim())'. Every entry belongs to a Keep a Changelog group -- Added, Changed, Deprecated, Removed, Fixed or Security -- because the release body is generated group by group, so an entry above the first heading has nowhere to be written."
        exit 1
    }

    $script:group.Entries.Add($script:entry)
    $script:entry = $null
}

for ($index = 0; $index -lt $lines.Count; $index++) {
    $line = $lines[$index]

    # The line number in the file and not in the section, because the file is what the link
    # opens.
    $number = $headingLine + $index

    if ($line -match '^\#\#\#[ \t]+(?<name>.+?)[ \t]*$') {
        Complete-Entry
        $group = [pscustomobject]@{ Name = $Matches['name']; Entries = [System.Collections.Generic.List[object]]::new() }
        $groups.Add($group)
        continue
    }

    if ($line -match '^-[ \t]') {
        Complete-Entry
        $entry = [pscustomobject]@{ Lines = [System.Collections.Generic.List[string]]::new(); First = $number; Last = $number }
        $entry.Lines.Add($line)
        continue
    }

    if ($null -ne $entry) {
        if ($line.Trim().Length -eq 0 -or $line -match '^[ \t]') {
            $entry.Lines.Add($line)

            # The blank line before the next entry belongs to neither, so a range ends at the last
            # line with text.
            if ($line.Trim().Length -gt 0) { $entry.Last = $number }

            continue
        }

        # Text that is not indented is no part of the entry above it, and is refused below.
        Complete-Entry
    }

    if ($null -eq $group) {
        $preamble.Add($line)
        continue
    }

    # A paragraph under a group heading has no place in the body either. It is refused and
    # never dropped without a word.
    if ($line.Trim().Length -gt 0) {
        Write-Error "The [$Version] section has a paragraph under the '### $($group.Name)' heading that is not an entry: '$($line.Trim())'. A group holds entries and nothing else -- prose belongs in the section's preamble, above the first '### ' heading, which is where the body renders it."
        exit 1
    }
}

Complete-Entry

# --- Each entry, split at its headline -----------------------------------------
# An entry without the headline shape is refused.
$rendered = [System.Collections.Generic.List[object]]::new()

foreach ($g in $groups) {
    $items = [System.Collections.Generic.List[object]]::new()

    foreach ($e in $g.Entries) {
        $whole = ($e.Lines -join "`n")
        $match = [regex]::Match($whole, '(?s)^-[ \t]+(?<icon>\S+)[ \t]+\*\*(?<headline>.+?)\*\*[ \t]*(?<detail>.*)$')

        if (-not $match.Success) {
            $first = ($e.Lines | Select-Object -First 1)
            Write-Error "An entry in '## [$Version]' is not written in the shape a release body is generated from -- '- <icon> **One-sentence headline.** the rest'. The line is: $first"
            exit 1
        }

        # The changelog is wrapped at a fixed width and a release page is not.
        $detail = ($match.Groups['detail'].Value -split "`n[ \t]*`n" |
            ForEach-Object { ($_ -replace '\s+', ' ').Trim() } |
            Where-Object { $_.Length -gt 0 })

        $items.Add([pscustomobject]@{
            Icon     = $match.Groups['icon'].Value
            Headline = ($match.Groups['headline'].Value -replace '\s+', ' ').Trim()
            Detail   = @($detail)
            First    = $e.First
            Last     = $e.Last
        })
    }

    $rendered.Add([pscustomobject]@{ Name = $g.Name; Items = $items })
}

# --- The body ------------------------------------------------------------------
function New-Body {
    param([bool] $Linked)

    $out = [System.Collections.Generic.List[string]]::new()

    # Unwrapped, like the details below.
    $intro = (($preamble -join "`n") -split "`n[ 	]*`n" |
        ForEach-Object { ($_ -replace '\s+', ' ').Trim() } |
        Where-Object { $_.Length -gt 0 })

    foreach ($paragraph in $intro) {
        $out.Add($paragraph)
        $out.Add('')
    }

    foreach ($g in $rendered) {
        $out.Add("### $($g.Name)")
        $out.Add('')

        foreach ($item in $g.Items) {
            # The two halves of the link are written apart; see the last line of the body.
            $line = "- $($item.Icon) **$($item.Headline)**"

            if ($Linked) {
                $line += ' [read more]' + '(' + $Repository + '/blob/v' + $Version + '/' +
                    $ChangelogName + '?plain=1#L' + $item.First + '-L' + $item.Last + ')'
            }

            $out.Add($line)
        }

        $out.Add('')
    }

    $out.Add('---')
    $out.Add('')
    $out.Add($legend)
    $out.Add('')
    # The two halves of the link are never next to each other in this file:
    # DocumentationLinkTests reads scripts as text, takes a closing bracket followed by an
    # opening parenthesis for a link, and would look for a file called `$permalink`.
    $out.Add('The full changelog for this release: [' + $ChangelogName + ']' + '(' + $permalink + ')')

    return (($out -join "`n") -replace "`n{3,}", "`n`n").Trim() + "`n"
}

$body = New-Body -Linked $true
$shape = 'linked'

if ($body.Length -gt $Limit) {
    $body = New-Body -Linked $false
    $shape = 'headlines'

    if ($body.Length -gt $Limit) {
        Write-Error "The release body for $Version is $($body.Length) characters with the headlines alone, and $Limit is the limit. Make the text above the first group or the headlines at least $($body.Length - $Limit) characters shorter. Nothing was written."
        exit 1
    }
}

$Destination = [System.IO.Path]::GetFullPath($Destination)
$directory = Split-Path -Parent $Destination

if ($directory -and -not (Test-Path -LiteralPath $directory)) {
    $null = New-Item -ItemType Directory -Force -Path $directory
}

# Line feeds and no byte order mark: gh sends the bytes as they are.
[System.IO.File]::WriteAllText($Destination, $body, (New-Object System.Text.UTF8Encoding($false)))

$entries = ($rendered | ForEach-Object { $_.Items.Count } | Measure-Object -Sum).Sum

if ($shape -eq 'headlines') {
    Write-Host "The linked body for $Version did not fit in $Limit characters, so this one is HEADLINES ONLY, with no per-entry links at all: $($body.Length) characters, $entries entries, $($rendered.Count) groups. The footer's changelog link is the only way into the detail."
}
else {
    Write-Host "Release body for $Version is LINKED: $($body.Length) characters against a limit of $Limit, $entries entries, $($rendered.Count) groups, each a headline and a line range into the tagged changelog."
}

Write-Host $provenance

Write-Host "Wrote $Destination."

# The shape and the size, for a caller.
"$shape $($body.Length)"
