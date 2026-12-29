// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using BrowserAI.Interop;
using W = Windows.Win32;

namespace BrowserAI.Tests;

/// <summary>
/// Every hand-written interop struct has the size and the field offsets that Windows' own metadata says
/// it should.
/// </summary>
/// <remarks>
/// <para>
/// A mis-shaped struct throws nothing and returns no error: Windows reads whatever is at the offset it
/// expects, and a field that slid four bytes gives a plausible wrong answer.
/// </para>
/// <para>
/// The reference is Microsoft's Win32 metadata, through <c>Microsoft.Windows.CsWin32</c>, which
/// generates a declaration for each name in <c>NativeMethods.txt</c>. It is a build-time measuring
/// instrument, and the product does not use it. CsWin32 refuses to generate <c>OVERLAPPED</c> (error
/// PInvoke003), so that struct is compared with the framework's <c>NativeOverlapped</c>.
/// </para>
/// <para>
/// The structs are private nested types and are reached by reflection, so that the test reads the
/// declarations the product marshals through, and not a copy that could drift. Access masks and share
/// modes are choices and not layout: nothing here sees them, and <c>ProcessLogTests</c> does.
/// </para>
/// </remarks>
internal sealed partial class InteropLayoutTests
{
    /// <summary>The hand-written structs, each with the type that nests it and its expected size.</summary>
    private static readonly (string Owner, string Nested, int Expected)[] Structs =
    [
        (nameof(JobLauncher), "StartupInfo", 104),
        (nameof(JobLauncher), "StartupInfoEx", 112),
        (nameof(JobLauncher), "ProcessInformation", 24),

        (nameof(JobObject), "IoCounters", 48),
        (nameof(JobObject), "JobObjectBasicLimitInformation", 64),
        (nameof(JobObject), "JobObjectExtendedLimitInformation", 144),
        (nameof(NativeFile), "Overlapped", 32),

        // It carries the descriptor a pipe is created with.
        (nameof(NamedPipes), "SecurityAttributes", 24),

        // The VARIANT the Task Scheduler's interfaces take by value.
        (nameof(TaskSchedulerInterop), "Variant", 24),

        // The OVERLAPPED a pending connect waits on, so that an idle pipe holds no thread.
        (nameof(NamedPipes), "Overlapped", 32),

        // The LASTINPUTINFO that GetLastInputInfo fills.
        (nameof(InputActivity), "LastInputInfo", 8),

        // The hidden window's class and the message its loop reads: WM_QUERYENDSESSION and WM_ENDSESSION at a
        // sign-out, and WM_CLOSE from the Task Scheduler's End.
        (nameof(SessionEndWindow), "WndClassEx", 80),
        (nameof(SessionEndWindow), "Msg", 48),

        // What one process uses, and what a session's job has used, its ended processes included.
        (nameof(ProcessUsage), "ProcessMemoryCountersEx2", 96),
        (nameof(JobObject), "JobObjectBasicAccountingInformation", 48),

        // The DEVMODEW that EnumDisplaySettingsW fills. The product declares three of its fields and the size.
        (nameof(MainMonitor), "DevMode", 220),

        // The WTSINFOW that WTSQuerySessionInformationW answers. The product declares the size and one field.
        (nameof(WindowsSession), "SessionInfo", 216),

        // Which program keeps a file open, as the Restart Manager names it.
        (nameof(RestartManager), "RmUniqueProcess", 12),
        (nameof(RestartManager), "RmProcessInfo", 668),

        // Whether a program's file is a link, and who started a process.
        (nameof(JobLauncher), "FileAttributeTagInfo", 8),
        (nameof(ProcessLiveness), "ProcessBasicInformation", 48),

        // Which file stands at a path.
        (nameof(FileIdentity), "ByHandleFileInformation", 52),
    ];

    /// <summary>The program, the page and the setup, and what both stand on.</summary>
    private static readonly Assembly[] ProductAssemblies =
    [
        typeof(InputActivity).Assembly,
        typeof(BrowserAI.Page.Start.PersonStart).Assembly,
        typeof(JobObject).Assembly,
    ];

    /// <summary>Resolves one of the product's private nested interop structs by name.</summary>
    private static Type Nested(string owner, string nested)
    {
        // Every product assembly is searched, because which binary holds a struct says nothing about its
        // layout.
        var ownerType = ProductAssemblies
            .Select(assembly => assembly.GetType($"BrowserAI.Interop.{owner}", throwOnError: false))
            .FirstOrDefault(found => found is not null)
            ?? throw new InvalidOperationException(
                $"No product assembly declares BrowserAI.Interop.{owner}, so the oracle cannot "
                + "check the structs it nests. Either the type was renamed, in which case update this "
                + "test, or it was deleted, in which case delete its rows.");

        return ownerType.GetNestedType(nested, BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(
                $"BrowserAI.Interop.{owner} has no nested type '{nested}'. The oracle "
                + "cannot check a struct it cannot find, so this is a failure rather "
                + "than a skip: either the struct was renamed or moved, in which case "
                + "update this test, or it was deleted, in which case delete its row.");
    }

    /// <summary>The reference can still see every struct it claims to check.</summary>
    /// <remarks>
    /// Without this a renamed or moved struct could leave a test that checks nothing and passes.
    /// </remarks>
    [Test]
    public async Task TheOracleReachesEveryStruct()
    {
        // Read from the source, so that a new struct without a row is red here.
        var declared = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            declared.AddRange(HandWrittenStruct().Matches(await RepositoryLayout.ReadCodeAsync(file)).Select(static match => match.Groups["name"].Value));
        }

        await Assert.That(string.Join(", ", declared.Order(StringComparer.Ordinal)))
            .IsEqualTo(string.Join(", ", Structs.Select(static row => row.Nested).Order(StringComparer.Ordinal)));

        foreach (var (owner, nested, _) in Structs)
        {
            await Assert.That(Nested(owner, nested)).IsNotNull();
        }
    }

    /// <summary>A struct with a layout of its own, as the product's source declares it.</summary>
    [GeneratedRegex(@"\[StructLayout\([^\]]*\)\]\s*(?:(?:private|internal|public|readonly|unsafe)\s+)*struct\s+(?<name>\w+)")]
    private static partial Regex HandWrittenStruct();

    /// <summary>Both buffers handed to <c>CreateProcessW</c> are NUL-terminated and never empty.</summary>
    /// <remarks>
    /// An empty environment block reaches Windows as null, which means that the child inherits this
    /// process's environment: the opposite of what an empty environment asks for, and no error says so.
    /// </remarks>
    [Test]
    public async Task TheTwoBuffersHandedToCreateProcessAreTerminatedAndNeverEmpty()
    {
        var commandLine = JobLauncher.BuildCommandLine(@"C:\Program Files\node\node.exe", ["--a b", string.Empty, "\"q\""]);

        await Assert.That(commandLine.Length).IsGreaterThan(0);
        await Assert.That(commandLine[^1]).IsEqualTo('\0');

        // Exactly one NUL, at the end: one inside would cut the command line where CommandLineToArgvW reads
        // it.
        await Assert.That(commandLine.Count(character => character is '\0')).IsEqualTo(1);

        var populated = JobLauncher.BuildEnvironmentBlock(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PATH"] = @"C:\Windows",
            ["BROWSERAI"] = "1",
        });

        await Assert.That(populated.Length).IsGreaterThan(0);
        await Assert.That(populated[^1]).IsEqualTo('\0');
        await Assert.That(populated[^2]).IsEqualTo('\0');

        // Sorted case-insensitively, which is what Windows expects to find.
        await Assert.That(new string(populated)).StartsWith("BROWSERAI=1\0PATH=", StringComparison.Ordinal);

        // An explicitly empty environment must still be a block, or the child inherits this process's own.
        var empty = JobLauncher.BuildEnvironmentBlock(new Dictionary<string, string>(StringComparer.Ordinal));

        await Assert.That(empty.Length).IsEqualTo(1);
        await Assert.That(empty[0]).IsEqualTo('\0');
    }

    /// <summary>Each hand-written struct is exactly the size Microsoft's metadata says.</summary>
    /// <remarks>
    /// The sizes are also written out as literals, so that a generated type that changed does not pass for
    /// Windows' own.
    /// </remarks>
    [Test]
    public async Task EveryStructHasTheSizeWindowsSaysItHas()
    {
        foreach (var (owner, nested, expected) in Structs)
        {
            var hand = Marshal.SizeOf(Nested(owner, nested));
            var metadata = SizeOfMetadata(nested);

            // The name is in the message, because a bare "48 is not 64" does not say which struct moved.
            await Assert.That((nested, hand)).IsEqualTo((nested, expected));
            await Assert.That((nested, hand)).IsEqualTo((nested, metadata));
        }
    }

    /// <summary>The sizes above are Windows' own, and not numbers this repository chose.</summary>
    [Test]
    public async Task TheExpectedSizesAreMicrosoftsOwn()
    {
        await Assert.That(SizeOfMetadata("StartupInfo")).IsEqualTo(104);
        await Assert.That(SizeOfMetadata("StartupInfoEx")).IsEqualTo(112);
        await Assert.That(SizeOfMetadata("ProcessInformation")).IsEqualTo(24);
        await Assert.That(SizeOfMetadata("SecurityAttributes")).IsEqualTo(24);
        await Assert.That(SizeOfMetadata("IoCounters")).IsEqualTo(48);
        await Assert.That(SizeOfMetadata("JobObjectBasicLimitInformation")).IsEqualTo(64);
        await Assert.That(SizeOfMetadata("JobObjectExtendedLimitInformation")).IsEqualTo(144);
        await Assert.That(SizeOfMetadata("Overlapped")).IsEqualTo(32);
        await Assert.That(SizeOfMetadata("Variant")).IsEqualTo(24);
        await Assert.That(SizeOfMetadata("LastInputInfo")).IsEqualTo(8);
        await Assert.That(SizeOfMetadata("WndClassEx")).IsEqualTo(80);
        await Assert.That(SizeOfMetadata("Msg")).IsEqualTo(48);
        await Assert.That(SizeOfMetadata("ProcessMemoryCountersEx2")).IsEqualTo(96);
        await Assert.That(SizeOfMetadata("JobObjectBasicAccountingInformation")).IsEqualTo(48);
        await Assert.That(SizeOfMetadata("DevMode")).IsEqualTo(220);
        await Assert.That(SizeOfMetadata("SessionInfo")).IsEqualTo(216);

        // The sign-in is the fourth of five times at the end of WTSINFOW. The one behind it is the time now, which
        // would make every sign-in another one.
        await Assert.That((int)Marshal.OffsetOf(Nested(nameof(WindowsSession), "SessionInfo"), "LogonTime")).IsEqualTo(200);
        await Assert.That((int)Marshal.OffsetOf<W.System.RemoteDesktop.WTSINFOW>("LogonTime")).IsEqualTo(200);

        await Assert.That(SizeOfMetadata("RmUniqueProcess")).IsEqualTo(12);
        await Assert.That(SizeOfMetadata("RmProcessInfo")).IsEqualTo(668);
        await Assert.That(SizeOfMetadata("FileAttributeTagInfo")).IsEqualTo(8);
        await Assert.That(SizeOfMetadata("ProcessBasicInformation")).IsEqualTo(48);
        await Assert.That(SizeOfMetadata("ByHandleFileInformation")).IsEqualTo(52);

        // The three fields that tell one file from another.
        foreach (var (field, name) in ((string, string)[])[("VolumeSerialNumber", "dwVolumeSerialNumber"), ("FileIndexHigh", "nFileIndexHigh"), ("FileIndexLow", "nFileIndexLow")])
        {
            await Assert.That((name, (int)Marshal.OffsetOf(Nested(nameof(FileIdentity), "ByHandleFileInformation"), field)))
                .IsEqualTo((name, (int)Marshal.OffsetOf<W.Storage.FileSystem.BY_HANDLE_FILE_INFORMATION>(name)));
        }

        // The name a person reads for the program that keeps a file open, and the parent whose end BrowserAI
        // follows.
        await Assert.That((int)Marshal.OffsetOf(Nested(nameof(RestartManager), "RmProcessInfo"), "AppName")).IsEqualTo(12);
        await Assert.That((int)Marshal.OffsetOf<W.System.RestartManager.RM_PROCESS_INFO>("strAppName")).IsEqualTo(12);
        await Assert.That((int)Marshal.OffsetOf(Nested(nameof(ProcessLiveness), "ProcessBasicInformation"), "InheritedFromUniqueProcessId")).IsEqualTo(40);
        await Assert.That((int)Marshal.OffsetOf<W.System.Threading.PROCESS_BASIC_INFORMATION>("InheritedFromUniqueProcessId")).IsEqualTo(40);

        // DEVMODEW's own size, which Windows refuses the call without, and the two fields read
        // from it. The metadata nests its first union, so the fields are found by name alone.
        foreach (var (field, name) in ((string, string)[])[("Size", "dmSize"), ("Width", "dmPelsWidth"), ("Height", "dmPelsHeight")])
        {
            await Assert.That((name, (int)Marshal.OffsetOf(Nested(nameof(MainMonitor), "DevMode"), field)))
                .IsEqualTo((name, (int)Marshal.OffsetOf<W.Graphics.Gdi.DEVMODEW>(name)));
        }

        // The two fields the page reads from PROCESS_MEMORY_COUNTERS_EX2 are its last two, after
        // ten SIZE_Ts, so a field that slid would read the commit charge as the private working
        // set; and the job's two totals are its first two.
        var counters = Nested(nameof(ProcessUsage), "ProcessMemoryCountersEx2");

        await Assert.That((int)Marshal.OffsetOf(counters, "WorkingSetSize")).IsEqualTo(16);
        await Assert.That((int)Marshal.OffsetOf(counters, "PrivateWorkingSetSize")).IsEqualTo(80);
        await Assert.That((int)Marshal.OffsetOf(counters, "SharedCommitUsage")).IsEqualTo(88);
        await Assert.That((int)Marshal.OffsetOf<W.System.ProcessStatus.PROCESS_MEMORY_COUNTERS_EX2>("WorkingSetSize")).IsEqualTo(16);
        await Assert.That((int)Marshal.OffsetOf<W.System.ProcessStatus.PROCESS_MEMORY_COUNTERS_EX2>("PrivateWorkingSetSize")).IsEqualTo(80);
        await Assert.That((int)Marshal.OffsetOf<W.System.ProcessStatus.PROCESS_MEMORY_COUNTERS_EX2>("SharedCommitUsage")).IsEqualTo(88);

        var accounting = Nested(nameof(JobObject), "JobObjectBasicAccountingInformation");

        await Assert.That((int)Marshal.OffsetOf(accounting, "TotalKernelTime")).IsEqualTo(8);
        await Assert.That((int)Marshal.OffsetOf<W.System.JobObjects.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>("TotalKernelTime")).IsEqualTo(8);

        // The window procedure's address is the third field of WNDCLASSEXW on both
        // sides, after the size and the style.
        await Assert.That((int)Marshal.OffsetOf(Nested(nameof(SessionEndWindow), "WndClassEx"), "WindowProcedure")).IsEqualTo(8);
        await Assert.That((int)Marshal.OffsetOf<W.UI.WindowsAndMessaging.WNDCLASSEXW>("lpfnWndProc")).IsEqualTo(8);

        // VARIANT's value begins after the type and three reserved words.
        await Assert.That((int)Marshal.OffsetOf(Nested(nameof(TaskSchedulerInterop), "Variant"), "Value")).IsEqualTo(8);

        // LASTINPUTINFO's tick follows its size, on both sides. It is the one field the visible-input check
        // reads, and a tick read from the wrong four bytes is a person's input never seen, or seen on every
        // check.
        await Assert.That((int)Marshal.OffsetOf(Nested(nameof(InputActivity), "LastInputInfo"), "Time")).IsEqualTo(4);
        await Assert.That((int)Marshal.OffsetOf<W.UI.Input.KeyboardAndMouse.LASTINPUTINFO>("dwTime")).IsEqualTo(4);
    }

    /// <summary>
    /// Every hand-written Task Scheduler interface has Microsoft's GUID, begins after <c>IDispatch</c>'s
    /// four slots, and declares its methods in Microsoft's order with Microsoft's arity, as far as it
    /// declares them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A vtable slot is a position, and a wrong one runs the wrong function without an error. CsWin32
    /// generates the same four interfaces from Microsoft's metadata, and their methods are read here in
    /// declaration order.
    /// </para>
    /// <para>
    /// A property read is <c>get_X</c> in the metadata and <c>GetX</c> in the product, and a property write
    /// <c>set_X</c> and <c>PutX</c>. The arity is the native one: the parameters, plus the return value
    /// where there is one.
    /// </para>
    /// </remarks>
    [Test]
    public async Task EveryHandWrittenComInterfaceDeclaresWindowsSlotsInWindowsOrder()
    {
        (Type Hand, Type Metadata)[] interfaces =
        [
            (typeof(ITaskService), typeof(W.System.TaskScheduler.ITaskService)),
            (typeof(ITaskFolder), typeof(W.System.TaskScheduler.ITaskFolder)),
            (typeof(IRegisteredTask), typeof(W.System.TaskScheduler.IRegisteredTask)),
            (typeof(IRunningTask), typeof(W.System.TaskScheduler.IRunningTask)),
        ];

        foreach (var (hand, metadata) in interfaces)
        {
            await Assert.That(hand.GUID).IsEqualTo(metadata.GUID);

            // The product derives from the four-slot base, and the metadata's interface is dual or dispatch.
            await Assert.That(hand.GetInterfaces()).Contains(typeof(IDispatchSlots));
            await Assert.That(metadata.GetCustomAttribute<InterfaceTypeAttribute>()!.Value)
                .IsNotEqualTo(ComInterfaceType.InterfaceIsIUnknown);

            // The generator declares the base's four again in each derived interface, after the interface's own.
            // They are the base's slots, so they are left out.
            var handSlots = Declared(hand)
                .Where(method => typeof(IDispatchSlots).GetMethod(method.Name) is null)
                .Select(method => (Slot(method.Name), Arity(method)))
                .ToList();
            var metadataSlots = Declared(metadata).Select(method => (Slot(method.Name), Arity(method))).ToList();

            await Assert.That(handSlots.Count).IsGreaterThan(0);
            await Assert.That(handSlots.Count).IsLessThanOrEqualTo(metadataSlots.Count);
            await Assert.That(string.Join(", ", handSlots)).IsEqualTo(string.Join(", ", metadataSlots.Take(handSlots.Count)));
        }

        await Assert.That(typeof(IDispatchSlots).GetMethods().Length).IsEqualTo(4);
    }

    /// <summary>An interface's own methods, in the order its metadata lists them.</summary>
    private static IEnumerable<MethodInfo> Declared(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).OrderBy(method => method.MetadataToken);

    /// <summary>A method's name in the COM convention both sides are compared in.</summary>
    private static string Slot(string name) =>
        name.StartsWith("get_", StringComparison.Ordinal) ? "Get" + name[4..]
        : name.StartsWith("set_", StringComparison.Ordinal) ? "Put" + name[4..]
        : name;

    /// <summary>How many parameters the native slot takes, return value included.</summary>
    private static int Arity(MethodInfo method) =>
        method.GetParameters().Length + (method.ReturnType == typeof(void) ? 0 : 1);

    /// <summary>The fields the kernel reads sit at the same offsets in both definitions.</summary>
    /// <remarks>
    /// Two definitions can agree on 64 bytes and disagree on where <c>Affinity</c> starts, because the
    /// struct mixes <c>uint</c> and <c>nuint</c>. <c>LimitFlags</c> is where <c>KILL_ON_JOB_CLOSE</c> goes:
    /// at a wrong offset the containment is never asked for, and nothing says so.
    /// </remarks>
    [Test]
    public async Task TheFieldsThatCarryPaddingSitWhereWindowsPutsThem()
    {
        var basic = Nested(nameof(JobObject), "JobObjectBasicLimitInformation");

        await Assert.That((int)Marshal.OffsetOf(basic, "Affinity")).IsEqualTo(48);
        await Assert.That((int)Marshal.OffsetOf(basic, "LimitFlags")).IsEqualTo(16);

        // Microsoft agrees, on both.
        await Assert.That((int)Marshal.OffsetOf<W.System.JobObjects.JOBOBJECT_BASIC_LIMIT_INFORMATION>("Affinity"))
            .IsEqualTo(48);
        await Assert.That((int)Marshal.OffsetOf<W.System.JobObjects.JOBOBJECT_BASIC_LIMIT_INFORMATION>("LimitFlags"))
            .IsEqualTo(16);

        // The extended struct nests the basic one first, so its own tail moves if anything above slides.
        var extended = Nested(nameof(JobObject), "JobObjectExtendedLimitInformation");

        await Assert.That((int)Marshal.OffsetOf(extended, "IoInfo")).IsEqualTo(64);
        await Assert.That((int)Marshal.OffsetOf<W.System.JobObjects.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>("IoInfo"))
            .IsEqualTo(64);

        // OVERLAPPED: `Offset` is the only field BrowserAI writes into it, and the process log's write gate
        // between processes is taken on that offset. A field that slid would put the lock on another byte, and
        // two BrowserAIs that lock different bytes exclude nobody, without an error.
        var overlapped = Nested(nameof(NativeFile), "Overlapped");

        await Assert.That((int)Marshal.OffsetOf(overlapped, "Offset")).IsEqualTo(16);
        await Assert.That((int)Marshal.OffsetOf(overlapped, "OffsetHigh")).IsEqualTo(20);
        await Assert.That((int)Marshal.OffsetOf(overlapped, "EventHandle")).IsEqualTo(24);

        // Microsoft agrees, field for field.
        await Assert.That((int)Marshal.OffsetOf<System.Threading.NativeOverlapped>("OffsetLow")).IsEqualTo(16);
        await Assert.That((int)Marshal.OffsetOf<System.Threading.NativeOverlapped>("OffsetHigh")).IsEqualTo(20);
        await Assert.That((int)Marshal.OffsetOf<System.Threading.NativeOverlapped>("EventHandle")).IsEqualTo(24);

        // The pipe's own. BrowserAI writes only the event that a pending connect signals, and an event read
        // from the wrong eight bytes is a wait that never wakes.
        var connect = Nested(nameof(NamedPipes), "Overlapped");

        await Assert.That((int)Marshal.OffsetOf(connect, "EventHandle")).IsEqualTo(24);
    }

    /// <summary>The generated size of a struct, by the name this test uses.</summary>
    private static unsafe int SizeOfMetadata(string nested) => nested switch
    {
        "StartupInfo" => sizeof(W.System.Threading.STARTUPINFOW),
        "StartupInfoEx" => sizeof(W.System.Threading.STARTUPINFOEXW),
        "ProcessInformation" => sizeof(W.System.Threading.PROCESS_INFORMATION),
        "SecurityAttributes" => sizeof(W.Security.SECURITY_ATTRIBUTES),
        "IoCounters" => sizeof(W.System.Threading.IO_COUNTERS),
        "JobObjectBasicLimitInformation" => sizeof(W.System.JobObjects.JOBOBJECT_BASIC_LIMIT_INFORMATION),
        "JobObjectExtendedLimitInformation" => sizeof(W.System.JobObjects.JOBOBJECT_EXTENDED_LIMIT_INFORMATION),

        // The framework's type, because CsWin32 refuses to generate OVERLAPPED.
        "Overlapped" => sizeof(System.Threading.NativeOverlapped),

        // The framework's type, because CsWin32 does not emit VARIANT in COM interface mode.
        "Variant" => sizeof(System.Runtime.InteropServices.Marshalling.ComVariant),
        "LastInputInfo" => sizeof(W.UI.Input.KeyboardAndMouse.LASTINPUTINFO),
        "WndClassEx" => Marshal.SizeOf<W.UI.WindowsAndMessaging.WNDCLASSEXW>(),
        "Msg" => sizeof(W.UI.WindowsAndMessaging.MSG),
        "ProcessMemoryCountersEx2" => sizeof(W.System.ProcessStatus.PROCESS_MEMORY_COUNTERS_EX2),
        "JobObjectBasicAccountingInformation" => sizeof(W.System.JobObjects.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION),
        "DevMode" => sizeof(W.Graphics.Gdi.DEVMODEW),
        "SessionInfo" => sizeof(W.System.RemoteDesktop.WTSINFOW),
        "RmUniqueProcess" => sizeof(W.System.RestartManager.RM_UNIQUE_PROCESS),
        "RmProcessInfo" => sizeof(W.System.RestartManager.RM_PROCESS_INFO),
        "FileAttributeTagInfo" => sizeof(W.Storage.FileSystem.FILE_ATTRIBUTE_TAG_INFO),
        "ProcessBasicInformation" => sizeof(W.System.Threading.PROCESS_BASIC_INFORMATION),
        "ByHandleFileInformation" => sizeof(W.Storage.FileSystem.BY_HANDLE_FILE_INFORMATION),
        _ => throw new ArgumentOutOfRangeException(nameof(nested), nested, "Not one of the hand-written structs."),
    };
}
