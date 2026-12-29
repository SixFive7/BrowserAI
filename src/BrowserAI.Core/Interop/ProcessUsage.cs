// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>What Windows says one process has used.</summary>
/// <param name="CpuTicks">Its kernel and user time since it started, in 100-nanosecond ticks.</param>
/// <param name="WorkingSet">The memory of it in RAM, in bytes.</param>
/// <param name="PrivateWorkingSet">The part of its working set no other process holds, in bytes.</param>
/// <param name="SharedCommit">The commit charge of the shared memory it maps, in bytes.</param>
internal readonly record struct ProcessUse(long CpuTicks, long WorkingSet, long PrivateWorkingSet, long SharedCommit)
{
    /// <summary>
    /// The part of its working set it shares with other processes, the pages of its program files among
    /// them.
    /// </summary>
    public long SharedWorkingSet => Math.Max(0, WorkingSet - PrivateWorkingSet);
}

/// <summary>One member of a job, read.</summary>
/// <param name="ProcessId">Its pid.</param>
/// <param name="CreatedFileTime">Its creation time, which with the pid is its identity.</param>
/// <param name="Use">What it used.</param>
/// <param name="ImagePath">The executable it runs, when it was asked for and could be read.</param>
internal readonly record struct JobMemberUse(int ProcessId, long CreatedFileTime, ProcessUse Use, string? ImagePath);

/// <summary>
/// Reads what a process has used, through <c>GetProcessTimes</c> and <c>GetProcessMemoryInfo</c>.
/// </summary>
/// <remarks>
/// <para>
/// <c>PROCESS_MEMORY_COUNTERS_EX2</c> needs Windows 10 22H2 or Windows 11 22H2, each with its later
/// updates. An older Windows refuses it, a read then answers nothing, and the page says that it could
/// not measure.
/// </para>
/// <para>
/// These calls have no asynchronous form, so the caller runs them on a thread of its own.
/// </para>
/// </remarks>
internal static partial class ProcessUsage
{
    private const uint ProcessQueryLimitedInformation = 0x00001000;

    /// <summary>
    /// The longest image path a member is asked for, in characters: sized for long paths and not for
    /// <c>MAX_PATH</c>.
    /// </summary>
    private const int ImagePathCapacity = 32768;

    /// <summary>
    /// Reads one process through a handle with at least <c>PROCESS_QUERY_LIMITED_INFORMATION</c>.
    /// <see langword="null"/> when Windows would not say.
    /// </summary>
    public static ProcessUse? Read(SafeWaitHandle process)
    {
        ArgumentNullException.ThrowIfNull(process);

        if (!GetProcessTimes(process, out _, out _, out var kernel, out var user))
        {
            return null;
        }

        var counters = new ProcessMemoryCountersEx2 { Size = (uint)Unsafe.SizeOf<ProcessMemoryCountersEx2>() };

        return K32GetProcessMemoryInfo(process, ref counters, counters.Size)
            ? Use(kernel + user, counters)
            : null;
    }

    /// <summary>Reads the process this code runs in. <see langword="null"/> when Windows would not say.</summary>
    public static ProcessUse? OfThisProcess()
    {
        // The pseudo-handle, which nothing owns or closes.
        var self = GetCurrentProcess();

        if (!GetProcessTimes(self, out _, out _, out var kernel, out var user))
        {
            return null;
        }

        var counters = new ProcessMemoryCountersEx2 { Size = (uint)Unsafe.SizeOf<ProcessMemoryCountersEx2>() };

        return K32GetProcessMemoryInfo(self, ref counters, counters.Size)
            ? Use(kernel + user, counters)
            : null;
    }

    /// <summary>
    /// Reads one member of a job. The process is asked whether it is in the job first, because a member
    /// can end and leave its pid to a stranger.
    /// </summary>
    /// <param name="job">The job.</param>
    /// <param name="processId">The pid, from the job's own list.</param>
    /// <param name="wantsImage">
    /// Asked with the pid and the creation time: whether to read the executable it runs as well.
    /// </param>
    /// <returns>
    /// The member, or <see langword="null"/> when it has gone, is no longer in the job, when Windows does
    /// not say whether it is, or when its figures could not be read.
    /// </returns>
    public static JobMemberUse? ReadMember(JobObject job, int processId, Func<int, long, bool> wantsImage)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(wantsImage);

        using var process = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        if (process.IsInvalid || !GetProcessTimes(process, out var created, out _, out var kernel, out var user))
        {
            return null;
        }

        try
        {
            if (!job.Contains(process))
            {
                return null;
            }
        }
        catch (Win32Exception)
        {
            // One member that Windows will not judge must not cost the reader all the others.
            return null;
        }

        var counters = new ProcessMemoryCountersEx2 { Size = (uint)Unsafe.SizeOf<ProcessMemoryCountersEx2>() };

        if (!K32GetProcessMemoryInfo(process, ref counters, counters.Size))
        {
            return null;
        }

        return new JobMemberUse(processId, created, Use(kernel + user, counters), wantsImage(processId, created) ? ImagePathOf(process) : null);
    }

    private static ProcessUse Use(long cpuTicks, in ProcessMemoryCountersEx2 counters) =>
        new(cpuTicks, (long)counters.WorkingSetSize, (long)counters.PrivateWorkingSetSize, (long)counters.SharedCommitUsage);

    private static string? ImagePathOf(SafeProcessHandle process)
    {
        // UTF-16 code units as ushort, because a char is not blittable under the generated marshalling this
        // project uses.
        var buffer = new ushort[ImagePathCapacity];
        var length = (uint)buffer.Length;

        return QueryFullProcessImageNameW(process, 0, ref buffer[0], ref length)
            ? new string(MemoryMarshal.Cast<ushort, char>(buffer.AsSpan(0, (int)length)))
            : null;
    }

    // The documented layout of PROCESS_MEMORY_COUNTERS_EX2, 96 bytes on x64, which InteropLayoutTests
    // checks against Microsoft's metadata. The kernel fills it in, so most fields are never assigned
    // here, which is what CS0649 would report.
#pragma warning disable CS0649
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx2
    {
        public uint Size;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
        public nuint PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }
#pragma warning restore CS0649

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(SafeProcessHandle hProcess, out long lpCreationTime, out long lpExitTime, out long lpKernelTime, out long lpUserTime);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "GetProcessTimes")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(SafeWaitHandle hProcess, out long lpCreationTime, out long lpExitTime, out long lpKernelTime, out long lpUserTime);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "GetProcessTimes")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(nint hProcess, out long lpCreationTime, out long lpExitTime, out long lpKernelTime, out long lpUserTime);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool K32GetProcessMemoryInfo(SafeProcessHandle hProcess, ref ProcessMemoryCountersEx2 ppsmemCounters, uint cb);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "K32GetProcessMemoryInfo")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool K32GetProcessMemoryInfo(SafeWaitHandle hProcess, ref ProcessMemoryCountersEx2 ppsmemCounters, uint cb);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "K32GetProcessMemoryInfo")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool K32GetProcessMemoryInfo(nint hProcess, ref ProcessMemoryCountersEx2 ppsmemCounters, uint cb);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(SafeProcessHandle hProcess, uint dwFlags, ref ushort lpExeName, ref uint lpdwSize);
}
