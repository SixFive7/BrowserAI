// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Reflection;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>The process log: what it keeps when a process crashes or many write at once, and who wrote each record.</summary>
internal sealed partial class ProcessLogTests
{
    /// <summary>Disposing the process log closes its file.</summary>
    /// <remarks>
    /// <c>LoggerFactory.Dispose()</c> does not dispose a provider instance handed to <c>AddProvider</c>,
    /// so the log has to close its writer itself. A Velopack hook reads the log back after it.
    /// </remarks>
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

        // Opens only when nothing at all holds the file, and says so at once when this process still does.
        await using var exclusive = await TestFiles.OpenAloneAsync(file!, FileAccess.Read);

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

        // A log that empties its file at a start has deleted the last crash before anyone looks.
        var log = await ProbeProcess.ReadProcessLogAsync(scratch.Path);
        await Assert.That(log).Contains("first-run-marker");
        await Assert.That(log).Contains("second-run-marker");
    }

    [Test]
    public async Task AnUnhandledExceptionStillLeavesItsLastLogLineOnDisk()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-crash");

        var result = await ProbeProcess.RunAsync("crash", scratch.Path);

        // An unhandled exception does not have to unwind the stack, so the log is never disposed here.
        // What is on disk got there because each record is written at once and the UnhandledException
        // handler ran.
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

        // Standard output is the protocol channel, and one stray record breaks a frame.
        await Assert.That(result.StandardOutput).IsEmpty();
        await Assert.That(result.StandardError).Contains("stdout-must-stay-empty");
    }

    [Test]
    public async Task TheReclaimPassIsItselfATestAndReportsWhatItCouldNotTake()
    {
        // The suite's own clean-up of the last run's scratch: a pass that never ran is as silent as one
        // that had nothing to do, so that it ran is asserted.
        var root = await ScratchRoot.PathAsync();

        await Assert.That(ScratchRoot.HasReclaimed).IsTrue();
        await Assert.That(Directory.Exists(root)).IsTrue();

        // What survived is a leak of an earlier run, and the list names every file and folder, with who has it open. The pass
        // tries each once, and a virus scanner that had one open at that moment is no leak, so each is tried again first.
        var left = new List<string>();

        foreach (var survivor in ScratchRoot.LastPassSurvivors)
        {
            if (!await IsGoneNowAsync(survivor))
            {
                left.Add(WithWhoHasItOpen(survivor));
            }
        }

        await Assert.That(string.Join(Environment.NewLine, left)).IsEmpty();

        // Asked again it neither runs again nor deletes what this run made since.
        using var mine = await ScratchDirectory.CreateAsync("reclaim-is-idempotent");
        await File.WriteAllTextAsync(Path.Combine(mine.Path, "written-after-the-pass.txt"), "still here");

        await Assert.That(await ScratchRoot.PathAsync()).IsEqualTo(root);
        await Assert.That(File.Exists(Path.Combine(mine.Path, "written-after-the-pass.txt"))).IsTrue();
    }

    /// <summary>The path in a line of what the pass could not take: the line is the path and, behind a colon and a space, Windows' own words.</summary>
    private static string PathIn(string survivor)
    {
        var end = survivor.IndexOf(": ", StringComparison.Ordinal);

        return (end < 0 ? survivor : survivor[..end]).Trim().TrimEnd('\\');
    }

    /// <summary>
    /// Whether a file or folder that the pass could not take is gone after more tries, as long as BrowserAI itself tries
    /// a file that another program has open. A line that names no path is a process that would not end, and stays.
    /// </summary>
    private static async Task<bool> IsGoneNowAsync(string survivor)
    {
        var path = PathIn(survivor);

        if (!Path.IsPathFullyQualified(path))
        {
            return false;
        }

        if (Directory.Exists(path))
        {
            return (await ScratchDirectory.RemoveTreeWhenReleasedAsync(path, SessionTimes.RenameBudget)).Count is 0;
        }

        for (var waited = Stopwatch.StartNew(); File.Exists(path); await Task.Delay(200))
        {
            try
            {
                File.Delete(path);
                Patience.WaitedFor("the end of a hold on a file of an earlier run", waited.Elapsed);
            }
            catch (Exception held) when (held is IOException or UnauthorizedAccessException && waited.Elapsed < SessionTimes.RenameBudget)
            {
            }
            catch (Exception held) when (held is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A line of what the pass could not take, with the programs that have it open now.</summary>
    private static string WithWhoHasItOpen(string survivor)
    {
        var path = PathIn(survivor);

        if (!Path.IsPathFullyQualified(path))
        {
            return survivor;
        }

        if (!Path.Exists(path))
        {
            return $"{survivor} It has gone since.";
        }

        var users = FileUsers.Of(path).Select(static pid => $"{ProcessCommandLine.ImagePathOf(pid) ?? "a process that Windows does not name"} (pid {pid})").ToList();

        return users.Count is 0 ? $"{survivor} No program has it open now." : $"{survivor} Open in {string.Join(", ", users)}.";
    }

    /// <summary>
    /// The spawn record ends a process that an earlier run left running, and does not touch a pid whose
    /// creation time is another one.
    /// </summary>
    /// <remarks>
    /// The record holds this test host's own pid with a wrong creation time: a pass that went by the
    /// pid alone would end this run. Every row is owned by a process that is gone, because the pass
    /// looks at a row's process only when its owner no longer runs.
    /// </remarks>
    [Test]
    public async Task TheSpawnRecordEndsAPreviousRunsProcessAndSkipsARecycledPid()
    {
        using var scratch = await ScratchDirectory.CreateAsync("spawn-record");
        var record = Path.Combine(scratch.Path, "spawn-record.txt");
        var probe = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");
        var session = Directory.CreateDirectory(Path.Combine(scratch.Path, "held")).FullName;
        var ready = Path.Combine(scratch.Path, "gate.json");

        // In a job as well, so that the probe goes when an assertion below throws.
        using (var scope = new JobObjectScope())
        {
            var started = await scope.LaunchAsync(probe, AppContext.BaseDirectory, "session-hold-gate", session, ready);
            _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

            var created = ProcessIdentity.CreationTimeOf(started.Id);
            var mine = ProcessIdentity.CreationTimeOf(Environment.ProcessId);

            await Assert.That(ProcessIdentity.IsAlive(started.Id, created)).IsTrue();

            // Windows gives out multiples of four, so this is never a real pid.
            var ownedByNobody = $"{int.MaxValue - 1}@{created}";

            await File.WriteAllLinesAsync(record,
            [
                $"{started.Id}@{created} {ownedByNobody}",

                // A real, running pid with another creation time. Nothing may happen to it.
                $"{Environment.ProcessId}@{mine + 1} {ownedByNobody}",

                // A pid that names no process.
                $"{int.MaxValue - 1}@{created} {ownedByNobody}",
            ]);

            var report = await SpawnRecord.ReclaimAsync(record);

            await Assert.That(report.Count).IsEqualTo(3).Because(string.Join(" | ", report));
            await Assert.That(report.Count(line => line.StartsWith("terminated ", StringComparison.Ordinal))).IsEqualTo(1)
                .Because(string.Join(" | ", report));
            await Assert.That(report.Count(line => line.StartsWith("skipped ", StringComparison.Ordinal))).IsEqualTo(2)
                .Because(string.Join(" | ", report));

            await Assert.That(ProcessIdentity.IsAlive(started.Id, created)).IsFalse();
            await Assert.That(ProcessIdentity.IsAlive(Environment.ProcessId, mine)).IsTrue();

            // Emptied, so that a second pass does not look at pids that may belong to others by then.
            await Assert.That(await File.ReadAllTextAsync(record)).IsEmpty();
            await Assert.That((await SpawnRecord.ReclaimAsync(record)).Count).IsEqualTo(0);
        }

        await Assert.That(SpawnRecord.Path).EndsWith("spawn-record.txt");
    }

    /// <summary>A row whose owner still runs is left alone by a pass of another process, and so is the process it names.</summary>
    /// <remarks>
    /// The pass runs in every process of the harness that first uses the scratch root, so without the
    /// owner in the row a second process would end a live run's browsers and probes. The row has to
    /// stay as well, or a run that is killed later leaves nothing that names its processes.
    /// </remarks>
    [Test]
    public async Task ARowOwnedByALiveProcessSurvivesAReclaimRunFromSomewhereElse()
    {
        using var scratch = await ScratchDirectory.CreateAsync("spawn-record-live-owner");
        var record = Path.Combine(scratch.Path, "spawn-record.txt");

        using var scope = new JobObjectScope();

        // The owner has to be alive and another process than this one, which is spared by identity alone.
        var (ownerId, ownerCreated) = await HeldProbeAsync(scope, scratch.Path, "owner");

        var (victimId, victimCreated) = await HeldProbeAsync(scope, scratch.Path, "victim");

        var row = $"{victimId}@{victimCreated} {ownerId}@{ownerCreated}";
        await File.WriteAllLinesAsync(record, [row]);

        var report = await SpawnRecord.ReclaimAsync(record);

        await Assert.That(ProcessIdentity.IsAlive(victimId, victimCreated)).IsTrue()
            .Because(string.Join(" | ", report));

        await Assert.That(report.Count).IsEqualTo(1).Because(string.Join(" | ", report));
        await Assert.That(report[0]).StartsWith("left alone ");

        await Assert.That(ProcessIdentity.IsAlive(ownerId, ownerCreated)).IsTrue();

        // The row is still there, byte for byte, for the owner's own next run.
        await Assert.That((await File.ReadAllTextAsync(record)).Trim()).IsEqualTo(row);
    }

    /// <summary>A row whose owner is gone is reclaimed: its process is an orphan that nothing else ends.</summary>
    [Test]
    public async Task ARowWhoseOwnerIsGoneIsStillReclaimed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("spawn-record-dead-owner");
        var record = Path.Combine(scratch.Path, "spawn-record.txt");

        using var scope = new JobObjectScope();

        var (ownerId, ownerCreated) = await HeldProbeAsync(scope, scratch.Path, "owner");
        var (orphanId, orphanCreated) = await HeldProbeAsync(scope, scratch.Path, "orphan");

        // TerminateProcess only asks, so wait until the owner is really gone.
        ProcessIdentity.Terminate(ownerId, ownerCreated);

        await Assert.That(await ProcessIdentity.WaitUntilGoneAsync(ownerId, ownerCreated, TestDefaults.ProcessHang))
            .IsTrue();

        await File.WriteAllLinesAsync(record,
            [$"{orphanId}@{orphanCreated} {ownerId}@{ownerCreated}"]);

        var report = await SpawnRecord.ReclaimAsync(record);

        await Assert.That(report.Count).IsEqualTo(1).Because(string.Join(" | ", report));
        await Assert.That(report[0]).StartsWith("terminated ");
        await Assert.That(ProcessIdentity.IsAlive(orphanId, orphanCreated)).IsFalse();

        // Dropped once it is acted on: by the next pass its pid may belong to another process.
        await Assert.That(await File.ReadAllTextAsync(record)).IsEmpty();
    }

    /// <summary>
    /// A pass that ended something says so in the process log, with the process, the exit code and the
    /// record, and a pass that ended nothing writes nothing.
    /// </summary>
    /// <remarks>
    /// Otherwise nobody can tell later what ended a process with exit code 1. The log is read for this
    /// process's own records only, because every BrowserAI on the PC writes to it.
    /// </remarks>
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

        // A pass with nothing to end: the owner and its process are both gone.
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

        await Assert.That(records).Contains($"{orphanId}@{orphanCreated}");
        await Assert.That(records).Contains($"{ownerId}@{ownerCreated}");
        await Assert.That(records).Contains($"exit code {ProcessIdentity.TerminationExitCode}");
        await Assert.That(records).Contains(loud);

        await Assert.That(records).DoesNotContain(silent);
    }

    /// <summary>A record with this pid and another creation time is a stranger's, and the reader leaves it out.</summary>
    /// <remarks>
    /// The log keeps thirty days, and Windows gives a pid out again well inside that. The third record's
    /// creation time only begins with ours, which a match without the trailing separator would take.
    /// </remarks>
    [Test]
    public async Task ARecordWearingThisPidWithAnotherCreationTimeIsAStrangersAndIsNotReturned()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-identity");

        var directory = Directory.CreateDirectory(new LocalAppDataPaths(scratch.Path).LogDirectory).FullName;

        // Odd, so that it is never a real Windows pid: those are multiples of four.
        const int Pid = 4243;
        const long Ours = 133_000_000_000_000_000L;
        const long Stranger = 133_900_000_000_000_000L;

        // Nineteen digits, of which the first eighteen are ours.
        const long StrangerSharingOurPrefix = 1_330_000_000_000_000_000L;

        var ours = Record(Pid, Ours, "ours");
        var stranger = Record(Pid, Stranger, "a stranger's");
        var prefix = Record(Pid, StrangerSharingOurPrefix, "a stranger sharing our prefix");

        // The control: the planted lines have the shape the product writes.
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
    /// The read a poll takes leaves out a file named for a day before the writer was created, and reads
    /// one of that day, a later day or no day.
    /// </summary>
    /// <remarks>A filter that leaves out the wrong file keeps a poll waiting for a record it never reads.</remarks>
    [Test]
    public async Task TheReadAPollTakesLeavesOutOnlyTheFilesNamedForADayBeforeTheWritersCreation()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-days");

        var directory = Directory.CreateDirectory(new LocalAppDataPaths(scratch.Path).LogDirectory).FullName;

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
    /// Within the background's log category and within the relay's, every line has an event id of its
    /// own, so that <c>Background[n]</c> and <c>Relay[n]</c> each name one line.
    /// </summary>
    /// <remarks>
    /// Each log class numbers its own lines, and classes that are handed the same logger share a
    /// category. Which logger a class gets is decided where the process is put together, so the list
    /// is kept by hand: add a class here when it starts to write under one of these loggers.
    /// </remarks>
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
                    typeof(BrowserAI.Page.PageServiceLog),
                    typeof(BrowserAI.Page.PageListener).GetNestedType("PageListenerLog", Nested)!,
                    typeof(BrowserAI.Page.FolderWindow).GetNestedType("FolderWindowLog", Nested)!,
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

        // The control: every class on the list has lines.
        await Assert.That(lines).IsGreaterThan(categories.Sum(category => category.Writers.Length));
        await Assert.That(string.Join(Environment.NewLine, clashes)).IsEmpty();
    }

    /// <summary>One whole record, in the form <see cref="FileLoggerProvider"/> writes it.</summary>
    private static string Record(int processId, long createdFileTime, string message) => string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"2026-08-29T20:00:00.0000000Z  made=2026-08-29T20:00:00.0000000Z  INFO   pid={processId}@{createdFileTime}  BrowserAI  {message}");

    /// <summary>
    /// Starts a probe that holds a session and stays up, waits for its own report, and answers with the
    /// pid and creation time a row names it by.
    /// </summary>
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
        // A file call on a share that does not answer blocks for 21 seconds, so a network path is refused
        // from its text. The address is one of the documentation range and never a real host.
        using var writer = new RollingFileWriter(@"\\192.0.2.1\browserai$\logs");

        writer.Write(LogLevel.Error, "a record that must not cost a network round trip");

        // This flag is set only by the check on the text, before any file call, so it proves that nothing
        // reached the network. A stopwatch would fail on a busy PC.
        await Assert.That(writer.RefusedNetworkDirectory).IsTrue();
        await Assert.That(writer.CurrentFile).IsNull();

        // The control: a local directory is written.
        using var scratch = await ScratchDirectory.CreateAsync("rollingwriter-local");
        using var local = new RollingFileWriter(scratch.Path);

        local.Write(LogLevel.Error, "a record that must reach disk");

        await Assert.That(local.RefusedNetworkDirectory).IsFalse();
        await Assert.That(local.CurrentFile).IsNotNull();

        // A mapped drive letter is a share as well. No test maps one, so the reading of the letter is handed in,
        // and the folder stands on a local drive, where it would be there if anything had made it.
        var mapped = Path.Combine(scratch.Path, "mapped");
        using var refused = new RollingFileWriter(mapped, volumeOf: static _ => new VolumeReading(VolumeKind.Network, null));

        refused.Write(LogLevel.Error, "a record that must not cost a network round trip");
        await refused.Swept.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(refused.RefusedNetworkDirectory).IsTrue();
        await Assert.That(refused.CurrentFile).IsNull();
        await Assert.That(Directory.Exists(mapped)).IsFalse();
    }

    /// <summary>
    /// A drive letter can stand for a folder on another letter, and that one for a share. The log is refused there
    /// too, and a sentence that names the log does not look for its files.
    /// </summary>
    /// <remarks>
    /// The letters are real and the share is not. Only the answer about the letters is asked for, because a file
    /// call would wait for that share.
    /// </remarks>
    [Test]
    public async Task ALogOnALetterThatLeadsToAShareIsRefusedToo()
    {
        using var mapped = DosDeviceAlias.MappedTo(DosDeviceAlias.UnreachableShare);
        using var substituted = DosDeviceAlias.Substituting(mapped.PathTo("folder"));

        foreach (var letter in new[] { mapped, substituted })
        {
            using var writer = new RollingFileWriter(letter.PathTo("logs"));

            await Assert.That(writer.RefusedNetworkDirectory).IsTrue().Because($"{letter.Letter} leads to a share");
        }

        // The folder stands on a local drive and holds the file, so an answer without the file shows that nobody
        // looked for it.
        using var scratch = await ScratchDirectory.CreateAsync("processlog-letter");

        var moment = DateTimeOffset.UtcNow;
        var file = Path.Combine(scratch.Path, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"browserai-{moment:yyyyMMdd}-000.log"));

        await File.WriteAllTextAsync(file, "a record");

        await Assert.That(RollingFileWriter.LogOf(scratch.Path, moment)).IsEqualTo(file);
        await Assert.That(RollingFileWriter.LogOf(scratch.Path, moment, static _ => new VolumeReading(VolumeKind.Network, null))).IsEqualTo(scratch.Path);
    }

    [Test]
    public async Task EveryConsoleProviderInTheStackIsPinnedToStderrAndIsNeverTheOnlyOne()
    {
        // Each console provider needs its own threshold argument, or Information goes to standard output,
        // the protocol channel. And whether the console provider empties its queue at the end of the
        // process is not known, so no record may exist there alone.
        var source = await RepositoryLayout.ReadCodeAsync(
            RepositoryLayout.ProductFile("Logging", "ProcessLog.cs"));

        var consoleCallSites = CountOf(source, "AddConsole(");
        var pinned = CountOf(source, "LogToStandardErrorThreshold = LogLevel.Trace");

        await Assert.That(consoleCallSites).IsGreaterThan(0);
        await Assert.That(pinned).IsEqualTo(consoleCallSites);

        // The process's stack has a console and a file. A session's stack has the file alone, because
        // nobody reads the background's standard error.
        var split = source.IndexOf("SessionLogging OpenSessionLog", StringComparison.Ordinal);

        // The control: a split that found nothing would count the first stack twice.
        await Assert.That(split).IsGreaterThan(0);

        var processStack = source[..split];
        var sessionStack = source[split..];

        await Assert.That(CountOf(processStack, "AddConsole(")).IsEqualTo(1);
        await Assert.That(CountOf(processStack, "new FileLoggerProvider(")).IsEqualTo(1);

        await Assert.That(CountOf(sessionStack, "AddConsole(")).IsEqualTo(0);
        await Assert.That(CountOf(sessionStack, "new FileLoggerProvider(")).IsEqualTo(1);

        // Nowhere else in the product is a console logger made, so one file is all of them.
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
    /// <c>WaitForExitAsync</c> returns only once both redirected readers have reached the end of their
    /// streams, so nothing a child wrote is still on its way.
    /// </summary>
    /// <remarks>
    /// The product relies on this instead of a second, bare <c>WaitForExit</c>. The order matters: the
    /// child ends before either reader starts, with its lines still in the pipe, so only a wait for the
    /// readers can count them all. Readers that start earlier have the lines anyway and prove nothing.
    /// </remarks>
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

        // Started outside a job, so the spawn record names it if this run is killed.
        await SpawnRecord.AddAsync(process.Id);

        // The end of its input is how the probe knows to end.
        await process.StandardInput.DisposeAsync();

        using var hang = new CancellationTokenSource(TestDefaults.ProcessHang);

        // Its end, awaited while no reader exists, so every line is still in the pipe.
        await process.WaitForExitAsync(hang.Token);

        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        // The wait under test.
        await process.WaitForExitAsync(hang.Token);

        // Read before anything else is awaited, or the readers get time of their own.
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

        // Many processes append to one file, and that no append writes over another is a property of
        // Windows and not of our code, so it is tested.
        var log = await ProbeProcess.ReadProcessLogAsync(scratch.Path);

        var missing = (from writer in Enumerable.Range(0, Processes)
                       from line in Enumerable.Range(0, LinesEach)
                       let marker = $"writer{writer}#{line}"
                       where !log.Contains(marker, StringComparison.Ordinal)
                       select marker).ToList();

        await Assert.That(string.Join(", ", missing)).IsEmpty();
    }

    /// <summary>
    /// A session's warnings are in the shared log whether or not its <c>debug</c> is on, each naming the
    /// session, and its lines below a warning only when it is on.
    /// </summary>
    /// <remarks>
    /// Windows starts the background with no console, so nobody reads its standard error, and a warning
    /// that went only there would be lost. Without <c>debug</c> nothing below a warning is written, which
    /// keeps the shared file small.
    /// </remarks>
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

                // The scope a session's lock begins names the session a second time.
                using (logger.BeginScope($"session={directory}"))
                {
                    ProcessLogProbe.Warned(logger, name, new InvalidOperationException($"{name} exception for https://shop.example/reset?token=hunter2"));
                }

                ProcessLogProbe.Wrote(logger, information);
                ProcessLogProbe.Detailed(logger, detail);
            }

            // A line that is not written is not composed either, which keeps the lower levels cheap.
            await Assert.That(quietLog.Factory.CreateLogger("BrowserAI.Tests.Session").IsEnabled(LogLevel.Information)).IsFalse();
            await Assert.That(loudLog.Factory.CreateLogger("BrowserAI.Tests.Session").IsEnabled(LogLevel.Trace)).IsFalse();

            // Closing one session's log leaves the shared file open for the others.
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

            // An exception is written whole, but for what its message may not bring here.
            await Assert.That(lineWith($"{name} exception for")).Contains("https://shop.example/...");
        }

        await Assert.That(lineWith("quiet afterwards warned.")).Contains($"{{session={quiet}}}");
        await Assert.That(string.Join('\n', lines)).DoesNotContain("hunter2", StringComparison.Ordinal);

        await Assert.That(lineWith("loud information")).Contains("  INFO   pid=").And.Contains($"{{session={loud}}}");
        await Assert.That(lineWith("loud detail")).Contains("  DEBUG  pid=").And.Contains($"{{session={loud}}}");

        await Assert.That(lines.Where(line => line.Contains("quiet information", StringComparison.Ordinal) || line.Contains("quiet detail", StringComparison.Ordinal))).IsEmpty();

        // Neither session's folder gained a file.
        await Assert.That(Directory.EnumerateFileSystemEntries(quiet)).IsEmpty();
        await Assert.That(Directory.EnumerateFileSystemEntries(loud)).IsEmpty();
    }

    /// <summary>Every record stands in its file of the shared log in the order it was written.</summary>
    /// <remarks>
    /// The time on a record has to be read inside the write gate. Read before it, a process can lose
    /// the race and write an earlier time behind a later one. Each file is judged by itself, because the gate is of
    /// one file: a process that waits too long for it goes on in the next file, beside those that stay.
    /// </remarks>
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

        var read = 0;
        var backwards = new List<string>();

        foreach (var file in Directory.EnumerateFiles(Path.Combine(scratch.Path, "logs"), "browserai-*.log"))
        {
            var stamps = WriteStampsIn(await TestFiles.ReadSharedAsync(file));

            read += stamps.Count;

            for (var i = 1; i < stamps.Count; i++)
            {
                if (stamps[i] < stamps[i - 1])
                {
                    backwards.Add($"record {i.ToString(System.Globalization.CultureInfo.InvariantCulture)} of {Path.GetFileName(file)} is stamped {stamps[i]:O}, behind the record before it at {stamps[i - 1]:O}");
                }
            }
        }

        // The control: the records were read.
        await Assert.That(read).IsGreaterThanOrEqualTo(Processes * LinesEach);

        await Assert.That(string.Join(Environment.NewLine, backwards.Take(10))).IsEmpty();
    }

    /// <summary>Every record names its writer by pid and creation time, and carries both of its times.</summary>
    /// <remarks>
    /// The log keeps thirty days and Windows gives pids out again within seconds, so a bare pid ends up
    /// naming a stranger. The creation time is spelled as in <c>browserai.lock</c>.
    /// </remarks>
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

        // Zero stands for a creation time that could not be read, and a check with it would call a live
        // process gone.
        var pair = WriterHeader().Match(lines[0]);

        await Assert.That(int.Parse(pair.Groups["pid"].Value, System.Globalization.CultureInfo.InvariantCulture))
            .IsEqualTo(Environment.ProcessId);
        await Assert.That(long.Parse(pair.Groups["created"].Value, System.Globalization.CultureInfo.InvariantCulture))
            .IsGreaterThan(0);
    }

    /// <summary>No file of the log is ever larger than its cap.</summary>
    /// <remarks>
    /// The size is read from the open file inside the gate and before the write. A counter of the
    /// process's own is wrong as soon as another process appends.
    /// </remarks>
    [Test]
    public async Task NoFileInTheSharedLogEverExceedsItsCap()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-cap");

        var directory = new LocalAppDataPaths(scratch.Path).LogDirectory;

        // 64 KiB a record: a few hundred writes fill two files, and each is far below the cap.
        var padding = new string('x', 64 * 1024);

        using (var writer = new RollingFileWriter(directory))
        {
            for (var i = 0; i < 260; i++)
            {
                writer.Write(LogLevel.Information, padding);
            }
        }

        var files = Directory.EnumerateFiles(directory, "browserai-*.log").Order(StringComparer.Ordinal).ToList();

        // The control: something rolled.
        await Assert.That(files.Count).IsGreaterThan(1);

        var over = files
            .Select(file => new FileInfo(file))
            .Where(file => file.Length > 8L * 1024 * 1024)
            .Select(file => $"{file.Name} is {file.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)} bytes, past the 8 MiB cap")
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, over)).IsEmpty();
    }

    /// <summary>
    /// A day that writes too much fills so many files and no more, and the last of them are kept for
    /// warnings and errors. One line says that the others are left out.
    /// </summary>
    /// <remarks>
    /// The files are small here, so that the test does not write 128 MiB. Each writer stands for a process.
    /// </remarks>
    [Test]
    public async Task ADayFillsSoManyFilesAndTheLastOfThemTakeWarningsOnly()
    {
        const int FileBytes = 4096;
        const int RecordsAFile = 4;

        using var scratch = await ScratchDirectory.CreateAsync("processlog-day");

        var padding = new string('x', FileBytes / (RecordsAFile + 1));

        for (var process = 0; process < 2; process++)
        {
            using var writer = new RollingFileWriter(scratch.Path, FileBytes, clock: new ManualClock());

            for (var i = 0; i < RollingFileWriter.FilesForWarnings * RecordsAFile * 2; i++)
            {
                writer.Write(LogLevel.Information, "ordinary " + padding);
            }

            writer.Write(LogLevel.Error, $"what went wrong in process {process}");
            writer.Write(LogLevel.Information, "ordinary and short");
        }

        var texts = new List<string>();

        foreach (var file in Directory.EnumerateFiles(scratch.Path).Order(StringComparer.Ordinal))
        {
            texts.Add(await File.ReadAllTextAsync(file));
            await Assert.That(texts[^1].Length).IsLessThanOrEqualTo(FileBytes);
        }

        await Assert.That(texts.Count).IsEqualTo(RollingFileWriter.FilesForEverything + 1);
        await Assert.That(texts[..^1].Where(static text => !text.Contains("ordinary xxx", StringComparison.Ordinal))).IsEmpty();

        // The file after them: what went wrong, and one line in each process that says what is left out.
        await Assert.That(texts[^1]).DoesNotContain("ordinary ");
        await Assert.That(texts[^1]).Contains("what went wrong in process 0").And.Contains("what went wrong in process 1");
        await Assert.That(CountOf(texts[^1], RollingFileWriter.DayIsFull)).IsEqualTo(2);
        await Assert.That(texts[^1]).Contains("  WARN   pid=");

        // A flood of warnings has an end as well.
        using (var writer = new RollingFileWriter(scratch.Path, FileBytes, clock: new ManualClock()))
        {
            for (var i = 0; i < RollingFileWriter.FilesForWarnings * RecordsAFile * 2; i++)
            {
                writer.Write(LogLevel.Warning, "warning " + padding);
            }
        }

        await Assert.That(Directory.EnumerateFiles(scratch.Path).Count()).IsEqualTo(RollingFileWriter.FilesForWarnings);
    }

    /// <summary>
    /// A line that is longer than a file may be is cut, with a word about it at its end. A file and a day then
    /// keep their limits whatever is written: an AI decides how long the text of a call is.
    /// </summary>
    [Test]
    public async Task ALineLongerThanAFileIsCutAndTheDayKeepsItsLimit()
    {
        const int FileBytes = 4096;

        using var scratch = await ScratchDirectory.CreateAsync("processlog-long");

        using (var writer = new RollingFileWriter(scratch.Path, FileBytes, clock: new ManualClock()))
        {
            writer.Write(LogLevel.Information, "a short line");

            // The euro sign takes three bytes, so of three lines that start one byte apart two would be cut inside one.
            for (var start = 0; start < 3; start++)
            {
                writer.Write(LogLevel.Information, new string('x', start) + new string('\u20AC', FileBytes));
            }

            for (var i = 0; i < RollingFileWriter.FilesForWarnings; i++)
            {
                writer.Write(LogLevel.Information, new string('i', FileBytes * 3));
            }

            for (var i = 0; i < RollingFileWriter.FilesForWarnings; i++)
            {
                writer.Write(LogLevel.Warning, new string('w', FileBytes * 3));
            }
        }

        var strict = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var files = Directory.EnumerateFiles(scratch.Path).Order(StringComparer.Ordinal).ToList();
        var cut = 0;

        foreach (var file in files)
        {
            var bytes = await File.ReadAllBytesAsync(file);

            await Assert.That(bytes.Length).IsLessThanOrEqualTo(FileBytes);

            var text = strict.GetString(bytes);

            await Assert.That(text).EndsWith("\n");
            cut += CountOf(text, "The rest of this line is left out");
        }

        await Assert.That(files.Count).IsEqualTo(RollingFileWriter.FilesForWarnings);

        // Every line but the short one, and the one that says that the day is full.
        await Assert.That(cut).IsEqualTo(RollingFileWriter.FilesForWarnings - 2);

        // A line that just fits is whole, and one byte more is one too many.
        await Assert.That(await LongestWrittenAsync(Path.Combine(scratch.Path, "fits"), FileBytes, tooMany: 0)).EndsWith("xx\n");
        await Assert.That(await LongestWrittenAsync(Path.Combine(scratch.Path, "too-long"), FileBytes, tooMany: 1)).Contains("The rest of this line is left out");
    }

    /// <summary>What the log holds after one line that fills a file to its last byte, or goes past it by some.</summary>
    private static async Task<string> LongestWrittenAsync(string directory, int fileBytes, int tooMany)
    {
        // The time before a record is as long for every record.
        var before = FileLoggerProvider.WriteStamp(DateTime.UtcNow).Length + 1;

        using (var writer = new RollingFileWriter(directory, fileBytes, clock: new ManualClock()))
        {
            writer.Write(LogLevel.Information, new string('x', fileBytes - before + tooMany));
        }

        var text = await File.ReadAllTextAsync(Directory.EnumerateFiles(directory).Single());

        await Assert.That(text.Length).IsLessThanOrEqualTo(fileBytes);
        return text;
    }

    /// <summary>
    /// The last file for ordinary lines can be the one that another program holds for a moment. The day is not
    /// full then: the next ordinary line tries that file again, also after a warning went into a file behind it.
    /// </summary>
    /// <param name="warned">Whether a warning is written while the file is held.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TheLastFileForOrdinaryLinesIsTriedAgainAfterItWasHeld(bool warned)
    {
        const int FileBytes = 4096;

        using var scratch = await ScratchDirectory.CreateAsync("processlog-last");

        for (var index = 0; index < RollingFileWriter.FilesForEverything - 1; index++)
        {
            await File.WriteAllTextAsync(FileOfTheDay(scratch.Path, index), new string('x', FileBytes));
        }

        var last = FileOfTheDay(scratch.Path, RollingFileWriter.FilesForEverything - 1);
        var behind = FileOfTheDay(scratch.Path, RollingFileWriter.FilesForEverything);

        using (var writer = new RollingFileWriter(scratch.Path, FileBytes, clock: new ManualClock()))
        {
            using (new FileStream(last, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                writer.Write(LogLevel.Information, "ordinary while it is held");

                if (warned)
                {
                    writer.Write(LogLevel.Warning, "a warning meanwhile");
                    writer.Write(LogLevel.Information, "ordinary while it is still held");
                }
            }

            writer.Write(LogLevel.Information, "ordinary once it is free");
            writer.Write(LogLevel.Warning, "a warning after that");
        }

        await Assert.That(await File.ReadAllTextAsync(last)).Contains("ordinary once it is free").And.Contains("a warning after that").And.DoesNotContain("held");
        await Assert.That(File.Exists(behind)).IsEqualTo(warned);

        if (warned)
        {
            await Assert.That(await File.ReadAllTextAsync(behind)).Contains("a warning meanwhile").And.DoesNotContain("ordinary").And.DoesNotContain(RollingFileWriter.DayIsFull);
        }
    }

    /// <summary>
    /// A line can go past a file that another program holds and find the ones behind it full. The day is not full then
    /// either: the next line goes back to the held file, and nothing says that ordinary lines end.
    /// </summary>
    [Test]
    [Arguments(LogLevel.Information, RollingFileWriter.FilesForEverything)]
    [Arguments(LogLevel.Warning, RollingFileWriter.FilesForWarnings)]
    public async Task AHeldFileIsTriedAgainAfterALineWentPastIt(LogLevel level, int files)
    {
        const int FileBytes = 4096;

        using var scratch = await ScratchDirectory.CreateAsync("processlog-past");

        var last = files - 1;

        for (var index = 0; index <= last; index++)
        {
            // The last one has room for a single byte, so it opens and takes no line.
            await File.WriteAllTextAsync(FileOfTheDay(scratch.Path, index), new string('x', index == last ? FileBytes - 1 : FileBytes));
        }

        var held = FileOfTheDay(scratch.Path, last - 1);

        using (var writer = new RollingFileWriter(scratch.Path, FileBytes, clock: new ManualClock()))
        {
            await using (var holder = await HeldAlone.TakeAsync(held))
            {
                holder.Empty();
                writer.Write(level, "a line while it is held");
                writer.Write(level, "a line while it is still held");
            }

            writer.Write(level, "a line once it is free");
        }

        await Assert.That(await File.ReadAllTextAsync(held)).Contains("a line once it is free").And.DoesNotContain("held");
        await Assert.That(File.Exists(FileOfTheDay(scratch.Path, last + 1))).IsFalse().Because("the log says that the day is full although one of its files has room");
    }

    /// <summary>The same when the last file is held as well: the next line does not wait for that one, and goes back to the file that is free.</summary>
    [Test]
    [Arguments(LogLevel.Information, RollingFileWriter.FilesForEverything)]
    [Arguments(LogLevel.Warning, RollingFileWriter.FilesForWarnings)]
    public async Task AHeldFileIsTriedAgainWhileTheLastOneIsHeldAsWell(LogLevel level, int files)
    {
        const int FileBytes = 4096;

        using var scratch = await ScratchDirectory.CreateAsync("processlog-two-held");

        var first = files - 3;

        for (var index = 0; index < first; index++)
        {
            await File.WriteAllTextAsync(FileOfTheDay(scratch.Path, index), new string('x', FileBytes));
        }

        // The one between them has room for a single byte, so it opens and takes no line.
        await File.WriteAllTextAsync(FileOfTheDay(scratch.Path, first + 1), new string('x', FileBytes - 1));

        using (var writer = new RollingFileWriter(scratch.Path, FileBytes, clock: new ManualClock()))
        using (new FileStream(FileOfTheDay(scratch.Path, files - 1), FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
        {
            using (new FileStream(FileOfTheDay(scratch.Path, first), FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                writer.Write(level, "a line while both are held");
                writer.Write(level, "a line while both are still held");
            }

            writer.Write(level, "a line once one of them is free");
        }

        await Assert.That(await File.ReadAllTextAsync(FileOfTheDay(scratch.Path, first))).Contains("a line once one of them is free").And.DoesNotContain("held");
    }

    /// <summary>
    /// A line that goes back to the file that was held asks no more for a lock that a line has waited for in vain. Each
    /// time would hold up every line of this process for two seconds.
    /// </summary>
    /// <remarks>What is written once that lock is free again shows it: a line that asked for the lock would be in that file.</remarks>
    [Test]
    public async Task ALineThatGoesBackToAHeldFileWaitsForNoLockASecondTime()
    {
        const int FileBytes = 4096;

        using var scratch = await ScratchDirectory.CreateAsync("processlog-held-and-locked");

        var locked = RollingFileWriter.FilesForEverything - 1;
        var held = locked - 1;

        for (var index = 0; index < held; index++)
        {
            await File.WriteAllTextAsync(FileOfTheDay(scratch.Path, index), new string('x', FileBytes));
        }

        using (var writer = new RollingFileWriter(scratch.Path, FileBytes, clock: new ManualClock()))
        {
            using (new FileStream(FileOfTheDay(scratch.Path, held), FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await Task.Run(() => WriteWhileTheLockIsHeld(writer, FileOfTheDay(scratch.Path, locked))).WaitAsync(TestDefaults.InProcessHang);
                writer.Write(LogLevel.Information, "a line after the lock was let go");
            }

            writer.Write(LogLevel.Information, "a line once the held file is free");
        }

        await Assert.That(await File.ReadAllTextAsync(FileOfTheDay(scratch.Path, locked))).IsEmpty();
        await Assert.That(await File.ReadAllTextAsync(FileOfTheDay(scratch.Path, held))).Contains("a line once the held file is free").And.DoesNotContain("the lock");
    }

    /// <summary>
    /// A line that finds as many files held as it may try goes back to the one that was held before, and so do the lines
    /// after it. Not one is lost while a file is free.
    /// </summary>
    [Test]
    public async Task AFileThatIsFreeAgainTakesTheLinesWhileTheOnesBehindItAreHeld()
    {
        const int FileBytes = 4096;

        using var scratch = await ScratchDirectory.CreateAsync("processlog-behind-held");

        var files = Enumerable.Range(0, RollingFileWriter.FilesTried + 2).Select(index => FileOfTheDay(scratch.Path, index)).ToList();

        using (var writer = new RollingFileWriter(scratch.Path, FileBytes, clock: new ManualClock()))
        {
            using (new FileStream(files[0], FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
            {
                // With the time before it and the line end behind it, it leaves room for no other line.
                writer.Write(LogLevel.Information, "fills the second file" + new string('.', FileBytes - 64));
            }

            await using var held = await HeldAlone.TakeAsync([.. files[2..]]);

            writer.Write(LogLevel.Information, "an ordinary line once the first file is free");
            writer.Write(LogLevel.Warning, "a warning after that, with the others still held");
        }

        await Assert.That(await File.ReadAllTextAsync(files[1])).Contains("fills the second file");
        await Assert.That(await File.ReadAllTextAsync(files[0])).Contains("an ordinary line once the first file is free").And.Contains("a warning after that");
    }

    /// <summary>
    /// A record goes into the next file when today's is open in a program that shares it with nobody, and
    /// once that program is gone, a new process uses the first file again.
    /// </summary>
    [Test]
    public async Task ARecordGoesIntoTheNextFileWhileTodaysCannotBeOpened()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-refused");

        var files = Enumerable.Range(0, RollingFileWriter.FilesTried + 1).Select(index => FileOfTheDay(scratch.Path, index)).ToList();

        using (new FileStream(files[0], FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
        using (var writer = new RollingFileWriter(scratch.Path, clock: new ManualClock()))
        {
            writer.Write(LogLevel.Information, "the first file is held");
        }

        await Assert.That(await File.ReadAllTextAsync(files[1])).Contains("the first file is held");

        // With every file that one record tries held, that record is lost. The writer looks for the first file
        // again after that, and does not move up by three with every record.
        using (var writer = new RollingFileWriter(scratch.Path, clock: new ManualClock()))
        {
            await using (await HeldAlone.TakeAsync([.. files[..RollingFileWriter.FilesTried]]))
            {
                writer.Write(LogLevel.Information, "three files are held");
            }

            writer.Write(LogLevel.Information, "all are free");
        }

        await Assert.That(File.Exists(files[^1])).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(files[0])).Contains("all are free").And.DoesNotContain("three files are held");
    }

    /// <summary>
    /// A test that cannot have all the files it asks for lets the others go. One that it kept would be a locked log for
    /// whatever comes next.
    /// </summary>
    [Test]
    public async Task ATestThatCannotHoldEveryFileLetsGoOfTheOthers()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-held-in-part");

        var first = Path.Combine(scratch.Path, "first.log");
        var folder = Directory.CreateDirectory(Path.Combine(scratch.Path, "second.log")).FullName;

        await File.WriteAllTextAsync(first, "a record");
        _ = await Assert.That(async () => await HeldAlone.TakeAsync(first, folder)).Throws<UnauthorizedAccessException>();

        // At once: this one says so when this process still has the file open.
        await using var free = await TestFiles.OpenAloneAsync(first, FileAccess.Read);

        await Assert.That(free.Length).IsGreaterThan(0);
    }

    /// <summary>Files that this test has open and shares with nobody, as another program can.</summary>
    /// <remarks>
    /// One that is there is opened once no other program has it: a virus scanner reads what was just written, also in a
    /// file that this process has read a moment ago.
    /// </remarks>
    private sealed class HeldAlone : IAsyncDisposable
    {
        private readonly List<FileStream> _streams = [];

        private HeldAlone()
        {
        }

        /// <summary>Opens the files, and makes those that are not there. When one cannot be had, the others are let go.</summary>
        public static async Task<HeldAlone> TakeAsync(params string[] files)
        {
            var held = new HeldAlone();

            try
            {
                foreach (var file in files)
                {
                    if (File.Exists(file))
                    {
                        held._streams.Add(await TestFiles.OpenAloneAsync(file, FileAccess.Write));
                    }
                    else
                    {
                        held._streams.Add(new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous));
                    }
                }

                return held;
            }
            catch
            {
                await held.DisposeAsync();
                throw;
            }
        }

        /// <summary>Takes out what the files hold.</summary>
        public void Empty() => _streams.ForEach(static stream => stream.SetLength(0));

        public async ValueTask DisposeAsync()
        {
            foreach (var stream in _streams)
            {
                await stream.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// A process that is suspended while it writes a record holds the lock of the file, and nobody waits
    /// for it without end: the record goes into the next file.
    /// </summary>
    [Test]
    public async Task ARecordGoesIntoTheNextFileWhileTheLockOfTodaysIsNotLetGo()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-lock");
        using var writer = new RollingFileWriter(scratch.Path, clock: new ManualClock());

        writer.Write(LogLevel.Information, "before");

        // On a thread of the pool, because a write that never returns would hold the test itself.
        await Task.Run(() => WriteWhileTheLockIsHeld(writer, FileOfTheDay(scratch.Path, 0))).WaitAsync(TestDefaults.InProcessHang);

        // The lock is free again, and what was written last shows that this process stays with the next file.
        writer.Write(LogLevel.Information, "after");
        writer.Dispose();

        await Assert.That(await File.ReadAllTextAsync(FileOfTheDay(scratch.Path, 0))).Contains("before").And.DoesNotContain("while the lock is held");
        await Assert.That(await File.ReadAllTextAsync(FileOfTheDay(scratch.Path, 1))).Contains("while the lock is held").And.Contains("after");
    }

    /// <summary>
    /// A line can wait for the lock of a file until after midnight. It gets the time of after the wait, so it goes
    /// into the new day's first file: whoever looks for what a crash left opens the files of that day.
    /// </summary>
    /// <param name="full">Whether the file it waits at has no room for it.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ALineThatMeetsMidnightAtTheLockGoesIntoTheNewDay(bool full)
    {
        const int FileBytes = 4096;

        using var scratch = await ScratchDirectory.CreateAsync("processlog-midnight");

        // The clock starts at a midnight.
        var clock = new ManualClock();
        var lastTick = TimeSpan.FromTicks(ManualClock.OneTick);

        clock.Advance(TimeSpan.FromDays(1) - lastTick);

        using (var writer = new RollingFileWriter(scratch.Path, FileBytes, clock: clock))
        {
            writer.Write(LogLevel.Information, "the line before it" + (full ? new string('.', FileBytes - 64) : string.Empty));

            // The first reading is for the day, the second for the line, once the lock is held.
            clock.AtTheNextReading(() => clock.Advance(lastTick));
            writer.Write(LogLevel.Critical, "the last line of a process that crashes");
        }

        string[] expected = ["browserai-19700101-000.log", "browserai-19700102-000.log"];

        await Assert.That(Directory.EnumerateFiles(scratch.Path).Select(static file => Path.GetFileName(file))).IsEquivalentTo(expected);
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(scratch.Path, expected[0]))).Contains("the line before it").And.DoesNotContain("the last line of a process that crashes");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(scratch.Path, expected[1]))).Contains("the last line of a process that crashes");
    }

    /// <summary>
    /// The line that says that a day's files are full can meet midnight as well. It is not true of the new day, so it is
    /// left out, and the record that did not fit goes into the new day's first file.
    /// </summary>
    [Test]
    public async Task TheLineThatSaysThatADayIsFullStaysOutOfTheNextDay()
    {
        const int FileBytes = 4096;

        using var scratch = await ScratchDirectory.CreateAsync("processlog-full-midnight");

        for (var index = 0; index < RollingFileWriter.FilesForEverything; index++)
        {
            await File.WriteAllTextAsync(Path.Combine(scratch.Path, $"browserai-19700101-{index:D3}.log"), new string('.', FileBytes));
        }

        // The clock starts at a midnight.
        var clock = new ManualClock();
        var lastTick = TimeSpan.FromTicks(ManualClock.OneTick);

        clock.Advance(TimeSpan.FromDays(1) - lastTick);

        using (var writer = new RollingFileWriter(scratch.Path, FileBytes, clock: clock))
        {
            // The first reading is for the day, the second for the line that says that it is full, once the lock is held.
            clock.AtTheNextReading(() => clock.Advance(lastTick));
            writer.Write(LogLevel.Information, "an ordinary record");
        }

        string[] ofTheNewDay = ["browserai-19700102-000.log"];

        await Assert.That(Directory.EnumerateFiles(scratch.Path, "browserai-19700102-*").Select(static file => Path.GetFileName(file))).IsEquivalentTo(ofTheNewDay);
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(scratch.Path, ofTheNewDay[0]))).Contains("an ordinary record").And.DoesNotContain(RollingFileWriter.DayIsFull);
    }

    /// <summary>Holds the lock as another process does, through a handle of its own, and writes one record meanwhile.</summary>
    private static void WriteWhileTheLockIsHeld(RollingFileWriter writer, string file)
    {
        using var opened = NativeFile.OpenForLockedAppend(file, shareDelete: false);
        using var handle = NativeFile.OpenForTheGate(opened);
        using var claim = NativeFile.TakeGate(handle, ProcessBounds.LogLockPatience);

        writer.Write(LogLevel.Information, claim.Taken ? "while the lock is held" : "while the test does not have the lock");
    }

    /// <summary>The path of one log file of the day at which a <see cref="ManualClock"/> starts.</summary>
    /// <remarks>
    /// A test that names its files gives its writer that clock. By the PC's clock a new day can begin between the
    /// two, and the writer would then rightly use other files than the test looks in.
    /// </remarks>
    private static string FileOfTheDay(string directory, int index) => Path.Combine(
        directory,
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"browserai-19700101-{index:D3}.log"));

    /// <summary>One old file that somebody has open does not keep the other old files.</summary>
    /// <remarks>Windows lists the names in order, so the file that is held here is met first.</remarks>
    [Test]
    public async Task AnOldFileThatIsHeldDoesNotKeepTheOthers()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-sweep");

        var old = Enumerable.Range(1, 3).Select(day => Path.Combine(scratch.Path, $"browserai-2020010{day}-000.log")).ToList();

        foreach (var file in old)
        {
            await File.WriteAllTextAsync(file, "old");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-ProcessBounds.ProcessLogRetentionDays - 1));
        }

        // The sweep tries each of them once.
        await KeptOnRed.WaitUntilOthersLetGoAsync(scratch.Path);

        using (new FileStream(old[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.Asynchronous))
        using (var writer = new RollingFileWriter(scratch.Path))
        {
            await writer.Swept.WaitAsync(TestDefaults.InProcessHang);
        }

        await Assert.That(Directory.GetFiles(scratch.Path)).IsEquivalentTo([old[0]]);
    }

    /// <summary>
    /// A sentence that sends a person to the log names every file of the day it is about, whatever later days have,
    /// and the folder for a day that has none. What a process wrote last can stand before the last file: whoever
    /// starts after a crash writes too, and that line can begin the next file.
    /// </summary>
    [Test]
    public async Task TheLogOfAMomentIsEveryFileOfItsDay()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-of-a-moment");

        foreach (var name in new[] { "browserai-20261228-000.log", "browserai-20261229-000.log", "browserai-20261229-001.log" })
        {
            await File.WriteAllTextAsync(Path.Combine(scratch.Path, name), "a record");
        }

        var lastSecond = new DateTimeOffset(2026, 12, 28, 23, 59, 59, TimeSpan.Zero);

        await Assert.That(RollingFileWriter.LogOf(scratch.Path, lastSecond)).IsEqualTo(Path.Combine(scratch.Path, "browserai-20261228-000.log"));

        // A second later, told in a time zone where it is still the day before: the files go by UTC.
        await Assert.That(RollingFileWriter.LogOf(scratch.Path, lastSecond.AddSeconds(1).ToOffset(TimeSpan.FromHours(-8))))
            .IsEqualTo(Path.Combine(scratch.Path, "browserai-20261229-*.log"));

        await Assert.That(RollingFileWriter.LogOf(scratch.Path, lastSecond.AddDays(-1))).IsEqualTo(scratch.Path);

        // A number can be missing: a file that could not be opened is left out, and one can be deleted.
        await File.WriteAllTextAsync(Path.Combine(scratch.Path, "browserai-20261227-002.log"), "a record");
        await Assert.That(RollingFileWriter.LogOf(scratch.Path, lastSecond.AddDays(-1))).IsEqualTo(Path.Combine(scratch.Path, "browserai-20261227-002.log"));

        await File.WriteAllTextAsync(Path.Combine(scratch.Path, "browserai-20261227-000.log"), "a record");
        await Assert.That(RollingFileWriter.LogOf(scratch.Path, lastSecond.AddDays(-1))).IsEqualTo(Path.Combine(scratch.Path, "browserai-20261227-*.log"));

        // The names are the writer's own.
        const int FileBytes = 4096;

        var directory = Path.Combine(scratch.Path, "written");
        var clock = new ManualClock();
        using var crashing = new RollingFileWriter(directory, FileBytes, clock: clock);

        crashing.Write(LogLevel.Critical, "the last line of a process that crashed");

        await Assert.That(RollingFileWriter.LogOf(directory, clock.GetUtcNow())).IsEqualTo(crashing.CurrentFile);

        // Another process starts and its first line needs a file of its own.
        using var next = new RollingFileWriter(directory, FileBytes, clock: clock);

        next.Write(LogLevel.Information, new string('x', FileBytes / 2));
        next.Write(LogLevel.Information, new string('x', FileBytes / 2));

        await Assert.That(next.CurrentFile).IsNotEqualTo(crashing.CurrentFile);

        var found = Directory.EnumerateFiles(directory, Path.GetFileName(RollingFileWriter.LogOf(directory, clock.GetUtcNow())));

        await Assert.That(found).Contains(crashing.CurrentFile!).And.Contains(next.CurrentFile!);
    }

    /// <summary>Nothing can delete the shared log while a writer holds it open.</summary>
    /// <remarks>
    /// Opened with <c>FILE_SHARE_DELETE</c> the live log could be deleted or renamed, and every later
    /// write would succeed into a file that is gone, with no error. The price is that nobody can
    /// remove today's file while any BrowserAI runs.
    /// </remarks>
    [Test]
    public async Task TheSharedLogCannotBeUnlinkedWhileAWriterHoldsIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("processlog-unlink");

        using var log = ProcessLog.Create(new LocalAppDataPaths(scratch.Path), LogLevel.Information);

        var logger = log.Factory.CreateLogger("BrowserAI.Test");

        ProcessLogProbe.Wrote(logger, nameof(TheSharedLogCannotBeUnlinkedWhileAWriterHoldsIt));

        var file = log.CurrentFile;

        await Assert.That(file).IsNotNull();

        // The delete is refused and a reader is still let in. A delete is a sharing violation, which .NET
        // reports as IOException; a rename over an open file is an UnauthorizedAccessException.
        await Assert.That(() => File.Delete(file!)).Throws<IOException>();
        await Assert.That(await ProbeProcess.ReadProcessLogAsync(scratch.Path)).IsNotEmpty();
        await Assert.That(File.Exists(file!)).IsTrue();
    }

    /// <summary>The write times in a log, in the order the file holds them.</summary>
    private static List<DateTime> WriteStampsIn(string log) =>
        [.. log.Split('\n')
            .Select(line => WriterHeader().Match(line))
            .Where(match => match is { Success: true, Index: 0 })
            .Select(match => DateTime.ParseExact(
                match.Groups["written"].Value,
                "O",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind))];

    /// <summary>One record's header: the write time, the creation time, the level, and the writer.</summary>
    /// <remarks>
    /// Not shared with <c>SaturationTests</c>: that one proves that a header appears only at the start of
    /// a line and this one reads its fields, and a change for one could weaken the other.
    /// </remarks>
    [System.Text.RegularExpressions.GeneratedRegex(
        @"^(?<written>\d{4}-\d{2}-\d{2}T[\d:.]+Z)\s\smade=(?<made>\d{4}-\d{2}-\d{2}T[\d:.]+Z)\s\s\S+\s+pid=(?<pid>\d+)@(?<created>\d+)\s\s")]
    private static partial System.Text.RegularExpressions.Regex WriterHeader();
}

/// <summary>Log messages the tests write through the real logging path, because <c>CA1848</c> refuses a <c>LogInformation</c> call.</summary>
internal static partial class ProcessLogProbe
{
    /// <summary>Writes one record.</summary>
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "{Test} wrote this record.")]
    public static partial void Wrote(ILogger logger, string test);

    /// <summary>Writes one warning.</summary>
    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "{What} warned.")]
    public static partial void Warned(ILogger logger, string what, Exception? exception);

    /// <summary>Writes one debug record.</summary>
    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "{What} said this.")]
    public static partial void Detailed(ILogger logger, string what);
}
