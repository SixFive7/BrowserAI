// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The names a process gave its threads. Chromium names each of its threads, so a test can see
/// whether its stack profiler runs (<c>StackSamplingProfiler</c>). The main thread,
/// <c>CrBrowserMain</c>, shows that the right process was read.
/// </summary>
internal static partial class ThreadDescriptions
{
    private const uint SnapThread = 0x00000004;
    private const uint ThreadQueryLimitedInformation = 0x0800;

    /// <summary>
    /// The names of the threads that have one. The caller holds the process open, so that its pid
    /// cannot pass to another process meanwhile.
    /// </summary>
    public static IReadOnlyList<string> Of(int processId)
    {
        using var snapshot = CreateToolhelp32Snapshot(SnapThread, 0);

        if (snapshot.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateToolhelp32Snapshot refused a snapshot of the machine's threads.");
        }

        var names = new List<string>();
        var entry = new ThreadEntry32 { Size = (uint)Marshal.SizeOf<ThreadEntry32>() };

        for (var more = Thread32First(snapshot, ref entry); more; more = Thread32Next(snapshot, ref entry))
        {
            if (entry.OwnerProcessId != (uint)processId)
            {
                continue;
            }

            using var thread = OpenThread(ThreadQueryLimitedInformation, inheritHandle: false, entry.ThreadId);

            if (thread.IsInvalid)
            {
                continue;
            }

            if (GetThreadDescription(thread, out var description) < 0 || description == nint.Zero)
            {
                continue;
            }

            try
            {
                if (Marshal.PtrToStringUni(description) is { Length: > 0 } name)
                {
                    names.Add(name);
                }
            }
            finally
            {
                _ = LocalFree(description);
            }
        }

        return names;
    }

    /// <summary><c>THREADENTRY32</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ThreadId;
        public uint OwnerProcessId;
        public int BasePriority;
        public int DeltaPriority;
        public uint Flags;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Thread32First(SafeFileHandle hSnapshot, ref ThreadEntry32 lpte);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Thread32Next(SafeFileHandle hSnapshot, ref ThreadEntry32 lpte);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle OpenThread(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint dwThreadId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial int GetThreadDescription(SafeFileHandle hThread, out nint ppszThreadDescription);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint hMem);
}
