// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Reflection;
using BrowserAI.Hosting;
using BrowserAI.Logging;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// Asserts the process log's durability properties at process scope, which is
/// the only scope at which they are true.
/// </summary>
internal sealed partial class ProcessLogTests
{
    /// <summary>
    /// Disposing the stack actually closes the file.
    /// </summary>
    /// <remarks>
    /// <b>It did not, and the claim that it did was in the code.</b> Measured
    /// 2026-08-16: <c>LoggerFactory.Dispose()</c> never calls <c>Dispose</c> on a
    /// provider <i>instance</i> handed to <c>AddProvider</c> -- a container does
    /// not dispose what it did not create -- so the rolling handle outlived every
    /// disposal and the log could not be opened exclusively afterwards. Harmless
    /// in <c>Main</c>, which exits immediately; found by the first short-lived
    /// caller that opened a log and then read it back, which is a Velopack hook.
    /// Planting the old body back turns this red at the exclusive open.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task DisposingTheProcessLogReleasesTheFileHandle()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-handle");

        string? file;

        using (var log = ProcessLog.Create(new LocalAppDataPaths(scratch.Path), LogLevel.Information))
        {
            var logger = log.Factory.CreateLogger("BrowserAI.Test");

            ProcessLogProbe.Wrote(logger, nameof(DisposingTheProcessLogReleasesTheFileHandle));
            file = log.CurrentFile;
        }

        await Assert.That(file).IsNotNull();

        // FileShare.None is the assertion: it succeeds only when nothing at all
        // holds the file, which is exactly the property being claimed.
        await using var exclusive = new FileStream(file!, FileMode.Open, FileAccess.Read, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous);

        await Assert.That(exclusive.Length).IsGreaterThan(0);
    }

    [Test]
    public async Task TwoConsecutiveRunsBothAppearInTheProcessLog()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-append");

        var first = await ProbeProcess.RunAsync("log-once", scratch.Path, "first-run-marker");
        var second = await ProbeProcess.RunAsync("log-once", scratch.Path, "second-run-marker");

        await Assert.That(first.ExitCode).IsEqualTo(0);
        await Assert.That(second.ExitCode).IsEqualTo(0);

        // The failure this prevents: a sink that truncates on start has deleted
        // the previous crash by the time anyone looks, and with ~100 concurrent
        // processes a start is the most common event there is.
        var log = await ProbeProcess.ReadProcessLogAsync(scratch.Path);
        await Assert.That(log).Contains("first-run-marker");
        await Assert.That(log).Contains("second-run-marker");
    }

    [Test]
    public async Task AnUnhandledExceptionStillLeavesItsLastLogLineOnDisk()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-crash");

        var result = await ProbeProcess.RunAsync("crash", scratch.Path);

        // An unhandled exception is not guaranteed to unwind the stack, so the
        // probe's ProcessLog is never disposed. Anything on disk got there
        // because a record is flushed as it is written and because the
        // UnhandledException handler ran, not because a finally block did.
        await Assert.That(result.ExitCode).IsNotEqualTo(0);

        var log = await ProbeProcess.ReadProcessLogAsync(scratch.Path);
        await Assert.That(log).Contains("about to throw");
        await Assert.That(log).Contains("Unhandled exception reached the process boundary");
        await Assert.That(log).Contains("Deliberate unhandled exception from the crash probe.");
    }

    [Test]
    public async Task NothingIsWrittenToStdoutByTheLoggingStack()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-stdout");

        var result = await ProbeProcess.RunAsync("log-once", scratch.Path, "stdout-must-stay-empty");

        // LogToStandardErrorThreshold is set to the lowest level that exists,
        // so no severity has a path to stdout. stdout is the protocol channel;
        // one stray Information record corrupts a JSON-RPC frame.
        await Assert.That(result.StandardOutput).IsEmpty();
        await Assert.That(result.StandardError).Contains("stdout-must-stay-empty");
    }

    [Test]
    public async Task TheReclaimPassIsItselfATestAndReportsWhatItCouldNotTake()
    {
        // [testing]: "The pass is itself a test. It runs the same reclaim the
        // product performs, so a defect in reclaim shows up as a suite that
        // cannot start clean -- which is a louder signal than a sweep that
        // quietly finds nothing." The pass ran and nothing asserted that it had
        // until 2026-08-17, which is the exact shape the sentence warns about:
        // a sweep whose silence is indistinguishable from its success.
        var root = await ScratchRoot.PathAsync();

        await Assert.That(ScratchRoot.HasReclaimed).IsTrue();
        await Assert.That(Directory.Exists(root)).IsTrue();

        // Nothing survived it. A non-empty list is a previous run's leak and
        // names every node -- which is what switching the pass onto TreeDelete
        // bought, because the framework primitive names one node where the
        // per-node walk names all of them.
        await Assert.That(string.Join(Environment.NewLine, ScratchRoot.LastPassSurvivors)).IsEmpty();

        // Idempotent, which is the property that lets it run before anything
        // else without being ordered against anything. Asking again neither
        // re-runs it nor deletes what this run has since created.
        using var mine = await ScratchDirectory.CreateAsync("reclaim-is-idempotent");
        await File.WriteAllTextAsync(Path.Combine(mine.Path, "written-after-the-pass.txt"), "still here");

        await Assert.That(await ScratchRoot.PathAsync()).IsEqualTo(root);
        await Assert.That(File.Exists(Path.Combine(mine.Path, "written-after-the-pass.txt"))).IsTrue();
    }

    /// <summary>
    /// The spawn record ends a process a previous run left running, and refuses
    /// to touch a pid whose creation time has moved.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the bullet of the reclaim pass that had no input.</b>
    /// [Testing](../../internals/TESTING.md#testing-a-hard-requirement-and-the-release-gate) asks that <i>anything
    /// the previous run recorded is terminated by <c>(pid,
    /// creationFileTime)</c> from its own spawn record</i>; nothing wrote a
    /// record until 2026-08-19, so a run killed mid-test left a process the next
    /// run could not identify -- only a directory it could not delete, reported
    /// as a locked file and not as a live process.
    /// </para>
    /// <para>
    /// ⚠️ <b>The second line of the record is this test host's own pid with a
    /// creation time that is deliberately wrong, and that is the assertion the
    /// whole mechanism turns on.</b> A pid Windows has recycled belongs to
    /// something else -- plausibly the developer's editor -- so a reclaim that
    /// acted on the number alone would end it. If this code ever regressed to
    /// matching on pid, the run would die here instead of failing here, which is
    /// the loudest possible form of red.
    /// </para>
    /// <para>
    /// <b>The record it reads is the test's own file, not the suite's.</b> The
    /// real one has already been consumed by the pass that ran before any test
    /// did, and a test that rewrote it would be arranging state for whatever
    /// runs next.
    /// </para>
    /// <para>
    /// ⚠️ <b>Every row here is owned by a process that is provably gone, and that
    /// is deliberate (2026-08-29).</b> Since the owner column exists, a row is
    /// only ever judged on its subject once its owner has been shown not to be
    /// running -- so a test about the <i>subject</i> check has to get past the
    /// owner check first. The three arms that follow are unchanged in what they
    /// assert; the owner is arranged, not asserted. The owner check has its own
    /// tests either side of this one.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheSpawnRecordEndsAPreviousRunsProcessAndSkipsARecycledPid()
    {
        using var scratch = await ScratchDirectory.CreateAsync("spawn-record");
        var record = Path.Combine(scratch.Path, "spawn-record.txt");
        var probe = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");
        var session = Directory.CreateDirectory(Path.Combine(scratch.Path, "held")).FullName;
        var ready = Path.Combine(scratch.Path, "gate.json");

        // Contained as well as recorded: if an assertion below throws, the job
        // takes the probe with it instead of leaving the thing this test is
        // about to prove can be cleaned up.
        using (var scope = new JobObjectScope())
        {
            var started = await scope.LaunchAsync(probe, AppContext.BaseDirectory, "session-hold-gate", session, ready);
            _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

            var created = ProcessIdentity.CreationTimeOf(started.Id);
            var mine = ProcessIdentity.CreationTimeOf(Environment.ProcessId);

            await Assert.That(ProcessIdentity.IsAlive(started.Id, created)).IsTrue();

            // 2147483646 is not a multiple of four, so Windows can never have
            // issued it as a pid: an owner spelled with it is provably not
            // running, whatever else is on this machine.
            var ownedByNobody = $"{int.MaxValue - 1}@{created}";

            await File.WriteAllLinesAsync(record,
            [
                $"{started.Id}@{created} {ownedByNobody}",

                // The pid is real and running; the creation time is not its own.
                // Nothing may happen to it.
                $"{Environment.ProcessId}@{mine + 1} {ownedByNobody}",

                // A pid that named a process once and does not now.
                $"{int.MaxValue - 1}@{created} {ownedByNobody}",
            ]);

            var report = await SpawnRecord.ReclaimAsync(record);

            await Assert.That(report.Count).IsEqualTo(3).Because(string.Join(" | ", report));
            await Assert.That(report.Count(line => line.StartsWith("terminated ", StringComparison.Ordinal))).IsEqualTo(1)
                .Because(string.Join(" | ", report));
            await Assert.That(report.Count(line => line.StartsWith("skipped ", StringComparison.Ordinal))).IsEqualTo(2)
                .Because(string.Join(" | ", report));

            // The recorded process is gone, and the one whose identity did not
            // match is not -- which is this process, still executing.
            await Assert.That(ProcessIdentity.IsAlive(started.Id, created)).IsFalse();
            await Assert.That(ProcessIdentity.IsAlive(Environment.ProcessId, mine)).IsTrue();

            // Emptied, so a second reclaim of the same file is a no-op and
            // not a second pass over pids that now belong to somebody else.
            await Assert.That(await File.ReadAllTextAsync(record)).IsEmpty();
            await Assert.That((await SpawnRecord.ReclaimAsync(record)).Count).IsEqualTo(0);
        }

        // And the live suite really does write one, which is the half a
        // test-owned file cannot show: every process this run has launched went
        // through the same call.
        await Assert.That(SpawnRecord.Path).EndsWith("spawn-record.txt");
    }

    /// <summary>
    /// A row whose owner is still running survives a reclaim run from somewhere
    /// else, and so does the process it names.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>This is the 18-of-18, in one test.</b> Measured 2026-08-29 and
    /// written up as [QUESTIONS §8a](../../internals/QUESTIONS.md): the reclaim pass runs
    /// on first use of a scratch root <i>in each process</i>, and it used to
    /// terminate every recorded pid that was still that process -- so a second
    /// harness process reading a <b>live</b> run's record ended that run's
    /// browsers, probes and slices with exit code 1 and then deleted the scratch
    /// tree they were using. Eighteen launches, eighteen kills, and the shape it
    /// left behind was point-for-point the silent Chromium death that had cost
    /// two rigs and eighty launches to not explain.
    /// </para>
    /// <para>
    /// <b>The victim is a probe and not a browser, and that is not a
    /// weakening.</b> What the old pass did to a browser it did through
    /// <c>TerminateProcess</c> on a pid it read out of a file, which is the same
    /// call against the same kind of handle whatever the image is. A browser here
    /// would cost seconds and a provisioned tree to assert nothing extra.
    /// </para>
    /// <para>
    /// <b>Both halves of (b) are asserted, because the row matters as much as the
    /// process.</b> A pass that spared the process and still blanked the file
    /// would leave the live run with nothing naming its own children -- so the day
    /// that run really was killed, the recovery this whole mechanism exists for
    /// would be gone. The row must be written back verbatim.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARowOwnedByALiveProcessSurvivesAReclaimRunFromSomewhereElse()
    {
        using var scratch = await ScratchDirectory.CreateAsync("spawn-record-live-owner");
        var record = Path.Combine(scratch.Path, "spawn-record.txt");

        using var scope = new JobObjectScope();

        // The owner stands in for the other harness process, mid-run. It has to
        // be a real live process that is NOT this one: this process is spared by
        // the identity comparison alone, so using it would leave the liveness
        // half of the check unexercised.
        var (ownerId, ownerCreated) = await HeldProbeAsync(scope, scratch.Path, "owner");

        // And this is what that run started -- the row the second pass reads.
        var (victimId, victimCreated) = await HeldProbeAsync(scope, scratch.Path, "victim");

        var row = $"{victimId}@{victimCreated} {ownerId}@{ownerCreated}";
        await File.WriteAllLinesAsync(record, [row]);

        var report = await SpawnRecord.ReclaimAsync(record);

        // THE ASSERTION, and it is a process and not a message: with the
        // owner column absent this process is dead here, exit code 1, 18 times
        // out of 18.
        await Assert.That(ProcessIdentity.IsAlive(victimId, victimCreated)).IsTrue()
            .Because(string.Join(" | ", report));

        await Assert.That(report.Count).IsEqualTo(1).Because(string.Join(" | ", report));
        await Assert.That(report[0]).StartsWith("left alone ");

        // The owner is untouched as well: the pass acts on subjects, and a row
        // it declined must not have cost the run that wrote it anything at all.
        await Assert.That(ProcessIdentity.IsAlive(ownerId, ownerCreated)).IsTrue();

        // And the row is still there, byte for byte, for the owner's own next
        // run to honour.
        await Assert.That((await File.ReadAllTextAsync(record)).Trim()).IsEqualTo(row);
    }

    /// <summary>
    /// A row whose owner is gone is still reclaimed -- which is the job the pass
    /// exists for, and the thing the owner column must not cost it.
    /// </summary>
    /// <remarks>
    /// <b>The owner here was alive and was killed</b>, and not a number
    /// that never named anything, because that is the case the recovery is
    /// <i>for</i>: a run cut short by a failed assertion taking its host with it,
    /// a debugger detached, a session limit. Its job object closed when it died,
    /// so anything of its still running is an orphan and nothing else on the
    /// machine will ever end it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARowWhoseOwnerIsGoneIsStillReclaimed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("spawn-record-dead-owner");
        var record = Path.Combine(scratch.Path, "spawn-record.txt");

        using var scope = new JobObjectScope();

        var (ownerId, ownerCreated) = await HeldProbeAsync(scope, scratch.Path, "owner");
        var (orphanId, orphanCreated) = await HeldProbeAsync(scope, scratch.Path, "orphan");

        // The run dies. Waited out, not assumed, because TerminateProcess
        // only asks and a pass that read the owner a millisecond early would be
        // asserting the opposite of what this test is about.
        ProcessIdentity.Terminate(ownerId, ownerCreated);

        await Assert.That(await ProcessIdentity.WaitUntilGoneAsync(ownerId, ownerCreated, TestDefaults.ProcessHang))
            .IsTrue();

        await File.WriteAllLinesAsync(record,
            [$"{orphanId}@{orphanCreated} {ownerId}@{ownerCreated}"]);

        var report = await SpawnRecord.ReclaimAsync(record);

        await Assert.That(report.Count).IsEqualTo(1).Because(string.Join(" | ", report));
        await Assert.That(report[0]).StartsWith("terminated ");
        await Assert.That(ProcessIdentity.IsAlive(orphanId, orphanCreated)).IsFalse();

        // Acted on, so dropped: a row that has been honoured must not be read
        // again by the next pass, when its pid may belong to somebody else.
        await Assert.That(await File.ReadAllTextAsync(record)).IsEmpty();
    }

    /// <summary>
    /// A pass that ended something says so in the process log, naming the
    /// process, the exit code and the record it was honouring -- and a pass that
    /// ended nothing says nothing at all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Direction (d) of [QUESTIONS §8a](../../internals/QUESTIONS.md), taken
    /// 2026-08-29.</b> The pass's whole account of itself used to be
    /// <see cref="ScratchRoot.LastPassReport"/>, an in-memory list of which only
    /// a <i>survivor</i> reached the coverage block -- so a reclaim that succeeded
    /// left no trace anywhere. That is the reason nothing can say which
    /// terminator fired on 2026-08-26, and the reason an exit code of 1 was worth
    /// two rigs.
    /// </para>
    /// <para>
    /// <b>Both directions in one run, against one read of one file.</b> A test
    /// that only watched the record appear would pass just as well against a pass
    /// that announced unconditionally, which would put a line in the machine's
    /// log on every start of every run and take the grep with it. The two record
    /// paths differ, so the presence of one and the absence of the other are the
    /// same reader answering about the same log.
    /// </para>
    /// <para>
    /// <b>Scoped to this host's whole identity</b> -- <c>(pid, creationFileTime)</c>,
    /// through <see cref="ProcessLogRecords"/>: the log is machine-wide and every
    /// BrowserAI on the box appends to it, so an unscoped read is answerable by
    /// somebody else's history, and a pid-scoped one by a stranger who wore this
    /// number inside the log's thirty-day window.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATerminatingPassAnnouncesItselfInTheProcessLogAndAPassThatEndedNothingStaysSilent()
    {
        using var scratch = await ScratchDirectory.CreateAsync("spawn-record-announce");
        var silent = Path.Combine(scratch.Path, "ended-nothing.txt");
        var loud = Path.Combine(scratch.Path, "ended-something.txt");

        using var scope = new JobObjectScope();

        var (ownerId, ownerCreated) = await HeldProbeAsync(scope, scratch.Path, "owner");
        var (orphanId, orphanCreated) = await HeldProbeAsync(scope, scratch.Path, "orphan");

        ProcessIdentity.Terminate(ownerId, ownerCreated);

        await Assert.That(await ProcessIdentity.WaitUntilGoneAsync(ownerId, ownerCreated, TestDefaults.ProcessHang))
            .IsTrue();

        // A pass with nothing to end: an owner that is gone and a subject that is
        // gone with it, which is what the healthy machine's record looks like.
        await File.WriteAllLinesAsync(silent,
            [$"{int.MaxValue - 1}@{ownerCreated} {ownerId}@{ownerCreated}"]);

        var quiet = await SpawnRecord.ReclaimAsync(silent);

        await Assert.That(quiet.Count).IsEqualTo(1).Because(string.Join(" | ", quiet));
        await Assert.That(quiet[0]).StartsWith("skipped ");

        await File.WriteAllLinesAsync(loud,
            [$"{orphanId}@{orphanCreated} {ownerId}@{ownerCreated}"]);

        var acted = await SpawnRecord.ReclaimAsync(loud);

        await Assert.That(acted[0]).StartsWith("terminated ").Because(string.Join(" | ", acted));

        var records = await ProcessLogRecords.ForAsync(
            Environment.ProcessId,
            ProcessIdentity.CreationTimeOf(Environment.ProcessId));

        // Every question the next investigation will ask, answered in the line
        // it will find: which process, whose it was, what it was handed, and on
        // whose authority.
        await Assert.That(records).Contains($"{orphanId}@{orphanCreated}");
        await Assert.That(records).Contains($"{ownerId}@{ownerCreated}");
        await Assert.That(records).Contains($"exit code {ProcessIdentity.TerminationExitCode}");
        await Assert.That(records).Contains(loud);

        // And the pass that ended nothing is nowhere in it.
        await Assert.That(records).DoesNotContain(silent);
    }

    /// <summary>
    /// A record wearing this pid but a different creation time belongs to a
    /// stranger, and the reader does not return it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Taken 2026-08-29, at the maintainer's decision.</b>
    /// <see cref="ProcessLogRecords"/> matched
    /// <c>"  pid=&lt;n&gt;@"</c> -- the pid alone, with the creation FILETIME
    /// behind the <c>@</c> read past and never compared -- while its own remarks
    /// said a bare pid does not identify a writer. The log is machine-wide and
    /// kept for thirty days, and Windows reuses pids well inside that window, so
    /// the scope was answerable by whoever last wore the number. <b>Demonstrated
    /// live</b> while the reclaim test above was being planted red: a read scoped
    /// to the live test host's pid came back holding records written on 2026-08-24
    /// by somebody else.
    /// </para>
    /// <para>
    /// <b>Planted, because it cannot be planted live.</b> Whether the machine's
    /// real log happens to hold a stranger wearing this run's pid is a property of
    /// the box and of the last thirty days, not of the reader -- so a live arm
    /// passes by matching nothing on most machines and would only ever go red by
    /// luck. What is handed to the reader instead is a directory holding three
    /// records that differ in nothing but the FILETIME.
    /// </para>
    /// <para>
    /// <b>Three arms, and each fails differently.</b> Ours must come back, which
    /// is the positive control that keeps an empty result from reading as a pass;
    /// the stranger's must not, which is the defect; and one whose FILETIME merely
    /// <i>begins</i> with ours must not either, which is what the marker's
    /// trailing separator is for and what a naive prefix match would return.
    /// <b>Watched red</b> by restoring the pid-only marker: arms two and three
    /// both come back and each names its own record.
    /// </para>
    /// <para>
    /// <b>The planted lines go through <see cref="WriterHeader"/></b>, the same
    /// expression this file's live arms use, so this cannot quietly become an
    /// assertion about a record shape nothing writes any more.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARecordWearingThisPidWithAnotherCreationTimeIsAStrangersAndIsNotReturned()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-identity");

        var directory = Directory.CreateDirectory(new LocalAppDataPaths(scratch.Path).LogDirectory).FullName;

        // Odd, so it could never be a real Windows pid -- those are multiples of
        // four -- which is what keeps a planted line provably planted.
        const int Pid = 4243;
        const long Ours = 133_000_000_000_000_000L;
        const long Stranger = 133_900_000_000_000_000L;

        // Nineteen digits against our eighteen, and the first eighteen are ours:
        // the line a match without a trailing separator would collect.
        const long StrangerSharingOurPrefix = 1_330_000_000_000_000_000L;

        var ours = Record(Pid, Ours, "ours");
        var stranger = Record(Pid, Stranger, "a stranger's");
        var prefix = Record(Pid, StrangerSharingOurPrefix, "a stranger sharing our prefix");

        // The control on the control: these are the shape FileLoggerProvider
        // actually writes, at the start of the line, and not three strings
        // that merely look like records.
        foreach (var planted in new[] { ours, stranger, prefix })
        {
            await Assert.That(WriterHeader().Match(planted).Index).IsEqualTo(0).Because(planted);
        }

        await File.WriteAllTextAsync(
            Path.Combine(directory, "browserai-20260829.log"),
            string.Join('\n', ours, stranger, prefix) + "\n");

        var read = await ProcessLogRecords.InAsync(directory, Pid, Ours);

        await Assert.That(read).Contains("ours");
        await Assert.That(read).DoesNotContain("a stranger's");
        await Assert.That(read).DoesNotContain("a stranger sharing our prefix");
    }

    /// <summary>
    /// The read a poll takes leaves out a file named for a UTC day before the writer was
    /// created, and reads one named for that day, one named for a later day and one whose
    /// name carries no day.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-14</b> with <see cref="ProcessLogRecords.SinceItsCreationAsync"/>,
    /// whose filter this is: one that left out the wrong file would keep a poll waiting out
    /// its hang detector for a record it never reads. The same files read with no filter are
    /// the control that the record of the day before is there to be left out.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheReadAPollTakesLeavesOutOnlyTheFilesNamedForADayBeforeTheWritersCreation()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-days");

        var directory = Directory.CreateDirectory(new LocalAppDataPaths(scratch.Path).LogDirectory).FullName;

        // Odd, as above, so the planted lines are provably planted.
        const int Pid = 4243;
        var created = new DateTime(2026, 10, 14, 0, 30, 0, DateTimeKind.Utc).ToFileTimeUtc();

        foreach (var (name, says) in new[]
        {
            ("browserai-20261013-002.log", "written the day before"),
            ("browserai-20261014-000.log", "written on its day"),
            ("browserai-20261015-000.log", "written the day after"),
            ("browserai-noday.log", "in a file named for no day"),
        })
        {
            await File.WriteAllTextAsync(Path.Combine(directory, name), Record(Pid, created, says) + "\n");
        }

        var read = await ProcessLogRecords.InAsync(directory, Pid, created, ProcessLogRecords.FilesFrom(created));

        await Assert.That(read).DoesNotContain("written the day before");
        await Assert.That(read).Contains("written on its day");
        await Assert.That(read).Contains("written the day after");
        await Assert.That(read).Contains("in a file named for no day");

        await Assert.That(await ProcessLogRecords.InAsync(directory, Pid, created)).Contains("written the day before");
    }

    /// <summary>
    /// Within the background's category and within the relay's, every line has an event
    /// id of its own, so <c>Background[n]</c> and <c>Relay[n]</c> each name one line.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Round 2 of the texts review, 2026-10-10, #177, #191, #194 and #195.</b> Each log
    /// class numbers its own lines, and a category is the logger a class is handed, so
    /// classes that share a logger share its ids: <c>BackgroundLog.Started</c> and
    /// <c>RelayRosterLog.ConversationFound</c> were both <c>Background[1]</c>, and
    /// <c>RelayLog.Connected</c>, <c>RelayModeLog.Ended</c> and
    /// <c>FinderLog.UpdaterNotChecked</c> all <c>Relay[1]</c>. The registrar's lines,
    /// written under the background's logger by the dashboard's Register, were
    /// <c>Background[1]</c> to <c>Background[11]</c> as well; they are written under
    /// <c>BrowserAI.Registration</c> since, the category the hooks write them under.
    /// </para>
    /// <para>
    /// <b>The writers of each category are listed by hand</b>, because which logger a class
    /// is handed is decided where the process is put together, and no reflection over a
    /// type can see that. A class that starts writing under one of these loggers has to be
    /// added here; nothing else would notice.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against the ids as they were: Background[1], Relay[1]
    /// and Relay[2] each named two or three lines.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryLineOfTheBackgroundsAndTheRelaysCategoriesHasAnEventIdOfItsOwn()
    {
        const BindingFlags Nested = BindingFlags.NonPublic | BindingFlags.Public;

        var categories = new (string Category, Type[] Writers)[]
        {
            (
                "BrowserAI.Background",
                [
                    typeof(BrowserAI.BackgroundLog),
                    typeof(BrowserAI.Background.RelayRosterLog),
                    typeof(BrowserAI.Background.BackgroundVerbs).GetNestedType("VerbsLog", Nested)!,
                    typeof(BrowserAI.Updates.UpdateToastsLog),
                    typeof(BrowserAI.Updates.BrokenInstallNotice).GetNestedType("InstallToastsLog", Nested)!,
                    typeof(BrowserAI.App.Page.PageService).GetNestedType("PageServiceLog", Nested)!,
                    typeof(BrowserAI.App.Page.PageListener).GetNestedType("PageListenerLog", Nested)!,

                    // By name: no test may use the page's real desktop, and reading the
                    // attributes of its log lines opens nothing on the screen.
                    typeof(BrowserAI.App.Page.PageService).Assembly.GetType("BrowserAI.App.Page.DesktopPageHost")!.GetNestedType("DesktopLog", Nested)!,
                ]),
            (
                "BrowserAI.Relay",
                [
                    typeof(BrowserAI.Relay.RelayLog),
                    typeof(BrowserAI.Relay.FinderLog),
                    typeof(BrowserAI.RelayModeLog),
                ]),
        };

        var clashes = new List<string>();
        var lines = 0;

        foreach (var (category, writers) in categories)
        {
            var records = writers
                .SelectMany(writer => writer.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Select(method => (Writer: writer, Method: method, Attribute: method.GetCustomAttribute<LoggerMessageAttribute>()))
                    .Where(record => record.Attribute is not null))
                .ToList();

            lines += records.Count;

            foreach (var shared in records.GroupBy(record => record.Attribute!.EventId).Where(group => group.Count() > 1))
            {
                clashes.Add($"{category}[{shared.Key}] is {string.Join(", ", shared.Select(record => $"{record.Writer.Name}.{record.Method.Name}"))}");
            }
        }

        // Not vacuous: every writer listed has lines, so a nested class renamed away is
        // a null above and not a quiet pass.
        await Assert.That(lines).IsGreaterThan(categories.Sum(category => category.Writers.Length));
        await Assert.That(string.Join(Environment.NewLine, clashes)).IsEmpty();
    }

    /// <summary>
    /// One whole record, in the form <see cref="FileLoggerProvider"/> writes it.
    /// </summary>
    /// <param name="processId">The pid half of the writer's identity.</param>
    /// <param name="createdFileTime">The creation-time half.</param>
    /// <param name="message">What the record says.</param>
    /// <returns>The line.</returns>
    private static string Record(int processId, long createdFileTime, string message) => string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"2026-08-29T20:00:00.0000000Z  made=2026-08-29T20:00:00.0000000Z  INFO   pid={processId}@{createdFileTime}  BrowserAI  {message}");

    /// <summary>
    /// Starts a probe that holds a session and stays up, and answers with the
    /// identity a spawn-record row would name it by.
    /// </summary>
    /// <remarks>
    /// <b>Waited for its own report and not for a duration</b>, so the
    /// identity below is read from a process that has finished starting. The
    /// scope's job takes it down if an assertion throws before the test does.
    /// </remarks>
    /// <param name="scope">The job that owns it.</param>
    /// <param name="scratch">Where its session and its report go.</param>
    /// <param name="label">What it stands in for, in the directory names.</param>
    /// <returns>Its pid and creation time.</returns>
    private static async Task<(int ProcessId, long Created)> HeldProbeAsync(
        JobObjectScope scope,
        string scratch,
        string label)
    {
        var probe = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");
        var session = Directory.CreateDirectory(Path.Combine(scratch, $"{label}-session")).FullName;
        var ready = Path.Combine(scratch, $"{label}-ready.json");

        var started = await scope.LaunchAsync(probe, AppContext.BaseDirectory, "session-hold-gate", session, ready);

        _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

        return (started.Id, ProcessIdentity.CreationTimeOf(started.Id));
    }

    [Test]
    public async Task ALogDirectoryOnAShareIsRefusedOutrightRatherThanWrittenTo()
    {
        // §E: "No destination that can block or produce a window ... no UNC
        // path -- a \\host\share that is not answering blocks a file call for
        // 21 seconds, measured, and a log write is not somewhere to discover
        // that." That rule was stated in a doc comment and enforced by nothing
        // until 2026-08-17.
        //
        // The address below is in the RFC 5737 documentation range, so it can
        // never be a real host on anyone's network -- and the whole point is
        // that the test must not depend on how long it takes to fail, because a
        // check that reaches the network is the thing being prevented.
        using var writer = new RollingFileWriter(@"\\192.0.2.1\browserai$\logs");

        writer.Write("a record that must not cost a network round trip");

        // ⚠️ THE DECISION IS THE ASSERTION, and it is why the stopwatch that used
        // to be here is gone.
        //
        // Deleted 2026-08-18: `Assert.That(clock.Elapsed).IsLessThan(1 s)`, whose
        // note read "decided on the string, so it cannot have been a timeout".
        // `RefusedNetworkDirectory` is set on ONE path only -- the string check
        // that rejects a UNC root before any file call -- so it being true is
        // itself the proof that nothing reached the network; a writer that had
        // gone out to the share and failed would have a null CurrentFile and this
        // flag CLEAR. One second, meanwhile, is a number a starved machine
        // reaches while the product is behaving perfectly, and this test then
        // fails saying the product went to the network when it did not.
        await Assert.That(writer.RefusedNetworkDirectory).IsTrue();
        await Assert.That(writer.CurrentFile).IsNull();

        // And a local directory is still written, so the guard refuses shares
        // and not everything.
        using var scratch = await ScratchDirectory.CreateAsync("rollingwriter-local");
        using var local = new RollingFileWriter(scratch.Path);

        local.Write("a record that must reach disk");

        await Assert.That(local.RefusedNetworkDirectory).IsFalse();
        await Assert.That(local.CurrentFile).IsNotNull();
    }

    [Test]
    public async Task EveryConsoleProviderInTheStackIsPinnedToStderrAndIsNeverTheOnlyOne()
    {
        // Two claims §E makes about the same few lines, both load-bearing and
        // both asserted by nothing before 2026-08-17.
        //
        // One: "Set it to the lowest level that exists and no severity has a
        // path to stdout at all." That is one argument on one call, in two
        // places, and deleting it silently routes Information to stdout -- the
        // protocol channel. NothingIsWrittenToStdoutByTheLoggingStack catches
        // it at the default level; this catches the wiring itself, at every
        // call site, including one added later that nobody thinks about.
        //
        // Two: §E leaves "whether the framework's own console provider drains
        // its queue at process exit" explicitly unverified and offers two ways
        // out -- verify it, or own the sink. BrowserAI takes the second: every
        // factory that adds the console provider also adds a FileLoggerProvider
        // over RollingFileWriter, which is one unbuffered WriteFile per record.
        // So no record exists ONLY in a queue whose drain nobody measured, and
        // the unverified behaviour is not relied on instead of being assumed
        // benign. What makes that true is a pairing, and a pairing is exactly
        // what a later edit breaks.
        var source = await RepositoryLayout.ReadCodeAsync(
            RepositoryLayout.ProductFile("Logging", "ProcessLog.cs"));

        var consoleCallSites = CountOf(source, "AddConsole(");
        var pinned = CountOf(source, "LogToStandardErrorThreshold = LogLevel.Trace");

        await Assert.That(consoleCallSites).IsGreaterThan(0);
        await Assert.That(pinned).IsEqualTo(consoleCallSites);

        // ⚠️ THE SECOND CLAIM IS ABOUT TWO STACKS. The PROCESS stack pairs its
        // console with a FileLoggerProvider over RollingFileWriter, so no
        // machine-wide record exists only in a queue whose drain nobody measured.
        // *Corrected 2026-12-28 with the maintainer's 256 a (previously the SESSION stack had
        // a console and no file, from 2026-08-26 on):* a session's stack is the
        // file alone, the process's own writer, because the background's stderr
        // is read by nobody.
        var split = source.IndexOf("SessionLogging OpenSessionLog", StringComparison.Ordinal);

        // Not vacuous: a scan that failed to find the second stack would report
        // the first one's providers twice.
        await Assert.That(split).IsGreaterThan(0);

        var processStack = source[..split];
        var sessionStack = source[split..];

        await Assert.That(CountOf(processStack, "AddConsole(")).IsEqualTo(1);
        await Assert.That(CountOf(processStack, "new FileLoggerProvider(")).IsEqualTo(1);

        await Assert.That(CountOf(sessionStack, "AddConsole(")).IsEqualTo(0);
        await Assert.That(CountOf(sessionStack, "new FileLoggerProvider(")).IsEqualTo(1);

        // And nowhere else in the product builds a logging stack, so counting
        // one file is counting all of them.
        var texts = await TestFiles.ReadAllTextAsync(RepositoryLayout.ProductSourceFiles);

        var elsewhere = RepositoryLayout.ProductSourceFiles
            .Where(file => !string.Equals(file.Name, "ProcessLog.cs", StringComparison.Ordinal))
            .Select(file => (file.Name, Code: texts[file.FullName]))
            .Where(entry => entry.Code.Contains("AddConsole(", StringComparison.Ordinal))
            .Select(entry => entry.Name)
            .ToList();

        await Assert.That(string.Join(", ", elsewhere)).IsEmpty();
    }

    /// <summary>
    /// <c>WaitForExitAsync</c> returns only once both redirected readers have reached the
    /// end of their streams, so nothing a child wrote is still in flight when it does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-10-11 with the maintainer's decision 54</b>, which bans every
    /// <c>WaitForExit</c> overload repository-wide (<c>build/BannedSymbols.txt</c>): the
    /// asynchronous form is the one left, and the property the timed overload lacked is the
    /// one asserted here. The probe writes two thousand lines to its standard error and
    /// ends once its input does; the arm counts them in the <c>ErrorDataReceived</c> handler
    /// and reads the count the moment the await returns, with no wait of its own after it.
    /// </para>
    /// <para>
    /// <b>Not planted red, and the reason is the ban</b>: the overload that would make it
    /// red cannot be written in this tree. What it holds is the framework's own behaviour,
    /// which the conversion relies on at every call site that used to pair a timed wait
    /// with a bare one.
    /// </para>
    /// <para>
    /// <i>Replaces <c>EveryTimedWaitForExitIsFollowedByABareOne</c>, deleted that day</i>, a
    /// tree-as-text scan that held every timed <c>WaitForExit</c> beside a bare one: with no
    /// overload left to call, there is no pairing to hold.
    /// </para>
    /// <para>
    /// <b>Corrected 2026-10-12 by addition, the maintainer's 114 a</b>, in his words verbatim,
    /// <i>"your recommendation"</i>: <b>the second paragraph above is wrong twice.</b> The timed
    /// overload can be written for a plant, under a suppression for that run alone, and it
    /// does not make the arm as it stood red: neither did a wait of this method's shape less
    /// its two waits for the readers' end, read in .NET 10.0.12's own source, 25 runs of 25
    /// green under the three. The probe of the first paragraph writes its report and reads its
    /// input to the end after its last line, so its reader had all two thousand lines before
    /// the exit was signalled. <b>So the child now ends before either reader starts</b>: it is
    /// handed the end of its input at once, writes 100 lines into the pipe and ends, which it
    /// did with no reader in every run, and the arm awaits that end, starts both readers, and
    /// only then makes the wait under test, reading the count before it awaits anything else.
    /// Planted red since with that wait replaced by each of the two plants, reading 0 of 100
    /// lines on every run.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WaitForExitAsyncWaitsForTheEndOfBothRedirectedReaders()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-exit-drains");

        const int Lines = 100;
        var said = 0;

        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = scratch.Path,
        };

        start.ArgumentList.Add("transport-child");
        start.ArgumentList.Add(Path.Combine(scratch.Path, "report.json"));
        start.ArgumentList.Add(Lines.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add(Path.Combine(scratch.Path, "frames.ndjson"));

        using var process = new System.Diagnostics.Process { StartInfo = start };

        process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data?.StartsWith("probe-stderr#", StringComparison.Ordinal) is true)
            {
                _ = Interlocked.Increment(ref said);
            }
        };

        process.OutputDataReceived += (_, _) => { };

        await Assert.That(process.Start()).IsTrue();

        // Started outside a job object, so the spawn record is what names it if this
        // run is killed while it is running.
        await SpawnRecord.AddAsync(process.Id);

        // The end of its input, which is how the probe knows to end, handed over before
        // anything is read: the child writes its lines into the pipe and ends.
        await process.StandardInput.DisposeAsync();

        using var hang = new CancellationTokenSource(TestDefaults.ProcessHang);

        // Its end, awaited while no reader exists, so every line it wrote is still in the pipe.
        await process.WaitForExitAsync(hang.Token);

        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        // The wait under test. The readers have only just started, so it returns with every
        // line counted only if it waits for both readers' end.
        await process.WaitForExitAsync(hang.Token);

        // Read before anything else is awaited: an assertion awaited first gives the readers
        // time of their own, and with the exit code asserted ahead of this read the arm
        // stayed green under both plants.
        var counted = Volatile.Read(ref said);

        await Assert.That(process.ExitCode).IsEqualTo(0);
        await Assert.That(counted).IsEqualTo(Lines)
            .Because("every line the child wrote to its standard error is read by the time WaitForExitAsync returns");
    }

    private static int CountOf(string source, string needle)
    {
        var found = 0;

        for (var at = source.IndexOf(needle, StringComparison.Ordinal); at >= 0;
             at = source.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
        {
            found++;
        }

        return found;
    }

    [Test]
    public async Task ConcurrentProcessesDoNotLoseEachOthersRecords()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-concurrent");

        const int Processes = 8;
        const int LinesEach = 25;

        var runs = await Task.WhenAll(Enumerable.Range(0, Processes)
            .Select(i => ProbeProcess.RunAsync("log-many", scratch.Path, $"writer{i}", LinesEach.ToString(System.Globalization.CultureInfo.InvariantCulture))));

        foreach (var run in runs)
        {
            await Assert.That(run.ExitCode).IsEqualTo(0);
        }

        // The design says ~100 concurrent BrowserAI processes share one process
        // log. That only works if a concurrent append cannot overwrite another
        // process's bytes, and that is a property of the platform and not
        // of our code -- so it is measured here, not assumed.
        var log = await ProbeProcess.ReadProcessLogAsync(scratch.Path);

        var missing = (from writer in Enumerable.Range(0, Processes)
                       from line in Enumerable.Range(0, LinesEach)
                       let marker = $"writer{writer}#{line}"
                       where !log.Contains(marker, StringComparison.Ordinal)
                       select marker).ToList();

        await Assert.That(string.Join(", ", missing)).IsEmpty();
    }

    /// <summary>
    /// A session's warnings are in the shared log whether or not its <c>debug</c> is on, each
    /// naming the session, and its lines below a warning are there only when it is on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's 256 a.</b> One background serves every client since 2.0.0, started by
    /// Windows with no console, so the stderr a session's stack wrote to until this was built
    /// was read by nobody: a session's warnings were lost, and <c>debug</c> showed nothing.
    /// </para>
    /// <para>
    /// ⚠️ <b>Corrected 2026-12-28 with it (previously <c>ASessionsRecordsGoToItsOwnLogAndNotToTheSharedOne</c>,
    /// the rule of 2026-08-24 that no record of a session goes to the machine-wide log).</b> That
    /// rule was about traffic: about a hundred processes each wrote every record of every
    /// session there a second time. What is left of it is asserted here as the half that keeps
    /// the file small, <b>without <c>debug</c> nothing below a warning is written</b>.
    /// </para>
    /// <para>
    /// <b>Planted red</b> by leaving the provider out of <c>ProcessLog.OpenSessionLog</c>, and
    /// apart from that by opening every session at Debug.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASessionsWarningsAreInTheSharedLogAndItsOtherLinesOnlyWithDebugOn()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-session-scope");

        var quiet = Path.Combine(scratch.Path, "quiet");
        var loud = Path.Combine(scratch.Path, "loud");
        _ = Directory.CreateDirectory(quiet);
        _ = Directory.CreateDirectory(loud);

        using (var log = ProcessLog.Create(new LocalAppDataPaths(scratch.Path), LogLevel.Information))
        {
            using var quietLog = log.OpenSessionLog(quiet, LogLevel.Warning);
            using var loudLog = log.OpenSessionLog(loud, LogLevel.Debug);

            foreach (var (logging, name, directory) in new[] { (quietLog, "quiet", quiet), (loudLog, "loud", loud) })
            {
                var logger = logging.Factory.CreateLogger("BrowserAI.Tests.Session");
                var information = $"{name} information";
                var detail = $"{name} detail";

                // The scope a session's lock begins, which names the session a second time.
                using (logger.BeginScope($"session={directory}"))
                {
                    ProcessLogProbe.Warned(logger, name, new InvalidOperationException($"{name} exception for https://shop.example/reset?token=hunter2"));
                }

                ProcessLogProbe.Wrote(logger, information);
                ProcessLogProbe.Detailed(logger, detail);
            }

            // What keeps the lower levels cheap: a line that is not written is not composed.
            await Assert.That(quietLog.Factory.CreateLogger("BrowserAI.Tests.Session").IsEnabled(LogLevel.Information)).IsFalse();
            await Assert.That(loudLog.Factory.CreateLogger("BrowserAI.Tests.Session").IsEnabled(LogLevel.Trace)).IsFalse();

            // Closing one session closes nothing of the file the process and the others write to.
            loudLog.Dispose();
            ProcessLogProbe.Warned(quietLog.Factory.CreateLogger("BrowserAI.Tests.Session"), "quiet afterwards", exception: null);
        }

        var lines = (await ProbeProcess.ReadProcessLogAsync(scratch.Path)).Split('\n');

        string lineWith(string text) => lines.Single(line => line.Contains(text, StringComparison.Ordinal));

        foreach (var (name, directory) in new[] { ("quiet", quiet), ("loud", loud) })
        {
            var warning = lineWith($"{name} warned.");

            await Assert.That(warning).Contains("  WARN   pid=");
            await Assert.That(warning.Split($"{{session={directory}}}").Length - 1).IsEqualTo(1);

            // An exception is written whole, and without what its message must not bring here.
            await Assert.That(lineWith($"{name} exception for")).Contains("https://shop.example/...");
        }

        await Assert.That(lineWith("quiet afterwards warned.")).Contains($"{{session={quiet}}}");
        await Assert.That(string.Join('\n', lines)).DoesNotContain("hunter2", StringComparison.Ordinal);

        await Assert.That(lineWith("loud information")).Contains("  INFO   pid=").And.Contains($"{{session={loud}}}");
        await Assert.That(lineWith("loud detail")).Contains("  DEBUG  pid=").And.Contains($"{{session={loud}}}");

        await Assert.That(lines.Where(line => line.Contains("quiet information", StringComparison.Ordinal) || line.Contains("quiet detail", StringComparison.Ordinal))).IsEmpty();

        // And neither session's folder gained a file for it.
        await Assert.That(Directory.EnumerateFileSystemEntries(quiet)).IsEmpty();
        await Assert.That(Directory.EnumerateFileSystemEntries(loud)).IsEmpty();
    }

    /// <summary>
    /// Every record in the shared log sits in the file in the order it was
    /// written, because the instant on it was read inside the write gate.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the property the gate exists for, and it is strictly stronger
    /// than the torn-record check in <c>SaturationTests</c>.</b> A file whose
    /// leading timestamps never go backwards is one where no writer read its
    /// clock, lost the race, and wrote behind somebody who read theirs later -
    /// which is what a lock-free appender does under load, and what made
    /// on-write sorting look like a problem needing a sort.
    /// </para>
    /// <para>
    /// <b>Planted red</b> by taking the stamp where it used to be taken - in
    /// <c>FileLoggerProvider.Log</c>, before the record reaches the sink at all:
    /// with eight processes writing sixty records each, the file comes back with
    /// timestamps out of order.
    /// </para>
    /// <para>
    /// <b>Scoped to a scratch root</b>, because the real one is shared with every
    /// other BrowserAI on the machine and this assertion is about a file, not
    /// about a run.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryRecordInTheSharedLogSitsInTheOrderItWasWritten()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-ordered");

        const int Processes = 8;
        const int LinesEach = 60;

        var runs = await Task.WhenAll(Enumerable.Range(0, Processes)
            .Select(i => ProbeProcess.RunAsync("log-many", scratch.Path, $"ordered{i}", LinesEach.ToString(System.Globalization.CultureInfo.InvariantCulture))));

        foreach (var run in runs)
        {
            await Assert.That(run.ExitCode).IsEqualTo(0);
        }

        var stamps = WriteStampsIn(await ProbeProcess.ReadProcessLogAsync(scratch.Path));

        // Not vacuous: eight processes wrote sixty records each, so anything
        // near zero means the file was not read, not that it was sorted.
        await Assert.That(stamps.Count).IsGreaterThanOrEqualTo(Processes * LinesEach);

        var backwards = new List<string>();

        for (var i = 1; i < stamps.Count; i++)
        {
            if (stamps[i] < stamps[i - 1])
            {
                backwards.Add($"record {i.ToString(System.Globalization.CultureInfo.InvariantCulture)} is stamped {stamps[i]:O}, behind the record before it at {stamps[i - 1]:O}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, backwards.Take(10))).IsEmpty();
    }

    /// <summary>
    /// Every record names its writer by the pair, never by a bare pid, and
    /// carries both of its times.
    /// </summary>
    /// <remarks>
    /// <b>A pid alone does not identify a writer of this file.</b> The shared log
    /// keeps thirty days of records and Windows reuses pids within seconds, so a
    /// bare pid in a week-old record eventually names a stranger - which is the
    /// same reasoning <c>browserai.lock</c> already follows, and the FILETIME here
    /// is spelled the way that file spells <c>processCreatedFileTime</c> so the
    /// two name a writer with the same characters. <b>Planted red</b> by dropping the
    /// <c>made=</c> field, which is the half a reader loses first because it looks
    /// like the timestamp already at the front of the line.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryRecordNamesItsWriterByPidAndCreationTimeAndCarriesBothTimes()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-writer");

        using (var log = ProcessLog.Create(new LocalAppDataPaths(scratch.Path), LogLevel.Information))
        {
            var logger = log.Factory.CreateLogger("BrowserAI.Test");

            ProcessLogProbe.Wrote(logger, nameof(EveryRecordNamesItsWriterByPidAndCreationTimeAndCarriesBothTimes));
        }

        var lines = (await ProbeProcess.ReadProcessLogAsync(scratch.Path))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        await Assert.That(lines.Count).IsGreaterThan(0);

        var wrong = lines.Where(line => !WriterHeader().IsMatch(line)).ToList();

        await Assert.That(string.Join(Environment.NewLine, wrong.Take(5))).IsEmpty();

        // The pair has to be usable, not merely present: a zero FILETIME is the
        // documented "could not read my own creation time" value and would make
        // a liveness check answer 'not running' for a process that is.
        var pair = WriterHeader().Match(lines[0]);

        await Assert.That(int.Parse(pair.Groups["pid"].Value, System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo(Environment.ProcessId);
        await Assert.That(long.Parse(pair.Groups["created"].Value, System.Globalization.CultureInfo.InvariantCulture))
            .IsGreaterThan(0);
    }

    /// <summary>
    /// The roll happens exactly at the cap: no file in the directory ever
    /// exceeds it.
    /// </summary>
    /// <remarks>
    /// <b>Corrected 2026-08-24 (previously the writer said "the roll happens at
    /// approximately the cap rather than exactly at it").</b> That was true while
    /// the size was a per-process counter seeded once at open, which drifts as
    /// soon as a second process appends. Under the gate the length is the file's
    /// own, read through the open handle inside the claim, and the decision is
    /// made <i>before</i> the write and not after it. <b>Planted red</b> by
    /// restoring the old shape - a counter, incremented after each write, rolling
    /// once it has already passed the cap - which leaves every full file over the
    /// line by one record.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task NoFileInTheSharedLogEverExceedsItsCap()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-cap");

        var directory = new LocalAppDataPaths(scratch.Path).LogDirectory;

        // 64 KiB a record: enough that filling two 8 MiB files is a couple of
        // hundred writes and not tens of thousands, and far enough below the
        // cap that this is the ordinary arm and not the oversized-record one.
        var padding = new string('x', 64 * 1024);

        using (var writer = new RollingFileWriter(directory))
        {
            for (var i = 0; i < 260; i++)
            {
                writer.Write(padding);
            }
        }

        var files = Directory.EnumerateFiles(directory, "browserai-*.log").Order(StringComparer.Ordinal).ToList();

        // Not vacuous: 260 records of 64 KiB is over 16 MiB, so a single file
        // would mean nothing rolled at all.
        await Assert.That(files.Count).IsGreaterThan(1);

        var over = files
            .Select(file => new FileInfo(file))
            .Where(file => file.Length > 8L * 1024 * 1024)
            .Select(file => $"{file.Name} is {file.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)} bytes, past the 8 MiB cap")
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, over)).IsEmpty();
    }

    /// <summary>
    /// Nothing can unlink the shared log while a writer holds it open.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[Finding 10](../../internals/reviews/2026-08-18-adversarial-processes.md),
    /// closed by removing <c>FILE_SHARE_DELETE</c>.</b> With it granted, anything
    /// on the machine could delete or rename the live log while a hundred
    /// BrowserAIs held it; every subsequent write then <i>succeeded</i> into an
    /// unlinked file object, <c>CurrentFile</c> went on naming a path that no
    /// longer existed, and the writer's own catch never fired because nothing had
    /// failed.
    /// </para>
    /// <para>
    /// <b>The cost is stated where it is paid, and it is the machine's log and
    /// not one process's own</b>: while any BrowserAI runs, nobody can remove
    /// today's file. That was accepted knowingly. <b>Planted red</b> by putting
    /// the share flag back, which makes the delete succeed.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheSharedLogCannotBeUnlinkedWhileAWriterHoldsIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-unlink");

        using var log = ProcessLog.Create(new LocalAppDataPaths(scratch.Path), LogLevel.Information);

        var logger = log.Factory.CreateLogger("BrowserAI.Test");

        ProcessLogProbe.Wrote(logger, nameof(TheSharedLogCannotBeUnlinkedWhileAWriterHoldsIt));

        var file = log.CurrentFile;

        await Assert.That(file).IsNotNull();

        // The delete is refused, and a reader is still admitted -- both halves,
        // because a share mode narrow enough to lock out the reader would have
        // traded one silent failure for a louder one.
        //
        // IOException and not UnauthorizedAccessException, and the pair is
        // worth keeping straight because this repository already records the
        // other half: a RENAME over an open file is refused ERROR_ACCESS_DENIED
        // and surfaces as UnauthorizedAccessException (internals/kb/re-verification.md row
        // 65), while a DELETE against a handle that withheld FILE_SHARE_DELETE
        // is refused ERROR_SHARING_VIOLATION and surfaces as IOException.
        // Measured here 2026-08-24; the type is .NET is mapping, so it floats
        // with the framework and the Windows half does not.
        await Assert.That(() => File.Delete(file!)).Throws<IOException>();
        await Assert.That(await ProbeProcess.ReadProcessLogAsync(scratch.Path)).IsNotEmpty();
        await Assert.That(File.Exists(file!)).IsTrue();
    }

    /// <summary>The write stamps in a log, in the order the file holds them.</summary>
    /// <param name="log">The log's whole text.</param>
    /// <returns>One <see cref="DateTime"/> per record header.</returns>
    private static List<DateTime> WriteStampsIn(string log) =>
        [.. log.Split('\n')
            .Select(line => WriterHeader().Match(line))
            .Where(match => match is { Success: true, Index: 0 })
            .Select(match => DateTime.ParseExact(
                match.Groups["written"].Value,
                "O",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind))];

    /// <summary>
    /// One record's header: the write stamp, the creation stamp, the level, and
    /// the writer as the pair.
    /// </summary>
    /// <remarks>
    /// Anchored at the start of a line, and deliberately not shared with
    /// <c>SaturationTests</c>' expression: that one exists to prove a header
    /// appears <i>only</i> at offset zero and this one to read the fields out, so
    /// one expression serving both would be a change to either that quietly
    /// weakened the other.
    /// </remarks>
    /// <returns>The compiled expression.</returns>
    [System.Text.RegularExpressions.GeneratedRegex(
        @"^(?<written>\d{4}-\d{2}-\d{2}T[\d:.]+Z)\s\smade=(?<made>\d{4}-\d{2}-\d{2}T[\d:.]+Z)\s\s\S+\s+pid=(?<pid>\d+)@(?<created>\d+)\s\s")]
    private static partial System.Text.RegularExpressions.Regex WriterHeader();
}

/// <summary>
/// One source-generated record, so the handle test writes through the real
/// logging path and not a stub.
/// </summary>
/// <remarks>
/// Source-generated because <c>CA1848</c> is an error here and a
/// <c>LogInformation</c> call would not compile -- which is the correct rule, and
/// means a test that logs needs its own message.
/// </remarks>
internal static partial class ProcessLogProbe
{
    /// <summary>Writes one record.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="test">The test that wrote it.</param>
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "{Test} wrote this record.")]
    public static partial void Wrote(ILogger logger, string test);

    /// <summary>Writes one record that is wrong with something.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="what">What warned.</param>
    /// <param name="exception">What went wrong, or <see langword="null"/>.</param>
    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "{What} warned.")]
    public static partial void Warned(ILogger logger, string what, Exception? exception);

    /// <summary>Writes one record nobody reads unless they asked for it.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="what">What said it.</param>
    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "{What} said this.")]
    public static partial void Detailed(ILogger logger, string what);
}
