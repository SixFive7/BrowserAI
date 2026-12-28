// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// What <c>browserai_list</c> says about whether each session it reports is
/// being driven right now.
/// </summary>
/// <remarks>
/// <para>
/// <b>Until 2026-08-20 it said nothing at all.</b> The listing carried mode,
/// browser, purpose, dates and size and performed no liveness check, so a caller
/// could not tell an abandoned session from one another agent was inside -- which
/// is the distinction that matters most in the turn before
/// <c>browserai_destroy</c>.
/// </para>
/// <para>
/// <b>Four arms, because the answer has four shapes and three of them are
/// reachable only by construction.</b> A session this process drives; one a peer
/// holds; one nobody holds; and one whose <c>browserai.lock</c> cannot be opened at
/// all. The fourth is the one this test exists for: <i>could not tell</i> must
/// not be printed as <i>free</i>, because a caller about to destroy a session
/// acts on the difference.
/// </para>
/// <para>
/// <b>Every arm carries its own positive control.</b> The peer's handle is
/// released and the ACL is lifted, and the same two sessions are then required
/// to report <i>not in use</i> -- so an implementation that answered "in use" for
/// everything, or "unknown" for everything, fails the second listing even though
/// it would pass the first.
/// </para>
/// <para>
/// <b>In-process against the rig and not the published binary.</b> The
/// mechanism under test is the kernel's file-sharing rule, which is enforced
/// against handles and not against processes -- the same argument
/// <c>UpdateTests</c> makes about the live-marker set -- and the rig is what
/// allows a peer's handle and an ACL to be planted around a single call.
/// </para>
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

        // The first arm is the product's own front door: init leaves browserai.lock
        // held for the session's life, so the listing must answer for it without
        // asking the kernel anything.
        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = driven,
            ["purpose"] = "a session this BrowserAI is driving",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // The other three are made the way a previous process would have made
        // them: taken, recorded in the index, and released. What is left on disk
        // is a real browserai.lock that nobody holds.
        var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);

        await PlantAsync(index, peerHeld, "a session another BrowserAI is driving");
        await PlantAsync(index, free, "a session whose process exited");
        await PlantAsync(index, unreadable, "a session whose lock file cannot be examined");

        // The peer's handle, byte for byte what SessionLock.OpenHeld takes.
        var peer = new FileStream(
            SessionPath.For(peerHeld).LockFile,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.Read,
            bufferSize: 1, FileOptions.Asynchronous);

        // WriteData and not ReadData: the probe asks for ReadWrite, so denying
        // the write half refuses it while leaving the record readable -- which
        // is what keeps this entry IN the listing with an unanswered liveness
        // question instead of dropping it for want of a record.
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

        // ⚠️ Q100e, on the tool a caller reads before deciding what to keep.
        // Nothing here is ever deleted on a schedule or at a size, so the number
        // and the sentence beside it are the whole of what retention is: a
        // decision somebody takes and not one the server takes quietly.
        await Assert.That(BlockFor(text, driven)).Contains("output:");
        await Assert.That(BlockFor(text, driven)).Contains("BrowserAI never deletes any of it");
        await Assert.That(BlockFor(text, driven)).Contains(SessionToolSurface.Destroy);

        var peerBlock = BlockFor(text, peerHeld);

        await Assert.That(peerBlock).Contains("in use: YES -- something holds ");
        await Assert.That(peerBlock).Contains(SessionPath.For(peerHeld).LockFile);

        // ⚠️ THE TRAP, ASSERTED AS AN ABSENCE. A sharing violation says the file
        // is held and never by whom -- the record inside can name a previous
        // holder -- and turning it into "held by PID n" would publish, on every
        // listing, the wrong SENTENCE the ownership work recorded on 2026-08-19.
        // This process's own pid is the strongest available probe for that,
        // because it is the one number a wrong implementation would most easily
        // print here.
        await Assert.That(peerBlock).DoesNotContain("PID");
        await Assert.That(peerBlock).DoesNotContain(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));

        await Assert.That(BlockFor(text, free)).Contains("in use: no -- nothing held ");

        var unknownBlock = BlockFor(text, unreadable);

        await Assert.That(unknownBlock).Contains("in use: UNKNOWN");
        await Assert.That(unknownBlock).Contains("this is not the same answer as 'no'");
        await Assert.That(unknownBlock).DoesNotContain("in use: no");

        // The positive controls, both of them, in one second listing: the handle
        // is gone and the ACL is off, so the two sessions that were YES and
        // UNKNOWN must both now be no. An implementation that answered the same
        // thing for every entry passes above and fails here.
        var after = TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject
        {
            ["directory"] = sessions.Root,
        }));

        await Assert.That(BlockFor(after, peerHeld)).Contains("in use: no -- nothing held ");
        await Assert.That(BlockFor(after, unreadable)).Contains("in use: no -- nothing held ");
        await Assert.That(BlockFor(after, driven)).Contains("in use: YES -- this BrowserAI process is driving it right now.");
    }

    /// <summary>
    /// A session whose record cannot be read is listed, with why, and a folder that holds no
    /// other session is not answered as one without sessions.
    /// </summary>
    /// <remarks>
    /// <b>Found 2026-12-28 by a reading of the code</b>: the listing dropped every entry
    /// without a record, so a damaged session, with a profile and its logins in it, was
    /// answered with "No BrowserAI sessions". The folder that is gone is the control: it is no
    /// session, and stays out.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// The probe underneath the listing answers three-valued, only a sharing
    /// violation is ever read as <b>held</b>, and an <b>absent</b> guard is now
    /// genuinely free.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Asserted on <see cref="SessionLock.ProbeLiveness"/> directly as well as
    /// through the tool</b>, because the tool can only show three of the arms
    /// and the fourth -- no guard at all -- is the one that changed.
    /// </para>
    /// <para>
    /// ⚠️ <b>THE ABSENT ARM INVERTED (2026-08-26, previously
    /// <c>Undetermined</c>, "an absence is a record being replaced as often as
    /// it is a session that has gone").</b> That sentence was true of
    /// <c>browserai.json</c>, which was durably rewritten and renamed on every
    /// forwarded call, so its name was unbound for milliseconds at a time and an
    /// absence could not be told from a rewrite. <c>browserai.lock</c> is
    /// written once at acquisition and never again, so an absence is an absence
    /// -- and reading it as <i>undetermined</i> would now be the hedge and
    /// not the honest answer.
    /// </para>
    /// <para>
    /// <b>What is still never read as free is a denial</b>, which the tool-level
    /// test above covers with a real ACL: a guard that could not be opened is
    /// <c>Undetermined</c> with a reason, and printing it as <i>no</i> is the
    /// one direction that costs a caller a session it was about to destroy.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheProbeReadsOnlyASharingViolationAsHeldAndAnAbsentGuardIsFree()
    {
        using var scratch = await ScratchDirectory.CreateAsync("list-probe");

        var directory = Path.Combine(scratch.Path, "probed");
        var location = SessionPath.For(directory);

        SessionFolders.Create(location);

        // ⚠️ No guard at all, which now means what it says.
        var absent = SessionLock.ProbeLiveness(location);

        await Assert.That(absent.State).IsEqualTo(SessionLiveness.NotHeld);
        await Assert.That(absent.Why).IsNull();

        var taken = await SessionLock.TryAcquireAsync(
            location,
            new SessionLockRequest { Browser = "chromium", Purpose = "probed for liveness" },
            NullLogger.Instance);

        await Assert.That(taken.Taken).IsTrue();

        // Held by this process's own lock, which is the same handle a peer's
        // would be as far as the kernel is concerned.
        await Assert.That(SessionLock.ProbeLiveness(location).State).IsEqualTo(SessionLiveness.Held);

        await taken.Acquired!.DisposeAsync();

        var released = SessionLock.ProbeLiveness(location);

        await Assert.That(released.State).IsEqualTo(SessionLiveness.NotHeld);
        await Assert.That(released.Why).IsNull();

        // And a probe cannot be defeated by another probe: two of these overlap
        // without either reading the other as an owner, which is what keeps a
        // listing from reporting a peer's own look as a holder.
        using var first = SessionLock.ProbeLiveness(location) is { State: SessionLiveness.NotHeld }
            ? new FileStream(location.LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous)
            : throw new InvalidOperationException("the directory was expected to be free at this point");

        await Assert.That(SessionLock.ProbeLiveness(location).State).IsEqualTo(SessionLiveness.NotHeld);
    }

    /// <summary>
    /// A peer inside create-or-take is the one window the listing can still
    /// misreport, and what it reports there is a momentary truth and not a
    /// stale one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Corrected 2026-08-26 (previously
    /// <c>ASessionWhoseGateIsHeldByAPeerIsReportedUnknownRatherThanFree</c>,
    /// which required <c>UNKNOWN</c>).</b> That test's premise was the rewrite
    /// window: every forwarded browser call replaced <c>browserai.json</c>
    /// whole, dropping the ownership handle at the top and taking it back at the
    /// bottom with the gate held throughout -- so a bare probe could catch a busy
    /// session <i>present and unheld</i> and the listing printed <i>in use:
    /// no</i> about a session another agent was driving. The gate was the
    /// discriminator, and the listing took it once per entry.
    /// </para>
    /// <para>
    /// <b>Nothing rewrites the guard, so the window is gone and the gate with
    /// it.</b> What is left is narrower by orders of magnitude and is asserted
    /// here, not left to be discovered: between a peer taking the gate
    /// and that peer's own <c>browserai.lock</c> landing, a listing sees the
    /// directory as free. That is a <b>momentary</b> truth -- it was free, and it
    /// is about to stop being -- and the answer's own text already says a
    /// snapshot is not a reservation. Widening it again would show up here.
    /// </para>
    /// <para>
    /// <b>No clock anywhere.</b> The gate is held by a real process that will
    /// not let go until the job object is disposed, so this asserts the property
    /// without racing anything.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

            // The control that the right kernel object is held by a process that
            // will not let go: without it a probe that failed to start would
            // leave the gate free and the assertion below would be about
            // nothing.
            var gate = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

            await Assert.That((string?)gate["acquisition"]).IsEqualTo(nameof(MutexAcquisition.Acquired));
            await Assert.That((string?)gate["mutexName"]).IsEqualTo(SessionPath.For(midTake).MutexName);

            text = TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject
            {
                ["directory"] = sessions.Root,
            }));
        }

        var block = BlockFor(text, midTake);

        // ⚠️ THE RESIDUAL, PINNED. The guard really is unheld, so this is not a
        // wrong answer -- it is the answer to a question asked at an instant that
        // will not last. The sentence beside it is what stops a caller reading it
        // as a reservation.
        await Assert.That(block).Contains("in use: no -- nothing held ");
        await Assert.That(block).Contains("a snapshot, not a reservation");
        await Assert.That(block).DoesNotContain("in use: UNKNOWN");

        // ⚠️ THE PRECONDITION, AND IT IS NOT A RETRY. Killing the job stops the
        // holder; the kernel releasing the mutex is a step after that, so this is
        // the deterministic proof that the peer's hold is gone -- an abandoned
        // mutex IS acquired, which is exactly the state a killed holder leaves --
        // and the bound is the product's own constant and not a number
        // written here.
        using (var gate = MachineMutex.Create(SessionPath.For(midTake).MutexName))
        {
            await using var hold = await gate.HoldAsync(LockScopes.PerDirectoryGate);

            await Assert.That(hold.Acquisition).IsNotEqualTo(MutexAcquisition.NotAcquired);
        }

        // ⚠️ THE POSITIVE CONTROL, and it is what makes the assertion above
        // about the gate and not about this listing always saying `no`: the
        // same session, held for real this time, reads YES.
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
        // ⚠️ THE CONFIDENT WRONG ANSWER, and it is the worst shape a listing can
        // have. `browserai_list` had a path chain of its own -- `GetFullPath`
        // plus an upper-cased prefix, with no alias resolution at all -- because
        // the shared one refused a volume root and a volume root is exactly what
        // a caller passes to see everything. So a caller who listed a junction
        // over the tree its sessions live in was told, with no error at all,
        // "No BrowserAI sessions under '...'. That is an answer rather than an
        // error." Nothing about that sentence is recoverable in a turn: it is
        // not a refusal, so there is nothing to correct.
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

        // The session is found, and it is named by the spelling the filesystem
        // uses and not by the one the listing was pointed at -- which is the
        // same canonical form `init` answered with, so the two tools agree about
        // what this session is called.
        await Assert.That(text).Contains(session, StringComparison.OrdinalIgnoreCase);
        await Assert.That(text).DoesNotContain("No BrowserAI sessions under");

        // The positive control, and it is load-bearing: a listing pointed at a
        // tree that really holds nothing still says so. Without it the assertion
        // above is satisfied by a listing that ignores its `directory` argument
        // altogether.
        var empty = Path.Combine(sessions.Root, "empty");
        _ = Directory.CreateDirectory(empty);

        await Assert.That(TextOf(await CallAsync(rig, SessionToolSurface.List, new JsonObject
        {
            ["directory"] = empty,
        }))).Contains("No BrowserAI sessions under");
    }

    /// <summary>
    /// A listing pointed at a directory that is not there says so, instead of
    /// answering confidently that there are no sessions under it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The answer was TRUE and useless, which is why this is a clause
    /// and not a refusal.</b> Measured 2026-08-26 through the published
    /// binary: <c>browserai_list</c> on <c>Q:\</c> came back <c>isError=false</c>
    /// in 1 ms with <i>"No BrowserAI sessions under 'Q:\'. That is an answer
    /// rather than an error"</i>. There genuinely are none. A caller that typed
    /// the wrong letter has no way to tell that from an empty tree.
    /// </para>
    /// <para>
    /// <b><c>CanonicalPath</c> knows and drops it.</b> <c>VolumeIdentity.Of</c>
    /// answers <c>NoSuchDrive</c>, and only <c>Network</c> and
    /// <c>Substituted</c> are acted on -- justified in that file on the ground
    /// that an absent letter <i>"falls through to the ordinary creation failure,
    /// which already says what to do"</i>. <c>list</c> creates nothing, so for
    /// this one door there is no such sentence.
    /// </para>
    /// <para>
    /// <b>Answered with one <c>Directory.Exists</c> on the empty path only</b>,
    /// against a root the canonicaliser has already proven local -- a network
    /// spelling and a mapped letter are both refused above it, so the 22-second
    /// call this product is ordered around cannot be reached from here.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AListingOnADriveThatDoesNotExistSaysSoRatherThanSayingNoSessions()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        // Counted down from Z through the one definition the suite has, because
        // `DosDeviceAlias` allocates upward from E: and the two must not meet.
        var absent = $@"{SessionIndexTests.FirstUnmountedDriveLetter()}:\";

        var nowhere = await CallAsync(rig, SessionToolSurface.List, new JsonObject
        {
            ["directory"] = absent,
        });

        var text = TextOf(nowhere);

        await Assert.That(text).Contains(absent);
        await Assert.That(text).Contains("there is no directory at");

        // A clause and not a refusal: the answer is still true, and a listing
        // that refused would be a turn charged for a fact.
        await Assert.That((bool?)nowhere["isError"]).IsNotEqualTo(true);

        // ⚠️ THE POSITIVE CONTROL, and it is the sentence this must not have
        // replaced. A directory that IS there and holds nothing still answers
        // the plain empty answer, with no suggestion that the path is wrong.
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
    /// Creates a session directory the way a process that has since exited would
    /// have left it: a real record on disk, an index entry, and no handle.
    /// </summary>
    /// <param name="index">The rig's own index.</param>
    /// <param name="directory">Where the session goes.</param>
    /// <param name="purpose">What the record says it was for.</param>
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
    /// The one entry's worth of the listing that begins with a directory.
    /// </summary>
    /// <remarks>
    /// <b><c>Single</c> and not a substring search</b>, so an assertion can
    /// never accidentally be satisfied by a neighbouring session's line -- which
    /// is exactly the failure a test with four almost-identical entries invites.
    /// </remarks>
    /// <param name="text">The whole listing.</param>
    /// <param name="directory">The session directory.</param>
    /// <returns>That session's block.</returns>
    private static string BlockFor(string text, string directory) =>
        text.Split("\n\n", StringSplitOptions.None)
            .Single(block => block.StartsWith(directory + "\n", StringComparison.Ordinal));

    /// <summary>
    /// A listing answers sizes from the background's measurement of the session folders and
    /// walks nothing itself: a file written after a measurement is not in the next answer,
    /// an answer older than the fresh window says how old it is and starts a measurement,
    /// and the answer after that one has the file in it.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-12 for the maintainer's 80 c</b>, in his words verbatim:
    /// <i>"78-82 your recommendation"</i>, and his condition, <i>"browserai_list and the
    /// dashboard show sizes from a background measurement, and say how old a size is when
    /// it is not fresh"</i>. The arm moves the session's own clock past
    /// <see cref="SessionTimes.FolderSizesFreshFor"/>, so nothing here waits for a minute to
    /// pass.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // A file the next answer would count if the listing walked the folder.
        await File.WriteAllBytesAsync(Path.Combine(session, SessionLayout.OutputFolderName, "written-after-the-measurement.bin"), new byte[3 * 1024 * 1024]);

        var second = await listAsync();

        await Assert.That(sizesOf(second)).IsEqualTo(sizesOf(first)).Because("the listing walked the session's folder for its answer");
        await Assert.That(second).DoesNotContain("Sizes were measured");

        clock.Advance(SessionTimes.FolderSizesFreshFor * 3);

        var stale = await listAsync();

        await Assert.That(stale).Contains("Sizes were measured 3 minutes ago, and are being measured again.");
        await Assert.That(sizesOf(stale)).IsEqualTo(sizesOf(first));

        // The measurement the stale answer started finishes, and the answer after it has
        // the file in it and no age.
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
    /// An age whose figure is one is written in the singular: a listing whose sizes are a
    /// little over a minute old says "1 minute ago", and one second is "1 second".
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-12</b>, from a reading of the product's texts that day: an age is
    /// written in whole units, and the listing's line appears only once its sizes are older
    /// than <see cref="SessionTimes.FolderSizesFreshFor"/>, one minute, so the first age a
    /// listing showed read "1 minutes". <c>browserai_catch_up</c> writes its ages through the
    /// same <see cref="SessionManager.Age"/> from the wall clock, which no arm can hold at
    /// one second, so its half is asserted on the method itself.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        await Assert.That(SessionManager.Age(second)).IsEqualTo("1 second");

        // The plural beside each, so the two above fail for their own reason.
        await Assert.That(SessionManager.Age(second * 2)).IsEqualTo("2 seconds");
        await Assert.That(SessionManager.Age(SessionTimes.FolderSizesFreshFor * 3)).IsEqualTo("3 minutes");
    }

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));
}
