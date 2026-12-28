# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
# Rows 114, 115 and 218 of internals/kb/re-verification.md in one unattended run. It puts windows on the screen, so it runs only
# in the slot the owner of the PC gave: without -Go it starts nothing.
#   pwsh -NoProfile -NonInteractive -File slot.ps1 -Check     reads only: is everything there
#   pwsh -NoProfile -NonInteractive -File slot.ps1 -Go        the run
#   pwsh -NoProfile -NonInteractive -File slot.ps1 -Restore   puts back what a run that was broken off left
# What comes on the screen: a small window of this script's; row 114, twice a terminal window of two seconds; row 115, four browser windows one after another, about
# six seconds each; row 218, one window of a COPY of the installed Firefox, and five times a folder window or
# Windows' folder picker, each closed after about four seconds. No keyboard and no mouse input is made.
# Time: about 2.5 minutes expected. Limits: 45 s for row 114, 25 s for each of the four arms of row 115, 170 s for
# row 218, 40 s to put things back and read the logs, so about 6 minutes at the very most. The PC must not be locked.
# Readings: desk\run-<UTC>\result.txt, with every log beside it.
param([switch]$Go, [switch]$Check, [switch]$Restore)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$desk = $PSScriptRoot
Add-Type -Path (Join-Path $desk 'Win.cs')
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$pwsh = [Environment]::ProcessPath
$node = 'C:\Program Files\nodejs\node.exe'
$firefox = Join-Path $desk 'r218\firefox\firefox.exe'
$probe = Join-Path $desk 'r218\bin\LinkProbe.exe'
$browsers = Join-Path $env:LOCALAPPDATA 'BrowserAI\browsers'
$chromium1 = Join-Path $browsers 'chromium-1259\chrome-win64\chrome.exe'
$firefox1 = Join-Path $browsers 'firefox-1588\firefox\firefox.exe'
$pointer = Join-Path $desk 'r218\bin\current-run.txt'
$scheme = 'Software\Classes\browserai-probe'
$cu = [Microsoft.Win32.Registry]::CurrentUser
$pump = [Action] { [Windows.Forms.Application]::DoEvents() }

function Test-Key([string]$path) { $k = $cu.OpenSubKey($path); if ($k) { $k.Dispose(); $true } else { $false } }
# every key and value name under the places a Firefox or a scheme writes, one per line
function Read-Names {
  $out = [Collections.Generic.List[string]]::new()
  function Walk([string]$p) { $k = $cu.OpenSubKey($p); if (-not $k) { return }; try { $out.Add("K $p"); foreach ($v in $k.GetValueNames()) { $out.Add("V $p|>$v") }; foreach ($s in $k.GetSubKeyNames()) { Walk "$p\$s" } } finally { $k.Dispose() } }
  Walk 'Software\Mozilla'; Walk 'Software\Classes\AppUserModelId'; Walk $scheme
  $out
}
# a value Firefox named after the copy: after a file in its folder, or after the folder itself with a bar behind it
function Test-CopysValue([string]$line, [string]$copy) {
  $line.StartsWith('V ') -and ($line.IndexOf("$copy\", [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $line.IndexOf("$copy|", [StringComparison]::OrdinalIgnoreCase) -ge 0)
}
function Restore-All([string]$run) {
  $said = [Collections.Generic.List[string]]::new()
  [IO.File]::WriteAllText((Join-Path $run 'stop.flag'), 'over')
  # windows: only the probe's own, only those that were not there before
  $before = [Collections.Generic.HashSet[long]]::new([long[]]@(Get-Content -LiteralPath (Join-Path $run 'windows-before.txt')))
  $left = @([Win]::Visible() | Where-Object { -not $before.Contains($_.Hwnd) -and (($_.Class -eq 'CabinetWClass' -and $_.Title -match 'Probe-[ABCDE]-p1') -or ($_.Class -eq '#32770' -and [Win]::ImageOf($_.Pid) -eq $probe)) })
  foreach ($w in $left) { $null = [Win]::AskToClose($w.Hwnd) }
  $said.Add("windows of the probe still open at the end, asked to close: $($left.Count)")
  # processes: the probe ends itself at stop.flag; what is left after 10 s is ended by pid, its path read from the same handle
  $end = [DateTime]::UtcNow.AddSeconds(10)
  do { $alive = @(Get-Process | Where-Object { $_.Path -and ($_.Path -eq $probe -or $_.Path.StartsWith((Join-Path $desk 'r218\firefox\'), [StringComparison]::OrdinalIgnoreCase)) }); if (-not $alive.Count) { break }; Start-Sleep -Milliseconds 300 } while ([DateTime]::UtcNow -lt $end)
  foreach ($p in $alive) { $said.Add("ended pid $($p.Id): $([Win]::EndIfItIs($p.Id, $p.Path))") }
  $said.Add("processes of the run left after 10 s: $($alive.Count)")
  # the scheme: only while its command names this probe
  if (Test-Key $scheme) {
    $k = $cu.OpenSubKey("$scheme\shell\open\command"); $command = if ($k) { [string]$k.GetValue(''); $k.Dispose() } else { '' }
    if ($command.IndexOf($probe, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $cu.DeleteSubKeyTree($scheme, $false); $said.Add('scheme key: removed') } else { $said.Add('scheme key: NOT this run''s, left alone') }
  } else { $said.Add('scheme key: absent') }
  # registry values Firefox wrote for the copy's own path and the empty key of its install hash, only those new since the run began, and nothing else
  $had = [Collections.Generic.HashSet[string]]::new([string[]]@(Get-Content -LiteralPath (Join-Path $run 'registry-before.txt')))
  $new = @(Read-Names | Where-Object { -not $had.Contains($_) }); $gone = 0; $copy = Join-Path $desk 'r218\firefox'
  foreach ($n in $new) {
    if (Test-CopysValue $n $copy) { $path, $name = $n.Substring(2) -split '\|>', 2; $k = $cu.OpenSubKey($path, $true); $k.DeleteValue($name, $false); $k.Dispose(); $gone++ }
    elseif ($n -match '^K (Software\\Mozilla\\Firefox\\Installer\\[0-9A-F]{16})$') { $at = $Matches[1]; $k = $cu.OpenSubKey($at); $empty = $k -and $k.ValueCount -eq 0 -and $k.SubKeyCount -eq 0; if ($k) { $k.Dispose() }; if ($empty) { $cu.DeleteSubKey($at, $false); $gone++ } }
  }
  $rest = @(Read-Names | Where-Object { -not $had.Contains($_) })
  $said.Add("registry names new after the run: $($new.Count), of the copied Firefox and removed: $gone, left: $($rest.Count)"); $rest | ForEach-Object { $said.Add("  left: $_") }
  $now = [Collections.Generic.HashSet[string]]::new([string[]]@(Read-Names)); $lost = @($had | Where-Object { -not $now.Contains($_) }); $said.Add("registry names gone since before the run: $($lost.Count)")
  $front = [long](Get-Content -LiteralPath (Join-Path $run 'front-before.txt'))
  $said.Add("the window that was in front before is in front again: $([Win]::Front($front))")
  $said
}

$need = [ordered]@{ 'node' = $node; 'console.exe' = (Join-Path $desk 'console.exe'); 'copy of the installed Firefox' = $firefox; 'link probe' = $probe; 'browsers.txt' = (Join-Path $desk 'r218\bin\browsers.txt'); 'puppeteer-core' = (Join-Path $desk 'r218\node_modules\puppeteer-core\package.json'); 'Chromium 1259' = $chromium1; 'Firefox 1588' = $firefox1 }
$missing = @($need.GetEnumerator() | Where-Object { -not (Test-Path -LiteralPath $_.Value) } | ForEach-Object { $_.Key })
if ($Restore) { $run = (Get-Content -LiteralPath $pointer -Raw).Trim(); Restore-All $run | Tee-Object -FilePath (Join-Path $run 'restored.txt'); return }
if ($Check -or -not $Go) {
  "missing: $(if ($missing.Count) { $missing -join ', ' } else { 'nothing' })"
  "the copy's browsers.txt names the copy: $((Test-Path -LiteralPath $need['browsers.txt']) -and (Get-Content -LiteralPath $need['browsers.txt'] -Raw).Trim() -eq $firefox)"
  "the scheme key exists already: $(Test-Key $scheme)"
  "registry names read: $((Read-Names).Count); visible windows read: $(@([Win]::Visible()).Count)"
  "job and exit code: $([Win]::RunInJob("$env:SystemRoot\System32\cmd.exe", 'cmd.exe /d /c exit 7', $desk, 5000, $pump)) (7 expected); limit: $([Win]::RunInJob("$env:SystemRoot\System32\cmd.exe", 'cmd.exe /d /c ping -n 9 127.0.0.1 >nul', $desk, 1000, $pump)) (-1 expected)"
  if (-not $Check) { 'nothing was started: -Go runs it' }
  return
}
if ($missing.Count) { throw "missing: $($missing -join ', ')" }
if (Test-Key $scheme) { throw 'the probe''s scheme key exists already: -Restore first' }

$run = Join-Path $desk ('run-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')); $null = New-Item -ItemType Directory $run
[IO.File]::WriteAllText($pointer, $run)
[Win]::Visible() | ForEach-Object { $_.Hwnd } | Set-Content -LiteralPath (Join-Path $run 'windows-before.txt')
[Win]::Foreground().Hwnd | Set-Content -LiteralPath (Join-Path $run 'front-before.txt')
Read-Names | Set-Content -LiteralPath (Join-Path $run 'registry-before.txt') -Encoding utf8
$result = Join-Path $run 'result.txt'
function Say([string]$m) { $l = '{0:yyyy-MM-ddTHH:mm:ss.fffZ} {1}' -f [DateTime]::UtcNow, $m; Add-Content -LiteralPath $result -Value $l -Encoding utf8; $l }

$form = [Windows.Forms.Form]::new(); $form.Text = 'BrowserAI check'; $form.Size = [Drawing.Size]::new(420, 120); $form.StartPosition = 'Manual'; $form.Location = [Drawing.Point]::new(40, 40)
$label = [Windows.Forms.Label]::new(); $label.Dock = 'Fill'; $label.Text = 'A check of BrowserAI is running. It opens and closes a few windows and ends by itself, within seven minutes at the most.'; $form.Controls.Add($label)
try {
  $form.Show(); $shown = [Win]::Show($form.Handle.ToInt64()); $pump.Invoke()
  Say "Windows $([Environment]::OSVersion.Version); this script's window shown: $shown; Chromium $((Get-Item -LiteralPath $chromium1).VersionInfo.FileVersion), Firefox $((Get-Item -LiteralPath $firefox1).VersionInfo.FileVersion), the copy of the installed Firefox $((Get-Item -LiteralPath $firefox).VersionInfo.FileVersion)"
  # row 114
  $code = [Win]::RunInJob((Join-Path $desk 'console.exe'), "console.exe `"$(Join-Path $run '114.txt')`"", $run, 45000, $pump)
  Say "114: exit $code"; Get-Content -LiteralPath (Join-Path $run '114.txt') | ForEach-Object { Say "114 $_" }
  # the condition of row 115 when this script's own window cannot be put in front: a window of an ancestor, as on 2026-10-03
  $ancestors = @(); $q = $PID; for ($i = 0; $i -lt 20 -and $q; $i++) { $c = Get-CimInstance Win32_Process -Filter "ProcessId=$q"; if (-not $c) { break }; $ancestors += [int]$c.ProcessId; $q = $c.ParentProcessId }
  # row 115: the arm that is expected to take the foreground goes last
  $held = 0
  foreach ($arm in @(@('firefox-flag', $firefox1, 1), @('firefox-noflag', $firefox1, 0), @('chromium-flag', $chromium1, 1), @('chromium-noflag', $chromium1, 0))) {
    $front = $false; for ($i = 0; $i -lt 5 -and -not $front; $i++) { $front = [Win]::Front($form.Handle.ToInt64()); [Windows.Forms.Application]::DoEvents() }
    $what = "this script's own window was in front at the start"
    if (-not $front -and $ancestors -contains [Win]::Foreground().Pid) { $front = $true; $what = 'a window of a process above this script was in front at the start' }
    if (-not $front) { Say "115 $($arm[0]): SKIPPED, no window of this script or of a process above it could be put in front, so the row's condition does not hold"; continue }
    $held++
    $code = [Win]::RunInJob($pwsh, "`"$pwsh`" -NoProfile -NonInteractive -File `"$desk\arm115.ps1`" -Name $($arm[0]) -Exe `"$($arm[1])`" -Flag $($arm[2]) -Run `"$run`" -Root `"$browsers`"", $run, 25000, $pump)
    [Windows.Forms.Application]::DoEvents()
    $log = Join-Path $run "115-$($arm[0]).log"; $summary = if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log | Select-Object -Last 1 } else { 'no log' }
    Say "115 $($arm[0]): $what; exit $code; $summary"
  }
  # row 218
  if (-not $held) { Say '218: SKIPPED, no window can be put in front: is the PC locked?'; return }
  $register = [Win]::RunInJob($probe, "`"$probe`" register", $run, 10000, $pump); $prepare = [Win]::RunInJob($probe, "`"$probe`" prepare", $run, 10000, $pump)
  if ($register -ne 0 -or $prepare -ne 0) { Say "218: SKIPPED, register $register, prepare $prepare" } else {
    $code = [Win]::RunInJob($pwsh, "`"$pwsh`" -NoProfile -NonInteractive -File `"$desk\r218\part218.ps1`" -Run `"$run`" -Firefox `"$firefox`" -Node `"$node`" -Pwsh `"$pwsh`"", $run, 150000, $pump)
    Say "218: exit $code"
    $steps = Join-Path $run 'steps.json'
    if (Test-Path -LiteralPath $steps) { foreach ($s in @(Get-Content -LiteralPath $steps -Raw | ConvertFrom-Json)) { Say ('218 ' + ($s | ConvertTo-Json -Compress -Depth 8)) } }
  }
}
catch { Say "FAILED: $($_.Exception.Message)" }
finally {
  $form.Close(); $form.Dispose()
  try { Restore-All $run | ForEach-Object { Say "after: $_" } } catch { Say "PUTTING BACK FAILED, run -Restore: $($_.Exception.Message)" }
  try { $null = [Win]::RunInJob($probe, "`"$probe`" analyze `"$run`"", $run, 20000, $pump) } catch { Say "analyze: $($_.Exception.Message)" }
  Say 'done'
}
