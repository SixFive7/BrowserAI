# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Refuses a publish log that shows no full pass of the native compiler.

.DESCRIPTION
    New-Release.ps1 fails a release on anything ILC complains about in its console
    output. `IlcCompile` is an incremental target: when the assemblies did not change,
    MSBuild skips it and links the old object file. The publish succeeds, the log holds
    nothing of ILC's, and the scan would pass without having read a compilation.

    ILC prints `Generating native code` when, and only when, it compiles. This script
    looks for that line and not for a number of lines, which changes with the SDK and
    the verbosity. Holds for ILC 11.0 at `-v:normal`; check again by publishing twice
    without a change between and comparing the two logs.

.PARAMETER Log
    The publish log to read.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Log
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSStyle.OutputRendering = 'PlainText'
$ErrorView = 'NormalView'

if (-not (Test-Path -LiteralPath $Log)) {
    Write-Error "There is no publish log at $Log, so whether ILC ran cannot be established."
    exit 1
}

$text = Get-Content -LiteralPath $Log -Raw

# Both the line and the target's header: the header also stands in a message that the
# target was skipped.
$compiled = ($text -match '(?m)^\s*Generating native code\s*$') -and ($text -match '(?m)^\s*IlcCompile:\s*$')
$skipped = $text -match 'Skipping target "IlcCompile"'

if ($compiled) {
    Write-Host "ILC ran a full pass ($((Get-Content -LiteralPath $Log).Count) lines read)."
    exit 0
}

$why = if ($skipped) {
    'the log says "Skipping target ""IlcCompile"" because all output files are up-to-date", so the native object was relinked from a previous run'
} else {
    'the log carries neither "IlcCompile:" nor "Generating native code"'
}

Write-Error ("This publish did not compile: $why. HALT-A reads ILC's console output, so it would be scanning a " +
    "compilation that did not happen and could not fail. Remove src\BrowserAI\obj\Release\*\win-x64\native and publish again. Log: $Log")
exit 1
