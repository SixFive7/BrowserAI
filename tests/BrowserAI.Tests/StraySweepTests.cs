// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The stray sweep, and one test per row of the race table below.
/// </summary>
/// <remarks>
/// <para>
/// <b>The table is the specification, and it lives here because every row of it
/// is a test in this file.</b> It was written for a design in which
/// <b>~100 concurrent BrowserAI processes</b> is a normal working day -- eight
/// editor windows with a dozen agent sessions each -- so a sweep that is merely
/// <i>correct</i> for one process is wrong: 96 processes sweeping at startup is a
/// thundering herd, and 96 racing to kill the same stray is a correctness problem
/// and not a performance one. The first three rows are the ones that lose data
/// or kill the wrong process.
/// </para>
/// <list type="table">
///   <item>
///     <term>R1 -- the sweep kills a browser a live session just launched</term>
///     <description>The sweep may only kill a browser whose directory lock it can itself acquire. If <c>browserai.lock</c> cannot be opened for write, someone owns the directory: skip, unconditionally. The lock is held for the whole kill -- and by <see cref="SessionLock.TryHoldUnownedAsync"/>, never <c>TryAcquire</c>, which would overwrite the crashed session's own record</description>
///   </item>
///   <item>
///     <term>R2 -- PID reuse between detection and kill</term>
///     <description>Capture <c>(pid, creationFileTime)</c> at detection and hold an <c>OpenProcess</c> handle from that moment: Windows will not recycle a PID while a handle is open. Re-verify the creation time immediately before <c>TerminateProcess</c> regardless</description>
///   </item>
///   <item>
///     <term>R3 -- <c>AbandonedMutexException</c></term>
///     <description>A sweeper that dies holding the mutex makes every later acquire throw. The mutex <b>is</b> acquired when that exception is thrown: catch it, treat it as acquired, proceed. Unhandled, one crash disables sweeping permanently and nothing reports it</description>
///   </item>
///   <item>
///     <term>R4 -- two sweepers use different mutexes</term>
///     <description>One name, one place in code, <c>Global\</c> prefixed. A <c>Local\</c> prefix would silently give per-logon mutexes and let two sweeps run</description>
///   </item>
///   <item>
///     <term>R5 -- session-0 blindness</term>
///     <description><c>FindWindowExW(HWND_MESSAGE, ...)</c> is scoped to a window station and desktop, so a sweeper outside the interactive session sees no message windows at all -- it would sweep, find nothing, and report success forever. BrowserAI is a stdio child of an interactive client, so it is in the right session by construction, and this test is what stops that being an assumption</description>
///   </item>
///   <item>
///     <term>R6 -- the store is enumerated while an <c>init</c> adds an entry</term>
///     <description>Benign: a missed entry is a live session, which the sweep would skip anyway, and it is present next pass</description>
///   </item>
///   <item>
///     <term>R7 -- the sweep deletes a pointer for a directory an <c>init</c> is creating</term>
///     <description>Not prevented, <b>absorbed</b>. Pointers are re-asserted idempotently on every <c>init</c> and <c>resume</c>, so a wrongly-deleted one costs a cycle of invisibility. Locking the store to close this would put a machine-wide lock on the hot path of every session start, which is a worse trade at 96 processes. Deletion additionally re-checks absence immediately before acting</description>
///   </item>
///   <item>
///     <term>R8 -- two sweeps in different terminal-server sessions</term>
///     <description>Correct and intended: message windows are per-session, so each session must sweep its own. The <c>Global\</c> mutex serialises them, which costs a little parallelism and prevents nothing valid</description>
///   </item>
///   <item>
///     <term>R9 -- a sweep runs longer than the next one that starts</term>
///     <description>Try-acquire-and-skip at zero timeout means the later one simply does nothing. No pile-up is possible, and a skipped sweep is not a missed sweep: whoever holds the mutex is scanning the same store</description>
///   </item>
///   <item>
///     <term>R10 -- killing a stray mid-write corrupts its profile</term>
///     <description>Accepted. The profile has no owner by definition (R1), and Chromium is built to survive <c>taskkill</c>, which is what upstream itself does</description>
///   </item>
///   <item>
///     <term>R11 -- an exception in the sweep kills the process</term>
///     <description>Catch-all at the thread boundary. A sweep failure is a log line, never a crash and never a protocol error: a BrowserAI that cannot sweep is degraded, one that will not start is broken</description>
///   </item>
///   <item>
///     <term>R12 -- the sweep writes to <c>stdout</c></term>
///     <description>Forbidden process-wide already; the sweep is inside that rule, not an exception to it</description>
///   </item>
/// </list>
/// <para>
/// Each test below names its row. R8's second half -- two sweeps in two different
/// <i>logon sessions</i> -- is the one property that cannot be produced from a
/// single logon; what is asserted there is the mechanism that makes it correct
/// (a <c>Global\</c> name, and two processes serialising on it), with the
/// untested half named and not implied.
/// </para>
/// <para>
/// <b>The candidate is a planted copy of the probe, not a browser, and that is a
/// stronger test, not a weaker one.</b> Detection matches on <i>full
/// image path</i>, so a test that declares the planted copy as "a browser
/// BrowserAI provisioned" exercises the identical code path a real Chromium
/// takes -- while making it impossible for a run of this suite to terminate
/// anything a developer or another test owns. The one arm that uses a real
/// browser is the session-0 blindness guard, and it deliberately only
/// <i>finds</i>.
/// </para>
/// <para>
/// <b>These run one at a time.</b> They share one planted image and they take
/// the real machine-wide sweep mutex; two of them at once would be two sweeps
/// racing for the same candidates, which is the product's problem to solve and
/// not the suite's to reproduce accidentally.
/// </para>
/// <para>
/// ⚠️ <b>Re-justified 2026-08-17, when the suite went to unbounded parallelism
/// and every <c>[NotInParallel]</c> in it had to state a mechanism.</b> This one
/// is genuine exclusivity and not flakiness avoidance, and it is the
/// product's own design that makes it so: <c>Global\BrowserAI-Sweep</c> is a
/// machine-wide mutex, R4 and R9 in the table above are <i>about</i> it, and a
/// second sweeper is by construction either serialised behind the first or
/// skipped entirely -- so a second sweep test would be asserting on a pass that
/// either did not run or ran against candidates the first had already killed.
/// The key holds exactly the tests that <b>run a sweep</b>: these, plus
/// <c>ErrorCatalogueTests</c>' unattributable-stray row and
/// <c>FirefoxTests</c>' attribution arm, which sweeps at both ends.
/// </para>
/// <para>
/// <b>What left the key on the same day, and why.</b>
/// Two Firefox tests were in it -- one that only <i>observed</i> the machine and
/// one that merely started a browser -- and neither swept anything. They were
/// there because the observation was machine-wide; scoping it to a direct child
/// of the test host removed the need. The cost of not noticing was the whole
/// suite's critical path: the chain spanned <b>20.4 s of a 20.6 s run</b>, and
/// <b>13.05 s</b> of it was the containment test that had no business being
/// here.
/// </para>
/// </remarks>
internal sealed partial class StraySweepTests
{
    private const string SweepGroup = "stray-sweep";

    private static readonly TimeSpan Patience = TestDefaults.ProcessHang;

    /// <summary>
    /// R1, the positive half, and R10.
    /// </summary>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task ASweepEndsABrowserNoSessionHoldsAndLeavesItsProfileExactlyAsItWas()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-kill");
        using var scope = new JobObjectScope();

        var session = await NewSessionDirectoryAsync(scratch, "abandoned");
        var profile = Path.Combine(session, SessionLayout.ProfileFolderName);
        var lockFile = Path.Combine(session, SessionLayout.LockFileName);
        var before = await File.ReadAllBytesAsync(lockFile);

        var (pid, created) = await PublishAsync(scope, scratch, profile);
        var result = await SweepAsync();

        await Assert.That(result.Terminated.Select(entry => entry.ProcessId)).Contains(pid);
        await Assert.That(result.Terminated.Single(entry => entry.ProcessId == pid).Directory).IsEqualTo(session);
        await WaitUntilGoneAsync(pid, created);

        // R10, and it is the whole content of that row: the profile is left
        // exactly as it was found. Nothing repairs it, nothing deletes it, and
        // the record that says what the session was for survives the janitor.
        await Assert.That(await File.ReadAllBytesAsync(lockFile)).IsEquivalentTo(before);
        await Assert.That(Directory.Exists(profile)).IsTrue();
    }

    /// <summary>
    /// R1, the half that matters: a live session's browser is never touched.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The second half waits out the guard's sharing violation, and nothing
    /// else, since 2026-11-18</b>, the maintainer's 207, in his words verbatim:
    /// <i>"207 rec"</i>. The arm went red once, on 2026-11-17 at 19:19:57Z, at the
    /// assertion below as it stood, a single second pass. That pass decides with one
    /// open of <c>browserai.lock</c>, and any other program holding the file in a mode
    /// the open cannot share makes it spare the probe; the plants of 2026-11-18 did
    /// exactly that, and which branch of the pass fired on 2026-11-17 was never
    /// established.
    /// See <see cref="TheSecondHalfAsync"/>, and <c>StraySweepTests.GuardRefusals.cs</c>
    /// for the arms that hold the wait and the account it gives.
    /// <i>Corrected 2026-11-18 (previously the first half asserted the reason
    /// contained "held by a live session"): that reason claimed what the kernel does
    /// not say.</i>
    /// </para>
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task ASweepLeavesABrowserAloneWhileALiveSessionHoldsItsDirectory()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-owned");
        using var scope = new JobObjectScope();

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
            var why = refused.Spared.Single(entry => entry.ProcessId == pid).Why;

            await Assert.That(refused.Terminated).IsEmpty();
            await Assert.That(why).IsEqualTo(SessionLock.GuardOpenInAModeTheSweepCannotShare(SessionPath.For(session)));

            // The words, and not only the member: the reason says what the kernel
            // said and both handles that can say it, and claims no live session.
            await Assert.That(why).Contains("is open in a mode the sweep cannot share");
            await Assert.That(why).Contains("or another program has the file open");
            await Assert.That(why).DoesNotContain("live session");
            await Assert.That(ProcessIdentity.IsAlive(pid, created)).IsTrue();
        }

        // AND THE SAME SWEEP ENDS IT ONCE NOTHING HOLDS THE DIRECTORY. Without
        // this half, a sweep that never terminated anything at all would pass
        // the assertions above.
        var second = await TheSecondHalfAsync(pid, created, session);

        await Assert.That(second.LastPass.Terminated.Select(entry => entry.ProcessId)).Contains(pid).Because(second.Account);
        await WaitUntilGoneAsync(pid, created);
    }

    /// <summary>
    /// A pass that ends a browser holds that session's directory until the browser is gone,
    /// and not until it has been told to end.
    /// </summary>
    /// <remarks>
    /// A process told to end is not gone until its disk requests are done and can have its
    /// files open until then, so a session resumed in between could meet the browser in its
    /// profile. The stand-in for the browser is held at its end by a debugger
    /// (<see cref="HeldAtItsEnd"/>). Watched red against the pass that let go at once.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task ASweepLetsADirectoryGoOnceTheBrowserItEndedIsGone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-ending");
        using var scope = new JobObjectScope();

        var session = await NewSessionDirectoryAsync(scratch, "ending");
        var (pid, _) = await PublishAsync(scope, scratch, Path.Combine(session, SessionLayout.ProfileFolderName));
        using var held = await HeldAtItsEnd.AttachAsync(pid, scratch.Path);

        var ending = held.IsEndingAsync();
        var pass = SweepAsync();

        // A pass spares it when something else has the lock file open for an instant.
        while (await Task.WhenAny(pass, ending) == pass && (await pass).Terminated.Count is 0)
        {
            pass = SweepAsync();
        }

        await ending;

        var letGo = held.LetGoInAMomentAsync();
        var swept = await pass;
        var gone = await held.IsGoneAsync();
        await letGo;

        await Assert.That(swept.Terminated.Select(entry => entry.ProcessId)).Contains(pid);
        await Assert.That(gone).IsTrue().Because("the pass lets the directory go as it returns, and a resume may take it at once");
    }

    /// <summary>R2, the first half: the pid is pinned by a handle held from detection.</summary>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task ACandidatesPidCannotBeRecycledBecauseTheScanNeverLetGoOfItsHandle()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-pid-pin");
        using var scope = new JobObjectScope();

        var (pid, created) = await PublishAsync(scope, scratch, Path.Combine(scratch.Path, "no-session"));

        using var scan = BrowserProcesses.ScanFor([await PlantedProbe.ExecutablePathAsync()]);
        var candidate = scan.Candidates.Single(entry => entry.ProcessId == pid);

        await Assert.That(candidate.CreatedFileTime).IsEqualTo(created);
        await Assert.That(candidate.IsStillTheProcessThatWasFound()).IsTrue();

        // Killed from outside, the way a session limit or Task Manager would.
        ProcessIdentity.Terminate(pid, created);
        await WaitUntilGoneAsync(pid, created);

        // The process object outlives the process because the scan is still
        // holding a handle to it, so the pid cannot have become a stranger
        // between detection and the decision. That is the whole of R2's first
        // half, and it is why the scan opens the handle at the moment it
        // matches and not when it comes to act.
        await Assert.That(candidate.IsStillTheProcessThatWasFound()).IsTrue();
    }

    /// <summary>R2, the second half: the identity is re-checked at the last instant.</summary>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task TerminationIsRefusedWhenTheRecordedCreationTimeNoLongerMatches()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-pid-reuse");
        using var scope = new JobObjectScope();

        var (pid, created) = await PublishAsync(scope, scratch, Path.Combine(scratch.Path, "no-session"));

        // A candidate carrying the right pid and the WRONG creation time, which
        // is exactly the shape a recycled pid produces: the number still opens,
        // and it names somebody else.
        using var owner = Process.GetProcessById(pid);
        using var stale = new StrayCandidate(pid, created + 1, await PlantedProbe.ExecutablePathAsync(), owner.SafeHandle);

        await Assert.That(stale.IsStillTheProcessThatWasFound()).IsFalse();
        await Assert.That(stale.TryTerminate(out var refusal)).IsFalse();
        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!).Contains(pid.ToString(System.Globalization.CultureInfo.InvariantCulture));

        // And the process it would have killed is still running.
        await Assert.That(ProcessIdentity.IsAlive(pid, created)).IsTrue();
    }

    /// <summary>R3, on the sweep mutex and not on the per-directory gate.</summary>
    /// <remarks>
    /// ⚠️ <b>The order is the test.</b> An abandoned mutex is only observable by
    /// a process that already held a handle when the holder died: open the name
    /// <i>after</i> the kill and the kernel object was already destroyed, so the
    /// acquire is ordinary and the test passes for a build that never handles
    /// the exception at all. The <c>keepAlive</c> handle below is what makes
    /// this measure anything.
    /// <para>
    /// ⚠️ <b>THE MUTEX IS THIS ARM'S OWN, since 2026-12-27.</b> <i>Previously it was
    /// <see cref="LockScopes.Sweep"/>, which every BrowserAI on the machine takes.</i> An
    /// abandonment is reported to the first process that takes the mutex and to no other, so
    /// a background another arm had started could take it before the pass below did, and the
    /// arm then read an ordinary acquire: red in the PowerShell half of the run at
    /// <c>9a34109a</c>, where the process log has pid 71312 finding the mutex abandoned. The
    /// other order is the red of 2026-10-04, a stranger that died holding it between this
    /// arm's two passes. The pass a stranger makes is made here, on the product's name, right
    /// where it came between.
    /// </para>
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task AnAbandonedSweepMutexIsAcquiredAndThePassProceedsAnyway()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-abandoned");

        var gate = $@"Global\BrowserAI-Test-{Guid.NewGuid():N}";
        var sweep = new StraySweep([await PlantedProbe.ExecutablePathAsync()], index: null, NullLogger.Instance);

        // Opened BEFORE the holder dies, and never acquired. Without it the
        // object would be destroyed with the probe and the next Create would
        // make a fresh, unabandoned one.
        using var keepAlive = MachineMutex.Create(gate);

        var ready = Path.Combine(scratch.Path, "held.json");
        int holder;
        long holderCreated;

        using (var scope = new JobObjectScope())
        {
            _ = await scope.LaunchAsync(ProbeExecutable, scratch.Path, "session-hold-named", gate, ready);

            var report = await ProbeReport.ReadAsync(ready, Patience);

            await Assert.That((string?)report["acquisition"]).IsNotEqualTo(nameof(MutexAcquisition.NotAcquired));
            holder = (int)report["pid"]!;
            holderCreated = ProcessIdentity.CreationTimeOf(holder);

            // While it holds, a sweep of ours skips -- which is R9's mechanism
            // and, here, the proof that the probe really has the object.
            await Assert.That((await sweep.RunAsync(LockScopes.NeverWaits, gate)).Outcome).IsEqualTo(StraySweepOutcome.Skipped);

            ProcessIdentity.Terminate(holder, holderCreated);
        }

        await WaitUntilGoneAsync(holder, holderCreated);

        // A stranger's pass, on the product's own name, which leaves this arm's mutex alone.
        await Assert.That((await SweepAsync()).Outcome).IsEqualTo(StraySweepOutcome.Ran);

        // Waiting for nothing, because nothing else can hold this mutex. (Corrected
        // 2026-12-27, previously a waiting pass, because a stranger's BrowserAI could hold
        // the product's gate for a moment and turn this into Skipped.)
        var afterwards = await sweep.RunAsync(LockScopes.NeverWaits, gate);

        await Assert.That(afterwards.GateWasAbandoned).IsTrue();
        await Assert.That(afterwards.Outcome).IsEqualTo(StraySweepOutcome.Ran);

        // Consumed: the very next pass is ordinary. Unhandled, the exception
        // would disable sweeping permanently after the first crash and nothing
        // would report it.
        var next = await sweep.RunAsync(LockScopes.NeverWaits, gate);

        await Assert.That(next.GateWasAbandoned).IsFalse();
        await Assert.That(next.Outcome).IsEqualTo(StraySweepOutcome.Ran);
    }

    /// <summary>
    /// R4: two sweepers cannot name two mutexes.
    /// </summary>
    /// <remarks>
    /// <b>Corrected 2026-08-16 (previously
    /// <c>TheSweepMutexIsNamedOnceInTheProductAndTheTaskRunsThatSameProduct</c>,
    /// which also asserted on the logon task's generated XML).</b>
    /// [The logon task is dropped](../../internals/kb/windows/detection.md#the-logon-sweep-task),
    /// so the second sweeper is no longer a task -- it is
    /// <c>BrowserAI.exe --sweep</c>, the measurement entry point
    /// [row 78](../../internals/kb/re-verification.md) names. The half that
    /// mattered is unchanged and is the half kept: the name is <c>Global\</c>
    /// prefixed and is spelled in exactly one product file, because a second
    /// spelling is how two sweepers come to serialise against nothing while both
    /// report success.
    /// </remarks>
    /// <summary>
    /// The sweep reclaims live-instance markers whose holders are gone, and
    /// <b>leaves a held one exactly where it is</b>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-08-20. Reclaim used to happen only inside the updater's
    /// "am I alone?" path</b> -- which runs after an update has been found
    /// <b>and</b> downloaded, and had therefore never once run on the machine
    /// this product is developed on: 755 unheld markers in two days. It rides
    /// this pass because this pass already has the three properties a reclaim
    /// needs -- machine-wide, mutex-serialised, and instantly skipped when a peer
    /// holds the gate -- instead of getting a second discipline of its own.
    /// </para>
    /// <para>
    /// <b>The held marker is the control</b>, and it is what separates <i>the
    /// sweep reclaimed the right file</i> from <i>the sweep deleted whatever it
    /// found</i>. Reclaiming a live instance's marker would make that instance
    /// invisible to every later census and therefore killable by an apply, so
    /// the negative is proved, not argued.
    /// </para>
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task TheSweepReclaimsStaleLiveMarkersAndLeavesAHeldOneAlone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-live-markers");
        var paths = new LocalAppDataPaths(scratch.Path);

        _ = Directory.CreateDirectory(LiveInstances.DirectoryUnder(paths.RootAppDir));

        var stale = Path.Combine(LiveInstances.DirectoryUnder(paths.RootAppDir), "4242-nobody-is-there.live");
        var held = Path.Combine(LiveInstances.DirectoryUnder(paths.RootAppDir), "1234-held-by-a-peer.live");

        await File.WriteAllTextAsync(stale, string.Empty);

        // The product's own open, so what is asserted is the kernel's sharing
        // rule and not a convention this test invented.
        var peer = new FileStream(held, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous);

        try
        {
            var result = await new StraySweep([], index: null, NullLogger.Instance, profileLockImages: null, paths.RootAppDir).RunAsync(GatePatience);

            await Assert.That(result.Outcome).IsEqualTo(StraySweepOutcome.Ran);
            await Assert.That(result.LiveMarkers).IsNotNull();
            await Assert.That(result.LiveMarkers!.Outcome).IsEqualTo(LiveMarkerReclaimOutcome.Ran);
            await Assert.That(result.LiveMarkers.Reclaimed).IsEqualTo(1);
            await Assert.That(result.LiveMarkers.Held).IsEqualTo(1);

            await Assert.That(File.Exists(stale)).IsFalse();
            await Assert.That(File.Exists(held)).IsTrue();

            // And the pass says so on the one line it logs, because a count that
            // never reaches the log is a count nobody can act on.
            await Assert.That(result.Summary).Contains("liveMarkers=[outcome=Ran reclaimed=1 held=1");
        }
        finally
        {
            await peer.DisposeAsync();
        }

        // The other half of the control: nothing about that marker made it
        // un-reclaimable except the handle.
        var second = await new StraySweep([], index: null, NullLogger.Instance, profileLockImages: null, paths.RootAppDir).RunAsync(GatePatience);

        await Assert.That(second.LiveMarkers!.Reclaimed).IsEqualTo(1);
        await Assert.That(File.Exists(held)).IsFalse();
    }

    /// <summary>
    /// A sweep built without an <see cref="IAppPaths"/> reclaims nothing and says
    /// so, instead of reporting a pass that did not happen.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see langword="null"/> and not a zeroed result: <i>this sweep had no
    /// marker directory to be told about</i> is a different fact from <i>it
    /// looked and found nothing</i>, and a caller reading the summary line has to
    /// be able to tell them apart.
    /// </para>
    /// <para>
    /// ⚠️ <b>This is the arm that found the gate race, on 2026-08-26.</b> It
    /// reported <c>Skipped</c> where it requires <c>Ran</c> once in five full
    /// runs -- not a skipped <i>test</i>, which is what the outcome's name reads
    /// like in a failure message, but the product's own
    /// <see cref="StraySweepOutcome.Skipped"/> arriving as the actual value of a
    /// failed assertion. <c>[NotInParallel]</c> holds these arms apart from each
    /// other and from nothing else, and the peer that took the gate was a real
    /// BrowserAI another test had just started. It waits for the gate now; see
    /// <see cref="SweepAsync"/>.
    /// </para>
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task ASweepWithNoAppPathsReportsNoMarkerPassAtAll()
    {
        var result = await new StraySweep([], index: null, NullLogger.Instance).RunAsync(GatePatience);

        await Assert.That(result.Outcome).IsEqualTo(StraySweepOutcome.Ran);
        await Assert.That(result.LiveMarkers).IsNull();
        await Assert.That(result.Summary).Contains("liveMarkers=[-]");
    }

    /// <summary>
    /// A pass that had the gate removes what older BrowserAI versions left in
    /// Playwright's server registry, even when it ended nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Corrected 2026-12-21 (previously
    /// <c>APassThatHadTheGateStartsTheRegistryReapEvenWhenItEndedNothing</c>, which held
    /// that the pass started Playwright's own reaper, P5 a of 2026-10-03).</b>
    /// <c>@playwright/mcp</c> 0.0.88 writes no descriptor for a browser BrowserAI starts,
    /// so the reaper went, and the pass removes in its place the files older versions
    /// left. <see cref="ServerRegistryResidueTests"/> holds which files those are; this
    /// arm holds that the pass makes the removal, in a registry planted in scratch.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task APassThatHadTheGateRemovesWhatOlderVersionsLeftInPlaywrightsRegistry()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-registry-residue");

        var registry = Path.Combine(scratch.Path, "b");
        _ = Directory.CreateDirectory(registry);

        var gone = await ServerRegistryResidueTests.PlantAsync(
            registry,
            ServerRegistryResidue.ClientName,
            ServerRegistryResidueTests.PayloadLibrary(scratch.Path),
            ServerRegistryResidueTests.PipeNobodyServes());

        var residue = new ServerRegistryResidue(registry, NullLogger.Instance);

        var result = await new StraySweep([], index: null, NullLogger.Instance, residue: residue).RunAsync(GatePatience);

        await Assert.That(result.Outcome).IsEqualTo(StraySweepOutcome.Ran);
        await Assert.That(result.Terminated.Count).IsEqualTo(0);
        await Assert.That(File.Exists(gone)).IsFalse();
    }

    [Test]
    public async Task TheSweepMutexIsNamedOnceInTheProductAndEveryEntryPointReachesThatName()
    {
        await Assert.That(LockScopes.Sweep).StartsWith(LockScopes.GlobalPrefix);

        var naming = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            if ((await File.ReadAllTextAsync(file.FullName)).Contains("BrowserAI-Sweep", StringComparison.Ordinal))
            {
                naming.Add(file.Name);
            }
        }

        naming.Sort(StringComparer.Ordinal);

        await Assert.That(string.Join(", ", naming)).IsEqualTo("LockScopes.cs");

        // Neither entry point carries a name of its own: the background thread
        // and the --sweep pass both build the same StraySweep, which takes the
        // one name above. Asserted on the source and not by running two
        // processes, because what could drift is a second spelling and that is
        // what the check above already forbids -- this half only proves the two
        // entry points are the same code.
        //
        // Two files of one class since 2026-10-08 (previously Program.cs alone):
        // the resident background's sweep is in Program.Background.cs (S a), and
        // the --sweep pass stayed in Program.cs.
        var program = string.Concat(
            await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "Program.cs")),
            await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "Program.Background.cs")));

        // Re-pointed 2026-10-11 (previously "CreateSweep\(paths, "), when the maintainer's
        // decision 54 made the sweep's construction asynchronous.
        await Assert.That(program).DoesNotContain("BrowserAI-Sweep");
        await Assert.That(Regex.Count(program, @"CreateSweepAsync\(paths, ", RegexOptions.None, TimeSpan.FromSeconds(5))).IsEqualTo(2);
    }

    /// <summary>
    /// R9's other half: <b>the product never queues on the sweep gate</b>, and
    /// the suite's waiting passes cannot become one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><c>Run</c> has a second overload since 2026-08-26 and it exists for
    /// this suite</b>, because an arm that needs its own pass to have <i>run</i>
    /// was losing the gate to a real BrowserAI another test had started -- once in
    /// five full runs. Waiting is the correct serialisation there: the kernel
    /// hands the mutex over in the order it was asked for.
    /// </para>
    /// <para>
    /// ⚠️ <b>In the product it would be the thundering herd R9 exists to
    /// prevent.</b> This design's working day is ~100 concurrent BrowserAIs;
    /// each one sweeps at startup, and each one waiting for the gate would
    /// queue ninety-nine passes to do work the first one already did. So the
    /// seam is scanned, not trusted: in <c>src\</c>, a pass may be handed
    /// <c>LockScopes.NeverWaits</c> and nothing else.
    /// </para>
    /// <para>
    /// <b>What it cannot see:</b> a call whose expression does not mention the
    /// sweep and does not live in its own file -- a local variable named
    /// something else, handed across a method boundary. That is the same limit
    /// every tree-as-text rule here has, and the two real call sites both have
    /// the shape it reads. An argument carrying parentheses of its own is
    /// reported <i>clipped</i> at the first one, which is enough to name the
    /// offender: the rule turns on the argument not being one of the two
    /// permitted spellings, never on what the text says.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task OnlyTheSuiteEverWaitsForTheSweepGate()
    {
        var offenders = new List<string>();
        var passes = 0;

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            foreach (var line in (await RepositoryLayout.ReadCodeAsync(file)).Split('\n'))
            {
                foreach (var argument in SweepPassArguments(line, file.Name))
                {
                    passes++;

                    if (argument is not ("" or "LockScopes.NeverWaits"))
                    {
                        offenders.Add(
                            $"{file.Name}: a sweep pass is started with '{argument}' -- the product may not wait for"
                            + " the machine-wide gate, because ~100 peers queueing to redo one pass is the herd R9 removes");
                    }
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();

        // Both directions, off lines shaped like the two real ones. Joined with
        // a marker so an empty argument list reads as one entry and not as
        // no entries at all -- which is the whole distinction being asserted.
        static string arguments(string line, string file) =>
            string.Join(" · ", SweepPassArguments(line, file).Select(argument => $"[{argument}]"));

        await Assert.That(arguments("            _ = await (await CreateSweepAsync(paths, installRoot, factory).ConfigureAwait(false)).RunAsync().ConfigureAwait(false);", "Program.cs")).IsEqualTo("[]");
        await Assert.That(arguments("                _ = await (await create().ConfigureAwait(false)).RunAsync().ConfigureAwait(false);", "StraySweep.cs")).IsEqualTo("[]");
        await Assert.That(arguments("            _ = await (await CreateSweepAsync(paths, installRoot, factory).ConfigureAwait(false)).RunAsync(LockScopes.PerDirectoryGate).ConfigureAwait(false);", "Program.cs"))
            .IsEqualTo("[LockScopes.PerDirectoryGate]");

        // The declaration is not a call, so the parameter is not an argument --
        // and the one deliberate argument on the same line still is.
        await Assert.That(arguments("    public async Task<StraySweepResult> RunAsync(TimeSpan gatePatience)", "StraySweep.cs")).IsEmpty();
        await Assert.That(arguments("    public Task<StraySweepResult> RunAsync() => RunAsync(LockScopes.NeverWaits);", "StraySweep.cs"))
            .IsEqualTo("[LockScopes.NeverWaits]");

        // And the task that starts the background's pass is not a pass: the shape
        // this scan read as one on 2026-10-11, the day it was re-pointed (previously it
        // read Run( and not RunAsync(), and the real passes went unread).
        await Assert.That(arguments("        _ = Task.Run(async () =>", "StraySweep.cs")).IsEmpty();

        // And a line with no sweep on it is none of this rule's business, which
        // is what keeps VelopackApp.Build().Run(args) out of it.
        await Assert.That(arguments("        VelopackApp.Build().Run(args);", "Program.cs")).IsEmpty();

        // And a sweep's walk handed to the file-system thread is not a pass (80 b, 81 c):
        // the shapes of the four that were read as one on 2026-10-12.
        await Assert.That(arguments("            LitterRemoved = await FileSystemThread.RunAsync(SweepLitter).ConfigureAwait(false),", "SessionIndex.cs")).IsEmpty();
        await Assert.That(arguments("        await FileSystemThread.RunAsync(() => Sweep(paths.InstanceRoot, logger)).ConfigureAwait(false);", "InstanceDirectory.cs")).IsEmpty();

        // Not vacuous over the tree: the delegation plus the two entry points.
        await Assert.That(passes).IsGreaterThanOrEqualTo(3);
    }

    /// <summary>
    /// What one line hands a sweep pass, once per call it makes.
    /// </summary>
    /// <param name="line">The line, comments already stripped.</param>
    /// <param name="file">The file it came from, which is half the keying.</param>
    /// <returns>One entry per <c>Run(...)</c> call the line makes on a sweep.</returns>
    private static string[] SweepPassArguments(string line, string file)
    {
        // Keyed on the expression OR the file, because the background thread's
        // own call is `create().Run()` -- which names no sweep at all and is
        // inside the sweep's own file.
        if (!line.Contains("Sweep", StringComparison.Ordinal) && !string.Equals(file, "StraySweep.cs", StringComparison.Ordinal))
        {
            return [];
        }

        // A declaration is not a call and its parameter is not an argument.
        // Removed first, so the delegation `Run() => Run(LockScopes.NeverWaits)`
        // still reports the one argument it really passes.
        //
        // RunAsync since 2026-10-11, the maintainer's decision 54 (previously Run).
        var calls = Regex.Replace(
            line,
            @"\b(?:public|private|internal|protected)[^;{=]*\bRunAsync\([^)]*\)",
            string.Empty,
            RegexOptions.None,
            TimeSpan.FromSeconds(5));

        // ⚠️ AND THE FILE-SYSTEM THREAD'S RunAsync IS NOT A PASS, since 2026-10-12: the
        // maintainer's 80 b and 81 c put each sweep's walk on that thread, as
        // `FileSystemThread.RunAsync(SweepLitter)`, which hands work to a thread and
        // waits for no gate. Corrected that day (previously every RunAsync on a line
        // naming a sweep was read as a pass, and those four calls were reported as
        // passes started with their walk).
        return [.. Regex.Matches(calls, @"(?<!FileSystemThread\.)\bRunAsync\((?<argument>[^)]*)\)", RegexOptions.None, TimeSpan.FromSeconds(5))
            .Select(match => match.Groups["argument"].Value.Trim())];
    }

    /// <summary>
    /// R5, the session-0 blindness guard: the sweeper finds a browser it
    /// launched itself, in the interactive session.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This arm deliberately only finds.</b> A sweep declaring the real
    /// Chromium as ours would be a sweep entitled to act on every other test's
    /// browser, and on a developer's. What is asserted is detection plus
    /// attribution -- the two things a session-0 sweeper gets wrong, silently,
    /// by finding nothing at all and reporting success forever.
    /// </para>
    /// <para>
    /// <b>It is also the only arm that proves a real Chromium publishes what the
    /// attribution half reads.</b> Everything else here uses a probe that
    /// registers the class deliberately.
    /// </para>
    /// <para>
    /// ⚠️ <b>THE <c>[NotInParallel]</c> HERE IS KEYLESS, AND THAT IS THE
    /// WHOLE POINT OF IT -- 2026-09-17.</b> Every other arm in this file carries
    /// <see cref="SweepGroup"/>, which holds the arms that <i>run a sweep</i>
    /// apart from each other. This one needs the opposite thing: it must be held
    /// apart from the <b>dozens of arms that start a
    /// <c>BrowserAI.Server.exe</c></b>, none of which is in that key and none of
    /// which can be, because a key holds an arm apart only from arms carrying
    /// the same key.
    /// </para>
    /// <para>
    /// <b>The failure it answers was found in the wild and then named.</b> The
    /// browser below is launched directly into a scratch session directory that
    /// holds no <c>browserai.lock</c> by construction -- nothing here opens a
    /// session -- and every <c>BrowserAI.Server.exe</c> sweeps at startup. With
    /// no message window yet published the sweep cannot attribute the process,
    /// falls back to the session directory its command line names, finds it
    /// unlocked, and terminates it: <c>StrayCandidate.TryTerminate</c> calls
    /// <c>TerminateProcess(handle, 1)</c>, which is the exit <c>1</c> this arm
    /// reported on 2026-09-17 with nothing on either stream. <b>It was read as a
    /// wild browser death for nineteen days</b>; the attribution is in
    /// <see href="../../internals/HAZARDS.md">the hazard index</see> and the run is in
    /// <see href="../../internals/evidence/2026-09-17-reverify/README.md">the
    /// evidence</see>. It is deterministic and not rare: <i>any</i> product
    /// server starting while this browser is alive kills it.
    /// </para>
    /// <para>
    /// <b>What it costs, measured, not estimated.</b> The arm now runs
    /// beside nothing, so its duration is on the suite's critical path. Measured
    /// 2026-09-17 on the reference machine, three runs each: this arm alone is
    /// <b>1.528 s / 1.513 s / 1.476 s</b> of total run time against a
    /// <b>0.747 s / 0.732 s / 0.763 s</b> zero-test baseline through the same
    /// invocation -- so roughly <b>0.75 s</b> of critical path, which is the
    /// price of the only real-browser attribution proof this suite has.
    /// </para>
    /// <para>
    /// ⚠️ <b>Nothing mechanises the rule this attribute follows, and the
    /// reason is that the predicate is not in the text.</b> What makes this arm
    /// dangerous is not that it starts a browser -- it is that the browser's
    /// profile sits in a directory <i>nothing holds a lock on</i>, which is a
    /// run-time property of the rig. The readable over-approximation, <i>an arm
    /// that launches a provisioned browser executable</i>, also fires on
    /// <c>BrowserContainmentTests.AChromiumTreeIsContainedAndItsProfileDeletesCleanly</c>,
    /// which was deliberately taken <b>out</b> of a serialisation key on
    /// 2026-08-17 on a measured wall-clock argument -- 13.05 s of a 20.6 s run --
    /// so a scan built on it would undo a decision somebody made with numbers.
    /// The attribute is therefore the assertable half on its own, and this
    /// paragraph is what stands in for the mechanism.
    /// </para>
    /// </remarks>
    [Test]
    [NotInParallel]
    public async Task TheSweeperFindsARealBrowserItLaunchedItselfInTheInteractiveSession()
    {
        // ⚠️ The gate, not a degraded branch. This is R5's ONLY real-browser
        // arm -- the only proof that a real Chromium publishes what attribution
        // reads -- and until 2026-08-16 a machine with no provisioned browser ran
        // a one-line directory check here and reported this test as PASSED. A
        // test that reports the same result whether or not it did the thing its
        // name claims is the founding failure class of this project, inside the
        // suite that exists to catch it. The "provisioned but the executable is
        // missing" case the old branch drew is now
        // `CapabilityState.Partial`, which fails in every run.
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        var chromium = BrowserAiPaths.ExpectedChromiumExecutable;

        using var scratch = await ScratchDirectory.CreateAsync("sweep-real-browser");
        using var scope = new JobObjectScope();

        var session = await NewSessionDirectoryAsync(scratch, "real");
        var profile = Path.Combine(session, SessionLayout.ProfileFolderName);

        // ⚠️ `about:blank` and not `--no-startup-window`, and that is not
        // cosmetic: with no window and nothing to do, a headless Chromium exits
        // on its own within a second or so, and the attribution loop below then
        // waits out its whole deadline against a browser that has already gone.
        // Observed 2026-08-16 -- the test passed alone and failed under a fully
        // parallel suite, which is the shape of every timing bug this project
        // has met.
        // ⚠️ `--enable-logging --log-file --v=1`, added 2026-08-18, and it is a
        // diagnostic and not a change to what is under test. This arm has
        // failed at least three times in two days with *"exited before it
        // published a message window ... it wrote nothing to either stream"*, and
        // the reason it stayed open that long is that Chromium's account of a
        // failed start does not go to stderr by default on Windows -- it goes to a
        // log file, and nobody had asked for one. A browser that dies saying
        // nothing anywhere is a very different finding from one whose reasons
        // were never collected, and until now this test could not distinguish
        // them.
        var chromiumLog = Path.Combine(scratch.Path, "chrome_debug.log");

        var browser = await scope.LaunchAsync(
            chromium,
            scratch.Path,
            "--headless=new",
            $"--user-data-dir={profile}",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-component-update",
            "--enable-logging",
            $"--log-file={chromiumLog}",
            "--v=1",
            "about:blank");

        var browserCreated = ProcessIdentity.CreationTimeOf(browser.Id);
        var attributed = await WaitForAttributionAsync(chromium, profile, browser, browserCreated, scope, chromiumLog);

        // The browser is still running, so what was attributed is a live process
        // and not the last echo of one that was leaving.
        await Assert.That(ProcessIdentity.IsAlive(browser.Id, browserCreated)).IsTrue();

        // Detection found it -- by full image path, which is our own binary.
        await Assert.That(attributed.Candidates).Contains(browser.Id);

        // And attribution tied that pid to the profile the session owns, which
        // is what a sweeper in session 0 can never do: message windows are
        // scoped to a window station and desktop, so it would walk an empty set
        // and report a clean machine.
        await Assert.That(attributed.Attributed).IsEqualTo(profile);
        await Assert.That(attributed.WindowOwner).IsEqualTo(browser.Id);
    }

    /// <summary>
    /// R5's diagnostic half: when a launched browser is found gone before it
    /// published a window, the failure takes a desktop-heap reading of its own
    /// and puts it in the message.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is direction (b) of [question 8](../../internals/QUESTIONS.md), built
    /// 2026-08-27 after the maintainer chose (e).</b> A desktop heap spent to the
    /// byte kills a Chromium before it creates a single window -- measured over
    /// eighty launches on a rig built to exhaust one -- and every instrument this
    /// suite owns reports the machine as healthy while it happens, because
    /// <c>UOI_HEAPSIZE</c> gives a desktop heap's <i>size</i> and no API on
    /// Windows reports its <i>usage</i>. The only reading that separates this
    /// from every other reason a browser can die is to try the allocation
    /// yourself, on the same desktop, at the instant of the death.
    /// </para>
    /// <para>
    /// <b>What this arm asserts is that the reading is taken and carried, not
    /// what it says.</b> The verdict is a property of whatever else is on the
    /// developer's desktop, which is the same reason
    /// <see cref="MachineLoad"/> is barred from every assertion in this
    /// repository -- so what is held here is that the message names the probe and
    /// exactly one of its sanctioned verdicts. On a machine with a working
    /// desktop that verdict is
    /// <see cref="DesktopHeapProbe.NotDesktopHeapVerdict"/>, and a run that
    /// produced <see cref="DesktopHeapProbe.ExhaustedVerdict"/> instead would be
    /// a true reading of a machine in trouble and not a red test.
    /// </para>
    /// <para>
    /// <b>The death is provoked and not waited for, and it needs no browser.</b>
    /// The probe executable with no arguments at all falls through its own
    /// dispatch to <c>Usage()</c>, writes nothing anywhere and is gone --
    /// so the branch under test is reached deterministically, on the first pass
    /// of the loop, without a provisioned Chromium and without the desktop this
    /// arm is about being touched. It is the probe's <b>own</b> build output
    /// and not <see cref="PlantedProbe.ExecutablePathAsync"/>, so no sweep
    /// anywhere can see it as a candidate and this arm needs no place in the
    /// serialised key.
    /// </para>
    /// <para>
    /// <b>Watched red before the probe existed</b>, 2026-08-29: with the
    /// diagnostic block removed from <c>WaitForAttributionAsync</c> the message
    /// carried the exit code, the streams, the log and the machine and said
    /// nothing at all about a window, and this arm failed on the first assertion
    /// below.
    /// </para>
    /// </remarks>
    [Test]
    public async Task ABrowserGoneBeforeItsWindowAppearedIsAskedWhetherTheDesktopHeapWasSpent()
    {
        using var scratch = await ScratchDirectory.CreateAsync("attribution-died-early");
        using var scope = new JobObjectScope();

        var browser = await scope.LaunchAsync(ProbeExecutable, scratch.Path);
        var created = ProcessIdentity.CreationTimeOf(browser.Id);

        // Gone before the attribution loop is entered, so the branch is taken on
        // its first iteration and nothing in this arm depends on a timing.
        await WaitUntilGoneAsync(browser.Id, created);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => _ = await WaitForAttributionAsync(
                ProbeExecutable,
                Path.Combine(scratch.Path, SessionLayout.ProfileFolderName),
                browser,
                created,
                scope,
                Path.Combine(scratch.Path, "chrome_debug.log")));

        await Assert.That(failure!.Message)
            .Contains(DesktopHeapProbe.Heading)
            .Because(
                "a browser found dead before its window appeared is the one moment a desktop-heap reading can be "
                + "taken at all, and a message without it says only that the process is gone.");

        // Exactly one verdict, because a block that named two would mean the
        // probe reported a reading it did not take.
        await Assert.That(DesktopHeapProbe.Verdicts.Count(failure.Message.Contains)).IsEqualTo(1);

        // And the rest of the account is still there: this is an addition to the
        // message and not a replacement for it.
        await Assert.That(failure.Message).Contains("exited before it published a message window");
        await Assert.That(failure.Message).Contains("--- the machine at that instant ---");
    }

    /// <summary>R6: the index is enumerated while entries are being written.</summary>
    [Test]
    public async Task EntriesWrittenWhileTheIndexIsBeingSweptAreNeverLost()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-index-race");

        var paths = new LocalAppDataPaths(scratch.Path);
        var index = new SessionIndex(paths, NullLogger.Instance);

        var live = new List<SessionPath>();

        foreach (var number in Enumerable.Range(0, 8))
        {
            live.Add(SessionPath.For(await NewSessionDirectoryAsync(scratch, $"live-{number}")));
        }

        // The baseline, written before anything sweeps. Without it a writer task
        // that the scheduler had not got round to starting would leave this test
        // asserting against an empty index and failing for the harness's timing
        // and not for the product's behaviour -- observed on 2026-08-16
        // under a fully parallel suite.
        foreach (var session in live)
        {
            await index.RecordAsync(session);
        }

        using var stop = new CancellationTokenSource();
        var passes = 0;

        // One side writes, exactly as `init` and `resume` do -- idempotently and
        // without any lock. The other side sweeps, over and over.
        //
        // ⚠️ AWAITED SINCE 2026-10-11, decision 63: each record is written with
        // asynchronous I/O, so the loop holds no pool thread while a write is in
        // flight, and it yields between passes. Corrected that day (previously "A
        // dedicated thread and not Task.Run, and a Yield in the loop. A tight
        // file-I/O loop on a POOL thread starves the pool for as long as it runs,
        // and the suite's in-process rigs -- which answer in single milliseconds
        // and assert a two-second budget -- then fail somewhere else entirely.
        // Measured 2026-08-16: this loop took `FakeChildHarnessTests` from 8 ms to
        // 2.9 s."): that was a loop of synchronous writes.
        var writer = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                foreach (var session in live)
                {
                    await index.RecordAsync(session);
                }

                _ = Interlocked.Increment(ref passes);
                await Task.Yield();
            }
        });

        while (Volatile.Read(ref passes) is 0)
        {
            await Task.Delay(5);
        }

        var sweeps = 0;

        while (sweeps < 25)
        {
            var swept = await index.SweepAsync();
            sweeps++;

            // A live session's entry is never removable: it exists, it has a
            // browserai.data, and following it lands on a session. The race is only
            // ever about missing one that is about to be re-asserted anyway.
            await Assert.That(swept.Removed.Where(entry => live.Any(session => string.Equals(session.IndexKey, entry.Key, StringComparison.OrdinalIgnoreCase)))).IsEmpty();
        }

        await stop.CancelAsync();
        await writer.WaitAsync(TestDefaults.InProcessHang);

        // Not vacuous: writes really did land while sweeps were running.
        await Assert.That(passes).IsGreaterThan(0);
        await Assert.That(writer.IsCompleted).IsTrue();

        var followed = await index.FollowAsync();

        foreach (var session in live)
        {
            await Assert.That(followed.Any(entry => string.Equals(entry.Key, session.IndexKey, StringComparison.OrdinalIgnoreCase))).IsTrue();
        }
    }

    /// <summary>R7: a pointer whose directory came back before the delete is kept.</summary>
    /// <remarks>
    /// The race itself -- an <c>init</c> landing between the enumeration and the
    /// delete microseconds later -- is <b>absorbed, not prevented</b>, and
    /// both halves are asserted: the re-check that catches the case it can, and
    /// the idempotent re-assert that makes losing one cost a single cycle of
    /// invisibility.
    /// </remarks>
    [Test]
    public async Task APointerWhoseDirectoryCameBackBeforeTheDeleteIsKeptAndOneThatIsLostComesStraightBack()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-index-recheck");

        var paths = new LocalAppDataPaths(scratch.Path);
        var index = new SessionIndex(paths, NullLogger.Instance);

        var directory = await NewSessionDirectoryAsync(scratch, "flickering");
        var session = SessionPath.For(directory);
        await index.RecordAsync(session);

        // The state an enumeration would capture a microsecond before an `init`
        // recreates the directory.
        // TreeDelete, never Directory.Delete(recursive: true): banned
        // repository-wide, and the assertions below depend on the directory
        // actually being gone, so the survivors are asserted.
        await Assert.That(string.Join(Environment.NewLine, ScratchDirectory.RemoveTree(directory))).IsEmpty();
        var stale = (await index.FollowAsync()).Single(entry => string.Equals(entry.Key, session.IndexKey, StringComparison.OrdinalIgnoreCase));

        await Assert.That(stale.State).IsEqualTo(SessionIndexEntryState.DirectoryMissing);
        await Assert.That(stale.IsRemovable).IsTrue();

        // The `init` lands.
        _ = await NewSessionDirectoryAsync(scratch, "flickering");

        // What Sweep asks immediately before deleting: not what it read a
        // moment ago, but what is true now.
        await Assert.That((await SessionIndex.ReFollowAsync(stale)).IsRemovable).IsFalse();
        await Assert.That((await index.SweepAsync()).Removed).IsEmpty();
        await Assert.That((await index.FollowAsync()).Any(entry => string.Equals(entry.Key, session.IndexKey, StringComparison.OrdinalIgnoreCase))).IsTrue();

        // The other half: an entry that IS lost costs one cycle of invisibility
        // and no more, because every `init` and every `resume` re-asserts it.
        await Assert.That(string.Join(Environment.NewLine, ScratchDirectory.RemoveTree(directory))).IsEmpty();
        await Assert.That((await index.SweepAsync()).Removed.Count).IsEqualTo(1);

        _ = await NewSessionDirectoryAsync(scratch, "flickering");
        await index.RecordAsync(session);

        await Assert.That((await index.FollowAsync()).Any(entry => string.Equals(entry.Key, session.IndexKey, StringComparison.OrdinalIgnoreCase))).IsTrue();
    }

    /// <summary>
    /// R8: two sweeps that can see each other, serialised by a machine-wide name.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>The half this cannot produce, named and not implied.</b> R8 is
    /// about two sweeps in two different <i>terminal-server logon sessions</i>,
    /// and a suite running in one logon cannot create a second. What is asserted
    /// is the mechanism that makes that case correct: the name is
    /// <c>Global\</c>-prefixed -- so it is one kernel object across every logon
    /// session and not one per session -- and two processes contending for it
    /// really do serialise, with one acquiring and the other refused
    /// immediately. A <c>Local\</c> prefix would pass neither.
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task TwoSweepersContendingForOneMachineWideNameSerialiseRatherThanBothRunning()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-two-sweepers");

        await Assert.That(LockScopes.Sweep).StartsWith(@"Global\");
        await Assert.That(LockScopes.Sweep).DoesNotContain(@"Local\");

        var ready = Path.Combine(scratch.Path, "held.json");
        using var scope = new JobObjectScope();

        _ = await scope.LaunchAsync(ProbeExecutable, scratch.Path, "session-hold-named", LockScopes.Sweep, ready);
        var report = await ProbeReport.ReadAsync(ready, Patience);

        await Assert.That((string?)report["acquisition"]).IsNotEqualTo(nameof(MutexAcquisition.NotAcquired));
        await Assert.That((string?)report["mutexName"]).IsEqualTo(LockScopes.Sweep);

        // A second sweeper, in this process, sees the first one's object.
        var mine = await Sweep();

        await Assert.That(mine.Outcome).IsEqualTo(StraySweepOutcome.Skipped);
    }

    /// <summary>R9: a pass that is already running is skipped, never queued.</summary>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task ASweepAlreadyRunningMakesTheNextOneDoNothingAtAllRatherThanWait()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-skip");
        using var scope = new JobObjectScope();

        var session = await NewSessionDirectoryAsync(scratch, "would-be-stray");
        var profile = Path.Combine(session, SessionLayout.ProfileFolderName);
        var (pid, created) = await PublishAsync(scope, scratch, profile);

        var ready = Path.Combine(scratch.Path, "held.json");
        _ = await scope.LaunchAsync(ProbeExecutable, scratch.Path, "session-hold-named", LockScopes.Sweep, ready);
        _ = await ProbeReport.ReadAsync(ready, Patience);

        var skipped = await Sweep();

        // ⚠️ TRY-ACQUIRE-AND-SKIP, NEVER QUEUE -- and the three assertions below
        // are what say so, which is why the stopwatch that used to be here is
        // gone.
        //
        // Deleted 2026-08-18: `Assert.That(elapsed).IsLessThan(1 s)`, whose note
        // read "a skip that waited even briefly would be the wrong mechanism
        // wearing the right answer". The probe launched above holds the sweep
        // mutex for its whole life, so a pass that QUEUED would block on it and
        // then run -- returning `Ran`, with a non-zero candidate count and a
        // terminated process. `Skipped` with zero candidates and the planted
        // process still alive is unreachable by a queueing implementation at any
        // speed. One second, meanwhile, is a number a starved machine reaches
        // while the product is behaving perfectly.
        await Assert.That(skipped.Outcome).IsEqualTo(StraySweepOutcome.Skipped);

        // It did no work: nothing was looked at and nothing was touched.
        await Assert.That(skipped.Candidates).IsEqualTo(0);
        await Assert.That(skipped.Terminated).IsEmpty();
        await Assert.That(ProcessIdentity.IsAlive(pid, created)).IsTrue();
    }

    /// <summary>R11: nothing the sweep can do ends the process.</summary>
    [Test]
    public async Task NothingTheSweepCanDoEndsTheProcess()
    {
        using var capturing = new CapturingLoggerProvider();
        var logger = capturing.CreateLogger("BrowserAI.Sweep");

        // A factory that throws, which is what a broken payload does: the sweep
        // reads browsers.json to know which binaries are ours.
        StraySweep.StartInBackground(
            () => throw new FileNotFoundException("browsers.json is not there"),
            logger);

        await WaitUntil(() => capturing.Records.Any(record => record.Level is LogLevel.Error));

        var failure = capturing.Records.Single(record => record.Level is LogLevel.Error);

        await Assert.That(failure.Exception).IsTypeOf<FileNotFoundException>();
        await Assert.That(failure.Message).Contains("Nothing was terminated");

        // And a logger that itself throws, which is the case the catch-all
        // cannot report through: the boundary must still not let anything out.
        var throwing = new ThrowingLogger();
        StraySweep.StartInBackground(() => Task.FromResult(new StraySweep([], index: null, throwing)), throwing);

        await WaitUntil(() => throwing.Attempts >= 2);

        // Reaching here at all is the assertion: an exception escaping a
        // background thread ends the process, and this process is an MCP server
        // whose caller would see a transport that simply stopped.
        await Assert.That(throwing.Attempts).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>R12: the sweep never writes to <c>stdout</c>.</summary>
    /// <remarks>
    /// <b>Measured across a process boundary, because that is the only place the
    /// question is answerable.</b> <c>stdout</c> is a process-wide handle, so a
    /// test host redirecting <see cref="Console.Out"/> would be measuring its own
    /// redirection as much as the product's silence. Here the pipe is read from
    /// outside and the expected count is zero characters.
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task TheSweepWritesNothingToStandardOutput()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-stdout");
        using var scope = new JobObjectScope();

        var session = await NewSessionDirectoryAsync(scratch, "silent");
        var profile = Path.Combine(session, SessionLayout.ProfileFolderName);
        var (pid, created) = await PublishAsync(scope, scratch, profile);

        var report = Path.Combine(scratch.Path, $"sweep-{Guid.NewGuid():N}.json");

        // ⚠️ Corrected 2026-08-26 (previously a loop asking again "while another
        // process on the machine happens to be sweeping"). The probe waits for
        // the gate now, so there is one attempt and one pipe to read -- and the
        // stdout assertion is stronger for it: the loop's version could exit on
        // a Skipped pass that wrote nothing because it did nothing.
        var run = await ProbeProcess.RunInAsync(
            scratch.Path,
            "stray-sweep",
            report,
            await PlantedProbe.ExecutablePathAsync(),
            ((int)GatePatience.TotalMilliseconds).ToString(CultureInfo.InvariantCulture));

        await Assert.That(run.ExitCode).IsEqualTo(0);
        await Assert.That(run.StandardOutput).IsEmpty();

        var census = await ProbeReport.ReadAsync(report, Patience);

        // Not vacuous: the pass really ran, really found the candidate, and
        // really acted on it -- and said none of that on stdout.
        await Assert.That((string?)census["outcome"]).IsEqualTo(nameof(StraySweepOutcome.Ran));
        await Assert.That((int)census["candidates"]!).IsGreaterThanOrEqualTo(1);
        await Assert.That((int)census["terminated"]!).IsGreaterThanOrEqualTo(1);
        await WaitUntilGoneAsync(pid, created);
    }

    /// <summary>
    /// The title guard: rejected on the characters, before anything touches the
    /// filesystem.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>The failure this prevents is a twenty-one-second stall, not a wrong
    /// answer</b> -- measured 21,037 ms for <c>\\10.255.255.1\share</c> and
    /// 22,225 ms for a dead hostname. <b>It is asserted on the rejection, not on
    /// the clock</b>; see the note in the body.
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task AUncTitleIsRefusedByAStringCheckAndTheSweepStaysFast()
    {
        const string Unc = @"\\10.255.255.1\share\profile";

        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(Unc)).IsFalse();
        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(@"\\?\C:\profile")).IsFalse();
        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(@"C:profile")).IsFalse();
        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath("profile")).IsFalse();
        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(@"C:\work\profile")).IsTrue();

        using var scratch = await ScratchDirectory.CreateAsync("sweep-unc");
        using var scope = new JobObjectScope();

        var (pid, created) = await PublishAsync(scope, scratch, Unc);

        var result = await SweepAsync();

        // ⚠️ THE REJECTION IS THE ASSERTION, and it is why the stopwatch that
        // used to be here is gone.
        //
        // Deleted 2026-08-18: `Assert.That(elapsed).IsLessThan(2 s)`, whose note
        // read "a pass that reached File.Exists with this string would take
        // twenty-one seconds". `RejectedTitles` is populated by the string check
        // and by nothing else, so a title appearing in it is proof that the pass
        // stopped at the characters and never formed a path -- a pass that had
        // reached the filesystem would have this title ABSENT from the list, and
        // the first four assertions in this test pin the string check itself from
        // both directions. Two seconds, meanwhile, is a number a starved machine
        // reaches while the product is behaving perfectly.
        await Assert.That(result.RejectedTitles).Contains(Unc);
        await Assert.That(result.Terminated).IsEmpty();
        await Assert.That(ProcessIdentity.IsAlive(pid, created)).IsTrue();
    }

    /// <summary>
    /// A title on a <b>mapped network drive letter</b> is refused too -- the
    /// guard is about the volume, not about the spelling.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the half the character check cannot reach, and it costs the
    /// same twenty-two seconds.</b> <c>net use Z: \\dead\share</c> produces a
    /// path that satisfies every test in the arm above -- an ASCII letter, a
    /// colon, a separator -- and <c>File.Exists</c> on it was measured at
    /// <b>22,210 ms</b>
    /// ([kb](../../internals/kb/windows/detection.md#a-mapped-drive-letter-is-a-network-path-and-costs-the-same-22-seconds)).
    /// The loop evaluates <b>every</b> title on the machine and not only a
    /// candidate's, and the class it walks is forgeable, so one process
    /// registering <c>Chrome_MessageWindow</c> with a <c>Z:\...</c> title stalls
    /// the whole pass -- while holding the machine-wide sweep mutex.
    /// </para>
    /// <para>
    /// <b>Found by <a href="../../internals/reviews/2026-08-18-adversarial-processes.md">the
    /// adversarial review</a>, finding 8, and triaged 2026-08-23.</b> It was
    /// declined as expensive when it was written; what changed is that
    /// <c>VolumeIdentity</c> arrived on 2026-08-19 for
    /// <c>CanonicalPath</c> and answers exactly this question with
    /// <b>no filesystem call</b> -- <c>QueryDosDeviceW</c> and
    /// <c>GetDriveTypeW</c>, measured at 0.9 ms -- so the fix became a call to
    /// something already in the tree and already tested.
    /// </para>
    /// <para>
    /// <b>Asserted on the rejection and never on a clock</b>, for the reason the
    /// arm above sets out at length.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AMappedNetworkDriveTitleIsRefusedThoughItIsSpelledLocally()
    {
        using var mapped = DosDeviceAlias.MappedTo(@"10.255.255.1\share");

        var title = mapped.PathTo("profile");

        // The precondition, and it is what makes a failure here mean something:
        // this title passes every character test the old guard applied.
        await Assert.That(title.Length).IsGreaterThanOrEqualTo(3);
        await Assert.That(char.IsAsciiLetter(title[0])).IsTrue();
        await Assert.That(title[1]).IsEqualTo(':');
        await Assert.That(title[2]).IsEqualTo('\\');

        // ⚠️ THE CLAIM. Refused anyway, because the letter resolves through a
        // network redirector and the sweep must never form a path from it.
        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(title)).IsFalse();

        // The control, on the same predicate: a real local letter still passes,
        // so this is a rule about the volume and not a refusal of everything.
        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(
            Path.Combine(Path.GetTempPath(), "profile"))).IsTrue();
    }

    /// <summary>
    /// A letter <c>subst</c>ed onto a mapped drive is the same finding wearing
    /// one more layer, and it was still open.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Added 2026-08-26.</b> Finding 8 closed the letter that <i>is</i> the
    /// redirector; this is the letter that stands in for one. It passes every
    /// character test, it is not <c>DRIVE_REMOTE</c>, and the <c>File.Exists</c>
    /// the pass performs on it costs the full <b>21 s</b> against a share that
    /// has stopped answering -- measured on this machine the same day, where
    /// <c>GetDriveTypeW</c> through such a letter took <b>21,035 ms</b> and then
    /// answered <c>DRIVE_NO_ROOT_DIR</c>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATitleOnALetterSubstitutedOntoAMappedDriveIsRefusedToo()
    {
        using var mapped = DosDeviceAlias.MappedTo(@"10.255.255.1\share");
        using var substituted = DosDeviceAlias.Substituting(mapped.PathTo("profiles"));

        var title = substituted.PathTo("profile");

        // The precondition: one hop is not enough to see it. The first question
        // answers "this letter stands in for a directory" and says nothing at
        // all about where that directory is.
        await Assert.That(BrowserAI.Interop.VolumeIdentity.Of(title).Kind).IsEqualTo(BrowserAI.Interop.VolumeKind.Substituted);

        // ⚠️ THE CLAIM.
        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(title)).IsFalse();

        // And the control that keeps this a rule about the network and not
        // about substitution: a letter standing in for a real local directory is
        // still admitted, because refusing it would narrow what the sweep can
        // see and cost a stray browser left running.
        using var scratch = await ScratchDirectory.CreateAsync("sweep-local-subst");
        using var local = DosDeviceAlias.Substituting(scratch.Path);

        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(local.PathTo("profile"))).IsTrue();
    }

    /// <summary>
    /// Attribution failed, so the sweep declines to act and says so.
    /// </summary>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task ACandidateNoWindowClaimsIsReportedLoudlyAndLeftRunning()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-unattributable");
        using var scope = new JobObjectScope();

        // A candidate with no window at all: the product's own detection sees
        // it, and nothing can say which directory it belongs to.
        var (plantedPid, plantedCreated) = await StartPlantedAsync(scope, scratch);
        using var capturing = new CapturingLoggerProvider();

        var result = await SweepAsync(capturing.CreateLogger("BrowserAI.Sweep"));

        await Assert.That(result.Unattributable.Select(entry => entry.ProcessId)).Contains(plantedPid);
        await Assert.That(result.Terminated).IsEmpty();
        await Assert.That(ProcessIdentity.IsAlive(plantedPid, plantedCreated)).IsTrue();

        var reported = capturing.Records.Single(record => record.Level is LogLevel.Warning && record.Message.Contains("could not attribute", StringComparison.Ordinal));

        await Assert.That(reported.Message).Contains("Nothing was terminated");

        // ⚠️ CASE-INSENSITIVE, for the reason recorded in full at
        // ErrorCatalogueTests' own planted-path assertion: the expected string
        // is composed here from a root carrying whatever drive-letter case the
        // test host was launched with, and the logged one was read back from
        // the OS, which always reports it upper-case. An ordinal compare makes
        // this assertion a property of the invoking shell and not of the
        // sweep. Fixed 2026-08-17, ahead of CI picking a shell.
        await Assert.That(reported.Message).Contains(await PlantedProbe.ExecutablePathAsync(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The property that stops BrowserAI closing a developer's browser: detection
    /// matches our own binaries and nothing else running on this machine.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Asserted against the whole machine and not against a fixture.</b>
    /// The legacy <c>%LOCALAPPDATA%\ms-playwright</c> tree that the
    /// <c>npx</c>-based setup this project replaces leaves behind is the exact
    /// shape of the mistake -- same Chromium revision, same vendor, a browser
    /// nobody is using -- and it must not match, because its image path is not
    /// the binary BrowserAI provisioned.
    /// </para>
    /// <para>
    /// The synthetic arm is what keeps this non-vacuous on a machine that has
    /// never had that tree: a copy planted at the same shape of path is created
    /// and must be missed just as surely.
    /// </para>
    /// </remarks>
    [Test]
    public async Task DetectionMatchesOnlyTheBinariesBrowserAiProvisionedAndMissesTheLegacyTree()
    {
        string[] ours = [BrowserAiPaths.ExpectedChromiumExecutable, BrowserAiPaths.FirefoxExecutable];

        using var scratch = await ScratchDirectory.CreateAsync("sweep-foreign");
        using var scope = new JobObjectScope();

        // A process at the same shape of path the retired npx setup leaves
        // behind, so this arm means something on a machine that has none.
        var legacyShape = Path.Combine(
            scratch.Path,
            "ms-playwright",
            $"chromium_headless_shell-{BrowserAiPaths.ChromiumRevision}",
            "chrome-headless-shell-win64");

        var (planted, plantedPath) = await PlantedProcess.StartInAsync(scope, legacyShape, scratch.Path);

        using var scan = BrowserProcesses.ScanFor(ours);
        var candidates = scan.Candidates.Select(candidate => candidate.ProcessId).ToHashSet();

        // Every candidate is running one of exactly two strings. Nothing else
        // on the machine can be one, whatever it is called.
        //
        // ⚠️ Matched case-insensitively, which is the comparison the scan itself
        // makes (BrowserProcesses.ScanFor keys an OrdinalIgnoreCase set) and the
        // correct one for a Windows path. `ours` is composed in this process;
        // `ImagePath` was read back through QueryFullProcessImageNameW, which
        // reports the drive letter upper-case whatever this host was launched
        // from. See DriveLetterCase.
        foreach (var candidate in scan.Candidates)
        {
            await Assert.That(ours).Contains(candidate.ImagePath, StringComparer.OrdinalIgnoreCase);
        }

        await Assert.That(candidates).DoesNotContain(planted.Id);
        await Assert.That(File.Exists(plantedPath)).IsTrue();

        // Not vacuous: the scan really did look at the whole machine.
        await Assert.That(scan.Enumerated).IsGreaterThan(100);
        await Assert.That(scan.Opened).IsGreaterThan(50);

        // And the real thing, if this machine still has one: every live process
        // out of the retired %LOCALAPPDATA%\ms-playwright tree, matched by
        // DIRECTORY PREFIX and not by name, is absent from the candidates.
        var legacyRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ms-playwright");

        foreach (var legacy in BrowserProcesses.RunningFrom(legacyRoot))
        {
            await Assert.That(candidates).DoesNotContain(legacy.ProcessId);
        }
    }

    /// <summary>
    /// The two executables the sweep is pointed at are the ones that exist.
    /// </summary>
    [Test]
    public async Task TheProvisionedExecutablesAreComposedFromTheResolvedRevisionRatherThanSpelled()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var executables = ProvisionedBrowsers.Executables(BrowserAiPaths.BrowsersDirectory, manifest);

        // The harness composes these from the committed snapshot and the product
        // from the resolved payload. They are two independent routes to the same
        // two strings, which is what makes either one evidence.
        string[] expected = [BrowserAiPaths.ExpectedChromiumExecutable, BrowserAiPaths.FirefoxExecutable];

        await Assert.That(executables).IsEquivalentTo(expected);
    }

    /// <summary>
    /// A junction anywhere above the install root: detection matches the binary
    /// through the spelling <b>the filesystem itself reports</b>, and not only
    /// through the one <c>Path.Combine</c> produced.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Found by <a href="../../internals/reviews/2026-08-18-adversarial-processes.md">the
    /// adversarial review</a>, finding 4, and fixed 2026-08-24.</b>
    /// <c>Hosting.LocalAppDataPaths</c> composes every path with
    /// <c>Path.Combine</c>, which never resolves a link, while
    /// <c>QueryFullProcessImageNameW</c> answers with the path the object manager
    /// resolved -- i.e. <b>after</b> reparse processing. A relocated user profile,
    /// a redirected <c>AppData</c>, a <c>subst</c>ed letter or an 8.3 component
    /// therefore made the two sides of the comparison different strings for every
    /// process on the machine: <c>candidates=0</c> on every pass, for good, and
    /// indistinguishable from a clean machine.
    /// </para>
    /// <para>
    /// <b>The first three assertions are the measurement the whole fix rests on,
    /// and the review left it <c>[REASONED]</c>.</b> The process below is
    /// launched <i>through the junction</i> -- which is what BrowserAI does,
    /// because the junction is above the root it was configured with -- and what
    /// the kernel reports back is the target. Nothing here is a stand-in: the
    /// junction is a real <c>mklink /J</c> and the process is a real one running
    /// out of it.
    /// </para>
    /// <para>
    /// ⚠️ <b>The stranger is what keeps <i>what the sweep may match</i> separate
    /// from <i>what it may terminate</i>.</b> A second process planted in the
    /// same junctioned tree and launched through the same junction is <b>not</b>
    /// a candidate -- so what the wanted set gained is a second spelling of the
    /// same file, never a wider rule. Detection is still an exact full-path match
    /// against a closed set of executables BrowserAI itself composed; it is still
    /// never a prefix and never an image name; and every guard between a
    /// candidate and a kill is untouched.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task DetectionSeesABinaryThroughAJunctionedRootAndStillSeesNothingElseInIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-junctioned-root");
        using var scope = new JobObjectScope();

        // A real junction standing in for a relocated profile: `real` is where
        // the bytes are, `link` is the spelling everything above the root uses.
        var real = Path.Combine(scratch.Path, "real");
        var link = Path.Combine(scratch.Path, "link");

        _ = Directory.CreateDirectory(real);
        await PathAliases.JunctionAsync(link, real);

        var ours = await LaunchThroughAsync(scope, real, link, "ours");
        var stranger = await LaunchThroughAsync(scope, real, link, "stranger");

        // ⚠️ THE MEASUREMENT. Launched by the junctioned spelling, reported by
        // the target one. That is the whole mechanism of the finding, and it is
        // asserted here, not reasoned about.
        var reported = BrowserProcesses.RunningFrom(real).Single(entry => entry.ProcessId == ours.Process.Id);

        // ⚠️ CASE-INSENSITIVE ON BOTH SIDES, and this arm was watched failing for
        // exactly that reason before it was: `ours.Real` is composed in this
        // process from a working directory the shell spelled `c:\...`, and
        // QueryFullProcessImageNameW reports the drive letter upper-case whatever
        // started the host. See DriveLetterCase, and `Sessions\AGENTS.md`, which
        // records the same defect arriving three times.
        await Assert.That(reported.ImagePath).IsEqualTo(ours.Real, StringComparison.OrdinalIgnoreCase);
        await Assert.That(string.Equals(reported.ImagePath, ours.Composed, StringComparison.OrdinalIgnoreCase)).IsFalse();

        // THE CLAIM. The wanted set carries only the spelling Path.Combine made,
        // exactly as ProvisionedBrowsers.Executables produces it, and the match
        // finds the process anyway.
        using var scan = BrowserProcesses.ScanFor([ours.Composed]);
        var candidates = scan.Candidates.Select(candidate => candidate.ProcessId).ToList();

        await Assert.That(candidates).Contains(ours.Process.Id);

        // ⚠️ AND NOTHING ELSE IN THE SAME TREE. The stranger is a real process
        // running out of the same junctioned directory, launched through the
        // same link; its image is not one of the strings that count as ours, so
        // it is not a candidate and nothing here can make it one.
        await Assert.That(candidates).DoesNotContain(stranger.Process.Id);
        await Assert.That(ProcessIdentity.IsAlive(stranger.Process.Id, ProcessIdentity.CreationTimeOf(stranger.Process.Id))).IsTrue();

        // And the scan says the two spellings disagreed, which is the tripwire
        // half of the finding: a detection surface that cannot match anything
        // must never again look like a clean machine.
        await Assert.That(scan.ImagesWatched).IsEqualTo(1);
        await Assert.That(scan.ImagesAliased).IsEqualTo(1);
        await Assert.That(scan.ImagesUnresolved).IsEmpty();
    }

    /// <summary>
    /// An image whose filesystem spelling cannot be established is named on the
    /// census, so <c>candidates=0</c> is never again indistinguishable from a
    /// clean machine.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the half of finding 4 that is not the match itself.</b> The
    /// review's words: <i>"nothing distinguishes 'no strays on this machine' from
    /// 'detection is structurally blind'. Contrast <c>TitledWindows</c>, which
    /// exists precisely because a walk that found dozens of windows and none
    /// named is what a broken title read looks like."</i> The identical tripwire
    /// now exists one column over.
    /// </para>
    /// <para>
    /// <b>A UNC image is the case that produces it without a single filesystem
    /// call</b>, which is also the property being asserted: resolution is ordered
    /// exactly as <see cref="VolumeIdentity"/> is, so a share that would cost
    /// 22 s to open is refused on its characters and reported instead.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnImageWhoseSpellingCannotBeEstablishedIsNamedRatherThanSilentlyMissed()
    {
        const string Unreachable = @"\\10.255.255.1\share\browsers\chromium-1\chrome-win64\chrome.exe";

        var clock = Stopwatch.StartNew();
        using var scan = BrowserProcesses.ScanFor([Unreachable]);
        var elapsed = clock.Elapsed;

        await Assert.That(scan.ImagesWatched).IsEqualTo(1);
        await Assert.That(scan.ImagesUnresolved.Count).IsEqualTo(1);
        await Assert.That(scan.ImagesUnresolved[0]).Contains(Unreachable);

        // Nothing opened it, which is what the ordering inside VolumeIdentity is
        // for: a share is refused on its characters. Bounded by the suite's own
        // hang budget and not by a number invented at the assertion -- what
        // this excludes is a twenty-two-second stall, not a slow answer.
        await Assert.That(elapsed).IsLessThan(TestDefaults.InProcessHang);

        // And it is still a scan: the machine really was enumerated, so the empty
        // candidate set is a fact about the images and not about a pass that
        // never happened.
        await Assert.That(scan.Enumerated).IsGreaterThan(100);
        await Assert.That(scan.Candidates).IsEmpty();
    }

    private static string ProbeExecutable { get; } = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>
    /// Plants a runnable image under <paramref name="real"/> and starts it
    /// <b>through</b> the junction, which is what BrowserAI does when a link sits
    /// above the root it was configured with.
    /// </summary>
    /// <param name="scope">The job that owns it, so a failed assertion cannot leak it.</param>
    /// <param name="real">The junction's target, where the bytes go.</param>
    /// <param name="link">The junction, which is the spelling it is launched by.</param>
    /// <param name="leaf">A directory name distinguishing one plant from another.</param>
    /// <returns>The process and both spellings of its image.</returns>
    private static async Task<PlantedThroughJunction> LaunchThroughAsync(
        JobObjectScope scope,
        string real,
        string link,
        string leaf)
    {
        var directory = Path.Combine(real, "browsers", leaf, "chrome-win64");
        _ = Directory.CreateDirectory(directory);

        // cmd.exe, for the reason PlantedProcess records at length: it is the one
        // image that runs from a strange directory without its own dependency
        // closure beside it, and with no arguments it reads its stdin forever.
        var image = Path.Combine(directory, "chrome.exe");
        await TestFiles.CopyAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), image, overwrite: true);

        var composed = Path.Combine(link, "browsers", leaf, "chrome-win64", "chrome.exe");
        var process = await scope.LaunchAsync(composed, real);
        var waited = Stopwatch.StartNew();

        while (BrowserProcesses.RunningFrom(real).All(entry => entry.ProcessId != process.Id))
        {
            if (waited.Elapsed > TestDefaults.ProcessHang)
            {
                throw new InvalidOperationException(
                    $"The process launched from '{composed}' (pid {process.Id}) was never visible under '{real}' after {waited.Elapsed.TotalSeconds:F1} s, so this test would be asserting against an empty answer.");
            }

            await Task.Delay(25);
        }

        return new PlantedThroughJunction(process, image, composed);
    }

    private static async Task<string> NewSessionDirectoryAsync(ScratchDirectory scratch, string label)
    {
        var directory = Path.Combine(scratch.Path, label);
        var path = SessionPath.For(directory);

        SessionFolders.Create(path);

        var result = await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = "chromium", Purpose = $"session {label}" },
            NullLogger.Instance);

        // Taken and released: what a crashed BrowserAI leaves behind is a
        // browserai.lock with nothing holding it.
        await result.Acquired.DisposeIfTakenAsync();

        return directory;
    }

    private static async Task<(int ProcessId, long Created)> PublishAsync(JobObjectScope scope, ScratchDirectory scratch, string title)
    {
        var report = await PlantedProbe.PublishWindowAsync(scope, scratch.Path, MessageWindows.ChromiumSingletonClass, title);
        var pid = (int)report["pid"]!;

        await PlantedProbe.WaitUntilDetectableAsync([await PlantedProbe.ExecutablePathAsync()], pid);

        return (pid, ProcessIdentity.CreationTimeOf(pid));
    }

    private static async Task<(int ProcessId, long Created)> StartPlantedAsync(JobObjectScope scope, ScratchDirectory scratch)
    {
        var ready = Path.Combine(scratch.Path, "held.json");
        var process = await scope.LaunchAsync(await PlantedProbe.ExecutablePathAsync(), scratch.Path, "session-hold-named", $@"Global\BrowserAI-Test-{Guid.NewGuid():N}", ready);

        _ = await ProbeReport.ReadAsync(ready, Patience);
        await PlantedProbe.WaitUntilDetectableAsync([await PlantedProbe.ExecutablePathAsync()], process.Id);

        return (process.Id, ProcessIdentity.CreationTimeOf(process.Id));
    }

    /// <summary>
    /// Runs one pass over the planted image, <b>waiting</b> for the machine-wide
    /// gate instead of asking again while somebody else holds it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Corrected 2026-08-26 (previously a retry loop -- "a test that needs
    /// a pass to <i>run</i> asks again rather than failing").</b> Asking again is
    /// the same coin tossed more often: the gate is held for a few milliseconds
    /// by every BrowserAI that starts, this suite starts a great many of them in
    /// parallel, and <c>[NotInParallel]</c> serialises these arms against each
    /// other and against nothing else. The measured consequence was
    /// <c>ASweepWithNoAppPathsReportsNoMarkerPassAtAll</c> failing once in five
    /// full runs with <c>Skipped</c> where it required <c>Ran</c> -- and that arm
    /// had no loop to lose in, which is what made the loop look like a solution
    /// and not a workaround.
    /// </para>
    /// <para>
    /// <b>A wait is the serialisation; a loop is a poll.</b> The kernel hands
    /// the mutex over in the order it was asked for, so a pass that waits gets
    /// its turn, and <see cref="TestDefaults.ProcessHang"/> bounds it as a hang
    /// detector -- a gate still held after that is a real BrowserAI stuck, which
    /// is a finding and not a flake.
    /// </para>
    /// <para>
    /// <b>Awaited since 2026-10-11</b>, the maintainer's decision 54: the gate is
    /// held by the mutex's own thread since that day, so the wait for it parks no
    /// worker. <i>Corrected that day (previously "On a thread of its own, never the
    /// pool. The wait is a blocking wait and the pool grows by about one thread a
    /// second, so parking a worker on it is how an unrelated in-process rig starts
    /// missing its budget").</i>
    /// </para>
    /// </remarks>
    private static async Task<StraySweepResult> SweepAsync(ILogger? logger = null) =>
        await new StraySweep([await PlantedProbe.ExecutablePathAsync()], index: null, logger ?? NullLogger.Instance).RunAsync(GatePatience);

    /// <summary>
    /// Runs one pass the way the product does -- taking the gate or not, never
    /// waiting.
    /// </summary>
    /// <remarks>
    /// The arms that assert <see cref="StraySweepOutcome.Skipped"/> are about
    /// this exact acquisition, so they must not be handed the waiting one: a
    /// pass that queued would eventually acquire, and the property under test
    /// would be gone and not red.
    /// </remarks>
    private static async Task<StraySweepResult> Sweep(ILogger? logger = null) =>
        await new StraySweep([await PlantedProbe.ExecutablePathAsync()], index: null, logger ?? NullLogger.Instance).RunAsync();

    /// <summary>
    /// How long a suite pass may wait for <c>Global\BrowserAI-Sweep</c>.
    /// </summary>
    /// <remarks>
    /// A hang detector and not a promptness claim: the gate is held for
    /// milliseconds, so anything approaching this bound is a BrowserAI that has
    /// stopped.
    /// </remarks>
    private static TimeSpan GatePatience => TestDefaults.ProcessHang;

    private static async Task<Attribution> WaitForAttributionAsync(
        string image,
        string profile,
        LaunchedProcess browser,
        long browserCreated,
        JobObjectScope scope,
        string chromiumLog)
    {
        var browserId = browser.Id;
        var deadline = DateTime.UtcNow + Patience;

        while (true)
        {
            if (!ProcessIdentity.IsAlive(browserId, browserCreated))
            {
                // ⚠️ With the browser's exit code, its own account of itself, its
                // log file, the state of the machine it died on, and one
                // CreateWindowExW of our own.
                //
                // Added 2026-08-17 with the exit code and the streams, because
                // this message fired once in five fully parallel runs and said
                // only that the process was gone. Extended 2026-08-18 with the
                // log and the machine, because it then fired again saying the
                // browser *"wrote nothing to either stream"* -- which was true,
                // uninformative, and left the actual question open: on Windows a
                // Chromium that will not start writes to a log file and not to
                // stderr, and the failure is suspected to be a resource ceiling
                // and not anything about this test, so what the machine was
                // carrying at that instant is the measurement.
                //
                // ⚠️ Extended again 2026-08-29 with `DesktopHeapProbe`, which is
                // direction (b) of internals/QUESTIONS.md's question 8 and the wild-side
                // instrument for direction (e) the maintainer chose on
                // 2026-08-27. The 2026-08-18 extension above named a ceiling and
                // then could not read it: desktop heap is the one resource
                // `MachineLoad` says outright that it cannot see, and it is the
                // one a deliberate rig then reproduced this exact death from.
                // Trying the allocation is the only reading there is, and THIS
                // is the only instant it can be taken -- a heap that was full
                // when the browser died is commonly not full a second later.
                throw new InvalidOperationException(
                    $"The browser (pid {browserId}) exited before it published a message window for '{profile}'. "
                    + "That is a launch failure rather than an attribution failure, and waiting out the deadline would report the wrong one."
                    + $"{Environment.NewLine}--- exit code: {browser.TryReadExitCode()?.ToString(CultureInfo.InvariantCulture) ?? "<unreadable>"} ---"
                    + $"{Environment.NewLine}--- what it wrote ---{Environment.NewLine}{await scope.SaidByAsync(browserId)}"
                    + $"{Environment.NewLine}--- its own log ({chromiumLog}) ---{Environment.NewLine}{await ChromiumLogAsync(chromiumLog)}"
                    + $"{Environment.NewLine}--- the machine at that instant ---{Environment.NewLine}{MachineLoad.Describe()}"
                    + $"{Environment.NewLine}{DesktopHeapProbe.Describe()}");
            }

            using (var scan = BrowserProcesses.ScanFor([image]))
            {
                var walk = MessageWindows.Walk(MessageWindows.ChromiumSingletonClass);

                foreach (var window in walk.Windows)
                {
                    if (string.Equals(MessageWindows.TitleOf(window.Handle), profile, StringComparison.OrdinalIgnoreCase))
                    {
                        return new Attribution(
                            [.. scan.Candidates.Select(candidate => candidate.ProcessId)],
                            profile,
                            window.ProcessId);
                    }
                }
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(
                    $"No message-only window titled '{profile}' appeared within {Patience}. A real Chromium publishes its user-data-dir there, and the sweep's attribution half reads it."
                    + $"{Environment.NewLine}--- its own log ({chromiumLog}) ---{Environment.NewLine}{await ChromiumLogAsync(chromiumLog)}"
                    + $"{Environment.NewLine}--- the machine at that instant ---{Environment.NewLine}{MachineLoad.Describe()}");
            }

            await Task.Delay(50);
        }
    }

    /// <summary>
    /// Whatever Chromium wrote to its own log, or why there is none.
    /// </summary>
    /// <remarks>
    /// <b>Opened sharing everything.</b> The browser may still be writing, or may
    /// have died with the handle open, and a diagnostic that threw while
    /// collecting the only evidence there is would leave the next occurrence as
    /// undiagnosable as the last one.
    /// </remarks>
    /// <param name="path">Where the browser was told to log.</param>
    /// <returns>The log, or a sentence saying why there is not one.</returns>
    private static async Task<string> ChromiumLogAsync(string path)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(stream);
            var text = await reader.ReadToEndAsync();

            return text.Length is 0 ? "<the log file exists and is empty>" : text;
        }
        catch (FileNotFoundException)
        {
            return "<no log file: the browser did not get far enough to open one>";
        }
#pragma warning disable CA1031 // Anything at all that stops this being read is part of the finding, and none of it may replace the failure being reported.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return $"<the log file could not be read: {failure.GetType().Name}: {failure.Message}>";
        }
    }

    private static async Task WaitUntilGoneAsync(int processId, long created)
    {
        var deadline = DateTime.UtcNow + Patience;

        while (ProcessIdentity.IsAlive(processId, created))
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Process {processId} was still alive {Patience} after it should have gone.");
            }

            await Task.Delay(25);
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Patience;

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"The condition was never met within {Patience}.");
            }

            await Task.Delay(10);
        }
    }

    private sealed record Attribution(IReadOnlyList<int> Candidates, string Attributed, int WindowOwner);

    /// <summary>One planted process and the two spellings of its image.</summary>
    /// <param name="Process">The running process.</param>
    /// <param name="Real">Where the bytes are, which is what the kernel reports.</param>
    /// <param name="Composed">The junctioned spelling it was launched by.</param>
    private sealed record PlantedThroughJunction(LaunchedProcess Process, string Real, string Composed);

    /// <summary>
    /// A logger that fails, so the catch-all's own reporting path can be shown
    /// not to defeat it.
    /// </summary>
    private sealed class ThrowingLogger : ILogger
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            _ = Interlocked.Increment(ref _attempts);
            throw new InvalidOperationException("This sink is broken.");
        }
    }
}
