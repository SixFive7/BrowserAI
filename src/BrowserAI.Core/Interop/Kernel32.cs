// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>The calls into <c>kernel32.dll</c> that more than one class makes, each declared once.</summary>
/// <remarks>
/// <para>
/// A file that makes them has <c>using static BrowserAI.Interop.Kernel32;</c>, so that a call reads as
/// Microsoft documents it. A call that one class makes is declared in that class.
/// </para>
/// <para>
/// A process goes in as a <see cref="SafeHandle"/>: the handle that a <see cref="WaitHandle"/> owns and the
/// one that .NET gives for a process are two types, and both stay open for the length of a call.
/// </para>
/// </remarks>
internal static partial class Kernel32
{
    /// <summary><c>PROCESS_QUERY_LIMITED_INFORMATION</c>: enough for a process's times, program, command line and exit code.</summary>
    public const uint ProcessQueryLimitedInformation = 0x00001000;

    /// <summary><c>PROCESS_TERMINATE</c>.</summary>
    public const uint ProcessTerminate = 0x00000001;

    /// <summary>
    /// <c>SYNCHRONIZE</c>, needed to wait on a process. <see cref="ProcessQueryLimitedInformation"/> does not
    /// include it.
    /// </summary>
    public const uint Synchronize = 0x00100000;

    /// <summary><c>WAIT_OBJECT_0</c>: the handle is signalled, which for a process means that it has ended.</summary>
    public const uint WaitObject0 = 0x00000000;

    /// <summary><c>WAIT_TIMEOUT</c>: it is not, so a process still runs.</summary>
    public const uint WaitTimeout = 0x00000102;

    /// <summary><c>WAIT_FAILED</c>, the one answer of a wait that sets the last error.</summary>
    public const uint WaitFailed = 0xFFFFFFFF;

    /// <summary>
    /// <c>STILL_ACTIVE</c>, what <see cref="GetExitCodeProcess"/> answers while a process runs. A process that
    /// ends with this very code reads as running.
    /// </summary>
    public const uint StillActive = 259;

    /// <summary>The longest path of a program that is asked for: sized for long paths and not for <c>MAX_PATH</c>.</summary>
    private const int LongestImagePath = 32768;

    /// <summary>
    /// This process, as a handle that nothing owns or closes. Its value is the one an invalid handle has as
    /// well, so never ask it <see cref="SafeHandle.IsInvalid"/>.
    /// </summary>
    public static SafeProcessHandle ThisProcess { get; } = new(GetCurrentProcess(), ownsHandle: false);

    /// <summary>
    /// The full path of the program a process runs, or <see langword="null"/> when Windows would not say, as
    /// for a process that has ended.
    /// </summary>
    /// <param name="process">A handle with <see cref="ProcessQueryLimitedInformation"/>.</param>
    public static unsafe string? ImagePathOf(SafeHandle process)
    {
        var buffer = new char[LongestImagePath];
        var length = (uint)buffer.Length;

        fixed (char* start = buffer)
        {
            return QueryFullProcessImageNameW(process, 0, start, ref length)
                ? new string(buffer, 0, (int)length)
                : null;
        }
    }

    /// <summary>Opens a process. The handle is of the kind that a <see cref="WaitHandle"/> can own.</summary>
    /// <remarks>
    /// A pid alone can name a stranger, so whoever opens one reads its creation time from the same handle.
    /// </remarks>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial SafeWaitHandle OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    /// <summary>The pseudo-handle of this process, which nothing owns or closes.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    public static partial nint GetCurrentProcess();

    /// <summary>When a process was created and ended, as Windows FILETIMEs, and the processor time it used, in 100 ns.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetProcessTimes(
        SafeHandle hProcess,
        out long lpCreationTime,
        out long lpExitTime,
        out long lpKernelTime,
        out long lpUserTime);

    /// <summary>The code a process ended with, or <see cref="StillActive"/>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetExitCodeProcess(SafeHandle hProcess, out uint lpExitCode);

    /// <summary>Ends a process, for a handle that was opened with <see cref="ProcessTerminate"/>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool TerminateProcess(SafeHandle hProcess, uint uExitCode);

    /// <summary>Asks whether a handle is signalled. Only with zero milliseconds: a longer wait goes through <see cref="HandleWaits"/>.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint WaitForSingleObject(SafeHandle hHandle, uint dwMilliseconds);

    /// <summary>Closes a handle that no <see cref="SafeHandle"/> owns.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint hObject);

    /// <summary>Opens a file, a folder or a pipe.</summary>
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(
        SafeHandle hProcess,
        uint dwFlags,
        char* lpExeName,
        ref uint lpdwSize);
}
