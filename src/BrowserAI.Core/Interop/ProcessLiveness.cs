// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// Whether a process recorded earlier is still the same one, by its pid and creation time together,
/// and what can be read about the process that started this one.
/// </summary>
/// <remarks>
/// <para>
/// A pid alone is not enough, because Windows reuses pids, and a stranger would then read as the
/// recorded process. No process is chosen by its name here; the parent's name is read for display
/// only.
/// </para>
/// <para>
/// A wait that failed is thrown and never read as an answer. "Alive" would make a relay wait for a
/// background that has gone, and "gone" would call one that runs a crash. Who holds a session is not
/// asked here: that is whoever has its lock file open.
/// </para>
/// </remarks>
internal static partial class ProcessLiveness
{
    private const uint ProcessQueryLimitedInformation = 0x00001000;
    private const uint Synchronize = 0x00100000;
    private const uint WaitObject0 = 0x00000000;
    private const uint WaitTimeout = 0x00000102;
    private const int ProcessBasicInformationClass = 0;

    /// <summary>
    /// <c>ProcessCommandLineInformation</c>: a <c>UNICODE_STRING</c> with another process's command
    /// line. A handle with <see cref="ProcessQueryLimitedInformation"/> is enough for it.
    /// </summary>
    private const int ProcessCommandLineInformationClass = 60;

    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    /// <summary>This process's creation time, a Windows FILETIME, to be recorded beside its pid.</summary>
    public static long CreationTimeOfThisProcess() =>
        GetProcessTimes(GetCurrentProcess(), out var creation, out _, out _, out _)
            ? creation
            : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read this process's own creation time.");

    /// <summary>The creation time of a process the caller holds a handle to.</summary>
    /// <remarks>
    /// It answers <see langword="false"/> instead of throwing, because a time that cannot be read must
    /// not cost the start of the process it is about.
    /// </remarks>
    public static bool TryCreationTimeOf(nint processHandle, out long createdFileTime) =>
        GetProcessTimes(processHandle, out createdFileTime, out _, out _, out _);

    /// <summary>Whether the process with this pid and this creation time still runs.</summary>
    public static bool IsAlive(int processId, long createdFileTime)
    {
        if (processId <= 0)
        {
            return false;
        }

        using var handle = OpenProcess(Synchronize | ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        if (handle.IsInvalid)
        {
            // No such pid, or one this token cannot open. Either way it is no BrowserAI of this user.
            return false;
        }

        var alive = GetProcessTimes(handle.DangerousGetHandle(), out var creation, out _, out _, out _)
            && creation == createdFileTime
            && WaitForSingleObject(handle.DangerousGetHandle(), 0) switch
            {
                WaitObject0 => false,
                WaitTimeout => true,
                var result => throw new Win32Exception(
                    Marshal.GetLastPInvokeError(),
                    $"Waiting on process {processId} returned 0x{result:X8}, so whether it still runs is unknown."),
            };

        GC.KeepAlive(handle);
        return alive;
    }

    /// <summary>
    /// Whether the process behind an open handle existed before this one did, which tells the real
    /// parent from a stranger that took its pid.
    /// </summary>
    /// <param name="processHandle">An open handle with <c>PROCESS_QUERY_LIMITED_INFORMATION</c>.</param>
    /// <param name="createdFileTime">Its creation time, when both times could be read.</param>
    /// <returns>
    /// <see langword="true"/> only when both times were read and its is not after this process's.
    /// </returns>
    /// <remarks>
    /// <para>
    /// A real parent existed when this process was created. A process that took over the pid of a
    /// parent that has gone was created after that, so after this one. The two never overlap.
    /// </para>
    /// <para>
    /// It takes a handle and not a pid, because opening the pid again would leave a moment in which it
    /// can change hands. A time that cannot be read answers <see langword="false"/>.
    /// </para>
    /// </remarks>
    public static bool StartedNoLaterThanThisProcess(nint processHandle, out long createdFileTime)
    {
        createdFileTime = 0;

        if (!GetProcessTimes(processHandle, out var created, out _, out _, out _)
            || !GetProcessTimes(GetCurrentProcess(), out var ours, out _, out _, out _))
        {
            return false;
        }

        createdFileTime = created;

        // Equal is allowed: a FILETIME counts in 100 ns, and two processes can share one.
        return created <= ours;
    }

    /// <summary>
    /// The image name of the process that started this one, without its extension, or
    /// <see langword="null"/> when it cannot be read. For display only.
    /// </summary>
    public static string? ClientProcessName()
    {
        try
        {
            var parent = ParentProcessId();

            if (parent <= 0)
            {
                return null;
            }

            using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)parent);

            if (handle.IsInvalid)
            {
                return null;
            }

            // Without this check the name of a stranger that took the parent's pid could be recorded.
            if (!StartedNoLaterThanThisProcess(handle.DangerousGetHandle(), out _))
            {
                return null;
            }

            var path = ImagePathOf(handle);
            GC.KeepAlive(handle);

            return path is null ? null : Path.GetFileNameWithoutExtension(path);
        }
#pragma warning disable CA1031 // A name for display that cannot be read is no reason to refuse a session.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>The pid of the process that started this one, or <c>0</c> when it cannot be read.</summary>
    /// <remarks>
    /// The kernel records this pid once and never clears it, so it may belong to a stranger by now.
    /// Open it and check the handle with <see cref="StartedNoLaterThanThisProcess"/> before acting on
    /// it.
    /// </remarks>
    public static int ParentProcessId() => ParentProcessIdOf(GetCurrentProcess());

    /// <summary>The pid of the process that started the one behind a handle, or <c>0</c> when it cannot be read.</summary>
    /// <remarks>The remarks of <see cref="ParentProcessId"/> hold here too.</remarks>
    internal static int ParentProcessIdOf(nint process)
    {
        var status = NtQueryInformationProcess(
            process,
            ProcessBasicInformationClass,
            out var information,
            Marshal.SizeOf<ProcessBasicInformation>(),
            out _);

        // An NTSTATUS: below zero is a failure.
        return status < 0 ? 0 : (int)information.InheritedFromUniqueProcessId;
    }

    /// <summary>
    /// The command line of the process that started this one, or <see langword="null"/> when it cannot
    /// be read, which means unknown and is no answer.
    /// </summary>
    /// <remarks>
    /// It is the only way for a Velopack hook to know whether an uninstall is silent: Velopack 1.2
    /// passes that to the hook neither as an argument nor in the environment. The answer decides
    /// whether a folder is deleted, so the parent is checked before its command line is read.
    /// </remarks>
    public static string? ParentCommandLine()
    {
        try
        {
            var parent = ParentProcessId();

            if (parent <= 0)
            {
                return null;
            }

            using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)parent);

            if (handle.IsInvalid)
            {
                return null;
            }

            if (!StartedNoLaterThanThisProcess(handle.DangerousGetHandle(), out _))
            {
                return null;
            }

            var line = CommandLineOf(handle);
            GC.KeepAlive(handle);

            return line;
        }
#pragma warning disable CA1031 // Inside an installer's hook. An unreadable parent is "unknown", which every caller handles.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>
    /// The process that started this one, read through one handle: its pid, creation time and command
    /// line, and the process that started it in turn.
    /// </summary>
    /// <returns>
    /// The reading, or <see langword="null"/> when the parent cannot be read or is not this process's
    /// parent.
    /// </returns>
    /// <remarks>
    /// A relay tells the background about its client with this. The command line shows the client's
    /// kind and the id of a resumed session, and the parent's parent groups the tabs of one VS Code
    /// window.
    /// </remarks>
    public static ParentReading? ReadParent()
    {
        try
        {
            var parent = ParentProcessId();

            if (parent <= 0)
            {
                return null;
            }

            using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)parent);

            if (handle.IsInvalid)
            {
                return null;
            }

            if (!StartedNoLaterThanThisProcess(handle.DangerousGetHandle(), out var created))
            {
                return null;
            }

            var line = CommandLineOf(handle);
            var grandparent = ParentOf(handle, created);
            GC.KeepAlive(handle);

            return new ParentReading(parent, created, line, grandparent);
        }
#pragma warning disable CA1031 // An unreadable parent is "unknown", which every reader handles.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>
    /// The process that started the one behind a handle, or <see langword="null"/>. A process created
    /// after its child is not the parent but one that took its pid.
    /// </summary>
    private static ProcessStamp? ParentOf(SafeProcessHandle child, long childCreated)
    {
        var status = NtQueryInformationProcess(
            child.DangerousGetHandle(),
            ProcessBasicInformationClass,
            out var information,
            Marshal.SizeOf<ProcessBasicInformation>(),
            out _);

        if (status < 0 || information.InheritedFromUniqueProcessId is 0)
        {
            return null;
        }

        var pid = (int)information.InheritedFromUniqueProcessId;

        using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)pid);

        if (handle.IsInvalid)
        {
            return null;
        }

        // Equal is allowed: two processes can share one FILETIME.
        var stamp = GetProcessTimes(handle.DangerousGetHandle(), out var created, out _, out _, out _) && created <= childCreated
            ? new ProcessStamp(pid, created)
            : (ProcessStamp?)null;

        GC.KeepAlive(handle);
        return stamp;
    }

    private static unsafe string? CommandLineOf(SafeProcessHandle handle)
    {
        // Asked twice, first for the size. A buffer of a fixed size could cut a long command line short
        // without anybody noticing.
        var status = NtQueryInformationProcess(handle.DangerousGetHandle(), ProcessCommandLineInformationClass, null, 0, out var needed);

        if (status != StatusInfoLengthMismatch || needed <= 0)
        {
            return null;
        }

        var buffer = new byte[needed];

        fixed (byte* start = buffer)
        {
            if (NtQueryInformationProcess(handle.DangerousGetHandle(), ProcessCommandLineInformationClass, start, needed, out _) < 0)
            {
                return null;
            }

            // UNICODE_STRING: USHORT Length, USHORT MaximumLength, PWSTR Buffer, with the characters behind it
            // in the same allocation.
            var length = *(ushort*)start;
            var text = *(char**)(start + sizeof(nint));

            return length is 0 || text is null ? null : new string(text, 0, length / sizeof(char));
        }
    }

    private static unsafe string? ImagePathOf(SafeProcessHandle handle)
    {
        // Sized for long paths and not for MAX_PATH, because a client can be installed anywhere.
        var buffer = new char[32768];
        var length = (uint)buffer.Length;

        fixed (char* start = buffer)
        {
            return QueryFullProcessImageNameW(handle.DangerousGetHandle(), 0, start, ref length)
                ? new string(buffer, 0, (int)length)
                : null;
        }
    }

    // The documented x64 layout. The compiler adds the same padding as the header does.
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public int ExitStatus;
        public nint PebBaseAddress;
        public nuint AffinityMask;
        public int BasePriority;
        public nuint UniqueProcessId;
        public nuint InheritedFromUniqueProcessId;
    }

    // System32 only, on every P/Invoke in this repository (CA5392): without it the loader looks in the
    // application's folder first.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentProcess();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(
        IntPtr hProcess,
        out long lpCreationTime,
        out long lpExitTime,
        out long lpKernelTime,
        out long lpUserTime);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(
        IntPtr hProcess,
        uint dwFlags,
        char* lpExeName,
        ref uint lpdwSize);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        out ProcessBasicInformation processInformation,
        int processInformationLength,
        out int returnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        byte* processInformation,
        int processInformationLength,
        out int returnLength);
}

/// <summary>One process, by its pid and its creation time.</summary>
/// <param name="ProcessId">The pid.</param>
/// <param name="CreatedFileTime">Its creation time, as a Windows FILETIME.</param>
internal readonly record struct ProcessStamp(int ProcessId, long CreatedFileTime);

/// <summary>The process that started this one, as <see cref="ProcessLiveness.ReadParent"/> read it.</summary>
/// <param name="ProcessId">Its pid.</param>
/// <param name="CreatedFileTime">
/// Its creation time, as a Windows FILETIME, which is no later than this process's own.
/// </param>
/// <param name="CommandLine">Its command line, or <see langword="null"/> when it could not be read.</param>
/// <param name="Parent">
/// The process that started it, or <see langword="null"/> when that could not be read or has gone.
/// </param>
internal sealed record ParentReading(int ProcessId, long CreatedFileTime, string? CommandLine, ProcessStamp? Parent);
