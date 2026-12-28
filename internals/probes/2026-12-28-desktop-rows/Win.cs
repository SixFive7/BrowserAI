// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
// The slot's window and process calls. Nothing here sends input: no SendInput, no keybd_event, no mouse call.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

public static class Win
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFOW { public int cb; public string a, b, c; public int x, y, xs, ys, xc, yc, fill, flags; public short show, r2; public IntPtr r, i, o, e; }
    [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr hProcess, hThread; public int pid, tid; }
    [StructLayout(LayoutKind.Sequential)] struct BASIC { public long a, b; public uint LimitFlags; public UIntPtr c, d; public uint e; public UIntPtr f; public uint g, h; }
    [StructLayout(LayoutKind.Sequential)] struct IO { public ulong a, b, c, d, e, f; }
    [StructLayout(LayoutKind.Sequential)] struct EXT { public BASIC Basic; public IO Io; public UIntPtr a, b, c, d; }
    delegate bool EnumProc(IntPtr h, IntPtr l);

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int InternalGetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool on);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll", SetLastError = true)] static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr p, uint f, StringBuilder s, ref int n);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObjectW(IntPtr sa, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr j, int c, ref EXT i, int n);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr j, IntPtr p);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateJobObject(IntPtr j, uint c);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateProcess(IntPtr p, uint c);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr a, IntPtr b, bool inherit, uint flags, IntPtr env, string cwd, ref STARTUPINFOW si, out PI pi);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint ResumeThread(IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetExitCodeProcess(IntPtr p, out uint c);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);

    public sealed class W { public long Hwnd; public int Pid; public string Class, Title; }

    public static W Of(IntPtr h)
    {
        uint pid; GetWindowThreadProcessId(h, out pid);
        var c = new StringBuilder(256); GetClassNameW(h, c, 256);
        var t = new StringBuilder(512); InternalGetWindowText(h, t, 512);
        return new W { Hwnd = h.ToInt64(), Pid = (int)pid, Class = c.ToString(), Title = t.ToString() };
    }
    public static W Foreground() { return Of(GetForegroundWindow()); }
    public static W[] Visible()
    {
        var r = new List<W>(); EnumProc cb = (h, l) => { if (IsWindowVisible(h)) r.Add(Of(h)); return true; };
        EnumWindows(cb, IntPtr.Zero); GC.KeepAlive(cb); return r.ToArray();
    }
    /// <summary>The full path of a running process, or an empty text.</summary>
    public static string ImageOf(int pid)
    {
        var p = OpenProcess(0x1000, false, (uint)pid); if (p == IntPtr.Zero) return "";
        try { var s = new StringBuilder(2048); int n = s.Capacity; return QueryFullProcessImageNameW(p, 0, s, ref n) ? s.ToString() : ""; } finally { CloseHandle(p); }
    }
    /// <summary>Puts one window in front with SetForegroundWindow, the input queues joined for that one call.</summary>
    public static bool Front(long hwnd)
    {
        var h = new IntPtr(hwnd); if (!IsWindow(h)) return false;
        uint x; var other = GetWindowThreadProcessId(GetForegroundWindow(), out x); var me = GetCurrentThreadId();
        var joined = other != 0 && other != me && AttachThreadInput(other, me, true);
        try { BringWindowToTop(h); SetForegroundWindow(h); } finally { if (joined) AttachThreadInput(other, me, false); }
        System.Threading.Thread.Sleep(300);
        return GetForegroundWindow() == h;
    }
    public static bool AskToClose(long hwnd) { return PostMessageW(new IntPtr(hwnd), 0x0010, IntPtr.Zero, IntPtr.Zero); }

    /// <summary>Ends one process, only while its image is the path given; the handle that was checked is the one ended.</summary>
    public static bool EndIfItIs(int pid, string path)
    {
        var p = OpenProcess(0x1001, false, (uint)pid); if (p == IntPtr.Zero) return false;
        try
        {
            var s = new StringBuilder(2048); int n = s.Capacity;
            if (!QueryFullProcessImageNameW(p, 0, s, ref n) || !string.Equals(s.ToString(), path, StringComparison.OrdinalIgnoreCase)) return false;
            return TerminateProcess(p, 1);
        }
        finally { CloseHandle(p); }
    }

    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    /// <summary>Shows a window whatever the first show was told by the process that started this one.</summary>
    public static bool Show(long hwnd) { var h = new IntPtr(hwnd); ShowWindow(h, 1); ShowWindow(h, 1); return IsWindowVisible(h); }

    /// <summary>Runs one command with no console window in a kill-on-close job, for at most the time given, and calls the
    /// pump meanwhile. Closing the job ends whatever it left. 0 and up is the exit code, -1 is the limit.</summary>
    public static int RunInJob(string app, string cmd, string cwd, int limitMs, Action pump)
    {
        var job = CreateJobObjectW(IntPtr.Zero, null); if (job == IntPtr.Zero) throw new Win32Exception();
        var i = new EXT(); i.Basic.LimitFlags = 0x2000;
        if (!SetInformationJobObject(job, 9, ref i, Marshal.SizeOf(typeof(EXT)))) throw new Win32Exception();
        var si = new STARTUPINFOW(); si.cb = Marshal.SizeOf(typeof(STARTUPINFOW)); PI pi;
        try
        {
            if (!CreateProcessW(app, new StringBuilder(cmd), IntPtr.Zero, IntPtr.Zero, false, 0x08000004, IntPtr.Zero, cwd, ref si, out pi)) throw new Win32Exception();
            try
            {
                if (!AssignProcessToJobObject(job, pi.hProcess)) { var e = new Win32Exception(); TerminateProcess(pi.hProcess, 1); throw e; }
                ResumeThread(pi.hThread);
                var t = Stopwatch.StartNew();
                while (WaitForSingleObject(pi.hProcess, 50) != 0) { if (t.ElapsedMilliseconds > limitMs) return -1; pump(); }
                uint code; GetExitCodeProcess(pi.hProcess, out code); return (int)code;
            }
            finally { CloseHandle(pi.hThread); CloseHandle(pi.hProcess); }
        }
        finally { TerminateJobObject(job, 1); CloseHandle(job); }
    }
}
