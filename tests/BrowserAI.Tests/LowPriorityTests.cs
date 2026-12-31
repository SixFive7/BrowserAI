// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using BrowserAI.TestProbe;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// BrowserAI and everything it starts run at Below Normal processor priority and at Low disk priority,
/// whatever level the program that started BrowserAI has.
/// </summary>
/// <remarks>
/// <para>
/// A client's server gives way later, once it has answered its first tool list, so every test that
/// reads one has it list its tools first (<see cref="RelayAsync"/>).
/// </para>
/// <para>
/// Every test starts the product from a process at Normal in both
/// (<see cref="LauncherProbe.RunAtNormalAsync"/>), because a child inherits both levels and the suite
/// can itself have been started low.
/// </para>
/// </remarks>
[NotInParallel(nameof(LowPriorityTests))]
internal sealed class LowPriorityTests
{
    /// <summary>
    /// How long a browser is left alone before its processes are read a second time.
    /// </summary>
    private static readonly TimeSpan Later = TimeSpan.FromSeconds(5);

    /// <summary>The fewest processes of a browser that is up: itself and two helpers.</summary>
    private const int ProcessesOfABrowser = 3;

    private static string Probe { get; } = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>
    /// With a Chromium and a Firefox open, every process of the background's tree and of both relays' is at
    /// Below Normal and at Low disk priority or lower: at once, some seconds later, and again after the
    /// background was ended and started anew.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    public async Task EveryProcessAroundABrowserIsLowHoweverHighItsStarterIs()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();
        await SuiteEnvironment.RequireProvisionedFirefoxAsync();

        using var scratch = await ScratchDirectory.CreateAsync("low-priority");

        var pipe = PublishedBackground.NewPipeName();
        var readings = new List<Reading>();
        var background = await Started.BackgroundAsync(scratch.Path, pipe, "background-1");

        try
        {
            await using var chromium = await RelayAsync(scratch.Path, pipe, "relay-chromium");
            await using var firefox = await RelayAsync(scratch.Path, pipe, "relay-firefox");

            await Task.WhenAll(
                OpenAsync(chromium.Client, scratch.Path, "chromium", SessionToolSurface.Init),
                OpenAsync(firefox.Client, scratch.Path, "firefox", SessionToolSurface.Init));

            readings.AddRange(await ReadAllAsync("at once", background, chromium, firefox));
            await Task.Delay(Later);
            readings.AddRange(await ReadAllAsync("later", background, chromium, firefox));

            // Every process of it: the sessions below open the profiles its browsers had, and are destroyed with
            // them.
            var first = await background.EndAsync();

            await SayAsync($"background-1: {first}");
            await Assert.That(first.StillThere).IsEmpty().Because($"the sessions are opened again and destroyed below. {first}");
            await Assert.That(first.Held.Any(static name => name.StartsWith("chrome", StringComparison.OrdinalIgnoreCase)) && first.Held.Any(static name => name.StartsWith("firefox", StringComparison.OrdinalIgnoreCase))).IsTrue()
                .Because($"both browsers were up in jobs of their own inside the background's: {string.Join(", ", first.Held)}");
            await Assert.That(EndedTree.CoverageRow).DoesNotContain("no arm of this run").Because("the coverage block says how long the slowest of these took");

            background = await Started.BackgroundAsync(scratch.Path, pipe, "background-2");

            await Task.WhenAll(
                OpenAsync(chromium.Client, scratch.Path, "chromium", SessionToolSurface.Resume),
                OpenAsync(firefox.Client, scratch.Path, "firefox", SessionToolSurface.Resume));

            await Task.Delay(Later);
            readings.AddRange(await ReadAllAsync("after a restart", background, chromium, firefox));

            // Before the relays go, so that no browser is left to a background that is ended.
            await Task.WhenAll(
                CallOkAsync(chromium.Client, SessionToolSurface.Destroy, Destroying(scratch.Path, "chromium")),
                CallOkAsync(firefox.Client, SessionToolSurface.Destroy, Destroying(scratch.Path, "firefox")));
        }
        finally
        {
            // Said and not asserted, because a failure here would take the place of the test's own.
            await SayAsync($"the last background: {await background.EndAsync()}");
            File.Delete(PublishedBackground.RecordFor([], pipe));
        }

        var table = string.Join(Environment.NewLine, readings);

        await SayAsync(table);

        // The starters are at Normal, or this would show inheritance and nothing else. A starter's console
        // host was made before the starter raised itself, so it is not asked.
        await Assert.That(readings.Where(reading => reading.IsAStarter && !reading.What.StartsWith("conhost", StringComparison.OrdinalIgnoreCase)).All(reading => reading.Level is { PriorityClass: PriorityProbe.Normal, Io: PriorityProbe.IoNormal })).IsTrue()
            .Because("each starter puts itself at Normal in both before it starts the product" + Environment.NewLine + table);

        // Both browsers were up at every moment, their GPU processes included.
        foreach (var moment in readings.GroupBy(reading => reading.Moment))
        {
            await Assert.That(CountOf(moment, "chrome")).IsGreaterThanOrEqualTo(ProcessesOfABrowser)
                .Because($"a Chromium is up {moment.Key}{Environment.NewLine}{table}");
            await Assert.That(CountOf(moment, "firefox")).IsGreaterThanOrEqualTo(ProcessesOfABrowser)
                .Because($"a Firefox is up {moment.Key}{Environment.NewLine}{table}");
            await Assert.That(HasAGpuProcess(moment)).IsTrue()
                .Because($"Chromium's GPU process is up {moment.Key}{Environment.NewLine}{table}");
        }

        var wrong = readings.Where(reading => !reading.IsAStarter && !reading.IsAsDecided).ToList();

        await Assert.That(wrong.Count).IsEqualTo(0)
            .Because($"these run at another level than was decided:{Environment.NewLine}{string.Join(Environment.NewLine, wrong)}{Environment.NewLine}every reading:{Environment.NewLine}{table}");
    }

    /// <summary>
    /// A client's server keeps the priorities it was started with until it has answered its first
    /// <c>tools/list</c>, and is low from then on.
    /// </summary>
    /// <remarks>
    /// A client's first turn waits a second or two for the tools, and a start that has given way already
    /// takes up to three while other programs keep the disk busy (internals/facts/windows-processes.md). A
    /// server that is never asked for its list is
    /// <c>RelayTests.ARelayThatIsNeverAskedForItsToolsGivesWayAtTheBound</c>. It gives way at that bound, so what is read
    /// here counts only within the bound, before the list and after it. On a PC that takes longer another server is
    /// started.
    /// </remarks>
    [Test]
    [Property("Ring", "Program")]
    public async Task AClientsServerGivesWayOnceItHasAnsweredItsFirstToolList()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        using var scratch = await ScratchDirectory.CreateAsync("priority-first-list");

        var pipe = PublishedBackground.NewPipeName();
        var waited = Stopwatch.StartNew();

        for (var attempt = 1; !await gaveWayWithinTheBoundAsync(attempt); attempt++)
        {
            await Assert.That(waited.Elapsed).IsLessThan(TestDefaults.ProcessHang)
                .Because($"{attempt} servers in a row were at another level than Normal, or not low yet, {RelayConstants.FirstListBound.TotalSeconds} s after their start. A server that does not give way at its first list gives way then.");

            Patience.AskedAgain("another server for the look at how it gives way at its first tool list", RelayConstants.FirstListBound);
        }

        // False when the bound was over at the first look or at the second, which then says nothing about the list.
        async Task<bool> gaveWayWithinTheBoundAsync(int attempt)
        {
            var (wall, since) = (DateTime.UtcNow, Stopwatch.StartNew());

            await using var relay = await RelayAsync(scratch.Path, pipe, $"relay-{attempt.ToString(CultureInfo.InvariantCulture)}", listsTools: false);
            var server = relay.ServerId();

            // From the server's own start. The process that starts it can take a busy PC longer than the whole bound.
            var started = ProcessIdentity.CreationTimeOf(server);
            var before = PriorityProbe.Read(server)?.ToString();

            if (runs() >= RelayConstants.FirstListBound)
            {
                return false;
            }

            await Assert.That(before).IsEqualTo("Normal/Normal").Because("it has answered the handshake and no tool list yet");

            _ = await relay.Client.RoundTripAsync("tools/list", new JsonObject());

            await Assert.That(await OnceItIsLowAsync(server)).IsEqualTo("BelowNormal/Low");
            return runs() < RelayConstants.FirstListBound;

            // The server counts its bound without the PC's clock, so a clock that was set meanwhile says nothing of it. One
            // that was set by less than a second can make the server look younger than it is by that much.
            TimeSpan runs()
            {
                var step = TimeSpan.FromSeconds(1);

                // Read once for both, because the clock can be set between two reads.
                var now = DateTime.UtcNow;

                return (now - wall - since.Elapsed).Duration() > step
                    ? RelayConstants.FirstListBound
                    : TimeSpan.FromTicks(now.ToFileTimeUtc() - started) + step;
            }
        }
    }

    /// <summary>
    /// A BrowserAI process lowers itself from Normal, and one that was started lower stays where it is and
    /// holds what it starts there as well. Each is back where it was after a hand-over, which it makes at
    /// Normal in both.
    /// </summary>
    [Test]
    public async Task AProcessLowersItselfAndNeverRaisesItself()
    {
        using var scratch = await ScratchDirectory.CreateAsync("priority-lower");
        using var job = JobObject.CreateKillOnClose();

        await Assert.That(await ProbeSaysAsync(job, scratch.Path, "lower-priority"))
            .IsEqualTo(
                "from Normal BelowNormal/Low with a job at BelowNormal, Normal/Normal in a hand-over and BelowNormal/Low after it; "
                + "from Idle Idle/VeryLow with a job at Idle, Normal/Normal in a hand-over and Idle/VeryLow after it");
    }

    /// <summary>
    /// A client's server that hands something on before it has lowered itself has its own levels back
    /// afterwards, and one that lowers itself during a hand-over is low when that is over.
    /// </summary>
    [Test]
    public async Task AProcessThatLowersItselfLaterLeavesAHandOverAtNormalAndRaisesNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("priority-later");
        using var job = JobObject.CreateKillOnClose();

        await Assert.That(await ProbeSaysAsync(job, scratch.Path, "lower-later"))
            .IsEqualTo(
                "before Normal/Normal, Normal/Normal in a hand-over and Normal/Normal after it; "
                + "lowered in a hand-over 0 Normal/Normal and BelowNormal/Low after it; "
                + "again from Idle 0 Normal/Normal and Idle/VeryLow after it");
    }

    /// <summary>
    /// A probe's report that cannot be opened yet is waited for, like one that is not there yet.
    /// </summary>
    /// <remarks>
    /// A read can be refused while the probe's move or another program has the file open. The report is
    /// held here with no sharing, so the first look is refused whatever the machine does.
    /// </remarks>
    [Test]
    public async Task AReportThatIsStillHeldIsWaitedFor()
    {
        using var scratch = await ScratchDirectory.CreateAsync("priority-held-report");
        var report = Path.Combine(scratch.Path, "report.txt");
        await File.WriteAllTextAsync(report, "Normal/Normal");

        Task<string> reading;

        await using (await TestFiles.OpenAloneAsync(report, FileAccess.Read))
        {
            // Its first look is made before it returns.
            reading = SaidAsync(null, report);
        }

        await Assert.That(await reading).IsEqualTo("Normal/Normal");
    }

    /// <summary>
    /// A process in the job that the product starts a browser's tree in is at Low disk priority, and keeps
    /// Below Normal when it asks for more, while Windows tells it that it got what it asked for.
    /// </summary>
    /// <remarks>
    /// The same probe in a job without the limit is the control. The level is read from outside once the
    /// launch has returned, because the launcher sets the disk priority right after the start.
    /// </remarks>
    [Test]
    public async Task AProcessInTheProductsJobCannotRaiseItself()
    {
        using var scratch = await ScratchDirectory.CreateAsync("priority-raise");
        using var job = JobObject.CreateKillOnClose();

        await Assert.That(await ProbeSaysAsync(job, scratch.Path, "raise-in-the-products-job"))
            .IsEqualTo("started at BelowNormal/Low, AboveNormal answered True BelowNormal, Normal answered True BelowNormal");
        await Assert.That(await ProbeSaysAsync(job, scratch.Path, "raise-in-a-free-job"))
            .IsEqualTo("started at Normal/Normal, AboveNormal answered True AboveNormal, Normal answered True Normal");
    }

    /// <summary>
    /// A program that the product hands to the person's shell runs at Normal in both, and the process that
    /// handed it over is low again afterwards.
    /// </summary>
    /// <remarks>
    /// The shell starts what it is handed as the caller's child, so it takes both levels from the caller. A
    /// copy of the probe stands in for the browser, marked as a program with no console, on a desktop
    /// nobody sees. A browser that runs already takes the address over and nothing is started, so it has
    /// nothing to inherit.
    /// </remarks>
    [Test]
    public async Task AProgramHandedToThePersonsShellKeepsNormal()
    {
        using var scratch = await ScratchDirectory.CreateAsync("priority-hand-over");

        var program = await WithoutAConsoleAsync(await ProbeImage.CopyIntoAsync(Path.Combine(scratch.Path, "program")));
        var opened = Path.Combine(scratch.Path, "opened.txt");
        var report = Path.Combine(scratch.Path, "hand-over.txt");
        var environment = PublishedSlice.InheritedEnvironment();

        environment[PriorityProbe.ReportVariable] = opened;

        using var job = JobObject.CreateKillOnClose();
        using var desktop = PrivateDesktop.Create("priority-hand-over");
        using var caller = await desktop.LaunchAsync(job, Probe, ["hand-over", program, report], scratch.Path, environment);

        await Assert.That(await SaidAsync(caller, report)).IsEqualTo("before BelowNormal/Low, accepted True, after BelowNormal/Low");
        await Assert.That(await SaidAsync(null, opened)).IsEqualTo("Normal/Normal")
            .Because("what the shell starts for the person takes both levels from the process that asked it");
    }

    /// <summary>
    /// A program that the product hands to the person's shell works in the person's own folder, and not in
    /// the one BrowserAI was started in.
    /// </summary>
    /// <remarks>
    /// BrowserAI is started in its program folder. A browser that it opened there would keep that folder
    /// for as long as it runs, and an update has to rename it.
    /// </remarks>
    [Test]
    public async Task AProgramHandedToThePersonsShellWorksInThePersonsOwnFolder()
    {
        using var scratch = await ScratchDirectory.CreateAsync("shell-folder");

        var program = await WithoutAConsoleAsync(await ProbeImage.CopyIntoAsync(Path.Combine(scratch.Path, "program")));
        var opened = Path.Combine(scratch.Path, "opened.txt");
        var report = Path.Combine(scratch.Path, "hand-over.txt");
        var environment = PublishedSlice.InheritedEnvironment();

        environment[PriorityProbe.ReportVariable] = opened;

        using var job = JobObject.CreateKillOnClose();
        using var desktop = PrivateDesktop.Create("shell-folder");
        using var caller = await desktop.LaunchAsync(job, Probe, ["hand-over", program, report], scratch.Path, environment);

        _ = await SaidAsync(caller, report);
        _ = await SaidAsync(null, opened);

        // The folder is written before the levels, so it is there once they are.
        await Assert.That(await File.ReadAllTextAsync(opened + PriorityProbe.FolderSuffix))
            .IsEqualTo(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            .Because($"the caller works in {scratch.Path}, as BrowserAI does in its program folder, and what it opens must not hold that");
    }

    /// <summary>
    /// Velopack's updater runs at Normal, and the background that starts it is low again afterwards.
    /// </summary>
    /// <remarks>
    /// Velopack starts an update's hooks with no priority of their own, so they take the updater's, and it
    /// ends each after 15 seconds (1.2.161, <c>run_process</c> in <c>process_win.rs</c>). The updater here
    /// is a copy of the probe, started by Velopack's own code, and nothing is applied.
    /// </remarks>
    [Test]
    public async Task TheUpdaterStartsAtNormalSoThatTheHooksOfAnUpdateDo()
    {
        using var scratch = await ScratchDirectory.CreateAsync("priority-updater");

        var updater = await WithoutAConsoleAsync(await ProbeImage.CopyIntoAsync(Path.Combine(scratch.Path, "updater")));
        var started = Path.Combine(scratch.Path, "updater.txt");
        var report = Path.Combine(scratch.Path, "background.txt");
        var environment = PublishedSlice.InheritedEnvironment();

        environment[PriorityProbe.ReportVariable] = started;

        using var job = JobObject.CreateKillOnClose();
        using var background = await JobLauncher.Start(job, Probe, ["hand-over-update", updater, report], scratch.Path, environment);

        await Assert.That(await SaidAsync(background, report)).IsEqualTo("before BelowNormal/Low, after BelowNormal/Low");
        await Assert.That(await SaidAsync(null, started)).IsEqualTo("Normal/Normal")
            .Because("the updater hands its own class to the hooks of the old and the new version");
    }

    /// <summary>
    /// The installer's hooks run before a start lowers itself, and everything else it can turn out to be
    /// comes behind it. The one start that is not lowered there is a client's server.
    /// </summary>
    /// <remarks>
    /// A person waits for a hook, and Velopack ends one that takes too long, so a hook keeps the
    /// installer's priority. This reads <c>Main</c>'s own text, because a hook that really ran would
    /// register the machine's clients.
    /// </remarks>
    [Test]
    public async Task TheHooksKeepTheirPriorityAndEveryOtherStartLowersItself()
    {
        const string Hooks = "await VelopackStartup.RunAndServeLifecycleHooksAsync(";
        const string Lowering = "if (!IsAClientsServer(args))\n        {\n            _ = ProcessPriority.Lower();\n        }";

        var program = RepositoryLayout.ProductSourceFiles.Single(file => file.FullName.EndsWith(Path.Combine("src", "BrowserAI", "Program.cs"), StringComparison.OrdinalIgnoreCase));
        var code = await RepositoryLayout.ReadCodeAsync(program);
        var start = code.IndexOf("private static async Task<int> Main(string[] args)", StringComparison.Ordinal);
        var main = code[start..code.IndexOf("\n    }\n", start, StringComparison.Ordinal)];

        await Assert.That(outOfOrder(main)).IsEqualTo(string.Empty);

        // The controls: the lowering moved in front of the hooks, a mode chosen before the lowering, and no
        // lowering.
        await Assert.That(outOfOrder(main.Replace(Lowering, string.Empty, StringComparison.Ordinal).Replace("var firstRun = ", Lowering + " var firstRun = ", StringComparison.Ordinal)))
            .IsEqualTo("the hooks run after the lowering");
        await Assert.That(outOfOrder(main.Replace(Lowering, "if (ServesStdio(args)) { return 0; } " + Lowering, StringComparison.Ordinal)))
            .IsEqualTo("a start can end or choose its mode before the lowering");
        await Assert.That(outOfOrder(main.Replace(Lowering, string.Empty, StringComparison.Ordinal))).IsEqualTo("nothing lowers the start");

        // A client's server and no other start: a background or a sweep that is handed the server's argument
        // as well has to be lowered.
        await Assert.That(Program.IsAClientsServer([Program.McpArgument])).IsTrue();
        await Assert.That(Program.IsAClientsServer([Program.DataRootArgument, "x", Program.McpArgument])).IsTrue();

        string[][] others = [[], [Program.BackgroundArgument], [Program.SweepArgument], [Program.LegacySignInArgument], [Program.McpArgument, Program.BackgroundArgument], [Program.McpArgument, Program.SweepArgument]];

        foreach (var other in others)
        {
            await Assert.That(Program.IsAClientsServer(other)).IsFalse().Because(string.Join(' ', other));
        }

        static string outOfOrder(string body)
        {
            var hooks = body.IndexOf(Hooks, StringComparison.Ordinal);
            var lowering = body.IndexOf(Lowering, StringComparison.Ordinal);

            return lowering < 0 ? "nothing lowers the start"
                : hooks < 0 || hooks > lowering ? "the hooks run after the lowering"
                : body[..lowering].Contains("return ", StringComparison.Ordinal) || body[..lowering].Contains("ServesStdio(", StringComparison.Ordinal) ? "a start can end or choose its mode before the lowering"
                : string.Empty;
        }
    }

    /// <summary>Writes a line into the test's own output.</summary>
    private static Task SayAsync(string line) => TestContext.Current?.OutputWriter.WriteLineAsync(line) ?? Task.CompletedTask;

    /// <summary>Marks a copy of the probe as a program that has no console.</summary>
    private static async Task<string> WithoutAConsoleAsync(string executable)
    {
        var bytes = await File.ReadAllBytesAsync(executable);

        // The PE header is where the DOS header's last field points, and its optional
        // header's Subsystem is 92 bytes further in, on 32 and 64 bits alike: 3 is a console
        // program and 2 is not.
        var subsystem = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0x3C)) + 92;

        await Assert.That((int)BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(subsystem))).IsEqualTo(3);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(subsystem), 2);
        await File.WriteAllBytesAsync(executable, bytes);

        return executable;
    }

    /// <summary>Runs one mode of the priority probe in a job and returns its report.</summary>
    private static async Task<string> ProbeSaysAsync(JobObject job, string directory, string mode)
    {
        var report = Path.Combine(directory, $"{mode}-{Guid.NewGuid():N}.txt");

        using var probe = await JobLauncher.Start(job, Probe, [mode, report], directory, PublishedSlice.InheritedEnvironment());

        return await SaidAsync(probe, report);
    }

    /// <summary>
    /// Waits for a probe's report and returns it. Without a probe there is no handle to see its end by.
    /// </summary>
    private static async Task<string> SaidAsync(LaunchedProcess? probe, string report)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            if (await ProbeReport.TryReadTextAsync(report) is { } text)
            {
                Patience.WaitedFor("a probe's report on its priority", waited.Elapsed);
                return text;
            }

            if (probe?.HasExited is true && !File.Exists(report))
            {
                using var said = new StreamReader(probe.StandardError);

                throw new InvalidOperationException($"The probe ended with {probe.TryReadExitCode()} and wrote no {Path.GetFileName(report)}: {await said.ReadToEndAsync()}");
            }

            if (waited.Elapsed > TestDefaults.ProcessHang)
            {
                throw new TimeoutException(Patience.RanOut($"a {Path.GetFileName(report)} that can be read", waited.Elapsed, TestDefaults.ProcessHang));
            }

            await Task.Delay(25);
        }
    }

    /// <summary>
    /// One process at one moment: in whose tree it is, its image and its role, its two levels, and whether
    /// it is the suite's own starter or that starter's console.
    /// </summary>
    private sealed record Reading(string Moment, string Tree, int ProcessId, string What, PriorityProbe.Level Level, bool IsAStarter)
    {
        /// <summary>
        /// Whether it is at the level decided for it: Below Normal and Low for BrowserAI itself, and that or
        /// lower for everything it started.
        /// </summary>
        public bool IsAsDecided =>
            What.StartsWith("BrowserAI", StringComparison.OrdinalIgnoreCase) ? Level is { PriorityClass: PriorityProbe.BelowNormal, Io: PriorityProbe.IoLow }
            : Level.IsLow;

        /// <inheritdoc />
        public override string ToString() =>
            string.Create(CultureInfo.InvariantCulture, $"{Moment} | {Tree} | {ProcessId} | {What} | {Level}{(IsAStarter ? " | the suite's starter" : string.Empty)}");
    }

    /// <summary>Reads every process of the three trees.</summary>
    private static async Task<List<Reading>> ReadAllAsync(string moment, Started background, RelayStart chromium, RelayStart firefox)
    {
        var passedOver = new List<Reading>();
        List<Reading> looked = [];

        // A helper of a browser can still have to start when its page is up. A process at a wrong level counts in whichever
        // look it was seen.
        _ = await WaitForAsync(
            () =>
            {
                looked =
                [
                    .. ReadTree(moment, "background", background.StarterId, background.ProcessIds()),
                    .. ReadTree(moment, "relay", chromium.Client.ProcessId, chromium.Client.JobProcessIds()),
                    .. ReadTree(moment, "relay", firefox.Client.ProcessId, firefox.Client.JobProcessIds()),
                ];

                if (CountOf(looked, "chrome") >= ProcessesOfABrowser && CountOf(looked, "firefox") >= ProcessesOfABrowser && HasAGpuProcess(looked))
                {
                    return true;
                }

                passedOver.AddRange(looked.Where(reading => !reading.IsAStarter && !reading.IsAsDecided && !passedOver.Contains(reading)));
                return false;
            },
            TestDefaults.ProcessHang);

        return [.. passedOver.Except(looked), .. looked];
    }

    /// <summary>How many processes run a browser's program.</summary>
    private static int CountOf(IEnumerable<Reading> readings, string program) =>
        readings.Count(reading => reading.What.StartsWith(program, StringComparison.OrdinalIgnoreCase));

    private static bool HasAGpuProcess(IEnumerable<Reading> readings) =>
        readings.Any(static reading => reading.What.Contains("gpu-process", StringComparison.Ordinal));

    /// <summary>Reads every process of one tree, without one that went meanwhile.</summary>
    private static List<Reading> ReadTree(string moment, string tree, int starter, IReadOnlyList<int> processIds)
    {
        var readings = new List<Reading>();

        foreach (var processId in processIds)
        {
            if (PriorityProbe.Read(processId) is not { } level)
            {
                continue;
            }

            var image = Path.GetFileName(ProcessCommandLine.ImagePathOf(processId)) ?? "<gone>";
            var starters = processId == starter
                || (string.Equals(image, "conhost.exe", StringComparison.OrdinalIgnoreCase) && ParentProcess.IdOfUnlessGone(processId) == starter);

            readings.Add(new Reading(moment, tree, processId, image + RoleOf(processId), level, starters));
        }

        return readings;
    }

    /// <summary>
    /// What a process's command line says it is for, opening with a space, or an empty string.
    /// </summary>
    private static string RoleOf(int processId)
    {
        var words = (ProcessCommandLine.Of(processId) ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var type = words.FirstOrDefault(word => word.StartsWith("--type=", StringComparison.Ordinal))
            ?? words.FirstOrDefault(word => word is Program.BackgroundArgument or Program.McpArgument)
            ?? (words.Contains("-contentproc") ? words[^1] : null);

        return type is null ? string.Empty : " " + type;
    }

    /// <summary>A relay, and the client that speaks to it, whose process is the relay's starter.</summary>
    private sealed class RelayStart : IAsyncDisposable
    {
        /// <summary>The client, which this disposes.</summary>
        public required RawStdioClient Client { get; init; }

        /// <summary>The pid of the server under that starter.</summary>
        public int ServerId() => Client.JobProcessIds().Single(static processId => RoleOf(processId) == " " + Program.McpArgument && ProcessCommandLine.ImagePathOf(processId) is { } image && string.Equals(image, PublishedSlice.Executable, StringComparison.OrdinalIgnoreCase));

        /// <inheritdoc />
        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }

    /// <summary>
    /// Starts a relay from a process at Normal, shakes hands with it, and has it list its tools and lower
    /// itself behind that, unless the test is about the moment before.
    /// </summary>
    private static async Task<RelayStart> RelayAsync(string directory, string pipe, string label, bool listsTools = true)
    {
        var relay = new RelayStart
        {
            Client = await RawStdioClient.StartAsync(
                Probe,
                ["run-at-normal", PublishedSlice.Executable, Path.Combine(directory, label + ".txt"), Program.McpArgument, BackgroundPipe.PipeArgument, pipe],
                directory,
                PublishedSlice.InheritedEnvironment()),
        };

        try
        {
            _ = await relay.Client.InitializeAsync(SliceRun.OfferedProtocolVersion, listsTools);

            if (listsTools)
            {
                _ = await OnceItIsLowAsync(relay.ServerId());
            }

            return relay;
        }
        catch
        {
            // The caller never gets it, so nobody else ends it.
            await relay.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Reads a process until it is low in both. A server lowers itself just behind an answer, so whoever
    /// has read the answer can be there first.
    /// </summary>
    private static async Task<string> OnceItIsLowAsync(int processId)
    {
        var level = string.Empty;

        await WaitUntilAsync(
            () =>
            {
                var read = PriorityProbe.Read(processId) ?? throw new InvalidOperationException($"Process {processId.ToString(CultureInfo.InvariantCulture)} has gone.");

                level = read.ToString();
                return read.IsLow;
            },
            $"process {processId.ToString(CultureInfo.InvariantCulture)} never became low");

        return level;
    }

    /// <summary>Opens or resumes a session and brings its browser up on a page.</summary>
    private static async Task OpenAsync(RawStdioClient client, string root, string browser, string tool)
    {
        var session = Path.Combine(root, browser);
        var opening = new JsonObject
        {
            ["directory"] = session,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        };

        if (tool == SessionToolSurface.Init)
        {
            opening["purpose"] = "the priority arm's " + browser;
            opening["browser"] = browser;
        }
        else
        {
            opening["why"] = "the suite opening the session again after its background was started anew";
        }

        _ = await CallOkAsync(client, tool, opening);
        _ = await CallOkAsync(client, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html," + Uri.EscapeDataString("<title>low</title><h1>low</h1>"),
            ["session"] = session,
            ["why"] = "the suite bringing a browser up to read its processes' priority",
        });
    }

    /// <summary>The arguments that destroy one of these sessions.</summary>
    private static JsonObject Destroying(string root, string browser) => new()
    {
        ["directory"] = Path.Combine(root, browser),
        ["why"] = "the suite done with the session",
    };

    /// <summary>A published background started from a process at Normal, in a job of its own.</summary>
    private sealed class Started
    {
        private readonly JobObject _job;
        private readonly LaunchedProcess _starter;

        private Started(JobObject job, LaunchedProcess starter)
        {
            _job = job;
            _starter = starter;
        }

        public int StarterId => _starter.Id;

        /// <summary>Starts one and waits until it serves its pipe and its record names it.</summary>
        public static async Task<Started> BackgroundAsync(string directory, string pipe, string label)
        {
            var job = JobObject.CreateKillOnClose();

            try
            {
                var environment = PublishedSlice.InheritedEnvironment();
                var report = Path.Combine(directory, label + ".txt");
                var homes = await PublishedBackground.HomesAsync();

                var starter = await JobLauncher.Start(
                    job,
                    Probe,
                    [
                        "run-at-normal", PublishedSlice.Executable, report,
                        Program.BackgroundArgument, BackgroundPipe.PipeArgument, pipe,
                        .. homes.Homes.Arguments,
                    ],
                    directory,
                    environment);

                _ = starter.StandardOutput.CopyToAsync(Stream.Null);
                _ = starter.StandardError.CopyToAsync(Stream.Null);

                var record = PublishedBackground.RecordFor([], pipe);
                var waited = Stopwatch.StartNew();

                while (!PipeState.HasFreeInstanceNow(pipe)
                    || await BackgroundRecord.ReadAsync(record) is not { Ended: null } state
                    || await ProbeReport.TryReadTextAsync(report) != state.ProcessId.ToString(CultureInfo.InvariantCulture))
                {
                    if (starter.HasExited || waited.Elapsed > TestDefaults.ProcessHang)
                    {
                        throw new InvalidOperationException(
                            $"The background of {label} did not come up in {waited.Elapsed}: its starter {(starter.HasExited ? $"ended with {starter.TryReadExitCode()}" : "runs")}, "
                            + $"and its report says '{await ProbeReport.TryReadTextAsync(report) ?? "<nothing>"}'.");
                    }

                    await Task.Delay(25);
                }

                Patience.WaitedFor("a published background that serves its pipe and has its record", waited.Elapsed);
                return new Started(job, starter);
            }
            catch
            {
                job.Dispose();
                throw;
            }
        }

        public IReadOnlyList<int> ProcessIds() => _job.ProcessIds();

        /// <summary>
        /// Ends the background and every process it started, its sessions' browsers among them, and waits until
        /// they are gone.
        /// </summary>
        public async Task<EndedTree> EndAsync()
        {
            var ended = await EndedTree.CloseAsync(_job);
            _starter.Dispose();

            return ended;
        }
    }
}
