# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Writes down everything of this user's own that a run of the suite must not change.

.DESCRIPTION
    The suite installs a real installer under an id of its own. A gate driver takes this
    snapshot before and after each run and stops on a difference. In each snapshot what
    belongs to the shipping install must stay the same, and what belongs to the suite's
    test install must be absent.

      1. The Add/Remove entry `BrowserAI.app`, every value. Velopack keeps one entry per
         pack id, whatever folder an install went to.
      2. The Add/Remove entry `BrowserAI.app.test`: absent.
      3. The `browserai` entry of `mcpServers` in ~/.claude.json. The file is read and
         Claude Code is never started, because a start can write that file.
      4. %TEMP%\velopack_BrowserAI.app, which an interrupted update leaves behind.
      5. The Start Menu entry `BrowserAI`, by length and SHA-256, and the test pack's
         `BrowserAI (suite)`: absent.
      6. The `browserai` entry of ~/.codex/config.toml, line by line, and nothing else of
         the file, which Codex rewrites by itself.
      7. The user's PATH in HKCU\Environment, unexpanded: kind, length, SHA-256, and the
         entries that name BrowserAI. An entry under the suite's scratch folder: absent.
      8. The sign-in tasks in the Task Scheduler's root folder: the shipping install's by
         name and the SHA-256 of its definition; a task of any `BrowserAI.app.<more>`
         id: absent. And no process may run from the suite's scratch folder: the Task
         Scheduler starts the background of a test install, which no job of the suite
         holds. build/test/Get-ScratchProcesses.ps1 lists those. A run under way has such
         processes of its own, so this reading counts only under the installer lock.
      9. The COM class behind the toasts under HKCU\Software\Classes: the shipping id's
         unchanged, the test pack's absent.
     10. The scheme of the folder links there: `browserai` unchanged, `browserai-test`
         absent.
     11. In the data folder's `tool-lists`, the records of this checkout's test hosts:
         absent. Others belong to this user's own sessions, which come and go.
     12. The permission rules that name `mcp__browserai` in ~/.claude/settings.json.
     13. The rows that name `browserai` in DeepSeek Harness's two settings files under
         ~/.dsh.

    It reads and never repairs, because a repair would remove the evidence. Under every
    reading that must be absent stands a line `remove with: <command>`; a gate that finds
    one before its first run prints it and starts nothing. When such a reading fails, it is
    flagged like something left behind, because it does not show that nothing is there.

    When a reading of something that must stay the same fails, the rest is still written
    down, and then the exit code is 1: two failed readings look alike, whatever a run did
    between them. A file that is not there is no failure.

    An older snapshot under the same tag is removed before the first reading, and the exit
    code is 1 when it cannot be removed or the new one cannot be written. So a gate never
    reads another run's snapshot for its own.

    SuiteCoverageTests drives the readings against scratch keys and folders.

.PARAMETER Tag
    Names the snapshot file under `.work/clearance/`.

.PARAMETER ClassesKey
    The key under HKCU that readings 9 and 10 read. Defaults to `Software\Classes`; a
    gate never passes it.

.PARAMETER DataRoot
    The data folder reading 11 reads. Defaults to `%LOCALAPPDATA%\BrowserAI`; a gate
    never passes it.

.PARAMETER EnvironmentKey
    The key under HKCU that reading 7 reads. Defaults to `Environment`; a gate never
    passes it.

.EXAMPLE
    pwsh -File build/test/Get-ClearanceSnapshot.ps1 -Tag ord-ps-1-before
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Tag,
    [string] $ClassesKey = 'Software\Classes',
    [string] $DataRoot = (Join-Path ([System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::LocalApplicationData, [System.Environment+SpecialFolderOption]::DoNotVerify)) 'BrowserAI'),
    [string] $EnvironmentKey = 'Environment'
)

# Not 'Stop': every reading may find nothing, and a snapshot that stops half way says
# nothing about the rest.
$ErrorActionPreference = 'Continue'
$PSStyle.OutputRendering = 'PlainText'

# A path in a printed command, quoted the way PowerShell reads it back.
function Quote([string] $text) { "'" + $text.Replace("'", "''") + "'" }

# Runs a reading of something that must be absent. A failure is flagged the way a
# leftover is, also one a cmdlet only reports, and the lines written before it are kept.
function Read-WhatMustBeAbsent([scriptblock] $Reading) {
    $ErrorActionPreference = 'Stop'
    try { & $Reading }
    catch { '  UNREADABLE <<< MUST BE ABSENT, and this reading failed: {0}' -f ($_.Exception.Message -replace '\s+', ' ') }
}

# What could not be read of all that must stay the same. The script ends with an error for it.
$unread = [System.Collections.Generic.List[string]]::new()

# Runs a reading of something that must stay the same, and notes one that fails.
function Read-WhatMustStay([string] $What, [scriptblock] $Reading) {
    $ErrorActionPreference = 'Stop'
    try { & $Reading }
    catch {
        $unread.Add($What)
        '  UNREADABLE: {0}' -f ($_.Exception.Message -replace '\s+', ' ')
    }
}

$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..' '..'))
$path = Join-Path $root '.work' 'clearance' "$Tag.txt"
try {
    $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) -ErrorAction Stop
    [System.IO.File]::Delete($path)
}
catch {
    [Console]::Error.WriteLine("$path of an earlier run could not be removed, so nothing was read: $($_.Exception.GetBaseException().Message)")
    exit 1
}

$out = @()

$uninstall = 'Software\Microsoft\Windows\CurrentVersion\Uninstall'

$out += Read-WhatMustStay 'the entry BrowserAI.app in the list of installed apps' {
    $real = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$uninstall\BrowserAI.app")
    if ($real) {
        'ARP BrowserAI.app PRESENT'
        foreach ($name in ($real.GetValueNames() | Sort-Object)) {
            '  {0} {1} = {2}' -f $name, $real.GetValueKind($name), $real.GetValue($name)
        }
    }
    else {
        'ARP BrowserAI.app ABSENT'
    }
}

$out += Read-WhatMustBeAbsent {
    $test = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$uninstall\BrowserAI.app.test")
    'ARP BrowserAI.app.test: ' + $(if ($test) { 'PRESENT <<< MUST BE ABSENT' } else { 'ABSENT' })
    if ($test) {
        ('  remove with: reg delete "HKCU\{0}\BrowserAI.app.test" /f, once its InstallLocation, {1}, is under %LocalAppData%\BrowserAI-test-scratch and gone' -f $uninstall, $test.GetValue('InstallLocation', '<none>'))
    }
}

# 3. Claude Code's registration, opened with every sharing mode so that a program
# writing the file is not held up. -AsHashtable, because the file can hold keys that
# differ only in case, and it keeps their order.
$claudeJson = Join-Path $env:USERPROFILE '.claude.json'
$out += '--- ~/.claude.json mcpServers.browserai, parsed read-only ---'
if (Test-Path -LiteralPath $claudeJson) {
    try {
        $stream = [System.IO.File]::Open($claudeJson, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
        try {
            $reader = New-Object System.IO.StreamReader($stream)
            $parsed = $reader.ReadToEnd() | ConvertFrom-Json -AsHashtable
        }
        finally {
            $stream.Dispose()
        }

        $servers = $parsed['mcpServers']
        if ($servers -and $servers.Contains('browserai')) {
            $entry = $servers['browserai']
            foreach ($key in ($entry.Keys | Sort-Object)) {
                $out += ('  {0} = {1}' -f $key, (ConvertTo-Json -InputObject $entry[$key] -Compress -Depth 10))
            }
        }
        else {
            $out += '  browserai ABSENT at user scope'
        }
    }
    catch {
        $unread.Add('~/.claude.json')
        $out += "  UNREADABLE: $($_.Exception.Message)"
    }
}
else {
    $out += '  ~/.claude.json ABSENT'
}

$staging = Join-Path $env:TEMP 'velopack_BrowserAI.app'
$out += Read-WhatMustBeAbsent {
    $stagingLeft = Test-Path -LiteralPath $staging
    'TEMP velopack_BrowserAI.app: ' + $(if ($stagingLeft) { 'PRESENT <<< MUST BE ABSENT' } else { 'ABSENT' })
    if ($stagingLeft) {
        '  remove with: Remove-Item -LiteralPath {0} -Recurse -Force, once no BrowserAI update is being applied' -f (Quote $staging)
    }
}

$shortcut = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\BrowserAI.lnk'
$out += Read-WhatMustStay 'the entry BrowserAI in the Start menu' {
    if (Test-Path -LiteralPath $shortcut) {
        'StartMenu BrowserAI.lnk PRESENT len={0} sha256={1}' -f (Get-Item -LiteralPath $shortcut).Length, (Get-FileHash -LiteralPath $shortcut -Algorithm SHA256).Hash
    }
    else {
        'StartMenu BrowserAI.lnk ABSENT'
    }
}

# The suite's own, named after the test pack's title.
$suiteShortcut = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\BrowserAI (suite).lnk'
$out += Read-WhatMustBeAbsent {
    $suiteShortcutLeft = Test-Path -LiteralPath $suiteShortcut
    'StartMenu BrowserAI (suite).lnk: ' + $(if ($suiteShortcutLeft) { 'PRESENT <<< MUST BE ABSENT' } else { 'ABSENT' })
    if ($suiteShortcutLeft) {
        '  remove with: Remove-Item -LiteralPath {0}' -f (Quote $suiteShortcut)
    }
}

# 6. Codex's registration, line for line as it stands in the file:
#   - a `[mcp_servers.browserai]` table with its sub-tables, which `codex mcp add` writes;
#   - or, as a person may write it, each line about browserai at the top of the file or in
#     the table `[mcp_servers]`. The line after it can be about another server, with a value
#     that is nobody's business here. The line `[mcp_servers]` stands before them, because
#     without it the same keys are no registration.
# Another server can have browserai in a longer name, as in browserai_dev, or in a value. So
# the whole name counts, with or without quotes around it, and only where a key stands.
# TOML has many ways to write one value, so no value is read here, only whether it ends on
# its own line: every string is closed, and every bracket outside them. One that does not
# counts up to the next table, and a few of those lines can be about something else. A line
# that begins with `[` is taken for the next table.
$endsOnItsLine = [regex] @'
(?x)^(?:
    """(?:\\.|(?!""")[^\\])*""" | "(?:\\.|[^"\\])*"(?!") |
    '''(?:(?!''').)*''' | '[^']*'(?!') |
    [^"'\[\]{}\#] | (?<open>[\[{]) | (?<-open>[\]}])
)*(?(open)(?!))(?:\#.*)?$
'@
$servers = '(?<q>["'']?)mcp_servers\k<q>\s*'
$browserai = '(?<n>["'']?)browserai\k<n>\s*'
$ourTable = "^\s*\[\s*$servers\.\s*$browserai[.\]]"
$ourLine = "^\s*(?:$servers\.\s*)?$browserai[.=]|^\s*$servers=[^#]*[{,]\s*$browserai[.=]"
$codex = Join-Path $env:USERPROFILE '.codex\config.toml'
$out += '--- ~/.codex/config.toml [mcp_servers.browserai], read as text ---'
if (Test-Path -LiteralPath $codex) {
    try {
        $stream = [System.IO.File]::Open($codex, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
        try {
            $reader = New-Object System.IO.StreamReader($stream)
            $toml = $reader.ReadToEnd()
        }
        finally {
            $stream.Dispose()
        }

        $entry = @()
        $ours = $false
        $canBegin = $true
        $goesOn = $false
        $above = $null

        foreach ($line in ($toml -split "`r?`n")) {
            if ($line -match '^\s*\[') {
                $ours = $line -match $ourTable
                $canBegin = $line -match "^\s*\[\s*$servers\]"
                $goesOn = $false
                $above = if ($canBegin) { $line }
            }
            elseif ($canBegin -and -not $goesOn) {
                $ours = $line -match $ourLine
                $goesOn = $ours -and -not $endsOnItsLine.IsMatch($line)
            }

            # Without the empty lines: Codex puts one before a table that it adds.
            if ($ours -and $line.Trim()) {
                if ($above) { $entry += '  ' + $above }
                $above = $null
                $entry += '  ' + $line
            }
        }

        if ($entry.Count -gt 0) {
            $out += $entry
        }
        else {
            $out += '  browserai ABSENT from config.toml'
        }
    }
    catch {
        $unread.Add('~/.codex/config.toml')
        $out += "  UNREADABLE: $($_.Exception.Message)"
    }
}
else {
    $out += '  ~/.codex/config.toml ABSENT'
}

# 7. The user's PATH, unexpanded. The whole value is not printed, because it lists what
# is installed on this PC.
#
# Whether an entry lies under the suite's scratch folder: without its quotes and blanks,
# expanded and made full. An entry that is no full path names no folder here.
function Test-UnderScratch([string] $entry, [string] $scratch) {
    $folder = [System.Environment]::ExpandEnvironmentVariables($entry.Trim().Trim('"').Trim())
    if (-not [System.IO.Path]::IsPathFullyQualified($folder)) { return $false }
    try {
        $full = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($folder))
    }
    catch {
        return $false
    }
    $full.Equals($scratch, [System.StringComparison]::OrdinalIgnoreCase) -or
        $full.StartsWith($scratch + '\', [System.StringComparison]::OrdinalIgnoreCase)
}

$out += "--- HKCU\$EnvironmentKey Path, read raw ---"
$out += Read-WhatMustBeAbsent {
    $environment = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($EnvironmentKey)
    if ($environment -and ($environment.GetValueNames() -contains 'Path')) {
        $kind = $environment.GetValueKind('Path')
        $text = [string] $environment.GetValue('Path', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $hash = [System.Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::Unicode.GetBytes($text)))
        ('  kind={0} chars={1} sha256={2}' -f $kind, $text.Length, $hash)
        $ours = @($text.Split(';') | Where-Object { $_ -match 'BrowserAI' })
        '  entries naming BrowserAI: ' + $(if ($ours.Count -gt 0) { $ours -join ' | ' } else { 'none' })

        # Each distinct entry once, with a line that removes every copy of it, compared case
        # for case.
        $scratch = Join-Path ([System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::LocalApplicationData, [System.Environment+SpecialFolderOption]::DoNotVerify)) 'BrowserAI-test-scratch'
        $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
        $left = @($text.Split(';') | Where-Object { (Test-UnderScratch $_ $scratch) -and $seen.Add($_) })
        '  entries under %LOCALAPPDATA%\BrowserAI-test-scratch: ' + $(if ($left.Count -gt 0) { ($left -join ' | ') + ' <<< MUST BE ABSENT' } else { 'none' })
        foreach ($entry in $left) {
            ('  remove with: $environment = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey({0}, $true); $environment.SetValue(''Path'', (@($environment.GetValue(''Path'', '''', ''DoNotExpandEnvironmentNames'').Split('';'') | Where-Object {{ $_ -cne {1} }}) -join '';''), $environment.GetValueKind(''Path'')); $environment.Dispose()' -f (Quote $EnvironmentKey), (Quote $entry))
        }
    }
    else {
        '  Path ABSENT'
    }
}

# 8. The sign-in tasks, through the scheduler's own COM object, which only reads here.
# An id that extends the shipping one is a test's, whatever follows the dot.
$out += '--- Task Scheduler root folder, the sign-in tasks ---'
$out += Read-WhatMustBeAbsent {
    $scheduler = New-Object -ComObject Schedule.Service
    $scheduler.Connect()
    $all = @($scheduler.GetFolder('\').GetTasks(1))
    $realTasks = @($all | Where-Object { $_.Name -like 'BrowserAI.app sign-in *' } | Sort-Object Name)
    if ($realTasks.Count -eq 0) {
        '  BrowserAI.app sign-in: none'
    }
    foreach ($task in $realTasks) {
        $digest = [System.Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::Unicode.GetBytes([string] $task.Xml)))
        ('  {0} sha256={1}' -f $task.Name, $digest)
    }
    $testTasks = @($all | Where-Object { $_.Name -like 'BrowserAI.app.*' } | Sort-Object Name)
    '  tasks of a test pack, BrowserAI.app.*: ' + $(if ($testTasks.Count -gt 0) { ($testTasks.Name -join ' | ') + ' <<< MUST BE ABSENT' } else { 'none' })
    foreach ($task in $testTasks) {
        ('  remove with: Unregister-ScheduledTask -TaskPath ''\'' -TaskName {0} -Confirm:$false' -f (Quote $task.Name))
    }
}

# What such a task started. In a script of its own, because this one compares names of
# files and tasks, and NeverByImageNameTests refuses that beside reading processes.
$out += '--- processes running from %LOCALAPPDATA%\BrowserAI-test-scratch ---'
$out += Read-WhatMustBeAbsent {
    @(& (Join-Path $PSScriptRoot 'Get-ScratchProcesses.ps1'))
}

# 9. The toasts' COM class, derived from the id the way ToastActivatorRegistration.ClassFor
# does it, so that a class is found after its CustomActivator value has gone.
function Get-ActivatorClass([string] $id) {
    $namespace = [System.Convert]::FromHexString('8C1E1B8D5D864C479F2B6A0F3B1D2E71')
    $name = [System.Text.Encoding]::UTF8.GetBytes($id)
    $hash = [System.Security.Cryptography.SHA256]::HashData([byte[]] ($namespace + $name))
    $hash[6] = ($hash[6] -band 0x0F) -bor 0x80
    $hash[8] = ($hash[8] -band 0x3F) -bor 0x80
    $hex = [System.Convert]::ToHexString($hash, 0, 16)
    '{' + $hex.Substring(0, 8) + '-' + $hex.Substring(8, 4) + '-' + $hex.Substring(12, 4) + '-' + $hex.Substring(16, 4) + '-' + $hex.Substring(20, 12) + '}'
}

function Get-ActivatorReading([string] $id) {
    $class = Get-ActivatorClass $id
    $value = $null
    $command = $null
    $idKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$ClassesKey\AppUserModelId\$id")
    if ($idKey) {
        $value = $idKey.GetValue('CustomActivator', $null)
        $idKey.Dispose()
    }
    $classKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$ClassesKey\CLSID\$class")
    $present = $null -ne $classKey
    if ($classKey) {
        $server = $classKey.OpenSubKey('LocalServer32')
        if ($server) {
            $command = $server.GetValue('', $null)
            $server.Dispose()
        }
        $classKey.Dispose()
    }
    [pscustomobject]@{
        Class = $class
        Value = $value
        Present = $present -or ($null -ne $value)
        Command = $command
    }
}

$out += "--- HKCU\$ClassesKey, the toasts' activator ---"
$out += Read-WhatMustBeAbsent {
    $realActivator = Get-ActivatorReading 'velopack.BrowserAI.app'
    ('  velopack.BrowserAI.app class {0}: CustomActivator={1} starts={2}' -f $realActivator.Class,
        $(if ($null -ne $realActivator.Value) { $realActivator.Value } else { 'ABSENT' }),
        $(if ($null -ne $realActivator.Command) { $realActivator.Command } else { 'ABSENT' }))
    $testActivator = Get-ActivatorReading 'velopack.BrowserAI.app.test'
    ('  velopack.BrowserAI.app.test class {0}: {1}' -f $testActivator.Class,
        $(if ($testActivator.Present) {
            'PRESENT <<< MUST BE ABSENT (CustomActivator={0} starts={1})' -f $(if ($null -ne $testActivator.Value) { $testActivator.Value } else { 'ABSENT' }), $(if ($null -ne $testActivator.Command) { $testActivator.Command } else { 'ABSENT' })
        }
        else {
            'ABSENT'
        }))
    if ($testActivator.Present) {
        $removal = @()
        if ($null -ne [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$ClassesKey\CLSID\$($testActivator.Class)")) {
            $removal += 'Remove-Item -LiteralPath {0} -Recurse' -f (Quote "HKCU:\$ClassesKey\CLSID\$($testActivator.Class)")
        }
        if ($null -ne $testActivator.Value) {
            $removal += 'Remove-ItemProperty -LiteralPath {0} -Name CustomActivator' -f (Quote "HKCU:\$ClassesKey\AppUserModelId\velopack.BrowserAI.app.test")
        }
        '  remove with: ' + ($removal -join '; ')
    }
}

# 10. The folder links' scheme. LinkScheme.NameFor gives each pack its own.
function Get-SchemeReading([string] $scheme) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$ClassesKey\$scheme")
    $command = $null
    $marker = 'ABSENT'
    $present = $null -ne $key
    if ($key) {
        # Without this value Windows takes no link to the program, whatever command stands there.
        if ($null -ne $key.GetValue('URL Protocol', $null)) { $marker = 'present' }
        $open = $key.OpenSubKey('shell\open\command')
        if ($open) {
            $command = $open.GetValue('', $null)
            $open.Dispose()
        }
        $key.Dispose()
    }
    [pscustomobject]@{ Present = $present; Command = $command; Marker = $marker }
}

$out += "--- HKCU\$ClassesKey, the folder links' scheme ---"
$out += Read-WhatMustBeAbsent {
    $realScheme = Get-SchemeReading 'browserai'
    ('  browserai: {0}' -f $(if ($realScheme.Present) { 'starts=' + $(if ($null -ne $realScheme.Command) { $realScheme.Command } else { 'ABSENT' }) + ", URL Protocol=$($realScheme.Marker)" } else { 'ABSENT' }))
    $testScheme = Get-SchemeReading 'browserai-test'
    ('  browserai-test: {0}' -f $(if ($testScheme.Present) { 'PRESENT <<< MUST BE ABSENT (starts=' + $(if ($null -ne $testScheme.Command) { $testScheme.Command } else { 'ABSENT' }) + ')' } else { 'ABSENT' }))
    if ($testScheme.Present) {
        ('  remove with: Remove-Item -LiteralPath {0} -Recurse' -f (Quote "HKCU:\$ClassesKey\browserai-test"))
    }
}

# 11. The tool-list records of this checkout's test hosts. A record's name begins with
# its client's pid and creation time, and a run notes its test host under
# .work\clearance\test-hosts by the same two, which is how a record is known as the
# suite's.
$out += "--- the data root's tool-lists, the records of this checkout's test hosts ---"
$out += Read-WhatMustBeAbsent {
    $hostsFolder = Join-Path $root '.work' 'clearance' 'test-hosts'
    $hosts = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    if (Test-Path -LiteralPath $hostsFolder) {
        foreach ($file in (Get-ChildItem -LiteralPath $hostsFolder -File)) {
            if ($file.Name -match '^\d+-\d+$') { $null = $hosts.Add($file.Name) }
        }
    }
    $records = Join-Path $DataRoot 'tool-lists'
    $left = @()
    if ($hosts.Count -gt 0 -and (Test-Path -LiteralPath $records)) {
        $left = @(Get-ChildItem -LiteralPath $records -File | Where-Object {
                $parts = $_.Name.Split('-', 3)
                $parts.Count -eq 3 -and $hosts.Contains($parts[0] + '-' + $parts[1])
            } | ForEach-Object { $_.Name } | Sort-Object)
    }
    '  keyed by a test host: ' + $(if ($left.Count -gt 0) { ($left -join ' | ') + ' <<< MUST BE ABSENT' } else { 'none' })
    foreach ($name in $left) {
        ('  remove with: Remove-Item -LiteralPath {0}' -f (Quote (Join-Path $records $name)))
    }
}

# 12. The permission rules about BrowserAI, in the file's order. `mcp__browserai2` is
# another server's. A parser's complaint is not printed, because it quotes the file.
$claudeSettings = Join-Path $env:USERPROFILE '.claude\settings.json'
$out += '--- ~/.claude/settings.json, the permission rules naming mcp__browserai ---'
if (Test-Path -LiteralPath $claudeSettings) {
    $text = $null
    try {
        $stream = [System.IO.File]::Open($claudeSettings, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
        try {
            $reader = New-Object System.IO.StreamReader($stream)
            $text = $reader.ReadToEnd()
        }
        finally {
            $stream.Dispose()
        }
    }
    catch {
        $unread.Add('~/.claude/settings.json')
        $out += "  UNREADABLE: $($_.Exception.Message)"
    }

    if ($null -ne $text) {
        $parsed = $null
        try {
            $parsed = $text | ConvertFrom-Json -AsHashtable -ErrorAction Stop
            $permissions = if ($parsed -is [System.Collections.IDictionary]) { $parsed['permissions'] }
            $rules = @(foreach ($list in 'allow', 'ask', 'deny') {
                    $entries = if ($permissions -is [System.Collections.IDictionary]) { $permissions[$list] }
                    foreach ($rule in @($entries)) {
                        if ($rule -is [string] -and $rule -cmatch '^\s*mcp__browserai(__.*)?\s*$') { "  ${list}: $rule" }
                    }
                })
            $out += $(if ($rules.Count -gt 0) { $rules } else { '  no rule naming mcp__browserai' })
        }
        catch {
            $unread.Add('~/.claude/settings.json, which is not JSON')
            $out += '  UNREADABLE: it is not JSON'
        }
    }
}
else {
    $out += '  ~/.claude/settings.json ABSENT'
}

# 13. DeepSeek Harness's settings, as lines and not as YAML: the app breaks a long row
# over several lines when it writes the file. A line that has browserai as an id or as the
# name of a server stands for its whole row, because the other settings of that row are on
# lines without the name. As with Codex, another row can have it in a longer name or in a
# path, or in a comment. The row goes on to the next line that is no deeper than its dash.
# An empty line and a comment end nothing, wherever they stand. The indentation is kept,
# because it says what belongs to what.
$ourRow = '(?:^|[\s{,])(?<k>["'']?)(?:id|serverName)\k<k>\s*:\s*(?<n>["'']?)browserai\k<n>\s*(?:[,}#]|$)'
function Get-RowNaming([string[]] $Lines) {
    $taken = [System.Collections.Generic.SortedSet[int]]::new()
    for ($at = 0; $at -lt $Lines.Count; $at++) {
        if ($Lines[$at] -match '^\s*#' -or $Lines[$at] -notmatch $ourRow) { continue }
        $null = $taken.Add($at)
        $first = $at
        while ($first -ge 0 -and -not ($Lines[$first] -match '^ *-(\s|$)' -and ($first -eq $at -or (Get-Indent $Lines[$first]) -lt (Get-Indent $Lines[$at])))) { $first-- }
        if ($first -lt 0) { continue }
        $next = "^ {0,$(Get-Indent $Lines[$first])}[^\s#]"
        $last = $first
        while ($last + 1 -lt $Lines.Count -and $Lines[$last + 1] -notmatch $next) { $last++ }
        $taken.UnionWith([int[]] ($first..$last))
    }
    $taken | ForEach-Object { $Lines[$_] } | Where-Object { $_.Trim() }
}

function Get-Indent([string] $Line) { $Line.Length - $Line.TrimStart(' ').Length }

$out += '--- ~/.dsh, the rows naming browserai in cordis.patch.yml and profiles/desktop/cordis.patch.yml ---'
foreach ($name in 'cordis.patch.yml', 'profiles/desktop/cordis.patch.yml') {
    $file = Join-Path $env:USERPROFILE '.dsh' $name
    if (-not (Test-Path -LiteralPath $file)) {
        $out += "  ${name}: ABSENT"
        continue
    }
    try {
        $stream = [System.IO.File]::Open($file, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
        try {
            $reader = New-Object System.IO.StreamReader($stream)
            $lines = @(Get-RowNaming ($reader.ReadToEnd() -split '\r?\n') | ForEach-Object { "  ${name}: $_" })
        }
        finally {
            $stream.Dispose()
        }
        $out += $(if ($lines.Count -gt 0) { $lines } else { "  ${name}: no row naming browserai" })
    }
    catch {
        $unread.Add("~/.dsh/$name")
        $out += "  ${name}: UNREADABLE: $($_.Exception.Message)"
    }
}

try {
    [System.IO.File]::WriteAllText($path, (($out -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding $false))
}
catch {
    [Console]::Error.WriteLine("$path could not be written: $($_.Exception.GetBaseException().Message)")
    exit 1
}
Write-Host "clearance snapshot -> $path"
if ($unread.Count -gt 0) {
    [Console]::Error.WriteLine("$path cannot show whether a run left these alone, because they could not be read: $($unread -join '; ')")
    exit 1
}
exit 0
