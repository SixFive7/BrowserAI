// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>
/// The level BrowserAI and everything it starts run at: Below Normal processor priority,
/// and Low disk (I/O) priority for a session's Node and browser and for a download.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's requirement of 2026-12-25, in his words verbatim:</b> <i>"its
/// product should be build such that all ai driven browsers (the entire goal of the
/// project) and everything around them should run under low prio as part of the
/// product."</i> Which level that is, is the build's choice, for his review: for the
/// processor one step below what a person's own programs have, and not Idle, which is for
/// work that may wait for a machine nobody uses.
/// </para>
/// <para>
/// ⚠️ <b>Low disk priority is the disk's idle queue, and not one step below Normal</b>:
/// Windows' disk class driver serves a request at Low only once no Normal one has been
/// outstanding for 12 ms, or once in 500 ms while the disk stays busy
/// ([kb](../../../kb/windows/processes.md#low-disk-priority-is-the-disks-idle-queue-and-costs-time-with-nothing-queued----measured-2026-12-26)).
/// So BrowserAI's own processes, which a client or a person waits for, keep the disk
/// priority they were started with, and only what reads and writes the most has Low: a
/// session's Node with every process it starts, the Chromium asked for its user agent, and
/// a browser's download. The build's choice as well, for his review.
/// </para>
/// <para>
/// ⚠️ <b>Three mechanisms, because no single one of them holds everything</b>, measured
/// 2026-12-26 on Windows 10.0.26300
/// ([kb](../../../kb/windows/processes.md#a-process-can-lower-itself-in-both-priorities-and-what-it-starts-inherits-them----measured-2026-12-26)).
/// Every BrowserAI process but an installer's hook lowers its processor priority before it
/// does any work (<see cref="Lower"/>), so it holds whatever started it: a client at Normal,
/// the Task Scheduler, the installer. What it starts inherits that, which is how the
/// background's RegisterAI gets it. A child tree goes into a job of the product's
/// (<see cref="JobObject.CreateKillOnCloseAtLowPriority"/>), which holds the class of a member
/// that raises itself, as Chromium's GPU process does, and whose child
/// <see cref="JobLauncher"/> gives Low disk priority right after the start
/// (<see cref="LowerTheDiskOf"/>). What that child starts from there on inherits the disk
/// priority, and no documented job limit holds it.
/// </para>
/// <para>
/// <b>What BrowserAI only opens for the person keeps Normal</b> (<see cref="AtNormal"/>):
/// their browser and a folder are theirs, and the shell starts a browser that is not
/// running as this process's child. <b>So does Velopack's updater</b>, which runs the hooks
/// of an update and hands them its own class.
/// </para>
/// <para>
/// <b>Never a raise.</b> A start that already has a lower level, <c>start /low</c> for
/// one, keeps it, and the jobs it makes hold their members at Idle too
/// (<see cref="ClassForAJob"/>).
/// </para>
/// </remarks>
internal static partial class ProcessPriority
{
    /// <summary><c>BELOW_NORMAL_PRIORITY_CLASS</c>.</summary>
    public const uint BelowNormalPriorityClass = 0x00004000;

    /// <summary><c>NORMAL_PRIORITY_CLASS</c>.</summary>
    private const uint NormalPriorityClass = 0x00000020;

    /// <summary><c>IDLE_PRIORITY_CLASS</c>.</summary>
    private const uint IdlePriorityClass = 0x00000040;

    /// <summary>
    /// <c>ProcessIoPriority</c>, the class of <c>NtSetInformationProcess</c> that takes a
    /// process's I/O priority hint as one 32-bit number.
    /// </summary>
    /// <remarks>
    /// <b>No documented call sets this for a process.</b> <c>SetProcessInformation</c> has no
    /// class for it, and the background mode of <c>SetPriorityClass</c> gives Very Low and
    /// takes memory priority with it. The hint's values are the documented
    /// <c>IO_PRIORITY_HINT</c>.
    /// </remarks>
    private const int ProcessIoPriority = 33;

    /// <summary><c>IoPriorityLow</c>.</summary>
    private const int IoPriorityLow = 1;

    /// <summary><c>IoPriorityNormal</c>.</summary>
    private const int IoPriorityNormal = 2;

    /// <summary>Held for the few instructions that change this process's class.</summary>
    private static readonly Lock Gate = new();

    /// <summary>How many hand-offs are being made at Normal now.</summary>
    private static int _handOffs;

    /// <summary>The class this process had before the first of them, which the last one puts back.</summary>
    private static uint _before;

    /// <summary>
    /// The class the product's jobs hold their members at: Below Normal, and Idle in a
    /// BrowserAI that is at Idle itself, because every member of a job with the limit has
    /// the class the limit names, also one that came in lower.
    /// </summary>
    public static uint ClassForAJob => GetPriorityClass(GetCurrentProcess()) is IdlePriorityClass ? IdlePriorityClass : BelowNormalPriorityClass;

    /// <summary>
    /// Puts this process at Below Normal processor priority, unless it is there or lower
    /// already. Its disk priority stays what it was started with.
    /// </summary>
    /// <remarks>
    /// <b>It answers nothing and throws nothing.</b> An ordinary process may lower itself,
    /// with no privilege, and a start that could not is a BrowserAI that works at the class
    /// it was given. The first record a background, a relay or a sweep writes says which level
    /// it has (<see cref="Report"/>).
    /// </remarks>
    public static void Lower()
    {
        var self = GetCurrentProcess();

        lock (Gate)
        {
            if (GetPriorityClass(self) is not (BelowNormalPriorityClass or IdlePriorityClass))
            {
                _ = SetPriorityClass(self, BelowNormalPriorityClass);
            }
        }
    }

    /// <summary>
    /// Puts a child that was just started at Low disk priority, unless it was given less.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It takes for every thread the child has, and what the child starts from there on
    /// inherits it</b>, measured 2026-12-26: a thread that was reading before the call had its
    /// next reads served at Low
    /// ([kb](../../../kb/windows/processes.md#low-disk-priority-is-the-disks-idle-queue-and-costs-time-with-nothing-queued----measured-2026-12-26)).
    /// </para>
    /// <para>
    /// <b>The child runs for a moment before the call</b>, so its own first instructions, and a
    /// process it starts in them, are at the disk priority it inherited. Node starts a browser
    /// only on a call the background sends it, which is after the launch has returned, so no
    /// browser is among them.
    /// </para>
    /// </remarks>
    /// <param name="process">The child's handle, which <c>CreateProcessW</c> gives in full.</param>
    /// <returns>Zero when it is at Low or less, and otherwise the <c>NTSTATUS</c> of the refusal.</returns>
    public static int LowerTheDiskOf(nint process)
    {
        if (Read(process).Io is >= 0 and <= IoPriorityLow)
        {
            return 0;
        }

        var status = NtSetInformationProcess(process, ProcessIoPriority, IoPriorityLow, sizeof(int));

        return status < 0 ? status : 0;
    }

    /// <summary>
    /// Makes one call with this process at Normal processor priority, and puts back what it
    /// had.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>For two calls, and nothing else</b>: the one that hands something to the person's
    /// shell, which starts a browser that is not running yet as this process's child, and the
    /// one that starts Velopack's updater, whose hooks are timed and waited for
    /// (<see cref="Updates.VelopackUpdateClient"/>). The child takes its class from this process
    /// at that moment. This process's disk priority was never lowered, so there is nothing of
    /// it to put right.
    /// </para>
    /// <para>
    /// <b>It is the whole process that goes up, for as long as the call takes</b>, because
    /// Windows has no call that gives another process's child a level. What this process
    /// starts on another thread in the same moment would take Normal, except a browser, whose
    /// job holds the class; and a shell that does not return leaves the process there. In an
    /// installed BrowserAI every hand-off is made by a process that starts nothing else: a
    /// person's start, a folder link's, or a background that has closed its sessions for an
    /// update. One that is not installed has no folder links, and its background opens the
    /// folder itself.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">What the call answers.</typeparam>
    /// <param name="handOff">The call.</param>
    /// <returns>What it answered.</returns>
    public static T AtNormal<T>(Func<T> handOff)
    {
        ArgumentNullException.ThrowIfNull(handOff);

        var self = GetCurrentProcess();

        lock (Gate)
        {
            if (_handOffs++ is 0)
            {
                _before = GetPriorityClass(self);
                _ = SetPriorityClass(self, NormalPriorityClass);
            }
        }

        try
        {
            return handOff();
        }
        finally
        {
            lock (Gate)
            {
                // Zero is a class that could not be read, and Windows would take it for Normal.
                if (--_handOffs is 0 && _before is not 0)
                {
                    _ = SetPriorityClass(self, _before);
                }
            }
        }
    }

    /// <summary>This process's two levels as Windows gives them, for the first record of its log.</summary>
    /// <returns>The class and the I/O priority, separated by a slash.</returns>
    public static string Report
    {
        get
        {
            var (priorityClass, io) = Read(GetCurrentProcess());

            return string.Create(CultureInfo.InvariantCulture, $"{NameOf(priorityClass)}/{NameOfIo(io)}");
        }
    }

    private static string NameOf(uint priorityClass) => priorityClass switch
    {
        0 => "unread",
        IdlePriorityClass => "Idle",
        BelowNormalPriorityClass => "BelowNormal",
        NormalPriorityClass => "Normal",
        _ => "0x" + priorityClass.ToString("X", CultureInfo.InvariantCulture),
    };

    private static string NameOfIo(int io) => io switch
    {
        < 0 => "unread",
        0 => "VeryLow",
        IoPriorityLow => "Low",
        IoPriorityNormal => "Normal",
        _ => io.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>Reads a process's two levels: a class of zero and a hint below zero where Windows would not say.</summary>
    private static (uint PriorityClass, int Io) Read(nint process) =>
        (GetPriorityClass(process), NtQueryInformationProcess(process, ProcessIoPriority, out var io, sizeof(int), out _) < 0 ? -1 : io);

    // The pseudo-handle, which is not a handle anything owns or closes.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetPriorityClass(nint hProcess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetPriorityClass(nint hProcess, uint dwPriorityClass);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(nint processHandle, int processInformationClass, out int processInformation, int processInformationLength, out int returnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtSetInformationProcess(nint processHandle, int processInformationClass, in int processInformation, int processInformationLength);
}
