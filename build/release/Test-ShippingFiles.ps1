# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Holds that making the test pack leaves the files of a release alone.

.DESCRIPTION
    With -Take it writes down the name and the SHA-256 of every file under the release
    folder, without `test-pack`. Without it, it compares the folder with that list, and
    ends with 1 when a file is gone, is new or has other bytes. It reads the bytes and no
    time, because a file that is gone has no time, and a program can set one back.

    A list that did not hold is removed, so that nobody takes the pack made meanwhile for
    one that left the release alone.

.PARAMETER Directory
    The release folder, `Releases` in a normal run.

.PARAMETER List
    The file with the names and the hashes.

.PARAMETER Take
    Writes the list, and compares nothing.

.EXAMPLE
    ./Test-ShippingFiles.ps1 -Directory ./Releases -List ./artifacts/release-files.txt -Take
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $Directory,

    [Parameter(Mandatory = $true)]
    [string] $List,

    [switch] $Take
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

if ($Take) {
    [System.IO.File]::WriteAllText($List, -join ($now.GetEnumerator() | ForEach-Object { "$($_.Value) $($_.Key)`n" }))
    Write-Host "Wrote down $($now.Count) file(s) of a release under $folder."
    exit 0
}

$before = @{}

foreach ($line in [System.IO.File]::ReadAllLines($List)) {
    $hash, $name = $line -split ' ', 2
    $before[$name] = $hash
}

$changes = @(@(
    $before.Keys | Where-Object { -not $now.Contains($_) } | ForEach-Object { "gone: $_" }
    $now.Keys | Where-Object { -not $before.ContainsKey($_) } | ForEach-Object { "new: $_" }
    $now.Keys | Where-Object { $before.ContainsKey($_) -and $before[$_] -ne $now[$_] } | ForEach-Object { "other bytes: $_" }
) | Sort-Object)

if ($changes.Count -ne 0) {
    Remove-Item -LiteralPath $List -Force
    foreach ($change in $changes) { Write-Host "  $change" }
    Write-Error "$($changes.Count) file(s) of a release under $folder changed while the test pack was made. The lines above name them." -ErrorAction Continue
    exit 1
}

Write-Host "The $($now.Count) file(s) of a release under $folder are as they were."
exit 0
