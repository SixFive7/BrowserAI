// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Logging;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The three lock scopes and the ownership of a session's directory, under real concurrency.
/// </summary>
/// <remarks>
/// Most of these are properties of two or more processes, so they are tested with real processes: a named
/// mutex, a sharing violation and an abandoned mutex cannot be shown by one. Each session's directory is new
/// for the run, and so is the mutex that is named after it.
/// </remarks>
internal sealed class SessionLockTests
{
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>How long a probe gets to start and report. A slow machine starts sixteen processes slowly.</summary>
    private static readonly TimeSpan Patience = TestDefaults.ProcessHang;

    /// <summary>How many processes race one directory.</summary>
    private const int Contenders = 16;

    /// <summary>How long a call that must not return is watched at least.</summary>
    /// <remarks>
    /// Set against the defect: a call that does not wait where it should answers in milliseconds.
    /// <see cref="FirstOfAsync"/> watches longer on a slow PC.
    /// </remarks>
    private static readonly TimeSpan StillBlocked = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Whichever finishes first, the call or the watch over it. The watch lasts for <see cref="StillBlocked"/>, and at
    /// least until a folder with a free gate has been taken and let go: on a PC where that takes long, a call that does not
    /// wait at its gate needs as long to answer.
    /// </summary>
    /// <param name="call">The call that must wait at the gate.</param>
    /// <param name="path">Its folder. The other one is made beside it.</param>
    private static async Task<Task> FirstOfAsync(Task call, SessionPath path)
    {
        // Stopped once the answer is in, which CA2027 demands.
        using var stop = new CancellationTokenSource();
        var free = TakeAndLetGoAsync(SessionPath.For($"{path.FullPath}-with-a-free-gate"));
        var first = await Task.WhenAny(call, Task.WhenAll(free, Task.Delay(StillBlocked, stop.Token)));

        await stop.CancelAsync();
        await free;
        return first;
    }

    private static async Task TakeAndLetGoAsync(SessionPath path)
    {
        SessionFolders.Create(path);

        var taken = await SessionLock.TryAcquireAsync(path, Request("a folder that nobody else asks for"), NullLogger.Instance);

        await Assert.That(taken.Taken).IsTrue().Because(taken.Message ?? string.Empty);
        await taken.Acquired.DisposeIfTakenAsync();
    }

    [Test]
    public async Task UnderConcurrentProcessesExactlyOneAcquiresAndEveryOtherIsToldWho()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-race");
        var (directory, path) = NewSession(scratch, "race");

        var release = Path.Combine(scratch.Path, "release.flag");
        var startName = $@"Local\BrowserAI-Test-Start-{Guid.NewGuid():N}";

        // Local\ and not Global\: this is the test's start signal, which the same suite in another logon
        // session must not see.
        using var start = new EventWaitHandle(initialState: false, EventResetMode.ManualReset, startName, out var createdNew);
        await Assert.That(createdNew).IsTrue();

        var reports = Enumerable.Range(0, Contenders)
            .Select(index => Path.Combine(scratch.Path, $"report-{index.ToString(CultureInfo.InvariantCulture)}.json"))
            .ToList();

        int winner;

        using (var scope = new JobObjectScope())
        {
            foreach (var report in reports)
            {
                _ = await scope.LaunchAsync(ProbePath, AppContext.BaseDirectory, "session-race", directory, startName, report, release);
            }

            await WaitForAllAsync(reports.Select(report => $"{report}.ready"));

            // Everybody waits on the event. This is the instant the race starts.
            _ = start.Set();

            var outcomes = await ProbeReport.ReadAllAsync(reports, Patience);

            var taken = outcomes.Where(report => (bool)report["taken"]!).ToList();
            var refused = outcomes.Where(report => !(bool)report["taken"]!).ToList();

            // Every assertion carries the reports of all contenders, because one of them alone explains
            // nothing. They are read while the winner still holds the directory.
            var dossier = await DossierAsync(outcomes, path);

            await Assert.That(taken.Count).IsEqualTo(1).Because(dossier);
            await Assert.That(refused.Count).IsEqualTo(Contenders - 1).Because(dossier);

            winner = (int)taken[0]["pid"]!;
            await Assert.That((string?)taken[0]["outcome"]).IsEqualTo(nameof(SessionLockOutcome.Acquired)).Because(dossier);

            foreach (var loser in refused)
            {
                // Not "busy" and not a wait: the holder, by name.
                await Assert.That((string?)loser["outcome"]).IsEqualTo(nameof(SessionLockOutcome.Held)).Because(dossier);
                await Assert.That((int?)loser["holderPid"]).IsEqualTo(winner).Because(dossier);

                var message = (string)loser["message"]!;
                await Assert.That(message).Contains($"PID {winner.ToString(CultureInfo.InvariantCulture)}").Because(dossier);
                await Assert.That(message).Contains("running since").Because(dossier);
                await Assert.That(message).Contains("took the lock at").Because(dossier);
                await Assert.That(message).Contains("race contender").Because(dossier);
                await Assert.That(message).Contains("Nothing was changed.").Because(dossier);

                // No claim about speed: a contender that had waited at the gate to its limit would be told
                // Busy, and never the holder's name.
                await Assert.That((double)loser["elapsedMilliseconds"]!)
                    .IsLessThan(LockScopes.PerDirectoryGate.TotalMilliseconds)
                    .Because(dossier);
            }

            await File.WriteAllTextAsync(release, "go");
        }

        // One record, written by the winner.
        var record = await SessionLock.ReadRecordAsync(path);

        await Assert.That(record).IsNotNull();
        await Assert.That(record!.Holder!.ProcessId).IsEqualTo(winner);

        // The guard names the same holder as the record.
        await Assert.That((await LockFile.ReadAsync(path.LockFile))!.ProcessId).IsEqualTo(winner);
    }

    /// <summary>
    /// A contender that can name the holder must not queue at the gate behind every other contender. The gate is
    /// held by a third process for the whole call, so an answer that names the holder was given in front of it.
    /// </summary>
    [Test]
    public async Task AContenderThatCanNameTheHolderIsRefusedInFrontOfTheGate()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-probe-held");
        var (directory, path) = NewSession(scratch, "probe-held");

        var heldReady = Path.Combine(scratch.Path, "held.json");
        var gateReady = Path.Combine(scratch.Path, "gate.json");

        using var scope = new JobObjectScope();

        // In this order: the holder needs the gate to take the directory.
        _ = await scope.LaunchAsync(ProbePath, AppContext.BaseDirectory, "session-hold", directory, heldReady, "reading the customer portal");

        var holder = await ProbeReport.ReadAsync(heldReady, Patience);
        await Assert.That((bool)holder["taken"]!).IsTrue();

        var holderPid = (int)holder["pid"]!;

        _ = await scope.LaunchAsync(ProbePath, AppContext.BaseDirectory, "session-hold-gate", directory, gateReady);

        var gate = await ProbeReport.ReadAsync(gateReady, Patience);
        await Assert.That((string?)gate["acquisition"]).IsEqualTo(nameof(MutexAcquisition.Acquired));
        await Assert.That((string?)gate["mutexName"]).IsEqualTo(path.MutexName);

        var refused = await SessionLock.TryAcquireAsync(path, Request("a peer that only wants a name"), NullLogger.Instance);

        try
        {
            // Not Busy, which is the only answer that can come from behind a held gate.
            await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.Held);
            await Assert.That(refused.Taken).IsFalse();
            await Assert.That(refused.Guard?.ProcessId).IsEqualTo(holderPid);

            // The same sentence as a refusal from behind the gate: a model must not see which one answered.
            await Assert.That(refused.Message).Contains($"is in use by PID {holderPid.ToString(CultureInfo.InvariantCulture)}");
            await Assert.That(refused.Message).Contains("reading the customer portal");
            await Assert.That(refused.Message).Contains("Nothing was changed.");
        }
        finally
        {
            await refused.Acquired.DisposeIfTakenAsync();
        }
    }

    /// <summary>
    /// A probe that finds a directory free must still prove it at the gate.
    /// </summary>
    /// <remarks>
    /// Without the gate two contenders both see the directory free. One takes it, and the other goes on
    /// retrying its rename, which lands as soon as the first closes its handle for any reason. Then both report
    /// that they own the directory, one of them through a handle to a file that has no name left.
    /// </remarks>
    [Test]
    public async Task AProbeThatFindsTheDirectoryFreeStillProvesItAtTheGate()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-probe-free");
        var (directory, path) = NewSession(scratch, "probe-free");

        // No browserai.lock, so the probe fails with "not found" and not with a sharing violation.
        await Assert.That(File.Exists(path.LockFile)).IsFalse();

        var gateReady = Path.Combine(scratch.Path, "gate.json");
        Task<SessionLockResult> call;

        using (var scope = new JobObjectScope())
        {
            _ = await scope.LaunchAsync(ProbePath, AppContext.BaseDirectory, "session-hold-gate", directory, gateReady);

            var gate = await ProbeReport.ReadAsync(gateReady, Patience);
            await Assert.That((string?)gate["acquisition"]).IsEqualTo(nameof(MutexAcquisition.Acquired));

            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            call = Task.Run(async () =>
            {
                entered.SetResult();
                return await SessionLock.TryAcquireAsync(path, Request("a peer that found nothing"), NullLogger.Instance);
            });

            await entered.Task;

            var blocked = await FirstOfAsync(call, path);

            await Assert.That(blocked).IsNotEqualTo((Task)call).Because(
                "the per-directory gate is held by another process, so a TryAcquireAsync that reached it cannot have returned; "
                + "one that returned took the probe's 'looks free' as an answer and skipped the gate, which is how two "
                + "processes end up owning one directory");
        }

        // The gate's holder ended with the job object, so the wait clears and the directory is taken.
        var taken = await call.WaitAsync(TestDefaults.InProcessHang);

        try
        {
            await Assert.That(taken.Outcome).IsEqualTo(SessionLockOutcome.Acquired);
            await Assert.That(taken.Taken).IsTrue();
        }
        finally
        {
            await taken.Acquired.DisposeIfTakenAsync();
        }
    }

    /// <summary>
    /// A winner holds the guard before it has written its record, and lets the gate go only after that. A
    /// contender that meets a held guard without a record has to wait at the gate, or it is told that the session
    /// has no purpose.
    /// </summary>
    [Test]
    public async Task AContenderThatFindsTheGuardHeldBeforeTheRecordWaitsAtTheGateAndIsToldThePurpose()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-probe-no-record");
        var (_, path) = NewSession(scratch, "probe-no-record");
        var winner = LockFileHolder.ForThisProcess();

        // The winner between its hold and its record: its guard written and held, and no store.
        using var guard = await LockFiles.TakeAsync(path.LockFile, winner);

        await Assert.That(File.Exists(path.DataFile)).IsFalse();

        var refused = await ContendInsideTheWinnersWindowAsync(path, winner, "the purpose the winner writes");

        try
        {
            await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.Held);
            await Assert.That(refused.Guard?.ProcessId).IsEqualTo(winner.ProcessId);
            await Assert.That(refused.Message).Contains("the purpose the winner writes");
            await Assert.That(refused.Message).DoesNotContain("It records no purpose.");
        }
        finally
        {
            await refused.Acquired.DisposeIfTakenAsync();
        }
    }

    /// <summary>
    /// The same window when a directory is taken over: the previous holder's record is still there. That holder
    /// has this process's pid and an earlier creation time, as with a pid that Windows gave out again, so
    /// comparing pids alone fails here too.
    /// </summary>
    [Test]
    public async Task AContenderThatFindsAPreviousHoldersRecordUnderANewGuardWaitsAtTheGateAndIsToldTheNewPurpose()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-probe-previous-record");
        var (_, path) = NewSession(scratch, "probe-previous-record");
        var winner = LockFileHolder.ForThisProcess();
        var previous = winner with { ProcessCreatedFileTime = winner.ProcessCreatedFileTime - 1 };

        // The session before this one: a guard, and a record that names it.
        await LockFile.WriteAsync(path.LockFile, previous);

        await using (var earlier = await SessionStore.OpenForWritingAsync(path.DataFile))
        {
            await earlier.RecordAcquisitionAsync(AcquisitionStatements(path, previous, "the previous session's purpose"));
        }

        // The winner's guard, written over that one and held.
        using var guard = await LockFiles.TakeAsync(path.LockFile, winner);

        var refused = await ContendInsideTheWinnersWindowAsync(path, winner, "the purpose the winner writes");

        try
        {
            await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.Held);
            await Assert.That(refused.Guard?.ProcessId).IsEqualTo(winner.ProcessId);
            await Assert.That(refused.Message).Contains("the purpose the winner writes");
            await Assert.That(refused.Message).DoesNotContain("the previous session's purpose");
        }
        finally
        {
            await refused.Acquired.DisposeIfTakenAsync();
        }
    }

    /// <summary>
    /// A contender's acquisition while this test holds the gate. It must not return before the winner's record is
    /// written and the gate is let go.
    /// </summary>
    private static async Task<SessionLockResult> ContendInsideTheWinnersWindowAsync(SessionPath path, LockFileHolder winner, string purpose)
    {
        using var gate = MachineMutex.Create(path.MutexName);
        var inside = await gate.HoldAsync(LockScopes.PerDirectoryGate);
        Task<SessionLockResult> call;
        SessionStore store;

        try
        {
            await Assert.That(inside.Acquisition).IsEqualTo(MutexAcquisition.Acquired);

            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            call = Task.Run(async () =>
            {
                entered.SetResult();
                return await SessionLock.TryAcquireAsync(path, Request("a contender in the winner's window"), NullLogger.Instance);
            });

            await entered.Task;

            var first = await FirstOfAsync(call, path);
            var early = first == call ? await call : null;

            if (early is not null)
            {
                await early.Acquired.DisposeIfTakenAsync();
            }

            await Assert.That(early?.Message).IsNull().Because(
                "the per-directory gate is held, so a contender that returned answered in front of it, "
                + "from a record that does not name the guard's holder yet");

            // Written as an acquisition does it: in the store's open, before the gate is let go.
            store = await SessionStore.OpenForWritingAsync(path.DataFile, opened => opened.RecordAcquisition(AcquisitionStatements(path, winner, purpose)));
        }
        finally
        {
            await inside.DisposeAsync();
        }

        await using (store)
        {
            return await call.WaitAsync(TestDefaults.InProcessHang);
        }
    }

    /// <summary>
    /// Destroy uses the take that writes nothing, and deletes what it gets, so each case here is a folder that
    /// must not be handed over. The trap is the last one: a store opened <c>immutable</c> does not see its
    /// write-ahead log, so it would read an older record and say nothing.
    /// </summary>
    [Test]
    public async Task TheTakeThatWritesNothingHandsOverOnlyAFreeSessionItHasReadWhole()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-take-unwritten");

        // Free: taken, held against everybody, and both files stay as they were.
        var free = await ClosedSessionAsync(scratch, "free");
        var guardBefore = await File.ReadAllTextAsync(free.LockFile);
        var recordBefore = await File.ReadAllBytesAsync(free.DataFile);

        var taken = await SessionLock.TryTakeWithoutWritingAsync(free, NullLogger.Instance);

        try
        {
            await Assert.That(taken.Taken).IsTrue().Because(taken.Message);
            await Assert.That(taken.Acquired!.Record.Purpose).IsEqualTo("free");

            // Held, although the holder is this process itself.
            var second = await SessionLock.TryTakeWithoutWritingAsync(free, NullLogger.Instance);

            await second.Acquired.DisposeIfTakenAsync();
            await Assert.That(second.Outcome).IsEqualTo(SessionLockOutcome.Held);
        }
        finally
        {
            await taken.Acquired.DisposeIfTakenAsync();
        }

        await Assert.That(await File.ReadAllTextAsync(free.LockFile)).IsEqualTo(guardBefore);
        await Assert.That((await File.ReadAllBytesAsync(free.DataFile)).AsSpan().SequenceEqual(recordBefore)).IsTrue();

        var driven = await SessionLock.TryAcquireAsync(free, Request("driven by another"), NullLogger.Instance);

        try
        {
            var refused = await SessionLock.TryTakeWithoutWritingAsync(free, NullLogger.Instance);

            await refused.Acquired.DisposeIfTakenAsync();
            await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.Held);
        }
        finally
        {
            await driven.Acquired.DisposeIfTakenAsync();
        }

        // Another BrowserAI is inside the gate, so the take waits.
        using (var gate = MachineMutex.Create(free.MutexName))
        {
            var inside = await gate.HoldAsync(LockScopes.PerDirectoryGate);
            Task<SessionLockResult> call;
            bool waited;

            try
            {
                call = SessionLock.TryTakeWithoutWritingAsync(free, NullLogger.Instance);
                waited = await FirstOfAsync(call, free) != call;
            }
            finally
            {
                await inside.DisposeAsync();
            }

            await (await call.WaitAsync(TestDefaults.InProcessHang)).Acquired.DisposeIfTakenAsync();
            await Assert.That(waited).IsTrue().Because("the take answered while another BrowserAI was inside create-or-take on the directory");
        }

        // No guard, a guard that BrowserAI did not write, and a record that is no database.
        var unguarded = await ClosedSessionAsync(scratch, "unguarded");
        File.Delete(unguarded.LockFile);

        var strange = await ClosedSessionAsync(scratch, "strange-guard");
        await File.WriteAllTextAsync(strange.LockFile, """{"somebody": "else's file"}""");

        var damaged = await ClosedSessionAsync(scratch, "damaged-record");
        await File.WriteAllTextAsync(damaged.DataFile, "these bytes are no database");

        foreach (var location in new[] { unguarded, strange, damaged })
        {
            var refused = await SessionLock.TryTakeWithoutWritingAsync(location, NullLogger.Instance);

            await refused.Acquired.DisposeIfTakenAsync();
            await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.Unreadable).Because(location.FullPath);
        }

        // A log that a killed holder left, in a folder where it cannot be opened: the store file alone
        // reads well and is not the whole record.
        var killed = await ClosedSessionAsync(scratch, "killed");
        var (_, left) = NewSession(scratch, "left-by-a-killed-holder");
        var living = await SessionLock.TryAcquireAsync(killed, Request("a purpose that is still only in the log"), NullLogger.Instance);

        try
        {
            foreach (var (from, to) in new[] { (killed.LockFile, left.LockFile), (killed.DataFile, left.DataFile), (killed.DataFile + "-wal", left.DataFile + "-wal") })
            {
                await using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 65_536, FileOptions.Asynchronous);
                await using var destination = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 65_536, FileOptions.Asynchronous);

                await source.CopyToAsync(destination);
            }
        }
        finally
        {
            await living.Acquired.DisposeIfTakenAsync();
        }

        await Assert.That(new FileInfo(left.DataFile + "-wal").Length).IsGreaterThan(0);

        using (DirectoryDenial.Apply(left.FullPath, FileSystemRights.CreateFiles, InheritanceFlags.None, PropagationFlags.None))
        {
            var refused = await SessionLock.TryTakeWithoutWritingAsync(left, NullLogger.Instance);

            await refused.Acquired.DisposeIfTakenAsync();
            await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.Unreadable);

            // The ordinary read names what is missing on a full volume.
            var unread = await Assert.ThrowsAsync<SessionRecordException>(() => SessionLock.ReadRecordAsync(left, TimeSpan.Zero));

            await Assert.That(unread!.Message).Contains("check that the volume has space and that this account may create files in the directory");
        }

        // The control: with room for the index file the log is read, and the session is handed over.
        var recovered = await SessionLock.TryTakeWithoutWritingAsync(left, NullLogger.Instance);

        await recovered.Acquired.DisposeIfTakenAsync();
        await Assert.That(recovered.Holder?.Purpose).IsEqualTo("a purpose that is still only in the log");
    }

    /// <summary>A session that was opened and closed, with its own name for a purpose.</summary>
    private static async Task<SessionPath> ClosedSessionAsync(ScratchDirectory scratch, string name)
    {
        var (_, path) = NewSession(scratch, name);
        var opened = await SessionLock.TryAcquireAsync(path, Request(name), NullLogger.Instance);

        await opened.Acquired!.DisposeAsync();

        return path;
    }

    [Test]
    public async Task AKilledHolderIsReclaimedAndTheLogNamesItsPid()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-reclaim");
        var (directory, path) = NewSession(scratch, "reclaim");

        var ready = Path.Combine(scratch.Path, "ready.json");
        int holderPid;
        long holderCreated;

        using (var scope = new JobObjectScope())
        {
            _ = await scope.LaunchAsync(ProbePath, AppContext.BaseDirectory, "session-hold", directory, ready, "reading the customer portal");

            var report = await ProbeReport.ReadAsync(ready, Patience);
            await Assert.That((bool)report["taken"]!).IsTrue();

            // The pid the child reports about itself. If another process sat in between, the launcher would
            // have that one's.
            holderPid = (int)report["pid"]!;
            holderCreated = ProcessIdentity.CreationTimeOf(holderPid);

            // The reclaim below means something only if the lock was real while its holder lived.
            var whileAlive = await SessionLock.TryAcquireAsync(path, Request("second opinion"), NullLogger.Instance);

            try
            {
                await Assert.That(whileAlive.Outcome).IsEqualTo(SessionLockOutcome.Held);
                await Assert.That(whileAlive.Message).Contains($"PID {holderPid.ToString(CultureInfo.InvariantCulture)}");
            }
            finally
            {
                await whileAlive.Acquired.DisposeIfTakenAsync();
            }

            // Terminated from outside, so none of the holder's code runs and only Windows releases the handle.
            ProcessIdentity.Terminate(holderPid, holderCreated);
        }

        await WaitUntilGoneAsync(holderPid, holderCreated);

        using var logs = new CapturingLoggerProvider();

        var reclaimed = await SessionLock.TryAcquireAsync(path, Request("taking over"), logs.CreateLogger("SessionLock"));

        try
        {
            await Assert.That(reclaimed.Outcome).IsEqualTo(SessionLockOutcome.Reclaimed);
            await Assert.That(reclaimed.Taken).IsTrue();
            await Assert.That(reclaimed.Message).IsEmpty();
            await Assert.That(logs.Logged($"previous holder was PID {holderPid.ToString(CultureInfo.InvariantCulture)}, still running: False")).IsTrue()
                .Because(string.Join(Environment.NewLine, logs.Records.Select(static record => record.Message)));

            // The dead session's purpose is handed on, which is what a resume is for.
            await Assert.That(reclaimed.Holder?.Purpose).IsEqualTo("reading the customer portal");
            await Assert.That(reclaimed.Acquired!.Record.PurposeHistory.Count).IsEqualTo(2);
            await Assert.That(reclaimed.Acquired.Record.PurposeHistory[0].Value).IsEqualTo("reading the customer portal");

            // Dated before the purpose that replaced it.
            await Assert.That(reclaimed.Acquired.Record.PurposeHistory[0].At)
                .IsLessThan(reclaimed.Acquired.Record.PurposeHistory[^1].At);

            // The dead holder stays in the record beside the live one.
            await Assert.That(reclaimed.Acquired.Record.HolderHistory.Count).IsEqualTo(2);
            await Assert.That(reclaimed.Acquired.Record.HolderHistory[0].Value.ProcessId).IsEqualTo(holderPid);
            await Assert.That(reclaimed.Acquired.Record.Holder!.ProcessId).IsEqualTo(Environment.ProcessId);
        }
        finally
        {
            await reclaimed.Acquired.DisposeIfTakenAsync();
        }
    }

    [Test]
    public async Task AnAbandonedMutexIsAcquiredAndTheAcquisitionSaysSo()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-abandoned");
        var (directory, path) = NewSession(scratch, "abandoned");
        var ready = Path.Combine(scratch.Path, "gate.json");

        // Opened before the holder is killed. A named mutex goes away with its last handle, so the other
        // way round the create below would make a new mutex that nobody abandoned, and the test would pass
        // without testing anything.
        using var mutex = MachineMutex.Create(path.MutexName);

        await KillAGateHolderAsync(directory, ready);

        // The wait succeeds: the exception only reports that the previous holder died. Unhandled, it would
        // disable locking for good after the first crash.
        var first = await mutex.HoldAsync(LockScopes.PerDirectoryGate);
        await Assert.That(first.Acquisition).IsEqualTo(MutexAcquisition.AcquiredAbandoned);

        // Releasing proves that it was acquired: a thread that does not own a mutex cannot release it.
        await first.DisposeAsync();

        // The abandonment is reported once, so the next acquire is an ordinary one.
        var second = await mutex.HoldAsync(LockScopes.PerDirectoryGate);
        await Assert.That(second.Acquisition).IsEqualTo(MutexAcquisition.Acquired);
        await second.DisposeAsync();
    }

    [Test]
    public async Task AnAbandonedGateDoesNotStopASessionBeingTaken()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-abandoned-take");
        var (directory, path) = NewSession(scratch, "abandoned-take");
        var ready = Path.Combine(scratch.Path, "gate.json");

        // Open across the kill, so that the abandoned mutex is still there to be met.
        using var keepAlive = MachineMutex.Create(path.MutexName);

        await KillAGateHolderAsync(directory, ready);

        var result = await SessionLock.TryAcquireAsync(path, Request("after a crash"), NullLogger.Instance);

        try
        {
            await Assert.That(result.Outcome).IsEqualTo(SessionLockOutcome.Acquired);
            await Assert.That(result.Acquired!.GateWasAbandoned).IsTrue();
        }
        finally
        {
            await result.Acquired.DisposeIfTakenAsync();
        }
    }

    [Test]
    public async Task TheSweepScopeIsTryAcquireAndSkipAtZeroTimeout()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-sweep");

        // A name of its own: Global\BrowserAI-Sweep would contend with a BrowserAI that runs on this
        // machine.
        var mutexName = $@"Global\BrowserAI-Test-Sweep-{Guid.NewGuid():N}";
        var startName = $@"Local\BrowserAI-Test-Start-{Guid.NewGuid():N}";
        var release = Path.Combine(scratch.Path, "release.flag");

        using var start = new EventWaitHandle(initialState: false, EventResetMode.ManualReset, startName, out _);

        const int Sweepers = 8;

        var reports = Enumerable.Range(0, Sweepers)
            .Select(index => Path.Combine(scratch.Path, $"sweep-{index.ToString(CultureInfo.InvariantCulture)}.json"))
            .ToList();

        using var scope = new JobObjectScope();

        foreach (var report in reports)
        {
            _ = await scope.LaunchAsync(ProbePath, AppContext.BaseDirectory, "session-sweep", mutexName, startName, report, release);
        }

        await WaitForAllAsync(reports.Select(report => $"{report}.ready"));
        _ = start.Set();

        var outcomes = await ProbeReport.ReadAllAsync(reports, Patience);

        var swept = outcomes.Where(report => (string?)report["acquisition"] != nameof(MutexAcquisition.NotAcquired)).ToList();

        // One sweeps and the others skip. Nothing is missed: whoever holds the mutex sweeps the same store.
        await Assert.That(swept.Count).IsEqualTo(1);

        foreach (var report in outcomes)
        {
            // What each acquire was asked to wait, and not how long it took, which a loaded machine decides.
            // The winner is included: it must have asked for zero too.
            await Assert.That((long?)report["acquireTimeoutTicks"]).IsEqualTo(LockScopes.NeverWaits.Ticks);
        }

        await File.WriteAllTextAsync(release, "go");
    }

    [Test]
    public async Task TheThreeScopesAreNamedInOnePlaceAndAllOfThemAreGlobal()
    {
        // One name in one place, so that every sweeper uses the same mutex.
        await Assert.That(LockScopes.Sweep).IsEqualTo(@"Global\BrowserAI-Sweep");
        await Assert.That(LockScopes.PerDirectoryPrefix).IsEqualTo(@"Global\BrowserAI-");
        await Assert.That(LockScopes.NeverWaits).IsEqualTo(TimeSpan.Zero);
        await Assert.That(LockScopes.PerDirectoryGate).IsGreaterThan(TimeSpan.Zero);
    }

    /// <summary>
    /// The opens made under the gate wait out a rename. A gate that gave up before they do would tell every other
    /// contender that something is wrong, while the holder is doing what it should.
    /// </summary>
    [Test]
    public async Task TheGateOutlastsEveryWaitTakenInsideIt()
    {
        // The sum and not one wait: a single hold of the gate has several of them in series.
        var inside = LockScopes.RenameWindowWaitsInsideTheGate * RenameWindow.Budget;

        await Assert.That(LockScopes.PerDirectoryGate).IsGreaterThan(inside)
            .Because(
                "every open performed under the per-directory gate goes through RenameWindow, and one hold contains "
                + $"{LockScopes.RenameWindowWaitsInsideTheGate.ToString(CultureInfo.InvariantCulture)} of them in series -- so a gate that expires "
                + "before that total does turns a peer's correct 'held by PID n' into a wrong 'Busy', on a holder that "
                + "is doing exactly what the design tells it to");

        // A wait that is added under the gate has to be added to this count.
        await Assert.That(LockScopes.RenameWindowWaitsInsideTheGate).IsGreaterThan(0);
    }

    [Test]
    public async Task AMachineMutexRefusesAnyNameThatIsNotGlobal()
    {
        // Local\ would be a different mutex in every logon session, so there is no fallback to it.
        var local = Assert.Throws<ArgumentException>(() => _ = MachineMutex.Create(@"Local\BrowserAI-anything"));
        await Assert.That(local!.Message).Contains("Global");

        _ = Assert.Throws<ArgumentException>(() => _ = MachineMutex.Create("BrowserAI-anything"));
    }

    /// <summary>
    /// The control for the tests that read <see cref="MachineMutex.LastAcquireTimeout"/> to show that a call did
    /// not wait: a property that always answered zero would make them pass.
    /// </summary>
    [Test]
    public async Task AGateRecordsTheWaitItWasHandedRatherThanAConstant()
    {
        using var gate = MachineMutex.Create(
            $"{LockScopes.PerDirectoryPrefix}acquire-record-{Guid.NewGuid():N}");

        // Not asked yet, which is not the same as asked for zero.
        await Assert.That(gate.LastAcquireTimeout).IsNull();

        var hold = await gate.HoldAsync(LockScopes.NeverWaits);
        await Assert.That(hold.Acquisition).IsEqualTo(MutexAcquisition.Acquired);
        await Assert.That(gate.LastAcquireTimeout).IsEqualTo(LockScopes.NeverWaits);
        await hold.DisposeAsync();

        // Another value on the same object.
        var again = await gate.HoldAsync(LockScopes.PerDirectoryGate);
        await Assert.That(again.Acquisition).IsEqualTo(MutexAcquisition.Acquired);
        await Assert.That(gate.LastAcquireTimeout).IsEqualTo(LockScopes.PerDirectoryGate);
        await again.DisposeAsync();

        await Assert.That(LockScopes.NeverWaits).IsNotEqualTo(LockScopes.PerDirectoryGate);
    }

    /// <summary>
    /// The product's named mutexes, events and semaphores are made in one file, which refuses a name outside
    /// <c>Global\</c>. Its pipes are named too: they are made in <c>NamedPipes.cs</c>, and Windows keeps their
    /// names apart from these.
    /// </summary>
    [Test]
    public async Task TheProductCreatesItsNamedMutexesAndEventsInExactlyOnePlace()
    {
        var creators = new List<string>();

        foreach (var file in RepositoryLayout.SourceAndScriptFiles.Where(IsProductCode))
        {
            var text = await RepositoryLayout.ReadCodeAsync(file);

            if (text.Contains("new Mutex(", StringComparison.Ordinal)
                || text.Contains("new EventWaitHandle(", StringComparison.Ordinal)
                || text.Contains("new Semaphore(", StringComparison.Ordinal)
                || text.Contains("OpenExisting(", StringComparison.Ordinal))
            {
                creators.Add(Path.GetFileName(file.FullName));
            }
        }

        await Assert.That(string.Join(", ", creators)).IsEqualTo("MachineMutex.cs");
    }

    /// <summary>
    /// <c>browserai_list</c> probes every session on the machine, so a probe must not queue at a gate. It must not
    /// open the store either, which is slower and can leave a <c>-shm</c> file behind. Asserted on the source,
    /// because the behaviour tests would pass with either.
    /// </summary>
    [Test]
    public async Task TheLivenessProbeTakesNoLockAndOpensNoDatabase()
    {
        var file = RepositoryLayout.SourceAndScriptFiles
            .Single(candidate => string.Equals(candidate.Name, "SessionLock.cs", StringComparison.OrdinalIgnoreCase));

        var body = MethodBody(await RepositoryLayout.ReadCodeAsync(file), "ProbeLiveness");

        // A scan that does not find the method would call everything clean.
        await Assert.That(body).IsNotNull();
        await Assert.That(body!).Contains("LockFile.Probe");
        await Assert.That(body!).DoesNotContain("MachineMutex");
        await Assert.That(body!).DoesNotContain("LockScopes.");
        await Assert.That(body!).DoesNotContain("SessionStore");
        await Assert.That(body!).DoesNotContain("ReadRecord");
    }

    /// <summary>
    /// One method's body, brace-matched from its signature down, or null when the method is not there.
    /// </summary>
    private static string? MethodBody(string code, string name)
    {
        var lines = code.Split('\n');

        for (var at = 0; at < lines.Length; at++)
        {
            if (!lines[at].Contains(name + "(", StringComparison.Ordinal)
                || !lines[at].Contains("static", StringComparison.Ordinal))
            {
                continue;
            }

            var body = new List<string>();
            var depth = 0;
            var opened = false;

            for (var line = at; line < lines.Length; line++)
            {
                foreach (var character in lines[line])
                {
                    if (character is '{')
                    {
                        depth++;
                        opened = true;
                    }
                    else if (character is '}')
                    {
                        depth--;
                    }
                }

                if (opened)
                {
                    body.Add(lines[line]);
                }

                if (opened && depth <= 0)
                {
                    return string.Join('\n', body);
                }
            }
        }

        return null;
    }

    [Test]
    public async Task AHeldLockRefusesASecondWriterAndStillAnswersAReader()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-share");
        var (_, path) = NewSession(scratch, "share");

        var first = await SessionLock.TryAcquireAsync(path, Request("the first"), NullLogger.Instance);

        try
        {
            await Assert.That(first.Taken).IsTrue();

            // Write access is refused, which is the lock.
            _ = Assert.Throws<IOException>(() =>
            {
                using var stranger = new FileStream(path.LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous);
            });

            // A reader still gets in, but only if it shares write: the holder has the file open for writing,
            // so FileShare.Read alone is refused, and "somebody owns this" would look like "cannot be read".
            _ = Assert.Throws<IOException>(() =>
            {
                using var narrow = new FileStream(path.LockFile, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous);
            });

            // The guard names the holder and the store says what the session is for. Both can be read while
            // the directory is held.
            await Assert.That((await LockFile.ReadAsync(path.LockFile))!.ProcessId).IsEqualTo(Environment.ProcessId);
            await Assert.That((await SessionLock.ReadRecordAsync(path))!.Purpose).IsEqualTo("the first");
        }
        finally
        {
            await first.Acquired.DisposeIfTakenAsync();
        }

        // The guard stays after the release, so that the next holder can be told who had it.
        await Assert.That(File.Exists(path.LockFile)).IsTrue();

        var second = await SessionLock.TryAcquireAsync(path, Request("the second"), NullLogger.Instance);

        try
        {
            await Assert.That(second.Outcome).IsEqualTo(SessionLockOutcome.Reclaimed);
        }
        finally
        {
            await second.Acquired.DisposeIfTakenAsync();
        }
    }

    /// <summary>
    /// A tool that closes a session and takes it again finds this process's own guard. Logged as a reclaim from a
    /// process that still runs, those many ordinary cases would hide the one that a reader has to look at.
    /// </summary>
    [Test]
    public async Task AProcessReTakingItsOwnGuardSaysSoRatherThanReportingAReclaim()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-self-retake");
        var (_, path) = NewSession(scratch, "self-retake");

        using var logs = new CapturingLoggerProvider();
        var logger = logs.CreateLogger("SessionLock");

        // Never taken before. This also shows that the log is captured.
        var first = await SessionLock.TryAcquireAsync(path, Request("the first"), logger);

        try
        {
            await Assert.That(first.Taken).IsTrue();
            await Assert.That(first.Outcome).IsEqualTo(SessionLockOutcome.Acquired);
            await Assert.That(logs.Records.Select(record => record.EventId.Id)).Contains(1);
        }
        finally
        {
            await first.Acquired.DisposeIfTakenAsync();
        }

        // Released. The guard on disk names this process.
        await Assert.That(File.Exists(path.LockFile)).IsTrue();
        await Assert.That((await LockFile.ReadAsync(path.LockFile))!.ProcessId).IsEqualTo(Environment.ProcessId);

        var second = await SessionLock.TryAcquireAsync(path, Request("the second"), logger);

        try
        {
            await Assert.That(second.Taken).IsTrue();

            var records = logs.Records
                .Where(record => record.EventId.Id is 2 or 12)
                .ToList();

            // One record, and not the reclaim's.
            await Assert.That(records.Count).IsEqualTo(1);
            await Assert.That(records[0].EventId.Id)
                .IsEqualTo(12)
                .Because("a self-retake writes its own record, and writing the reclaim beside it would leave the false sentence exactly where it was");

            await Assert.That(records[0].Message)
                .Contains("re-acquired")
                .Because("the sentence has to say what happened, not merely differ from the reclaim's");

            await Assert.That(records[0].Message)
                .Contains(Environment.ProcessId.ToString(CultureInfo.InvariantCulture))
                .Because("the pid it names is this process's own, which is what makes the sentence checkable by a reader");

            // Read in a log, this clause says that a live stranger lost its directory.
            await Assert.That(logs.Logged("still running: True"))
                .IsFalse()
                .Because("that clause is what made 8,418 of 8,423 reclaim records read as takeovers from a live process when all but five of them were this process re-taking its own guard");
        }
        finally
        {
            await second.Acquired.DisposeIfTakenAsync();
        }
    }

    [Test]
    public async Task ARenameCannotReplaceALockFileWhoseOwnHandleIsStillOpen()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-rename");
        var (directory, path) = NewSession(scratch, "rename");

        var temp = Path.Combine(directory, "candidate.json");
        const int ErrorAccessDenied = unchecked((int)0x80070005);

        // Windows refuses to rename over a file that is open, under every share mode, and it answers
        // ERROR_ACCESS_DENIED and not a sharing violation. A retry that catches only IOException would
        // never retry.
        FileShare[] everyShareMode =
        [
            FileShare.Read,
            FileShare.Read | FileShare.Delete,
            FileShare.ReadWrite | FileShare.Delete,
        ];

        foreach (var share in everyShareMode)
        {
            await File.WriteAllTextAsync(temp, "{}");

            await using var held = new FileStream(path.LockFile, FileMode.Create, FileAccess.ReadWrite, share, bufferSize: 4096, FileOptions.Asynchronous);
            var blocked = Assert.Throws<UnauthorizedAccessException>(() => File.Move(temp, path.LockFile, overwrite: true));

            await Assert.That(blocked!.HResult).IsEqualTo(ErrorAccessDenied);
            await Assert.That(held.CanWrite).IsTrue();
        }

        // Closing the handle first is what makes the rename possible. It is still retried, because a
        // scanner can hold a file that was just closed for a moment, and the error is then the same.
        await File.WriteAllTextAsync(temp, "{}");

        await using (var held = new FileStream(path.LockFile, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous))
        {
            await Assert.That(held.CanWrite).IsTrue();
        }

        await MoveOnceNothingElseHoldsItAsync(temp, path.LockFile);
        await Assert.That(File.Exists(temp)).IsFalse();

        // The `{}` that landed there is no guard, and this build refuses it.
        var refused = await SessionLock.TryAcquireAsync(path, Request("after the experiment"), NullLogger.Instance);
        await refused.Acquired.DisposeIfTakenAsync();
        await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.Unreadable);

        File.Delete(path.LockFile);

        // So an acquisition renames first and holds after that, and the gate covers the gap between them.
        var result = await SessionLock.TryAcquireAsync(path, Request("after the experiment"), NullLogger.Instance);

        try
        {
            await Assert.That(result.Taken).IsTrue();

            _ = Assert.Throws<IOException>(() =>
            {
                using var stranger = new FileStream(path.LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous);
            });
        }
        finally
        {
            await result.Acquired.DisposeIfTakenAsync();
        }
    }

    /// <summary>
    /// A reader that saw no record while another process appends to it would report an owned session as free, and
    /// two processes could end up driving one directory.
    /// </summary>
    [Test]
    public async Task AnAppendIsNeverObservedTornAndNeverAsAbsent()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-append");
        var (directory, path) = NewSession(scratch, "append");

        var ready = Path.Combine(scratch.Path, "ready.json");
        var done = Path.Combine(scratch.Path, "done.json");

        const int Appends = 100;

        var damaged = new List<string>();
        var reads = 0;
        var appended = 0;

        // The writer's purposes in the order it wrote them, each of them whole. The first is there from the start.
        void look(SessionRecord record)
        {
            if (record.PurposeHistory.Count is 0)
            {
                damaged.Add($"'{path.DataFile}' read without any purpose while a writer was appending to it");
            }

            damaged.AddRange(record.PurposeHistory.Index()
                .Where(static read => read.Item.Value != (read.Index is 0 ? "rewrite probe" : $"rewrite {(read.Index - 1).ToString(CultureInfo.InvariantCulture)}"))
                .Select(static read => $"purpose {read.Index.ToString(CultureInfo.InvariantCulture)} read as '{read.Item.Value}'"));
        }

        // More than one distinct record proves that the reader was looking while the writer wrote. A count
        // of reads does not.
        var observed = new HashSet<string>(StringComparer.Ordinal);

        using (var scope = new JobObjectScope())
        {
            _ = await scope.LaunchAsync(
                ProbePath,
                AppContext.BaseDirectory,
                "session-rewrite",
                directory,
                ready,
                Appends.ToString(CultureInfo.InvariantCulture),
                done);

            var report = await ProbeReport.ReadAsync(ready, Patience);
            await Assert.That((bool)report["taken"]!).IsTrue();

            var clock = Stopwatch.StartNew();

            // The writer is released from inside the loop, after a first read. Released before the loop, it
            // could finish before the reader has looked once. It goes on until the reader says that it saw a change,
            // however long that takes on a busy PC.
            var released = false;
            var said = false;

            while (!File.Exists(done) && clock.Elapsed < Patience)
            {
                try
                {
                    var record = await SessionLock.ReadRecordAsync(path);
                    reads++;

                    if (record is null)
                    {
                        // Never acceptable: an append renames nothing, so the record is there at every instant.
                        damaged.Add($"'{path.DataFile}' read as no record at all while a writer was appending to it");
                    }
                    else
                    {
                        _ = observed.Add(record.Purpose);
                        look(record);
                    }

                    if (!released)
                    {
                        await File.WriteAllTextAsync($"{ready}.go", "go");
                        released = true;
                    }
                }
#pragma warning disable CA1031 // Anything a concurrent reader meets is the finding.
                catch (Exception failure)
#pragma warning restore CA1031
                {
                    damaged.Add($"{failure.GetType().Name}: {failure.Message}");
                }

                if (!said && (observed.Count > 1 || damaged.Count > 0))
                {
                    await File.WriteAllTextAsync($"{ready}.seen", "seen");
                    said = true;
                }
            }

            var finished = await ProbeReport.ReadAsync(done, Patience);

            // Without this, a writer that died would show only as a timeout here.
            await Assert.That((string?)finished["failure"]).IsNull();
            appended = (int)finished["rewrites"]!;
            await Assert.That(appended).IsGreaterThanOrEqualTo(Appends);
        }

        // Still there after the writer is done, with every purpose it wrote.
        var last = await SessionLock.ReadRecordAsync(path);

        await Assert.That(last).IsNotNull();
        look(last!);

        await Assert.That(string.Join(Environment.NewLine, damaged.Distinct(StringComparer.Ordinal))).IsEmpty();
        await Assert.That(last!.PurposeHistory.Count).IsEqualTo(1 + appended);

        await Assert.That(reads).IsGreaterThan(0);
        await Assert.That(observed.Count).IsGreaterThanOrEqualTo(2)
            .Because(
                $"the reader made {reads.ToString(CultureInfo.InvariantCulture)} read(s) and saw "
                + $"{observed.Count.ToString(CultureInfo.InvariantCulture)} distinct record(s), so it was not looking while the writer wrote and this test asserted nothing");
    }

    [Test]
    public async Task ADirectoryThatDoesNotExistIsRefusedRatherThanCreated()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-missing");
        var path = SessionPath.For(Path.Combine(scratch.Path, "never-created"));

        var result = await SessionLock.TryAcquireAsync(path, Request("nowhere"), NullLogger.Instance);

        await Assert.That(result.Outcome).IsEqualTo(SessionLockOutcome.DirectoryMissing);
        await Assert.That(result.Taken).IsFalse();
        await Assert.That(Directory.Exists(path.FullPath)).IsFalse();
    }

    [Test]
    public async Task ALockFileWithAnUnknownKeyIsRefusedAndTheDirectoryIsLeftAlone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-strict");
        var (_, path) = NewSession(scratch, "strict");

        var first = await SessionLock.TryAcquireAsync(path, Request("the original"), NullLogger.Instance);
        await first.Acquired!.DisposeAsync();

        var original = await File.ReadAllTextAsync(path.LockFile);
        var files = Directory.GetFiles(path.FullPath).Length;

        await File.WriteAllTextAsync(path.LockFile, original.Replace(@"""processId""", @"""processld""", StringComparison.Ordinal));

        var refused = await SessionLock.TryAcquireAsync(path, Request("after the edit"), NullLogger.Instance);

        try
        {
            await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.Unreadable);
            await Assert.That(refused.Taken).IsFalse();
            await Assert.That(refused.Message).Contains("processld");
            await Assert.That(refused.Message).Contains("is not a BrowserAI lock file");
            await Assert.That(refused.Message).Contains("will not guess at ownership");
        }
        finally
        {
            await refused.Acquired.DisposeIfTakenAsync();
        }

        // The refusal changed nothing, so the caller can still repair the file.
        await Assert.That(await File.ReadAllTextAsync(path.LockFile)).Contains("processld");
        await Assert.That(Directory.GetFiles(path.FullPath).Length).IsEqualTo(files);
    }

    /// <summary>
    /// "Nothing was changed" is false once the guard has been renamed into place, so a hold that fails after that
    /// says that the record was written.
    /// </summary>
    /// <remarks>
    /// Denying one right at a time tells the two failures apart: <c>ReadData</c> refuses only the open that
    /// follows the write, and <c>CreateFiles</c> stops the write. The first takes all of
    /// <see cref="RenameWindow.Budget"/>, because a refused open is retried as if a rename were in flight. It is
    /// counted on a clock that the test moves.
    /// </remarks>
    [Test]
    public async Task AWriteThatLandedSaysSoAndOnlyAWriteThatDidNotSaysNothingChanged()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-write-landed");
        var (_, landed) = NewSession(scratch, "reopen-refused");

        SessionLockResult refused;

        // Lifted before anything reads the file or has to delete the tree.
        using (DirectoryDenial.Apply(landed.FullPath, FileSystemRights.ReadData, InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly))
        {
            var clock = new ManualClock();
            var taking = SessionLock.TryAcquireAsync(landed, Request("the record lands and the re-open is refused") with { Clock = clock }, NullLogger.Instance);

            await clock.AdvanceUntilAsync(taking, TimeSpan.FromMilliseconds(SessionTimes.RenameRetryLongestDelayMilliseconds));

            refused = await taking;

            // The open was tried again until the budget was over, and the message below says how long that is.
            await Assert.That(clock.GetElapsedTime(0)).IsGreaterThanOrEqualTo(RenameWindow.Budget);
        }

        await refused.Acquired.DisposeIfTakenAsync();

        await Assert.That(refused.Taken).IsFalse();
        await Assert.That(refused.Message.Contains("nothing was changed", StringComparison.OrdinalIgnoreCase))
            .IsFalse()
            .Because(refused.Message);

        await Assert.That(refused.Message).Contains("the record WAS written");

        // The answer is checked against the disk: the guard is there and names this process.
        var written = await LockFile.ReadAsync(landed.LockFile);

        await Assert.That(written).IsNotNull();
        await Assert.That(written!.ProcessId).IsEqualTo(Environment.ProcessId);

        // The other failure: the write never landed, so there is no guard and the answer says so.
        var (_, never) = NewSession(scratch, "write-refused");

        SessionLockResult unwritten;

        using (DirectoryDenial.Apply(never.FullPath, FileSystemRights.CreateFiles, InheritanceFlags.None, PropagationFlags.None))
        {
            unwritten = await SessionLock.TryAcquireAsync(never, Request("the write never lands"), NullLogger.Instance);
        }

        await unwritten.Acquired.DisposeIfTakenAsync();

        await Assert.That(unwritten.Taken).IsFalse();
        await Assert.That(unwritten.Message).Contains("so the directory was not taken and nothing was changed in that file.");
        await Assert.That(File.Exists(never.LockFile)).IsFalse();
    }

    /// <summary>
    /// The guard's handle is opened once, when the directory is taken, and closed once, when it is let go. A write
    /// that fails in between must not release the directory.
    /// </summary>
    [Test]
    public async Task TheOwnershipHandleIsHeldAcrossEveryWriteIncludingOneThatFails()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-write-continuity");
        var (_, path) = NewSession(scratch, "write-continuity");

        var taken = await SessionLock.TryAcquireAsync(path, Request("about to write"), NullLogger.Instance);
        var held = taken.Acquired!;

        try
        {
            await Assert.That(await NothingHoldsTheLockFileAsync(path.LockFile)).IsFalse();

            await held.AppendPurposeAsync("a purpose written while the directory is held");

            await Assert.That(await NothingHoldsTheLockFileAsync(path.LockFile)).IsFalse();
            await Assert.That(held.Record.Purpose).IsEqualTo("a purpose written while the directory is held");

            // A store that cannot make its next journal file is the one write failure a test can cause here.
            using (DirectoryDenial.Apply(path.FullPath, FileSystemRights.CreateFiles | FileSystemRights.WriteData, InheritanceFlags.ObjectInherit, PropagationFlags.None))
            {
                try
                {
                    for (var i = 0; i < 200; i++)
                    {
                        await held.AppendPurposeAsync($"a purpose the store may refuse {i.ToString(CultureInfo.InvariantCulture)}");
                    }
                }
#pragma warning disable CA1031 // Whether the store refuses is up to Windows. Asserted is what happens to the guard.
                catch (Exception)
#pragma warning restore CA1031
                {
                    // The claim below has to hold whether a write failed or not.
                }
            }

            await Assert.That(await NothingHoldsTheLockFileAsync(path.LockFile)).IsFalse()
                .Because("a write that failed must not also release the directory: the ownership handle is opened once at acquisition and closed once at disposal, and nothing in between may touch it");
        }
        finally
        {
            await held.DisposeAsync();
        }

        // Letting go does release it, so the refusals above came from this handle.
        await Assert.That(await NothingHoldsTheLockFileAsync(path.LockFile)).IsTrue();
    }

    /// <summary>
    /// Two tool calls can name one session at the same time. A disposal that took the gate away from a running
    /// release would leave the guard held by no session for the rest of the process's life.
    /// </summary>
    [Test]
    public async Task ADisposalArrivingDuringAReleaseAndDeleteLeavesTheLockToItAndNothingLeaks()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-destroy-races-disposal");
        var (_, path) = NewSession(scratch, "destroy-races-disposal");

        var taken = await SessionLock.TryAcquireAsync(path, Request("about to be destroyed twice at once"), NullLogger.Instance);
        await Assert.That(taken.Taken).IsTrue();

        var held = taken.Acquired!;
        var disposedDuringTheDelete = false;

        _ = await held.ReleaseAndDeleteAsync(async () =>
        {
            // If the delete held the lock inside this process, this disposal would wait for the delete that
            // waits for it, and only the hang detector would end it.
            await held.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);
            disposedDuringTheDelete = true;

            await TreeDelete.RemoveWithSessionsAsync(path.FullPath, []);
        });

        await Assert.That(disposedDuringTheDelete).IsTrue();

        // An exclusive open is how a competing BrowserAI would find out.
        await Assert.That(await NothingHoldsTheLockFileAsync(path.LockFile)).IsTrue()
            .Because($"'{path.LockFile}' is still held after the session that owned it was released, which is the end state finding B4 describes");
    }

    /// <summary>
    /// A stray sweep holds a session's directory only through its named lock. When Windows gives none, the
    /// directory is not held, and the reason names the lock and what Windows said.
    /// </summary>
    [Test]
    public async Task ADirectoryWhoseNamedLockCannotBeMadeIsNotHeldAndTheReasonNamesIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-hold-without-a-gate");
        var (_, path) = NewSession(scratch, "no-gate-to-be-had");
        var made = await SessionLock.TryAcquireAsync(path, Request("a session whose lock another kind of object takes"), NullLogger.Instance);

        await made.Acquired!.DisposeAsync();

        // The name belongs to an event, and Windows then refuses a mutex of that name.
        using (new EventWaitHandle(initialState: false, EventResetMode.ManualReset, path.MutexName))
        {
            var (refusal, held) = await SessionLock.TryHoldUnownedAsync(path);

            await Assert.That(held).IsNull();
            await Assert.That(refusal).StartsWith($"the machine-wide lock '{path.MutexName}' could not be created (");
        }

        // The control: once the name is free, the same directory is held.
        var (none, again) = await SessionLock.TryHoldUnownedAsync(path);

        using (again)
        {
            await Assert.That(none).IsNull();
            await Assert.That(again).IsNotNull();
        }
    }

    /// <summary>
    /// Whoever has the gate may be taking the directory this very moment, so a release that cannot have it
    /// deletes nothing. The directory is let go all the same, so that another destroy can finish it.
    /// </summary>
    [Test]
    public async Task AReleaseThatCannotHaveTheGateDeletesNothingAndLetsTheDirectoryGo()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-release-without-the-gate");
        var (_, path) = NewSession(scratch, "without-the-gate");
        var taken = await SessionLock.TryAcquireAsync(path, Request("released while another has the gate"), NullLogger.Instance);
        var asked = false;
        bool deleted;

        using (var gate = MachineMutex.Create(path.MutexName))
        {
            var hold = await gate.HoldAsync(LockScopes.PerDirectoryGate);

            try
            {
                deleted = await taken.Acquired!.ReleaseAndDeleteAsync(
                    () =>
                    {
                        asked = true;
                        return Task.CompletedTask;
                    },
                    TimeSpan.FromMilliseconds(50)).WaitAsync(TestDefaults.InProcessHang);
            }
            finally
            {
                await hold.DisposeAsync();
            }
        }

        await Assert.That(asked).IsFalse().Because("the delete ran while another BrowserAI had the directory's gate");
        await Assert.That(deleted).IsFalse();
        await Assert.That(await NothingHoldsTheLockFileAsync(path.LockFile)).IsTrue();

        // The control: the same session, taken again, is deleted once the gate is free.
        var again = await SessionLock.TryTakeWithoutWritingAsync(path, NullLogger.Instance);

        await Assert.That(await again.Acquired!.ReleaseAndDeleteAsync(() => TreeDelete.RemoveWithSessionsAsync(path.FullPath, []))).IsTrue();
        await Assert.That(Directory.Exists(path.FullPath)).IsFalse();
    }

    /// <summary>
    /// A release whose wait for the gate fails outright, as when Windows refuses the thread that waits, says so. The
    /// directory is let go all the same, because nobody else does that until this process ends.
    /// </summary>
    [Test]
    public async Task AReleaseWhoseWaitForTheGateFailsLetsTheDirectoryGo()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-release-without-a-wait");
        var (_, path) = NewSession(scratch, "without-a-wait");
        var taken = await SessionLock.TryAcquireAsync(path, Request("released with a wait that Windows refuses"), NullLogger.Instance);
        var asked = false;

        // No wait of Windows takes this time.
        await Assert.That(() => taken.Acquired!.ReleaseAndDeleteAsync(
            () =>
            {
                asked = true;
                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(-2))).Throws<ArgumentOutOfRangeException>();

        await Assert.That(asked).IsFalse();
        await Assert.That(await NothingHoldsTheLockFileAsync(path.LockFile)).IsTrue();

        // The control: the same session can be taken again.
        var again = await SessionLock.TryTakeWithoutWritingAsync(path, NullLogger.Instance);

        await Assert.That(again.Acquired).IsNotNull();
        await again.Acquired!.DisposeAsync();
    }

    /// <summary>
    /// A call can wait for minutes before it takes a directory. When the session it looked at was deleted
    /// meanwhile, and another was made in the same directory, that one is not taken and not written into.
    /// </summary>
    [Test]
    public async Task ATakeThatMeansASessionThatHasGoneIsRefusedAndWritesNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-take-means-another");
        var path = await ClosedSessionAsync(scratch, "the first session here");
        var first = (await SessionLock.ReadRecordAsync(path))!.Origin;

        await Assert.That(ScratchDirectory.RemoveTree(path.FullPath)).IsEmpty();

        // The directory is there again, with nothing in it.
        SessionFolders.Create(path);

        await refusedAsync(SessionErrors.SessionWasDeletedWhileTheCallWaited(path.FullPath, another: false));
        await Assert.That(File.Exists(path.LockFile)).IsFalse().Because("a take that was refused wrote a lock file");

        // And then another session.
        _ = await ClosedSessionAsync(scratch, "the first session here");

        var second = (await SessionLock.ReadRecordAsync(path))!.Origin;
        var guard = await File.ReadAllBytesAsync(path.LockFile);
        var record = await File.ReadAllBytesAsync(path.DataFile);

        await Assert.That(second).IsNotEqualTo(first);
        await refusedAsync(SessionErrors.SessionWasDeletedWhileTheCallWaited(path.FullPath, another: true));

        var unwritten = await SessionLock.TryTakeWithoutWritingAsync(path, NullLogger.Instance, first);

        await unwritten.Acquired.DisposeIfTakenAsync();
        await Assert.That(unwritten.Outcome).IsEqualTo(SessionLockOutcome.NotTheSession);

        await Assert.That((await File.ReadAllBytesAsync(path.LockFile)).AsSpan().SequenceEqual(guard)).IsTrue();
        await Assert.That((await File.ReadAllBytesAsync(path.DataFile)).AsSpan().SequenceEqual(record)).IsTrue();

        // The control: whoever means the second one gets it, with writing and without.
        var asItStands = await SessionLock.TryTakeWithoutWritingAsync(path, NullLogger.Instance, second);

        await asItStands.Acquired.DisposeIfTakenAsync();
        await Assert.That(asItStands.Outcome).IsEqualTo(SessionLockOutcome.Reclaimed).Because(asItStands.Message);

        var taken = await SessionLock.TryAcquireAsync(path, Request("the second session here") with { Origin = second }, NullLogger.Instance);

        await taken.Acquired.DisposeIfTakenAsync();
        await Assert.That(taken.Outcome).IsEqualTo(SessionLockOutcome.Reclaimed).Because(taken.Message);

        // A later opening is a later statement, and the session is still the same one.
        await Assert.That((await SessionLock.ReadRecordAsync(path))!.Origin).IsEqualTo(second);

        async Task refusedAsync(string sentence)
        {
            var refused = await SessionLock.TryAcquireAsync(path, Request("meant for the first") with { Origin = first }, NullLogger.Instance);

            await refused.Acquired.DisposeIfTakenAsync();
            await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.NotTheSession);
            await Assert.That(refused.Message).IsEqualTo(sentence);
        }
    }

    /// <summary>
    /// A resume that gives no reason to add keeps the purpose as it stands when the directory is taken, also
    /// when somebody changed it after the resume had read the record.
    /// </summary>
    [Test]
    public async Task ATakeWithoutAPurposeLeavesTheOneInTheRecord()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-take-without-a-purpose");
        var path = await ClosedSessionAsync(scratch, "the purpose of the init");
        var taken = await SessionLock.TryAcquireAsync(path, new SessionLockRequest { Browser = "chromium", Purpose = null }, NullLogger.Instance);

        await Assert.That(taken.Acquired!.Record.Purpose).IsEqualTo("the purpose of the init");
        await taken.Acquired.DisposeAsync();

        await using var store = await SessionStore.OpenForReadingAsync(path.DataFile);

        await Assert.That((await store.StatementsAsync()).Count(static statement => statement.Field == RecordFields.Purpose)).IsEqualTo(1);
    }

    /// <summary>
    /// The release marks the session before it waits for the gate. This test holds the gate, so the session is
    /// marked and its store is still open. A settle is dropped and does not throw, because its answer is already
    /// on its way to the caller.
    /// </summary>
    [Test]
    public async Task EveryWriterIsRefusedOnceAReleaseAndDeleteHasMarkedTheSession()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-release-refuses-writers");
        var (_, path) = NewSession(scratch, "release-refuses-writers");

        var taken = await SessionLock.TryAcquireAsync(path, Request("about to be released with writers knocking"), NullLogger.Instance);
        await Assert.That(taken.Taken).IsTrue();

        var held = taken.Acquired!;
        var row = await held.AppendAsync("browser_navigate", "a call made before the release");
        var before = await RowsInAsync(path);

        using var gate = MachineMutex.Create(path.MutexName);
        var hold = await gate.HoldAsync(LockScopes.PerDirectoryGate);
        Task<bool> release;

        try
        {
            // Marked before its first await: the release now waits for the gate.
            release = held.ReleaseAndDeleteAsync(() => TreeDelete.RemoveWithSessionsAsync(path.FullPath, []));

            await Assert.That(release.IsCompleted).IsFalse();

            _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => held.AppendAsync("browser_click", "a call made after the mark"));
            _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => held.AppendPurposeAsync("a purpose set after the mark"));
            _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => held.AppendLifecycleAsync(RecordFields.Closed, "a close set after the mark"));
            _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => held.AppendSettingsAsync("{\"after\":\"the mark\"}"));
            _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => held.RecordCloseAsync("{\"after\":\"the mark\"}", "a close recorded after the mark"));
            await held.SettleAsync(row, SessionStore.Successful, failure: null);

            await Assert.That(await RowsInAsync(path)).IsEqualTo(before)
                .Because("a writer that arrived after the release marked the session wrote to its store");
        }
        finally
        {
            await hold.DisposeAsync();
        }

        await Assert.That(await release.WaitAsync(TestDefaults.InProcessHang)).IsTrue()
            .Because($"the release deletes nothing when it cannot have the gate, and it waits {LockScopes.PerDirectoryGate.TotalSeconds} s for that");
        await Assert.That(Directory.Exists(path.FullPath)).IsFalse();
    }

    /// <summary>
    /// The session's lock guards its state and is never held across a statement, which would block every other
    /// caller for as long as the store is busy.
    /// </summary>
    /// <remarks>
    /// A second connection holds SQLite's write lock, so the first statement waits in the busy handler. The
    /// directory is let go only after the statements and the close have run, so no statement reaches a file that
    /// somebody else owns by then.
    /// </remarks>
    [Test]
    public async Task AStatementThatWaitsInTheStoreHoldsNoOtherCallerOfTheSession()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-statement-waits");
        var (_, path) = NewSession(scratch, "statement-waits");

        var taken = await SessionLock.TryAcquireAsync(path, Request("about to wait in its own store"), NullLogger.Instance);
        await Assert.That(taken.Taken).IsTrue();

        var held = taken.Acquired!;
        Task<long> first;
        Task second;
        Task released;

        using (var writer = SqliteDatabase.OpenForWriting(path.DataFile))
        {
            writer.Execute("BEGIN IMMEDIATE;");

            first = held.AppendAsync("browser_navigate", "a call whose row waits for the store's write lock");
            second = held.AppendPurposeAsync("a purpose set while the first statement waits");
            released = held.DisposeAsync().AsTask();

            // Every call has returned, and none of the work that was handed over has run.
            await Assert.That(first.IsCompleted).IsFalse()
                .Because("the first writer's call came back only after its statement had ended, so the lock was held across it");
            await Assert.That(second.IsCompleted).IsFalse()
                .Because("a second writer's statement ran while the first one's was still waiting");
            await Assert.That(released.IsCompleted).IsFalse()
                .Because("the release finished while a statement handed over before it was still waiting");

            // The directory is still held: the release waits for what was handed over before it.
            await Assert.That(await NothingHoldsTheLockFileAsync(path.LockFile)).IsFalse()
                .Because("the directory was let go while a statement handed over before the release had not run");

            writer.Execute("COMMIT;");
        }

        var row = await first.WaitAsync(TestDefaults.InProcessHang);
        await second.WaitAsync(TestDefaults.InProcessHang);
        await released.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(await NothingHoldsTheLockFileAsync(path.LockFile)).IsTrue();
        await Assert.That(held.Record.Purpose).IsEqualTo("a purpose set while the first statement waits");

        await using var store = await SessionStore.OpenForReadingAsync(path.DataFile);

        await Assert.That((await store.LogAsync()).Any(entry => entry.Id == row && entry.Tool == "browser_navigate")).IsTrue();
        await Assert.That((await store.StatementsAsync())[^1].Value).IsEqualTo("a purpose set while the first statement waits");
    }

    /// <summary>The rows a session's store holds, read through a connection of the test's own.</summary>
    private static async Task<string> RowsInAsync(SessionPath path)
    {
        await using var store = await SessionStore.OpenForReadingAsync(path.DataFile);

        var text = string.Join('\n', (await store.StatementsAsync()).Select(static statement => $"{statement.Field}={statement.Value}"))
            + "\n--\n"
            + string.Join('\n', (await store.LogAsync()).Select(static entry => $"{entry.Id}:{entry.Tool}:{entry.Outcome}"));

        return text;
    }

    /// <summary>
    /// The hold that follows this process's own write waits out a handle that a peer holds for a moment, and
    /// reports one that stays.
    /// </summary>
    /// <remarks>
    /// A liveness probe that can see an owner also blocks one: to be refused by the owner's <c>FileShare.Read</c>
    /// it asks for write access, and an open that shares only reading is refused while such a handle exists.
    /// <c>browserai_list</c> opens one for every session. Waiting is safe here, because the caller has the gate and
    /// nobody else can become the owner; an open that asks who owns the directory must never wait.
    /// </remarks>
    [Test]
    public async Task ATransientHandleIsWaitedOutByTheHoldAndAPermanentOneIsStillReported()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-transient");
        var (_, path) = NewSession(scratch, "transient");

        // A guard written by the product, then released.
        await (await SessionLock.TryAcquireAsync(path, Request("the guard the hold is for"), NullLogger.Instance)).Acquired!.DisposeAsync();

        var holder = LockFileHolder.ForThisProcess();
        var pause = TimeSpan.FromMilliseconds(SessionTimes.RenameRetryLongestDelayMilliseconds);

        // The guard is written first, because only a probe between the write and the hold is in the way.
        // One that was opened before the rename shares Delete, so the rename succeeds and leaves it on a
        // file without a name.
        await LockFile.WriteAsync(path.LockFile, holder);

        // The liveness probe's own open: ReadWrite, so that a holder refuses it, and sharing Delete, so
        // that it does not refuse a rename.
        var transient = new FileStream(path.LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous);

        try
        {
            // While that handle lives, a holder's open is refused.
            _ = Assert.Throws<IOException>(() =>
            {
                using var refused = new FileStream(path.LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous);
            });

            // The first try is made before this returns, and its clock stands still, so its budget lasts until the
            // handle is closed.
            var shortWait = new ManualClock();
            var take = RenameWindow.WaitOutWhereNoOwnerIsPossibleAsync(() => LockFile.Hold(path.LockFile), shortWait);

            // It has met the handle a second time once it waits again.
            shortWait.Advance(pause);
            await WaitUntilAsync(() => shortWait.TimersCreated > 1 || take.IsCompleted, "the hold neither tried again nor answered");

            await Assert.That(take.IsCompleted).IsFalse().Because(
                "the hold taken after this process's own write must wait a transient handle out rather than answer it: "
                + "under the per-directory gate nothing else can own the file, so a sharing violation is a peer looking, "
                + "and answering it hands the directory to whichever contender arrives next");

            // Closed here and not on a timer, so that nothing depends on the speed of the machine.
            await transient.DisposeAsync();
            await shortWait.AdvanceUntilAsync(take, pause);

            using var held = await take;
            await Assert.That(LockFile.Probe(path.LockFile).State).IsEqualTo(Storage.LockFileState.Held);
        }
        finally
        {
            await transient.DisposeAsync();
        }

        // A handle that nothing closes: it is waited for as long as the budget and no longer, and then reported.
        await using var permanent = new FileStream(path.LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous);

        await Assert.That(RenameWindow.Budget).IsEqualTo(TimeSpan.FromSeconds(30));

        var clock = new ManualClock();

        var waiting = RenameWindow.WaitOutWhereNoOwnerIsPossibleAsync(() => LockFile.Hold(path.LockFile), clock);

        await clock.AdvanceUntilAsync(waiting, pause);

        var reported = await Assert.ThrowsAsync<IOException>(async () => (await waiting).Dispose());

        await Assert.That(RenameWindow.IsSharingViolation(reported!)).IsTrue().Because(reported!.Message);
        await Assert.That(clock.GetElapsedTime(0)).IsBetween(RenameWindow.Budget, RenameWindow.Budget + (2 * pause));
    }

    /// <summary>
    /// <c>browserai_init</c> looks for a record before it takes the gate, so it can miss one that a peer is making
    /// at that instant. It asks again under the gate, or it would take a Firefox session over and write
    /// <c>chromium</c> into its record.
    /// </summary>
    [Test]
    public async Task ARequestThatRefusesAnExistingRecordIsAnsweredUnderTheGateAndChangesNothing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("session-already");
        var (_, path) = NewSession(scratch, "already");

        var first = await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = "firefox", Purpose = "the session that is already here" },
            NullLogger.Instance);

        await first.Acquired!.DisposeAsync();

        var before = await File.ReadAllTextAsync(path.LockFile);
        var record = (await SessionLock.ReadRecordAsync(path))!;

        var refused = await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = "chromium", Purpose = "an init that should have been a resume", RefuseAnExistingRecord = true },
            NullLogger.Instance);

        try
        {
            await Assert.That(refused.Outcome).IsEqualTo(SessionLockOutcome.AlreadyASession);
            await Assert.That(refused.Taken).IsFalse();
            await Assert.That(refused.Holder!.Browser).IsEqualTo("firefox");
            await Assert.That(refused.Message).Contains("the session that is already here");
        }
        finally
        {
            await refused.Acquired.DisposeIfTakenAsync();
        }

        // The guard is byte for byte what it was, and the record says what it said.
        await Assert.That(await File.ReadAllTextAsync(path.LockFile)).IsEqualTo(before);

        var kept = (await SessionLock.ReadRecordAsync(path))!;

        await Assert.That(kept.Browser).IsEqualTo("firefox");
        await Assert.That(kept.Purpose).IsEqualTo("the session that is already here");
        await Assert.That(kept.HolderHistory.Count).IsEqualTo(record.HolderHistory.Count);
        await Assert.That(kept.LogLength).IsEqualTo(record.LogLength);

        // Without the flag the same directory is taken over, which a resume needs.
        var reclaimed = await SessionLock.TryAcquireAsync(path, Request("a resume"), NullLogger.Instance);

        try
        {
            await Assert.That(reclaimed.Outcome).IsEqualTo(SessionLockOutcome.Reclaimed);
            await Assert.That(reclaimed.Taken).IsTrue();
        }
        finally
        {
            await reclaimed.Acquired.DisposeIfTakenAsync();
        }
    }

    /// <summary>
    /// Reads the source, because no test can reliably put a peer's handle between the write and the hold.
    /// </summary>
    /// <remarks>
    /// Both mistakes are bad. An open that asks who owns the directory and waits takes a live owner for a passing
    /// probe. A hold after a write that does not wait fails on a passing probe.
    /// </remarks>
    [Test]
    public async Task TheOnlyOpenThatWaitsAHandleOutIsTheOneThatFollowsOurOwnWrite()
    {
        var product = RepositoryLayout.SourceAndScriptFiles
            .Where(file => file.FullName.Contains($"{Path.DirectorySeparatorChar}src{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && file.Extension is ".cs")
            .ToList();

        // A walk that found nothing would call everything clean.
        await Assert.That(product.Count).IsGreaterThan(0);

        var tolerant = new List<string>();
        var bare = new List<string>();

        foreach (var file in product)
        {
            var lines = (await RepositoryLayout.ReadCodeAsync(file)).Split('\n');

            for (var at = 0; at < lines.Length; at++)
            {
                if (lines[at].Contains("WaitOutWhereNoOwnerIsPossibleAsync(", StringComparison.Ordinal))
                {
                    // The write it follows, at most 40 lines above it.
                    var wrote = Enumerable.Range(Math.Max(0, at - 40), Math.Min(40, at))
                        .Any(line => lines[line].Contains("WriteAsync(path, holder)", StringComparison.Ordinal)
                            || lines[line].Contains("LockFile.WriteAsync(", StringComparison.Ordinal));

                    tolerant.Add($"{file.Name}:{(at + 1).ToString(CultureInfo.InvariantCulture)}{(wrote ? string.Empty : " -- NOT PRECEDED BY A WRITE")}");
                }

                if (lines[at].Contains("LockFile.Hold(", StringComparison.Ordinal)
                    && !lines[at].Contains("WaitOutWhereNoOwnerIsPossibleAsync(", StringComparison.Ordinal))
                {
                    bare.Add($"{file.Name}:{(at + 1).ToString(CultureInfo.InvariantCulture)}");
                }
            }
        }

        await Assert.That(tolerant.Where(site => site.Contains("NOT PRECEDED", StringComparison.Ordinal)).ToArray())
            .IsEmpty()
            .Because(string.Join(" | ", tolerant));

        // The one in SessionLock.TakeOrReportAsync.
        await Assert.That(tolerant.Count).IsEqualTo(1).Because(string.Join(" | ", tolerant));

        // The opens that ask who owns the directory do not wait.
        await Assert.That(bare.Count).IsGreaterThanOrEqualTo(1).Because(string.Join(" | ", bare));
    }

    [Test]
    public async Task EveryLogRecordWrittenWhileTheLockIsHeldCarriesTheSession()
    {
        using var logs = await ScratchDirectory.CreateAsync("session-log-scope");
        using var scratch = await ScratchDirectory.CreateAsync("session-log-scope-dir");
        var (_, path) = NewSession(scratch, "logged");

        using (var log = ProcessLog.Create(new LocalAppDataPaths(logs.Path), LogLevel.Trace))
        {
            var logger = log.Factory.CreateLogger("BrowserAI.Tests");
            var result = await SessionLock.TryAcquireAsync(path, Request("watched"), NullLogger.Instance);
            await result.Acquired.DisposeIfTakenAsync();

            // Taken again with the real logger, for the acquire's own record and for one that other code
            // writes inside the scope.
            var watched = await SessionLock.TryAcquireAsync(path, Request("watched"), logger);

            // The scope has to begin here: one that begins inside the asynchronous acquire never reaches its
            // caller.
            watched.Acquired?.ScopeTheCallersRecords();

            try
            {
                await Assert.That(watched.Taken).IsTrue();

                // ILogger.Log and not LogInformation, which CA1848 refuses.
                logger.Log(LogLevel.Information, default, "something a session did", null, static (state, _) => state);
            }
            finally
            {
                await watched.Acquired.DisposeIfTakenAsync();
            }
        }

        var text = await ProbeProcess.ReadProcessLogAsync(logs.Path);
        var scope = $"{{session={path.FullPath}}}";

        foreach (var line in text.Split('\n').Where(line => line.Contains("something a session did", StringComparison.Ordinal)
            || line.Contains("Session lock reclaimed", StringComparison.Ordinal)
            || line.Contains("Session lock released", StringComparison.Ordinal)))
        {
            await Assert.That(line).Contains(scope);

            // Exactly once. Two providers share one scope provider and the composite logger begins the scope
            // on each, so a simple wiring writes it twice.
            await Assert.That(line.Split(scope, StringSplitOptions.None).Length).IsEqualTo(2);
        }

        await Assert.That(text).Contains("something a session did");
        await Assert.That(text).Contains("Session lock released");
    }

    /// <summary>
    /// What every contender said about the race, and what this process sees on disk while the winner still holds.
    /// </summary>
    private static async Task<string> DossierAsync(IReadOnlyList<JsonNode> outcomes, SessionPath path)
    {
        var lines = new StringBuilder();

        _ = lines.Append(CultureInfo.InvariantCulture, $"{Contenders} contenders raced '{path.FullPath}'. What each one reported:");

        foreach (var report in outcomes.OrderByDescending(report => (double)report["elapsedMilliseconds"]!))
        {
            _ = lines.AppendLine().Append(CultureInfo.InvariantCulture,
                $"  pid {report["pid"]} (created {report["createdFileTime"]}): outcome={report["outcome"]} taken={report["taken"]} "
                + $"holderPid={report["holderPid"]} holderCreated={report["holderCreatedFileTime"]} "
                + $"gateAbandoned={report["gateWasAbandoned"]} elapsed={report["elapsedMilliseconds"]}ms of a {report["gateTimeoutMilliseconds"]}ms gate");

            if (report["failure"] is not null)
            {
                _ = lines.AppendLine().Append(CultureInfo.InvariantCulture, $"    THREW: {report["failure"]}");
            }

            _ = lines.AppendLine().Append(CultureInfo.InvariantCulture, $"    said: {report["message"]}");
            _ = lines.AppendLine().Append(CultureInfo.InvariantCulture, $"    saw on disk: {report["lockFile"]?.ToJsonString()}");
        }

        _ = lines.AppendLine().Append(CultureInfo.InvariantCulture, $"The host, with the winner still holding, reads: {(await StateOfTheLockFileAsync(path.LockFile)).Description}");

        return lines.ToString();
    }

    /// <summary>Where <paramref name="call"/> is called in a source file, without its declaration.</summary>
    private static List<int> CallSites(string source, string call, string declaration)
    {
        var sites = new List<int>();

        for (var at = source.IndexOf(call, StringComparison.Ordinal); at >= 0; at = source.IndexOf(call, at + 1, StringComparison.Ordinal))
        {
            var from = at - (declaration.Length - call.Length);

            if (from < 0 || !source.AsSpan(from, declaration.Length).SequenceEqual(declaration))
            {
                sites.Add(at);
            }
        }

        return sites;
    }

    /// <summary>The trimmed line an offset falls on, for a failure message.</summary>
    private static string LineAt(string source, int at)
    {
        if (at < 0)
        {
            return "nothing";
        }

        var start = source.LastIndexOf('\n', at, StringComparison.Ordinal) + 1;
        var end = source.IndexOf('\n', at, StringComparison.Ordinal);

        return source[start..(end < 0 ? source.Length : end)].Trim();
    }

    private static bool IsProductCode(FileInfo file) =>
        file.Extension is ".cs"
        && file.FullName.Contains($"{Path.DirectorySeparatorChar}src{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    /// <summary>
    /// Whether nothing holds <c>browserai.lock</c>. Asked with an exclusive open, as a competing BrowserAI finds
    /// out, and not by asking the lock under test. A file that is gone counts as not held.
    /// </summary>
    /// <remarks>
    /// The sessions of these tests are held by this process, so what it has open is refused at once. Another program,
    /// such as a virus scanner, is waited for.
    /// </remarks>
    private static async Task<bool> NothingHoldsTheLockFileAsync(string lockFile)
    {
        if (!File.Exists(lockFile))
        {
            return true;
        }

        try
        {
            await using var exclusive = await TestFiles.OpenAloneAsync(lockFile, FileAccess.ReadWrite);

            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Reads a lock file that its holder has open, which needs the holder's write access shared.</summary>
    private static async Task<string> ReadBesideTheHolderAsync(string lockFile)
    {
        await using var stream = new FileStream(lockFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);

        return await reader.ReadToEndAsync();
    }

    private static SessionLockRequest Request(string purpose) =>
        new() { Browser = "chromium", Purpose = purpose };

    /// <summary>The statements <c>SessionLock</c> writes for the first holder of a directory.</summary>
    private static List<StoredStatement> AcquisitionStatements(SessionPath path, LockFileHolder holder, string purpose)
    {
        var at = SessionRecordReader.Stamp(DateTimeOffset.Now);

        return
        [
            new StoredStatement(RecordFields.Directory, at, path.FullPath),
            new StoredStatement(RecordFields.Browser, at, "chromium"),
            new StoredStatement(RecordFields.Purpose, at, purpose),
            new StoredStatement(RecordFields.BrowserAiVersion, at, BuildVersion.Current),
            new StoredStatement(RecordFields.Holder, at, SessionRecordReader.WriteHolder(holder)),
        ];
    }

    private static (string Directory, SessionPath Path) NewSession(ScratchDirectory scratch, string name)
    {
        var directory = Path.Combine(scratch.Path, name);
        var path = SessionPath.For(directory);
        SessionFolders.Create(path);

        return (directory, path);
    }

    private static async Task KillAGateHolderAsync(string directory, string ready)
    {
        int pid;
        long created;

        using (var scope = new JobObjectScope())
        {
            _ = await scope.LaunchAsync(ProbePath, AppContext.BaseDirectory, "session-hold-gate", directory, ready);

            var report = await ProbeReport.ReadAsync(ready, Patience);

            if ((string?)report["acquisition"] is not nameof(MutexAcquisition.Acquired))
            {
                throw new InvalidOperationException($"The gate probe reported '{report["acquisition"]}' rather than acquiring.");
            }

            pid = (int)report["pid"]!;
            created = ProcessIdentity.CreationTimeOf(pid);

            // A mutex is abandoned only when the thread that owns it dies.
            ProcessIdentity.Terminate(pid, created);
        }

        await WaitUntilGoneAsync(pid, created);
    }

    private static Task WaitUntilGoneAsync(int processId, long createdFileTime) =>
        WaitUntilAsync(() => !ProcessIdentity.IsAlive(processId, createdFileTime), $"process {processId} still ran after it was terminated", Patience);

    /// <summary>
    /// Says why a read found no record: the name does not resolve, the file is empty, or a rename is in flight,
    /// which the writer's temp file shows.
    /// </summary>
    private static async Task<LockFileState> StateOfTheLockFileAsync(string lockFile)
    {
        var exists = File.Exists(lockFile);
        var length = -1L;

        try
        {
            if (exists)
            {
                length = new FileInfo(lockFile).Length;
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            length = -2;
        }

        var directory = Path.GetDirectoryName(lockFile)!;
        int temps;

        try
        {
            temps = Directory.EnumerateFiles(directory, $"{SessionLayout.LockFileName}.new-*").Count();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            temps = -1;
        }

        var reread = await SessionLock.ReadRecordAsync(SessionPath.For(directory)) is not null;

        return new LockFileState(
            temps > 0,
            reread,
            $"name resolves: {exists}; length: {length.ToString(CultureInfo.InvariantCulture)}; "
            + $"directory exists: {Directory.Exists(directory)}; rewrite temps present: {temps.ToString(CultureInfo.InvariantCulture)}; "
            + $"immediate re-read found a record: {reread}");
    }

    /// <summary>The state of a lock file at one instant, and a sentence with all of it for a failure message.</summary>
    private readonly record struct LockFileState(bool RewriteInFlight, bool RereadFoundARecord, string Description);

    /// <summary>Renames a file over another, and waits out a scanner that holds the target for a moment.</summary>
    private static async Task MoveOnceNothingElseHoldsItAsync(string from, string to)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                File.Move(from, to, overwrite: true);
                Harness.Patience.WaitedFor("a rename over a file that another program had open", waited.Elapsed);
                return;
            }
            catch (Exception failure) when (failure is UnauthorizedAccessException or IOException)
            {
                if (waited.Elapsed > TestDefaults.ProcessHang)
                {
                    throw new InvalidOperationException(
                        $"'{to}' could not be replaced by a rename in {TestDefaults.ProcessHang.TotalMinutes:F0} minutes, and this process closed its own handle to it before the first attempt. Something outside this repository is holding it permanently.",
                        failure);
                }

                await Task.Delay(10);
            }
        }
    }

    private static async Task WaitForAllAsync(IEnumerable<string> paths)
    {
        var wanted = paths.ToList();

        if (!await WaitForAsync(() => wanted.TrueForAll(File.Exists), Patience))
        {
            throw new TimeoutException($"{wanted.Count(static path => !File.Exists(path))} of {wanted.Count} probes never reported ready within {Patience}.");
        }
    }
}
