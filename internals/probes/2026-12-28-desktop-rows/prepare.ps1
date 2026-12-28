# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
# Once, before the run: the copy of the installed Firefox and the link probe. Shows nothing, starts no browser.
# -Neighbour is the probe folder of internals/probes/2026-10-11-link-start. Its program knows two installed browsers by path;
# here it reads the one path it may record a window's title of from browsers.txt beside it.
param([string]$Neighbour = (Join-Path $PSScriptRoot '..\2026-10-11-link-start\probe'))
$ErrorActionPreference = 'Stop'; $desk = $PSScriptRoot; $to = Join-Path $desk 'r218\firefox'
if (-not (Test-Path -LiteralPath $to)) { Copy-Item -LiteralPath 'C:\Program Files\Mozilla Firefox' -Destination $to -Recurse }
$null = New-Item -ItemType Directory -Force (Join-Path $to 'distribution')
'{"policies":{"DisableAppUpdate":true,"DisableTelemetry":true,"DisableDefaultBrowserAgent":true,"DontCheckDefaultBrowser":true,"DisableFirefoxStudies":true,"OverrideFirstRunPage":"","OverridePostUpdatePage":""}}' | Set-Content -LiteralPath (Join-Path $to 'distribution\policies.json') -Encoding ascii
$probe = Join-Path $desk 'r218\probe'
if (-not (Test-Path -LiteralPath $probe)) {
  $null = New-Item -ItemType Directory $probe
  Get-ChildItem -LiteralPath $Neighbour -File | Copy-Item -Destination $probe
  $at = Join-Path $probe 'Program.cs'; $code = Get-Content -LiteralPath $at -Raw
  $list = [regex]'(?s)(private static readonly string\[\] Browsers =)\s*\[.*?\];'
  if ($list.Matches($code).Count -ne 1) { throw 'the list of browsers is not where it was in Program.cs' }
  $code = $list.Replace($code, '$1 File.Exists(Path.Combine(AppContext.BaseDirectory, "browsers.txt")) ? File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "browsers.txt")) : [];')
  [IO.File]::WriteAllText($at, $code)
  $at = Join-Path $probe 'LinkProbe.csproj'; [IO.File]::WriteAllText($at, (Get-Content -LiteralPath $at -Raw).Replace('net10.0-windows', 'net11.0-windows'))
}
Push-Location $probe
(Get-Process -Id $PID).PriorityClass = 'BelowNormal'
dotnet publish -c Release -o ..\bin -p:UseSharedCompilation=false -nodeReuse:false; if ($LASTEXITCODE) { exit $LASTEXITCODE }
Pop-Location
[IO.File]::WriteAllText((Join-Path $desk 'r218\bin\browsers.txt'), (Join-Path $to 'firefox.exe'))
exit 0
