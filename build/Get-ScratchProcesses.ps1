# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Names every process that runs from the suite's scratch folder.

.DESCRIPTION
    Part of the clearance's eighth reading, build/Get-ClearanceSnapshot.ps1, which prints
    what this writes. A real-installer arm installs into a scratch folder, and the Task
    Scheduler starts the background of that install, so the background is in no job of the
    suite: it outlives a test host that is ended, with the node and the browser it started.

    One line per process, with its pid, its creation time in UTC and its full image path,
    marked as one that must be absent, and a line under it that ends that process. The
    processes are chosen by their full image path and never by an image name. The line that
    ends one takes the pid, holds the process open, and ends it only while its creation time
    and its path are the ones printed, so a pid that Windows gave to another process since
    then ends nothing.

    With none, the one line `  none`. A process whose path Windows does not give this user,
    such as an elevated one, is not seen.

    It reads and ends nothing: the lines are printed, never run.

.PARAMETER Scratch
    The folder, `%LOCALAPPDATA%\BrowserAI-test-scratch` unless a caller names another.
#>
[CmdletBinding()]
param(
    [string] $Scratch = (Join-Path ([System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::LocalApplicationData, [System.Environment+SpecialFolderOption]::DoNotVerify)) 'BrowserAI-test-scratch')
)

$under = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($Scratch)) + '\'

$found = @(Get-CimInstance -ClassName Win32_Process -Property ProcessId, ExecutablePath -ErrorAction Stop |
    Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($under, [System.StringComparison]::OrdinalIgnoreCase) } |
    Sort-Object ExecutablePath, ProcessId)

$named = 0
foreach ($entry in $found) {
    # The process itself, for its creation time to the tick, which the removal compares.
    # One that ended since it was listed is not left behind.
    $process = Get-Process -Id $entry.ProcessId -ErrorAction SilentlyContinue
    if ($null -eq $process -or $null -eq $process.StartTime -or $process.Path -ne $entry.ExecutablePath) { continue }

    $created = $process.StartTime.ToFileTimeUtc()
    $path = "'" + $process.Path.Replace("'", "''") + "'"
    $named++

    '  pid {0} created {1} {2} <<< MUST BE ABSENT' -f $process.Id, [System.DateTime]::FromFileTimeUtc($created).ToString('o', [System.Globalization.CultureInfo]::InvariantCulture), $process.Path
    '  remove with: $left = Get-Process -Id {0}; $null = $left.Handle; if ($left.StartTime.ToFileTimeUtc() -eq {1} -and $left.Path -eq {2}) {{ $left.Kill() }}' -f $process.Id, $created, $path
}

if ($named -eq 0) { '  none' }
