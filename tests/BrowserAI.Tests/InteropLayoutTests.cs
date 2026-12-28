// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Reflection;
using System.Runtime.InteropServices;
using BrowserAI.Interop;
using W = Windows.Win32;

namespace BrowserAI.Tests;

/// <summary>
/// Every hand-written interop struct has the size and the field offsets that
/// Windows' own metadata says it should.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is the one failure in this repository that cannot present as an
/// error.</b> A wrong access mask or a mis-shaped struct does not throw and does
/// not return a failure code: <c>SetInformationJobObject</c> reads whatever is at
/// the offset it expects, and a field that has slid four bytes yields a
/// <i>plausible wrong answer</i>. Everything else here is checked by driving a
/// real browser and asserting on the outcome; a layout defect can survive that,
/// because the outcome is only wrong in the cases nobody ran.
/// </para>
/// <para>
/// <b>The oracle is Microsoft's own Win32 metadata</b>, reached through
/// <c>Microsoft.Windows.CsWin32</c>, which generates a C# declaration for each
/// name in <c>NativeMethods.txt</c>. The reference is
/// <c>PrivateAssets="all"</c> and build-time only, exactly like MinVer: nothing
/// ships, ILC never sees it, and <c>NoticesTests</c> holds that it acquires no
/// redistribution obligation. <b>BrowserAI has not adopted CsWin32 for its
/// interop</b> and the reasoning is in <c>TODO.md</c>; it is here as a measuring
/// instrument, not as a supplier.
/// </para>
/// <para>
/// <b>What this does NOT catch, and nothing here should be read as claiming it
/// does: access masks and share modes.</b> Whether the process log grants delete
/// sharing, and whether its handle carries enough access for <c>LockFileEx</c> to
/// accept it, are semantic choices, not layout facts, and no size or offset
/// assertion can see either. <c>ProcessLogTests</c> covers them, by failing the
/// way each defect presented:
/// <c>ConcurrentProcessesDoNotLoseEachOthersRecords</c> for the
/// [70 lost records in 200](../../internals/kb/windows/processes.md#files-durable-writes-and-deletes)
/// that made <c>FileMode.Append</c> unusable here, and
/// <c>TheCentralLogCannotBeUnlinkedWhileAWriterHoldsIt</c> for the share mode.
/// <i>Corrected 2026-08-24 (previously this named <c>FILE_APPEND_DATA</c> without
/// <c>FILE_WRITE_DATA</c> as the uncheckable choice): that mask is gone. The
/// atomicity it bought was per <c>WriteFile</c> call and the completion loop
/// above it voided the guarantee, so the machinery was deleted, not
/// repaired.</i>
/// </para>
/// <para>
/// ⚠️ <b>One of the eight structs has a different oracle, and it is named here so
/// that the difference is not mistaken for an oversight.</b>
/// <c>NativeFile.Overlapped</c> is compared against
/// <see cref="System.Threading.NativeOverlapped"/> and not against
/// [`NativeMethods.txt`](NativeMethods.txt), because CsWin32 refuses to generate
/// <c>OVERLAPPED</c> at all -- <c>error PInvoke003: This API will not be
/// generated. Use System.Threading.NativeOverlapped instead</c>, measured
/// 2026-08-24. It is still Microsoft's own definition and still a definition this
/// repository did not write; it simply arrives from the framework instead of from
/// the metadata. The <b>literal</b> tiebreaker below applies to it exactly as it
/// does to the other seven. <i>Added 2026-10-03:</i> <c>NamedPipes.Overlapped</c>,
/// the session host's pending connect, has the same oracle for the same reason.
/// </para>
/// <para>
/// <b>The structs are reached by reflection because they are <c>private</c>
/// nested types</b>, and that is deliberate, not a workaround. An oracle
/// that compared a <i>copy</i> of each struct would assert that the copy matches
/// Windows and say nothing at all about the declarations the product actually
/// marshals through -- the two would be free to drift, which is precisely the
/// defect being guarded against. Widening the real ones to <c>internal</c> to
/// make them nameable would change the product to suit the test. So the test
/// reads the shipped types themselves, and <see cref="TheOracleReachesEveryStruct"/>
/// fails if any of them is ever renamed or moved out from under it.
/// </para>
/// </remarks>
internal sealed class InteropLayoutTests
{
    /// <summary>
    /// The hand-written structs, each named by the type that nests it. Every
    /// row is asserted by <see cref="EveryStructHasTheSizeWindowsSaysItHas"/>.
    /// </summary>
    private static readonly (string Owner, string Nested, int Expected)[] Structs =
    [
        (nameof(JobLauncher), "StartupInfo", 104),
        (nameof(JobLauncher), "StartupInfoEx", 112),
        (nameof(JobLauncher), "ProcessInformation", 24),

        // JobLauncher's SecurityAttributes went on 2026-10-11 with CreatePipe, when a
        // child's pipes became NamedPipes.CreateChildPipe's (the maintainer's decision 54);
        // the one that row checked is the NamedPipes row below.
        (nameof(JobObject), "IoCounters", 48),
        (nameof(JobObject), "JobObjectBasicLimitInformation", 64),
        (nameof(JobObject), "JobObjectExtendedLimitInformation", 144),
        (nameof(NativeFile), "Overlapped", 32),

        // Added 2026-09-24 with the server pipe: the descriptor the pipe is
        // created with rides in the first, and the current user's SID is read
        // out of the second.
        (nameof(NamedPipes), "SecurityAttributes", 24),
        (nameof(NamedPipes), "TokenUser", 16),

        // Added 2026-09-25 with the per-user logon task (Q282 a): the VARIANT the
        // Task Scheduler's interfaces take by value.
        (nameof(TaskSchedulerInterop), "Variant", 24),

        // Added 2026-10-03 with the session host's pipe (Q366 b): the OVERLAPPED
        // its pending connect waits on, so an idle pipe holds no thread.
        (nameof(NamedPipes), "Overlapped", 32),

        // Added 2026-10-08 with the visible-input check (F4 a): the LASTINPUTINFO
        // GetLastInputInfo fills, the first hand-written struct in the server's
        // own assembly since JobObject moved to BrowserAI.Core.
        (nameof(InputActivity), "LastInputInfo", 8),

        // Added 2026-10-08 with the background's hidden window (S a): the class it
        // registers and the message its loop reads, for WM_QUERYENDSESSION and
        // WM_ENDSESSION at a sign-out and WM_CLOSE from the Task Scheduler's End.
        (nameof(SessionEndWindow), "WndClassEx", 80),
        (nameof(SessionEndWindow), "Msg", 48),

        // Added 2026-10-12 with the page's CPU and memory (59 b): what one process uses, and
        // what a session's job has used, its ended processes included.
        (nameof(ProcessUsage), "ProcessMemoryCountersEx2", 96),
        (nameof(JobObject), "JobObjectBasicAccountingInformation", 48),

        // Added 2026-12-28 with the person's monitor (253 a): the DEVMODEW
        // EnumDisplaySettingsW fills, of which the product declares three fields and the size.
        (nameof(MainMonitor), "DevMode", 220),
    ];

    /// <summary>
    /// Resolves one of the product's private nested interop structs by name.
    /// </summary>
    private static Type Nested(string owner, string nested)
    {
        // ⚠️ TWO ASSEMBLIES SINCE 2026-09-15, and the search is over both. The
        // library split put NativeFile in BrowserAI.Core and left JobObject and
        // JobLauncher in the server, so a resolve rooted in one assembly threw
        // TypeLoadException for the other. The failure below names the member
        // and not the assembly on purpose: which binary a struct is compiled
        // into is not a property this oracle is about, and pinning it here would
        // turn the next move into a red for a reason that has nothing to do
        // with Windows' layout.
        //
        // ⚠️ CORRECTED 2026-10-08 (previously only the two lookups below the
        // first, described above as the server's and the library's). JobObject
        // moved to BrowserAI.Core on 2026-10-03, so both of them searched the
        // library and a struct nested in a server type was unreachable; the
        // visible-input check's LASTINPUTINFO was the first to need one, and the
        // oracle threw for it until the server's own assembly was searched too.
        var ownerType =
            typeof(InputActivity).Assembly.GetType($"BrowserAI.Interop.{owner}", throwOnError: false)
            ?? typeof(JobObject).Assembly.GetType($"BrowserAI.Interop.{owner}", throwOnError: false)
            ?? typeof(NativeFile).Assembly.GetType($"BrowserAI.Interop.{owner}", throwOnError: false)
            ?? throw new InvalidOperationException(
                $"Neither product assembly declares BrowserAI.Interop.{owner}, so the oracle cannot "
                + "check the structs it nests. Either the type was renamed, in which case update this "
                + "test, or it was deleted, in which case delete its rows.");

        return ownerType.GetNestedType(nested, BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(
                $"BrowserAI.Interop.{owner} has no nested type '{nested}'. The oracle "
                + "cannot check a struct it cannot find, so this is a failure rather "
                + "than a skip: either the struct was renamed or moved, in which case "
                + "update this test, or it was deleted, in which case delete its row.");
    }

    /// <summary>
    /// The oracle can still see every struct it claims to check.
    /// </summary>
    /// <remarks>
    /// Guards the one way this whole file can go quietly useless: a rename or a
    /// move would make <see cref="Nested"/> return <c>null</c>, and a test that
    /// silently checked nothing would still be green. It is the same shape as
    /// the coverage assertion in <c>NeverByImageNameTests</c>.
    /// </remarks>
    [Test]
    public async Task TheOracleReachesEveryStruct()
    {
        // ⚠️ Corrected 2026-09-24 to 10 (previously 8): NamedPipes brought a
        // second SECURITY_ATTRIBUTES and a TOKEN_USER with the server pipe.
        // Corrected 2026-09-25 to 11 (previously 10): the Task Scheduler's VARIANT.
        // Corrected 2026-10-03 to 12 (previously 11): the session host's pipe
        // brought a second OVERLAPPED.
        // Corrected 2026-10-08 to 13 (previously 12): the visible-input check's
        // LASTINPUTINFO.
        // Corrected 2026-10-08 to 15 (previously 13): the background's hidden
        // window brought WNDCLASSEXW and MSG.
        // Corrected 2026-10-11 to 14 (previously 15): JobLauncher's
        // SECURITY_ATTRIBUTES went with CreatePipe, the maintainer's decision 54.
        // Corrected 2026-10-12 to 16 (previously 14): the page's CPU and memory brought
        // PROCESS_MEMORY_COUNTERS_EX2 and JOBOBJECT_BASIC_ACCOUNTING_INFORMATION.
        // Corrected 2026-12-28 to 17 (previously 16): the person's monitor brought DEVMODEW.
        await Assert.That(Structs.Length).IsEqualTo(17);

        foreach (var (owner, nested, _) in Structs)
        {
            await Assert.That(Nested(owner, nested)).IsNotNull();
        }
    }

    /// <summary>
    /// Both buffers handed to <c>CreateProcessW</c> are NUL-terminated and
    /// never empty -- the two invariants the span declaration rests on and the
    /// <c>ref char</c> one silently assumed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The oracle cannot check this and deliberately never will.</b>
    /// [`NativeMethods.txt`](NativeMethods.txt) admits structs only, because a
    /// generated P/Invoke would be a second way to call Windows sitting in the
    /// test assembly. So the signature is compared against Microsoft's by
    /// reading, and what is asserted here is the thing a weaker signature made
    /// invisible: the length the parameter no longer carries.
    /// </para>
    /// <para>
    /// <b>The empty case is the one that matters, and the two buffers fail it
    /// differently.</b> An empty command line would have thrown
    /// <see cref="IndexOutOfRangeException"/> at <c>ref commandLine[0]</c>; an
    /// empty environment block reaches Windows as <see langword="null"/>, which
    /// means <i>inherit the parent's environment</i> -- the exact opposite of what
    /// an explicitly empty environment asks for, and a silent one.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheTwoBuffersHandedToCreateProcessAreTerminatedAndNeverEmpty()
    {
        var commandLine = JobLauncher.BuildCommandLine(@"C:\Program Files\node\node.exe", ["--a b", string.Empty, "\"q\""]);

        await Assert.That(commandLine.Length).IsGreaterThan(0);
        await Assert.That(commandLine[^1]).IsEqualTo('\0');

        // Exactly one NUL, at the end: an interior one would truncate the
        // command line where CommandLineToArgvW reads it.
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

        // ⚠️ The one that would reach Windows as null. An explicitly empty
        // environment must still be a block, or the child silently inherits
        // this process's own.
        var empty = JobLauncher.BuildEnvironmentBlock(new Dictionary<string, string>(StringComparer.Ordinal));

        await Assert.That(empty.Length).IsEqualTo(1);
        await Assert.That(empty[0]).IsEqualTo('\0');
    }

    /// <summary>
    /// Each hand-written struct is exactly the size Microsoft's metadata says.
    /// </summary>
    /// <remarks>
    /// The expected values are written out as literals as well as compared
    /// against the generated types. That is not redundancy: if a future CsWin32
    /// ever generated a <i>different</i> shape, comparing only the two would
    /// move both sides at once and report agreement. The literal is the
    /// tiebreaker, and it is the number this repository measured on 2026-08-17.
    /// </remarks>
    [Test]
    public async Task EveryStructHasTheSizeWindowsSaysItHas()
    {
        foreach (var (owner, nested, expected) in Structs)
        {
            var hand = Marshal.SizeOf(Nested(owner, nested));
            var metadata = SizeOfMetadata(nested);

            // Named in the message because a bare "48 is not 64" says nothing
            // about which of seven structs moved.
            await Assert.That((nested, hand)).IsEqualTo((nested, expected));
            await Assert.That((nested, hand)).IsEqualTo((nested, metadata));
        }
    }

    /// <summary>
    /// The sizes above are Windows' own, not a number this repository chose.
    /// </summary>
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
        await Assert.That(SizeOfMetadata("TokenUser")).IsEqualTo(16);
        await Assert.That(SizeOfMetadata("Variant")).IsEqualTo(24);
        await Assert.That(SizeOfMetadata("LastInputInfo")).IsEqualTo(8);
        await Assert.That(SizeOfMetadata("WndClassEx")).IsEqualTo(80);
        await Assert.That(SizeOfMetadata("Msg")).IsEqualTo(48);
        await Assert.That(SizeOfMetadata("ProcessMemoryCountersEx2")).IsEqualTo(96);
        await Assert.That(SizeOfMetadata("JobObjectBasicAccountingInformation")).IsEqualTo(48);
        await Assert.That(SizeOfMetadata("DevMode")).IsEqualTo(220);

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

        // LASTINPUTINFO's tick follows its size, on both sides. It is the one field
        // the visible-input check reads, and a tick read from the wrong four bytes
        // is a person's input never seen, or seen on every check.
        await Assert.That((int)Marshal.OffsetOf(Nested(nameof(InputActivity), "LastInputInfo"), "Time")).IsEqualTo(4);
        await Assert.That((int)Marshal.OffsetOf<W.UI.Input.KeyboardAndMouse.LASTINPUTINFO>("dwTime")).IsEqualTo(4);
    }

    /// <summary>
    /// Every hand-written Task Scheduler interface has Microsoft's GUID, begins
    /// after <c>IDispatch</c>'s four slots, and declares its methods in Microsoft's
    /// order with Microsoft's arity, as far as it declares them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A vtable slot is a position, and a wrong one runs the wrong function with
    /// no diagnostic</b>, which is the reason the shell's folder picker was kept off
    /// COM in 2026-09 (<c>ShellInterop</c>'s remarks). The Task Scheduler's four
    /// interfaces are declared through <c>[GeneratedComInterface]</c> since
    /// 2026-09-25 (Q282 a), and this is what stands between a slot and its function:
    /// CsWin32 generates the same four from Microsoft's metadata into this assembly,
    /// and their methods are read here in declaration order.
    /// </para>
    /// <para>
    /// <b>Names are compared through the COM convention</b>: a property read is
    /// <c>get_X</c> in the metadata and <c>GetX</c> in the product, a property write
    /// <c>set_X</c> and <c>PutX</c>. <b>Arity is the native one</b>: the parameters,
    /// plus the return value where a method or a property read returns one.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

            // After IDispatch: the product derives from the four-slot base, and the
            // metadata's interface is dual or dispatch.
            await Assert.That(hand.GetInterfaces()).Contains(typeof(IDispatchSlots));
            await Assert.That(metadata.GetCustomAttribute<InterfaceTypeAttribute>()!.Value)
                .IsNotEqualTo(ComInterfaceType.InterfaceIsIUnknown);

            // The generator re-declares the base's four in each derived interface,
            // after the interface's own; they are the base's slots and not these.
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

    /// <summary>
    /// <c>Affinity</c> sits at the same offset in both definitions.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A size check alone is not enough, and this field is why.</b>
    /// <c>JOBOBJECT_BASIC_LIMIT_INFORMATION</c> mixes <c>uint</c> and
    /// <c>nuint</c>, so on x64 its fields sit at offsets that padding alone
    /// would not produce. Two definitions can agree on 64 bytes and disagree on
    /// where <c>Affinity</c> starts, and the kernel reads the offset.
    /// </para>
    /// <para>
    /// <c>LimitFlags</c> is checked for the same reason from the other end: it
    /// is the field <c>JobObject</c> writes <c>KILL_ON_JOB_CLOSE</c> into, and
    /// a wrong offset there is the containment guarantee silently not being
    /// requested.
    /// </para>
    /// </remarks>
    [Test]
    public async Task TheFieldsThatCarryPaddingSitWhereWindowsPutsThem()
    {
        var basic = Nested(nameof(JobObject), "JobObjectBasicLimitInformation");

        await Assert.That((int)Marshal.OffsetOf(basic, "Affinity")).IsEqualTo(48);
        await Assert.That((int)Marshal.OffsetOf(basic, "LimitFlags")).IsEqualTo(16);

        // And Microsoft agrees, on both.
        await Assert.That((int)Marshal.OffsetOf<W.System.JobObjects.JOBOBJECT_BASIC_LIMIT_INFORMATION>("Affinity"))
            .IsEqualTo(48);
        await Assert.That((int)Marshal.OffsetOf<W.System.JobObjects.JOBOBJECT_BASIC_LIMIT_INFORMATION>("LimitFlags"))
            .IsEqualTo(16);

        // The extended struct nests the basic one first, so its own tail moves
        // if anything above slides. IoInfo starting at 64 is that check.
        var extended = Nested(nameof(JobObject), "JobObjectExtendedLimitInformation");

        await Assert.That((int)Marshal.OffsetOf(extended, "IoInfo")).IsEqualTo(64);
        await Assert.That((int)Marshal.OffsetOf<W.System.JobObjects.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>("IoInfo"))
            .IsEqualTo(64);

        // OVERLAPPED, for the same reason and with more riding on it: `Offset`
        // is the ONLY field BrowserAI ever writes into this struct, and it is
        // the offset the process log's cross-process write gate is taken on. A
        // field that had slid four bytes would put the lock on a different byte
        // -- and two BrowserAIs locking two different bytes exclude nobody, at
        // no error, which is exactly the property the gate exists to provide.
        var overlapped = Nested(nameof(NativeFile), "Overlapped");

        await Assert.That((int)Marshal.OffsetOf(overlapped, "Offset")).IsEqualTo(16);
        await Assert.That((int)Marshal.OffsetOf(overlapped, "OffsetHigh")).IsEqualTo(20);
        await Assert.That((int)Marshal.OffsetOf(overlapped, "EventHandle")).IsEqualTo(24);

        // And Microsoft agrees, field for field.
        await Assert.That((int)Marshal.OffsetOf<System.Threading.NativeOverlapped>("OffsetLow")).IsEqualTo(16);
        await Assert.That((int)Marshal.OffsetOf<System.Threading.NativeOverlapped>("OffsetHigh")).IsEqualTo(20);
        await Assert.That((int)Marshal.OffsetOf<System.Threading.NativeOverlapped>("EventHandle")).IsEqualTo(24);

        // The session host's pipe's own, added 2026-10-03 (Q366 b). The one field
        // BrowserAI writes there is the event a pending connect signals, and an
        // event read from the wrong eight bytes is a wait that never wakes.
        var connect = Nested(nameof(NamedPipes), "Overlapped");

        await Assert.That((int)Marshal.OffsetOf(connect, "EventHandle")).IsEqualTo(24);
    }

    /// <summary>
    /// The generated size for one of the seven, by the name this test uses.
    /// </summary>
    private static unsafe int SizeOfMetadata(string nested) => nested switch
    {
        "StartupInfo" => sizeof(W.System.Threading.STARTUPINFOW),
        "StartupInfoEx" => sizeof(W.System.Threading.STARTUPINFOEXW),
        "ProcessInformation" => sizeof(W.System.Threading.PROCESS_INFORMATION),
        "SecurityAttributes" => sizeof(W.Security.SECURITY_ATTRIBUTES),
        "IoCounters" => sizeof(W.System.Threading.IO_COUNTERS),
        "JobObjectBasicLimitInformation" => sizeof(W.System.JobObjects.JOBOBJECT_BASIC_LIMIT_INFORMATION),
        "JobObjectExtendedLimitInformation" => sizeof(W.System.JobObjects.JOBOBJECT_EXTENDED_LIMIT_INFORMATION),

        // The one row whose oracle is the framework and not the metadata --
        // see the type's remarks, and NativeMethods.txt, which says the same
        // thing at the place somebody would otherwise add the name.
        "Overlapped" => sizeof(System.Threading.NativeOverlapped),
        "TokenUser" => sizeof(W.Security.TOKEN_USER),

        // The second row whose oracle is the framework: CsWin32 will not emit
        // VARIANT in COM interface mode, and ComVariant is Microsoft's own.
        "Variant" => sizeof(System.Runtime.InteropServices.Marshalling.ComVariant),
        "LastInputInfo" => sizeof(W.UI.Input.KeyboardAndMouse.LASTINPUTINFO),
        "WndClassEx" => Marshal.SizeOf<W.UI.WindowsAndMessaging.WNDCLASSEXW>(),
        "Msg" => sizeof(W.UI.WindowsAndMessaging.MSG),
        "ProcessMemoryCountersEx2" => sizeof(W.System.ProcessStatus.PROCESS_MEMORY_COUNTERS_EX2),
        "JobObjectBasicAccountingInformation" => sizeof(W.System.JobObjects.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION),
        "DevMode" => sizeof(W.Graphics.Gdi.DEVMODEW),
        _ => throw new ArgumentOutOfRangeException(nameof(nested), nested, "Not one of the hand-written structs."),
    };
}
