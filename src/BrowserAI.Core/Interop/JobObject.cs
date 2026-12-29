// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// A Windows job object that holds one child tree. Closing its handle ends every process in it.
/// </summary>
/// <remarks>
/// <para>
/// Every descendant is in the job by itself. Because the job grants no breakaway flag, a child that
/// asks to leave it fails to start instead of escaping.
/// </para>
/// <para>
/// Its handle must not be inheritable: a launch with redirected streams passes inheritable handles
/// on, and a child that holds the job's handle keeps the job alive after BrowserAI's death. It must
/// not have a name either, because any process of the same user could open it and end every
/// browser.
/// </para>
/// <para>
/// Never add a breakaway flag: Firefox leaves a job that carries both kill-on-close and
/// <c>BREAKAWAY_OK</c>. Never add a UI restriction: Chromium's sandbox job has to nest inside this
/// one, and jobs nest only when neither has one.
/// </para>
/// </remarks>
internal sealed partial class JobObject : IDisposable
{
    /// <summary>
    /// Closing the last handle ends every process in the job, so that BrowserAI's own death takes its
    /// browsers along, however it dies.
    /// </summary>
    public const uint KillOnJobClose = 0x00002000;

    /// <summary>
    /// <c>JOB_OBJECT_LIMIT_PRIORITY_CLASS</c>: every member runs at the class the job names, whatever
    /// it asks for.
    /// </summary>
    public const uint LimitPriorityClass = 0x00000020;

    /// <summary>Lets a member leave the job on request. Never set here.</summary>
    public const uint BreakawayOk = 0x00000800;

    /// <summary>Lets a member leave the job silently. Never set here.</summary>
    public const uint SilentBreakawayOk = 0x00001000;

    private const int JobObjectBasicAccountingInformationClass = 1;
    private const int JobObjectBasicProcessIdListClass = 3;
    private const int JobObjectBasicUiRestrictionsClass = 4;
    private const int JobObjectExtendedLimitInformationClass = 9;

    private const uint HandleFlagInherit = 0x00000001;
    private const int ErrorMoreData = 234;

    /// <summary>Whether a child started in this job is given Low disk priority.</summary>
    private readonly bool _lowersTheDisk;

    /// <summary>Where a priority Windows refused is logged, or <see langword="null"/>.</summary>
    private readonly ILogger? _logger;

    private JobObject(SafeJobHandle handle, bool lowersTheDisk, ILogger? logger)
    {
        Handle = handle;
        _lowersTheDisk = lowersTheDisk;
        _logger = logger;
    }

    /// <summary>
    /// Creates a job that carries <see cref="KillOnJobClose"/> and nothing else. For the test suite
    /// only: the product's banned-symbol list refuses it, so that nothing the product starts runs
    /// without the priority limit.
    /// </summary>
    public static JobObject CreateKillOnClose() => Create(KillOnJobClose, priorityClass: 0, lowersTheDisk: false, logger: null);

    /// <summary>
    /// Creates the job the product starts its children in: every member is held at Below Normal
    /// processor priority, or at Idle where this process is at Idle itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The limit is needed although children inherit the priority: Chromium's GPU process raises itself
    /// to Above Normal. Windows gives a member the lowest class in its chain of nested jobs.
    /// </para>
    /// <para>
    /// Windows documents no job limit for the disk priority, so <see cref="JobLauncher"/> lowers each
    /// child right after its start.
    /// </para>
    /// </remarks>
    public static JobObject CreateKillOnCloseAtLowPriority(ILogger? logger) => CreateKillOnCloseHeldAt(ProcessPriority.ClassForAJob, logger);

    /// <summary>Creates a kill-on-close job that holds its members at one priority class.</summary>
    /// <param name="priorityClass">The class, as <c>SetPriorityClass</c> takes it.</param>
    /// <param name="logger">Where a refusal is logged.</param>
    /// <param name="alsoAskedFor">Extra flags, with which a test provokes a refusal.</param>
    /// <remarks>
    /// Containment comes first: where Windows refuses the class, the job is made without it and a
    /// warning says so. A browser at a higher priority is better than none.
    /// </remarks>
    internal static JobObject CreateKillOnCloseHeldAt(uint priorityClass, ILogger? logger, uint alsoAskedFor = 0)
    {
        try
        {
            return Create(KillOnJobClose | LimitPriorityClass | alsoAskedFor, priorityClass, lowersTheDisk: true, logger);
        }
        catch (Win32Exception refusal)
        {
            var unheld = Create(KillOnJobClose, priorityClass: 0, lowersTheDisk: true, logger);

            if (logger is not null)
            {
                JobPriorityLog.ClassNotHeld(logger, refusal.NativeErrorCode);
            }

            return unheld;
        }
    }

    /// <summary>
    /// Gives a child that was just started in this job Low disk priority, when the job is one of the
    /// product's. A refusal is logged and does not fail the start.
    /// </summary>
    internal void LowerTheDiskOf(nint process, int processId)
    {
        if (_lowersTheDisk && ProcessPriority.LowerTheDiskOf(process) is not 0 and var status && _logger is not null)
        {
            JobPriorityLog.DiskNotLowered(_logger, processId, status);
        }
    }

    private static JobObject Create(uint limitFlags, uint priorityClass, bool lowersTheDisk, ILogger? logger)
    {
        // No security attributes, so the handle is not inheritable, and no name. Both are on purpose; see
        // the class remarks.
        var handle = CreateJobObjectW(nint.Zero, lpName: null);

        if (handle.IsInvalid)
        {
            // Read first, before Dispose can replace it with its own.
            var error = Marshal.GetLastPInvokeError();

            handle.Dispose();
            throw new Win32Exception(error, "Could not create the job object that contains the browser tree.");
        }

        var job = new JobObject(handle, lowersTheDisk, logger);

        try
        {
            var information = default(JobObjectExtendedLimitInformation);
            information.BasicLimitInformation.LimitFlags = limitFlags;
            information.BasicLimitInformation.PriorityClass = priorityClass;

            // Thrown and never only logged: without its limits the job contains nothing.
            if (!SetInformationJobObject(
                    handle,
                    JobObjectExtendedLimitInformationClass,
                    ref information,
                    (uint)Unsafe.SizeOf<JobObjectExtendedLimitInformation>()))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not set the job object's limits.");
            }

            return job;
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    /// <summary>The limit flags as Windows reports them, not as they were written.</summary>
    public uint LimitFlags => ReadLimits().BasicLimitInformation.LimitFlags;

    /// <summary>
    /// The priority class Windows reports for this job. It means something only while
    /// <see cref="LimitPriorityClass"/> is among <see cref="LimitFlags"/>.
    /// </summary>
    public uint PriorityClass => ReadLimits().BasicLimitInformation.PriorityClass;

    private JobObjectExtendedLimitInformation ReadLimits()
    {
        var information = default(JobObjectExtendedLimitInformation);

        return QueryInformationJobObject(
            Handle,
            JobObjectExtendedLimitInformationClass,
            ref information,
            (uint)Unsafe.SizeOf<JobObjectExtendedLimitInformation>(),
            out _)
            ? information
            : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read the job object's limits.");
    }

    /// <summary>The job's UI restrictions, which must stay zero: jobs nest only when neither has any.</summary>
    public uint UiRestrictions
    {
        get
        {
            var restrictions = default(JobObjectBasicUiRestrictions);

            return QueryInformationJobObject(
                Handle,
                JobObjectBasicUiRestrictionsClass,
                ref restrictions,
                (uint)Unsafe.SizeOf<JobObjectBasicUiRestrictions>(),
                out _)
                ? restrictions.UiRestrictionsClass
                : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read the job object's UI restrictions.");
        }
    }

    /// <summary>Whether a child would inherit this job's handle. It must be <see langword="false"/>.</summary>
    public bool HandleIsInheritable
    {
        get
        {
            if (!GetHandleInformation(Handle, out var flags))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read the job handle's inheritance flag.");
            }

            return (flags & HandleFlagInherit) is not 0;
        }
    }

    /// <summary>
    /// The processor time of every process this job has held, kernel and user together, in
    /// 100-nanosecond ticks. Processes that ended are counted too, which a sum over the members would
    /// miss.
    /// </summary>
    public long CpuTicks
    {
        get
        {
            var accounting = default(JobObjectBasicAccountingInformation);

            return QueryInformationJobObject(
                Handle,
                JobObjectBasicAccountingInformationClass,
                ref accounting,
                (uint)Unsafe.SizeOf<JobObjectBasicAccountingInformation>(),
                out _)
                ? accounting.TotalUserTime + accounting.TotalKernelTime
                : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read the job object's CPU time.");
        }
    }

    /// <summary>The raw handle, for creating a process in this job.</summary>
    internal SafeJobHandle Handle { get; }

    /// <summary>
    /// Every process id in the job at this moment. The kernel's own list, so it holds what a walk over
    /// parents and children would lose.
    /// </summary>
    public IReadOnlyList<int> ProcessIds()
    {
        // JOBOBJECT_BASIC_PROCESS_ID_LIST is two DWORDs and a ULONG_PTR array of any length. Windows fills
        // what fits and reports ERROR_MORE_DATA, so the buffer grows until all of them fit.
        var capacity = 64;

        while (true)
        {
            var buffer = new byte[8 + (capacity * nint.Size)];

            if (!QueryInformationJobObject(
                    Handle,
                    JobObjectBasicProcessIdListClass,
                    ref buffer[0],
                    (uint)buffer.Length,
                    out _))
            {
                var error = Marshal.GetLastPInvokeError();

                if (error is not ErrorMoreData || capacity >= 65536)
                {
                    throw new Win32Exception(error, "Could not read the job object's process id list.");
                }

                capacity *= 2;
                continue;
            }

            var assigned = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
            var inList = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4));

            if (inList < assigned && capacity < 65536)
            {
                capacity *= 2;
                continue;
            }

            var ids = new int[inList];

            for (var i = 0; i < ids.Length; i++)
            {
                ids[i] = (int)MemoryMarshal.Read<nuint>(buffer.AsSpan(8 + (i * nint.Size)));
            }

            return ids;
        }
    }

    /// <summary>Whether a process is in this job.</summary>
    public bool Contains(SafeProcessHandle process)
    {
        ArgumentNullException.ThrowIfNull(process);

        if (!IsProcessInJob(process, Handle.DangerousGetHandle(), out var result))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not ask whether a process belongs to the job.");
        }

        GC.KeepAlive(Handle);
        return result;
    }

    /// <summary>
    /// Whether a process held open to be waited on is in this job, also while it is ending.
    /// <see langword="false"/> when Windows would not say.
    /// </summary>
    internal bool Holds(SafeWaitHandle process)
    {
        var holds = IsProcessInJob(process, Handle.DangerousGetHandle(), out var result) && result;
        GC.KeepAlive(Handle);
        return holds;
    }

    /// <summary>Whether a process is in any job at all.</summary>
    public static bool IsInAnyJob(SafeProcessHandle process)
    {
        ArgumentNullException.ThrowIfNull(process);

        return IsProcessInJob(process, nint.Zero, out var result)
            ? result
            : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not ask whether a process belongs to a job.");
    }

    /// <summary>
    /// Closes the job handle, which ends every process still in it. The kernel does it at once, so a
    /// process that is started meanwhile is ended too. Listing the members and ending each could not do
    /// that.
    /// </summary>
    public void Dispose() => Handle.Dispose();

    // The documented layouts, field for field, so that Unsafe.SizeOf gives the native size. The kernel
    // fills them in, so most fields are never assigned here, which is what CS0649 would report.
#pragma warning disable CS0649
    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicUiRestrictions
    {
        public uint UiRestrictionsClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicAccountingInformation
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long ThisPeriodTotalUserTime;
        public long ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
    }
#pragma warning restore CS0649

    // System32 only: without it the loader looks in the application's folder first, and a kernel32.dll
    // placed beside the program would win (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeJobHandle CreateJobObjectW(nint lpJobAttributes, string? lpName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(
        SafeJobHandle hJob,
        int jobObjectInformationClass,
        ref JobObjectExtendedLimitInformation lpJobObjectInformation,
        uint cbJobObjectInformationLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(
        SafeJobHandle hJob,
        int jobObjectInformationClass,
        ref JobObjectExtendedLimitInformation lpJobObjectInformation,
        uint cbJobObjectInformationLength,
        out uint lpReturnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "QueryInformationJobObject")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(
        SafeJobHandle hJob,
        int jobObjectInformationClass,
        ref JobObjectBasicUiRestrictions lpJobObjectInformation,
        uint cbJobObjectInformationLength,
        out uint lpReturnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "QueryInformationJobObject")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(
        SafeJobHandle hJob,
        int jobObjectInformationClass,
        ref byte lpJobObjectInformation,
        uint cbJobObjectInformationLength,
        out uint lpReturnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "QueryInformationJobObject")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(
        SafeJobHandle hJob,
        int jobObjectInformationClass,
        ref JobObjectBasicAccountingInformation lpJobObjectInformation,
        uint cbJobObjectInformationLength,
        out uint lpReturnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsProcessInJob(
        SafeProcessHandle processHandle,
        nint jobHandle,
        [MarshalAs(UnmanagedType.Bool)] out bool result);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsProcessInJob(
        SafeWaitHandle processHandle,
        nint jobHandle,
        [MarshalAs(UnmanagedType.Bool)] out bool result);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetHandleInformation(SafeJobHandle hObject, out uint lpdwFlags);
}

/// <summary>
/// The warnings about a priority Windows did not give. Nothing else on the computer shows that a
/// browser runs at more than the priority BrowserAI chose.
/// </summary>
internal static partial class JobPriorityLog
{
    [LoggerMessage(
        EventId = 7401,
        Level = LogLevel.Warning,
        Message = "Windows refused to hold what BrowserAI starts at low processor priority (error {Error}), so a browser's process that raises its own priority keeps it.")]
    public static partial void ClassNotHeld(ILogger logger, int error);

    [LoggerMessage(
        EventId = 7402,
        Level = LogLevel.Warning,
        Message = "Windows refused low disk priority for pid {ProcessId} (0x{Status:X8}), so it and what it starts keep the disk priority they were started with.")]
    public static partial void DiskNotLowered(ILogger logger, int processId, int status);
}

/// <summary>A job object handle that closes itself, which ends every process in the job.</summary>
internal sealed partial class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    /// <summary>Creates an invalid handle for the marshaller to fill in.</summary>
    public SafeJobHandle()
        : base(ownsHandle: true)
    {
    }

    /// <inheritdoc />
    protected override bool ReleaseHandle() => CloseHandle(handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);
}
