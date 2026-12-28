# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
# Row 218, inside a kill-on-close job of slot.ps1: observer, page server, the copy of Firefox and its driver.
param([string]$Run, [string]$Firefox, [string]$Node, [string]$Pwsh)
$ErrorActionPreference = 'Stop'
$probe = Join-Path $PSScriptRoot 'bin\LinkProbe.exe'
foreach ($a in @(@('observe'), @('serve', 'p1', '0'))) { $null = Start-Process -FilePath $probe -ArgumentList $a -PassThru }
$port = Join-Path $Run 'serve-p1.port'; $end = [DateTime]::UtcNow.AddSeconds(15)
while (-not (Test-Path -LiteralPath $port) -and [DateTime]::UtcNow -lt $end) { Start-Sleep -Milliseconds 200 }
if (-not (Test-Path -LiteralPath $port)) { exit 20 }
Start-Sleep -Milliseconds 300
$url = 'http://127.0.0.1:' + (Get-Content -LiteralPath $port).Trim() + '/t1/'
Push-Location $PSScriptRoot
& $Node driver.mjs $Firefox $Run $url $Pwsh (Split-Path $PSScriptRoot) *> (Join-Path $Run 'driver.txt')
$code = $LASTEXITCODE
[IO.File]::WriteAllText((Join-Path $Run 'stop.flag'), 'over'); Start-Sleep -Milliseconds 1500
exit $code
