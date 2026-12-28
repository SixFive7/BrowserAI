# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
# front: puts the copied Firefox's own window in front. read-and-close: says which window is in front and closes the
# probe's folder window or picker. It closes a window only when it is new since the slot began.
param([string]$What, [string]$Firefox, [string]$Run)
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path (Split-Path $PSScriptRoot) 'Win.cs')
$probe = Join-Path $PSScriptRoot 'bin\LinkProbe.exe'
$before = [Collections.Generic.HashSet[long]]::new([long[]]@(Get-Content -LiteralPath (Join-Path $Run 'windows-before.txt')))
if ($What -eq 'front') {
  $w = @([Win]::Visible() | Where-Object { $_.Class -eq 'MozillaWindowClass' -and $_.Title -like '*Link probe page*' -and [Win]::ImageOf($_.Pid) -eq $Firefox })
  @{ windows = $w.Count; inFront = $(if ($w.Count) { [Win]::Front($w[0].Hwnd) } else { $false }) } | ConvertTo-Json -Compress
  return
}
$f = [Win]::Foreground()
$mine = @([Win]::Visible() | Where-Object { ($_.Class -eq 'CabinetWClass' -and $_.Title -match 'Probe-[ABCDE]-p1') -or ($_.Class -eq '#32770' -and [Win]::ImageOf($_.Pid) -eq $probe) })
$rows = foreach ($w in $mine) {
  $new = -not $before.Contains($w.Hwnd)
  @{ class = $w.Class; owner = $(if ($w.Class -eq '#32770') { 'the probe' } else { [IO.Path]::GetFileName([Win]::ImageOf($w.Pid)) }); inFront = ($w.Hwnd -eq $f.Hwnd); newSinceTheSlotBegan = $new; askedToClose = $(if ($new) { [Win]::AskToClose($w.Hwnd) } else { $false }) }
}
$image = [Win]::ImageOf($f.Pid)
@{ front = @{ class = $f.Class; isTheFirefoxCopy = ($image -eq $Firefox); isAProbeWindow = (@($mine | Where-Object { $_.Hwnd -eq $f.Hwnd }).Count -gt 0) }; windows = @($rows) } | ConvertTo-Json -Compress -Depth 6
