// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// What <c>browserai_list</c> says of the sessions under a directory: which are in use, which cannot be
/// read, and how large they are.
/// </summary>
/// <remarks>
/// "Could not tell" must never be printed as free, because a caller decides on it what to destroy. The
/// tests run in this process: Windows enforces file sharing between handles and not between processes, so
/// a peer's handle can be planted here.
/// </remarks>
internal sealed class SessionListTests
{
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    [Test]
    public async Task ListSaysWhichSessionsAreInUseAndNeverPrintsCouldNotTellAsFree()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var driven = Path.Combine(sessions.Root, "driven-by-this-browserai");
        var peerHeld = Path.Combine(sessions.Root, "held-by-a-peer");
        var free = Path.Combine(sessions.Root, "left-behind-by-a-dead-process");
        var unreadable = Path.Combine(sessions.Root, "lock-file-cannot-be-opened");

        // Opened through the server, which holds browserai.lock for the session's life.
        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = driven,
            ["purpose"] = "a session this BrowserAI is driving",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // The other three are taken, recorded in the index and released, as a process that has exited
        // leaves them.
        var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);

        await PlantAsync(index, peerHeld, "a session another BrowserAI is driving");
        await PlantAsync(index, free, "a session whose process exited");
        await PlantAsync(index, unreadable, "a session whose lock file cannot be examined");

        // The peer's handle, opened the way LockFile.Hold does it.
        var peer = new FileStream(
            SessionPath.For(peerHeld).LockFile,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.Read,
            bufferSize: 1, FileOptions.Asynchronous);

        // WriteData and not ReadData: the probe asks for ReadWrite, so this refuses the probe and leaves
        // the record readable, and the entry stays in the listing.
        var denied = DirectoryDenial.Apply(
            unreadable,
            FileSystemRights.WriteData,
            InheritanceFlags.ObjectInherit,
            PropagationFlags.InheritOnly);

        string text;

        try
        {
            text = TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject
            {
                ["directory"] = sessions.Root,
            }));
        }
        finally
        {
            await peer.DisposeAsync();
            denied.Dispose();
        }

        await Assert.That(BlockFor(text, driven)).Contains("in use: YES -- this BrowserAI process is driving it right now.");

        // Nothing deletes output on a schedule or at a size, so the listing has to say how much there is
        // and which tool removes it.
        await Assert.That(BlockFor(text, driven)).Contains("output:");
        await Assert.That(BlockFor(text, driven)).Contains("BrowserAI never deletes any of it");
        await Assert.That(BlockFor(text, driven)).Contains(SessionToolSurface.Destroy);

        var peerBlock = BlockFor(text, peerHeld);

        await Assert.That(peerBlock).Contains("in use: YES -- something holds ");
        await Assert.That(peerBlock).Contains(SessionPath.For(peerHeld).LockFile);

        // A sharing violation says that the file is held and never by whom: the record can still name an
        // earlier holder. So the answer names no process.
        await Assert.That(peerBlock).DoesNotContain("PID");
        await Assert.That(peerBlock).DoesNotContain(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));

        await Assert.That(BlockFor(text, free)).Contains("in use: no -- nothing held ");

        var unknownBlock = BlockFor(text, unreadable);

        await Assert.That(unknownBlock).Contains("in use: UNKNOWN");
        await Assert.That(unknownBlock).Contains("this is not the same answer as 'no'");
        await Assert.That(unknownBlock).DoesNotContain("in use: no");

        // The controls: with the handle closed and the denial lifted, the same two sessions are free.
        var after = TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject
        {
            ["directory"] = sessions.Root,
        }));

        await Assert.That(BlockFor(after, peerHeld)).Contains("in use: no -- nothing held ");
        await Assert.That(BlockFor(after, unreadable)).Contains("in use: no -- nothing held ");
        await Assert.That(BlockFor(after, driven)).Contains("in use: YES -- this BrowserAI process is driving it right now.");
    }

    /// <summary>
    /// A damaged session can hold a profile with logins, so it must not vanish from the listing. A folder
    /// that is gone is no session, and stays out.
    /// </summary>
    [Test]
    public async Task ASessionWhoseRecordCannotBeReadIsListedWithWhyAndNeverAnsweredAsNone()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var damaged = Path.Combine(sessions.Root, "record-that-is-no-database");
        var gone = Path.Combine(sessions.Root, "folder-somebody-removed");
        var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);

        await PlantAsync(index, damaged, "a session whose record was damaged");
        await PlantAsync(index, gone, "a session whose folder was removed");

        await File.WriteAllTextAsync(SessionPath.For(damaged).DataFile, "these bytes are no database, and a profile with logins may sit beside them");
        await Assert.That(ScratchDirectory.RemoveTree(gone)).IsEmpty();

        var text = TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject
        {
            ["directory"] = sessions.Root,
        }));

        await Assert.That(text).DoesNotContain("No BrowserAI sessions");
        await Assert.That(text).DoesNotContain(gone);

        var block = BlockFor(text, damaged);

        await Assert.That(block).Contains($"  its record could not be read: '{SessionPath.For(damaged).DataFile}' is there and BrowserAI could not read it: ");
        await Assert.That(block).Contains("in use: no -- nothing held ");
    }

    /// <summary>
    /// An entry of the index that another program has open does not tell whose it is. So the listing says that one can be
    /// missing, also where it found none.
    /// </summary>
    [Test]
    public async Task AListingSaysThatASessionCanBeMissingWhenAnEntryOfTheIndexCannotBeRead()
    {
        const string Incomplete = "BrowserAI could not read 1 entry of its own list of sessions just now, so a session can be missing here. Call browserai_list again in a moment.";

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);
        var alone = Path.Combine(sessions.Root, "alone");
        var held = Path.Combine(alone, "its-entry-is-held");
        var beside = Path.Combine(sessions.Root, "beside-it");

        await PlantAsync(index, held, "a session whose entry another program opens");
        await PlantAsync(index, beside, "a session whose entry can be read");

        await saysAsync(isHeld: false);

        await using (new FileStream(Path.Combine(index.Root, SessionPath.For(held).IndexKey), FileMode.Open, FileAccess.Read, FileShare.None, 1, FileOptions.Asynchronous))
        {
            await saysAsync(isHeld: true);
        }

        await saysAsync(isHeld: false);

        async Task saysAsync(bool isHeld)
        {
            var there = await listAsync(alone);
            var both = await listAsync(sessions.Root);

            await Assert.That(there.StartsWith($"No BrowserAI sessions under '{alone}'", StringComparison.Ordinal)).IsEqualTo(isHeld).Because(there);
            await Assert.That(there.Contains(Incomplete, StringComparison.Ordinal)).IsEqualTo(isHeld).Because(there);
            await Assert.That(both).StartsWith($"{(isHeld ? 1 : 2)} session(s) under '{sessions.Root}':\n");
            await Assert.That(both.Contains(Incomplete, StringComparison.Ordinal)).IsEqualTo(isHeld).Because(both);
        }

        async Task<string> listAsync(string directory) =>
            TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject { ["directory"] = directory }));
    }

    /// <summary>
    /// A record is a file that anybody can write. A value in it that .NET cannot hand over costs its session that value
    /// and nothing else, and no other session anything.
    /// </summary>
    /// <param name="value">The JSON that stands where BrowserAI wrote its own.</param>
    [Test]
    [Arguments("""{"by":"a","by":"b"}""")]
    [Arguments("""{"by":"\ud800"}""")]
    public async Task ARecordWithAValueThatCannotBeReadIsListedAndUsedLikeAnyOther(string value)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var odd = Path.Combine(sessions.Root, "a-record-somebody-wrote-into");
        var beside = Path.Combine(sessions.Root, "a-session-beside-it");
        var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);

        await PlantAsync(index, odd, "a session whose record holds something odd");
        await PlantAsync(index, beside, "a session that has nothing to do with it");

        await using (var store = await SessionStore.OpenForWritingAsync(SessionPath.For(odd).DataFile))
        {
            var now = SessionRecordReader.Stamp(DateTimeOffset.Now);

            await store.AppendAsync(new StoredStatement(RecordFields.Settings, now, value));
            await store.AppendAsync(new StoredStatement(RecordFields.Closed, now, value));
            _ = await store.RunAsync(opened =>
            {
                opened.AppendLook(new StoredLook(now, "a look", SessionStore.Successful, now, Failure: null, value));
                return true;
            });
        }

        var listed = await CallAsync(rig, SessionToolSurface.List, new JsonObject { ["directory"] = sessions.Root });

        await Assert.That((bool?)listed["isError"]).IsNotEqualTo(true).Because(TextOf(listed));
        await Assert.That(BlockFor(TextOf(listed), beside)).Contains("a session that has nothing to do with it");
        await Assert.That(BlockFor(TextOf(listed), odd)).Contains("a session whose record holds something odd");

        var caughtUp = await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject { ["session"] = odd, ["why"] = "the suite reading it" });

        await Assert.That((bool?)caughtUp["isError"]).IsNotEqualTo(true).Because(TextOf(caughtUp));

        var resumed = await CallAsync(rig, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = odd,
            ["why"] = "the suite opening it",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
        await Assert.That(TextOf(resumed)).Contains("for a reason this build of BrowserAI cannot read");
    }

    /// <summary>
    /// The guard is written once, when a directory is taken, so a guard that is absent means that nobody
    /// holds the directory. One that could not be opened is never read as free.
    /// </summary>
    [Test]
    public async Task TheProbeReadsOnlyASharingViolationAsHeldAndAnAbsentGuardIsFree()
    {
        using var scratch = await ScratchDirectory.CreateAsync("list-probe");

        var directory = Path.Combine(scratch.Path, "probed");
        var location = SessionPath.For(directory);

        SessionFolders.Create(location);

        // No guard at all.
        var absent = SessionLock.ProbeLiveness(location);

        await Assert.That(absent.State).IsEqualTo(SessionLiveness.NotHeld);
        await Assert.That(absent.Why).IsNull();

        var taken = await SessionLock.TryAcquireAsync(
            location,
            new SessionLockRequest { Browser = "chromium", Purpose = "probed for liveness" },
            NullLogger.Instance);

        await Assert.That(taken.Taken).IsTrue();

        // Held by this process's own lock, which is the same to Windows as a peer's.
        await Assert.That(SessionLock.ProbeLiveness(location).State).IsEqualTo(SessionLiveness.Held);

        await taken.Acquired!.DisposeAsync();

        var released = SessionLock.ProbeLiveness(location);

        await Assert.That(released.State).IsEqualTo(SessionLiveness.NotHeld);
        await Assert.That(released.Why).IsNull();

        // Two probes at once do not take each other for an owner.
        using var first = SessionLock.ProbeLiveness(location) is { State: SessionLiveness.NotHeld }
            ? new FileStream(location.LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous)
            : throw new InvalidOperationException("the directory was expected to be free at this point");

        await Assert.That(SessionLock.ProbeLiveness(location).State).IsEqualTo(SessionLiveness.NotHeld);
    }

    /// <summary>
    /// Between a peer taking the gate and its guard landing on disk, the listing calls the directory free.
    /// That is true at that instant, and the answer says that it is a snapshot and not a reservation.
    /// </summary>
    [Test]
    public async Task APeerInsideCreateOrTakeIsTheOneWindowTheListingCanStillMisreport()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var midTake = Path.Combine(sessions.Root, "a-peer-is-inside-create-or-take");
        var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);

        await PlantAsync(index, midTake, "a session a peer is taking");

        var ready = Path.Combine(sessions.Root, "gate-ready.json");

        string text;

        using (var scope = new JobObjectScope())
        {
            _ = await scope.LaunchAsync(ProbePath, AppContext.BaseDirectory, "session-hold-gate", midTake, ready);

            // The control: the right gate is held, by a process that does not let go.
            var gate = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

            await Assert.That((string?)gate["acquisition"]).IsEqualTo(nameof(MutexAcquisition.Acquired));
            await Assert.That((string?)gate["mutexName"]).IsEqualTo(SessionPath.For(midTake).MutexName);

            text = TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject
            {
                ["directory"] = sessions.Root,
            }));
        }

        var block = BlockFor(text, midTake);

        await Assert.That(block).Contains("in use: no -- nothing held ");
        await Assert.That(block).Contains("a snapshot, not a reservation");
        await Assert.That(block).DoesNotContain("in use: UNKNOWN");

        // Killing the job stops the holder, and Windows releases its mutex a moment later. Taking the gate
        // here proves that the peer's hold is gone; an abandoned mutex can be taken.
        using (var gate = MachineMutex.Create(SessionPath.For(midTake).MutexName))
        {
            await using var hold = await gate.HoldAsync(LockScopes.PerDirectoryGate);

            await Assert.That(hold.Acquisition).IsNotEqualTo(MutexAcquisition.NotAcquired);
        }

        // The control: the same session with its guard held reads YES.
        var location = SessionPath.For(midTake);

        await using var peer = new FileStream(location.LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous);

        var after = TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject
        {
            ["directory"] = sessions.Root,
        }));

        await Assert.That(BlockFor(after, midTake)).Contains("in use: YES -- something holds ");
    }

    [Test]
    public async Task AListingPointedAtAnAliasOfASubtreeFindsTheSessionsUnderIt()
    {
        // A listing that does not resolve the junction answers "No BrowserAI sessions", which is no
        // error, so a caller has nothing to correct.
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var real = Path.Combine(sessions.Root, "real");
        var session = Path.Combine(real, "a-session");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "a session listed through an alias of the tree above it",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var link = Path.Combine(sessions.Root, "link");
        await PathAliases.JunctionAsync(link, real);

        var text = TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject
        {
            ["directory"] = link,
        }));

        // The session is named by its real path, as init named it, and not through the junction.
        await Assert.That(text).Contains(session, StringComparison.OrdinalIgnoreCase);
        await Assert.That(text).DoesNotContain("No BrowserAI sessions under");

        // The control: a directory that holds no session still says so, so `directory` is not ignored.
        var empty = Path.Combine(sessions.Root, "empty");
        _ = Directory.CreateDirectory(empty);

        await Assert.That(TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject
        {
            ["directory"] = empty,
        }))).Contains("No BrowserAI sessions under");
    }

    /// <summary>
    /// "No sessions" is true of a drive that is not there, but a caller that typed the wrong letter cannot
    /// see its mistake in it.
    /// </summary>
    [Test]
    public async Task AListingOnADriveThatDoesNotExistSaysSoRatherThanSayingNoSessions()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var absent = $@"{SessionIndexTests.FirstUnmountedDriveLetter()}:\";

        var nowhere = await CallAsync(rig, SessionToolSurface.List, new JsonObject
        {
            ["directory"] = absent,
        });

        var text = TextOf(nowhere);

        await Assert.That(text).Contains(absent);
        await Assert.That(text).Contains("there is no directory at");

        // Not an error: the answer is still true.
        await Assert.That((bool?)nowhere["isError"]).IsNotEqualTo(true);

        // The control: a directory that is there and holds nothing gets the plain answer.
        var empty = Path.Combine(sessions.Root, "really-empty");
        _ = Directory.CreateDirectory(empty);

        var nothingHere = TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject
        {
            ["directory"] = empty,
        }));

        await Assert.That(nothingHere).Contains("No BrowserAI sessions under");
        await Assert.That(nothingHere).DoesNotContain("there is no directory at");
    }

    /// <summary>
    /// Makes a session the way a process that has exited leaves it: a record on disk, an index entry and no
    /// open handle.
    /// </summary>
    private static async Task PlantAsync(SessionIndex index, string directory, string purpose)
    {
        var location = SessionPath.For(directory);

        SessionFolders.Create(location);

        var taken = await SessionLock.TryAcquireAsync(
            location,
            new SessionLockRequest { Browser = "chromium", Purpose = purpose },
            NullLogger.Instance);

        await index.RecordAsync(location);
        await taken.Acquired!.DisposeAsync();
    }

    /// <summary>
    /// The part of the listing about one session. <c>Single</c>, so that no line of a neighbouring session can
    /// satisfy an assertion.
    /// </summary>
    private static string BlockFor(string text, string directory) =>
        text.Split("\n\n", StringSplitOptions.None)
            .Single(block => block.StartsWith(directory + "\n", StringComparison.Ordinal));

    /// <summary>
    /// A listing never walks a session's folder. It shows the background's last measurement, and when that is
    /// older than <see cref="SessionTimes.FolderSizesFreshFor"/> it says how old and starts a new one.
    /// </summary>
    [Test]
    public async Task AListingAnswersSizesFromTheBackgroundMeasurementAndSaysHowOldTheyAre()
    {
        var clock = new ManualClock();

        await using var sessions = await RigSessionEnvironment.CreateAsync(clock: clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var session = Path.Combine(sessions.Root, "weighed-in-the-background");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "a session whose size the listing reads from a measurement",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        async Task<string> listAsync() => TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject { ["directory"] = sessions.Root }));

        static string sizesOf(string text) =>
            string.Join('\n', text.Split('\n').Where(static line => line.Contains("size on disk:", StringComparison.Ordinal) || line.TrimStart().StartsWith("output:", StringComparison.Ordinal)));

        var first = await listAsync();

        await Assert.That(first).Contains("output: 0 B in 0 file(s)");

        // A listing that walked the folder would count this file.
        await File.WriteAllBytesAsync(Path.Combine(session, SessionLayout.OutputFolderName, "written-after-the-measurement.bin"), new byte[3 * 1024 * 1024]);

        var second = await listAsync();

        await Assert.That(sizesOf(second)).IsEqualTo(sizesOf(first)).Because("the listing walked the session's folder for its answer");
        await Assert.That(second).DoesNotContain("Sizes were measured");

        clock.Advance(SessionTimes.FolderSizesFreshFor * 3);

        var stale = await listAsync();

        await Assert.That(stale).Contains("Sizes were measured 3 minutes ago, and are being measured again.");
        await Assert.That(sizesOf(stale)).IsEqualTo(sizesOf(first));

        // The measurement that the stale answer started finishes, and the next answer has the file.
        var waited = Stopwatch.StartNew();
        var fresh = await listAsync();

        while (sizesOf(fresh) == sizesOf(first))
        {
            if (waited.Elapsed > TestDefaults.InProcessHang)
            {
                throw new TimeoutException($"no measurement after the stale answer reached the listing -- after {waited.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
            fresh = await listAsync();
        }

        await Assert.That(fresh).Contains("output: 3.0 MiB in 1 file(s)");
        await Assert.That(fresh).DoesNotContain("Sizes were measured");
    }

    /// <summary>
    /// A folder in a session can be closed to the user. The listing and a catch-up then say that what they count is a
    /// lower bound, and a catch-up does not conclude that nothing signed in.
    /// </summary>
    [Test]
    public async Task AListingAndACatchUpSayAtLeastOfASessionThatWasNotMeasuredWhole()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var session = Path.Combine(sessions.Root, "not-measured-whole");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "a session with a folder that Windows does not list",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var output = Path.Combine(session, SessionLayout.OutputFolderName);
        var shut = Directory.CreateDirectory(Path.Combine(output, "shut")).FullName;

        await File.WriteAllBytesAsync(Path.Combine(output, "seen.bin"), new byte[3 * 1024 * 1024]);
        await File.WriteAllBytesAsync(Path.Combine(shut, "unseen.bin"), new byte[1024 * 1024]);

        using var denial = DirectoryDenial.Apply(shut, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None);

        var listed = TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject { ["directory"] = session }));

        await Assert.That(listed).Contains("size on disk: at least 3.");
        await Assert.That(listed).Contains("output: at least 3.0 MiB in at least 1 file(s) -- ");

        var caughtUp = TextOf(await CallAsync(rig, SessionToolSurface.CatchUp, new JsonObject
        {
            ["why"] = "the suite reading what is told of a session that could not be read whole",
            ["session"] = session,
        }));

        using (Assert.Multiple())
        {
            await Assert.That(caughtUp).Contains("  total: at least 3.");
            await Assert.That(caughtUp).Contains("  output: at least 3.0 MiB in at least 1 file(s) -- ");
            await Assert.That(caughtUp).Contains("no cookie store in the profile, which does not say that nothing signed in");
        }
    }

    /// <summary>
    /// The listing shows an age only when its sizes are more than a minute old, so "1 minute" is the first
    /// age a caller sees. <c>browserai_catch_up</c> uses the same method with the wall clock, which no test can
    /// hold at one second, so that half is asserted on the method.
    /// </summary>
    [Test]
    public async Task AnAgeOfOneIsWrittenInTheSingular()
    {
        var clock = new ManualClock();

        await using var sessions = await RigSessionEnvironment.CreateAsync(clock: clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = Path.Combine(sessions.Root, "weighed-a-minute-ago"),
            ["purpose"] = "a session whose sizes the listing reads a little over a minute after they were measured",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        async Task<string> listAsync() => TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject { ["directory"] = sessions.Root }));

        _ = await listAsync();

        clock.Advance(SessionTimes.FolderSizesFreshFor + (SessionTimes.FolderSizesFreshFor / 4));

        await Assert.That(await listAsync()).Contains("Sizes were measured 1 minute ago, and are being measured again.");

        var second = TimeSpan.FromSeconds(1);

        await Assert.That(SessionAnswers.Age(second)).IsEqualTo("1 second");

        // The plural of each, as the control.
        await Assert.That(SessionAnswers.Age(second * 2)).IsEqualTo("2 seconds");
        await Assert.That(SessionAnswers.Age(SessionTimes.FolderSizesFreshFor * 3)).IsEqualTo("3 minutes");
    }
}
