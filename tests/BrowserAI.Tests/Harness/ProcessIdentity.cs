// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Asks about, and ends, a process that was recorded earlier by its pid and creation time.
/// Windows reuses pids, so every call reads the creation time again and does nothing when it
/// moved. There is no variant by name and there may not be one.
/// </summary>
internal static partial class ProcessIdentity
{
    private const uint ProcessQueryLimitedInformation = 0x00001000;
    private const uint ProcessTerminate = 0x00000001;

    /// <summary>
    /// Needed to wait on a process handle: <c>PROCESS_QUERY_LIMITED_INFORMATION</c> does not
    /// include it, and without it <c>WaitForSingleObject</c> returns <c>WAIT_FAILED</c>.
    /// </summary>
    private const uint Synchronize = 0x00100000;

    private const uint WaitObject0 = 0x00000000;
    private const uint WaitTimeout = 0x00000102;

    /// <summary>
    /// The exit code <see cref="Terminate"/> gives the process it ends: not zero, so that it
    /// cannot be taken for a clean exit. A message that names the code reads it from here.
    /// </summary>
    public const int TerminationExitCode = 1;

    /// <summary>Whether that exact process still runs, and not only whether something has its pid.</summary>
    public static bool IsAlive(int processId, long createdFileTime)
    {
        using var handle = OpenProcess(Synchronize | ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid)
        {
            return false;
        }

        // Another process can have the pid by now.
        if (!GetProcessTimes(handle, out var creation, out _, out _, out _) || creation != createdFileTime)
        {
            return false;
        }

        // A handle elsewhere keeps an ended process's pid alive, so a successful open is no
        // answer, and 259 is a legal exit code. A wait with a zero timeout answers it.
        return WaitForSingleObject(handle, 0) switch
        {
            WaitObject0 => false,
            WaitTimeout => true,

            // Not guessed: taken for "alive" the check could never pass, taken for "gone" it could
            // never fail.
            var result => throw new Win32Exception(
                Marshal.GetLastPInvokeError(),
                $"Waiting on process {processId} returned 0x{result:X8}, so whether it is alive is unknown."),
        };
    }

    /// <summary>
    /// The Win32 error of opening a pid, or <c>0</c> when it opened. For a test that has to
    /// know the number Windows gives. <see cref="IsAlive"/> says whether a process runs.
    /// </summary>
    public static int OpenProcessErrorFor(int processId)
    {
        using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        return handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
    }

    /// <summary>
    /// Empties a process's access control list, so that an open of it is refused with
    /// <c>ERROR_ACCESS_DENIED</c>, as Windows refuses one that belongs to another account. A job's handle
    /// was granted before, so closing the job still ends the process.
    /// </summary>
    public static void DenyEveryOpen(int processId)
    {
        using var handle = OpenProcess(WriteDac, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid)
        {
            throw new InvalidOperationException($"Process {processId} could not be opened to change its access control list (Win32 {Marshal.GetLastPInvokeError()}).");
        }

        // An ACL with no entry: revision 2, eight bytes, no ACE.
        byte[] empty = [2, 0, 8, 0, 0, 0, 0, 0];

        var result = SetSecurityInfo(handle, SeKernelObject, DaclSecurityInformation, nint.Zero, nint.Zero, empty, nint.Zero);

        if (result is not 0)
        {
            throw new InvalidOperationException($"Process {processId}'s access control list could not be emptied (Win32 {result}).");
        }
    }

    /// <summary><c>WRITE_DAC</c>.</summary>
    private const uint WriteDac = 0x00040000;

    /// <summary><c>SE_KERNEL_OBJECT</c>.</summary>
    private const int SeKernelObject = 6;

    /// <summary><c>DACL_SECURITY_INFORMATION</c>.</summary>
    private const uint DaclSecurityInformation = 0x00000004;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("advapi32.dll")]
    private static partial uint SetSecurityInfo(
        SafeProcessHandle handle,
        int objectType,
        uint securityInfo,
        nint psidOwner,
        nint psidGroup,
        byte[] pDacl,
        nint pSacl);

    /// <summary>Terminates the recorded process from outside, as a crash or Task Manager would.</summary>
    /// <exception cref="InvalidOperationException">Another process has the pid by now.</exception>
    public static void Terminate(int processId, long createdFileTime)
    {
        using var handle = OpenProcess(ProcessTerminate | ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not open process {processId} to terminate it.");
        }

        if (!GetProcessTimes(handle, out var creation, out _, out _, out _))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not read the creation time of process {processId}.");
        }

        if (creation != createdFileTime)
        {
            throw new InvalidOperationException(
                $"Process {processId} was created at {creation} rather than the recorded {createdFileTime}: the pid has been reused and this is not our process.");
        }

        if (!TerminateProcess(handle, TerminationExitCode))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not terminate process {processId}.");
        }
    }

    /// <summary>
    /// Waits until the process is gone, and answers <see langword="false"/> when it is still
    /// there after <paramref name="patience"/>. <c>TerminateProcess</c> only asks, so a caller
    /// that deletes a folder right after it finds files still held.
    /// </summary>
    public static async Task<bool> WaitUntilGoneAsync(int processId, long createdFileTime, TimeSpan patience)
    {
        using var process = new WaitableProcess(OpenProcessToWait(Synchronize | ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId));

        if (process.SafeWaitHandle.IsInvalid
            || !GetProcessTimesToWait(process.SafeWaitHandle, out var creation, out _, out _, out _)
            || creation != createdFileTime)
        {
            return true;
        }

        return await BrowserAI.Interop.HandleWaits.WhenSignaledAsync(process, patience);
    }

    /// <summary>A process's handle in the form a registered wait takes.</summary>
    private sealed class WaitableProcess : WaitHandle
    {
        public WaitableProcess(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    /// <summary>The creation time of a live process as a FILETIME, to record beside its pid.</summary>
    public static long CreationTimeOf(int processId)
    {
        using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not open process {processId}.");
        }

        return GetProcessTimes(handle, out var creation, out _, out _, out _)
            ? creation
            : throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Could not read the creation time of process {processId}.");
    }

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(
        SafeProcessHandle hProcess,
        out long lpCreationTime,
        out long lpExitTime,
        out long lpKernelTime,
        out long lpUserTime);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(SafeProcessHandle hHandle, uint dwMilliseconds);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "OpenProcess", SetLastError = true)]
    private static partial SafeWaitHandle OpenProcessToWait(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "GetProcessTimes", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimesToWait(
        SafeWaitHandle hProcess,
        out long lpCreationTime,
        out long lpExitTime,
        out long lpKernelTime,
        out long lpUserTime);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(SafeProcessHandle hProcess, uint uExitCode);
}
