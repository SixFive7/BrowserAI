# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Writes the clearance snapshot the gate compares either side of every run.

.DESCRIPTION
    The suite installs a real pack under a test id, and the things below are the
    ones a run must not disturb. They are read before and after each run and
    compared; a difference stops the gate instead of being reported at the end.
    *Corrected 2026-10-13 (previously "the eight things below"), when the
    eleventh reading arrived: the ninth and the tenth had already left the
    number behind.*

      1. HKCU Uninstall\BrowserAI.app -- the maintainer's own Add/Remove entry,
         every value, because Velopack writes one key per pack id per user and an
         install under --installto still rewrites it.
      2. HKCU Uninstall\BrowserAI.app.test -- the suite's own, which must be
         ABSENT: every key under the test id is one the suite wrote, so one that
         outlives a run is a run that did not clean up.
      3. The real registration, which the install and uninstall hooks rewrite:
         the `browserai` entry of `mcpServers` in ~/.claude.json, READ AS A FILE
         AND PARSED, never asked of the client. Q281, decided 2026-09-24 by the
         maintainer, verbatim: "Q281 a". Until then this reading ran the client's
         own `mcp get` verb, which starts the client, health-checks the server it
         names, and may write ~/.claude.json, the one file every run has to be
         shown not to change. `SuiteCoverageTests.
         TheClearanceSnapshotReadsTheRegistrationWithoutStartingTheClient` holds
         it that way.
      4. %TEMP%\velopack_BrowserAI.app -- present means an apply was interrupted.
      5. The Start Menu shortcut, by length and SHA-256, because Velopack names
         it after the pack TITLE and removes shortcuts by target.
         AND THE SUITE'S OWN MUST BE ABSENT since 2026-12-25: the test pack is titled
         `BrowserAI (suite)`, its uninstall removes that shortcut, and a test host ended
         in the middle of a real-installer arm leaves it in the Start Menu.
         `SuiteCoverageTests.TheClearanceNamesTheSuitesOwnShortcutLeftBehind` holds it.
      6. ~\.codex\config.toml -- ADDED 2026-09-24 with the Codex half of
         registration. The hooks register with Codex now, and `codex mcp add`
         has no scope flag: it writes whichever configuration CODEX_HOME names,
         so a suite arm that forgot to move it writes the maintainer's own. Read
         as a FILE and not through `codex mcp get`, so the reading works on a
         machine with no CLI on it.
         ⚠️ THE ENTRY AND NOT THE FILE since 2026-09-24 -- Q292, the
         maintainer's words verbatim: "Q292 a - Same for claude code".
         (Previously "by length and SHA-256".) The Codex desktop app rewrites
         this file when it starts, so a whole-file hash stopped a gate on a
         change that was not BrowserAI's. What is compared now is the
         `[mcp_servers.browserai]` entry, line for line, and reading 3 is the
         same rule for Claude Code: the `browserai` entry and no other part of
         ~/.claude.json. `SuiteCoverageTests.
         TheClearanceComparesOnlyEachClientsBrowserAiEntry` runs this script
         against a scratch profile and holds both halves.

      7. HKCU\Environment\Path, read raw -- ADDED 2026-09-24 with Q294 b, the
         maintainer's words verbatim: "Q294 b". The hooks put the install's
         `current\` folder on the user's PATH and take it off again, and the test
         pack runs them in every gate, so the value must come out of every run
         byte-identical. Kind, length and SHA-256 of the unexpanded text, and the
         entries that name BrowserAI; `SuiteCoverageTests.
         TheClearanceReadsTheUserPathByteForByte` holds the line against the test
         host's own read.
         AND AN ENTRY UNDER THE SUITE'S SCRATCH FOLDER MUST BE ABSENT since
         2026-12-21 -- 230 a, the maintainer's words verbatim: "230 *". A
         real-installer arm's hooks put its scratch install's `current\` folder
         on this value and the arm's reclaim takes it off, so an entry under
         %LOCALAPPDATA%\BrowserAI-test-scratch is one a cut-off run left behind;
         until then such an entry compared equal either side of a run, and one
         was removed on 2026-12-15. Each is named with a line that removes it:
         the raw entry compared case for case, every other entry and the value's
         kind left as they were. That line writes the registry and announces
         nothing, so a program started from Explorer keeps the old value until
         the next sign-in or the next announcement of a change. `-EnvironmentKey`
         points this reading at a scratch key for `SuiteCoverageTests.
         TheClearanceNamesAUserPathEntryUnderTheSuitesScratchFolderWithTheLineThatRemovesIt`;
         the gate never passes it.

      8. The Task Scheduler's root folder -- ADDED 2026-09-25 with Q282 a, the
         maintainer's words verbatim: "Q282 a". The install and update hooks
         register a per-user logon task named `<pack id> sign-in <root key>` and
         the uninstall hook removes it, and the test pack runs those hooks from
         scratch roots in every gate: each `BrowserAI.app sign-in` task by name
         and the SHA-256 of its stored definition, which must not move, and every
         `BrowserAI.app.test` task, of which there must be none.
         `SuiteCoverageTests.TheClearanceNamesATestPackTaskLeftBehind` holds it.
         EVERY ID THAT EXTENDS THE SHIPPING ONE since 2026-12-25 (previously
         `BrowserAI.app.test *`, with a space, which a task of an id such as
         `BrowserAI.app.test.planted` does not match): a task whose name begins
         `BrowserAI.app.` is a test pack's, whatever its id, and must be absent. The
         shipping install's begins `BrowserAI.app sign-in` and is never among them.
         AND NO PROCESS MAY RUN FROM THE SUITE'S SCRATCH FOLDER since 2026-12-25. The
         Task Scheduler starts the background of a scratch install, so it is in no job
         of the suite and outlives a test host that is ended, with the node and the
         browser it started. Every process whose full image path lies under
         %LOCALAPPDATA%\BrowserAI-test-scratch is named with its pid, its creation time
         and that path, selected by the path and never by an image name, in
         `build/Get-ScratchProcesses.ps1`; a process Windows does not let this user
         open, an elevated one among them, is not seen. ONE LEFT SUSPENDED IS, since
         2026-12-26 (previously it was read as having no path, and the reading said
         `none`): a client or a RegisterAI whose starter was ended inside its start is
         left that way, and holds the folder. A run under way has such processes of
         its own, so this reading says something only under the lock that keeps other
         runs away, which is where a gate driver takes it.
         `SuiteCoverageTests.TheClearanceNamesAProcessLeftRunningFromTheScratchFolder`
         and `.TheClearanceNamesAProcessLeftSuspendedInTheScratchFolder` hold it.

      9. The toasts' activator under HKCU\Software\Classes -- ADDED 2026-10-10 with
         the maintainer's 9 a. The install and update hooks register a COM class for
         the application id the toasts are raised under, derived from that id, and
         the uninstall hook takes it back; the test pack's hooks do the same for
         `velopack.BrowserAI.app.test` in every gate. So the real id's class must
         come out of a run unchanged, and the test pack's must be absent: its
         `CustomActivator` value and the class it derives, read whether or not the
         value is still there, since an uninstall stopped half way can leave either.
         The tests may not write where Windows reads the class, so `-ClassesKey`
         points the reading at a scratch key for
         `SuiteCoverageTests.TheClearanceNamesATestPacksActivatorLeftBehind`; the gate
         never passes it.

     10. The folder links' scheme under HKCU\Software\Classes -- ADDED 2026-10-12 with
         the maintainer's 55 a and 72 a. The install and update hooks register a scheme
         whose command starts the install's own BrowserAI.exe, `browserai` for the
         shipping pack and `browserai-test` for the suite's test pack, and the uninstall
         hook takes it back. So `browserai` must come out of a run exactly as it went in,
         and `browserai-test` must be absent. `-ClassesKey` points this reading at a
         scratch key too, for `SuiteCoverageTests.TheClearanceNamesATestPacksLinkSchemeLeftBehind`.

     11. The tool-list records of this checkout's test hosts -- ADDED 2026-10-13 with
         the maintainer's 160 c, verbatim: "160 c". A relay keeps the tool list its
         client was last answered under the data root's `tool-lists`, in a file named
         for the client's pid and creation time (127 c), and a relay the suite starts
         is its test host's child. A session's start records its test host under
         `.work/clearance/test-hosts` by the same pid and creation time, and its end
         removes the records keyed by it, so a record keyed by a recorded test host
         is one a run left behind, and it must be absent. Only those: the installed
         BrowserAI keeps the maintainer's own records in the same folder, and every
         relay removes the records of clients that have gone, so the folder as a
         whole changes in a gate for reasons that are not the suite's. `-DataRoot`
         points the reading at a scratch data root for
         `SuiteCoverageTests.TheClearanceNamesAToolListRecordATestHostLeftBehind`; the
         gate never passes it.

     12. The permission rules about BrowserAI in ~/.claude/settings.json -- ADDED
         2026-12-25 for RegisterAI 1.0.0, whose register writes the rule
         `mcp__browserai__*` under `permissions.allow` in the user's own settings and
         whose unregister takes it out. A run that starts one without a scratch
         CLAUDE_CONFIG_DIR changes the maintainer's file, so every allow, ask and deny
         entry that names `mcp__browserai` must come out of a run exactly as it went
         in: a rule left behind and a rule taken away are both a difference. Those
         entries and nothing else of the file, which holds his other rules and his
         environment. Always the file under the profile, whatever CLAUDE_CONFIG_DIR
         says here. `SuiteCoverageTests.
         TheClearanceNamesEveryRuleAboutBrowserAiInClaudeCodesOwnSettings` runs the
         script against a scratch profile and holds it.

     13. The lines about BrowserAI in DeepSeek Harness's own settings -- ADDED
         2026-12-26 for RegisterAI 1.0.0, which BrowserAI calls without naming an app
         since that day, so that it writes this app's settings as well. Its entry is a
         row of ~/.dsh/cordis.patch.yml, and what the app's own pages write is in
         ~/.dsh/profiles/desktop/cordis.patch.yml. A run that starts a RegisterAI without
         a scratch DSH_HOME changes the maintainer's, so every line of the two that names
         `browserai`, in any case, must come out of a run exactly as it went in. Those
         lines and nothing else of the files, which hold his other servers and their
         variables. Always the files under the profile, whatever DSH_HOME says here.
         `SuiteCoverageTests.TheClearanceNamesEveryLineAboutBrowserAiInDeepSeekHarnessesOwnSettings`
         runs the script against a scratch profile and holds it.

    ⚠️ IT READS AND NEVER REPAIRS. A snapshot that fixed what it found would
    destroy the evidence of the run that broke it. On a difference the gate
    stops and a human looks; internals/TESTING.md says how to clear a dangling key.
    ⚠️ AND IT NAMES THE COMMAND THAT DOES -- 212 c, the maintainer's words
    verbatim: "212 c". Every reading flagged as one that must be absent is
    followed by a line `  remove with: <command>`, the PowerShell or `reg` line
    that clears it, which the four drivers print when their before snapshot
    flags anything and they refuse to start. Printed, never run.
    ⚠️ AND A READING OF SOMETHING THAT MUST BE ABSENT IS FLAGGED WHEN IT FAILS, since
    2026-12-26. It wrote `UNREADABLE` and the reason until then, the same line either
    side of a run, so the two compared equal and the gate called the machine clean.
    Such a line has no `remove with:`, because nobody knows yet what is there.
    `SuiteCoverageTests.AReadingOfWhatMustBeAbsentThatFailsIsFlagged` holds it.

.PARAMETER Tag
    Names the snapshot file under `.work/clearance/`.

.PARAMETER ClassesKey
    The key under HKCU the activator reading and the scheme reading read,
    `Software\Classes` unless a test names a scratch key of its own.

.PARAMETER DataRoot
    The data root the tool-list reading reads, the one every BrowserAI resolves
    when nothing names another, `%LOCALAPPDATA%\BrowserAI`, unless a test names a
    scratch one of its own.

.PARAMETER EnvironmentKey
    The key under HKCU the PATH reading reads, `Environment` unless a test names a
    scratch key of its own; the gate never passes it.

.EXAMPLE
    pwsh -File build/Get-ClearanceSnapshot.ps1 -Tag ord-ps-1-before
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Tag,
    [string] $ClassesKey = 'Software\Classes',
    [string] $DataRoot = (Join-Path ([System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::LocalApplicationData, [System.Environment+SpecialFolderOption]::DoNotVerify)) 'BrowserAI'),
    [string] $EnvironmentKey = 'Environment'
)

# Continue and not Stop: a snapshot that throws half way through reports
# nothing, and every reading below is allowed to be absent.
$ErrorActionPreference = 'Continue'
$PSStyle.OutputRendering = 'PlainText'

# A path in a printed command, single-quoted the way PowerShell reads it back.
function Quote([string] $text) { "'" + $text.Replace("'", "''") + "'" }

# A reading that says whether something is left behind which must be absent. One that
# fails says nothing about that, so its failure is flagged the way a leftover is and the
# drivers start nothing on it: until 2026-12-26 it printed a line no driver looked for, or
# the word a clean reading prints. Every error stops it, one a cmdlet only reports
# included, and the lines it wrote before that are kept. `SuiteCoverageTests.
# AReadingOfWhatMustBeAbsentThatFailsIsFlagged` holds it.
function Read-WhatMustBeAbsent([scriptblock] $Reading) {
    $ErrorActionPreference = 'Stop'
    try { & $Reading }
    catch { '  UNREADABLE <<< MUST BE ABSENT, and this reading failed: {0}' -f ($_.Exception.Message -replace '\s+', ' ') }
}

$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$out = @()

$uninstall = 'Software\Microsoft\Windows\CurrentVersion\Uninstall'

$real = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$uninstall\BrowserAI.app")
if ($real) {
    $out += 'ARP BrowserAI.app PRESENT'
    foreach ($name in ($real.GetValueNames() | Sort-Object)) {
        $out += ('  {0} {1} = {2}' -f $name, $real.GetValueKind($name), $real.GetValue($name))
    }
}
else {
    $out += 'ARP BrowserAI.app ABSENT'
}

$out += Read-WhatMustBeAbsent {
    $test = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$uninstall\BrowserAI.app.test")
    'ARP BrowserAI.app.test: ' + $(if ($test) { 'PRESENT <<< MUST BE ABSENT' } else { 'ABSENT' })
    if ($test) {
        ('  remove with: reg delete "HKCU\{0}\BrowserAI.app.test" /f, once its InstallLocation, {1}, is under %LocalAppData%\BrowserAI-test-scratch and gone' -f $uninstall, $test.GetValue('InstallLocation', '<none>'))
    }
}

# 3. The registration, out of the client's own file and never by starting the
# client (Q281 a). Opened for reading with every sharing mode, so a client
# writing the file at the same moment is neither blocked nor raced by a lock.
# -AsHashtable because the file can carry keys that differ only by case, and it
# returns an ordered table, so two snapshots print the keys in the same order.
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
if (Test-Path $shortcut) {
    $out += ('StartMenu BrowserAI.lnk PRESENT len={0} sha256={1}' -f (Get-Item $shortcut).Length, (Get-FileHash $shortcut -Algorithm SHA256).Hash)
}
else {
    $out += 'StartMenu BrowserAI.lnk ABSENT'
}

# The suite's own, which Velopack names after the test pack's title.
$suiteShortcut = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\BrowserAI (suite).lnk'
$out += Read-WhatMustBeAbsent {
    $suiteShortcutLeft = Test-Path -LiteralPath $suiteShortcut
    'StartMenu BrowserAI (suite).lnk: ' + $(if ($suiteShortcutLeft) { 'PRESENT <<< MUST BE ABSENT' } else { 'ABSENT' })
    if ($suiteShortcutLeft) {
        '  remove with: Remove-Item -LiteralPath {0}' -f (Quote $suiteShortcut)
    }
}

# 6. The Codex registration: the browserai entry of ~/.codex/config.toml and
# nothing else in that file (Q292 a). The whole file was hashed until
# 2026-09-24, and the Codex desktop app rewrites it when it starts, so a gate
# that spanned a Codex start stopped on a change that was not BrowserAI's.
# Read as text, every line of the entry verbatim, with the file opened under
# every sharing mode so a client writing it is neither blocked nor raced:
#   - a `[mcp_servers.browserai]` table and any `[mcp_servers.browserai.*]` sub-table,
#     which is the shape `codex mcp add` writes;
#   - a `browserai` key inside a `[mcp_servers]` table, and a top-level
#     `mcp_servers.browserai` key, which a person may write by hand.
# A value that runs over several lines is followed until its brackets close.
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

        $name = '(?:browserai|"browserai"|''browserai'')'
        $entryTable = "^\s*\[\s*mcp_servers\s*\.\s*$name\s*(?:\.[^\]]*)?\]\s*(?:#.*)?$"
        $serversTable = '^\s*\[\s*mcp_servers\s*\]\s*(?:#.*)?$'
        $anyTable = '^\s*\['
        $keyInServers = "^\s*$name\s*[.=]"
        $keyAtTop = "^\s*mcp_servers\s*\.\s*$name\s*[.=]"

        $table = ''
        $open = 0
        $entry = @()

        foreach ($line in ($toml -split "`r?`n")) {
            if ($open -gt 0) {
                # Inside a value that began on an earlier line of the entry.
                $entry += '  ' + $line.Trim()
                $open += ([regex]::Matches($line, '[\[{]').Count - [regex]::Matches($line, '[\]}]').Count)
                continue
            }

            if ($line -match $anyTable) {
                $table = if ($line -match $entryTable) { 'entry' } elseif ($line -match $serversTable) { 'servers' } else { 'other' }
                if ($table -eq 'entry') { $entry += '  ' + $line.Trim() }
                continue
            }

            $trimmed = $line.Trim()
            if ($trimmed.Length -eq 0 -or $trimmed.StartsWith('#')) { continue }

            $belongs = ($table -eq 'entry') -or
                ($table -eq 'servers' -and $line -match $keyInServers) -or
                ($table -eq '' -and $line -match $keyAtTop)

            if ($belongs) {
                $entry += '  ' + $trimmed
                $open = [regex]::Matches($line, '[\[{]').Count - [regex]::Matches($line, '[\]}]').Count
                if ($open -lt 0) { $open = 0 }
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
        $out += "  UNREADABLE: $($_.Exception.Message)"
    }
}
else {
    $out += '  ~/.codex/config.toml ABSENT'
}

# 7. The user's own PATH, read raw (Q294 b). The install and update hooks put
# the install's `current\` folder on HKCU\Environment\Path and the uninstall hook
# takes exactly that entry off, and the suite's test pack runs both hooks from
# scratch roots in every gate: the value has to come out of every run exactly as
# it went in. Its kind, its length and the SHA-256 of its unexpanded UTF-16 text,
# and every entry naming BrowserAI -- not the whole value, which lists the
# software installed on this machine.
#
# Whether a PATH entry names the suite's scratch folder or a folder under it: the
# entry with its quotes and the blanks around it dropped, its variables expanded and
# its path made full. An entry that is not a full path names no folder here.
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

        # 230 a, 2026-12-15: an entry under the suite's scratch folder is one a cut-off run
        # left behind, and it must be absent. Each distinct entry is named once, with a line
        # that removes every occurrence of it, compared as the value holds it, case for case.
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

# 8. The per-user logon task (Q282 a). The install and update hooks register one
# task per install root in the scheduler's root folder, named for the pack id and
# the root's key, and the uninstall hook removes it; the suite's test pack runs
# those hooks from scratch roots in every gate. So the real install's task, if
# there is one, must come out of a run byte-identical, and no task under the test
# pack's id may be left, nor under any other id that extends the shipping one, which
# is how a planted build derives its own. Read through the scheduler's own COM object,
# which only reads here; each task by name and the SHA-256 of the definition it stores.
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

# And what such a task starts: a process running from the suite's scratch folder. The
# listing is a script of its own, because it reads processes and this one compares the
# names of tasks and files, and NeverByImageNameTests refuses the two in one file.
$out += '--- processes running from %LOCALAPPDATA%\BrowserAI-test-scratch ---'
$out += Read-WhatMustBeAbsent {
    @(& (Join-Path $PSScriptRoot 'Get-ScratchProcesses.ps1'))
}

# 9. The toasts' activator (9 a, 2026-10-10). The class an application id's toasts
# start for a click is derived from the id the way ToastActivatorRegistration.ClassFor
# derives it: the SHA-256 of a fixed namespace and the id's UTF-8, cut to 128 bits,
# with the version and variant bits RFC 9562 gives a version 8. Derived here and not
# read off the id's CustomActivator value, so a class whose value is gone is still
# found. The real id's reading must not move; the test pack's must be absent.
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

# 10. The folder links' scheme (55 a and 72 a, 2026-10-11). The shipping pack's is
# `browserai`, the maintainer's, and LinkScheme.NameFor gives every other pack one of its
# own; the test pack's is `browserai-test`. The real one's reading must not move; the test
# pack's must be absent.
function Get-SchemeReading([string] $scheme) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("$ClassesKey\$scheme")
    $command = $null
    $present = $null -ne $key
    if ($key) {
        $open = $key.OpenSubKey('shell\open\command')
        if ($open) {
            $command = $open.GetValue('', $null)
            $open.Dispose()
        }
        $key.Dispose()
    }
    [pscustomobject]@{ Present = $present; Command = $command }
}

$out += "--- HKCU\$ClassesKey, the folder links' scheme ---"
$out += Read-WhatMustBeAbsent {
    $realScheme = Get-SchemeReading 'browserai'
    ('  browserai: {0}' -f $(if ($realScheme.Present) { 'starts=' + $(if ($null -ne $realScheme.Command) { $realScheme.Command } else { 'ABSENT' }) } else { 'ABSENT' }))
    $testScheme = Get-SchemeReading 'browserai-test'
    ('  browserai-test: {0}' -f $(if ($testScheme.Present) { 'PRESENT <<< MUST BE ABSENT (starts=' + $(if ($null -ne $testScheme.Command) { $testScheme.Command } else { 'ABSENT' }) + ')' } else { 'ABSENT' }))
    if ($testScheme.Present) {
        ('  remove with: Remove-Item -LiteralPath {0} -Recurse' -f (Quote "HKCU:\$ClassesKey\browserai-test"))
    }
}

# 11. The tool-list records of this checkout's test hosts (160 c, 2026-10-13). A
# record's name is `<client pid>-<client creation FILETIME>-<digest>.json`, and a
# file a write of one left beside it begins the same way (127 c). A session's start
# writes one file named `<pid>-<creation FILETIME>` under .work\clearance\test-hosts
# for its test host, and every relay the suite starts is that test host's child, so
# a record whose name begins with a recorded test host is the suite's. The names are
# split as ToolListRecordFile.ClientOf splits them. Nothing else in the folder is
# read: the maintainer's own records are his clients', and they come and go.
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

# 12. The permission rules about BrowserAI in the user's own Claude Code settings
# (RegisterAI 1.0.0, 2026-12-25). Read as reading 3 reads its file, with every sharing
# mode, and printed in the file's order. A rule names the server `browserai` as
# `mcp__browserai` or `mcp__browserai__` and more; `mcp__browserai2` is another
# server's, and `mcp__*` names no server. Nothing else of the file is printed, a
# parser's complaint included, since that quotes the text it stopped at.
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
            $out += '  UNREADABLE: it is not JSON'
        }
    }
}
else {
    $out += '  ~/.claude/settings.json ABSENT'
}

# 13. The lines about BrowserAI in DeepSeek Harness's own settings (RegisterAI 1.0.0,
# 2026-12-26). Read as reading 12 reads its file, with every sharing mode, and as lines and
# not as YAML: the app breaks a long row over several when it writes the file itself, and the
# lines that name the server or its program are what a run can leave behind or take away.
$out += '--- ~/.dsh, the lines naming browserai in cordis.patch.yml and profiles/desktop/cordis.patch.yml ---'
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
            $lines = @($reader.ReadToEnd() -split '\r?\n' | Where-Object { $_ -like '*browserai*' } | ForEach-Object { "  ${name}: $($_.Trim())" })
        }
        finally {
            $stream.Dispose()
        }
        $out += $(if ($lines.Count -gt 0) { $lines } else { "  ${name}: no line naming browserai" })
    }
    catch {
        $out += "  ${name}: UNREADABLE: $($_.Exception.Message)"
    }
}

$directory = Join-Path $root '.work' 'clearance'
if (-not (Test-Path $directory)) { $null = New-Item -ItemType Directory -Force -Path $directory }

$path = Join-Path $directory "$Tag.txt"
[System.IO.File]::WriteAllText($path, (($out -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding $false))
Write-Host "clearance snapshot -> $path"
