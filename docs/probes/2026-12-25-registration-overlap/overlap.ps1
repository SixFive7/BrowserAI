# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Installs the suite's pack twice into one scratch root and starts the first install's
    logon task while the second install's hook runs, to see whether the hook's registration
    pass and the background's overlap.

.PARAMETER Setup
    The suite's installer, Releases\test-pack\BrowserAI.test-installer.exe.

.PARAMETER Work
    A folder that does not exist yet, under the user's profile. The install root, the data
    root, the update feed and both clients' scratch homes go into it, and it is left behind.

.PARAMETER Out
    Where the readings go: events.txt, processes.txt, the two setup logs and the product's log.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Setup,
    [Parameter(Mandatory)] [string] $Work,
    [Parameter(Mandatory)] [string] $Out)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (Test-Path -LiteralPath $Work) { throw "$Work is there already." }

$install = Join-Path $Work 'install'
$data = Join-Path $Work 'data'
$feed = Join-Path $Work 'feed'
$claude = Join-Path $Work 'claude'
$codex = Join-Path $Work 'codex'
foreach ($folder in $install, $data, $feed, $claude, $codex, $Out) { $null = New-Item -ItemType Directory -Force -Path $folder }

$env:BROWSERAI_ROOT = $data
$env:BROWSERAI_UPDATE_FEED = $feed
$env:CLAUDE_CONFIG_DIR = $claude
$env:CODEX_HOME = $codex

$events = [System.Collections.Generic.List[string]]::new()
function Add-Event([string] $what) { $events.Add(('{0:o} {1}' -f [DateTime]::UtcNow, $what)) }

# Started with no window and never through the shell.
function Start-Hidden([string] $file, [string[]] $arguments) {
    $start = [System.Diagnostics.ProcessStartInfo]::new($file)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
    [System.Diagnostics.Process]::Start($start)
}

function Read-Log {
    $logs = Join-Path $data 'logs'
    if (-not (Test-Path -LiteralPath $logs)) { return '' }
    $text = ''
    foreach ($file in Get-ChildItem -LiteralPath $logs -Filter 'browserai-*.log' -File) {
        $stream = [System.IO.FileStream]::new($file.FullName, 'Open', 'Read', 'ReadWrite, Delete')
        try { $text += [System.IO.StreamReader]::new($stream).ReadToEnd() } finally { $stream.Dispose() }
    }
    $text
}

function Get-HookCount { [regex]::Matches((Read-Log), "Velopack's Install hook is running").Count }

# Every process whose image is in this install, by its path.
$seen = [ordered]@{}
function Read-Processes {
    $now = [DateTime]::UtcNow
    foreach ($each in Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, CreationDate, ExecutablePath) {
        if (-not $each.ExecutablePath -or -not $each.ExecutablePath.StartsWith($install, [StringComparison]::OrdinalIgnoreCase)) { continue }
        $key = '{0} {1:o}' -f $each.ProcessId, $each.CreationDate.ToUniversalTime()
        if (-not $seen.Contains($key)) {
            $seen[$key] = [pscustomobject]@{ Id = $each.ProcessId; Parent = $each.ParentProcessId; Created = $each.CreationDate.ToUniversalTime(); Path = $each.ExecutablePath.Substring($install.Length + 1); LastSeen = $now }
        }
        $seen[$key].LastSeen = $now
    }
}

try {
    Add-Event 'first install starts'
    $first = Start-Hidden $Setup @('--silent', '--log', (Join-Path $Out 'setup-1.log'), '--installto', $install)
    $first.WaitForExit()
    Add-Event "first install exited $($first.ExitCode), $(Get-HookCount) install hook(s) in the log"

    $task = Get-ScheduledTask -TaskPath '\' | Where-Object { @($_.Actions | Where-Object { $_.PSObject.Properties['Execute'] -and $_.Execute -and $_.Execute.StartsWith($install, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0 }
    if (-not $task) { throw 'The first install registered no logon task.' }
    Add-Event "the first install's task: $($task.TaskName)"

    Add-Event 'second install starts'
    $second = Start-Hidden $Setup @('--silent', '--log', (Join-Path $Out 'setup-2.log'), '--installto', $install)

    while ((Get-HookCount) -lt 2 -and -not $second.HasExited) { Start-Sleep -Milliseconds 20 }
    Add-Event "the second install's hook runs; its setup has exited: $($second.HasExited)"

    Start-ScheduledTask -TaskPath '\' -TaskName $task.TaskName
    Add-Event "the first install's task was started"

    while (-not $second.HasExited) { Read-Processes; Start-Sleep -Milliseconds 50 }
    Add-Event "second install exited $($second.ExitCode)"
    Read-Processes
}
finally {
    $update = Join-Path $install 'Update.exe'
    if (Test-Path -LiteralPath $update) {
        $removal = Start-Hidden $update @('--uninstall', '--silent')
        $removal.WaitForExit()
        Add-Event "uninstall exited $($removal.ExitCode)"
    }

    $events | Set-Content -LiteralPath (Join-Path $Out 'events.txt')
    $seen.Values | Sort-Object Created | ForEach-Object { '{0} parent {1} created {2:o} last seen {3:o} {4}' -f $_.Id, $_.Parent, $_.Created, $_.LastSeen, $_.Path } | Set-Content -LiteralPath (Join-Path $Out 'processes.txt')
    Read-Log | Set-Content -LiteralPath (Join-Path $Out 'browserai.log')

    'left behind:'
    '  tasks: ' + (@(Get-ScheduledTask -TaskPath '\' | Where-Object { @($_.Actions | Where-Object { $_.PSObject.Properties['Execute'] -and $_.Execute -and $_.Execute.StartsWith($install, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0 } | ForEach-Object TaskName) -join ', ')
    '  PATH entries: ' + (@([Environment]::GetEnvironmentVariable('Path', 'User') -split ';' | Where-Object { $_.StartsWith($Work, [StringComparison]::OrdinalIgnoreCase) }) -join ', ')
    '  processes: ' + (@(Get-CimInstance Win32_Process -Property ProcessId, ExecutablePath | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($Work, [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { "$($_.ProcessId) $($_.ExecutablePath)" }) -join ', ')
}

$events
