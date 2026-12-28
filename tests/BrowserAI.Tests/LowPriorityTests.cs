// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Coordination;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using BrowserAI.TestProbe;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// BrowserAI and everything it starts run at Below Normal processor priority and at Low disk
/// (I/O) priority, whatever level the program that started BrowserAI has.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's requirement of 2026-12-25, in his words verbatim:</b> <i>"its
/// product should be build such that all ai driven browsers (the entire goal of the
/// project) and everything around them should run under low prio as part of the
/// product."</i> <i>Corrected 2026-12-28 (previously "The level is the build's choice, for his
/// review, and so is that BrowserAI's own processes keep the disk priority they were started
/// with.")</i>: he was asked, and chose the disk at Low for every part, in his words verbatim:
/// <i>"246 b - the risks is not there right? As it is already async not?"</i> The one process
/// that goes to Low later is a client's server, once it has answered its first tool list
/// (<see cref="AClientsServerLowersItsDiskPriorityOnceItHasAnsweredItsFirstToolList"/>), so every
/// arm that reads one has it list its tools first (<see cref="RelayAsync"/>).
/// </para>
/// <para>
/// <b>Every arm starts the product from a process at Normal in both</b>
/// (<see cref="LauncherProbe.RunAtNormalAsync"/>), because a child inherits both levels
/// and the suite can itself have been started low. What a process has is read by
/// <see cref="PriorityProbe"/>, whose declarations are the suite's own.
/// </para>
/// </remarks>
[NotInParallel(nameof(LowPriorityTests))]
internal sealed class LowPriorityTests
{
    /// <summary>
    /// How long a browser is left alone before its processes are read a second time.
    /// </summary>
    private static readonly TimeSpan Later = TimeSpan.FromSeconds(5);

    private static string Probe { get; } = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>
    /// With a Chromium and a Firefox open, each through a relay of its own, every process
    /// of the background's tree and of both relays' is at Below Normal and at Low disk
    /// priority or lower, BrowserAI's own as well as Node and the browsers: at once, some
    /// seconds later, and again after the background was ended and started anew.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryProcessAroundABrowserIsLowHoweverHighItsStarterIs()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();
        await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        PublishedSlice.EnsureFresh();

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

            readings.AddRange(ReadAll("at once", background, chromium, firefox));
            await Task.Delay(Later);
            readings.AddRange(ReadAll("later", background, chromium, firefox));

            // ⚠️ EVERY PROCESS OF IT, since 2026-12-26 (previously the starter alone): the sessions
            // below open the profiles its browsers had, and are destroyed with them.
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
            readings.AddRange(ReadAll("after a restart", background, chromium, firefox));

            // Before the relays go, so that no browser is left to a background that is ended.
            await Task.WhenAll(
                CallOkAsync(chromium.Client, SessionToolSurface.Destroy, Destroying(scratch.Path, "chromium")),
                CallOkAsync(firefox.Client, SessionToolSurface.Destroy, Destroying(scratch.Path, "firefox")));
        }
        finally
        {
            // Said and not asserted here, where a failure would stand in place of the arm's own.
            await SayAsync($"the last background: {await background.EndAsync()}");
            File.Delete(PublishedBackground.RecordFor(PublishedSlice.InheritedEnvironment(), [], pipe));
        }

        var table = string.Join(Environment.NewLine, readings);

        await SayAsync(table);

        // The starters are at Normal, or the arm would show inheritance and nothing else. A
        // starter's console host was made before the starter raised itself and is not asked.
        await Assert.That(readings.Where(reading => reading.IsAStarter && !reading.What.StartsWith("conhost", StringComparison.OrdinalIgnoreCase)).All(reading => reading.Level is { PriorityClass: PriorityProbe.Normal, Io: PriorityProbe.IoNormal })).IsTrue()
            .Because("each starter puts itself at Normal in both before it starts the product" + Environment.NewLine + table);

        // Both browsers were up at every moment, their GPU processes included.
        foreach (var moment in readings.GroupBy(reading => reading.Moment))
        {
            await Assert.That(moment.Count(reading => reading.What.StartsWith("chrome", StringComparison.OrdinalIgnoreCase))).IsGreaterThan(2)
                .Because($"a Chromium is up {moment.Key}{Environment.NewLine}{table}");
            await Assert.That(moment.Count(reading => reading.What.StartsWith("firefox", StringComparison.OrdinalIgnoreCase))).IsGreaterThan(2)
                .Because($"a Firefox is up {moment.Key}{Environment.NewLine}{table}");
            await Assert.That(moment.Any(reading => reading.What.Contains("gpu-process", StringComparison.Ordinal))).IsTrue()
                .Because($"Chromium's GPU process is up {moment.Key}{Environment.NewLine}{table}");
        }

        var wrong = readings.Where(reading => !reading.IsAStarter && !reading.IsAsDecided).ToList();

        await Assert.That(wrong.Count).IsEqualTo(0)
            .Because($"these run at another level than was decided:{Environment.NewLine}{string.Join(Environment.NewLine, wrong)}{Environment.NewLine}every reading:{Environment.NewLine}{table}");
    }

    /// <summary>
    /// A client's server has its processor priority lowered at once, and keeps the disk priority
    /// it was started with until it has answered its first <c>tools/list</c>; then it is at Low.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Because a client's first turn waits a second or two for the tools</b>, and a start at
    /// Low whose program is not in memory took up to three while other programs used the disk
    /// ([kb](../../kb/windows/processes.md#what-low-disk-priority-does-to-the-start-of-a-clients-server----measured-2026-12-28)).
    /// </para>
    /// <para>
    /// <b>The handshake is answered before the first reading</b>, so the server is past the
    /// moment in which every other start lowers its disk priority. The server that is never
    /// asked for its list is <c>RelayTests.ARelayThatIsNeverAskedForItsToolsLowersItsDiskPriorityAtTheBound</c>,
    /// on a clock the arm moves.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AClientsServerLowersItsDiskPriorityOnceItHasAnsweredItsFirstToolList()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("priority-first-list");

        await using var relay = await RelayAsync(scratch.Path, PublishedBackground.NewPipeName(), "relay", listsTools: false);
        var server = relay.ServerId();

        await Assert.That(PriorityProbe.Read(server)?.ToString()).IsEqualTo("BelowNormal/Normal")
            .Because("it has answered the handshake and no tool list yet");

        _ = await relay.Client.RoundTripAsync("tools/list", new JsonObject());

        await Assert.That(await OnceItsDiskIsLowAsync(server)).IsEqualTo("BelowNormal/Low");
    }

    /// <summary>
    /// A BrowserAI process puts itself at Below Normal and at Low disk priority from Normal,
    /// and one that was started lower stays where it is and holds what it starts there as
    /// well; and each is back where it was after a hand-over, which it makes at Normal in both.
    /// </summary>
    /// <returns>The assertion task.</returns>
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
    /// A client's server that hands something on before its disk priority was lowered has it back
    /// afterwards, one that is told to lower it in the middle of a hand-over does so when that is
    /// over, and the second step raises nothing.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheTwoStepsOfAClientsServerLeaveAHandOverAtNormalAndRaiseNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("priority-two-steps");
        using var job = JobObject.CreateKillOnClose();

        await Assert.That(await ProbeSaysAsync(job, scratch.Path, "lower-in-two-steps"))
            .IsEqualTo(
                "after the first step BelowNormal/Normal, Normal/Normal in a hand-over and BelowNormal/Normal after it; "
                + "the second step in a hand-over 0 Normal/Normal and BelowNormal/Low after it; "
                + "again from VeryLow 0 BelowNormal/VeryLow");
    }

    /// <summary>
    /// A probe's report that cannot be opened yet is waited for, as one that is not there yet is.
    /// </summary>
    /// <remarks>
    /// The probe moves its report into place, so it is whole once its name is there, and a read
    /// can still be refused while the move or another program has it open.
    /// <see cref="AProcessLowersItselfAndNeverRaisesItself"/> was red once on that, in a full run
    /// of 2026-12-27: <i>"The process cannot access the file"</i>. Which of the two held it is not
    /// known. The report is held here with no sharing, so the first look is refused whatever the
    /// machine does.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AReportThatIsStillHeldIsWaitedFor()
    {
        using var scratch = await ScratchDirectory.CreateAsync("priority-held-report");
        var report = Path.Combine(scratch.Path, "report.txt");
        await File.WriteAllTextAsync(report, "Normal/Normal");

        Task<string> reading;

        await using (new FileStream(report, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 1, FileOptions.Asynchronous))
        {
            // Its first look is made before it returns.
            reading = SaidAsync(null, report);
        }

        await Assert.That(await reading).IsEqualTo("Normal/Normal");
    }

    /// <summary>
    /// A process in the job the product starts a browser's tree in is at Low disk priority,
    /// and keeps Below Normal when it asks for more, while Windows tells it that it got what it
    /// asked for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The second job is the control</b>: the same probe in a job without the limit gets
    /// what it asks for, so the first answer is the job's doing and not the probe's. Both are
    /// started by a process at Normal in both, so the Low disk priority is the launcher's doing
    /// and not inherited.
    /// </para>
    /// <para>
    /// <b>The level is read from outside once the launch has returned</b>, because the launcher
    /// sets the disk priority right after the start, and the probe raises itself only after that.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A program the product only hands to the person's shell runs at Normal in both, and the
    /// process that handed it over is low again afterwards.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The way a person's start opens the settings page in a browser that is not
    /// running</b>, with a program of the suite's in the browser's place: the call is the
    /// product's own (<c>ShellInterop.HandOver</c>), and the shell starts what it is handed
    /// as the caller's child. The program is a copy of the probe marked as a program with no
    /// console, on a desktop nobody sees.
    /// </para>
    /// <para>
    /// <b>What this cannot show</b>: a browser that is already running takes the address over
    /// and nothing is started, and a folder is opened by the Explorer that runs already.
    /// Neither has anything to inherit, and neither is started here, because both would be on
    /// the person's screen.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A program the product hands to the person's shell works in the person's own folder, and
    /// not in the one BrowserAI was started in.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The Start Menu and the installer start BrowserAI in its program
    /// folder, a Firefox that opened the page kept that folder for as long as it stayed open, and
    /// an update has to rename it. The program and the call are those of
    /// <see cref="AProgramHandedToThePersonsShellKeepsNormal"/>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// Velopack's updater runs at Normal, and the background that starts it is low again
    /// afterwards.
    /// </summary>
    /// <remarks>
    /// <b>An update's hooks take the updater's class</b>: Velopack starts them with no priority
    /// of their own, read at 1.2.161 (<c>process_win.rs</c>, <c>run_process</c>), and ends each
    /// after 15 s. The updater here is a copy of the probe, started by Velopack's own code
    /// through the product's client, and nothing is applied.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// The installer's hooks run before a start lowers itself, and everything else it can turn
    /// out to be comes behind it, with its disk priority unless it is a client's server.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Read from <c>Main</c>'s own text</b>, because a hook's process ends inside the call
    /// that serves it, and a hook that really ran would register the machine's clients. A hook
    /// lasts seconds, a person waits for it, and Velopack ends one that takes too long, so it
    /// keeps the priority the installer has.
    /// </para>
    /// <para>
    /// <b>Its two controls are the two ways it can go wrong</b>: the lowering moved in front of
    /// the hooks, and a mode that is chosen before the lowering.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheHooksKeepTheirPriorityAndEveryOtherStartLowersItself()
    {
        const string Hooks = "await VelopackStartup.RunAndServeLifecycleHooksAsync(";
        const string Lowering = "ProcessPriority.Lower(theDiskToo: !IsAClientsServer(args));";

        var program = RepositoryLayout.ProductSourceFiles.Single(file => file.FullName.EndsWith(Path.Combine("src", "BrowserAI", "Program.cs"), StringComparison.OrdinalIgnoreCase));
        var code = await RepositoryLayout.ReadCodeAsync(program);
        var start = code.IndexOf("private static async Task<int> Main(string[] args)", StringComparison.Ordinal);
        var main = code[start..code.IndexOf("\n    }\n", start, StringComparison.Ordinal)];

        await Assert.That(outOfOrder(main)).IsEqualTo(string.Empty);

        // Moved in front of the hooks, and behind the first choice of a mode.
        await Assert.That(outOfOrder(main.Replace(Lowering, string.Empty, StringComparison.Ordinal).Replace("args ??= [];", Lowering, StringComparison.Ordinal)))
            .IsEqualTo("the hooks run after the lowering");
        await Assert.That(outOfOrder(main.Replace(Lowering, "if (ServesStdio(args)) { return 0; } " + Lowering, StringComparison.Ordinal)))
            .IsEqualTo("a start can end or choose its mode before the lowering");
        await Assert.That(outOfOrder(main.Replace(Lowering, string.Empty, StringComparison.Ordinal))).IsEqualTo("nothing lowers the start");

        // A client's server and no other start: a background or a sweep that was handed the
        // server's argument as well would otherwise never have its disk priority lowered.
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

    /// <summary>Writes a line into the arm's own output.</summary>
    /// <param name="line">The line.</param>
    /// <returns>The write.</returns>
    private static Task SayAsync(string line) => TestContext.Current?.OutputWriter.WriteLineAsync(line) ?? Task.CompletedTask;

    /// <summary>Marks a copy of the probe as a program that has no console.</summary>
    /// <param name="executable">The copy.</param>
    /// <returns>The same path.</returns>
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

    /// <summary>Runs one mode of the priority probe in a job and answers its report.</summary>
    /// <param name="job">The job.</param>
    /// <param name="directory">Where the report goes.</param>
    /// <param name="mode">The mode.</param>
    /// <returns>What it wrote.</returns>
    private static async Task<string> ProbeSaysAsync(JobObject job, string directory, string mode)
    {
        var report = Path.Combine(directory, $"{mode}-{Guid.NewGuid():N}.txt");

        using var probe = await JobLauncher.Start(job, Probe, [mode, report], directory, PublishedSlice.InheritedEnvironment());

        return await SaidAsync(probe, report);
    }

    /// <summary>Waits for a probe's report and answers it.</summary>
    /// <param name="probe">The probe, or <see langword="null"/> when the arm holds no handle to it.</param>
    /// <param name="report">Its report.</param>
    /// <returns>What it wrote.</returns>
    private static async Task<string> SaidAsync(LaunchedProcess? probe, string report)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            if (await ProbeReport.TryReadTextAsync(report) is { } text)
            {
                return text;
            }

            if (probe?.HasExited is true && !File.Exists(report))
            {
                using var said = new StreamReader(probe.StandardError);

                throw new InvalidOperationException($"The probe ended with {probe.TryReadExitCode()} and wrote no {Path.GetFileName(report)}: {await said.ReadToEndAsync()}");
            }

            if (waited.Elapsed > TestDefaults.ProcessHang)
            {
                throw new TimeoutException($"No {Path.GetFileName(report)} that can be read after {waited.Elapsed}.");
            }

            await Task.Delay(25);
        }
    }

    /// <summary>One process at one moment.</summary>
    /// <param name="Moment">When it was read, in words.</param>
    /// <param name="Tree">Whose tree it is in.</param>
    /// <param name="ProcessId">Its pid.</param>
    /// <param name="What">Its image, and the role on its command line.</param>
    /// <param name="Level">Its two levels.</param>
    /// <param name="IsAStarter">Whether it is the suite's own starter, or that starter's console.</param>
    private sealed record Reading(string Moment, string Tree, int ProcessId, string What, PriorityProbe.Level Level, bool IsAStarter)
    {
        /// <summary>
        /// Whether it is at the level decided for it: Below Normal and Low, which is what a
        /// BrowserAI has that a process at Normal started, and that or lower for everything it
        /// started.
        /// </summary>
        /// <remarks>
        /// <i>Corrected 2026-12-28 (previously "A console host is asked for its class alone:
        /// Windows makes Node's in Node's first moment, which can be before BrowserAI has set
        /// Node's disk priority")</i>: Node inherits Low from the background, so its console
        /// host has it whenever Windows makes it.
        /// </remarks>
        public bool IsAsDecided =>
            What.StartsWith("BrowserAI", StringComparison.OrdinalIgnoreCase) ? Level is { PriorityClass: PriorityProbe.BelowNormal, Io: PriorityProbe.IoLow }
            : Level.IsLow;

        /// <inheritdoc />
        public override string ToString() =>
            string.Create(CultureInfo.InvariantCulture, $"{Moment} | {Tree} | {ProcessId} | {What} | {Level}{(IsAStarter ? " | the suite's starter" : string.Empty)}");
    }

    /// <summary>Reads every process of three trees.</summary>
    /// <param name="moment">When, in words.</param>
    /// <param name="background">The background.</param>
    /// <param name="chromium">The relay whose session is a Chromium.</param>
    /// <param name="firefox">The relay whose session is a Firefox.</param>
    /// <returns>The readings.</returns>
    private static IEnumerable<Reading> ReadAll(string moment, Started background, RelayStart chromium, RelayStart firefox) =>
        ReadTree(moment, "background", background.StarterId, background.ProcessIds())
            .Concat(ReadTree(moment, "relay", chromium.Client.ProcessId, chromium.Client.JobProcessIds()))
            .Concat(ReadTree(moment, "relay", firefox.Client.ProcessId, firefox.Client.JobProcessIds()));

    /// <summary>Reads every process of one tree.</summary>
    /// <param name="moment">When, in words.</param>
    /// <param name="tree">Whose tree it is.</param>
    /// <param name="starter">The suite's starter in it.</param>
    /// <param name="processIds">The members of the tree's job.</param>
    /// <returns>The readings, without a process that went meanwhile.</returns>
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

    /// <summary>What a process's command line says it is for, where it says so.</summary>
    /// <param name="processId">The process.</param>
    /// <returns>The role, opening with a space, or an empty string.</returns>
    private static string RoleOf(int processId)
    {
        var words = (ProcessCommandLine.Of(processId) ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var type = words.FirstOrDefault(word => word.StartsWith("--type=", StringComparison.Ordinal))
            ?? words.FirstOrDefault(word => word is Program.BackgroundArgument or Program.McpArgument)
            ?? (words.Contains("-contentproc") ? words[^1] : null);

        return type is null ? string.Empty : " " + type;
    }

    /// <summary>A relay, and the pid of the starter it runs under.</summary>
    /// <param name="Client">The client that speaks to it, whose process is the starter.</param>
    private sealed record RelayStart(RawStdioClient Client) : IAsyncDisposable
    {
        /// <summary>The pid of the server under that starter.</summary>
        /// <returns>The pid.</returns>
        public int ServerId() => Client.JobProcessIds().Single(static processId => RoleOf(processId) == " " + Program.McpArgument && ProcessCommandLine.ImagePathOf(processId) is { } image && string.Equals(image, PublishedSlice.Executable, StringComparison.OrdinalIgnoreCase));

        /// <inheritdoc />
        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }

    /// <summary>
    /// Starts a relay from a process at Normal, shakes hands with it, and has it list its tools
    /// and lower its disk priority behind that, unless the arm is about the moment before.
    /// </summary>
    /// <param name="directory">Its working directory.</param>
    /// <param name="pipe">The background's pipe.</param>
    /// <param name="label">A word for the starter's report.</param>
    /// <param name="listsTools">Whether the client asks for the tool list, as a real one does.</param>
    /// <returns>The relay.</returns>
    private static async Task<RelayStart> RelayAsync(string directory, string pipe, string label, bool listsTools = true)
    {
        var client = await RawStdioClient.StartAsync(
            Probe,
            ["run-at-normal", PublishedSlice.Executable, Path.Combine(directory, label + ".txt"), Program.McpArgument, BackgroundPipe.PipeArgument, pipe],
            directory,
            PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion, listsTools);

        var relay = new RelayStart(client);

        if (listsTools)
        {
            _ = await OnceItsDiskIsLowAsync(relay.ServerId());
        }

        return relay;
    }

    /// <summary>
    /// Reads a process until it is at Low disk priority or lower: a server lowers its own just
    /// behind an answer, so whoever has read the answer can be there first.
    /// </summary>
    /// <param name="processId">The process.</param>
    /// <returns>Its levels.</returns>
    /// <exception cref="TimeoutException">It never was.</exception>
    private static async Task<string> OnceItsDiskIsLowAsync(int processId)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            var level = PriorityProbe.Read(processId) ?? throw new InvalidOperationException($"Process {processId.ToString(CultureInfo.InvariantCulture)} has gone.");

            if (level.Io <= PriorityProbe.IoLow)
            {
                return level.ToString();
            }

            if (waited.Elapsed > TestDefaults.InProcessHang)
            {
                throw new TimeoutException($"Process {processId.ToString(CultureInfo.InvariantCulture)} is still at {level} after {waited.Elapsed}.");
            }

            await Task.Delay(25);
        }
    }

    /// <summary>Opens or resumes a session and brings its browser up on a page.</summary>
    /// <param name="client">The relay.</param>
    /// <param name="root">The scratch the session is under.</param>
    /// <param name="browser">Which browser, and the session's folder name.</param>
    /// <param name="tool">The tool that opens it.</param>
    /// <returns>A task that ends once the page is up.</returns>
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

        await CallOkAsync(client, tool, opening);
        await CallOkAsync(client, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html," + Uri.EscapeDataString("<title>low</title><h1>low</h1>"),
            ["session"] = session,
            ["why"] = "the suite bringing a browser up to read its processes' priority",
        });
    }

    /// <summary>The arguments that destroy a session of the arm's.</summary>
    /// <param name="root">The scratch the session is under.</param>
    /// <param name="browser">Its folder name.</param>
    /// <returns>The arguments.</returns>
    private static JsonObject Destroying(string root, string browser) => new()
    {
        ["directory"] = Path.Combine(root, browser),
        ["why"] = "the suite done with the session",
    };

    /// <summary>Calls a tool and requires it to succeed.</summary>
    /// <param name="client">The relay.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>A task that ends with the answer.</returns>
    private static async Task CallOkAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var result = await client.RoundTripAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });

        if ((bool?)result["isError"] is true)
        {
            throw new InvalidOperationException($"'{tool}' was refused: {result.ToJsonString()}{Environment.NewLine}{client.StandardErrorSoFar()}");
        }
    }

    /// <summary>A published background started from a process at Normal, in a job of the arm's own.</summary>
    private sealed class Started
    {
        private readonly JobObject _job;
        private readonly LaunchedProcess _starter;

        private Started(JobObject job, LaunchedProcess starter)
        {
            _job = job;
            _starter = starter;
        }

        /// <summary>The starter's pid.</summary>
        public int StarterId => _starter.Id;

        /// <summary>Starts one and waits until it serves its pipe and its record names it.</summary>
        /// <param name="directory">Its working directory.</param>
        /// <param name="pipe">The pipe it serves.</param>
        /// <param name="label">A word for the starter's report.</param>
        /// <returns>The background.</returns>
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

                var record = PublishedBackground.RecordFor(environment, [], pipe);
                var waited = Stopwatch.StartNew();

                while (!NamedPipes.HasFreeInstanceNow(pipe)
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

                return new Started(job, starter);
            }
            catch
            {
                job.Dispose();
                throw;
            }
        }

        /// <summary>Every process in its job.</summary>
        /// <returns>The pids.</returns>
        public IReadOnlyList<int> ProcessIds() => _job.ProcessIds();

        /// <summary>Ends the background and every process it started, its sessions' browsers among them, and waits until they are gone.</summary>
        /// <returns>What was in its job, how long the last of it took to go, and what is left.</returns>
        public async Task<EndedTree> EndAsync()
        {
            var ended = await EndedTree.CloseAsync(_job);
            _starter.Dispose();

            return ended;
        }
    }
}
