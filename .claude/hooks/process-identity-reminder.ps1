# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
#
# PreToolUse reminder for a .cs file under Sessions\ or Interop\. It adds two rules
# that no test fully covers, and the way to the AGENTS.md of those folders, to the
# context of whoever edits there.
#
# Fails open: input it cannot read ends it with exit code 0 and no output, so a fault
# in this script never stops an edit.
#
# ASCII only and no BOM. settings.json starts it with Windows PowerShell 5, which reads
# a .ps1 without a BOM as Windows-1252 and turns every other character into something
# else. HouseRuleTests.EveryHookScriptIsAsciiWithNoByteOrderMark holds both.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$OutputEncoding = [System.Text.Encoding]::UTF8
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

# This check decides. The `if` rules in settings.json select the same files, but a
# wrong pattern there goes unnoticed.
try {
    $raw = [Console]::In.ReadToEnd()
    if ([string]::IsNullOrWhiteSpace($raw)) { exit 0 }

    $path = ($raw | ConvertFrom-Json).tool_input.file_path
    if ([string]::IsNullOrWhiteSpace($path)) { exit 0 }
    if ($path -notmatch '\.cs$') { exit 0 }

    # Two matches: in one pattern with alternatives a closing bracket would stand before
    # an opening parenthesis, which DocumentationLinkTests reads as a Markdown link.
    if ($path -notmatch '[\\/]Sessions[\\/]' -and $path -notmatch '[\\/]Interop[\\/]') { exit 0 }
}
catch {
    exit 0
}

# A reminder and the place to read on. The rules themselves stand in AGENTS.md, so
# that there is no second copy to keep up to date.
$reason = @'
You are editing under Sessions\ or Interop\. Two invariants here are ones no
mechanism in this repository can fully catch: a process is (pid, creationFileTime)
and never a bare pid, and a browser is found by full image path and never by image
name -- the banned-symbol analyzer stops the framework calls and cannot see a new
native declaration. The rules are in src/BrowserAI/Interop/AGENTS.md and
src/BrowserAI/Sessions/AGENTS.md. They hold for every folder of that name. Read them.
'@

# No permissionDecision, so it asks and blocks nothing. With permission prompts
# bypassed, Claude Code turns an 'ask' given to a delegated agent into allow, so a gate
# here would hold only for a person. The tests hold what can be held.

@{
    hookSpecificOutput = @{
        hookEventName     = 'PreToolUse'
        additionalContext = $reason
    }
} | ConvertTo-Json -Depth 5 -Compress | Write-Output

exit 0
