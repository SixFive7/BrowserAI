// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests;

/// <summary>
/// The stray sweep: which browsers it ends, which it leaves alone, and what it does when many
/// BrowserAI processes sweep at the same time.
/// </summary>
/// <remarks>
/// <para>
/// The sweep is built for about a hundred BrowserAI processes at once. Two rules carry most of
/// it. A browser is ended only while the sweep itself holds its session's
/// <c>browserai.lock</c>, taken with <see cref="SessionLock.TryHoldUnownedAsync"/> and never
/// with <c>TryAcquireAsync</c>, which would overwrite the record of the session that crashed. And
/// one machine-wide mutex lets one sweep run at a time; a second one skips.
/// </para>
/// <para>
/// The browser in these tests is a planted copy of the probe. Detection matches on the full
/// image path, so declaring the copy as a provisioned browser runs the same code a real
/// Chromium does, and a run of the suite can never end a browser somebody else owns.
/// </para>
/// <para>
/// The tests that run a sweep share one <c>[NotInParallel]</c> key, because they take the real
/// machine-wide mutex and look at the same planted image: beside another one, a pass would be
/// skipped or would find that its candidate is already gone.
/// </para>
/// </remarks>
internal sealed partial class StraySweepTests
{
    private const string SweepGroup = "stray-sweep";

    private static readonly TimeSpan Patience = TestDefaults.ProcessHang;

    [Test]
    [NotInParallel(SweepGroup)]
    public async Task ASweepEndsABrowserNoSessionHoldsAndLeavesItsProfileExactlyAsItWas()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-kill");
        using var scope = new JobObjectScope();

        var session = await NewSessionDirectoryAsync(scratch, "abandoned");
        var profile = Path.Combine(session, SessionLayout.ProfileFolderName);
        var lockFile = Path.Combine(session, SessionLayout.LockFileName);

        // What a real profile keeps its sign-ins in lies in a folder of its own.
        _ = Directory.CreateDirectory(Path.Combine(profile, "Default", "Network"));
        await File.WriteAllTextAsync(Path.Combine(profile, "Local State"), "the state of the browser");
        await File.WriteAllTextAsync(Path.Combine(profile, "Default", "Network", "Cookies"), "a saved sign-in");

        var before = await File.ReadAllBytesAsync(lockFile);
        var profileBefore = await ContentsAsync(profile);

        var (pid, created) = await PublishAsync(scope, scratch, profile);

        // Waits out a program that passes through the lock file, such as a virus scanner.
        var swept = await TheSecondHalfAsync(pid, created, session);
        var result = swept.LastPass;

        await Assert.That(result.Terminated.Select(entry => entry.ProcessId)).Contains(pid).Because(swept.Account);
        await Assert.That(result.Terminated.Single(entry => entry.ProcessId == pid).Directory).IsEqualTo(session);
        await WaitUntilGoneAsync(pid, created);

        // The profile stays exactly as it was found: nothing repairs it, nothing deletes it, and
        // the record that says what the session was for survives.
        await Assert.That(await File.ReadAllBytesAsync(lockFile)).IsEquivalentTo(before);
        await Assert.That(await ContentsAsync(profile)).IsEqualTo(profileBefore);
        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(session)))?.Purpose).IsEqualTo("session abandoned");
    }

    /// <summary>Every folder and file under a folder, with what each file holds, one line each.</summary>
    private static async Task<string> ContentsAsync(string folder)
    {
        var lines = new List<string>();

        foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetRelativePath(folder, entry);

            lines.Add(Directory.Exists(entry) ? $"{name}, a folder" : $"{name}: {await TestFiles.ReadSharedAsync(entry)}");
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>A live session's browser is never touched.</summary>
    /// <remarks>
    /// The second half waits out the guard's sharing violation and nothing else, because any
    /// program that passes through the lock file makes one pass spare the probe. See
    /// <see cref="TheSecondHalfAsync"/>.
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

            // The reason names both handles that can cause the refusal and claims no live session: the
            // kernel does not say which one it was.
            await Assert.That(why).Contains("is open in a mode the sweep cannot share");
            await Assert.That(why).Contains("or another program has the file open");
            await Assert.That(why).DoesNotContain("live session");
            await Assert.That(ProcessIdentity.IsAlive(pid, created)).IsTrue();
        }

        // The same sweep ends it once nothing holds the directory. Without this half, a sweep that
        // never ended anything would pass.
        var second = await TheSecondHalfAsync(pid, created, session);

        await Assert.That(second.LastPass.Terminated.Select(entry => entry.ProcessId)).Contains(pid).Because(second.Account);
        await WaitUntilGoneAsync(pid, created);
    }

    /// <summary>
    /// The folder <c>profile</c> of a live session can be a session of its own, one that nobody uses. The browser
    /// of the live one stays.
    /// </summary>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task ASessionInsideTheProfileFolderOfALiveOneDoesNotCostItsBrowser()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-nested");
        using var scope = new JobObjectScope();

        var inner = await NewSessionDirectoryAsync(scratch, Path.Combine("outer", SessionLayout.ProfileFolderName));
        var outer = await NewSessionDirectoryAsync(scratch, "outer");

        await Assert.That(Path.Combine(outer, SessionLayout.ProfileFolderName)).IsEqualTo(inner);

        var (pid, created) = await PublishAsync(scope, scratch, inner);

        // Whichever of the two is in use, the browser can be its.
        foreach (var used in (string[])[outer, inner])
        {
            var held = await SessionLock.TryAcquireAsync(
                SessionPath.For(used),
                new SessionLockRequest { Browser = "chromium", Purpose = "driving a checkout flow" },
                NullLogger.Instance);

            await Assert.That(held.Taken).IsTrue();

            await using (held.Acquired)
            {
                var refused = await SweepAsync();

                await Assert.That(refused.Terminated).IsEmpty();
                await Assert.That(refused.Spared.Single(entry => entry.ProcessId == pid).Why).Contains(SessionPath.For(used).LockFile);
                await Assert.That(ProcessIdentity.IsAlive(pid, created)).IsTrue();
            }
        }

        // With neither in use it goes, and it is the outer one's: that is where BrowserAI puts a profile.
        var second = await TheSecondHalfAsync(pid, created, outer);

        await Assert.That(second.LastPass.Terminated.Single(entry => entry.ProcessId == pid).Directory).IsEqualTo(outer).Because(second.Account);
        await WaitUntilGoneAsync(pid, created);
    }

    /// <summary>
    /// A pass that ends a browser holds that session's directory until the browser is gone,
    /// and not until it has been told to end.
    /// </summary>
    /// <remarks>
    /// A process told to end is not gone until its disk requests are done, and can have its files
    /// open until then, so a session resumed in between could meet the browser in its profile. The
    /// stand-in for the browser is held at its end by a debugger (<see cref="HeldAtItsEnd"/>), and
    /// somebody else tries to take the directory all that time.
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task ASweepLetsADirectoryGoOnceTheBrowserItEndedIsGone()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-ending");
        using var scope = new JobObjectScope();

        var session = await NewSessionDirectoryAsync(scratch, "ending");
        var (pid, _) = await PublishAsync(scope, scratch, Path.Combine(session, SessionLayout.ProfileFolderName));
        using var held = await HeldAtItsEnd.AttachAsync(pid, scratch.Path);

        var refusedTheGuard = SessionLock.GuardOpenInAModeTheSweepCannotShare(SessionPath.For(session));
        var ending = held.IsEndingAsync();
        var refusals = new GuardRefusals();

        using var log = new CapturingLoggerProvider();

        var swept = Stopwatch.StartNew();
        var pass = SweepAsync(log.CreateLogger(nameof(StraySweep)));

        // A pass spares it when something else has the lock file open for an instant.
        while (await Task.WhenAny(pass, ending) == pass && (await pass).Terminated.Count is 0)
        {
            var why = string.Join(" | ", (await pass).Spared.Where(entry => entry.ProcessId == pid).Select(static entry => entry.Why));

            await Assert.That(why).IsEqualTo(refusedTheGuard);
            await Assert.That(await refusals.AnotherPassAsync()).IsTrue().Because(refusals.Account);

            pass = SweepAsync(log.CreateLogger(nameof(StraySweep)));
        }

        await ending;

        // The pass comes to its wait in this time. Nobody else may get the directory at any of these tries.
        var takenWhileHeld = 0;

        await held.LetGoInAMomentAsync(async () =>
        {
            var (_, taken) = await SessionLock.TryHoldUnownedAsync(SessionPath.For(session));

            if (taken is not null)
            {
                takenWhileHeld++;
                taken.Dispose();
            }
        });

        var gone = false;

        await WaitUntilAsync(
            async () =>
            {
                var (_, taken) = await SessionLock.TryHoldUnownedAsync(SessionPath.For(session));

                if (taken is null)
                {
                    return false;
                }

                gone = await held.IsGoneAsync();
                taken.Dispose();
                return true;
            },
            "nobody could take the directory after the pass");

        await Assert.That((await pass).Terminated.Select(entry => entry.ProcessId)).Contains(pid);

        // The pass waits for a limited time. When the debugger let go too late for that, the pass says so and is right to let
        // the directory go.
        if ((!gone || takenWhileHeld > 0) && swept.Elapsed >= SessionTimes.ChildTreeEnd && log.Records.Any(static record => record.EventId.Id is 11))
        {
            Tests.Harness.Patience.Say($"The pass ran out of its {SessionTimes.ChildTreeEnd.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} s before the browser was let go, so this run did not test what it does until then.");
            return;
        }

        await Assert.That(takenWhileHeld).IsEqualTo(0).Because("the browser still existed at each of these tries");
        await Assert.That(gone).IsTrue().Because("whoever takes the directory next, a resume for instance, must not meet the browser in it");
    }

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

        // Ended from outside, the way Task Manager would.
        ProcessIdentity.Terminate(pid, created);
        await WaitUntilGoneAsync(pid, created);

        // Windows does not reuse a pid while a handle to its process is open, so the scan opens the
        // handle at the moment it matches and not when it comes to act.
        await Assert.That(candidate.IsStillTheProcessThatWasFound()).IsTrue();
    }

    /// <summary>The identity is checked again right before the process is ended.</summary>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task TerminationIsRefusedWhenTheRecordedCreationTimeNoLongerMatches()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-pid-reuse");
        using var scope = new JobObjectScope();

        var (pid, created) = await PublishAsync(scope, scratch, Path.Combine(scratch.Path, "no-session"));

        // The right pid with the wrong creation time is what a reused pid looks like: the number
        // still opens, and it names another process.
        using var owner = Process.GetProcessById(pid);
        using var stale = new HeldProcess(
            pid,
            created + 1,
            await PlantedProbe.ExecutablePathAsync(),
            new SafeWaitHandle(owner.SafeHandle.DangerousGetHandle(), ownsHandle: false));

        await Assert.That(stale.IsStillTheProcessThatWasFound()).IsFalse();
        await Assert.That(stale.TryTerminate(out var refusal)).IsFalse();
        await Assert.That(refusal).IsNotNull();
        await Assert.That(refusal!).Contains(pid.ToString(System.Globalization.CultureInfo.InvariantCulture));

        // The process it would have ended is still running.
        await Assert.That(ProcessIdentity.IsAlive(pid, created)).IsTrue();
    }

    /// <summary>
    /// A sweeper that dies holding the mutex does not stop later sweeps: Windows gives the mutex to
    /// the next one together with an <c>AbandonedMutexException</c>, and the pass goes on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The order is the test. The kernel object is destroyed with its last handle, so opening the
    /// name after the holder died gives a fresh mutex and an ordinary acquire. The
    /// <c>keepAlive</c> handle prevents that.
    /// </para>
    /// <para>
    /// The mutex is this test's own and not <see cref="LockScopes.Sweep"/>. An abandonment is
    /// reported to the first process that takes the mutex and to no other, so on the product's name
    /// any BrowserAI on the machine could take it first.
    /// </para>
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task AnAbandonedSweepMutexIsAcquiredAndThePassProceedsAnyway()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-abandoned");

        var gate = $@"Global\BrowserAI-Test-{Guid.NewGuid():N}";
        var sweep = new StraySweep([await PlantedProbe.ExecutablePathAsync()], index: null, NullLogger.Instance);

        // Opened before the holder dies, and never acquired.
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

            // The sweep skips while the probe holds the mutex, which proves that the probe has it.
            await Assert.That((await sweep.RunAsync(LockScopes.NeverWaits, gate)).Outcome).IsEqualTo(StraySweepOutcome.Skipped);

            ProcessIdentity.Terminate(holder, holderCreated);
        }

        await WaitUntilGoneAsync(holder, holderCreated);

        // A pass on the product's own name leaves this test's mutex alone.
        await Assert.That((await SweepAsync()).Outcome).IsEqualTo(StraySweepOutcome.Ran);

        // It does not wait, because nothing else can hold this mutex.
        var afterwards = await sweep.RunAsync(LockScopes.NeverWaits, gate);

        await Assert.That(afterwards.GateWasAbandoned).IsTrue();
        await Assert.That(afterwards.Outcome).IsEqualTo(StraySweepOutcome.Ran);

        // The abandonment is reported once: the next pass is ordinary.
        var next = await sweep.RunAsync(LockScopes.NeverWaits, gate);

        await Assert.That(next.GateWasAbandoned).IsFalse();
        await Assert.That(next.Outcome).IsEqualTo(StraySweepOutcome.Ran);
    }

    /// <summary>
    /// The sweep reclaims live-instance markers whose holders are gone, and leaves a held one
    /// where it is.
    /// </summary>
    /// <remarks>
    /// Reclaiming a live instance's marker would hide that instance from every later census, and
    /// an update could then end it.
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

        // Opened the way the product does it, so the kernel's sharing rule is what is tested.
        var peer = new FileStream(held, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous);

        try
        {
            // The files were just written, and a virus scanner that has one open counts as its holder.
            await TestFiles.WaitUntilOthersLetGoAsync(stale);

            var result = await new StraySweep([], index: null, NullLogger.Instance, profileLockImages: null, paths.RootAppDir).RunAsync(GatePatience);

            await Assert.That(result.Outcome).IsEqualTo(StraySweepOutcome.Ran);
            await Assert.That(result.LiveMarkers).IsNotNull();
            await Assert.That(result.LiveMarkers!.Outcome).IsEqualTo(LiveMarkerReclaimOutcome.Ran);
            await Assert.That(result.LiveMarkers.Reclaimed).IsEqualTo(1);
            await Assert.That(result.LiveMarkers.Held).IsEqualTo(1);

            await Assert.That(File.Exists(stale)).IsFalse();
            await Assert.That(File.Exists(held)).IsTrue();

            // The pass says so on the one line it logs.
            await Assert.That(result.Summary).Contains("liveMarkers=[outcome=Ran reclaimed=1 held=1");
        }
        finally
        {
            await peer.DisposeAsync();
        }

        // Only the open handle protected that marker.
        await (await TestFiles.OpenAloneAsync(held, FileAccess.Read)).DisposeAsync();

        var second = await new StraySweep([], index: null, NullLogger.Instance, profileLockImages: null, paths.RootAppDir).RunAsync(GatePatience);

        await Assert.That(second.LiveMarkers!.Reclaimed).IsEqualTo(1);
        await Assert.That(File.Exists(held)).IsFalse();
    }

    /// <summary>
    /// A sweep built without an <see cref="IAppPaths"/> reclaims nothing and says so.
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> and not a result with zeros: having no marker folder to look in is
    /// another fact than having looked and found nothing, and the summary line has to show which.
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
    /// A pass that had the gate removes what older BrowserAI versions left in Playwright's server
    /// registry, even when it ended nothing.
    /// </summary>
    /// <remarks>
    /// <see cref="ServerRegistryResidueTests"/> says which files those are. The registry here is
    /// planted in scratch.
    /// </remarks>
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

        // The file was just written, and a pass tries it once.
        await (await TestFiles.OpenAloneAsync(gone, FileAccess.Read)).DisposeAsync();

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

        // The background's sweep and the --sweep pass build the same StraySweep, which takes the one
        // name above. A second spelling is how two sweepers would come to run at the same time, so
        // the source is read.
        var program = string.Concat(
            await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "Program.cs")),
            await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "Program.Background.cs")));

        await Assert.That(program).DoesNotContain("BrowserAI-Sweep");
        await Assert.That(Regex.Count(program, @"CreateSweepAsync\(paths, ", RegexOptions.None, ScanPatience)).IsEqualTo(2);
    }

    /// <summary>The product never waits for the sweep gate. Only the suite does.</summary>
    /// <remarks>
    /// <para>
    /// Every BrowserAI sweeps at startup, so if each one waited, a hundred of them would queue to do
    /// work the first one has done. The overload that waits is for tests that need their own pass to
    /// run. In <c>src</c> a pass may be handed <c>LockScopes.NeverWaits</c> and nothing else.
    /// </para>
    /// <para>
    /// The scan cannot see a call whose line does not mention the sweep and is not in the sweep's
    /// own file. An argument with parentheses of its own is reported up to the first closing one,
    /// which is enough to name the offender.
    /// </para>
    /// </remarks>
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

        // The entries are joined with brackets, so that an empty argument list reads as one entry
        // and not as none.
        static string arguments(string line, string file) =>
            string.Join(" · ", SweepPassArguments(line, file).Select(argument => $"[{argument}]"));

        await Assert.That(arguments("            _ = await (await CreateSweepAsync(paths, installRoot, factory).ConfigureAwait(false)).RunAsync().ConfigureAwait(false);", "Program.cs")).IsEqualTo("[]");
        await Assert.That(arguments("                _ = await (await create().ConfigureAwait(false)).RunAsync().ConfigureAwait(false);", "StraySweep.cs")).IsEqualTo("[]");
        await Assert.That(arguments("            _ = await (await CreateSweepAsync(paths, installRoot, factory).ConfigureAwait(false)).RunAsync(LockScopes.PerDirectoryGate).ConfigureAwait(false);", "Program.cs"))
            .IsEqualTo("[LockScopes.PerDirectoryGate]");

        // The declaration is no call, so its parameter is no argument. The one argument on the
        // second line is.
        await Assert.That(arguments("    public async Task<StraySweepResult> RunAsync(TimeSpan gatePatience)", "StraySweep.cs")).IsEmpty();
        await Assert.That(arguments("    public Task<StraySweepResult> RunAsync() => RunAsync(LockScopes.NeverWaits);", "StraySweep.cs"))
            .IsEqualTo("[LockScopes.NeverWaits]");

        // The task that starts the background's pass is no pass.
        await Assert.That(arguments("        _ = Task.Run(async () =>", "StraySweep.cs")).IsEmpty();

        // A line with no sweep on it is left alone.
        await Assert.That(arguments("        VelopackApp.Build().Run(args);", "Program.cs")).IsEmpty();

        // A sweep's walk handed to the file-system thread is no pass.
        await Assert.That(arguments("            LitterRemoved = await FileSystemThread.RunAsync(SweepLitter).ConfigureAwait(false),", "SessionIndex.cs")).IsEmpty();
        await Assert.That(arguments("        await FileSystemThread.RunAsync(() => Sweep(paths.InstanceRoot, logger)).ConfigureAwait(false);", "InstanceDirectory.cs")).IsEmpty();

        // The scan found the three real calls: the delegation and the two entry points.
        await Assert.That(passes).IsGreaterThanOrEqualTo(3);
    }

    /// <summary>What one line hands a sweep pass, one entry for each call it makes.</summary>
    private static string[] SweepPassArguments(string line, string file)
    {
        // By the expression or by the file, because the background thread's own call,
        // `create().RunAsync()`, names no sweep and stands in the sweep's own file.
        if (!line.Contains("Sweep", StringComparison.Ordinal) && !string.Equals(file, "StraySweep.cs", StringComparison.Ordinal))
        {
            return [];
        }

        // A declaration is no call. It is removed first, so that the delegation
        // `RunAsync() => RunAsync(LockScopes.NeverWaits)` still reports the argument it passes.
        var calls = Regex.Replace(
            line,
            @"\b(?:public|private|internal|protected)[^;{=]*\bRunAsync\([^)]*\)",
            string.Empty,
            RegexOptions.None,
            ScanPatience);

        // `FileSystemThread.RunAsync(SweepLitter)` hands work to a thread and waits for no gate.
        return [.. Regex.Matches(calls, @"(?<!FileSystemThread\.)\bRunAsync\((?<argument>[^)]*)\)", RegexOptions.None, ScanPatience)
            .Select(match => match.Groups["argument"].Value.Trim())];
    }

    /// <summary>
    /// The sweeper finds a browser it launched itself, in the interactive session.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Message windows belong to one window station and desktop. A sweeper in session 0 sees none
    /// of them, finds nothing and reports a clean machine. This is also the only test that proves
    /// that a real Chromium publishes what the attribution reads. It only finds: a sweep that
    /// declared the real Chromium as its own could end every other test's browser.
    /// </para>
    /// <para>
    /// The <c>[NotInParallel]</c> has no key on purpose. The browser's profile lies in a session
    /// folder that nothing holds a lock on, and every BrowserAI process sweeps at startup, so any
    /// test that starts one while this browser runs would end it with exit code 1. A key would
    /// only keep the other sweep tests away.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [NotInParallel]
    public async Task TheSweeperFindsARealBrowserItLaunchedItselfInTheInteractiveSession()
    {
        // A machine without a provisioned browser has to fail or skip loudly here, and not pass.
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        var chromium = BrowserAiPaths.ExpectedChromiumExecutable;

        using var scratch = await ScratchDirectory.CreateAsync("sweep-real-browser");
        using var scope = new JobObjectScope();

        var session = await NewSessionDirectoryAsync(scratch, "real");
        var profile = Path.Combine(session, SessionLayout.ProfileFolderName);

        // `about:blank` and not `--no-startup-window`: a headless Chromium with no window and nothing
        // to do exits within a second or so. The log file is asked for because on Windows Chromium
        // does not write to stderr why a start failed.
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

        // The browser is still running, so a live process was attributed.
        await Assert.That(ProcessIdentity.IsAlive(browser.Id, browserCreated)).IsTrue();

        // Found by its full image path.
        await Assert.That(attributed.Candidates).Contains(browser.Id);

        // Attribution tied that pid to the profile the session owns.
        await Assert.That(attributed.Attributed).IsEqualTo(profile);
        await Assert.That(attributed.WindowOwner).IsEqualTo(browser.Id);
    }

    /// <summary>
    /// When a launched browser is gone before it published a window, the failure message carries a
    /// desktop-heap reading taken at that moment.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A full desktop heap kills Chromium before it creates a window, and no Windows API reports
    /// how much of a desktop heap is in use: <c>UOI_HEAPSIZE</c> gives its size only. The one way
    /// to know is to try the allocation on the same desktop at that instant.
    /// </para>
    /// <para>
    /// Only the presence of the reading is asserted, and not its verdict, which depends on what
    /// else is on the desktop. The browser that dies is the probe without arguments, which prints
    /// nothing and exits. It is the probe's own build output and not the planted copy, so no sweep
    /// sees it as a candidate.
    /// </para>
    /// </remarks>
    [Test]
    public async Task ABrowserGoneBeforeItsWindowAppearedIsAskedWhetherTheDesktopHeapWasSpent()
    {
        using var scratch = await ScratchDirectory.CreateAsync("attribution-died-early");
        using var scope = new JobObjectScope();

        var browser = await scope.LaunchAsync(ProbeExecutable, scratch.Path);
        var created = ProcessIdentity.CreationTimeOf(browser.Id);

        // Gone before the loop starts, so the branch is taken on its first pass.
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

        // Exactly one verdict: two would mean a reading that was not taken.
        await Assert.That(DesktopHeapProbe.Verdicts.Count(failure.Message.Contains)).IsEqualTo(1);

        // The rest of the account is still there.
        await Assert.That(failure.Message).Contains("exited before it published a message window");
        await Assert.That(failure.Message).Contains("--- the machine at that instant ---");
    }

    /// <summary>
    /// Entries written while the index is being swept are not lost: in a race of many writes and sweeps, and in the one order
    /// that a race may not meet, where a session is new between the sweep's walk and what it removes.
    /// </summary>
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

        // Written before anything sweeps, or a writer that has not started yet would leave this test
        // looking at an empty index.
        foreach (var session in live)
        {
            await index.RecordUntilKnownAsync(session);
        }

        using var stop = new CancellationTokenSource();
        var passes = 0;

        // One side writes the way `init` and `resume` do, without a lock. The other side sweeps, over
        // and over.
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

        try
        {
            await WaitUntilAsync(() => Volatile.Read(ref passes) is not 0 || writer.IsCompleted, "the writer never wrote every entry once");

            // The round of writes that runs now began before the first sweep. The one after it begins and ends beside them.
            var beside = Volatile.Read(ref passes) + 2;
            var waited = Stopwatch.StartNew();

            for (var sweeps = 0; sweeps < 25 || (Volatile.Read(ref passes) < beside && !writer.IsCompleted && waited.Elapsed < TestDefaults.InProcessHang); sweeps++)
            {
                var swept = await index.SweepAsync();

                // A live session's entry is never removable.
                await Assert.That(swept.Removed.Where(entry => live.Any(session => string.Equals(session.IndexKey, entry.Key, StringComparison.OrdinalIgnoreCase)))).IsEmpty();
            }

            await Assert.That(Volatile.Read(ref passes)).IsGreaterThanOrEqualTo(beside);
        }
        finally
        {
            // Also when an assertion failed, or it would write into a folder that is being removed. What it failed with itself
            // is thrown here.
            await stop.CancelAsync();
            await writer.WaitAsync(TestDefaults.InProcessHang);
        }

        var walked = await index.FollowAsync();
        var late = SessionPath.For(await NewSessionDirectoryAsync(scratch, "new-meanwhile"));

        await index.RecordUntilKnownAsync(late);
        _ = await index.RemoveWhatLeadsNowhereAsync(walked);

        await Assert.That(index.Knows(late)).IsTrue();

        var followed = await index.FollowAsync();

        foreach (var session in live)
        {
            await Assert.That(followed.Any(entry => string.Equals(entry.Key, session.IndexKey, StringComparison.OrdinalIgnoreCase))).IsTrue();
        }
    }

    /// <summary>A pointer whose directory came back before the delete is kept.</summary>
    /// <remarks>
    /// An <c>init</c> can still land between that check and the delete. This is accepted: every
    /// <c>init</c> and <c>resume</c> writes the pointer again, so a lost one is invisible for one
    /// cycle. A lock on the index would put a machine-wide lock in the start of every session.
    /// </remarks>
    [Test]
    public async Task APointerWhoseDirectoryCameBackBeforeTheDeleteIsKeptAndOneThatIsLostComesStraightBack()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-index-recheck");

        var paths = new LocalAppDataPaths(scratch.Path);
        var index = new SessionIndex(paths, NullLogger.Instance);

        var directory = await NewSessionDirectoryAsync(scratch, "flickering");
        var session = SessionPath.For(directory);
        await index.RecordUntilKnownAsync(session);

        // What an enumeration would read right before an `init` makes the directory again.
        await Assert.That(string.Join(Environment.NewLine, await ScratchDirectory.RemoveTreeWhenReleasedAsync(directory, TestDefaults.InProcessHang))).IsEmpty();
        var walk = await index.FollowAsync();
        var stale = walk.Single(entry => string.Equals(entry.Key, session.IndexKey, StringComparison.OrdinalIgnoreCase));

        await Assert.That(stale.State).IsEqualTo(SessionIndexEntryState.DirectoryMissing);
        await Assert.That(stale.IsRemovable).IsTrue();

        // The `init` lands, and has not written its entry yet.
        _ = await NewSessionDirectoryAsync(scratch, "flickering");

        // The rest of that sweep looks again right before it deletes.
        var swept = await index.RemoveWhatLeadsNowhereAsync(walk);

        await Assert.That(swept.Removed).IsEmpty();
        await Assert.That(swept.Kept.Count).IsEqualTo(1);
        await Assert.That((await index.FollowAsync()).Any(entry => string.Equals(entry.Key, session.IndexKey, StringComparison.OrdinalIgnoreCase))).IsTrue();

        // The control: with the folder still gone, the same walk costs the entry. One that a virus scanner has open for a
        // moment is the next try's.
        await Assert.That(string.Join(Environment.NewLine, await ScratchDirectory.RemoveTreeWhenReleasedAsync(directory, TestDefaults.InProcessHang))).IsEmpty();

        var tries = 0;

        await WaitUntilAsync(
            async () =>
            {
                tries++;
                return (await index.RemoveWhatLeadsNowhereAsync(walk)).Removed.Count is 1;
            },
            "no sweep removed the entry of a folder that is gone");
        await OutputLine.SayAsync($"The entry of the folder that is gone was removed at try {tries.ToString(CultureInfo.InvariantCulture)}.");

        // A lost entry comes back with the next `init` or `resume`.
        _ = await NewSessionDirectoryAsync(scratch, "flickering");
        await index.RecordUntilKnownAsync(session);

        await Assert.That((await index.FollowAsync()).Any(entry => string.Equals(entry.Key, session.IndexKey, StringComparison.OrdinalIgnoreCase))).IsTrue();
    }

    /// <summary>Two sweepers contend for one machine-wide name, and only one of them runs.</summary>
    /// <remarks>
    /// Two sweeps in two logon sessions cannot be made from one logon. What makes that case correct
    /// is tested: the name begins with <c>Global\</c>, so it is one kernel object for all logon
    /// sessions. A <c>Local\</c> name would be one per session, and two sweeps would run.
    /// </remarks>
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
        var report = await ProbeReport.ReadAsync(ready, Patience);

        await Assert.That(LockScopes.Sweep).StartsWith(@"Global\");
        await Assert.That((string?)report["acquisition"]).IsNotEqualTo(nameof(MutexAcquisition.NotAcquired));
        await Assert.That((string?)report["mutexName"]).IsEqualTo(LockScopes.Sweep);

        var skipped = await Sweep();

        // The probe holds the mutex for its whole life, so a pass that queued would return Ran.
        await Assert.That(skipped.Outcome).IsEqualTo(StraySweepOutcome.Skipped);

        // It did no work: nothing was looked at and nothing was touched.
        await Assert.That(skipped.Candidates).IsEqualTo(0);
        await Assert.That(skipped.Terminated).IsEmpty();
        await Assert.That(ProcessIdentity.IsAlive(pid, created)).IsTrue();
    }

    [Test]
    public async Task NothingTheSweepCanDoEndsTheProcess()
    {
        using var capturing = new CapturingLoggerProvider();
        var logger = capturing.CreateLogger("BrowserAI.Sweep");

        // A broken payload throws here: the sweep reads browsers.json to know which executables are
        // BrowserAI's.
        StraySweep.StartInBackground(
            () => throw new FileNotFoundException("browsers.json is not there"),
            logger);

        await WaitUntilAsync(() => capturing.Records.Any(record => record.Level is LogLevel.Error), "no error was logged", Patience);

        var failure = capturing.Records.Single(record => record.Level is LogLevel.Error);

        await Assert.That(failure.Exception).IsTypeOf<FileNotFoundException>();
        await Assert.That(failure.Message).Contains("Nothing was terminated");

        // A logger that throws leaves the catch-all no way to report, and still nothing may escape.
        var throwing = new ThrowingLogger();
        StraySweep.StartInBackground(() => Task.FromResult(new StraySweep([], index: null, throwing)), throwing);

        await WaitUntilAsync(() => throwing.Attempts >= 2, "nothing was logged a second time", Patience);

        // Reaching this line is the assertion: an exception that escapes a background thread ends the
        // process.
        await Assert.That(throwing.Attempts).IsGreaterThanOrEqualTo(2);
    }

    /// <summary>The sweep never writes to <c>stdout</c>, which carries the MCP messages.</summary>
    /// <remarks>
    /// Measured from outside, over a child's pipe: <c>stdout</c> belongs to the whole process, so a
    /// test host that redirects <see cref="Console.Out"/> would measure its own redirection.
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

        var refusedTheGuard = SessionLock.GuardOpenInAModeTheSweepCannotShare(SessionPath.For(session));
        var refusals = new GuardRefusals();
        JsonNode census;

        // A pass spares the candidate when another program has the session's lock file open for a moment, so
        // another one follows. Each of them has to be silent.
        do
        {
            var report = Path.Combine(scratch.Path, $"sweep-{Guid.NewGuid():N}.json");

            // The probe waits for the gate, so its pass runs and the silence is that of a pass that did
            // something.
            var run = await ProbeProcess.RunInAsync(
                scratch.Path,
                "stray-sweep",
                report,
                await PlantedProbe.ExecutablePathAsync(),
                ((int)GatePatience.TotalMilliseconds).ToString(CultureInfo.InvariantCulture));

            await Assert.That(run.ExitCode).IsEqualTo(0);
            await Assert.That(run.StandardOutput).IsEmpty();

            census = await ProbeReport.ReadAsync(report, Patience);

            // The pass ran and found the candidate.
            await Assert.That((string?)census["outcome"]).IsEqualTo(nameof(StraySweepOutcome.Ran));
            await Assert.That((int)census["candidates"]!).IsGreaterThanOrEqualTo(1);
        }
        while (census["spared"]!.AsArray().Any(entry => (int)entry!["pid"]! == pid && string.Equals((string?)entry["why"], refusedTheGuard, StringComparison.Ordinal))
            && await refusals.AnotherPassAsync());

        // The last pass ended it.
        await Assert.That((int)census["terminated"]!).IsGreaterThanOrEqualTo(1).Because($"{refusals.Account} The last pass said: {census.ToJsonString()}");
        await WaitUntilGoneAsync(pid, created);
    }

    /// <summary>
    /// A window title that is a network path is refused on its characters, before anything touches
    /// the file system.
    /// </summary>
    /// <remarks>
    /// Opening a path on a share that does not answer blocks for about 21 seconds on Windows, while
    /// the sweep holds the machine-wide mutex.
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

        // Only the string check fills `RejectedTitles`, so a title in it proves that no path was
        // formed from it.
        await Assert.That(result.RejectedTitles).Contains(Unc);
        await Assert.That(result.Terminated).IsEmpty();
        await Assert.That(ProcessIdentity.IsAlive(pid, created)).IsTrue();
    }

    /// <summary>A title on a mapped network drive letter is refused too.</summary>
    /// <remarks>
    /// Such a title passes every check on its characters, and opening it costs the same 22 seconds.
    /// The pass reads every title on the machine, and any program can register
    /// <c>Chrome_MessageWindow</c> with a title of its choice. <c>VolumeIdentity</c> answers what
    /// the letter stands for without a call to the file system.
    /// </remarks>
    [Test]
    public async Task AMappedNetworkDriveTitleIsRefusedThoughItIsSpelledLocally()
    {
        using var mapped = DosDeviceAlias.MappedTo(@"10.255.255.1\share");

        var title = mapped.PathTo("profile");

        // This title passes every check on its characters.
        await Assert.That(title.Length).IsGreaterThanOrEqualTo(3);
        await Assert.That(char.IsAsciiLetter(title[0])).IsTrue();
        await Assert.That(title[1]).IsEqualTo(':');
        await Assert.That(title[2]).IsEqualTo('\\');

        // It is refused, because the letter leads to the network.
        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(title)).IsFalse();

        // A real local letter still passes.
        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(
            Path.Combine(Path.GetTempPath(), "profile"))).IsTrue();
    }

    /// <summary>A letter that stands in for a folder on a mapped drive is refused too.</summary>
    /// <remarks>
    /// Windows does not call such a letter <c>DRIVE_REMOTE</c>, and opening it costs the same 21
    /// seconds when the share does not answer.
    /// </remarks>
    [Test]
    public async Task ATitleOnALetterSubstitutedOntoAMappedDriveIsRefusedToo()
    {
        using var mapped = DosDeviceAlias.MappedTo(@"10.255.255.1\share");
        using var substituted = DosDeviceAlias.Substituting(mapped.PathTo("profiles"));

        var title = substituted.PathTo("profile");

        // One step is not enough to see it: this answer says that the letter stands in for a folder,
        // and not where that folder is.
        await Assert.That(BrowserAI.Interop.VolumeIdentity.Of(title).Kind).IsEqualTo(BrowserAI.Interop.VolumeKind.Substituted);

        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(title)).IsFalse();

        // A letter that stands in for a local folder is still admitted. Refusing it would hide a
        // stray browser from the sweep.
        using var scratch = await ScratchDirectory.CreateAsync("sweep-local-subst");
        using var local = DosDeviceAlias.Substituting(scratch.Path);

        await Assert.That(StraySweep.IsRootedLocalDriveLetterPath(local.PathTo("profile"))).IsTrue();
    }

    [Test]
    [NotInParallel(SweepGroup)]
    public async Task ACandidateNoWindowClaimsIsReportedLoudlyAndLeftRunning()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-unattributable");
        using var scope = new JobObjectScope();

        // A candidate with no window at all: nothing says which directory it belongs to.
        var (plantedPid, plantedCreated) = await StartPlantedAsync(scope, scratch);
        using var capturing = new CapturingLoggerProvider();

        var result = await SweepAsync(capturing.CreateLogger("BrowserAI.Sweep"));

        await Assert.That(result.Unattributable.Select(entry => entry.ProcessId)).Contains(plantedPid);
        await Assert.That(result.Terminated).IsEmpty();
        await Assert.That(ProcessIdentity.IsAlive(plantedPid, plantedCreated)).IsTrue();

        var reported = capturing.Records.Single(record => record.Level is LogLevel.Warning && record.Message.Contains("could not attribute", StringComparison.Ordinal));

        await Assert.That(reported.Message).Contains("Nothing was terminated");

        // Without case: the drive letter here is the one the test host was started with, and Windows
        // always reports it in upper case.
        await Assert.That(reported.Message).Contains(await PlantedProbe.ExecutablePathAsync(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Detection matches BrowserAI's own executables and nothing else that runs on this machine,
    /// so the sweep can never close a developer's browser.
    /// </summary>
    /// <remarks>
    /// Checked against the whole machine. The likely mistake is
    /// <c>%LOCALAPPDATA%\ms-playwright</c>, which a plain Playwright install leaves behind with the
    /// same Chromium revision. A copy planted at such a path covers a machine that has no such
    /// folder.
    /// </remarks>
    [Test]
    public async Task DetectionMatchesOnlyTheBinariesBrowserAiProvisionedAndMissesTheLegacyTree()
    {
        string[] ours = [BrowserAiPaths.ExpectedChromiumExecutable, BrowserAiPaths.FirefoxExecutable];

        using var scratch = await ScratchDirectory.CreateAsync("sweep-foreign");
        using var scope = new JobObjectScope();

        // A process at the kind of path a plain Playwright install uses.
        var legacyShape = Path.Combine(
            scratch.Path,
            "ms-playwright",
            $"chromium_headless_shell-{BrowserAiPaths.ChromiumRevision}",
            "chrome-headless-shell-win64");

        var (planted, plantedPath) = await PlantedProcess.StartInAsync(scope, legacyShape, scratch.Path);

        using var scan = BrowserProcesses.ScanFor(ours);
        var candidates = scan.Candidates.Select(candidate => candidate.ProcessId).ToHashSet();

        // Compared without case, as the scan does it: Windows reports the drive letter in upper case,
        // whatever this host was started from.
        foreach (var candidate in scan.Candidates)
        {
            await Assert.That(ours).Contains(candidate.ImagePath, StringComparer.OrdinalIgnoreCase);
        }

        await Assert.That(candidates).DoesNotContain(planted.Id);
        await Assert.That(File.Exists(plantedPath)).IsTrue();

        // The scan did look at the whole machine.
        await Assert.That(scan.Enumerated).IsGreaterThan(100);
        await Assert.That(scan.Opened).IsGreaterThan(50);

        // And every live process from a real %LOCALAPPDATA%\ms-playwright, found by its folder and
        // not by its name.
        var legacyRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ms-playwright");

        foreach (var legacy in BrowserProcesses.RunningFrom(legacyRoot))
        {
            await Assert.That(candidates).DoesNotContain(legacy.ProcessId);
        }
    }

    /// <summary>The executables the sweep looks for are the ones that exist.</summary>
    [Test]
    public async Task TheProvisionedExecutablesAreComposedFromTheResolvedRevisionRatherThanSpelled()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);

        // The harness composes these from the committed snapshot and the product from the payload, so
        // the two are independent.
        string[] expected = [BrowserAiPaths.ExpectedChromiumExecutable, BrowserAiPaths.FirefoxExecutable];

        foreach (var executable in expected)
        {
            await Assert.That(await ProvisionedBrowsers.ExecutablesAsync(BrowserAiPaths.BrowsersDirectory, manifest)).Contains(executable);
        }

        // A folder that is not there yet, as before the first download: this build's two and nothing else.
        using var scratch = await ScratchDirectory.CreateAsync("sweep-executables");

        var root = Path.Combine(scratch.Path, "browsers");
        var ours = expected.Select(executable => Path.Combine(root, Path.GetRelativePath(BrowserAiPaths.BrowsersDirectory, executable))).ToArray();

        await Assert.That(await ProvisionedBrowsers.ExecutablesAsync(root, manifest)).IsEquivalentTo(ours);
    }

    /// <summary>
    /// The sweep also looks for the browsers of other revisions. After an update a stray that the version
    /// before it left behind runs from an older one, and that one's folder cannot go while it runs.
    /// </summary>
    [Test]
    public async Task TheSweepLooksForEveryRevisionInTheBrowsersFolderAndForNoOtherFolder()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var scratch = await ScratchDirectory.CreateAsync("sweep-revisions");

        var manifest = await BrowsersManifest.ReadAsync(RepositoryPayload.Layout);
        var ofThisBuild = await ProvisionedBrowsers.ExecutablesAsync(scratch.Path, manifest);

        // Two older revisions, and folders that hold neither browser.
        foreach (var name in (string[])["chromium-1000", "firefox-1000", "chromium_headless_shell-1000", "chromium-", "chromium-old", "ffmpeg-1000", ".links"])
        {
            _ = Directory.CreateDirectory(Path.Combine(scratch.Path, name));
        }

        // This build's own is there as well, and is named once.
        _ = Directory.CreateDirectory(Path.Combine(scratch.Path, manifest.For(ProvisionedBrowsers.Chromium).DirectoryName));

        var olderChromium = Path.Combine(scratch.Path, "chromium-1000", "chrome-win64", "chrome.exe");
        var olderFirefox = Path.Combine(scratch.Path, "firefox-1000", "firefox", "firefox.exe");

        await Assert.That(await ProvisionedBrowsers.ExecutablesAsync(scratch.Path, manifest)).IsEquivalentTo([.. ofThisBuild, olderChromium, olderFirefox]);

        // The sweep finds a Firefox's session in another way, so it asks for that family alone too.
        await Assert.That(await ProvisionedBrowsers.ExecutablesForAsync(ProvisionedBrowsers.Firefox, scratch.Path, manifest))
            .IsEquivalentTo([ofThisBuild.Single(path => path.EndsWith("firefox.exe", StringComparison.Ordinal)), olderFirefox]);
    }

    /// <summary>
    /// A stray Firefox is matched to its session when a link lies above the browsers folder, as with a
    /// profile that was moved to another drive.
    /// </summary>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task AFirefoxUnderAJunctionIsMatchedToItsSessionByItsProfilesLock()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-junctioned-firefox");
        using var scope = new JobObjectScope();

        // The stand-in is started through the junction, and Windows reports it under the junction's target.
        var planted = await PlantedProbe.ExecutablePathAsync();
        var link = Path.Combine(scratch.Path, "browsers");
        await PathAliases.JunctionAsync(link, Path.GetDirectoryName(planted)!);

        var firefox = Path.Combine(link, Path.GetFileName(planted));
        var (index, session) = await NewIndexedSessionAsync(scratch, "abandoned");
        var browser = await StartHoldingAsync(scope, scratch, firefox, session);

        var (swept, account) = await SweepFirefoxAsync(firefox, index, browser, session);

        await Assert.That(swept.AttributedByProfileLock).IsEqualTo(1).Because(account);
        await Assert.That(swept.Terminated.Select(entry => entry.ProcessId)).Contains(browser).Because(account);
        await Assert.That(swept.Terminated.Single(entry => entry.ProcessId == browser).Directory).IsEqualTo(session);
    }

    /// <summary>A pass that looks for a Firefox's session opens no session's record.</summary>
    /// <remarks>
    /// Opening a record leaves a <c>-shm</c> and a <c>-wal</c> file beside it, in a folder the pass has no
    /// other business in. A record that cannot be read says nothing about who holds the profile either.
    /// </remarks>
    [Test]
    [NotInParallel(SweepGroup)]
    public async Task LookingForTheSessionOfAFirefoxOpensNoRecordAndNeedsNoneThatCanBeRead()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-no-records");
        using var scope = new JobObjectScope();

        var firefox = await PlantedProbe.ExecutablePathAsync();

        // One session whose record is no database any more, and one that has nothing to do with it.
        var (index, damaged) = await NewIndexedSessionAsync(scratch, "damaged");
        var (_, bystander) = await NewIndexedSessionAsync(scratch, "bystander");

        await File.WriteAllTextAsync(Path.Combine(damaged, SessionLayout.DataFileName), "this is no database");

        var before = FilesIn(bystander);
        var browser = await StartHoldingAsync(scope, scratch, firefox, damaged);

        var (swept, account) = await SweepFirefoxAsync(firefox, index, browser, damaged);

        await Assert.That(swept.Terminated.Select(entry => entry.ProcessId)).Contains(browser).Because(account);
        await Assert.That(FilesIn(bystander)).IsEquivalentTo(before);
    }

    private static string[] FilesIn(string directory) => [.. Directory.EnumerateFiles(directory).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>A session that nobody holds, with its entry in an index of the test's own.</summary>
    private static async Task<(SessionIndex Index, string Directory)> NewIndexedSessionAsync(ScratchDirectory scratch, string label)
    {
        var directory = await NewSessionDirectoryAsync(scratch, label);
        var index = new SessionIndex(new LocalAppDataPaths(Path.Combine(scratch.Path, "app")), NullLogger.Instance);

        await index.RecordUntilKnownAsync(SessionPath.For(directory));
        _ = Directory.CreateDirectory(Path.Combine(directory, SessionLayout.ProfileFolderName));

        return (index, directory);
    }

    /// <summary>
    /// Starts a stand-in for a Firefox that holds the lock of a session's profile, and returns its pid.
    /// </summary>
    private static async Task<int> StartHoldingAsync(JobObjectScope scope, ScratchDirectory scratch, string image, string session)
    {
        var ready = Path.Combine(scratch.Path, $"holding-{Guid.NewGuid():N}.json");
        var profile = Path.Combine(session, SessionLayout.ProfileFolderName);
        var process = await scope.LaunchAsync(image, scratch.Path, "hold-file", FirefoxProfile.LockFileIn(profile), ready);

        _ = await ProbeReport.ReadAsync(ready, Patience);
        await PlantedProbe.WaitUntilDetectableAsync([image], process.Id);

        return process.Id;
    }

    /// <summary>
    /// Passes over the stand-in for a Firefox. One is made again only while the session's lock file is what spared it,
    /// because any program that passes through that file makes one pass do so.
    /// </summary>
    /// <remarks>Bounded as <see cref="TheSecondHalfAsync"/> is, by <see cref="GuardRefusals"/>.</remarks>
    private static async Task<(StraySweepResult Swept, string Account)> SweepFirefoxAsync(string firefox, SessionIndex index, int browser, string session)
    {
        var refusedTheGuard = SessionLock.GuardOpenInAModeTheSweepCannotShare(SessionPath.For(session));
        var refusals = new GuardRefusals();

        while (true)
        {
            var swept = await new StraySweep([firefox], index, NullLogger.Instance, [firefox]).RunAsync(GatePatience);

            if (!swept.Spared.Any(entry => entry.ProcessId == browser && string.Equals(entry.Why, refusedTheGuard, StringComparison.Ordinal))
                || !await refusals.AnotherPassAsync())
            {
                return (swept, $"{refusals.Account} The last pass: {swept.Summary}, and it spared {string.Join(" | ", swept.Spared)}");
            }
        }
    }

    /// <summary>
    /// With a junction above the install root, detection still matches the executable, through the
    /// path the file system reports.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>Path.Combine</c> never resolves a link, and <c>QueryFullProcessImageNameW</c> answers with
    /// the resolved path. A relocated user profile, a redirected <c>AppData</c>, a <c>subst</c>ed
    /// letter or an 8.3 name therefore makes the two strings differ, and a scan that knows one
    /// spelling finds nothing on every pass. The junction here is a real one, made with
    /// <c>mklink /J</c>, and the process runs through it, as BrowserAI starts its browsers.
    /// </para>
    /// <para>
    /// The stranger in the same folder is no candidate: the scan knows a second spelling of the
    /// same file, and still matches whole paths and never a folder or a name.
    /// </para>
    /// </remarks>
    [Test]
    public async Task DetectionSeesABinaryThroughAJunctionedRootAndStillSeesNothingElseInIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("sweep-junctioned-root");
        using var scope = new JobObjectScope();

        // `real` is where the bytes are, `link` is the spelling everything above the root uses.
        var real = Path.Combine(scratch.Path, "real");
        var link = Path.Combine(scratch.Path, "link");

        _ = Directory.CreateDirectory(real);
        await PathAliases.JunctionAsync(link, real);

        var ours = await LaunchThroughAsync(scope, real, link, "ours");
        var stranger = await LaunchThroughAsync(scope, real, link, "stranger");

        // Started by the junction's spelling, reported by the target's.
        var reported = BrowserProcesses.RunningFrom(real).Single(entry => entry.ProcessId == ours.Process.Id);

        // Without case: Windows reports the drive letter in upper case, whatever started the host.
        await Assert.That(reported.ImagePath).IsEqualTo(ours.Real, StringComparison.OrdinalIgnoreCase);
        await Assert.That(string.Equals(reported.ImagePath, ours.Composed, StringComparison.OrdinalIgnoreCase)).IsFalse();

        // The scan is given only the spelling Path.Combine made, as ProvisionedBrowsers.ExecutablesAsync
        // gives it, and finds the process all the same.
        using var scan = BrowserProcesses.ScanFor([ours.Composed]);
        var candidates = scan.Candidates.Select(candidate => candidate.ProcessId).ToList();

        await Assert.That(candidates).Contains(ours.Process.Id);

        // The stranger's image is not one of BrowserAI's.
        await Assert.That(candidates).DoesNotContain(stranger.Process.Id);
        await Assert.That(ProcessIdentity.IsAlive(stranger.Process.Id, ProcessIdentity.CreationTimeOf(stranger.Process.Id))).IsTrue();

        // The scan says that the two spellings differ.
        await Assert.That(scan.ImagesWatched).IsEqualTo(1);
        await Assert.That(scan.ImagesAliased).IsEqualTo(1);
        await Assert.That(scan.ImagesUnresolved).IsEmpty();
    }

    /// <summary>
    /// An image whose spelling on the file system cannot be established is named in the scan's
    /// result, so that finding nothing because detection is blind never looks like a clean machine.
    /// </summary>
    /// <remarks>
    /// A network path produces that case. It is refused on its characters, because opening a share
    /// that does not answer costs 22 seconds.
    /// </remarks>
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

        // Nothing opened the share. The limit is the suite's hang limit, far above a slow answer.
        await Assert.That(elapsed).IsLessThan(TestDefaults.InProcessHang);

        // The machine was enumerated, so the empty set is about the image and not about a pass that
        // never happened.
        await Assert.That(scan.Enumerated).IsGreaterThan(100);
        await Assert.That(scan.Candidates).IsEmpty();
    }

    private static string ProbeExecutable { get; } = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>
    /// Puts a runnable image under <paramref name="real"/> and starts it through the junction,
    /// as BrowserAI does when a link sits above its root.
    /// </summary>
    /// <param name="scope">The job that owns it, so a failed assertion cannot leak it.</param>
    /// <param name="real">The junction's target, where the bytes go.</param>
    /// <param name="link">The junction, which is the spelling it is launched by.</param>
    /// <param name="leaf">A folder name that tells one plant from another.</param>
    /// <returns>The process and both spellings of its image.</returns>
    private static async Task<PlantedThroughJunction> LaunchThroughAsync(
        JobObjectScope scope,
        string real,
        string link,
        string leaf)
    {
        var directory = Path.Combine(real, "browsers", leaf, "chrome-win64");
        _ = Directory.CreateDirectory(directory);

        // cmd.exe runs from a strange folder without other files beside it, and with no arguments it
        // reads its stdin forever.
        var image = Path.Combine(directory, "chrome.exe");
        await TestFiles.CopyAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), image, overwrite: true);

        var composed = Path.Combine(link, "browsers", leaf, "chrome-win64", "chrome.exe");
        var process = await scope.LaunchAsync(composed, real);

        await WaitUntilAsync(
            () => BrowserProcesses.RunningFrom(real).Any(entry => entry.ProcessId == process.Id),
            $"the process launched from '{composed}' (pid {process.Id}) was never visible under '{real}', so this test would be asserting against an empty answer",
            Patience);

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

        // Taken and let go: a crashed BrowserAI leaves a browserai.lock that nothing holds.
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

    /// <summary>Runs one pass over the planted image, and waits for the machine-wide gate.</summary>
    /// <remarks>
    /// The gate is held for a few milliseconds by every BrowserAI that starts, and the suite starts
    /// many beside these tests, so a pass that did not wait would sometimes be skipped.
    /// </remarks>
    private static async Task<StraySweepResult> SweepAsync(ILogger? logger = null) =>
        await new StraySweep([await PlantedProbe.ExecutablePathAsync()], index: null, logger ?? NullLogger.Instance).RunAsync(GatePatience);

    /// <summary>Runs one pass the way the product does, without waiting for the gate.</summary>
    /// <remarks>
    /// The tests that assert <see cref="StraySweepOutcome.Skipped"/> need this one: a pass that
    /// waited would take the gate in the end.
    /// </remarks>
    private static async Task<StraySweepResult> Sweep(ILogger? logger = null) =>
        await new StraySweep([await PlantedProbe.ExecutablePathAsync()], index: null, logger ?? NullLogger.Instance).RunAsync();

    /// <summary>
    /// How long a suite pass may wait for <c>Global\BrowserAI-Sweep</c>. The gate is held for
    /// milliseconds, so a wait this long means a BrowserAI that has stopped.
    /// </summary>
    private static TimeSpan GatePatience => TestDefaults.ProcessHang;

    /// <summary>How long the regex of a scan may run before the scan itself is at fault. It counts the time that its thread stands still too.</summary>
    private static TimeSpan ScanPatience => TestDefaults.InProcessHang;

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
                // Everything that can say why the browser died, because this is the only moment it can be
                // read: a desktop heap that was full now is commonly not full a second later, and the machine
                // load cannot show it.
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

    /// <summary>What Chromium wrote to its own log, or why there is nothing.</summary>
    /// <remarks>
    /// Opened sharing everything: the browser may still be writing, or may have died with the
    /// handle open.
    /// </remarks>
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
#pragma warning disable CA1031 // What stops this being read is part of the finding, and may not replace the failure being reported.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return $"<the log file could not be read: {failure.GetType().Name}: {failure.Message}>";
        }
    }

    private static Task WaitUntilGoneAsync(int processId, long created) =>
        WaitUntilAsync(() => !ProcessIdentity.IsAlive(processId, created), $"process {processId} was still alive after it should have gone", Patience);

    private sealed record Attribution(IReadOnlyList<int> Candidates, string Attributed, int WindowOwner);

    /// <summary>One planted process and the two spellings of its image.</summary>
    /// <param name="Process">The running process.</param>
    /// <param name="Real">Where the bytes are, which is what the kernel reports.</param>
    /// <param name="Composed">The junction's spelling, by which it was launched.</param>
    private sealed record PlantedThroughJunction(LaunchedProcess Process, string Real, string Composed);

    /// <summary>A logger that always throws.</summary>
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
