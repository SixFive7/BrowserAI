# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

param([int] $Seconds = 240, [int] $IntervalMs = 500, [string] $Out)
# Scratch rig: sends WM_SETTINGCHANGE "Environment" to every top-level window on a
# fixed interval, the message the install hooks send since Q294 b, to see whether
# a Firefox launch that meets one stalls.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class Broadcast {
  [DllImport("user32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
  public static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);
}
'@
$sw = [Diagnostics.Stopwatch]::StartNew()
$n = 0
while ($sw.Elapsed.TotalSeconds -lt $Seconds) {
  $r = [UIntPtr]::Zero
  $null = [Broadcast]::SendMessageTimeoutW([IntPtr]0xFFFF, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 1000, [ref]$r)
  $n++
  Set-Content -LiteralPath $Out -Value "$n broadcasts in $([Math]::Round($sw.Elapsed.TotalSeconds,1)) s"
  Start-Sleep -Milliseconds $IntervalMs
}
Set-Content -LiteralPath $Out -Value "DONE $n broadcasts in $([Math]::Round($sw.Elapsed.TotalSeconds,1)) s"
