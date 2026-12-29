// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>
/// Puts BrowserAI and everything it starts at Below Normal processor priority and Low disk
/// priority, so that a person's own programs go first.
/// </summary>
/// <remarks>
/// <para>
/// Low disk priority is the disk's idle queue and not one step below Normal: Windows serves a Low
/// request only when no Normal one was outstanding for 12 ms, or once in 500 ms on a busy disk
/// (Windows 10.0.26300, <c>internals/kb/windows/processes.md</c>). So a relay lowers itself only
/// after it has answered its first tool list, because its client waits for that; every other
/// process does so before any work.
/// </para>
/// <para>
/// Three things together hold the level. Each process lowers itself with <see cref="Lower"/>,
/// except an installer's hook, and what it starts inherits that. A browser's job holds the
/// processor class of a member that raises itself, as Chromium's GPU process does; see
/// <see cref="JobObject.CreateKillOnCloseAtLowPriority"/>. And <see cref="JobLauncher"/> lowers the disk
/// priority of each child in such a job.
/// </para>
/// <para>
/// What BrowserAI opens for the person, and Velopack's updater, start at Normal through
/// <see cref="AtNormal"/>. A process that already has a lower level keeps it.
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
    /// <c>ProcessIoPriority</c>, the class of <c>NtSetInformationProcess</c> that takes a process's I/O
    /// priority as one 32-bit number.
    /// </summary>
    /// <remarks>
    /// No documented call sets this for a process. The background mode of <c>SetPriorityClass</c> gives
    /// Very Low and lowers the memory priority too.
    /// </remarks>
    private const int ProcessIoPriority = 33;

    /// <summary><c>IoPriorityLow</c>.</summary>
    private const int IoPriorityLow = 1;

    /// <summary><c>IoPriorityNormal</c>.</summary>
    private const int IoPriorityNormal = 2;

    /// <summary>Held for the few instructions that change this process's levels.</summary>
    private static readonly Lock Gate = new();

    /// <summary>How many hand-offs are being made at Normal now.</summary>
    private static int _handOffs;

    /// <summary>The levels this process had before the first of them, which the last one puts back.</summary>
    private static (uint PriorityClass, int Io) _before;

    /// <summary>
    /// The class the product's jobs hold their members at: Idle in a BrowserAI that is at Idle itself,
    /// because a job would raise its members to Below Normal otherwise.
    /// </summary>
    public static uint ClassForAJob => GetPriorityClass(GetCurrentProcess()) is IdlePriorityClass ? IdlePriorityClass : BelowNormalPriorityClass;

    /// <summary>
    /// Puts this process at Below Normal processor priority and at Low disk priority, each unless it is
    /// there or lower already.
    /// </summary>
    /// <returns>
    /// Zero when that worked, and otherwise what Windows refused with: the <c>NTSTATUS</c> for the
    /// disk, or the error code for the class.
    /// </returns>
    /// <remarks>
    /// It throws nothing: a process that Windows does not let lower itself still works. During a
    /// hand-off it takes effect when that is over.
    /// </remarks>
    public static int Lower()
    {
        lock (Gate)
        {
            if (_handOffs is not 0)
            {
                if (_before.PriorityClass is not IdlePriorityClass)
                {
                    _before.PriorityClass = BelowNormalPriorityClass;
                }

                if (_before.Io > IoPriorityLow)
                {
                    _before.Io = IoPriorityLow;
                }

                return 0;
            }

            var self = GetCurrentProcess();
            var refused = 0;

            if (GetPriorityClass(self) is not (BelowNormalPriorityClass or IdlePriorityClass) && !SetPriorityClass(self, BelowNormalPriorityClass))
            {
                refused = Marshal.GetLastPInvokeError();
            }

            var status = LowerTheDiskOf(self);

            return status is 0 ? refused : status;
        }
    }

    /// <summary>
    /// Puts a process at Low disk priority, unless it has less already. What it starts from then on
    /// inherits it.
    /// </summary>
    /// <param name="process">
    /// The process's handle: this process's own, or the one <c>CreateProcessW</c> gave.
    /// </param>
    /// <returns>Zero when it is at Low or less, and otherwise the <c>NTSTATUS</c> of the refusal.</returns>
    public static int LowerTheDiskOf(nint process)
    {
        if (Read(process).Io is >= 0 and <= IoPriorityLow)
        {
            return 0;
        }

        var status = SetTheDiskOf(process, IoPriorityLow);

        return status < 0 ? status : 0;
    }

    /// <summary>Sets a process's disk priority, up or down, and answers the <c>NTSTATUS</c>.</summary>
    private static int SetTheDiskOf(nint process, int io) => NtSetInformationProcess(process, ProcessIoPriority, io, sizeof(int));

    /// <summary>
    /// Makes one call with this process at Normal processor and disk priority, and puts back what it
    /// had.
    /// </summary>
    /// <remarks>
    /// <para>
    /// For what a person or Velopack waits for: handing something to the shell, which starts a browser
    /// that does not run yet as this process's child, and starting Velopack's updater, whose hooks are
    /// timed (<see cref="Updates.VelopackUpdateClient"/>). The child takes its levels from this
    /// process.
    /// </para>
    /// <para>
    /// Windows cannot give a level to another process's child, so the whole process goes up, and
    /// whatever another thread starts in that moment gets Normal too.
    /// </para>
    /// </remarks>
    public static T AtNormal<T>(Func<T> handOff)
    {
        ArgumentNullException.ThrowIfNull(handOff);

        var self = GetCurrentProcess();

        lock (Gate)
        {
            if (_handOffs++ is 0)
            {
                _before = Read(self);
                _ = SetPriorityClass(self, NormalPriorityClass);
                _ = SetTheDiskOf(self, IoPriorityNormal);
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
                    // Zero is a class that could not be read, and Windows would take it for Normal.
                    if (_before.PriorityClass is not 0)
                    {
                        _ = SetPriorityClass(self, _before.PriorityClass);
                    }

                    // One that could not be read goes to the level every BrowserAI has.
                    _ = SetTheDiskOf(self, _before.Io < 0 ? IoPriorityLow : _before.Io);
                }
            }
        }
    }

    /// <summary>
    /// This process's two levels as Windows gives them, for the first record of its log: the class, a
    /// slash, the disk priority.
    /// </summary>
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

    /// <summary>
    /// Reads a process's two levels. A class of zero and a disk priority below zero mean that Windows
    /// would not say.
    /// </summary>
    private static (uint PriorityClass, int Io) Read(nint process) =>
        (GetPriorityClass(process), NtQueryInformationProcess(process, ProcessIoPriority, out var io, sizeof(int), out _) < 0 ? -1 : io);

    // The pseudo-handle, which nothing owns or closes.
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
