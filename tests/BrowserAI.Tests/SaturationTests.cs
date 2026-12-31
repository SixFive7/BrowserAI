// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The number of clients BrowserAI is designed for, run for real: a hundred relays, one background
/// with a hundred sessions, and real browsers under some of them.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here asserts a time or a rate. What is asserted is true or false whatever the machine is
/// doing: every relay answered, every session belongs to one relay, every browser is in the
/// background's job, nothing is alive after the jobs close, and the shared process log is still
/// readable.
/// </para>
/// <para>
/// The process log is the real one under <c>%LocalAppData%\BrowserAI\logs</c>, because that is the
/// file so many processes write to at once. Everything else goes to scratch.
/// </para>
/// </remarks>
internal sealed partial class SaturationTests
{
    /// <summary>
    /// How many relays, and sessions, run at once: about eight editor windows with a dozen AI sessions
    /// each. It is the number BrowserAI is designed for, so do not lower it to make the test pass.
    /// </summary>
    private const int Processes = 100;

    /// <summary>
    /// How many of those also launch, close and relaunch a real Chromium.
    /// </summary>
    /// <remarks>
    /// Each browser is about eight processes and several hundred megabytes. BrowserAI holds at 24 as
    /// well, but on a machine with 32 cores that took the processor away from other tests, which then
    /// failed on their time bounds.
    /// </remarks>
    private const int WithBrowsers = 8;

    /// <summary>How long a real browser tree gets to die once its job has closed.</summary>
    private static readonly TimeSpan TeardownPatience = TestDefaults.ProcessHang;

    /// <summary>
    /// How long one peer's conversation may take before it is reported as stuck, with its own stderr.
    /// It is not a budget: many processes and browsers start at once.
    /// </summary>
    private static readonly TimeSpan Conversation = TestDefaults.BrowserHang;

    [Test]
    [Property("Ring", "Browser")]
    // Without a key it runs beside nothing at all. The test is about a machine that BrowserAI
    // itself keeps busy, and beside other tests their time bounds would fail and not its own claims.
    [NotInParallel]
    public async Task TheDesignPointHoldsWithEveryProcessBrowserAndSessionAtOnce()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var scratch = await ScratchDirectory.CreateAsync("saturation");

        var logsBefore = LogFilesNow();
        var started = DateTimeOffset.UtcNow;

        // The one background, in a job of this test's own, as the Task Scheduler's job holds it in
        // production, on a pipe nothing else serves.
        using var backgroundJob = JobObject.CreateKillOnClose();

        var environment = PublishedSlice.InheritedEnvironment();
        var pipe = PublishedBackground.NewPipeName();
        var record = PublishedBackground.RecordFor([], pipe);

        using var background = await PublishedBackground.StartAsync(backgroundJob, scratch.Path, environment, pipe, []);

        // Read while the background is certainly alive. The shared log is matched on pid and creation
        // time together, because Windows reuses pids.
        var backgroundCreated = ProcessIdentity.CreationTimeOf(background.Id);

        var peers = Enumerable.Range(0, Processes).Select(index => new Peer(index, scratch.Path, pipe)).ToList();

        try
        {
            // Everything at once and no throttle: the load is what is tested.
            var reports = await Task.WhenAll(peers.Select(peer => peer.OpenAsync()));

            // 1. Every relay answered.

            await Assert.That(FailuresOf(reports)).IsEmpty();
            await Assert.That(reports.Length).IsEqualTo(Processes);

            // 2. Every session belongs to exactly one relay, and the background holds it.

            // The answer a peer got names its own directory. Asserted over the whole set, so that two
            // sessions that got crossed show up as one directory claimed twice.
            var claimed = reports.GroupBy(report => report.Session, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() is not 1)
                .Select(group => $"{group.Key} was claimed by peers {string.Join(", ", group.Select(report => report.Index))}")
                .ToList();

            await Assert.That(string.Join(Environment.NewLine, claimed)).IsEmpty();

            var mixedUp = reports
                .Where(report => reports.Any(other => other.Index != report.Index
                    && report.InitText.Contains(other.Session, StringComparison.OrdinalIgnoreCase)))
                .Select(report => $"peer {report.Index.ToString(CultureInfo.InvariantCulture)}'s init answer names another peer's session")
                .ToList();

            await Assert.That(string.Join(Environment.NewLine, mixedUp)).IsEmpty();

            // And on disk: the lock in each session directory names the background, because a relay
            // holds no session.
            var misheld = reports
                .Where(report => report.LockHolder != background.Id)
                .Select(report => $"peer {report.Index.ToString(CultureInfo.InvariantCulture)}: {report.Session} records holder pid {report.LockHolder.ToString(CultureInfo.InvariantCulture)}, but the background that holds every session is {background.Id.ToString(CultureInfo.InvariantCulture)}")
                .ToList();

            await Assert.That(string.Join(Environment.NewLine, misheld)).IsEmpty();

            // 3. A relay's job holds the relay alone, and the background's job holds everything else.

            // A relay starts nothing, so one client that ends its job cannot take another client's
            // browser with it.
            var holding = reports
                .Where(report => report.JobMembers.Count is not 1 || report.JobMembers[0].ProcessId != report.ProcessId)
                .Select(report => $"peer {report.Index.ToString(CultureInfo.InvariantCulture)}'s job held {string.Join(", ", report.JobMembers.Select(member => $"pid {member.ProcessId.ToString(CultureInfo.InvariantCulture)} ({member.ImagePath})"))}, where its relay, pid {report.ProcessId.ToString(CultureInfo.InvariantCulture)}, is the only process it may hold")
                .ToList();

            await Assert.That(string.Join(Environment.NewLine, holding)).IsEmpty();

            // Counted with every session open: a Playwright server per session and no other. A shared
            // one, or one for nobody, gives another number.
            var census = Observe(backgroundJob.ProcessIds());
            var cli = new BrowserAI.Runtime.PayloadLayout(Path.Combine(PublishedSlice.Directory, "payload")).PlaywrightMcpCli;
            var playwrights = census.Count(member => member.ImagePath?.EndsWith(@"payload\node\node.exe", StringComparison.OrdinalIgnoreCase) is true
                && ProcessCommandLine.Of(member.ProcessId)?.Contains(cli, StringComparison.OrdinalIgnoreCase) is true);

            await Assert.That(playwrights).IsEqualTo(Processes)
                .Because($"{Processes.ToString(CultureInfo.InvariantCulture)} sessions are open in one background, and its job held {census.Count.ToString(CultureInfo.InvariantCulture)} process(es)");

            // Each peer that launched a browser has one in the background's job, started on its own
            // session's profile.
            var browsers = census
                .Where(member => member.ImagePath?.StartsWith(BrowserAiPaths.BrowsersDirectory, StringComparison.OrdinalIgnoreCase) is true)
                .Select(member => ProcessCommandLine.Of(member.ProcessId) ?? string.Empty)
                .ToList();

            var withoutABrowser = reports
                .Where(report => report.LaunchesABrowser
                    && !browsers.Any(line => line.Contains(report.Session + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                .Select(report => $"peer {report.Index.ToString(CultureInfo.InvariantCulture)} navigated and no process in the background's job runs out of the browsers root on its session's profile")
                .ToList();

            await Assert.That(string.Join(Environment.NewLine, withoutABrowser)).IsEmpty();

            // The closing half of every conversation, all at once.

            var closed = await Task.WhenAll(peers.Select(peer => peer.DestroyAsync()));

            await Assert.That(string.Join(Environment.NewLine + Environment.NewLine, closed.Where(failure => failure is not null))).IsEmpty();

            // 4. Nothing is alive after the jobs close.

            var recorded = reports.SelectMany(report => report.JobMembers).Concat(census).ToList();

            foreach (var peer in peers)
            {
                await peer.DisposeAsync();
            }

            backgroundJob.Dispose();

            var survivors = await WaitForNoneAliveAsync(recorded, TeardownPatience);

            await Assert.That(string.Join(
                Environment.NewLine,
                survivors.Select(member => $"pid {member.ProcessId.ToString(CultureInfo.InvariantCulture)} ({member.ImagePath}) was still alive after every job closed")))
                .IsEmpty();

            // 5. The shared process log is still readable.

            var (lines, writers) = await ReadProcessLogSinceAsync(logsBefore, started);

            // Only this run's own processes count, by pid and creation time. The log is shared by the
            // whole machine and keeps thirty days, in which Windows reuses pids, so a pid alone can be
            // answered by the record of another process.
            var ours = new HashSet<(int Pid, long Created)>(reports.Select(report => (report.ProcessId, report.ProcessCreated))) { (background.Id, backgroundCreated) };

            var torn = TornRecordsThisRunWasPartyTo(lines, ours);

            await Assert.That(string.Join(Environment.NewLine, torn)).IsEmpty();

            // The check above means something only when the log really holds this run's records.

            var written = lines.Count(line =>
                RecordHeader().Match(line) is { Success: true, Index: 0 } header
                && WriterOf(header) is { } writer
                && ours.Contains(writer));

            await Assert.That(written).IsGreaterThanOrEqualTo(Processes)
                .Because($"{ours.Count.ToString(CultureInfo.InvariantCulture)} processes ran and the shared log holds {lines.Count.ToString(CultureInfo.InvariantCulture)} line(s) across {LogFilesNow().Count.ToString(CultureInfo.InvariantCulture)} file(s)");

            // Every relay, and the background, really did write into it.
            var missing = reports
                .Where(report => !writers.Contains((report.ProcessId, report.ProcessCreated)))
                .Select(report => $"peer {report.Index.ToString(CultureInfo.InvariantCulture)} (pid {report.ProcessId.ToString(CultureInfo.InvariantCulture)}) wrote no record into the shared process log")
                .ToList();

            if (!writers.Contains((background.Id, backgroundCreated)))
            {
                missing.Add($"the background (pid {background.Id.ToString(CultureInfo.InvariantCulture)}) wrote no record into the shared process log");
            }

            await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();

            // 6. Every peer destroyed its own session, so no entry of the machine's session index may
            // still point into this test's scratch root.
            await Assert.That(string.Join(Environment.NewLine, await IndexEntriesPointingIntoAsync(scratch.Path))).IsEmpty();
        }
        finally
        {
            foreach (var peer in peers)
            {
                await peer.DisposeAsync();
            }

            backgroundJob.Dispose();

            // The moment the background's job was closed: what its pid makes after this belongs to a
            // later process with the same number.
            ReclaimOurOwnBookkeeping(background.Id, backgroundCreated, DateTime.UtcNow.ToFileTimeUtc());

            try
            {
                File.Delete(record);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Left for the next run: a stale record names a pid that is gone.
            }
        }
    }

    /// <summary>
    /// Another process's torn record is not this run's failure, and one this run had a part in is.
    /// </summary>
    /// <remarks>
    /// The test above cannot show this, because a log without a torn record passes either way. The
    /// planted lines go through <see cref="RecordHeader"/> too, so this fails when the log's format
    /// changes and the expression no longer follows it.
    /// </remarks>
    [Test]
    public async Task AStrangersTornRecordIsNotThisRunsAndOneThisRunWasPartyToIs()
    {
        // Odd, and Windows pids are multiples of four, so none of these is a real process.
        const int Ours = 4242;
        const int Stranger = 9191;
        const int AnotherStranger = 9193;

        // Another process that had our pid, long before this run.
        const long Earlier = 132000000000000000;

        var ours = new HashSet<(int Pid, long Created)> { (Ours, SyntheticCreated) };

        // The expression really finds a header in the middle of such a line, so an empty result below
        // means "ignored" and not "never matched".
        await Assert.That(RecordHeader().Count(Torn(Stranger, AnotherStranger))).IsEqualTo(2);

        // A tear between two other processes, still in the machine's log.
        await Assert.That(TornRecordsThisRunWasPartyTo([Torn(Stranger, AnotherStranger)], ours)).IsEmpty();

        // Whole records, ours and a stranger's, are not tears.
        await Assert.That(TornRecordsThisRunWasPartyTo([SyntheticRecord(Ours), SyntheticRecord(Stranger)], ours)).IsEmpty();

        // Somebody else's bytes landed inside our record.
        await Assert.That(TornRecordsThisRunWasPartyTo([Torn(Ours, Stranger)], ours).Count).IsEqualTo(1);

        // And our bytes landed inside somebody else's, which is the same defect.
        await Assert.That(TornRecordsThisRunWasPartyTo([Torn(Stranger, Ours)], ours).Count).IsEqualTo(1);

        // Our pid on another process's record is a stranger's history, at either end.
        await Assert.That(TornRecordsThisRunWasPartyTo([SyntheticRecord(Ours, Earlier) + SyntheticRecord(Stranger)], ours)).IsEmpty();
        await Assert.That(TornRecordsThisRunWasPartyTo([SyntheticRecord(Stranger) + SyntheticRecord(Ours, Earlier)], ours)).IsEmpty();

        // At most ten are reported, not one per line.
        await Assert.That(TornRecordsThisRunWasPartyTo(
            [.. Enumerable.Repeat(Torn(Ours, Stranger), 25)],
            ours).Count)
            .IsEqualTo(10);
    }

    /// <summary>
    /// One process's record with another's spliced into it, which is what a torn append looks like on
    /// disk.
    /// </summary>
    private static string Torn(int interrupted, int interrupting) =>
        SyntheticRecord(interrupted) + SyntheticRecord(interrupting);

    /// <summary>The creation time a synthetic record's writer has unless a test says otherwise.</summary>
    private const long SyntheticCreated = 133000000000000000;

    /// <summary>One whole record, in the form <c>FileLoggerProvider</c> writes.</summary>
    private static string SyntheticRecord(int processId, long created = SyntheticCreated) => string.Create(
        CultureInfo.InvariantCulture,
        $"2026-08-24T03:38:00.0000000Z  made=2026-08-24T03:38:00.0000000Z  INFO   pid={processId}@{created}  BrowserAI  a record");

    /// <summary>
    /// The torn records among these lines in which one of this run's processes had a part, at either
    /// end of the tear. At most ten.
    /// </summary>
    /// <remarks>
    /// The log is shared by the whole machine, so an old tear by another checkout's processes may not
    /// fail this run. Do not filter by the file's write time for that: see
    /// <see cref="ReadProcessLogSinceAsync"/>.
    /// </remarks>
    private static List<string> TornRecordsThisRunWasPartyTo(IReadOnlyList<string> lines, HashSet<(int Pid, long Created)> ours)
    {
        var found = new List<string>();

        foreach (var line in lines)
        {
            var headers = RecordHeader().Matches(line);

            if (!headers.Any(header => WriterOf(header) is { } writer && ours.Contains(writer)))
            {
                continue;
            }

            foreach (var header in headers.Where(header => header.Index is not 0))
            {
                found.Add(
                    $"a record header starts at offset {header.Index.ToString(CultureInfo.InvariantCulture)} of a line, so two processes' bytes are interleaved: {(line.Length <= 300 ? line : line[..300] + "...")}");

                if (found.Count is 10)
                {
                    return found;
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Removes the instance directory this test's own background left in the real app root. BrowserAI's
    /// own sweep would remove it later, but run after run they pile up and make every start slower.
    /// </summary>
    private static void ReclaimOurOwnBookkeeping(int processId, long createdFileTime, long endedFileTime)
    {
        foreach (var directory in MadeBy(DirectoriesIn(BrowserAiPaths.Real.InstanceRoot), processId, createdFileTime, endedFileTime))
        {
            _ = ScratchDirectory.RemoveTree(directory);
        }
    }

    /// <summary>
    /// The instance directories one process made: its pid at the front of the name, and created while
    /// it lived. The pid alone is not enough: Windows gives a dead process's number to a new one, and
    /// that may be the user's own background with a directory in use.
    /// </summary>
    private static List<string> MadeBy(IEnumerable<string> directories, int processId, long createdFileTime, long endedFileTime) =>
    [
        .. directories.Where(directory =>
            PidPrefixOf(Path.GetFileName(directory)) == processId
            && Directory.GetCreationTimeUtc(directory).ToFileTimeUtc() is var made
            && made >= createdFileTime
            && made <= endedFileTime),
    ];

    /// <summary>
    /// A close that fails leaves a browser that works, and so does a resume that finds the session open. Neither browser
    /// came back, and the report names the peer and what BrowserAI said.
    /// </summary>
    /// <param name="closes">What the close answers, or nothing for a close that closed the browser.</param>
    /// <param name="resumes">What the resume answers.</param>
    /// <param name="failure">What the report says, or nothing.</param>
    [Test]
    [Arguments(null, "Session ready.", null)]
    [Arguments("this close went wrong", "Session ready.", "peer 7: browserai_close did not close the browser: this close went wrong")]
    [Arguments(null, "The session is already live, so nothing changed", "peer 7: browserai_resume found the session open after browserai_close: The session is already live, so nothing changed")]
    public async Task APeerWhoseBrowserNeverWentAwayIsReported(string? closes, string resumes, string? failure)
    {
        static JsonObject answer(string text, bool isError = false) => new()
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            ["isError"] = isError,
        };

        var why = await Peer.WhyItsBrowserDidNotComeBackAsync(
            (tool, _) => Task.FromResult(tool switch
            {
                SessionToolSurface.Close => answer(closes ?? SessionAnswers.ClosedByTheAgent, isError: closes is not null),
                SessionToolSurface.Resume => answer(resumes),
                _ => answer("the page answered"),
            }),
            "a session");

        await Assert.That(FailuresOf([new PeerReport { Index = 7, ProcessId = 0, ProcessCreated = 0, Session = "a session", LaunchesABrowser = true, Failure = why }])).IsEqualTo(failure ?? string.Empty);
    }

    private static string FailuresOf(IEnumerable<PeerReport> reports) =>
        string.Join(
            Environment.NewLine + Environment.NewLine,
            reports.Where(static report => report.Failure is not null).Select(static report => $"peer {report.Index.ToString(CultureInfo.InvariantCulture)}: {report.Failure}"));

    /// <summary>
    /// The clean-up takes only the instance directories this run's background made while it lived:
    /// nothing of a later or an earlier process with the same pid, and nothing of another pid.
    /// </summary>
    [Test]
    public async Task TheBookkeepingReclaimTakesOnlyWhatThisRunsBackgroundMadeWhileItLived()
    {
        using var root = await ScratchDirectory.CreateAsync("saturation-reclaim");

        const int Pid = 4242;
        var started = new DateTime(2026, 10, 10, 1, 0, 0, DateTimeKind.Utc);
        var ended = started.AddMinutes(5);

        var ours = made($"{Pid}-this-runs-background", started.AddSeconds(1));
        var later = made($"{Pid}-a-later-process-with-the-same-pid", ended.AddSeconds(30));
        var earlier = made($"{Pid}-an-earlier-process-with-the-same-pid", started.AddMinutes(-30));
        var other = made("4343-another-process", started.AddSeconds(2));

        var taken = MadeBy(Directory.EnumerateDirectories(root.Path), Pid, started.ToFileTimeUtc(), ended.ToFileTimeUtc());

        await Assert.That(string.Join(" | ", taken.Select(Path.GetFileName))).IsEqualTo(Path.GetFileName(ours))
            .Because($"only the background's own directory may go, never '{Path.GetFileName(later)}', '{Path.GetFileName(earlier)}' or '{Path.GetFileName(other)}'");

        string made(string name, DateTime createdUtc)
        {
            var path = Directory.CreateDirectory(Path.Combine(root.Path, name)).FullName;
            Directory.SetCreationTimeUtc(path, createdUtc);
            return path;
        }
    }

    /// <summary>The pid a directory's name begins with, or zero.</summary>
    private static int PidPrefixOf(string name)
    {
        var at = name.IndexOf('-', StringComparison.Ordinal);

        return at > 0 && int.TryParse(name.AsSpan(0, at), CultureInfo.InvariantCulture, out var pid) ? pid : 0;
    }

    private static IReadOnlyList<string> DirectoriesIn(string directory)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(directory)];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The start of one record, as <c>FileLoggerProvider</c> writes it:
    /// <c>&lt;ISO-8601&gt;  made=&lt;ISO-8601&gt;  &lt;LVL&gt;  pid=&lt;n&gt;@&lt;filetime&gt;</c>.
    /// </summary>
    /// <remarks>
    /// A header anywhere but at the start of a line is a torn append. Nothing is said about the other
    /// lines, because a log message may contain line breaks. The level is padded to five characters,
    /// so <c>INFO</c> and <c>WARN</c> are followed by three spaces and not two: an expression that asks for
    /// exactly two matches almost no record, and then every check here passes on nothing.
    /// </remarks>
    [System.Text.RegularExpressions.GeneratedRegex(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}[^\s]*\s\smade=\S+\s\s\S+\s+pid=(?<pid>\d+)@(?<created>\d+)")]
    private static partial System.Text.RegularExpressions.Regex RecordHeader();

    /// <summary>
    /// The writer a record header names, or <see langword="null"/> when a half does not parse.
    /// </summary>
    private static (int Pid, long Created)? WriterOf(System.Text.RegularExpressions.Match header) =>
        int.TryParse(header.Groups["pid"].ValueSpan, CultureInfo.InvariantCulture, out var pid)
        && long.TryParse(header.Groups["created"].ValueSpan, CultureInfo.InvariantCulture, out var created)
            ? (pid, created)
            : null;

    private static async Task<List<string>> IndexEntriesPointingIntoAsync(string root)
    {
        var index = BrowserAiPaths.Real.IndexDirectory;

        if (!Directory.Exists(index))
        {
            return [];
        }

        var leaked = new List<string>();

        foreach (var entry in Directory.EnumerateFiles(index))
        {
            try
            {
                if (WindowWatch.IsUnder((await File.ReadAllTextAsync(entry)).Trim() + "\\", root))
                {
                    leaked.Add($"{entry} still points into {root}");
                }
            }
            catch (IOException)
            {
                // Being written by something else this instant. An entry that cannot be read cannot be
                // shown to be ours.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return leaked;
    }

    private static IReadOnlyList<string> LogFilesNow()
    {
        var directory = BrowserAiPaths.Real.LogDirectory;

        return Directory.Exists(directory) ? [.. Directory.EnumerateFiles(directory, "browserai-*.log")] : [];
    }

    /// <summary>
    /// The process log's lines, and the processes that wrote them, each by its pid and its creation
    /// time.
    /// </summary>
    /// <remarks>
    /// Read with full sharing, because other processes append to the log meanwhile and an exclusive
    /// reader would itself break them.
    /// </remarks>
    private static async Task<(IReadOnlyList<string> Lines, HashSet<(int Pid, long Created)> Writers)> ReadProcessLogSinceAsync(
        IReadOnlyList<string> before,
        DateTimeOffset started)
    {
        var lines = new List<string>();
        var writers = new HashSet<(int Pid, long Created)>();

        foreach (var file in LogFilesNow())
        {
            // Every file, with no filter on its last write time: NTFS does not keep that time current
            // while handles are open on the file, so a filter would skip the one file that holds all
            // the records.
            _ = before;

            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(stream);

            while (await reader.ReadLineAsync() is { } line)
            {
                lines.Add(line);

                if (RecordHeader().Match(line) is { Success: true, Index: 0 } header && WriterOf(header) is { } writer)
                {
                    _ = writers.Add(writer);
                }
            }
        }

        return (lines, writers);
    }

    private static async Task<List<JobMember>> WaitForNoneAliveAsync(
        List<JobMember> recorded,
        TimeSpan patience)
    {
        var alive = recorded;

        _ = await WaitForAsync(
            () =>
            {
                // One that has gone stays gone, so only the rest is asked again.
                alive = [.. alive.Where(member => ProcessIdentity.IsAlive(member.ProcessId, member.CreatedFileTime))];
                return alive.Count is 0;
            },
            patience);

        return alive;
    }

    /// <summary>
    /// One process in a job. Its creation time is there because a pid that Windows reused would read as
    /// a survivor.
    /// </summary>
    private sealed record JobMember(int ProcessId, long CreatedFileTime, string? ImagePath);

    /// <summary>What one peer did, or why it could not.</summary>
    private sealed record PeerReport
    {
        public required int Index { get; init; }

        /// <summary>The peer's relay.</summary>
        public required int ProcessId { get; init; }

        /// <summary>The relay's creation time, or zero if it had gone before it was read.</summary>
        public required long ProcessCreated { get; init; }

        public required string Session { get; init; }

        public required bool LaunchesABrowser { get; init; }

        public string InitText { get; init; } = string.Empty;

        public int LockHolder { get; init; }

        /// <summary>Every process in the job the peer's client holds, which is the relay's.</summary>
        public List<JobMember> JobMembers { get; init; } = [];

        public string? Failure { get; init; }
    }

    /// <summary>
    /// One client: its relay, its session in the one background, and for some of them a browser.
    /// </summary>
    private sealed class Peer(int index, string root, string pipe) : IAsyncDisposable
    {
        private readonly string _home = Path.Combine(root, $"peer-{index.ToString("D3", CultureInfo.InvariantCulture)}");

#pragma warning disable CA2213 // Disposed by DisposeAsync below. The analyser only sees a synchronous Dispose, which RawStdioClient does not have.
        private RawStdioClient? _client;
#pragma warning restore CA2213

        /// <summary>The session directory this peer owns and nobody else may name.</summary>
        public string Session => Path.Combine(_home, "session");

        /// <summary>This peer's relay pid, or zero if it never started.</summary>
        public int ProcessId { get; private set; }

        /// <summary>
        /// Whether this peer drives a real browser: the first <see cref="WithBrowsers"/> of them do, so
        /// every run covers the same.
        /// </summary>
        public bool LaunchesABrowser => index < WithBrowsers;

        /// <summary>
        /// The opening half of the conversation: a relay, a session, and for some a browser that is
        /// launched, closed, resumed and launched again. The session stays open for the count.
        /// </summary>
        public async Task<PeerReport> OpenAsync()
        {
            _ = Directory.CreateDirectory(_home);

            // The one background's pipe, or the harness would start a background beside this relay.
            var client = await RawStdioClient.StartAsync(
                PublishedSlice.Executable,
                [Program.McpArgument, BrowserAI.Background.BackgroundPipe.PipeArgument, pipe],
                _home,
                PublishedSlice.InheritedEnvironment(),
                Conversation);

            _client = client;
            ProcessId = client.ProcessId;

            var report = new PeerReport
            {
                Index = index,
                ProcessId = client.ProcessId,
                ProcessCreated = CreationTimeOrZero(client.ProcessId),
                Session = Session,
                LaunchesABrowser = LaunchesABrowser,
            };

            try
            {
                _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

                // Every session has to be open when the last peer is through, which takes long on a busy PC.
                var init = await LongIdle.OpenAsync(callAsync, SessionToolSurface.Init, new JsonObject
                {
                    ["directory"] = Session,
                    ["purpose"] = $"saturation peer {index.ToString(CultureInfo.InvariantCulture)}",
                    ["headed"] = false,
                    ["transcript"] = false,
                    ["captureNetwork"] = false,
                });

                report = report with { InitText = LinesOf(init) };

                if ((bool?)init["isError"] is true)
                {
                    return report with { Failure = $"browserai_init was refused: {report.InitText}" };
                }

                if (LaunchesABrowser && await WhyItsBrowserDidNotComeBackAsync(callAsync, Session) is { } failure)
                {
                    return report with { Failure = failure };
                }

                // Read while everything is up.
                return report with
                {
                    JobMembers = Observe(client.JobProcessIds()),
                    LockHolder = await HolderOfAsync(Session),
                };
            }
#pragma warning disable CA1031 // One peer's failure is reported and not thrown, or the first exception would hide the other ninety-nine.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                return report with
                {
                    Failure = $"{failure.GetType().Name}: {failure.Message}{Environment.NewLine}--- its stderr ---{Environment.NewLine}{client.StandardErrorSoFar()}",
                };
            }

            Task<JsonObject> callAsync(string tool, JsonObject arguments) => CallAsync(client, tool, arguments);
        }

        /// <summary>
        /// Launches a browser, closes it, resumes and launches it again. A session whose browser cannot come back has been
        /// broken by the close. Returns why that failed, or <see langword="null"/>.
        /// </summary>
        /// <param name="call">Makes one call of a tool.</param>
        /// <param name="session">The session.</param>
        public static async Task<string?> WhyItsBrowserDidNotComeBackAsync(Func<string, JsonObject, Task<JsonObject>> call, string session)
        {
            var navigated = await call("browser_navigate", new JsonObject { ["url"] = SliceRun.TargetUrl, ["session"] = session, ["why"] = "the suite exercising this call" });

            if ((bool?)navigated["isError"] is true)
            {
                return $"browser_navigate was refused: {LinesOf(navigated)}";
            }

            // A browser that is still open answers all that comes after this as well as one that came back.
            var closed = await call(SessionToolSurface.Close, new JsonObject { ["session"] = session, ["why"] = "the suite exercising this call" });
            var said = LinesOf(closed);

            // On a PC as busy as this one a browser can need longer than BrowserAI waits for it, and is ended then.
            if ((bool?)closed["isError"] is true || said is not (SessionAnswers.ClosedByTheAgent or SessionAnswers.ClosedWhenTheCapRanOut))
            {
                return $"browserai_close did not close the browser: {said}";
            }

            var resumed = await LongIdle.OpenAsync(call, SessionToolSurface.Resume, new JsonObject
            {
                ["directory"] = session,
                ["why"] = "the suite resuming after its own close",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
            });

            if ((bool?)resumed["isError"] is true)
            {
                return $"browserai_resume was refused after browserai_close: {LinesOf(resumed)}";
            }

            if (LinesOf(resumed).Contains("The session is already live", StringComparison.Ordinal))
            {
                return $"browserai_resume found the session open after browserai_close: {LinesOf(resumed)}";
            }

            var again = await call("browser_navigate", new JsonObject { ["url"] = SliceRun.TargetUrl, ["session"] = session, ["why"] = "the suite exercising this call" });

            return (bool?)again["isError"] is true
                ? $"the browser did not come back after browserai_close and browserai_resume: {LinesOf(again)}"
                : null;
        }

        /// <summary>
        /// The closing half: destroys the session while its relay is up, so that BrowserAI removes the
        /// index entry itself. Returns why that failed, or <see langword="null"/>.
        /// </summary>
        public async Task<string?> DestroyAsync()
        {
            if (_client is not { } client)
            {
                return null;
            }

            try
            {
                var destroyed = await client.RoundTripAsync("tools/call", new JsonObject
                {
                    ["name"] = SessionToolSurface.Destroy,
                    ["arguments"] = new JsonObject { ["directory"] = Session, ["why"] = "the suite exercising this call" },
                });

                return (bool?)destroyed["isError"] is true
                    ? $"peer {index.ToString(CultureInfo.InvariantCulture)}: browserai_destroy was refused: {LinesOf(destroyed)}"
                    : null;
            }
#pragma warning disable CA1031 // Reported with the others, as the opening half's failures are.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                return $"peer {index.ToString(CultureInfo.InvariantCulture)}: {failure.GetType().Name}: {failure.Message}";
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_client is { } client)
            {
                _client = null;
                await client.DisposeAsync();
            }
        }

        /// <summary>A process's creation time, or zero once it has gone, which no record's writer has.</summary>
        private static long CreationTimeOrZero(int processId)
        {
            try
            {
                return ProcessIdentity.CreationTimeOf(processId);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // The conversation that follows fails, and the first assertion reports it with this
                // relay's stderr.
                return 0;
            }
        }

        /// <summary>The pid the session's own lock record names, or zero.</summary>
        private static async Task<int> HolderOfAsync(string session)
        {
            try
            {
                var record = await SessionLock.ReadRecordAsync(SessionPath.For(session));

                return record?.Holder?.ProcessId ?? 0;
            }
#pragma warning disable CA1031 // A lock that cannot be read answers zero, which fails the assertion with the pid it should have named.
            catch (Exception)
#pragma warning restore CA1031
            {
                return 0;
            }
        }
    }

    /// <summary>
    /// Every process in a job that is still there to be read, with its creation time and image.
    /// </summary>
    private static List<JobMember> Observe(IEnumerable<int> processIds)
    {
        var observed = new List<JobMember>();

        foreach (var processId in processIds)
        {
            long created;

            try
            {
                created = ProcessIdentity.CreationTimeOf(processId);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Exited since the job reported it. Its pid means nothing now, because Windows may give it
                // to another process.
                continue;
            }

            observed.Add(new JobMember(processId, created, ProcessCommandLine.ImagePathOf(processId)));
        }

        return observed;
    }
}
