# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Holds that making the test pack leaves the files of a release alone.

.DESCRIPTION
    Without -Before it returns the name and the SHA-256 of every file under the release
    folder, without `test-pack`. Given that answer later, it compares the folder with it,
    and ends with 1 when a file is gone, is new or has other bytes. It reads the bytes and
    no time, because a file that is gone has no time, and a program can set one back.

    It writes nothing. A list on the disk would need a place of its own, and in a folder
    that a person named, or beside it, there can be a file of theirs.

.PARAMETER Directory
    The release folder, `Releases` in a normal run.

.PARAMETER Before
    What this script returned before the test pack was made.

.EXAMPLE
    $before = ./Test-ShippingFiles.ps1 -Directory ./Releases
    ./Test-ShippingFiles.ps1 -Directory ./Releases -Before $before
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $Directory,

    [ValidateNotNull()]
    [System.Collections.IDictionary] $Before
)

$ErrorActionPreference = 'Stop'

$beside = 'test-pack' + [System.IO.Path]::DirectorySeparatorChar
$folder = (Resolve-Path -LiteralPath $Directory).ProviderPath
$now = [ordered]@{}

foreach ($file in Get-ChildItem -LiteralPath $folder -File -Recurse -Force) {
    $name = [System.IO.Path]::GetRelativePath($folder, $file.FullName)

    if (-not $name.StartsWith($beside, [System.StringComparison]::OrdinalIgnoreCase)) {
        $now[$name] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    }
}

if (-not $PSBoundParameters.ContainsKey('Before')) {
    Write-Host "Looked at $($now.Count) file(s) of a release under $folder."
    $now
    exit 0
}

$changes = @(@(
    $Before.Keys | Where-Object { -not $now.Contains($_) } | ForEach-Object { "gone: $_" }
    $now.Keys | Where-Object { -not $Before.Contains($_) } | ForEach-Object { "new: $_" }
    $now.Keys | Where-Object { $Before.Contains($_) -and $Before[$_] -ne $now[$_] } | ForEach-Object { "other bytes: $_" }
) | Sort-Object)

if ($changes.Count -ne 0) {
    foreach ($change in $changes) { Write-Host "  $change" }
    Write-Error "$($changes.Count) file(s) of a release under $folder changed while the test pack was made. The lines above name them." -ErrorAction Continue
    exit 1
}

Write-Host "The $($now.Count) file(s) of a release under $folder are as they were."
exit 0
