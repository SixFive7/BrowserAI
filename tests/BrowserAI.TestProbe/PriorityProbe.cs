// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using BrowserAI.Interop;
using BrowserAI.Page.Interop;
using BrowserAI.Updates;
using Microsoft.Win32.SafeHandles;
using Velopack;
using Velopack.Locators;

namespace BrowserAI.TestProbe;

/// <summary>
/// The processor and disk (I/O) priority of a process, read and set by declarations of the suite's own, so
/// that what the product says of itself is not what judges it.
/// </summary>
/// <remarks>
/// The suite can itself run at low priority, and everything it starts then inherits that.
/// <see cref="LauncherProbe.RunAtNormalAsync"/> puts itself at Normal first, so that the product is started
/// as a person's own terminal, editor or client starts it.
/// </remarks>
internal static partial class PriorityProbe
{
    /// <summary><c>PROCESS_QUERY_LIMITED_INFORMATION</c>, which both reads accept.</summary>
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private const int ProcessIoPriorityClass = 33;

    /// <summary><c>STATUS_PROCESS_IS_TERMINATING</c>.</summary>
    private const int ProcessIsTerminating = unchecked((int)0xC000010A);

    public const int IoLow = 1;

    public const int IoNormal = 2;

    public const uint Idle = 0x40;

    public const uint BelowNormal = 0x4000;

    public const uint Normal = 0x20;

    public const uint AboveNormal = 0x8000;

    public const uint High = 0x80;

    /// <summary>One process's priority class, and its I/O priority hint: 0 very low, 1 low, 2 normal.</summary>
    internal readonly record struct Level(uint PriorityClass, int Io)
    {
        /// <summary>Whether both are at or below Below Normal and Low.</summary>
        public bool IsLow => PriorityClass is BelowNormal or Idle && Io <= IoLow;

        public override string ToString() => NameOf(PriorityClass) + "/" + Io switch
        {
            0 => "VeryLow",
            IoLow => "Low",
            IoNormal => "Normal",
            _ => Io.ToString(CultureInfo.InvariantCulture),
        };
    }

    /// <summary>A process's levels, or <see langword="null"/> once it has gone.</summary>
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

        // It was there when it was opened and is on its way out.
        if (status == ProcessIsTerminating)
        {
            return null;
        }

        return status < 0
            ? throw new InvalidOperationException($"NtQueryInformationProcess(ProcessIoPriority) answered 0x{status:X8} for process {processId.ToString(CultureInfo.InvariantCulture)}.")
            : new Level(priorityClass, io);
    }

    public static Level Own() => Read(Environment.ProcessId) ?? throw new InvalidOperationException("This process could not find itself.");

    /// <summary>Asks Windows for a priority class for this process, and answers whether the call succeeded.</summary>
    public static bool AskForClass(uint priorityClass)
    {
        using var self = new SafeProcessHandle(new nint(-1), ownsHandle: false);

        return SetPriorityClass(self, priorityClass);
    }

    public static void SetOwnIo(int io)
    {
        using var self = new SafeProcessHandle(new nint(-1), ownsHandle: false);

        var status = NtSetInformationProcess(self, ProcessIoPriorityClass, in io, sizeof(int));

        if (status < 0)
        {
            throw new InvalidOperationException($"NtSetInformationProcess(ProcessIoPriority) answered 0x{status:X8}.");
        }
    }

    /// <summary>Puts this process at Normal in both, as a person's own program is, or throws.</summary>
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
    /// The variable that names the report of a probe started with no argument, as the shell starts a program,
    /// or with Velopack's arguments for its updater.
    /// </summary>
    public const string ReportVariable = "PRIORITY_PROBE_REPORT";

    /// <summary>
    /// Writes this process's levels to a file, and before that its working folder to a file beside it, named
    /// with <see cref="FolderSuffix"/>.
    /// </summary>
    public static async Task<int> TellAsync(string reportPath)
    {
        _ = await ReportAsync(reportPath + FolderSuffix, Environment.CurrentDirectory);

        return await ReportAsync(reportPath, Own().ToString());
    }

    public const string FolderSuffix = ".folder";

    /// <summary>
    /// Starts <see cref="RaiseAsync"/> in a job through the product's launcher, and writes the levels that child
    /// had once the launch had returned and what it said. The job is the product's, or one without the limit.
    /// </summary>
    /// <remarks>
    /// It goes to Normal first, so that a child at Low disk priority has it from the launcher and did not
    /// inherit it.
    /// </remarks>
    public static async Task<int> RaiseInAJobAsync(bool inTheProductsJob, string reportPath)
    {
        BecomeNormal();

        var said = reportPath + ".said";
        var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!, StringComparer.OrdinalIgnoreCase);

        using var job = inTheProductsJob ? JobObject.CreateKillOnCloseAtLowPriority(logger: null) : JobObject.CreateKillOnClose();
        using var child = await JobLauncher.Start(job, Environment.ProcessPath!, ["raise-priority", said], Path.GetDirectoryName(reportPath)!, environment);

        var started = Read(child.Id);

        await File.WriteAllTextAsync(said + ".go", "read");

        // Its end, and not the name of its report: a report that is there can still be held by the move that
        // put it there.
        while (!child.HasExited)
        {
            await Task.Delay(25);
        }

        return await ReportAsync(reportPath, $"started at {started}, {(File.Exists(said) ? await File.ReadAllTextAsync(said) : "and said nothing")}");
    }

    /// <summary>
    /// Waits for the file that says its level was read from outside, the report's path with <c>.go</c> behind
    /// it, then asks for higher classes one after the other and writes what it had after each.
    /// </summary>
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
    /// Lowers itself with the product's own call, from Normal and then from the lowest level there is, and
    /// writes what it had after each, inside a hand-over of the product's and after it.
    /// </summary>
    public static Task<int> LowerAsync(string reportPath)
    {
        BecomeNormal();
        _ = ProcessPriority.Lower();

        var fromNormal = $"from Normal {Own()} with a job at {ClassOfTheProductsJob()}, {InAHandOver()}";

        _ = AskForClass(Idle);
        SetOwnIo(0);
        _ = ProcessPriority.Lower();

        return ReportAsync(reportPath, $"{fromNormal}; from Idle {Own()} with a job at {ClassOfTheProductsJob()}, {InAHandOver()}");
    }

    /// <summary>
    /// Lowers itself later than its first moment, as a client's server does: a hand-over from Normal, then the
    /// lowering in the middle of another, and once more from the lowest levels in the middle of a third.
    /// Writes what it had at each point.
    /// </summary>
    public static Task<int> LowerLaterAsync(string reportPath)
    {
        BecomeNormal();

        var before = $"before {Own()}, {InAHandOver()}";
        var inTheMiddle = ProcessPriority.AtNormal(static () => $"{ProcessPriority.Lower()} {Own()}");
        var after = $"lowered in a hand-over {inTheMiddle} and {Own()} after it";

        _ = AskForClass(Idle);
        SetOwnIo(0);

        var again = ProcessPriority.AtNormal(static () => $"{ProcessPriority.Lower()} {Own()}");

        return ReportAsync(reportPath, $"{before}; {after}; again from Idle {again} and {Own()} after it");
    }

    /// <summary>What this process has while the product hands something on, and after it.</summary>
    private static string InAHandOver() => $"{ProcessPriority.AtNormal(Own)} in a hand-over and {Own()} after it";

    /// <summary>The class a job the product makes in this process holds its members at.</summary>
    private static string ClassOfTheProductsJob()
    {
        using var job = JobObject.CreateKillOnCloseAtLowPriority(logger: null);

        return NameOf(job.PriorityClass);
    }

    /// <summary>
    /// Lowers itself as every BrowserAI does and hands a program to the shell the way a person's start hands
    /// over the page's address. Writes its levels before and after.
    /// </summary>
    /// <remarks>
    /// Start it on a private desktop only, with a copy of this probe that has no console: the person's own
    /// terminal draws a console program whatever desktop it was started on.
    /// </remarks>
    public static async Task<int> HandOverAsync(string program, string reportPath)
    {
        // From Normal in both, as a person's start is, whatever this probe was started at.
        BecomeNormal();
        _ = ProcessPriority.Lower();

        var before = Own();

#pragma warning disable RS0030 // The one hand-over a probe makes: a copy of this probe, on a desktop nobody sees.
        var accepted = await ShellInterop.OnAShellThreadAsync(() => ShellInterop.HandOver("open", program), "the probe's hand-over");
#pragma warning restore RS0030

        return await ReportAsync(reportPath, $"before {before}, accepted {accepted}, after {Own()}");
    }

    /// <summary>
    /// Lowers itself as every BrowserAI does and hands an update to Velopack's updater through the product's own
    /// client, with a program of the suite's in the updater's place. Writes its levels before and after.
    /// </summary>
    /// <remarks>
    /// Velopack's own code makes the start. What it starts is a copy of this probe that writes its level and
    /// ends, so nothing is applied.
    /// </remarks>
    public static Task<int> HandOverAnUpdateAsync(string updater, string reportPath)
    {
        BecomeNormal();
        _ = ProcessPriority.Lower();

        var before = Own();
        var folder = Path.GetDirectoryName(updater)!;
        var asset = new VelopackAsset { PackageId = "BrowserAI.app.scratch", Version = SemanticVersion.Parse("9.9.9"), FileName = "none.nupkg" };

        new VelopackUpdateClient(UpdateFeed.Create("https://example.invalid/feed"), new TestVelopackLocator("BrowserAI.app.scratch", "1.0.0", folder, folder, folder, updater)).ApplyAndRestartAfterThisProcessExits(
            new UpdateCandidate { Version = "9.9.9", DeltaCount = 0, FullPackageSize = 0, PackId = "BrowserAI.app.scratch", Native = asset },
            []);

        return ReportAsync(reportPath, $"before {before}, after {Own()}");
    }

    private static async Task<int> ReportAsync(string reportPath, string text)
    {
        await File.WriteAllTextAsync(reportPath + ".part", text);
        File.Move(reportPath + ".part", reportPath);

        return 0;
    }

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
