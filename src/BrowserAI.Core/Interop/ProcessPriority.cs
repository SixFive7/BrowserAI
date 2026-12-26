// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>
/// The level BrowserAI and everything it starts run at: Below Normal processor priority
/// and Low disk (I/O) priority.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's requirement of 2026-12-25, in his words verbatim:</b> <i>"its
/// product should be build such that all ai driven browsers (the entire goal of the
/// project) and everything around them should run under low prio as part of the
/// product."</i> Which level that is, is the build's choice, for his review: one step
/// below what a person's own programs have in both, and neither Idle, which gets the
/// processor only while nothing else wants it, nor Very Low.
/// </para>
/// <para>
/// ⚠️ <b>Three mechanisms, because no single one of them holds everything</b>, measured
/// 2026-12-26 on Windows 10.0.26300
/// ([kb](../../../kb/windows/processes.md#a-process-can-lower-itself-in-both-priorities-and-what-it-starts-inherits-them----measured-2026-12-26)).
/// Every BrowserAI process lowers itself as the first thing it does
/// (<see cref="Lower"/>), so it holds whatever started it: a client at Normal, the Task
/// Scheduler, the installer. What it starts inherits both, which is how node, a browser,
/// a download, the updater and RegisterAI get them. And a class raised afterwards, as
/// Chromium's GPU process raises its own, is held by the job BrowserAI starts the browser in
/// (<see cref="JobObject.CreateKillOnCloseAtLowPriority"/>). A job holds no I/O priority,
/// so that half is inheritance alone.
/// </para>
/// <para>
/// <b>What BrowserAI only opens for the person keeps Normal</b> (<see cref="AtNormal"/>):
/// their browser and a folder are theirs, and the shell starts a browser that is not
/// running as this process's child.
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

    /// <summary>Held for the few instructions that change this process's level.</summary>
    private static readonly Lock Gate = new();

    /// <summary>How many hand-offs are being made at Normal now.</summary>
    private static int _handOffs;

    /// <summary>The level this process had before the first of them, which the last one puts back.</summary>
    private static (uint PriorityClass, int Io) _before;

    /// <summary>
    /// The class the product's jobs hold their members at: Below Normal, and Idle in a
    /// BrowserAI that is at Idle itself, because every member of a job with the limit has
    /// the class the limit names, also one that came in lower.
    /// </summary>
    public static uint ClassForAJob => GetPriorityClass(GetCurrentProcess()) is IdlePriorityClass ? IdlePriorityClass : BelowNormalPriorityClass;

    /// <summary>
    /// Puts this process at Below Normal and Low, unless it is there or lower already.
    /// </summary>
    /// <remarks>
    /// <b>It answers nothing and throws nothing.</b> An ordinary process may lower itself in
    /// both, with no privilege, and a start that could not is a BrowserAI that works at the
    /// level it was given; the level it has is in the first record it writes
    /// (<see cref="Report"/>).
    /// </remarks>
    public static void Lower()
    {
        var self = GetCurrentProcess();

        lock (Gate)
        {
            var (priorityClass, io) = Read(self);

            if (priorityClass is not (BelowNormalPriorityClass or IdlePriorityClass))
            {
                _ = SetPriorityClass(self, BelowNormalPriorityClass);
            }

            if (io is < 0 or > IoPriorityLow)
            {
                _ = NtSetInformationProcess(self, ProcessIoPriority, IoPriorityLow, sizeof(int));
            }
        }
    }

    /// <summary>
    /// Makes one call with this process at Normal in both, and puts back what it had.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>For a call that hands something to the person's shell, and nothing else.</b> The
    /// shell starts a browser that is not running yet as this process's child, and the child
    /// takes both levels from this process at that moment.
    /// </para>
    /// <para>
    /// <b>It is the whole process that goes up</b>, because Windows has no call that gives
    /// another process's child a level, so what this process starts on another thread in the
    /// same moment would take Normal: a browser the I/O priority alone, because its job holds
    /// the class. In an installed BrowserAI every hand-off is made by a process that starts
    /// nothing else, a person's start or a folder link's; one that is not installed has no
    /// folder links, and its background opens the folder itself.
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
                _before = Read(self);
                Set(self, NormalPriorityClass, IoPriorityNormal);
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
                if (--_handOffs is 0)
                {
                    Set(self, _before.PriorityClass, _before.Io);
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

    /// <summary>Sets both, leaving alone the one that could not be read.</summary>
    private static void Set(nint process, uint priorityClass, int io)
    {
        if (priorityClass is not 0)
        {
            _ = SetPriorityClass(process, priorityClass);
        }

        if (io >= 0)
        {
            _ = NtSetInformationProcess(process, ProcessIoPriority, in io, sizeof(int));
        }
    }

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
