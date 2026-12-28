// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using BrowserAI.App.Interop;
using BrowserAI.Interop;
using BrowserAI.Updates;
using Microsoft.Win32.SafeHandles;
using Velopack;
using Velopack.Locators;

namespace BrowserAI.TestProbe;

/// <summary>
/// The processor and disk (I/O) priority of a process, read and set by declarations of
/// the suite's own, so that what the product says of itself is not what judges it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-26 with the requirement that BrowserAI and everything it starts run
/// at low priority.</b> The suite can itself have been started at that level, and then
/// everything it starts inherits it and an arm that starts the product straight from the
/// test host proves nothing. <see cref="LauncherProbe.RunAtNormalAsync"/> is the way
/// round that: it puts itself at Normal in both, which an ordinary process may do, and
/// starts the program from there, as a person's own terminal, editor or client does.
/// </para>
/// </remarks>
internal static partial class PriorityProbe
{
    /// <summary><c>PROCESS_QUERY_LIMITED_INFORMATION</c>, which both reads accept.</summary>
    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary><c>ProcessIoPriority</c>.</summary>
    private const int ProcessIoPriorityClass = 33;

    /// <summary><c>STATUS_PROCESS_IS_TERMINATING</c>.</summary>
    private const int ProcessIsTerminating = unchecked((int)0xC000010A);

    /// <summary><c>IoPriorityLow</c>.</summary>
    public const int IoLow = 1;

    /// <summary><c>IoPriorityNormal</c>.</summary>
    public const int IoNormal = 2;

    /// <summary><c>IDLE_PRIORITY_CLASS</c>.</summary>
    public const uint Idle = 0x40;

    /// <summary><c>BELOW_NORMAL_PRIORITY_CLASS</c>.</summary>
    public const uint BelowNormal = 0x4000;

    /// <summary><c>NORMAL_PRIORITY_CLASS</c>.</summary>
    public const uint Normal = 0x20;

    /// <summary><c>ABOVE_NORMAL_PRIORITY_CLASS</c>.</summary>
    public const uint AboveNormal = 0x8000;

    /// <summary><c>HIGH_PRIORITY_CLASS</c>.</summary>
    public const uint High = 0x80;

    /// <summary>One process's two levels.</summary>
    /// <param name="PriorityClass">Its priority class, as <c>GetPriorityClass</c> gives it.</param>
    /// <param name="Io">Its I/O priority hint: 0 very low, 1 low, 2 normal.</param>
    internal readonly record struct Level(uint PriorityClass, int Io)
    {
        /// <summary>Whether both are at or below Below Normal and Low.</summary>
        public bool IsLow => PriorityClass is BelowNormal or Idle && Io <= IoLow;

        /// <summary>The two levels in words.</summary>
        /// <returns>The words, a class and an I/O priority separated by a slash.</returns>
        public override string ToString() => NameOf(PriorityClass) + "/" + Io switch
        {
            0 => "VeryLow",
            IoLow => "Low",
            IoNormal => "Normal",
            _ => Io.ToString(CultureInfo.InvariantCulture),
        };
    }

    /// <summary>A process's levels, or <see langword="null"/> once it has gone.</summary>
    /// <param name="processId">The process.</param>
    /// <returns>Its levels.</returns>
    /// <exception cref="Win32Exception">It could not be opened or read for another reason than being gone.</exception>
    public static Level? Read(int processId)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, (uint)processId);

        if (process.IsInvalid)
        {
            // ERROR_INVALID_PARAMETER: no process holds the pid any more.
            var error = Marshal.GetLastPInvokeError();

            return error is 87
                ? null
                : throw new Win32Exception(error, $"Process {processId.ToString(CultureInfo.InvariantCulture)} could not be opened to read its priority.");
        }

        var priorityClass = GetPriorityClass(process);

        if (priorityClass is 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"GetPriorityClass failed for process {processId.ToString(CultureInfo.InvariantCulture)}.");
        }

        var status = NtQueryInformationProcess(process, ProcessIoPriorityClass, out var io, sizeof(int), out _);

        // STATUS_PROCESS_IS_TERMINATING: it was there when it was opened and is on its way out.
        if (status == ProcessIsTerminating)
        {
            return null;
        }

        return status < 0
            ? throw new InvalidOperationException($"NtQueryInformationProcess(ProcessIoPriority) answered 0x{status:X8} for process {processId.ToString(CultureInfo.InvariantCulture)}.")
            : new Level(priorityClass, io);
    }

    /// <summary>This process's own levels.</summary>
    /// <returns>The levels.</returns>
    public static Level Own() => Read(Environment.ProcessId) ?? throw new InvalidOperationException("This process could not find itself.");

    /// <summary>Asks Windows for a priority class for this process.</summary>
    /// <param name="priorityClass">The class.</param>
    /// <returns>Whether the call reported success.</returns>
    public static bool AskForClass(uint priorityClass)
    {
        using var self = new SafeProcessHandle(new nint(-1), ownsHandle: false);

        return SetPriorityClass(self, priorityClass);
    }

    /// <summary>Puts this process at an I/O priority.</summary>
    /// <param name="io">The hint.</param>
    /// <exception cref="InvalidOperationException">Windows refused it.</exception>
    public static void SetOwnIo(int io)
    {
        using var self = new SafeProcessHandle(new nint(-1), ownsHandle: false);

        var status = NtSetInformationProcess(self, ProcessIoPriorityClass, in io, sizeof(int));

        if (status < 0)
        {
            throw new InvalidOperationException($"NtSetInformationProcess(ProcessIoPriority) answered 0x{status:X8}.");
        }
    }

    /// <summary>Puts this process at Normal in both, as a person's own program is.</summary>
    /// <exception cref="InvalidOperationException">It did not take.</exception>
    public static void BecomeNormal()
    {
        _ = AskForClass(Normal);
        SetOwnIo(IoNormal);

        var level = Own();

        if (level is not { PriorityClass: Normal, Io: IoNormal })
        {
            throw new InvalidOperationException($"This probe asked for Normal/Normal and is at {level}, so what it starts would not show what a Normal starter's child gets.");
        }
    }

    /// <summary>
    /// The variable that names the report of a probe started with no argument, which is how
    /// the shell starts a program it is handed, or with Velopack's for its updater.
    /// </summary>
    public const string ReportVariable = "PRIORITY_PROBE_REPORT";

    /// <summary>
    /// Writes this process's levels to a file, for whoever opened it to read, and before that
    /// the folder it works in to a file beside it, its name with <see cref="FolderSuffix"/>.
    /// </summary>
    /// <param name="reportPath">Where they go.</param>
    /// <returns>Zero.</returns>
    public static async Task<int> TellAsync(string reportPath)
    {
        _ = await ReportAsync(reportPath + FolderSuffix, Environment.CurrentDirectory);

        return await ReportAsync(reportPath, Own().ToString());
    }

    /// <summary>What the name of the file with the working folder ends in.</summary>
    public const string FolderSuffix = ".folder";

    /// <summary>
    /// From Normal in both, starts <see cref="RaiseAsync"/> in a job through the product's
    /// launcher, and writes the levels that child had once the launch had returned and what it
    /// said.
    /// </summary>
    /// <remarks>
    /// <b>From Normal</b>, so that a child at Low disk priority has it from the launcher. What
    /// a test host that runs low itself starts would inherit it, and so would what a BrowserAI
    /// starts, which has Low itself since 2026-12-28.
    /// </remarks>
    /// <param name="inTheProductsJob">Whether the job is the product's, or one without the limit.</param>
    /// <param name="reportPath">Where it goes.</param>
    /// <returns>Zero.</returns>
    public static async Task<int> RaiseInAJobAsync(bool inTheProductsJob, string reportPath)
    {
        BecomeNormal();

        var said = reportPath + ".said";
        var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!, StringComparer.OrdinalIgnoreCase);

        using var job = inTheProductsJob ? JobObject.CreateKillOnCloseAtLowPriority(logger: null) : JobObject.CreateKillOnClose();
        using var child = await JobLauncher.Start(job, Environment.ProcessPath!, ["raise-priority", said], Path.GetDirectoryName(reportPath)!, environment);

        var started = Read(child.Id);

        await File.WriteAllTextAsync(said + ".go", "read");

        // Its end, and not the name of its report: a report whose name is there can still be held
        // by the move that put it there.
        while (!child.HasExited)
        {
            await Task.Delay(25);
        }

        return await ReportAsync(reportPath, $"started at {started}, {(File.Exists(said) ? await File.ReadAllTextAsync(said) : "and said nothing")}");
    }

    /// <summary>
    /// Waits until its level was read from outside, then asks for higher classes, one after the
    /// other, and writes what it had after each.
    /// </summary>
    /// <param name="reportPath">Where it goes; the same path with <c>.go</c> behind it says that its level was read.</param>
    /// <returns>Zero.</returns>
    public static async Task<int> RaiseAsync(string reportPath)
    {
        while (!File.Exists(reportPath + ".go"))
        {
            await Task.Delay(25);
        }

        var above = AskForClass(AboveNormal);
        var aboveLevel = Own();
        var normal = AskForClass(Normal);

        return await ReportAsync(reportPath, $"AboveNormal answered {above} {NameOf(aboveLevel.PriorityClass)}, Normal answered {normal} {NameOf(Own().PriorityClass)}");
    }

    /// <summary>
    /// Lowers itself with the product's own call, from Normal and then from the lowest
    /// level there is, and writes what it had after each, inside a hand-over of the
    /// product's and after that.
    /// </summary>
    /// <param name="reportPath">Where it goes.</param>
    /// <returns>Zero.</returns>
    public static Task<int> LowerAsync(string reportPath)
    {
        BecomeNormal();
        ProcessPriority.Lower(theDiskToo: true);

        var fromNormal = $"from Normal {Own()} with a job at {ClassOfTheProductsJob()}, {InAHandOver()}";

        _ = AskForClass(Idle);
        SetOwnIo(0);
        ProcessPriority.Lower(theDiskToo: true);

        return ReportAsync(reportPath, $"{fromNormal}; from Idle {Own()} with a job at {ClassOfTheProductsJob()}, {InAHandOver()}");
    }

    /// <summary>
    /// Lowers itself in the two steps a client's server takes, from Normal: its class, a
    /// hand-over, and then its disk priority in the middle of another; and then takes the second
    /// step once more from the lowest disk priority there is. Writes what it had at each point.
    /// </summary>
    /// <param name="reportPath">Where it goes.</param>
    /// <returns>Zero.</returns>
    public static Task<int> LowerInTwoStepsAsync(string reportPath)
    {
        BecomeNormal();
        ProcessPriority.Lower(theDiskToo: false);

        var first = $"after the first step {Own()}, {InAHandOver()}";
        var inTheMiddle = ProcessPriority.AtNormal(static () => $"{ProcessPriority.LowerTheDisk()} {Own()}");
        var second = $"the second step in a hand-over {inTheMiddle} and {Own()} after it";

        SetOwnIo(0);

        return ReportAsync(reportPath, $"{first}; {second}; again from VeryLow {ProcessPriority.LowerTheDisk()} {Own()}");
    }

    /// <summary>What this process has while the product hands something on, and after it.</summary>
    /// <returns>The levels, in words.</returns>
    private static string InAHandOver() => $"{ProcessPriority.AtNormal(Own)} in a hand-over and {Own()} after it";

    /// <summary>The class a job the product makes in this process holds its members at.</summary>
    /// <returns>The class, in words.</returns>
    private static string ClassOfTheProductsJob()
    {
        using var job = JobObject.CreateKillOnCloseAtLowPriority(logger: null);

        return NameOf(job.PriorityClass);
    }

    /// <summary>
    /// Lowers itself as every BrowserAI does and hands a program to the shell the way a
    /// person's start hands over the page's address.
    /// </summary>
    /// <remarks>
    /// <b>Started on a private desktop only</b>, and the program is a copy of this probe with
    /// no window and no console: a console program would be drawn by the person's own
    /// terminal, whatever desktop it was started on.
    /// </remarks>
    /// <param name="program">The program.</param>
    /// <param name="reportPath">Where this process's levels before and after go.</param>
    /// <returns>Zero.</returns>
    public static async Task<int> HandOverAsync(string program, string reportPath)
    {
        // From Normal in both, as a person's start is, whatever this rig was started at.
        BecomeNormal();
        ProcessPriority.Lower(theDiskToo: true);

        var before = Own();

#pragma warning disable RS0030 // The one hand-over a rig makes: a copy of this probe, on a desktop nobody sees.
        var accepted = await ShellInterop.OnAShellThreadAsync(() => ShellInterop.HandOver("open", program), "the probe's hand-over");
#pragma warning restore RS0030

        return await ReportAsync(reportPath, $"before {before}, accepted {accepted}, after {Own()}");
    }

    /// <summary>
    /// Lowers itself as every BrowserAI does and hands an update to Velopack's updater through
    /// the product's own client, with a program of the suite's in the updater's place.
    /// </summary>
    /// <remarks>
    /// <b>Velopack's own code makes the start</b>, with no window, and what it starts here is a
    /// copy of this probe that writes its level and ends: nothing is applied. The locator is
    /// Velopack's own for tests, which starts a program the way its real one does.
    /// </remarks>
    /// <param name="updater">The program in the updater's place.</param>
    /// <param name="reportPath">Where this process's levels before and after go.</param>
    /// <returns>Zero.</returns>
    public static Task<int> HandOverAnUpdateAsync(string updater, string reportPath)
    {
        BecomeNormal();
        ProcessPriority.Lower(theDiskToo: true);

        var before = Own();
        var folder = Path.GetDirectoryName(updater)!;
        var asset = new VelopackAsset { PackageId = "BrowserAI.app.scratch", Version = SemanticVersion.Parse("9.9.9"), FileName = "none.nupkg" };

        new VelopackUpdateClient(UpdateFeed.Create("https://example.invalid/feed"), new TestVelopackLocator("BrowserAI.app.scratch", "1.0.0", folder, folder, folder, updater)).ApplyAndRestartAfterThisProcessExits(
            new UpdateCandidate { Version = "9.9.9", IsDowngrade = false, DeltaCount = 0, FullPackageSize = 0, PackId = "BrowserAI.app.scratch", Native = asset },
            []);

        return ReportAsync(reportPath, $"before {before}, after {Own()}");
    }

    private static async Task<int> ReportAsync(string reportPath, string text)
    {
        await File.WriteAllTextAsync(reportPath + ".part", text);
        File.Move(reportPath + ".part", reportPath);

        return 0;
    }

    /// <summary>The name of a priority class.</summary>
    /// <param name="priorityClass">The class.</param>
    /// <returns>Its name, or its number in hexadecimal.</returns>
    private static string NameOf(uint priorityClass) => priorityClass switch
    {
        Idle => "Idle",
        BelowNormal => "BelowNormal",
        Normal => "Normal",
        AboveNormal => "AboveNormal",
        High => "High",
        _ => "0x" + priorityClass.ToString("X", CultureInfo.InvariantCulture),
    };

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetPriorityClass(SafeProcessHandle hProcess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetPriorityClass(SafeProcessHandle hProcess, uint dwPriorityClass);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(SafeProcessHandle processHandle, int processInformationClass, out int processInformation, int processInformationLength, out int returnLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtSetInformationProcess(SafeProcessHandle processHandle, int processInformationClass, in int processInformation, int processInformationLength);
}
