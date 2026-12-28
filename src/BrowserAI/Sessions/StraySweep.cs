// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Sessions;

/// <summary>
/// One pass over the machine looking for browsers BrowserAI started and no
/// session accounts for -- and, for anything it is sure about, ending them.
/// </summary>
/// <remarks>
/// <para>
/// <b>One pass when a background starts, and one for <c>--sweep</c>.</b> A
/// client's process is a relay and never sweeps; the product's only pass is
/// <c>StartInBackground</c>'s, made once by a background as it starts, at sign-in
/// or after an update, and <c>BrowserAI.exe --sweep</c> makes one for a
/// measurement (<c>Program.Background.cs</c> and <c>Program.cs</c>, read
/// 2026-11-18). Two passes can still meet: two installs' backgrounds, a
/// <c>--sweep</c> beside a background, and the suite's own passes. One
/// machine-wide mutex at <b>zero timeout</b> answers that -- one process sweeps
/// and the rest pay a mutex acquire and leave. A skipped sweep is not a missed
/// sweep: whoever holds the mutex is looking at the same machine.
/// <i>Corrected 2026-11-18 (previously "Designed for ~100 concurrent BrowserAI
/// processes, not for one. Eight editor windows with a dozen agent sessions each
/// is a normal working day and every session spawns its own server, so a sweep
/// that is merely correct for a single process is wrong here: ninety-six of them
/// sweeping at startup is a thundering herd, and ninety-six racing to kill the
/// same stray is a correctness problem.")</i>: since the one-binary design of
/// 2026-10-08 the servers a client starts are relays, and none of them sweeps.
/// </para>
/// <para>
/// <b>Detection decides and is fully documented; attribution may fail and must
/// fail safe.</b> <see cref="BrowserProcesses.ScanFor"/> is the first guard and
/// it is a full-image-path match against binaries BrowserAI provisioned.
/// <see cref="MessageWindows"/> is the second and it rests on undocumented
/// behaviour -- so it is deliberately <b>not</b> load-bearing: when it comes back
/// empty this refuses to kill and reports. The undocumented path can only ever
/// cause BrowserAI to decline to act and say so; it can never cause a wrong kill
/// and it can never cause silence.
/// </para>
/// <para>
/// <b>Both guards must agree, and the second one is the entire safety
/// boundary.</b> Enumeration hands back strangers' paths -- Docker Desktop,
/// Discord, Signal, 1Password, Steam, Teams, WhatsApp and ChatGPT all publish
/// real <c>userDataDir</c>s on that channel -- and the class is forgeable by any
/// process that cares to register it. So a candidate becomes a stray only when
/// its attributed directory holds a <c>browserai.lock</c> this sweeper can take
/// itself, which is a directory BrowserAI created and nothing else can be.
/// </para>
/// <para>
/// <b>Nothing here may reach <c>stdout</c>, be awaited, or gate anything.</b> It
/// runs as a pool work item nothing awaits, with a catch-all at the boundary; a
/// sweep failure is a log line, never a crash and never a protocol error. A
/// BrowserAI that cannot sweep is degraded; a BrowserAI that will not start is
/// broken. <i>Corrected 2026-11-18 (previously "It runs on a background thread"),
/// as <see cref="StartInBackground"/> says since 2026-10-11.</i>
/// </para>
/// </remarks>
internal sealed class StraySweep
{
    private readonly IReadOnlyList<string> _images;
    private readonly HashSet<string> _profileLockImages;
    private readonly SessionIndex? _index;
    private readonly string? _liveInstallRoot;
    private readonly ILogger _logger;
    private readonly ServerRegistryResidue? _residue;

    /// <summary>Creates a sweep over one set of browser executables.</summary>
    /// <param name="browserImages">
    /// The absolute executable paths that count as ours, from
    /// <see cref="Runtime.ProvisionedBrowsers.Executables"/>.
    /// </param>
    /// <param name="index">The session index to self-clean, or <see langword="null"/> to skip that half.</param>
    /// <param name="logger">Where the pass is recorded. Never <c>stdout</c>.</param>
    /// <param name="profileLockImages">
    /// The subset of <paramref name="browserImages"/> whose profile is
    /// identified through <c>parent.lock</c> and not through a message
    /// window -- Firefox, from
    /// <see cref="Runtime.ProvisionedBrowsers.ExecutablesFor"/>. Empty means the
    /// second path is not attempted, which costs attribution and never safety.
    /// </param>
    /// <param name="liveInstallRoot">
    /// The <b>install</b> root whose live-marker directory this pass also
    /// reclaims, or <see langword="null"/> to skip that half. Its only use here
    /// is <see cref="Updates.LiveInstances.ReclaimStaleMarkersAsync"/>, which is added
    /// to this pass and not given a sweeper of its own because this one is
    /// already machine-wide, already mutex-serialised and already skips instantly
    /// when a peer holds the gate -- the three properties a marker reclaim needs
    /// and the reason not to invent a second discipline for it.
    /// ⚠️ <b>It is a different root from the one the rest of this pass works
    /// on -- 2026-09-15.</b> The browsers and the index above come from the
    /// <i>data</i> root; the markers are keyed to the install root, because the
    /// question they answer is which processes an apply's
    /// <c>force_stop_package</c> would kill. The split is passed in and not
    /// derived here so that the seam is visible at the call site
    /// (<c>Program.CreateSweepAsync</c>) instead of being a fact about this file.
    /// </param>
    /// <param name="residue">
    /// The removal of what older BrowserAI versions left in Playwright's server
    /// registry, made at the end of a pass that had the gate, or
    /// <see langword="null"/> to skip that half. It is optional for the reason the
    /// index and the install root are: a pass that answers a question about
    /// processes must be constructible without the machine-wide state the other
    /// halves act on. <i>Corrected 2026-12-21 (previously "<c>reap</c>, Playwright's
    /// own registry reaper, started detached when a pass really terminated
    /// something"): <c>@playwright/mcp</c> 0.0.88 writes no descriptor for a
    /// browser BrowserAI starts, so the reaper went and the files older versions
    /// left are removed here.</i>
    /// </param>
    public StraySweep(
        IReadOnlyList<string> browserImages,
        SessionIndex? index,
        ILogger logger,
        IReadOnlyCollection<string>? profileLockImages = null,
        string? liveInstallRoot = null,
        ServerRegistryResidue? residue = null)
    {
        ArgumentNullException.ThrowIfNull(browserImages);
        ArgumentNullException.ThrowIfNull(logger);

        _images = browserImages;
        _profileLockImages = new HashSet<string>(profileLockImages ?? [], StringComparer.OrdinalIgnoreCase);
        _index = index;
        _liveInstallRoot = liveInstallRoot;
        _logger = logger;
        _residue = residue;
    }

    /// <summary>
    /// Runs one pass on the thread pool and returns immediately.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The catch-all is at the thread boundary and it is the point of this
    /// method</b> (race <b>R11</b>). An exception escaping a background thread
    /// tears the process down, and this process is an MCP server whose caller
    /// would see a transport that simply stopped. The sweep is not important
    /// enough to end anything.
    /// </para>
    /// <para>
    /// <b>The factory runs inside the catch too.</b> Constructing the sweep
    /// reads the payload manifest and composes paths, either of which can throw
    /// on a broken install -- and a failure there is exactly as fatal as a
    /// failure inside the pass, which is to say not at all.
    /// </para>
    /// <para>
    /// <b>A pool work item that nothing awaits</b>: it does not keep the process alive on
    /// the way out, and nothing else holds its task. <i>Corrected 2026-10-11 (previously "A
    /// background thread and not a pool work item"), the maintainer's decision 54, in his
    /// words verbatim: "Never block a worker anywhere."</i> The pass awaits its gate and its
    /// reads since that day, and a thread of its own cannot await.
    /// </para>
    /// <para>
    /// ⚠️ <b>And what the start does after the pass, since 2026-12-21</b>: the prune of
    /// the browser revisions older than this build's, the maintainer's 218 a
    /// (<see cref="Runtime.RevisionPrune.AtStartAsync"/>). It waits for the pass, whatever
    /// the pass found or threw, so a browser the pass ended no longer holds its revision,
    /// and its own failures are its own to log; a throw that still reaches this boundary
    /// is reported as the sweep's failure is, and goes no further.
    /// </para>
    /// </remarks>
    /// <param name="create">Produces the sweep, inside the pass's catch.</param>
    /// <param name="logger">Where a failure is reported.</param>
    /// <param name="afterwards">What runs once the pass is over, or <see langword="null"/> for nothing.</param>
    public static void StartInBackground(Func<Task<StraySweep>> create, ILogger logger, Func<Task>? afterwards = null)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(logger);

        _ = Task.Run(async () =>
        {
            try
            {
                // RunAsync writes the census itself, so nothing is logged here: a
                // second line would be the same fact twice, and the one that
                // survives a rewrite would be the one further from the evidence.
                _ = await (await create().ConfigureAwait(false)).RunAsync().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The whole purpose of this method: nothing the sweep can do may end the process.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                Report(logger, failure);
            }

            if (afterwards is null)
            {
                return;
            }

            try
            {
                await afterwards().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The same boundary: nothing the start does after the pass may end the process either.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                Report(logger, failure);
            }
        });
    }

    /// <summary>Reports a failure at the boundary, through a logger that may itself throw.</summary>
    /// <param name="logger">Where it goes.</param>
    /// <param name="failure">What happened.</param>
    private static void Report(ILogger logger, Exception failure)
    {
        try
        {
            SweepLog.Failed(logger, failure);
        }
#pragma warning disable CA1031 // A logger that throws must not defeat the catch-all that was reporting through it.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>Runs one pass, waiting for nothing.</summary>
    /// <remarks>
    /// <b>This is the product's only entry, and it is the argument-free one on
    /// purpose</b> -- race <b>R9</b> is that a pass which cannot have the gate
    /// does nothing at all instead of queueing behind the one that has it.
    /// <c>StraySweepTests.OnlyTheSuiteEverWaitsForTheSweepGate</c> holds that
    /// against <c>src\</c> as text.
    /// </remarks>
    /// <returns>What the pass found and what it did.</returns>
    public Task<StraySweepResult> RunAsync() => RunAsync(LockScopes.NeverWaits);

    /// <summary>Runs one pass, waiting up to <paramref name="gatePatience"/> for the gate.</summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The overload exists for the suite, and what it buys is
    /// serialisation, not luck.</b> The machine-wide gate is held for a
    /// pass by every background that starts, this suite starts a great many of
    /// them in parallel, and an arm that needs its own pass to
    /// have <i>run</i> was therefore losing a coin toss roughly once in five
    /// full runs -- <c>ASweepWithNoAppPathsReportsNoMarkerPassAtAll</c>, 2026-08-26.
    /// The fix is to queue on the same kernel object the winner holds, which is
    /// what a mutex is for; asking again in a loop is the same coin tossed more
    /// often. <i>Corrected 2026-11-18 (previously "held for a few milliseconds by
    /// every BrowserAI that starts"): a relay never takes it, and a background's
    /// pass holds it for the pass, 79.3 ms and 151.6 ms for the two the machine's
    /// process log recorded at the start of the run of 2026-11-17.</i>
    /// </para>
    /// <para>
    /// <b>Nothing in the product may call this</b>, and that is a scan and
    /// not a sentence: a pass that waited would queue behind any other holder of
    /// the gate for work that holder is already doing, which is what the zero
    /// timeout exists to prevent. <i>Corrected 2026-11-18 (previously "a waiting
    /// sweep at startup would put every one of ~100 peers into a queue behind the
    /// first, which is the thundering herd the zero timeout exists to prevent"):
    /// only a background sweeps at its start, so there are no hundred peers; see
    /// this type's remarks.</i>
    /// </para>
    /// </remarks>
    /// <param name="gatePatience">How long to wait for the gate.</param>
    /// <param name="gate">
    /// The gate, which is <see cref="LockScopes.Sweep"/> for every pass the product
    /// makes. The suite's arm over a gate left behind by a process that died names one of
    /// its own since 2026-12-27, because any BrowserAI on the machine may take the
    /// product's first, and an abandonment is reported to the first one only.
    /// </param>
    /// <returns>What the pass found and what it did.</returns>
    public async Task<StraySweepResult> RunAsync(TimeSpan gatePatience, string gate = LockScopes.Sweep)
    {
        var clock = Stopwatch.StartNew();

        // Declared before the try and disposed unconditionally in the finally:
        // the pattern CA2000 asks for, and the one the rest of this namespace
        // already uses around a named object created inside a guarded region.
        MachineMutex? mutex = null;

        try
        {
            try
            {
                mutex = MachineMutex.Create(gate);
            }
            catch (Exception failure) when (failure
                is UnauthorizedAccessException
                or WaitHandleCannotBeOpenedException
                or IOException
                or NotSupportedException)
            {
                // Degraded, never fatal. A session refuses outright when it
                // cannot have its own lock, because there the alternative is two
                // browsers in one profile; here the alternative is a stray
                // nobody noticed, and refusing to start over that would be the
                // worse trade.
                SweepLog.NoSweepLock(_logger, gate, failure);
                return new StraySweepResult { Outcome = StraySweepOutcome.NoLock, Elapsed = clock.Elapsed };
            }

            var held = await mutex.HoldAsync(gatePatience).ConfigureAwait(false);
            var acquisition = held.Acquisition;

            if (acquisition is MutexAcquisition.NotAcquired)
            {
                // R9 as well as the herd: a pass that cannot have the gate does
                // nothing, because the pass that has it is looking at the same
                // machine. No pile-up is possible because nothing in the PRODUCT
                // ever queues here -- `RunAsync()` hands this a zero timeout and a
                // scan keeps it that way. (Corrected 2026-08-26, previously
                // "because nothing ever queues here": the suite's own passes
                // wait, which is how an arm that needs a pass to have run stops
                // losing to a peer that started a BrowserAI at the wrong moment.)
                // (Corrected 2026-11-18, previously "a pass that overruns the
                // ten-minute re-check simply means the re-check does nothing":
                // the re-check was the logon sweep task's second pass, and that
                // task was dropped on 2026-08-16, the day this remark was
                // written. Read 2026-11-18: the product makes one pass when its
                // background starts, and `--sweep` makes one for a measurement,
                // both through `RunAsync()`.)
                SweepLog.AlreadyRunning(_logger, gate);
                return new StraySweepResult { Outcome = StraySweepOutcome.Skipped, Elapsed = clock.Elapsed };
            }

            if (acquisition is MutexAcquisition.AcquiredAbandoned)
            {
                // R3. The wait SUCCEEDED. Unhandled, an AbandonedMutexException
                // disables sweeping permanently after the first crash and
                // nothing reports it -- so this is a log line and a flag on the
                // result, never a reason to stop.
                SweepLog.SweepLockWasAbandoned(_logger, gate);
            }

            try
            {
                var result = await PassAsync(clock).ConfigureAwait(false) with { GateWasAbandoned = acquisition is MutexAcquisition.AcquiredAbandoned };
                SweepLog.Finished(_logger, result.Summary);

                // ⚠️ THE FILES OLDER VERSIONS LEFT IN PLAYWRIGHT'S SERVER REGISTRY,
                // since 2026-12-21. Corrected that day (previously this pass started
                // Playwright's own registry reaper, detached, on every pass that had
                // the gate, P5 a of 2026-10-03, because a client that killed BrowserAI
                // left the descriptors of the browsers it took down). @playwright/mcp
                // 0.0.88 writes no descriptor for a browser BrowserAI starts, so the
                // reaper went with the closes that started it, and what is left is
                // the files older versions wrote, which nothing else removes. Awaited
                // inside the gate, so one background at a time reads the directory,
                // and it never throws. See `ServerRegistryResidue`.
                if (_residue is not null)
                {
                    _ = await _residue.RemoveAsync().ConfigureAwait(false);
                }

                return result;
            }
            finally
            {
                await held.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            mutex?.Dispose();
        }
    }

    /// <summary>
    /// Whether a window title may be handed to the filesystem at all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>This is the sweep's single largest availability risk, and it is
    /// closed by a string check.</b> The title is an untrusted string published
    /// by any process that registered the class, and the next thing that happens
    /// to it is a filesystem call. Measured: <c>File.Exists</c> on a local path
    /// costs 0.56 ms and on an unmapped drive letter 0.01 ms -- but
    /// <c>\\10.255.255.1\share</c> costs <b>21,037 ms</b> and a dead hostname
    /// <b>22,225 ms</b>. One UNC title stalls the whole pass for twenty-one
    /// seconds.
    /// </para>
    /// <para>
    /// So the characters are asked first and nothing else is asked until they
    /// pass: a drive letter, a colon and a separator. That runs before
    /// <c>Path.GetFullPath</c> as well as before <c>File.Exists</c>, because a
    /// rejected title must cost microseconds and not be rejected
    /// somewhere further in.
    /// </para>
    /// <para>
    /// ⚠️ <b>Corrected 2026-08-23 (previously "the check is on the characters
    /// and nothing else").</b> The characters cannot see the failure they were
    /// sized against. <c>net use Z: \\dead\share</c> produces a title that
    /// satisfies every test above and costs the <b>same 22,210 ms</b> at
    /// <c>File.Exists</c>
    /// ([kb](../../../internals/kb/windows/detection.md#a-mapped-drive-letter-is-a-network-path-and-costs-the-same-22-seconds)),
    /// so the guard rejected the UNC <i>spelling</i> while admitting UNC
    /// <i>semantics</i>. Found by
    /// [the adversarial review](../../../internals/reviews/2026-08-18-adversarial-processes.md),
    /// finding 8, and triaged on 2026-08-23 -- where it was cheap because
    /// <see cref="Interop.VolumeIdentity"/> had arrived in between for the
    /// session directory's own boundary refusals.
    /// </para>
    /// <para>
    /// <b>The volume question costs no filesystem call, which is the only
    /// reason it may be asked here.</b> <c>VolumeIdentity.Through</c> is
    /// <c>QueryDosDeviceW</c> and <c>GetDriveTypeW</c> -- the object manager and
    /// the operating system's own classification, measured at <b>0.9 ms</b> --
    /// so this guard still cannot pay the cost it exists to prevent. A guard
    /// that opened anything would be the defect wearing the fix's name.
    /// </para>
    /// <para>
    /// ⚠️ <b>And it follows a <c>subst</c> to whatever is at the end of it --
    /// 2026-08-26, previously <c>VolumeIdentity.Of</c>, which stops at the first
    /// hop.</b> A letter <c>subst</c>ed onto a mapped drive is the same defect as
    /// finding 8 wearing one more layer: it is a rooted local drive-letter path
    /// by every character, it is not <c>DRIVE_REMOTE</c>, and the
    /// <c>File.Exists</c> below still costs the full <b>21 s</b> against a share
    /// that has stopped answering.
    /// </para>
    /// <para>
    /// <b>Only the network is refused, and that is deliberate.</b> A
    /// <c>subst</c>ed letter over local storage stays admitted and its filesystem
    /// calls are local-speed; a letter naming nothing answers in 0.01 ms. Neither
    /// can stall the pass, and refusing them would narrow what the sweep can see
    /// -- which costs a stray browser left running, the failure this whole class
    /// exists for. A session directory refuses more because it is deciding what a
    /// caller may *own*, which is a different question.
    /// </para>
    /// </remarks>
    /// <param name="title">The title, exactly as the window published it.</param>
    /// <returns>Whether it is a rooted local drive-letter path.</returns>
    public static bool IsRootedLocalDriveLetterPath(string title) =>
        title is { Length: >= 3 }
        && char.IsAsciiLetter(title[0])
        && title[1] is ':'
        && title[2] is '\\' or '/'
        && !title.Contains('\0', StringComparison.Ordinal)
        && VolumeIdentity.Through(title, CanonicalPath.SubstitutionChainLimit).Kind is not VolumeKind.Network;

    private async Task<StraySweepResult> PassAsync(Stopwatch clock)
    {
        using var scan = BrowserProcesses.ScanFor(_images);
        var walk = MessageWindows.Walk(MessageWindows.ChromiumSingletonClass);

        var attributed = new Dictionary<int, string>();
        var rejected = new List<string>();
        var titled = 0;

        foreach (var window in walk.Windows)
        {
            if (window.ProcessId is 0 || MessageWindows.TitleOf(window.Handle) is not { } title)
            {
                continue;
            }

            titled++;

            // Every title, not only a candidate's: rejecting a hostile one is a
            // property of the walk and not of who owns it, and a stranger's
            // UNC title would stall this loop just as effectively.
            if (!IsRootedLocalDriveLetterPath(title))
            {
                rejected.Add(title);
                continue;
            }

            attributed[window.ProcessId] = title;
        }

        var terminated = new List<StrayTermination>();
        var spared = new List<StraySpared>();
        var unattributable = new List<StrayCandidate>();

        foreach (var candidate in scan.Candidates)
        {
            if (!attributed.TryGetValue(candidate.ProcessId, out var title))
            {
                unattributable.Add(candidate);
                continue;
            }

            await JudgeAsync(candidate, title, terminated, spared).ConfigureAwait(false);
        }

        // The second detection path. Firefox publishes no message window at all,
        // so every Firefox candidate arrives here unattributed and would
        // otherwise be reported and left forever.
        var byProfileLock = await AttributeByProfileLockAsync(unattributable, terminated, spared).ConfigureAwait(false);

        // ⚠️ THE TRIPWIRE, and it is the sibling of TitledWindows. A pass whose
        // own binaries could not be matched against what Windows reports finds
        // nothing, forever, and reads on the census line exactly like a clean
        // machine. That is the shape this project refuses everywhere else, and
        // it was the second half of the finding that produced ImageSpellings.
        if (scan.ImagesUnresolved.Count is not 0)
        {
            SweepLog.CouldNotResolveImages(
                _logger,
                scan.ImagesUnresolved.Count,
                string.Join(Environment.NewLine, scan.ImagesUnresolved));
        }

        if (unattributable.Count is not 0)
        {
            // Reported loudly and never acted on. A browser tree publishes its
            // profile from ONE process -- the one that owns the singleton
            // window -- so the helpers of a browser that is perfectly well
            // accounted for land here too, which the sentence says.
            SweepLog.CouldNotAttribute(
                _logger,
                SessionErrors.StrayCannotBeAttributed(
                    [.. unattributable.Select(candidate => (candidate.ProcessId, candidate.ImagePath))]));
        }

        return new StraySweepResult
        {
            Outcome = StraySweepOutcome.Ran,
            Elapsed = clock.Elapsed,
            ProcessesEnumerated = scan.Enumerated,
            ProcessesOpened = scan.Opened,
            Candidates = scan.Candidates.Count,
            ImagesWatched = scan.ImagesWatched,
            ImagesAliased = scan.ImagesAliased,
            ImagesUnresolved = scan.ImagesUnresolved,
            WindowsWalked = walk.Windows.Count,
            TitledWindows = titled,
            WalkRestarts = walk.Restarts,
            WalkTruncated = walk.Truncated,
            RejectedTitles = rejected,
            Terminated = terminated,
            Spared = spared,
            AttributedByProfileLock = byProfileLock,
            Unattributable = [.. unattributable.Select(candidate => (candidate.ProcessId, candidate.ImagePath))],
            Index = _index is null ? null : await _index.SweepAsync().ConfigureAwait(false),

            // Last, and inside the sweep gate this pass already holds. It takes
            // the live set's OWN gate as well -- at zero timeout -- because the
            // two scopes protect different things: this one stops ninety-six
            // BrowserAIs sweeping the machine at once, that one stops a walk
            // racing a peer's join. Neither substitutes for the other. Corrected
            // 2026-10-10 by addition: the only join left to race is a build's from
            // before 2026-10-08, since this build's was deleted that day.
            LiveMarkers = _liveInstallRoot is null ? null : await LiveInstances.ReclaimStaleMarkersAsync(_liveInstallRoot, _logger).ConfigureAwait(false),
        };
    }

    /// <summary>
    /// Attributes the candidates no window claimed by asking each known session
    /// directory's Firefox profile lock who holds it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The direction is inverted, and it has to be.</b> Chromium's attribution
    /// runs process → profile, because the process publishes the path. Nothing a
    /// Firefox process exposes names its profile, so this runs profile → process:
    /// for each session BrowserAI knows about, ask the Restart Manager which
    /// processes hold <c>&lt;session&gt;\profile\parent.lock</c>, and keep the
    /// answers that are already candidates.
    /// </para>
    /// <para>
    /// ⚠️ <b>Intersected with the candidate set, never trusted on its own -- and
    /// this is the entire safety boundary of the second path.</b> The Restart
    /// Manager answers about whatever file it is handed, so pointing it at a
    /// user's own Firefox profile would name the user's own browser. A holder
    /// becomes actionable only when it is already one of
    /// <see cref="BrowserProcesses.ScanFor"/>'s candidates -- a full-image-path
    /// match against a binary BrowserAI provisioned -- <b>and</b> its start time
    /// matches the one recorded when it was found.
    /// Both guards are the same ones the Chromium path uses; the third -- the
    /// session's own <c>browserai.lock</c> being takeable -- is applied by
    /// <see cref="ActOnAsync"/> after this.
    /// </para>
    /// <para>
    /// <b>The index is the source of directories, and a null one costs
    /// attribution and not safety.</b> Without it there is nothing to ask
    /// about, so every Firefox candidate stays unattributable and is reported --
    /// which is the direction this whole subsystem is allowed to be wrong in.
    /// </para>
    /// <para>
    /// <b>It costs nothing on a machine with no Firefox candidate</b>, because
    /// the candidate filter runs before the index walk. One Restart Manager
    /// session per known session directory is only ever paid when there is
    /// something to attribute.
    /// </para>
    /// </remarks>
    /// <param name="unattributable">
    /// The candidates no window claimed. Any that this attributes are
    /// <b>removed</b> from it.
    /// </param>
    /// <param name="terminated">Where a termination is recorded.</param>
    /// <param name="spared">Where a refusal to act is recorded.</param>
    /// <returns>How many candidates this path attributed.</returns>
    private async Task<int> AttributeByProfileLockAsync(
        List<StrayCandidate> unattributable,
        List<StrayTermination> terminated,
        List<StraySpared> spared)
    {
        if (_index is null || _profileLockImages.Count is 0)
        {
            return 0;
        }

        var pending = unattributable
            .Where(candidate => _profileLockImages.Contains(candidate.ImagePath))
            .ToList();

        if (pending.Count is 0)
        {
            return 0;
        }

        var attributed = 0;

        foreach (var entry in await _index.FollowAsync().ConfigureAwait(false))
        {
            if (pending.Count is 0)
            {
                break;
            }

            if (entry.Session is not { } location || entry.Record is null)
            {
                continue;
            }

            var profile = Path.Combine(location.FullPath, SessionLayout.ProfileFolderName);

            // ⚠️ The cheap question first, and it is not an optimisation to be
            // tidied away. Measured 2026-08-16 on this machine: one Restart
            // Manager query costs **638 ms**, because it walks every handle on
            // the machine -- against 0.56 ms for a local File.Exists. The sweep
            // runs at every BrowserAI startup and ~100 of those are a normal
            // working day, so asking it per session directory unconditionally
            // would put minutes of machine-wide handle enumeration into a pass
            // that is otherwise ~27 ms.
            //
            // The guard is sound in the one direction that matters. Firefox
            // NEVER deletes parent.lock, so its absence proves no Firefox has
            // ever run in this profile and there is nothing to attribute; its
            // presence proves nothing at all, which is why the expensive
            // question still has to be asked when it is there.
            if (!File.Exists(FirefoxProfile.LockFileIn(profile)))
            {
                continue;
            }

            IReadOnlyList<FileHolder> holders;

            try
            {
                holders = FirefoxProfile.HoldersOf(profile);
            }
            catch (Exception failure) when (failure is Win32Exception or ArgumentException or IOException)
            {
                // Attribution failed, which is not the same as "nothing holds
                // it". Reported and skipped: the candidate stays unattributable
                // and nothing is terminated on the strength of a question that
                // did not get an answer.
                SweepLog.ProfileLockUnreadable(_logger, profile, failure);
                continue;
            }

            if (holders.Count is 0)
            {
                continue;
            }

            foreach (var candidate in pending.ToList())
            {
                // The pid-reuse guard, and it is the reason RM_UNIQUE_PROCESS
                // carries a start time at all: a pid that matches and a start
                // time that does not is a different process wearing a recycled
                // number.
                if (!holders.Any(holder =>
                        holder.ProcessId == candidate.ProcessId
                        && holder.StartedFileTime == candidate.CreatedFileTime))
                {
                    continue;
                }

                attributed++;
                _ = pending.Remove(candidate);
                _ = unattributable.Remove(candidate);

                SweepLog.AttributedByProfileLock(_logger, candidate.ProcessId, location.FullPath);
                await ActOnAsync(candidate, location, profile, terminated, spared).ConfigureAwait(false);
            }
        }

        return attributed;
    }

    private async Task JudgeAsync(StrayCandidate candidate, string title, List<StrayTermination> terminated, List<StraySpared> spared)
    {
        // ⚠️ READ, AND FIRST, because this string was published by a process
        // that is not ours and is about to decide whether something gets
        // terminated. A title that is not already the spelling BrowserAI records
        // is SPARED and not resolved -- the conservative direction for a
        // component whose worst outcome is ending something it should not, and
        // what keeps a stranger's string from driving up to 64 directory opens.
        //
        // *Corrected 2026-08-26 (previously `Path.GetFullPath` inside
        // `SessionDirectoryFrom`, then `SessionPath.Resolve` here).* That handed
        // a foreign string to a normaliser twice, and the first of the two ran
        // before the `File.Exists` below.
        var verdict = CanonicalPath.Of(title, PathOrigin.Read, "title");

        if (verdict.Refusal is { } refusal)
        {
            spared.Add(new StraySpared(candidate.ProcessId, title, refusal));
            return;
        }

        if (SessionDirectoryFrom(verdict.Canonical!) is not { } directory)
        {
            spared.Add(new StraySpared(candidate.ProcessId, title, $"'{title}' holds no '{SessionLayout.LockFileName}', so it is not a BrowserAI session directory"));
            return;
        }

        SessionPath location;

        try
        {
            location = SessionPath.For(directory);
        }
        catch (ArgumentException failure)
        {
            spared.Add(new StraySpared(candidate.ProcessId, title, failure.Message));
            return;
        }

        await ActOnAsync(candidate, location, title, terminated, spared).ConfigureAwait(false);
    }

    /// <summary>
    /// The last guard and the kill, shared by both attribution paths.
    /// </summary>
    /// <remarks>
    /// <b>Shared deliberately and not duplicated per browser family.</b> The
    /// two paths differ only in how they answer <i>which profile</i>; what makes
    /// a candidate safe to terminate is the same for both, and a second copy of
    /// this is a second place for R1's "hold the lock across the whole kill" to
    /// be got wrong.
    /// </remarks>
    /// <param name="candidate">The process, holding the handle that pins its pid.</param>
    /// <param name="location">The session directory it was attributed to.</param>
    /// <param name="published">What attribution had to work with, for the record.</param>
    /// <param name="terminated">Where a termination is recorded.</param>
    /// <param name="spared">Where a refusal to act is recorded.</param>
    private async Task ActOnAsync(
        StrayCandidate candidate,
        SessionPath location,
        string published,
        List<StrayTermination> terminated,
        List<StraySpared> spared)
    {
        SessionDirectoryHold? hold = null;

        try
        {
            // R1. The directory lock is held for the WHOLE kill, and it is taken
            // without writing anything: a sweeper is not opening a session, and
            // TryAcquire would write a new browserai.lock naming the sweeper and add
            // a holder row to the crashed session's own history. A janitor is the
            // last party that should be editing the evidence.
            (var refusal, hold) = await SessionLock.TryHoldUnownedAsync(location).ConfigureAwait(false);

            if (refusal is not null)
            {
                spared.Add(new StraySpared(candidate.ProcessId, published, refusal));
                return;
            }

            // Held before it is ended, to be waited on after.
            using var ending = BrowserProcesses.Hold(candidate.ProcessId, candidate.CreatedFileTime);

            if (candidate.TryTerminate(out var why))
            {
                // ⚠️ Ended is not gone, since 2026-12-26 (previously the lock went with the
                // request): a process is not gone until its disk requests are done, and can
                // have its files open until then, so a session resumed meanwhile could meet
                // the browser in its profile.
                if (ending is not null && !await HandleWaits.WhenSignaledAsync(ending, SessionTimes.ChildTreeEnd).ConfigureAwait(false))
                {
                    SweepLog.StillEnding(_logger, candidate.ProcessId, SessionTimes.ChildTreeEnd);
                }

                SweepLog.Terminated(_logger, candidate.ProcessId, candidate.ImagePath, location.FullPath);
                terminated.Add(new StrayTermination(candidate.ProcessId, candidate.ImagePath, location.FullPath));
            }
            else
            {
                spared.Add(new StraySpared(candidate.ProcessId, published, why ?? "it could not be terminated"));
            }
        }
        finally
        {
            hold?.Dispose();
        }
    }

    /// <summary>
    /// The session directory a published profile path belongs to, or
    /// <see langword="null"/> when it belongs to none.
    /// </summary>
    /// <remarks>
    /// <b>A browser publishes its <c>userDataDir</c>, and ours is a subfolder of
    /// the session.</b> BrowserAI passes <c>&lt;session&gt;\profile</c>, so the
    /// title names the profile and the <c>browserai.lock</c> that proves ownership is
    /// one level up. The climb happens only when the leaf is exactly the profile
    /// folder name and only to look for a lock file -- it can never reach a
    /// personal Chrome profile, whose parent holds no <c>browserai.lock</c> either.
    /// </remarks>
    /// <param name="full">
    /// A title already known to be a rooted local drive-letter path and already
    /// checked against the spelling BrowserAI records -- see the caller.
    /// </param>
    /// <returns>The session directory, or <see langword="null"/>.</returns>
    private static string? SessionDirectoryFrom(string full)
    {
        if (File.Exists(Path.Combine(full, SessionLayout.LockFileName)))
        {
            return full;
        }

        return string.Equals(Path.GetFileName(full), SessionLayout.ProfileFolderName, StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(full) is { Length: > 0 } parent
            && File.Exists(Path.Combine(parent, SessionLayout.LockFileName))
                ? parent
                : null;
    }
}

/// <summary>How a pass ended.</summary>
internal enum StraySweepOutcome
{
    /// <summary>It ran.</summary>
    Ran,

    /// <summary>Another process was already sweeping. Not a missed sweep.</summary>
    Skipped,

    /// <summary>The machine-wide lock could not be created, so nothing was looked at.</summary>
    NoLock,
}

/// <summary>A process the sweep ended.</summary>
/// <param name="ProcessId">Its pid.</param>
/// <param name="ImagePath">The binary it was running.</param>
/// <param name="Directory">The session directory it was attributed to.</param>
internal sealed record StrayTermination(int ProcessId, string ImagePath, string Directory);

/// <summary>A candidate the sweep deliberately left running.</summary>
/// <param name="ProcessId">Its pid.</param>
/// <param name="Title">The directory it published.</param>
/// <param name="Why">Why it was left alone. Every one of these is a refusal to act.</param>
internal sealed record StraySpared(int ProcessId, string Title, string Why);

/// <summary>What one pass found and what it did.</summary>
internal sealed record StraySweepResult
{
    /// <summary>How the pass ended.</summary>
    public required StraySweepOutcome Outcome { get; init; }

    /// <summary>How long it took, including the mutex acquire.</summary>
    public required TimeSpan Elapsed { get; init; }

    /// <summary>Whether the sweep mutex was found abandoned by a dead holder (R3).</summary>
    public bool GateWasAbandoned { get; init; }

    /// <summary>How many pids the machine reported.</summary>
    public int ProcessesEnumerated { get; init; }

    /// <summary>How many of them could be opened at all.</summary>
    public int ProcessesOpened { get; init; }

    /// <summary>How many were running one of our binaries.</summary>
    public int Candidates { get; init; }

    /// <summary>How many executables the pass counted as ours.</summary>
    public int ImagesWatched { get; init; }

    /// <summary>
    /// How many of them the filesystem spells differently from the way they were
    /// composed.
    /// </summary>
    /// <remarks>
    /// Evidence, not a fault: a non-zero here is an aliased install root
    /// being matched correctly. Before 2026-08-24 the same machine reported
    /// <c>candidates=0</c> on every pass forever and said nothing at all.
    /// </remarks>
    public int ImagesAliased { get; init; }

    /// <summary>
    /// Every executable whose filesystem spelling could not be established, one
    /// sentence each.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>The sibling of <see cref="TitledWindows"/>, and the second half of
    /// the finding that produced <c>Interop.ImageSpellings</c>.</b> A pass that
    /// cannot establish what its own binaries are called cannot match anything,
    /// and a <c>candidates=0</c> arriving from that is not a clean machine.
    /// Non-empty is also a <b>warning in the log</b>, not only a number on the
    /// census line.
    /// </remarks>
    public IReadOnlyList<string> ImagesUnresolved { get; init; } = [];

    /// <summary>How many message-only windows of the class were walked.</summary>
    public int WindowsWalked { get; init; }

    /// <summary>
    /// How many of them carried a name at all.
    /// </summary>
    /// <remarks>
    /// Reported beside the walk count because the two answer different
    /// questions, and only the second says whether attribution had anything to
    /// work with. Every embedder owns several anonymous message windows plus at
    /// most one titled singleton, so a walk that found dozens of windows and
    /// <i>none</i> named is what a broken title read looks like -- and it would
    /// otherwise be indistinguishable from a clean machine.
    /// </remarks>
    public int TitledWindows { get; init; }

    /// <summary>How many times a window destroyed mid-walk forced a restart.</summary>
    public int WalkRestarts { get; init; }

    /// <summary>Whether the walk gave up, meaning attribution is incomplete.</summary>
    public bool WalkTruncated { get; init; }

    /// <summary>Titles refused before any filesystem call touched them.</summary>
    public IReadOnlyList<string> RejectedTitles { get; init; } = [];

    /// <summary>Processes the sweep ended.</summary>
    public IReadOnlyList<StrayTermination> Terminated { get; init; } = [];

    /// <summary>Candidates left running, each with the reason.</summary>
    public IReadOnlyList<StraySpared> Spared { get; init; } = [];

    /// <summary>
    /// How many candidates were attributed through a Firefox profile lock and
    /// not through a message window.
    /// </summary>
    /// <remarks>
    /// Reported separately because the two paths fail differently: a zero here
    /// on a machine with Firefox candidates means the Restart Manager route
    /// found nothing, which is a different problem from a title that could not
    /// be read.
    /// </remarks>
    public int AttributedByProfileLock { get; init; }

    /// <summary>Candidates no window attributed. Reported, never touched.</summary>
    public IReadOnlyList<(int ProcessId, string ImagePath)> Unattributable { get; init; } = [];

    /// <summary>What the index self-clean did, when one ran.</summary>
    public SessionIndexSweep? Index { get; init; }

    /// <summary>
    /// What the live-marker reclaim did, when one ran.
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> when the sweep was built without an install root,
    /// which is a sweep that had no marker directory to be told about and
    /// not one that declined to look.
    /// </remarks>
    public LiveMarkerReclaim? LiveMarkers { get; init; }

    /// <summary>One line for the log.</summary>
    public string Summary =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"outcome={Outcome} elapsed={Elapsed.TotalMilliseconds:F1}ms processes={ProcessesEnumerated}/{ProcessesOpened} candidates={Candidates} images={ImagesWatched} aliasedImages={ImagesAliased} unresolvedImages={ImagesUnresolved.Count} windows={WindowsWalked} titled={TitledWindows} restarts={WalkRestarts} truncated={WalkTruncated} terminated={Terminated.Count} spared={Spared.Count} byProfileLock={AttributedByProfileLock} unattributable={Unattributable.Count} rejectedTitles={RejectedTitles.Count} indexRemoved={Index?.Removed.Count ?? 0} liveMarkers=[{LiveMarkers?.Summary ?? "-"}] abandonedGate={GateWasAbandoned}");
}

/// <summary>Source-generated log messages for the stray sweep.</summary>
internal static partial class SweepLog
{
    /// <summary>One pass finished, with its whole census on one line.</summary>
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Stray sweep: {Summary}")]
    public static partial void Finished(ILogger logger, string summary);

    /// <summary>Another process holds the sweep mutex, so this one does nothing.</summary>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Debug,
        Message = "A stray sweep is already running under '{Mutex}', so this process skipped its own. A skipped sweep is not a missed one.")]
    public static partial void AlreadyRunning(ILogger logger, string mutex);

    /// <summary>
    /// The sweep mutex was abandoned by a holder that died inside a pass
    /// (race <b>R3</b>).
    /// </summary>
    /// <remarks>
    /// Warning, not Debug: the acquisition itself was never in doubt, but
    /// a previous sweeper died part-way through a pass, and that pass may have
    /// terminated some of a tree and not the rest.
    /// </remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="mutex">The object that was abandoned.</param>
    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Warning,
        Message = "'{Mutex}' was abandoned by a previous sweeper that died holding it. It is acquired and this pass is proceeding; the previous pass did not finish.")]
    public static partial void SweepLockWasAbandoned(ILogger logger, string mutex);

    /// <summary>The machine-wide lock could not be created, so no pass ran.</summary>
    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Warning,
        Message = "The stray sweep did not run: '{Mutex}' could not be created. BrowserAI is degraded, not broken -- sessions still work, but a browser nothing claims will not be found.")]
    public static partial void NoSweepLock(ILogger logger, string mutex, Exception failure);

    /// <summary>A stray was ended.</summary>
    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Warning,
        Message = "Terminated a stray browser: pid={ProcessId} image={ImagePath} session={Directory}. Its session directory was unlocked, so nothing owned it.")]
    public static partial void Terminated(ILogger logger, int processId, string imagePath, string directory);

    /// <summary>A stray that was told to end had not gone when the pass stopped waiting.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="processId">The stray.</param>
    /// <param name="waited">How long the pass waited.</param>
    [LoggerMessage(
        EventId = 11,
        Level = LogLevel.Warning,
        Message = "The stray browser pid={ProcessId} was still ending {Waited} after it was told to. Its profile stays in use until it is gone.")]
    public static partial void StillEnding(ILogger logger, int processId, TimeSpan waited);

    /// <summary>
    /// Candidates that could not be attributed to any directory.
    /// </summary>
    /// <remarks>
    /// The whole sentence is the catalogue's, so what a person reads in the log
    /// is the same text the catalogue is tested against.
    /// </remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="report">The catalogue row.</param>
    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "{Report}")]
    public static partial void CouldNotAttribute(ILogger logger, string report);

    /// <summary>
    /// A candidate no window claimed was attributed through a session's Firefox
    /// profile lock.
    /// </summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="processId">The candidate.</param>
    /// <param name="directory">The session directory whose profile it holds.</param>
    [LoggerMessage(
        EventId = 8,
        Level = LogLevel.Information,
        Message = "Attributed pid={ProcessId} to session={Directory} through its Firefox profile lock; no message window names a Firefox.")]
    public static partial void AttributedByProfileLock(ILogger logger, int processId, string directory);

    /// <summary>
    /// A session's profile lock could not be asked about, so nothing was
    /// attributed to it.
    /// </summary>
    /// <remarks>
    /// Warning, not Debug, and the sentence says which way the failure
    /// resolves: a question that got no answer leaves a candidate reported and
    /// alive, never terminated.
    /// </remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="profile">The profile directory.</param>
    /// <param name="failure">Why.</param>
    [LoggerMessage(
        EventId = 9,
        Level = LogLevel.Warning,
        Message = "Could not ask which process holds the profile lock under {Profile}; nothing was attributed to that session and nothing was terminated.")]
    public static partial void ProfileLockUnreadable(ILogger logger, string profile, Exception failure);

    /// <summary>
    /// The pass could not establish what the filesystem calls one or more of the
    /// binaries it counts as ours.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Warning, and it is the loudest thing this class says about its own
    /// blindness.</b> Detection is an exact match of a full image path against a
    /// path BrowserAI composed, and the two are produced by different things --
    /// one by string composition, one by the kernel after reparse processing. An
    /// image whose filesystem spelling is unknown therefore cannot match any
    /// process at all, and the pass that follows reports a clean machine. The
    /// sentence says which images, so it is actionable and not merely
    /// alarming.
    /// </remarks>
    /// <param name="logger">Where to write.</param>
    /// <param name="count">How many images could not be resolved.</param>
    /// <param name="images">Each of them, one per line, with the reason.</param>
    [LoggerMessage(
        EventId = 10,
        Level = LogLevel.Warning,
        Message = "The stray sweep could not establish what the filesystem calls {Count} of the executables it counts as ours, so nothing running out of them can be detected and a clean-looking census is not evidence of a clean machine:\n{Images}")]
    public static partial void CouldNotResolveImages(ILogger logger, int count, string images);

    /// <summary>The pass threw, and the thread boundary caught it.</summary>
    [LoggerMessage(
        EventId = 7,
        Level = LogLevel.Error,
        Message = "The stray sweep failed. Nothing was terminated and nothing else is affected; the next BrowserAI startup will try again.")]
    public static partial void Failed(ILogger logger, Exception failure);
}
