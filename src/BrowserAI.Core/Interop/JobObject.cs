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
/// One Windows job object, holding one child tree, configured so that closing
/// its handle terminates every member.
/// </summary>
/// <remarks>
/// <para>
/// <b>The intuition runs backwards, so read this before changing a flag.</b> Job
/// membership is inherited automatically by every descendant created with
/// <c>CreateProcess</c>. Escaping requires <c>CREATE_BREAKAWAY_FROM_JOB</c> on
/// the child <i>and</i> a breakaway flag on the job -- and when a child asks for
/// it from a job that does not permit it, <c>CreateProcessW</c> fails with
/// <c>ERROR_ACCESS_DENIED</c> instead of escaping. A job granting no breakaway
/// flags therefore converts every escape attempt into a launch failure, which is
/// the fact the whole containment guarantee rests on.
/// </para>
/// <para>
/// Two configuration mistakes are proven fatal by measurement, and both are one
/// keystroke away:
/// </para>
/// <list type="bullet">
/// <item>
/// <b>An inheritable handle.</b> Redirecting stdio forces
/// <c>bInheritHandles=TRUE</c>, so a job handle marked inheritable is duplicated
/// into the child; ours is then no longer the last handle,
/// <c>KILL_ON_JOB_CLOSE</c> never fires on our death, and <b>every child
/// survives</b>. <c>CreateKillOnClose</c> passes <c>NULL</c> security
/// attributes, and <see cref="HandleIsInheritable"/> exists so a test can prove
/// it and not trust it.
/// </item>
/// <item>
/// <b>A name.</b> An unnamed job has exactly one door -- the handle this object
/// holds. A named one is an <c>OpenJobObject</c> away from a handle any process
/// running as the same user can take, and a handle to this job is a handle to
/// every browser BrowserAI has spawned.
/// </item>
/// </list>
/// <para>
/// <b>Never add a breakaway flag or a UI restriction here.</b> <c>BREAKAWAY_OK</c> does
/// not merely permit an escape, it causes one: Firefox's <c>NeedToBreakAwayFromJob()</c>
/// returns true only for a job carrying <i>both</i> <c>KILL_ON_JOB_CLOSE</c> and
/// <c>BREAKAWAY_OK</c>, so ours is the configuration it checks and declines.
/// <c>JobObjectBasicUIRestrictions</c> is equally forbidden -- jobs nest only if
/// neither sets UI limits, and Chromium's sandbox job has to nest inside ours.
/// ⚠️ <i>Corrected 2026-12-26 (previously "Never add a flag here.")</i>: the jobs the
/// product starts anything in carry <see cref="LimitPriorityClass"/> as well since that
/// day (<see cref="CreateKillOnCloseAtLowPriority"/>), a limit on the members' processor
/// priority, which permits no escape and which a job nested inside ours can only lower.
/// </para>
/// </remarks>
internal sealed partial class JobObject : IDisposable
{
    /// <summary>
    /// The limit every job here carries. Closing the last handle terminates
    /// every process in the job, which is what makes BrowserAI's own death -- by
    /// crash, by <c>TerminateProcess</c>, by a session limit -- take the browser
    /// tree with it.
    /// </summary>
    /// <remarks>
    /// <i>Corrected 2026-12-26 (previously "The only limit this project sets."), when
    /// <see cref="LimitPriorityClass"/> joined it.</i>
    /// </remarks>
    public const uint KillOnJobClose = 0x00002000;

    /// <summary>
    /// <c>JOB_OBJECT_LIMIT_PRIORITY_CLASS</c>: every member runs at the class the job
    /// names, and a member that asks for another class stays at the job's.
    /// </summary>
    public const uint LimitPriorityClass = 0x00000020;

    /// <summary>Permits a member to leave the job on request. Never set here.</summary>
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

    /// <summary>Where a priority Windows refused is said, or <see langword="null"/>.</summary>
    private readonly ILogger? _logger;

    private JobObject(SafeJobHandle handle, bool lowersTheDisk, ILogger? logger)
    {
        Handle = handle;
        _lowersTheDisk = lowersTheDisk;
        _logger = logger;
    }

    /// <summary>
    /// Creates an unnamed job whose handle cannot be inherited, carrying
    /// <see cref="KillOnJobClose"/> and nothing else.
    /// </summary>
    /// <remarks>
    /// <b>The suite's own, since 2026-12-26</b>: a rig has to be able to start the product
    /// from a process at Normal, which <see cref="CreateKillOnCloseAtLowPriority"/> would
    /// not allow. The product's banned-symbol list refuses this one, so nothing the product
    /// starts can leave the level out.
    /// </remarks>
    /// <returns>The new job. Hold it for the whole life of the child tree.</returns>
    /// <exception cref="Win32Exception">Windows refused to create or configure it.</exception>
    public static JobObject CreateKillOnClose() => Create(KillOnJobClose, priorityClass: 0, lowersTheDisk: false, logger: null);

    /// <summary>
    /// Creates the same job with every member held at Below Normal processor priority, or at
    /// Idle where this process is at Idle itself: the job the product starts a child tree in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-26 with the requirement that BrowserAI and everything around its
    /// browsers run at low priority</b> (<see cref="ProcessPriority"/>). A child inherits
    /// Below Normal from the BrowserAI that starts it, and nothing but this limit keeps it
    /// there: Chromium's GPU process puts itself at Above Normal as it starts.
    /// </para>
    /// <para>
    /// <b>A member that asks for more is told it succeeded and keeps Below Normal</b>,
    /// measured 2026-12-26 for a member that asks for itself, for a child asked for at a
    /// higher class and for a process outside that sets a member's, and in a job nested
    /// inside this one whatever class that one names: Windows gives a member the lowest
    /// class in its chain of jobs.
    /// </para>
    /// <para>
    /// <b>The disk priority is not a limit of the job</b>, because Windows documents none for
    /// it. A child inherits Low from the BrowserAI that starts it since 2026-12-28, and
    /// <see cref="JobLauncher"/> sets a child it starts in this job to Low right after the
    /// start as well (<see cref="LowerTheDiskOf"/>), for a BrowserAI that Windows did not let
    /// lower itself. What the child starts inherits it.
    /// </para>
    /// </remarks>
    /// <param name="logger">Where a priority Windows refused is said.</param>
    /// <returns>The new job. Hold it for the whole life of the child tree.</returns>
    /// <exception cref="Win32Exception">Windows refused to create or configure it.</exception>
    public static JobObject CreateKillOnCloseAtLowPriority(ILogger? logger) => CreateKillOnCloseHeldAt(ProcessPriority.ClassForAJob, logger);

    /// <summary>Creates a kill-on-close job that holds its members at one priority class.</summary>
    /// <remarks>
    /// <b>Containment comes first.</b> Microsoft's page for the limit says the caller needs
    /// <c>SE_INC_BASE_PRIORITY_NAME</c>, which an ordinary user does not hold, and Windows
    /// 10.0.26300 sets a limit of Below Normal without it, measured 2026-12-26. Where a
    /// Windows does refuse the limit, whatever its number, the job is made with
    /// <see cref="KillOnJobClose"/> alone and one warning gives the number: its members still
    /// inherit the level, and one that raises itself keeps what it took, which is a worse
    /// level and not a browser that cannot start. Where the job itself is the problem, making
    /// it a second time fails too, and that is thrown.
    /// </remarks>
    /// <param name="priorityClass">The class, as <c>SetPriorityClass</c> takes it.</param>
    /// <param name="logger">Where a refusal is said.</param>
    /// <param name="alsoAskedFor">Flags asked for beside the limit: the suite's seam, for a refusal with a number of its choosing.</param>
    /// <returns>The job.</returns>
    /// <exception cref="Win32Exception">Windows refused to create it, or to have it end its members.</exception>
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
    /// Gives a child that was just started in this job Low disk priority, when the job is one
    /// of the product's, and says so in the log when Windows would not.
    /// </summary>
    /// <remarks>
    /// <b>A refusal does not fail the start</b>: the child runs at the disk priority it
    /// inherited, which is a worse level and not a browser that cannot start.
    /// </remarks>
    /// <param name="process">The child's handle, as <c>CreateProcessW</c> gave it.</param>
    /// <param name="processId">Its pid, for the line in the log.</param>
    internal void LowerTheDiskOf(nint process, int processId)
    {
        if (_lowersTheDisk && ProcessPriority.LowerTheDiskOf(process) is not 0 and var status && _logger is not null)
        {
            JobPriorityLog.DiskNotLowered(_logger, processId, status);
        }
    }

    private static JobObject Create(uint limitFlags, uint priorityClass, bool lowersTheDisk, ILogger? logger)
    {
        // NULL security attributes: the handle is not inheritable. NULL name:
        // the object is anonymous. Both are the point of this call and not
        // defaults nobody chose.
        var handle = CreateJobObjectW(nint.Zero, lpName: null);

        if (handle.IsInvalid)
        {
            handle.Dispose();
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not create the job object that contains the browser tree.");
        }

        var job = new JobObject(handle, lowersTheDisk, logger);

        try
        {
            var information = default(JobObjectExtendedLimitInformation);
            information.BasicLimitInformation.LimitFlags = limitFlags;
            information.BasicLimitInformation.PriorityClass = priorityClass;

            // Checked and thrown, never logged and continued. libuv swallows
            // ERROR_ACCESS_DENIED from its own job calls; a swallowed failure
            // here is a process that reports containment it does not have.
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

    /// <summary>
    /// The limit flags Windows reports for this job -- read back, never the
    /// value that was written.
    /// </summary>
    /// <exception cref="Win32Exception">The query failed.</exception>
    public uint LimitFlags => ReadLimits().BasicLimitInformation.LimitFlags;

    /// <summary>
    /// The priority class Windows reports this job holds its members at, which means
    /// something only while <see cref="LimitPriorityClass"/> is among
    /// <see cref="LimitFlags"/>.
    /// </summary>
    /// <exception cref="Win32Exception">The query failed.</exception>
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

    /// <summary>
    /// The job's UI restriction class, which must stay zero: jobs nest only if
    /// neither sets UI limits.
    /// </summary>
    /// <exception cref="Win32Exception">The query failed.</exception>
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

    /// <summary>
    /// Whether this job's handle would be inherited by a child started with
    /// <c>bInheritHandles=TRUE</c>. It must be <see langword="false"/>.
    /// </summary>
    /// <exception cref="Win32Exception">The query failed.</exception>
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
    /// The CPU time of every process this job has held, the ended ones included, kernel and
    /// user together, in 100-nanosecond ticks.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-12 for the page's CPU and memory (59 b)</b>. Windows keeps the total
    /// for the job: <c>JOBOBJECT_BASIC_ACCOUNTING_INFORMATION</c>'s <c>TotalUserTime</c> and
    /// <c>TotalKernelTime</c> count <i>"all active processes associated with the job, as well
    /// as all terminated processes no longer associated with the job"</i>, so a browser helper
    /// that ended between two readings is still counted, which a sum over the members could
    /// not do.
    /// </remarks>
    /// <exception cref="Win32Exception">The query failed.</exception>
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

    /// <summary>The raw handle, for the one call that needs it: process creation.</summary>
    internal SafeJobHandle Handle { get; }

    /// <summary>
    /// Every process id the kernel currently reports as a member.
    /// </summary>
    /// <remarks>
    /// This is the only inventory of the tree that cannot be wrong: it is not a
    /// parent-child walk, which is re-parentable, and not a name match, which is
    /// forbidden outright. A process that exited is simply absent.
    /// </remarks>
    /// <returns>The member process ids, in the order Windows reported them.</returns>
    /// <exception cref="Win32Exception">The query failed for a reason other than a short buffer.</exception>
    public IReadOnlyList<int> ProcessIds()
    {
        // JOBOBJECT_BASIC_PROCESS_ID_LIST is two DWORDs followed by a
        // variable-length ULONG_PTR array, so it cannot be a struct and the
        // buffer has to grow until it fits. Windows fills what it can and
        // reports ERROR_MORE_DATA, so a caller that ignores the return value
        // silently under-reports exactly when the tree is largest.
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

    /// <summary>Whether a process is a member of this job.</summary>
    /// <param name="process">An open handle to the process being asked about.</param>
    /// <returns><see langword="true"/> if the process belongs to this job.</returns>
    /// <exception cref="Win32Exception">The query failed.</exception>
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
    /// Whether a process held open to be waited on is a member of this job, one that is
    /// ending included.
    /// </summary>
    /// <param name="process">An open handle to the process being asked about.</param>
    /// <returns><see langword="true"/> if it belongs to this job; <see langword="false"/> if it does not or Windows would not say.</returns>
    internal bool Holds(SafeWaitHandle process)
    {
        var holds = IsProcessInJob(process, Handle.DangerousGetHandle(), out var result) && result;
        GC.KeepAlive(Handle);
        return holds;
    }

    /// <summary>Whether a process belongs to any job at all.</summary>
    /// <param name="process">An open handle to the process being asked about.</param>
    /// <returns><see langword="true"/> if the process belongs to some job.</returns>
    /// <exception cref="Win32Exception">The query failed.</exception>
    public static bool IsInAnyJob(SafeProcessHandle process)
    {
        ArgumentNullException.ThrowIfNull(process);

        return IsProcessInJob(process, nint.Zero, out var result)
            ? result
            : throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not ask whether a process belongs to a job.");
    }

    /// <summary>
    /// Closes the job handle, which terminates every process still in it.
    /// </summary>
    /// <remarks>
    /// This <b>is</b> the kill path. There is no enumerate-and-terminate step
    /// and no name match anywhere in it: the kernel tears the whole job down at
    /// once, so a member respawned mid-teardown is already contained. An
    /// enumerate-and-kill sweep cannot win that race at any repetition count.
    /// </remarks>
    public void Dispose() => Handle.Dispose();

    // The documented layouts. Every field is blittable and the declaration
    // order is the header's, so Unsafe.SizeOf<T>() above equals the native
    // size and no marshalling stub is generated -- which is what keeps this
    // working under NativeAOT.
    //
    // CS0649 is disabled across them: these are filled in by the kernel, so
    // most of their fields are never assigned in C# and several are never read
    // at all. They exist to make the struct the size Windows expects.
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

    // Added 2026-10-12 for the page's CPU and memory: the job's own totals.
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

    // LibraryImport and not DllImport on every declaration, because it is
    // Microsoft's documented first recommendation for .NET 7+ and the
    // marshalling it generates is readable C#, not a hidden stub.
    //
    // Corrected 2026-08-17 (previously: "DllImport relies on runtime IL-stub
    // generation, which NativeAOT does not do"). That is false on Windows: ILC
    // compiles DllImport stubs ahead of time. Measured on SDK 10.0.400 / ILC
    // 10.0.11 with a 38-declaration probe that published NativeAOT with zero
    // warnings and ran correctly. The rule is unchanged; the reason was wrong.
    // System32 only, because without it the loader searches the application
    // directory first and a kernel32.dll dropped beside the binary would win
    // (CA5392).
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

/// <summary>What a job of the product's says of a priority Windows did not give.</summary>
/// <remarks>
/// <b>Added 2026-12-26</b>: either leaves a browser running at more than the level BrowserAI
/// chose, and nothing else on the machine says so.
/// </remarks>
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

/// <summary>A job object handle that closes itself, and kills the job when it does.</summary>
internal sealed partial class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    /// <summary>Creates an unowned, invalid handle for the marshaller to fill in.</summary>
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
