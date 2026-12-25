# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

# Scratch driver for the Q303 rendering pass. Prepares each state under
# .work\window-render and renders the PUBLISHED configuration app on a private
# desktop through Render.exe. Never touches the real client configurations.
param(
    [string[]] $Only = @()
)

$ErrorActionPreference = 'Stop'
$W = 'C:\Source\SixFive7\BrowserAI\.work\window-render'
$Render = "$W\bin\render\Render.exe"
$I = "$W\i"
$S = "$I\current\BrowserAI.Server.exe"
$A = "$I\current\BrowserAI.exe"
$IS = "$W\is"
$SS = "$IS\current\BrowserAI.Server.exe"
$AS = "$IS\current\BrowserAI.exe"
$DEV = "$W\dev\current"
$AD = "$DEV\BrowserAI.exe"
$PUB = 'C:\Source\SixFive7\BrowserAI\src\BrowserAI.App\bin\Release\net10.0-windows\win-x64\publish\BrowserAI.exe'
$Version = '1.1.1-alpha.0.127'
$utf8 = [Text.UTF8Encoding]::new($false)

function Write-Feed([string] $dir, [string] $version) {
    New-Item -ItemType Directory -Force $dir | Out-Null
    if ($version) {
        $json = '{"Assets":[{"PackageId":"BrowserAI.app.render","Version":"' + $version + '","Type":"Full","FileName":"BrowserAI.app.render-' + $version + '-full.nupkg","SHA1":"0000000000000000000000000000000000000000","SHA256":"0000000000000000000000000000000000000000000000000000000000000000","Size":55000000}]}'
        [IO.File]::WriteAllText("$dir\releases.win.json", $json, $utf8)
    }
}

Write-Feed "$W\feeds\same" $Version
Write-Feed "$W\feeds\newer" '1.2.0'
Write-Feed "$W\feeds\older" '1.0.0'
Write-Feed "$W\feeds\broken" $null

function New-State([string] $n) {
    $st = @{
        Name = $n
        Claude = "$W\c\$n"
        Codex = "$W\x\$n"
        Data = "$W\d\$n"
    }
    foreach ($d in $st.Claude, $st.Codex, $st.Data) {
        if (Test-Path $d) { Remove-Item -Recurse -Force $d }
        New-Item -ItemType Directory -Force $d | Out-Null
    }
    return $st
}

function Write-ClaudeUser($st, [string] $command) {
    $file = Join-Path $st.Claude '.claude.json'
    if ($command -eq 'MALFORMED') {
        [IO.File]::WriteAllText($file, '{"mcpServers": {"browserai": {"type": "stdio", "command": ', $utf8)
        return
    }
    $doc = @{ mcpServers = @{ browserai = [ordered]@{ type = 'stdio'; command = $command; args = @(); env = @{} } } }
    [IO.File]::WriteAllText($file, ($doc | ConvertTo-Json -Depth 6), $utf8)
}

function Write-CodexUser($st, [string] $command) {
    $file = Join-Path $st.Codex 'config.toml'
    if ($command -eq 'MALFORMED') {
        [IO.File]::WriteAllText($file, "[mcp_servers.browserai`ncommand = 'unterminated`n", $utf8)
        return
    }
    [IO.File]::WriteAllText($file, "[mcp_servers.browserai]`ncommand = '$command'`nargs = []`n", $utf8)
}

function Write-ClaudeProject([string] $project, [string] $command) {
    New-Item -ItemType Directory -Force $project | Out-Null
    $doc = @{ mcpServers = @{ browserai = [ordered]@{ type = 'stdio'; command = $command; args = @(); env = @{} } } }
    [IO.File]::WriteAllText("$project\.mcp.json", ($doc | ConvertTo-Json -Depth 6), $utf8)
}

function Write-CodexProject([string] $project, [string] $command) {
    New-Item -ItemType Directory -Force "$project\.codex" | Out-Null
    [IO.File]::WriteAllText("$project\.codex\config.toml", "[mcp_servers.browserai]`ncommand = '$command'`nargs = []`n", $utf8)
}

function Invoke-Render($st, [string] $label, [string] $exe, [string] $cwd, [hashtable] $extra, [string[]] $steps, [switch] $Hang) {
    $envArgs = @(
        '--env', "CLAUDE_CONFIG_DIR=$($st.Claude)",
        '--env', "CODEX_HOME=$($st.Codex)",
        '--env', "BROWSERAI_ROOT=$($st.Data)",
        '--unset', 'VELOPACK_FIRSTRUN',
        '--unset', 'VELOPACK_RESTART'
    )
    $feed = "$W\feeds\same"
    if ($extra) {
        foreach ($k in $extra.Keys) {
            if ($k -eq 'BROWSERAI_UPDATE_FEED') { $feed = $extra[$k]; continue }
            $envArgs += @('--env', "$k=$($extra[$k])")
        }
    }
    $envArgs += @('--env', "BROWSERAI_UPDATE_FEED=$feed")
    $opts = @('run', '--label', $label, '--exe', $exe, '--cwd', $cwd, '--log', "$W\logs\$label.log") + $envArgs
    if ($Hang) { $opts += '--hang-listener' }
    & $Render @opts -- @steps | Out-Null
    Get-Content "$W\logs\$label.log" | Where-Object { $_ -notmatch '^\s+child .*visible=False' }

    # The same state, through the app's own non-interactive path.
    $report = "$W\reports\$label.json"
    $ropts = @('run', '--label', "rep-$label", '--exe', $exe, '--arg', '--report', '--arg', $report, '--cwd', $cwd, '--log', "$W\logs\rep-$label.log") + $envArgs
    & $Render @ropts -- 'waitexit:60000' | Out-Null
    $rl = Get-Content "$W\logs\rep-$label.log"
    ($rl | Where-Object { $_ -match 'waitexit|exit code|remaining' }) -join ' | '
}

function Std([string] $png) { return @('wait', 'sleep:1500', 'dpi', "shot:$W\images\$png", 'children', 'close:30000') }
function Want([string] $n) { return ($Only.Count -eq 0) -or ($Only -contains $n) }

# 01 -- nothing registered, opened the way the Start Menu opens it (cwd = install root).
if (Want '01') {
    $st = New-State '01'
    Invoke-Render $st '01-nothing-registered' $A $I @{} (Std '01-nothing-registered.png')
}

# 02 -- Claude Code registered at user scope, Codex found but not registered.
if (Want '02') {
    $st = New-State '02'
    Write-ClaudeUser $st $S
    Invoke-Render $st '02-claude-registered-codex-not' $A $I @{} (Std '02-claude-registered-codex-not.png')
}

# 03 -- both clients registered at user scope.
if (Want '03') {
    $st = New-State '03'
    Write-ClaudeUser $st $S
    Write-CodexUser $st $S
    Invoke-Render $st '03-both-registered' $A $I @{} (Std '03-both-registered.png')
}

# 04 -- Claude Code registered in a project only; started inside that project.
if (Want '04') {
    $st = New-State '04'
    $proj = "$W\p\04\myrepo"
    if (Test-Path "$W\p\04") { Remove-Item -Recurse -Force "$W\p\04" }
    Write-ClaudeProject $proj $S
    Invoke-Render $st '04-claude-in-project' $A $proj @{} (Std '04-claude-in-project.png')
}

# 05 -- everything: both clients at user scope and in the project the window was started in. The twelve-link state.
if (Want '05') {
    $st = New-State '05'
    $proj = "$W\p\05\myrepo"
    if (Test-Path "$W\p\05") { Remove-Item -Recurse -Force "$W\p\05" }
    Write-ClaudeUser $st $S
    Write-CodexUser $st $S
    Write-ClaudeProject $proj $S
    Write-CodexProject $proj 'BrowserAI.Server.exe'
    Invoke-Render $st '05-everything-registered' $A $proj @{} (Std '05-everything-registered.png')
}

# 06 -- stale: Claude Code names the pre-split app binary, Codex names a server file that is gone.
if (Want '06') {
    $st = New-State '06'
    Write-ClaudeUser $st "$I\current\BrowserAI.exe"
    Write-CodexUser $st "$I\current\BrowserAI.Server.old.exe"
    Invoke-Render $st '06-stale-registrations' $A $I @{} (Std '06-stale-registrations.png')
}

# 07 -- another install's entry in Claude Code, and a Codex configuration Codex cannot read.
if (Want '07') {
    $st = New-State '07'
    Write-ClaudeUser $st 'D:\Tools\BrowserAI.app\current\BrowserAI.Server.exe'
    Write-CodexUser $st 'MALFORMED'
    Invoke-Render $st '07-foreign-and-codex-unreadable' $A $I @{} (Std '07-foreign-and-codex-unreadable.png')
}

# 08 -- a Claude Code configuration that is not JSON; Codex registered.
if (Want '08') {
    $st = New-State '08'
    Write-ClaudeUser $st 'MALFORMED'
    Write-CodexUser $st $S
    Invoke-Render $st '08-claude-unreadable' $A $I @{} (Std '08-claude-unreadable.png')
}

# 09 -- the installer's first run, both registered by the install hook.
if (Want '09') {
    $st = New-State '09'
    Write-ClaudeUser $st $S
    Write-CodexUser $st $S
    Invoke-Render $st '09-first-run' $A $I @{ VELOPACK_FIRSTRUN = 'true' } (Std '09-first-run.png')
}

# 10 -- the restart after an update.
if (Want '10') {
    $st = New-State '10'
    Write-ClaudeUser $st $S
    Write-CodexUser $st $S
    Invoke-Render $st '10-after-update' $A $I @{ VELOPACK_RESTART = 'true' } (Std '10-after-update.png')
}

function UpdateSteps([string] $png) { return @('wait', 'sleep:1200', 'click:101', 'sleep:4000', "shot:$W\images\$png", 'children', 'close:30000') }

# 11 -- Check for updates, and the feed offers 1.2.0.
if (Want '11') {
    $st = New-State '11'
    Write-ClaudeUser $st $S
    Write-CodexUser $st $S
    Invoke-Render $st '11-update-available' $A $I @{ BROWSERAI_UPDATE_FEED = "$W\feeds\newer" } (UpdateSteps '11-update-available.png')
}

# 12 -- Check for updates, and the feed offers this version.
if (Want '12') {
    $st = New-State '12'
    Write-ClaudeUser $st $S
    Write-CodexUser $st $S
    Invoke-Render $st '12-update-up-to-date' $A $I @{ BROWSERAI_UPDATE_FEED = "$W\feeds\same" } (UpdateSteps '12-update-up-to-date.png')
}

# 13 -- Check for updates against a feed with no manifest.
if (Want '13') {
    $st = New-State '13'
    Write-ClaudeUser $st $S
    Write-CodexUser $st $S
    # A loopback port nothing listens on: the connection is refused, which is what an unreachable feed looks like.
    Invoke-Render $st '13-update-check-failed' $A $I @{ BROWSERAI_UPDATE_FEED = 'http://127.0.0.1:1/' } @('wait', 'sleep:1200', 'click:101', 'sleep:9000', "shot:$W\images\13-update-check-failed.png", 'children', 'close:30000')
}

# 14 -- Check for updates, and the feed offers an OLDER version (AllowVersionDowngrade is on).
if (Want '14') {
    $st = New-State '14'
    Write-ClaudeUser $st $S
    Write-CodexUser $st $S
    Invoke-Render $st '14-update-older-offered' $A $I @{ BROWSERAI_UPDATE_FEED = "$W\feeds\older" } (UpdateSteps '14-update-older-offered.png')
}

# 15 -- Check for updates against a feed that accepts the connection and never answers.
if (Want '15') {
    $st = New-State '15'
    Write-ClaudeUser $st $S
    Write-CodexUser $st $S
    Invoke-Render $st '15-update-checking' $A $I @{ BROWSERAI_UPDATE_FEED = 'http://127.0.0.1:{PORT}/' } @('wait', 'sleep:1200', 'click:101', 'sleep:3000', "shot:$W\images\15-update-checking.png", 'children', 'close:30000') -Hang
}

# 16 -- a newer package is staged in the install's packages directory.
if (Want '16') {
    $st = New-State '16'
    New-Item -ItemType Directory -Force "$IS\packages" | Out-Null
    $pkg = "$IS\packages\BrowserAI.app.render-1.2.0-full.nupkg"
    if (-not (Test-Path $pkg)) {
        Add-Type -AssemblyName System.IO.Compression
        $zip = [IO.Compression.ZipFile]::Open($pkg, 'Create')
        $entry = $zip.CreateEntry('BrowserAI.app.render.nuspec')
        $writer = [IO.StreamWriter]::new($entry.Open(), $utf8)
        $writer.Write(((Get-Content -Raw "$IS\current\sq.version") -replace [regex]::Escape("<version>$Version</version>"), '<version>1.2.0</version>'))
        $writer.Dispose()
        $zip.Dispose()
    }
    Write-ClaudeUser $st $SS
    Write-CodexUser $st $SS
    Invoke-Render $st '16-update-staged' $AS $IS @{} @('wait', 'sleep:1500', 'dpi', "shot:$W\images\16-update-staged.png", 'children', 'close:12000')
}

# 17 -- a build that is not installed, run out of a current directory beside its server.
if (Want '17') {
    $st = New-State '17'
    Invoke-Render $st '17-not-installed' $AD $DEV @{} (Std '17-not-installed.png')
}

# 18 -- the repository's own publish folder: no current directory, so no server is composed.
if (Want '18') {
    $st = New-State '18'
    Invoke-Render $st '18-server-refused-publish-folder' $PUB (Split-Path $PUB) @{} (Std '18-server-refused-publish-folder.png')
}

# 19 -- the two folder pickers, opened and cancelled (never OK).
if (Want '19') {
    $st = New-State '19'
    Invoke-Render $st '19-folder-pickers' $A $I @{} @('wait', 'sleep:1500', 'click:130', "modal:$W\images\19a-picker-register-in-project-claude.png", 'sleep:800', 'click:151', "modal:$W\images\19b-picker-remove-from-a-project-codex.png", 'sleep:800', "shot:$W\images\19c-after-pickers-cancelled.png", 'close:30000')
}

# 20 -- after one click: Register for all my Codex projects (the real codex, writing the scratch CODEX_HOME).
if (Want '20') {
    $st = New-State '20'
    Write-ClaudeUser $st $S
    Invoke-Render $st '20-after-codex-register-click' $A $I @{} @('wait', 'sleep:1500', 'click:111', 'sleep:9000', "shot:$W\images\20-after-codex-register-click.png", 'children', 'close:30000')
}
