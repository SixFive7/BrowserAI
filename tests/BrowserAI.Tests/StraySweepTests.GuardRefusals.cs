// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The second half of <see cref="ASweepLeavesABrowserAloneWhileALiveSessionHoldsItsDirectory"/>:
/// what it waits out, what it never waits out, and the account it gives of a pass that did
/// not end the probe.
/// </summary>
/// <remarks>
/// A pass decides with one open of <c>browserai.lock</c>. Windows refuses that open while any
/// process holds a handle with write or delete access, or one that does not share read and
/// write, so a program that only passes through the file spares the probe for one pass.
/// </remarks>
internal sealed partial class StraySweepTests
{
    private const string GuardRefusalCategory = "BrowserAI.Tests.SweepGuardRefusal";

    /// <remarks>
    /// The reader is let go from the second half's own call after its second refusal, so the order
    /// does not depend on timing: two passes meet it and the third does not.
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task TheSecondHalfWaitsOutAReaderOnTheLetGoGuardAndRecordsWhoHeldIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-guard-reader");
        using var scope = new JobObjectScope();

        var (session, pid, created) = await HeldThenLetGoAsync(scratch, scope);
        var guard = SessionPath.For(session).LockFile;

        await using var reader = new FileStream(guard, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous);

        var second = await TheSecondHalfAsync(
            pid,
            created,
            session,
            async refusals =>
            {
                if (refusals is not 2)
                {
                    return false;
                }

                await reader.DisposeAsync();
                return true;
            });

        await Assert.That(second.LastPass.Terminated.Select(entry => entry.ProcessId)).Contains(pid).Because(second.Account);
        await Assert.That(second.Refusals.Count).IsGreaterThanOrEqualTo(2).Because(second.Account);
        await Assert.That(second.Refusals[0]).Contains("(this test host)");
        await WaitUntilGoneAsync(pid, created);

        var records = await ProcessLogRecords.SinceItsCreationAsync(Environment.ProcessId, ProcessIdentity.CreationTimeOf(Environment.ProcessId));

        await Assert.That(records).Contains($"waited out the stray sweep's refusal of {guard} in pass 1");
        await Assert.That(records).Contains($"waited out the stray sweep's refusal of {guard} in pass 2");
    }

    /// <remarks>
    /// The probe's <c>hold-file</c> opens the guard for read and write and shares nothing. It runs
    /// the planted image, so a pass counts it as a candidate that no window claims and leaves it
    /// running; the second half ends it after its first refusal.
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task TheSecondHalfWaitsOutAnotherProgramOnTheLetGoGuardAndNamesThatProgram()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-guard-process");
        using var scope = new JobObjectScope();

        var (session, pid, created) = await HeldThenLetGoAsync(scratch, scope);

        var ready = Path.Combine(scratch.Path, "holder.json");
        var holder = await scope.LaunchAsync(
            await PlantedProbe.ExecutablePathAsync(),
            scratch.Path,
            "hold-file",
            SessionPath.For(session).LockFile,
            ready);
        var holderCreated = ProcessIdentity.CreationTimeOf(holder.Id);
        _ = await ProbeReport.ReadAsync(ready, Patience);

        var second = await TheSecondHalfAsync(
            pid,
            created,
            session,
            async refusals =>
            {
                if (refusals is not 1)
                {
                    return false;
                }

                ProcessIdentity.Terminate(holder.Id, holderCreated);
                await WaitUntilGoneAsync(holder.Id, holderCreated);
                return true;
            });

        await Assert.That(second.LastPass.Terminated.Select(entry => entry.ProcessId)).Contains(pid).Because(second.Account);
        await Assert.That(second.Refusals.Count).IsGreaterThanOrEqualTo(1).Because(second.Account);
        await Assert.That(second.Refusals[0]).Contains($"pid {holder.Id.ToString(CultureInfo.InvariantCulture)} ");
        await Assert.That(second.Refusals[0]).DoesNotContain("(this test host)");
        await WaitUntilGoneAsync(pid, created);
    }

    /// <remarks>
    /// Such a handle holds no write access and shares what the sweep's open asks for, so it can
    /// never be what refuses a pass.
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task AReaderSharingReadWriteAndDeleteOnTheLetGoGuardDoesNotHoldUpTheSecondHalf()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-guard-sharing");
        using var scope = new JobObjectScope();

        var (session, pid, created) = await HeldThenLetGoAsync(scratch, scope);

        await using var reader = new FileStream(
            SessionPath.For(session).LockFile,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 1,
            FileOptions.Asynchronous);

        var second = await TheSecondHalfAsync(pid, created, session);

        // The reader is still open here, so it did not refuse the pass that ended the probe. How many passes came before
        // that one is not asked: any program that passes through the file can refuse one.
        await Assert.That(second.LastPass.Terminated.Select(entry => entry.ProcessId)).Contains(pid).Because(second.Account);
        await WaitUntilGoneAsync(pid, created);
    }

    /// <remarks>
    /// Any outcome but the guard's refusal ends the wait at once, and the account says which one
    /// it was: the assertion alone reads the same for both.
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task ASecondHalfWhoseProbeIsGoneStopsAtItsFirstPassAndSaysSo()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-guard-gone");
        using var scope = new JobObjectScope();

        var (session, pid, created) = await HeldThenLetGoAsync(scratch, scope);

        ProcessIdentity.Terminate(pid, created);
        await WaitUntilGoneAsync(pid, created);

        var second = await TheSecondHalfAsync(pid, created, session);
        var id = pid.ToString(CultureInfo.InvariantCulture);

        await Assert.That(second.LastPass.Terminated.Select(entry => entry.ProcessId)).DoesNotContain(pid);
        await Assert.That(second.Passes).IsEqualTo(1).Because(second.Account);
        await Assert.That(second.Refusals).IsEmpty();
        await Assert.That(second.Account).Contains($"pid {id} spared: no");
        await Assert.That(second.Account).Contains($"pid {id} alive after the pass: no");
    }

    /// <remarks>
    /// On a busy PC one pass can take longer than the whole limit. The limit counts from the first refusal, so another
    /// pass follows that one all the same.
    /// </remarks>
    [Test]
    public async Task APassThatTookLongerThanTheWholeLimitIsStillFollowedByAnother()
    {
        var clock = new ManualClock();
        var session = Path.Combine(await ScratchRoot.PathAsync(), "a-session-nobody-made");
        var pid = Environment.ProcessId;
        var spared = new StraySpared(pid, session, SessionLock.GuardOpenInAModeTheSweepCannotShare(SessionPath.For(session)));
        var ended = new StrayTermination(pid, "an image", session);
        var passes = 0;

        var second = await TheSecondHalfAsync(
            pid,
            ProcessIdentity.CreationTimeOf(pid),
            session,
            clock: clock,
            sweep: () =>
            {
                passes++;
                clock.Advance(GuardRefusals.Limit + TimeSpan.FromSeconds(1));

                return Task.FromResult(new StraySweepResult
                {
                    Outcome = StraySweepOutcome.Ran,
                    Elapsed = TimeSpan.Zero,
                    Spared = passes is 1 ? [spared] : [],
                    Terminated = passes is 1 ? [] : [ended],
                });
            });

        await Assert.That(second.Passes).IsEqualTo(2).Because(second.Account);
        await Assert.That(second.LastPass.Terminated).Contains(ended);
        await Assert.That(second.Refusals.Count).IsEqualTo(1);
    }

    /// <summary>Holds the session, sweeps and sees the probe spared, and lets the session go.</summary>
    private static async Task<(string Session, int ProcessId, long Created)> HeldThenLetGoAsync(ScratchDirectory scratch, JobObjectScope scope)
    {
        var session = await NewSessionDirectoryAsync(scratch, "owned");
        var profile = Path.Combine(session, SessionLayout.ProfileFolderName);
        var (pid, created) = await PublishAsync(scope, scratch, profile);

        var held = await SessionLock.TryAcquireAsync(
            SessionPath.For(session),
            new SessionLockRequest { Browser = "chromium", Purpose = "driving a checkout flow" },
            NullLogger.Instance);

        await Assert.That(held.Taken).IsTrue();

        await using (held.Acquired)
        {
            var refused = await SweepAsync();

            await Assert.That(refused.Terminated).IsEmpty();
            await Assert.That(refused.Spared.Single(entry => entry.ProcessId == pid).Why)
                .IsEqualTo(SessionLock.GuardOpenInAModeTheSweepCannotShare(SessionPath.For(session)));
            await Assert.That(ProcessIdentity.IsAlive(pid, created)).IsTrue();
        }

        return (session, pid, created);
    }

    /// <summary>
    /// Passes over the probe until one ends it. A pass is made again only while the one thing
    /// that spared the probe is the guard's sharing violation.
    /// </summary>
    /// <remarks>
    /// Bounded by <see cref="GuardRefusals"/>, whose limit begins when a test has let its own handle go: a pass that
    /// meets that handle says nothing about the wait.
    /// </remarks>
    /// <param name="pid">The probe.</param>
    /// <param name="created">When it started.</param>
    /// <param name="session">The session's folder.</param>
    /// <param name="letsGoAfter">Asked after each refusal, with their number, until it has let the test's own handle go.</param>
    /// <param name="clock">What the limit is counted on, or <see langword="null"/> for the PC's clock.</param>
    /// <param name="sweep">One pass, or <see langword="null"/> for a real one.</param>
    /// <param name="arm">The test, for the process log.</param>
    private static async Task<SecondHalf> TheSecondHalfAsync(
        int pid,
        long created,
        string session,
        Func<int, Task<bool>>? letsGoAfter = null,
        TimeProvider? clock = null,
        Func<Task<StraySweepResult>>? sweep = null,
        [CallerMemberName] string arm = "")
    {
        if (letsGoAfter is not null || sweep is not null)
        {
            // The refusals are the test's own, and say nothing about the PC.
            _ = Harness.Patience.KeepApart();
        }

        var location = SessionPath.For(session);
        var refusedTheGuard = SessionLock.GuardOpenInAModeTheSweepCannotShare(location);
        var refusals = new List<string>();
        var waitedOut = new GuardRefusals(clock);
        var passes = 0;
        var itsOwnHandleIsThere = letsGoAfter is not null;

        while (true)
        {
            var pass = await (sweep?.Invoke() ?? SweepAsync());
            passes++;

            if (pass.Terminated.Any(entry => entry.ProcessId == pid))
            {
                return new SecondHalf(pass, passes, refusals, "the pass ended it");
            }

            var (account, holders) = WhatThePassDidAbout(pass, pid, created, session);

            if (pass.Spared.Where(entry => entry.ProcessId == pid).Select(entry => entry.Why).ToList() is not [var why]
                || !string.Equals(why, refusedTheGuard, StringComparison.Ordinal))
            {
                return new SecondHalf(pass, passes, refusals, account);
            }

            refusals.Add(account);

            // A pass that a test made up has no place in the log of this PC.
            if (sweep is null)
            {
                AnnounceTheRefusal(location.LockFile, passes, arm, pid, why, holders);
            }

            if (itsOwnHandleIsThere && await letsGoAfter!(refusals.Count))
            {
                itsOwnHandleIsThere = false;
                waitedOut = new GuardRefusals(clock);
            }

            if (!await waitedOut.AnotherPassAsync() && !itsOwnHandleIsThere)
            {
                return new SecondHalf(pass, passes, refusals, $"{account}{Environment.NewLine}{waitedOut.Account}");
            }
        }
    }

    /// <summary>Counts the passes that a session's lock file spared the probe in, and says whether another one follows.</summary>
    /// <remarks>
    /// <para>
    /// Any program that passes through the file refuses one pass, and a virus scanner on a busy PC refuses more. So the
    /// limit is the one that finds a hang. It counts from the first refusal, because a pass can wait long for the
    /// machine-wide gate, and one that took longer than the whole limit is followed by another all the same.
    /// </para>
    /// <para>
    /// The pause doubles after every refusal and has no ceiling. A handle that never lets go then meets at most
    /// seventeen passes, and not thousands. Each refusal is a line in the test's output, so a pass that had to be made
    /// again is seen in a green run too.
    /// </para>
    /// </remarks>
    /// <param name="clock">What the limit is counted on, or <see langword="null"/> for the PC's clock.</param>
    private sealed class GuardRefusals(TimeProvider? clock = null)
    {
        private readonly TimeProvider _clock = clock ?? TimeProvider.System;
        private long? _first;
        private int _count;
        private int _pause = SessionTimes.RenameRetryFirstDelayMilliseconds;

        /// <summary>How long a refusal may go on after the first one.</summary>
        public static TimeSpan Limit => TestDefaults.InProcessHang;

        /// <summary>What was waited out, as a sentence for a failure.</summary>
        public string Account => _first is { } first
            ? $"The session's lock file was open elsewhere in {_count.ToString(CultureInfo.InvariantCulture)} passes, the last one {_clock.GetElapsedTime(first).TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s after the first."
            : "No pass met the session's lock file open elsewhere.";

        /// <summary>Counts one refusal and pauses. It says no when the refusal has gone on for the whole limit.</summary>
        public async Task<bool> AnotherPassAsync()
        {
            _first ??= _clock.GetTimestamp();
            _count++;

            await OutputLine.SayAsync(Account);

            if (_clock.GetElapsedTime(_first.Value) >= Limit)
            {
                return false;
            }

            Harness.Patience.AskedAgain("a sweep, because a session's lock file was open elsewhere", "one pass");
            await Task.Delay(_pause);
            _pause *= 2;
            return true;
        }
    }

    /// <summary>
    /// What a pass that did not end the probe did about it: its census, every line it holds about
    /// the probe, and the guard as it is now.
    /// </summary>
    private static (string Account, string Holders) WhatThePassDidAbout(StraySweepResult pass, int pid, long created, string session)
    {
        var lockFile = SessionPath.For(session).LockFile;

        // First, because a handle that refused the pass may be gone a moment later.
        var guard = LockFile.Probe(lockFile);
        var holders = HoldersOf(lockFile);
        var spared = pass.Spared.Where(entry => entry.ProcessId == pid).Select(entry => entry.Why).ToList();
        var id = pid.ToString(CultureInfo.InvariantCulture);

        var account = string.Join(
            Environment.NewLine,
            string.Empty,
            $"the pass: {pass.Summary}",
            $"pid {id} spared: {(spared.Count is 0 ? "no" : string.Join(" | ", spared))}",
            $"pid {id} unattributable: {(pass.Unattributable.Any(entry => entry.ProcessId == pid) ? "yes" : "no")}",
            $"pid {id} alive after the pass: {(ProcessIdentity.IsAlive(pid, created) ? "yes" : "no")}",
            $"{SessionLayout.LockFileName} after the pass: {guard.State}{(guard.Why is { } why ? $", {why}" : string.Empty)}",
            $"{SessionLayout.LockFileName} held after the pass by: {holders}");

        return (account, holders);
    }

    private static string HoldersOf(string file)
    {
        try
        {
            var holders = RestartManager.HoldersOf(file);

            return holders.Count is 0
                ? "no process the Restart Manager can name"
                : string.Join(
                    ", ",
                    holders.Select(holder =>
                        $"pid {holder.ProcessId.ToString(CultureInfo.InvariantCulture)} '{holder.Description}'"
                        + (holder.ProcessId == Environment.ProcessId ? " (this test host)" : string.Empty)));
        }
        catch (Win32Exception failure)
        {
            return $"unknown, the Restart Manager refused the question: {failure.Message}";
        }
    }

    /// <summary>Puts one waited-out refusal in the machine's process log. It never fails the test.</summary>
    private static void AnnounceTheRefusal(string guard, int pass, string arm, int pid, string why, string holders)
    {
        try
        {
            using var log = ProcessLog.Create(BrowserAiPaths.Real, LogLevel.Information);

            GuardRefusalAnnouncement.WaitedOut(log.Factory.CreateLogger(GuardRefusalCategory), guard, pass, arm, pid, why, holders);
        }
#pragma warning disable CA1031 // An announcement never becomes the outage.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>What <see cref="TheSecondHalfAsync"/> found.</summary>
    /// <param name="LastPass">The last pass made.</param>
    /// <param name="Passes">How many passes were made.</param>
    /// <param name="Refusals">The account of each pass that was refused the guard and waited out.</param>
    /// <param name="Account">The account of the last pass, or a short sentence when it ended the probe.</param>
    private sealed record SecondHalf(StraySweepResult LastPass, int Passes, IReadOnlyList<string> Refusals, string Account);
}

/// <summary>The record the second half writes about a refusal it waited out.</summary>
/// <remarks>
/// A warning, because a refusal of a guard that no session holds means that somebody else had
/// the file open, and the log says who.
/// </remarks>
internal static partial class GuardRefusalAnnouncement
{
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "The test harness waited out the stray sweep's refusal of {Guard} in pass {Pass} of {Arm}: the pass spared pid {Probe} because {Why}, and the Restart Manager named {Holders} as holding the file.")]
    public static partial void WaitedOut(ILogger logger, string guard, int pass, string arm, int probe, string why, string holders);
}
