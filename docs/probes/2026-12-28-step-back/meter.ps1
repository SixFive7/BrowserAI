# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

# Reads, never sets: does the session "system sounds" of the default output become active or show a peak while a box comes up?
param([int]$Seconds = 20)
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices; using System.Threading; using System.Diagnostics;
[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Enumerator {}
[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IEnum { int EnumAudioEndpoints(int f, int m, out IntPtr c); int GetDefaultAudioEndpoint(int f, int r, out IDev d); }
[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDev { int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMgr { int a(); int b(); int GetSessionEnumerator(out ISess e); }
[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISess { int GetCount(out int n); int GetSession(int i, [MarshalAs(UnmanagedType.IUnknown)] out object s); }
[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ICtl2 { int GetState(out int s); int b(); int c(); int d(); int e(); int f(); int g(); int h(); int i(); int j(); int k(); int l(); [PreserveSig] int IsSystemSoundsSession(); }
[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMeter { int GetPeakValue(out float v); }
public static class M {
  public static string Run(int seconds) {
    var en = (IEnum)(object)new Enumerator(); IDev dev; en.GetDefaultAudioEndpoint(0, 1, out dev);
    var iid = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"); object o; dev.Activate(ref iid, 23, IntPtr.Zero, out o);
    ISess ss; ((IMgr)o).GetSessionEnumerator(out ss); int n; ss.GetCount(out n);
    object sys = null; for (int i = 0; i < n; i++) { object s; ss.GetSession(i, out s); if (((ICtl2)s).IsSystemSoundsSession() == 0) sys = s; }
    if (sys == null) return "no system sounds session among " + n;
    float max = 0; int active = 0, looks = 0; var t = Stopwatch.StartNew(); long started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); long firstActive = -1;
    while (t.Elapsed.TotalSeconds < seconds) { float v; ((IMeter)sys).GetPeakValue(out v); int st; ((ICtl2)sys).GetState(out st);
      looks++; if (v > max) max = v; if (st == 1) { active++; if (firstActive < 0) firstActive = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); } Thread.Sleep(15); }
    return "system sounds session read " + looks + " times in " + seconds + " s: highest peak " + max.ToString("0.0000") + ", active in " + active + " looks, first at " + firstActive + " ms";
  }
}
'@
[M]::Run($Seconds)
