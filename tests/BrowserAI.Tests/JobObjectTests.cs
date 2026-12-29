// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using BrowserAI.Interop;
using BrowserAI.TestProbe;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What is set on the job object, read back from the kernel and not from the code that set it.
/// </summary>
/// <remarks>
/// Each of these mistakes gives no error: a breakaway flag lets a child out, a UI restriction stops
/// Chromium's sandbox job from nesting, and an inheritable handle keeps <c>KILL_ON_JOB_CLOSE</c> from
/// ever firing.
/// </remarks>
internal sealed partial class JobObjectTests
{
    /// <summary>The one flag a rig's job carries.</summary>
    private const uint OnlyKillOnJobClose = 0x00002000;

    /// <summary>
    /// The two flags a job of the product's carries: kill on close, and the limit on its members' processor
    /// priority (<see cref="ProcessPriority"/>).
    /// </summary>
    private const uint KillOnJobCloseAndPriorityClass = 0x00002020;

    /// <summary>
    /// The streams over a child's pipes are made before the child, and one that cannot be made leaves no pipe open.
    /// Made after the launch, that failure would leave a running child that nobody holds.
    /// </summary>
    [Test]
    public async Task APipeWhoseStreamCannotBeMadeStopsTheLaunchBeforeThereIsAChild()
    {
        var ends = new List<Microsoft.Win32.SafeHandles.SafeFileHandle>();

        await Assert.That(() => JobLauncher.ChildPipes.Create((end, access) =>
        {
            ends.Add(end);

            return ends.Count is 2
                ? throw new IOException("the second stream cannot be made")
                : new FileStream(end, access, bufferSize: 0, isAsync: true);
        })).Throws<IOException>();

        await Assert.That(ends.Count).IsEqualTo(2);
        await Assert.That(ends.TrueForAll(static end => end.IsClosed)).IsTrue();
    }

    [Test]
    public async Task TheJobCarriesKillOnJobCloseAndNothingElse()
    {
        using var job = JobObject.CreateKillOnClose();

        // Equality, and not a test of one bit, which would pass with BREAKAWAY_OK beside it. That flag lets
        // Firefox out of the job.
        await Assert.That(job.LimitFlags).IsEqualTo(OnlyKillOnJobClose);
        await Assert.That(job.LimitFlags & JobReadings.BreakawayOk).IsEqualTo(0u);
        await Assert.That(job.LimitFlags & JobReadings.SilentBreakawayOk).IsEqualTo(0u);
    }

    /// <summary>
    /// A job of the product's holds its members at Below Normal, and a Windows that refuses that limit
    /// still gives a job that ends its members, with one warning that says so.
    /// </summary>
    /// <remarks>
    /// Windows asks for <c>SeIncreaseBasePriorityPrivilege</c> before it sets a limit of High, and refuses
    /// with error 1314 an ordinary process, and an elevated one that has not switched the privilege on. The
    /// second refusal is of a flag that Windows does not have.
    /// </remarks>
    [Test]
    public async Task TheProductsJobHoldsAPriorityClassAndAlwaysKillsOnClose()
    {
        using var logs = new CapturingLoggerProvider();
        var logger = logs.CreateLogger("BrowserAI");

        using var held = JobObject.CreateKillOnCloseAtLowPriority(logger);

        await Assert.That(held.LimitFlags).IsEqualTo(KillOnJobCloseAndPriorityClass);
        await Assert.That(logs.Records.Count).IsEqualTo(0);

        using var refused = JobObject.CreateKillOnCloseHeldAt(PriorityProbe.High, logger);

        await Assert.That(refused.LimitFlags).IsEqualTo(OnlyKillOnJobClose);
        await Assert.That(string.Join(" | ", logs.Records.Select(record => $"{record.Level} {record.EventId.Id} {record.Message}"))).IsEqualTo(
            "Warning 7401 Windows refused to hold what BrowserAI starts at low processor priority (error 1314), so a browser's process that raises its own priority keeps it.");

        using var refusedOtherwise = JobObject.CreateKillOnCloseHeldAt(PriorityProbe.BelowNormal, logger, alsoAskedFor: 0x80000000);

        await Assert.That(refusedOtherwise.LimitFlags).IsEqualTo(OnlyKillOnJobClose);
        await Assert.That(logs.Records[^1].Message).Contains("(error 87)");
    }

    /// <summary>
    /// A disk priority that Windows refuses leaves one warning and throws nothing, and a job of the suite's
    /// asks for none.
    /// </summary>
    /// <remarks>
    /// The refused handle names no process. The launcher makes this call right after the start and goes on
    /// whatever it answers.
    /// </remarks>
    [Test]
    public async Task ADiskPriorityWindowsRefusesLeavesOneWarningAndFailsNothing()
    {
        using var logs = new CapturingLoggerProvider();

        using var product = JobObject.CreateKillOnCloseAtLowPriority(logs.CreateLogger("BrowserAI"));
        using var suite = JobObject.CreateKillOnClose();

        suite.LowerTheDiskOf(process: 0, processId: 4711);
        product.LowerTheDiskOf(process: 0, processId: 4711);

        await Assert.That(string.Join(" | ", logs.Records.Select(record => $"{record.Level} {record.EventId.Id} {record.Message}"))).IsEqualTo(
            "Warning 7402 Windows refused low disk priority for pid 4711 (0xC0000008), so it and what it starts keep the disk priority they were started with.");
    }

    [Test]
    public async Task TheJobSetsNoUiRestrictions()
    {
        using var job = JobObject.CreateKillOnClose();

        // Jobs nest only if neither sets UI limits, and Chromium's sandbox job has to nest inside ours. Only a
        // real browser would show the hole.
        await Assert.That(job.UiRestrictions).IsEqualTo(0u);
    }

    [Test]
    public async Task TheJobHandleCannotBeInherited()
    {
        using var job = JobObject.CreateKillOnClose();

        // Redirecting stdio forces bInheritHandles=TRUE. An inheritable job handle is then duplicated into the
        // child, ours is no longer the last one, KILL_ON_JOB_CLOSE never fires, and every child survives.
        await Assert.That(job.HandleIsInheritable).IsFalse();
    }

    /// <summary>
    /// A job has no name, whoever makes it. Any program of the same user could open a named one and end
    /// every browser in it.
    /// </summary>
    [Test]
    public async Task TheJobHasNoName()
    {
        using var suites = JobObject.CreateKillOnClose();
        using var products = JobObject.CreateKillOnCloseAtLowPriority(logger: null);

        await Assert.That(NameOf(suites.Handle)).IsEqualTo(string.Empty);
        await Assert.That(NameOf(products.Handle)).IsEqualTo(string.Empty);

        // The control: Windows does give the name of an object that has one.
        using var file = File.OpenHandle(typeof(JobObjectTests).Assembly.Location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous);

        await Assert.That(NameOf(file)).EndsWith(Path.GetFileName(typeof(JobObjectTests).Assembly.Location), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What the kernel calls the object behind a handle, or an empty string when it has no name.</summary>
    private static unsafe string NameOf(SafeHandle handle)
    {
        const int ObjectNameInformation = 1;

        var buffer = new nuint[8192];

        fixed (nuint* start = buffer)
        {
            var status = NtQueryObject(handle.DangerousGetHandle(), ObjectNameInformation, start, (uint)(buffer.Length * sizeof(nuint)), null);
            GC.KeepAlive(handle);

            // A UNICODE_STRING: the length in bytes in its first two, and the address of the text in the
            // second pointer.
            return status < 0
                ? throw new InvalidOperationException($"NtQueryObject answered 0x{status:X8}, so whether the object has a name is not known.")
                : new string((char*)start[1], 0, (ushort)start[0] / sizeof(char));
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryObject(nint handle, int objectInformationClass, void* objectInformation, uint objectInformationLength, uint* returnLength);

    [Test]
    public async Task TheTransportsOwnJobIsConfiguredTheSameWay()
    {
        // The job a real transport creates, because one built by a test could drift from it.
        await using var child = await ProbeChild.StartAsync("job-transport");

        await Assert.That(child.Session.Job.LimitFlags).IsEqualTo(KillOnJobCloseAndPriorityClass);
        await Assert.That(child.Session.Job.UiRestrictions).IsEqualTo(0u);
        await Assert.That(child.Session.Job.HandleIsInheritable).IsFalse();
    }

    [Test]
    public async Task AChildIsAMemberOfTheJobBeforeItCanRunAnything()
    {
        await using var child = await ProbeChild.StartAsync("job-membership");

        // The pid the child reported about itself, so that a process in between cannot satisfy this.
        await Assert.That(child.Session.Job.ProcessIds()).Contains(child.ReportedProcessId);
    }

    [Test]
    public async Task TheProductAssignsThroughTheAttributeListAndNeverAfterTheFact()
    {
        // Code only: a comment that names the wrong mechanism is not a use of it.
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            sources[Path.GetFileName(file.FullName)] = await RepositoryLayout.ReadCodeAsync(file);
        }

        // A behavioural test cannot tell the job list from assigning a child after its start: both end with
        // the child in the job. The difference is the time in between, in which a child can already start
        // others outside the job. So this holds that the code cannot open that gap.
        await Assert.That(sources.Values.Any(text => text.Contains("ProcThreadAttributeJobList", StringComparison.Ordinal))).IsTrue();

        // The one exception: Windows refuses the job list for an app execution alias, so
        // JobLauncher.JoinAndResume assigns a suspended alias after CreateProcessW returns. No other file
        // names either call, and JobLauncher.cs holds one assignment and one suspended flag, both reached only
        // for an alias.
        var elsewhere = sources.Where(entry => entry.Key is not "JobLauncher.cs").ToDictionary(StringComparer.Ordinal);

        await Assert.That(Naming(elsewhere, "AssignProcessToJobObject")).IsEmpty();
        await Assert.That(Naming(elsewhere, "CreateSuspended")).IsEmpty();
        await Assert.That(Naming(sources, "CREATE_SUSPENDED")).IsEmpty();

        await Assert.That(WhatGoesPastTheOneExceptionIn(sources["JobLauncher.cs"])).IsEmpty();
    }

    private static string Naming(Dictionary<string, string> sources, string needle) =>
        string.Join(", ", sources.Where(entry => entry.Value.Contains(needle, StringComparison.Ordinal)).Select(entry => entry.Key));

    /// <summary>
    /// What in <c>JobLauncher.cs</c> goes past that one exception, a sentence on each line, or an empty
    /// string.
    /// </summary>
    private static string WhatGoesPastTheOneExceptionIn(string code)
    {
        var wrong = new List<string>();
        var body = MethodBody(code, "private static void JoinAndResume(");

        // The declaration is not a call, so it is left out of the count.
        var assignments = CallSites(code, "AssignProcessToJobObject(", "static partial bool AssignProcessToJobObject(");

        if (assignments.Count is not 1 || body is null || !assignments.All(at => at > body.Value.Start && at < body.Value.End))
        {
            wrong.Add($"JobLauncher.cs calls AssignProcessToJobObject {assignments.Count} time(s); exactly one call is allowed, inside JoinAndResume");
        }

        if (CallSites(code, "JoinAndResume(", "private static void JoinAndResume(").Count is not 1
            || !TheGuardedCall().IsMatch(code))
        {
            wrong.Add("JobLauncher.cs reaches JoinAndResume from somewhere other than one call guarded by 'if (packaged)'");
        }

        if (CallSites(code, "CreateSuspended", "private const uint CreateSuspended = ").Count is not 1
            || !code.Contains("(packaged ? CreateSuspended : 0u)", StringComparison.Ordinal))
        {
            wrong.Add("JobLauncher.cs starts a child suspended other than through '(packaged ? CreateSuspended : 0u)'");
        }

        if (CallSites(code, "packaged = ", "var packaged = job is not null && IsAppExecutionAlias(command);").Count is not 0
            || !code.Contains("var packaged = job is not null && IsAppExecutionAlias(command);", StringComparison.Ordinal))
        {
            wrong.Add("JobLauncher.cs decides 'packaged' from something other than an app execution alias launched into a job");
        }

        return string.Join(Environment.NewLine, wrong);
    }

    /// <summary>The one call of <c>JoinAndResume</c>, under the alias guard.</summary>
    [GeneratedRegex(@"if \(packaged\)\s*\{\s*JoinAndResume\(job!, information, command\);")]
    private static partial Regex TheGuardedCall();

    /// <summary>Where a needle stands in the code, the one permitted line left out.</summary>
    private static List<int> CallSites(string code, string needle, string permitted)
    {
        var sites = new List<int>();

        for (var at = code.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = code.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
        {
            var lineStart = code.LastIndexOf('\n', at, StringComparison.Ordinal) + 1;
            var lineEnd = code.IndexOf('\n', at, StringComparison.Ordinal);
            var line = code[lineStart..(lineEnd < 0 ? code.Length : lineEnd)];

            if (!line.Contains(permitted, StringComparison.Ordinal))
            {
                sites.Add(at);
            }
        }

        return sites;
    }

    /// <summary>
    /// The span of a method's body: from its signature to the first closing brace at the class's member
    /// indent.
    /// </summary>
    private static (int Start, int End)? MethodBody(string code, string signature)
    {
        var start = code.IndexOf(signature, StringComparison.Ordinal);

        if (start < 0)
        {
            return null;
        }

        var end = code.IndexOf("\n    }\n", start, StringComparison.Ordinal);

        return end < 0 ? null : (start, end);
    }
}
