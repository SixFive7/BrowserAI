# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
# One arm of row 115: one browser, started by CreateProcessW, watched for five seconds, then ended by pid.
# Started by slot.ps1 inside a kill-on-close job while slot.ps1's own window holds the foreground.
param([string]$Name, [string]$Exe, [int]$Flag, [string]$Run, [string]$Root)
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $PSScriptRoot 'Fg.cs')
$log = Join-Path $Run "115-$Name.log"
$profile115 = Join-Path $Run "profile-$Name"; $null = New-Item -ItemType Directory -Force $profile115
$line = if ($Exe.EndsWith('firefox.exe')) { "-no-remote -profile `"$profile115`" about:blank" } else { "--user-data-dir=`"$profile115`" --no-first-run --no-default-browser-check about:blank" }
"SPI_GETFOREGROUNDLOCKTIMEOUT $([Fg]::ForegroundLockTimeout()) ms" | Set-Content -LiteralPath (Join-Path $Run 'lock-timeout.txt')
$root115 = 0
$lines = [Fg]::Arm($Exe, $line, $Run, ($Flag -eq 1), 5000, [ref]$root115)
# titles of windows that are not the browser's are somebody else's: only the tree's are kept
$lines | ForEach-Object { if ($_ -like '*fgInTree=False*') { $_ -replace ' title=.*?\] visible=', '] visible=' } else { $_ } } | Set-Content -LiteralPath $log -Encoding utf8
$tree = @(); $t = $lines | Where-Object { $_ -like 'TREE *' } | Select-Object -Last 1; if ($t) { $tree = $t.Substring(5).Split(',') | ForEach-Object { [int]$_ } }
foreach ($q in $tree) { $p = Get-Process -Id $q -ErrorAction SilentlyContinue; if ($p -and $p.Path -and $p.Path.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase)) { Stop-Process -Id $q -Force -ErrorAction SilentlyContinue } }
Start-Sleep -Milliseconds 700
$polls = @($lines | Where-Object { $_ -like 't=*fgInTree=*' })
"SUMMARY polls=$($polls.Count) polls with the browser in front=$(@($polls | Where-Object { $_ -like '*fgInTree=True*' }).Count) polls with a visible window of the browser=$(@($polls | Where-Object { $_ -notlike '*visible=0*' }).Count)" | Add-Content -LiteralPath $log -Encoding utf8
exit 0
