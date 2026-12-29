# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
#
# PreToolUse reminder for upstream-review.json. It adds the way to the review procedure
# to the context of whoever edits that file. The gate itself is the release: the tests
# compare the file with what the build resolved.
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

# This check decides. The `if` rule in settings.json selects the same file, but a wrong
# pattern there goes unnoticed.
$isSubAgent = $false
try {
    $raw = [Console]::In.ReadToEnd()
    if ([string]::IsNullOrWhiteSpace($raw)) { exit 0 }

    $payload = $raw | ConvertFrom-Json

    $path = $payload.tool_input.file_path
    if ([string]::IsNullOrWhiteSpace($path)) { exit 0 }
    if ((Split-Path -Path $path -Leaf) -ne 'upstream-review.json') { exit 0 }

    # Claude Code adds agent_id to the input for a delegated agent alone. Under StrictMode
    # a missing property is an error, so its name is looked up.
    $isSubAgent = [bool]($payload.PSObject.Properties.Name -contains 'agent_id')
}
catch {
    exit 0
}

# A reminder and the place to read on. The steps stand in internals/UPSTREAM-REVIEW.md,
# so that there is no second copy to keep up to date.
$reason = @'
This edits upstream-review.json, the marker that gates adoption of a new upstream
version.

A red marker test is NOT a stale file to fix. It means the review has not happened yet,
and editing this file to make the test pass defeats the only mechanism that catches what
a green suite cannot: upstream changing its behaviour and not its surface.

There is a written procedure for that review, and it is not optional: internals/UPSTREAM-REVIEW.md
in the repository root. Read it now and follow it there. It is the single source of truth
for what a review consists of and for what the entry has to record, and it is deliberately
not restated here, because a copy of it would drift.

Nothing here blocks this edit. The gate is the RELEASE, and it is mechanical: the build
diffs the snapshots against the resolved payload, runs the full suite, and fails if this
file does not adjudicate what moved. See internals/TESTING.md, "The upstream-review gate".
'@

# No permissionDecision, so it asks and blocks nothing. With permission prompts
# bypassed, Claude Code turns an 'ask' given to a delegated agent into allow, so a gate
# here would hold only for a person. $isSubAgent is not used: it is what a
# gate would need.

@{
    hookSpecificOutput = @{
        hookEventName     = 'PreToolUse'
        additionalContext = $reason
    }
} | ConvertTo-Json -Depth 5 -Compress | Write-Output

exit 0
