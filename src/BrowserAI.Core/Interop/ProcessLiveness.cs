// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.InteropServices;
using static BrowserAI.Interop.Kernel32;

namespace BrowserAI.Interop;

/// <summary>
/// Whether a process recorded earlier is still the same one, by its pid and creation time together,
/// and what can be read about the process that started this one.
/// </summary>
/// <remarks>
/// <para>
/// A pid alone is not enough, because Windows reuses pids, and a stranger would then read as the
/// recorded process.
/// </para>
/// <para>
/// A wait that failed is thrown and never read as an answer. "Alive" would make a relay wait for a
/// background that has gone, and "gone" would call one that runs a crash. Who holds a session is not
/// asked here: that is whoever has its lock file open.
/// </para>
/// </remarks>
internal static partial class ProcessLiveness
{
    private const int ProcessBasicInformationClass = 0;

    /// <summary>
    /// <c>ProcessCommandLineInformation</c>: a <c>UNICODE_STRING</c> with another process's command
    /// line. A handle with <see cref="ProcessQueryLimitedInformation"/> is enough for it.
    /// </summary>
    private const int ProcessCommandLineInformationClass = 60;

    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    /// <summary>This process's creation time, a Windows FILETIME, to be recorded beside its pid.</summary>
    public static long CreationTimeOfThisProcess() =>
        GetProcessTimes(ThisProcess, out var creation, out _, out _, out _)
            ? creation
            : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read this process's own creation time.");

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

        return GetProcessTimes(handle, out var creation, out _, out _, out _)
            && creation == createdFileTime
            && WaitForSingleObject(handle, 0) switch
            {
                WaitObject0 => false,
                WaitTimeout => true,
                var result => throw new Win32Exception(
                    Marshal.GetLastPInvokeError(),
                    $"Waiting on process {processId} returned 0x{result:X8}, so whether it still runs is unknown."),
            };
    }

    /// <summary>
    /// Whether the process behind an open handle existed before this one did, which tells the real
    /// parent from a stranger that took its pid.
    /// </summary>
    /// <param name="process">An open handle with <c>PROCESS_QUERY_LIMITED_INFORMATION</c>.</param>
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
    public static bool StartedNoLaterThanThisProcess(SafeHandle process, out long createdFileTime)
    {
        createdFileTime = 0;

        if (!GetProcessTimes(process, out var created, out _, out _, out _)
            || !GetProcessTimes(ThisProcess, out var ours, out _, out _, out _))
        {
            return false;
        }

        createdFileTime = created;

        // Equal is allowed: a FILETIME counts in 100 ns, and two processes can share one.
        return created <= ours;
    }

    /// <summary>The pid of the process that started this one, or <c>0</c> when it cannot be read.</summary>
    /// <remarks>
    /// The kernel records this pid once and never clears it, so it may belong to a stranger by now.
    /// Open it and check the handle with <see cref="StartedNoLaterThanThisProcess"/> before acting on
    /// it.
    /// </remarks>
    public static int ParentProcessId() => ParentProcessIdOf(ThisProcess);

    /// <summary>The pid of the process that started the one behind a handle, or <c>0</c> when it cannot be read.</summary>
    /// <remarks>The remarks of <see cref="ParentProcessId"/> hold here too.</remarks>
    internal static int ParentProcessIdOf(SafeHandle process)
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
    public static string? ParentCommandLine() => OfTheParent(static (handle, _, _) => CommandLineOf(handle));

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
    public static ParentReading? ReadParent() =>
        OfTheParent(static (handle, parent, created) => new ParentReading(parent, created, CommandLineOf(handle), ParentOf(handle, created)));

    /// <summary>
    /// Opens the process that started this one, checks that it is not a stranger that took its pid, and reads
    /// something of it through that same handle. <see langword="null"/> when any of these fails.
    /// </summary>
    /// <param name="read">Reads the parent. It is given the open handle, the pid and the creation time.</param>
    /// <remarks>
    /// Each reading opens and checks the parent anew, because the parent can end between two of them and its
    /// pid can go to another process.
    /// </remarks>
    private static T? OfTheParent<T>(Func<SafeHandle, int, long, T?> read)
        where T : class
    {
        try
        {
            var parent = ParentProcessId();

            if (parent <= 0)
            {
                return null;
            }

            using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)parent);

            return !handle.IsInvalid && StartedNoLaterThanThisProcess(handle, out var created) ? read(handle, parent, created) : null;
        }
#pragma warning disable CA1031 // An unreadable parent is "unknown", which every reader handles: no session and no installer's hook may fail on it.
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
    private static ProcessStamp? ParentOf(SafeHandle child, long childCreated)
    {
        var pid = ParentProcessIdOf(child);

        if (pid is 0)
        {
            return null;
        }

        using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)pid);

        // Equal is allowed: two processes can share one FILETIME.
        return !handle.IsInvalid && GetProcessTimes(handle, out var created, out _, out _, out _) && created <= childCreated
            ? new ProcessStamp(pid, created)
            : null;
    }

    private static unsafe string? CommandLineOf(SafeHandle handle)
    {
        // Asked twice, first for the size. A buffer of a fixed size could cut a long command line short
        // without anybody noticing.
        var status = NtQueryInformationProcess(handle, ProcessCommandLineInformationClass, null, 0, out var needed);

        if (status != StatusInfoLengthMismatch || needed <= 0)
        {
            return null;
        }

        var buffer = new byte[needed];

        fixed (byte* start = buffer)
        {
            if (NtQueryInformationProcess(handle, ProcessCommandLineInformationClass, start, needed, out _) < 0)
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
    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(
        SafeHandle processHandle,
        int processInformationClass,
        out ProcessBasicInformation processInformation,
        int processInformationLength,
        out int returnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryInformationProcess(
        SafeHandle processHandle,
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
