// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// First-run provisioning: <c>init</c> does not wait for it, browser calls are
/// refused, not blocked, and the same child works once it lands.
/// </summary>
/// <remarks>
/// <para>
/// <b>The installer is a double here and the download is real elsewhere.</b>
/// Everything these tests exercise is product code -- the marker check, the
/// machine-wide mutex, the phase watcher, all three caps, the removal of a
/// partial tree, the refusal text, the recovery -- and the one thing they cannot
/// say anything about is whether upstream's installer works. That is
/// <see cref="FirstRunProvisioningTests"/>, which runs against an empty browsers
/// root through the published binary and downloads for real.
/// </para>
/// <para>
/// <b>The refusal is the feature, not a limitation.</b> A blocking <c>init</c>
/// would hold a caller for minutes with nothing to read; these assert the other
/// shape -- the session opens, the call is refused with a size and a route out,
/// and the very next attempt on the same session succeeds.
/// </para>
/// </remarks>
internal sealed partial class ProvisioningTests
{
    /// <summary>
    /// <c>init</c> answers while the install is still running, and the word it
    /// answers with is <c>provisioning</c>.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>The word became <c>provisioning</c> on 2026-08-18 (previously
    /// <c>downloading</c>).</b> The umbrella covers five phases and only one of
    /// them is a download; <c>QUESTIONS.md</c> §9 carries the decision. This test
    /// keeps its name because what it is about is that <c>init</c> did not wait,
    /// and it now also asserts the recovery, because <c>downloading</c> implied
    /// one by itself and <c>provisioning</c> does not.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task InitReturnsImmediatelyAndSaysTheBrowserIsDownloading()
    {
        // ⚠️ A GATE, NOT A DURATION, and that is the whole test.
        //
        // Corrected 2026-08-18 (previously `FakeInstaller.Succeeding(..., 30 s)`
        // with `Assert.That(clock.Elapsed).IsLessThan(10 s)` and the note "the
        // installer this rig was given takes thirty seconds and init did not wait
        // for it"). Both halves were guesses about how long things take: that the
        // install would still be running after ten seconds, and that init would
        // answer inside them. Under a saturated machine the second is false while
        // the product is behaving perfectly -- and if a run were ever slow enough
        // for the first to be false too, the test would go GREEN for the wrong
        // reason, because a finished install also answers fast.
        //
        // Never released. The install is therefore provably still running when
        // the assertions below are made, whatever the machine is doing, and
        // "init did not wait for it" is an ordered fact and not a race
        // against a clock.
        var stillDownloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            installer: (browser, root) => FakeInstaller.SucceedingWhenReleased(
                Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName),
                stillDownloading.Task));

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var answer = await CallAsync(rig, SessionToolSurface.Init, Init(sessions, "downloading"));

        await Assert.That((bool?)answer["isError"]).IsFalse();

        // The whole design in one assertion, and it is an assertion about STATE:
        // the install cannot have completed, so an init that had waited for it
        // could not have returned at all. The state is a word and not a
        // sentence to parse, and it is the word §A names.
        await Assert.That(TextOf(answer)).Contains("browserProvisioning: provisioning");

        // The download branch of the sentence, which is the other half of what
        // the rename had to keep: the state word alone no longer tells a model
        // that waiting is the recovery, so the sentence beside it says so.
        await Assert.That(TextOf(answer)).Contains("is being downloaded into");
        await Assert.That(TextOf(answer)).Contains("call the same tool again on the same session");
    }

    [Test]
    public async Task EveryBrowserToolIsRefusedWithRowSixIncludingTheConfigOne()
    {
        // Held open for the same reason, and here the alternative was worse than
        // a promptness assertion: a thirty-second installer is an assumption that
        // this whole test finishes inside thirty seconds, and a run that took
        // longer would see the install LAND and the refusals below turn into
        // successes -- a red build caused by a slow machine, reported as a
        // product defect.
        var stillDownloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            Answering,
            installer: (browser, root) => FakeInstaller.SucceedingWhenReleased(
                Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName),
                stillDownloading.Task));

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);
        var directory = Init(sessions, "refused-while-downloading")["directory"]!.GetValue<string>();

        _ = await CallAsync(rig, SessionToolSurface.Init, Init(sessions, "refused-while-downloading"));

        var navigate = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,<h1>ok</h1>",
            ["session"] = directory,
            ["why"] = "the suite exercising this call",
        });

        var text = TextOf(navigate);

        await Assert.That((bool?)navigate["isError"]).IsTrue();

        // §H.4 row 6, and each clause is something a model acts on: the size it
        // is waiting for, where it is going, and that the same call will work.
        await Assert.That(text).Contains(BrowserProvisioner.DownloadSizeFor(SessionManager.DefaultBrowser));
        await Assert.That(text).Contains("call the same tool again on the same session");
        await Assert.That(text).Contains(RigSessionEnvironment.ChromiumDirectoryName);

        // And the child was never asked, which is the difference between
        // refusing and forwarding into a launch that blocks for the whole
        // download.
        await Assert.That(sessions.SessionChildren.Sum(child => child.MethodsReceived.Count(method => method is "tools/call"))).IsEqualTo(0);

        // ⚠️ browser_get_config too, and this is a CORRECTION to §A and not
        // an implementation choice. Measured 2026-08-16 @ 0.0.79, twice,
        // against the child directly: the tool resolves the browser executable
        // before it answers and fails `throwIfExecutableMissing` when the root
        // is empty. Letting it through would hand the caller upstream's "not
        // installed" advice -- provision it -- while provisioning is already
        // running, instead of row 6, which says how big the download is and that
        // the same call will work shortly.
        var config = await CallAsync(rig, "browser_get_config", new JsonObject { ["session"] = directory, ["why"] = "the suite exercising this call" });

        await Assert.That((bool?)config["isError"]).IsTrue();
        await Assert.That(TextOf(config)).Contains(BrowserProvisioner.DownloadSizeFor(SessionManager.DefaultBrowser));

        // Still nothing reached the child, which is what makes the refusal
        // cheaper as well as more useful than upstream's own error.
        await Assert.That(sessions.SessionChildren.Sum(child => child.MethodsReceived.Count(method => method is "tools/call"))).IsEqualTo(0);

        // And what DOES answer while the download runs is BrowserAI's own
        // tools, which is the property §A was reaching for.
        var listed = await CallAsync(rig, SessionToolSurface.List, new JsonObject { ["directory"] = sessions.Root });

        await Assert.That((bool?)listed["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(listed)).Contains(directory);
    }

    [Test]
    public async Task TheSameChildNavigatesOnceTheInstallLandsWithNoRestart()
    {
        // The install lands when this test says so and not a millisecond
        // earlier: with a duration instead, a fast machine finishes the download
        // before the first call arrives and the test fails on the refusal and
        // not on the recovery it is about. Observed 2026-08-16.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            Answering,
            installer: (browser, root) => FakeInstaller.SucceedingWhenReleased(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), release.Task),
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);
        var directory = Init(sessions, "recovers-in-session")["directory"]!.GetValue<string>();

        _ = await CallAsync(rig, SessionToolSurface.Init, Init(sessions, "recovers-in-session"));

        var childrenAfterInit = sessions.SessionChildren.Count;
        var refused = await CallAsync(rig, "browser_navigate", Navigate(directory));

        await Assert.That((bool?)refused["isError"]).IsTrue();

        // The install lands. Nothing is restarted, nothing is re-created, and no
        // tool is called to make it happen.
        release.SetResult();
        _ = await sessions.Provisioner.WaitAsync(SessionManager.DefaultBrowser);

        var accepted = await CallAsync(rig, "browser_navigate", Navigate(directory));

        await Assert.That((bool?)accepted["isError"]).IsNotEqualTo(true);

        // ⚠️ The load-bearing half. "It works afterwards" would also be true of a
        // design that quietly replaced the child, and that design would lose the
        // session's whole browser state on every first run. No child was added,
        // and exactly one tools/call reached one of them -- the refused attempt
        // never left BrowserAI.
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(childrenAfterInit);
        await Assert.That(sessions.SessionChildren.Sum(child => child.MethodsReceived.Count(method => method is "tools/call"))).IsEqualTo(1);
    }

    [Test]
    public async Task AnInstallerThatExitsCleanWithoutTheMarkerIsAFailureAndLeavesNothingBehind()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-no-marker");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log)
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.ExitingCleanWithoutTheMarker(directory)),
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        // Exit code 0 and a directory full of files is not an install. Upstream
        // never makes this check at launch, which is why a tree in this state
        // produces `spawn EFTYPE` forever and never re-downloads.
        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(status.Detail).Contains(BrowsersManifest.InstallationCompleteMarker);

        // And the partial tree is gone and not left to be mistaken for one.
        await Assert.That(Directory.Exists(directory)).IsFalse();
    }

    /// <summary>
    /// An installer that fails has its whole error line in BrowserAI's record and in
    /// the answer, however long the stack after it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>5 a, the maintainer's words of 2026-10-10, verbatim: "5 a".</b> On
    /// 2026-10-08 Playwright's installer exited 1 in a gate's first-run arm, and
    /// <c>BrowserProvisioner[64]</c> kept only the last 800 characters of what it
    /// wrote. The stack after the error carried two long paths per frame, so the
    /// record began inside the first frame and the line that named the error,
    /// <i>ENOENT</i> on the install's own <c>__dirlock</c>, was cut. It took a
    /// planted reproduction to read it (<c>docs/evidence/2026-10-08-pw-lock</c>).
    /// </para>
    /// <para>
    /// <b>The fixture is that run's output, line for line</b>, with the payload in
    /// an install root of the suite's own and the lock in this arm's scratch. The
    /// stack after the error line is asserted to be longer than the old tail first,
    /// so the arm cannot pass on a fixture short enough for a tail to keep the line:
    /// the first draft's shorter install root left 637 characters after it, and the
    /// arm went red on that precondition and not on the record.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFailedInstallRecordsTheInstallersWholeErrorLine()
    {
        using var records = new CapturingLoggerProvider();
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(records));
        using var scratch = await ScratchDirectory.CreateAsync("provision-error-line");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var payload = @"C:\Users\someone\AppData\Local\BrowserAI-test-scratch\real-install-0123456789abcdef0123456789abcdef\current\payload";
        var bundle = payload + @"\mcp\node_modules\playwright-core\lib\coreBundle.js";
        var utils = payload + @"\mcp\node_modules\playwright-core\lib\utilsBundle.js";
        var dirlock = Path.Combine(root, "__dirlock");
        var error = $"Error: ENOENT: no such file or directory, stat '{dirlock}' Path: {dirlock}";
        var stack = string.Join(
            "\n",
            $"    at Object.onCompromised ({bundle}:34787:21)",
            $"    at setLockAsCompromised ({bundle}:11220:17)",
            $"    at {bundle}:11178:18",
            $"    at callback ({utils}:31971:24)",
            "    at FSReqCallback.oncomplete (node:fs:197:21)",
            string.Empty,
            "Node.js v24.21.0");
        var said = string.Join(
            "\n",
            "Downloading Chrome for Testing 155.0.8059.12 (playwright chromium v1247) from https://cdn.playwright.dev/builds/cft/155.0.8059.12/win64/chrome-win64.zip",
            $"{bundle}:34787",
            "              throw new Error(`${err.message} Path: ${lockfilePath}`);",
            "              ^",
            string.Empty,
            error,
            stack);

        // The precondition: what follows the error line is longer than the tail the
        // record used to keep, which is what cut the line on 2026-10-08.
        await Assert.That(said[(said.IndexOf(error, StringComparison.Ordinal) + error.Length)..].Length).IsGreaterThan(800);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log)
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.Failing(directory, said)),
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);

        var refused = records.Records.Where(record => record.EventId.Id is 64).ToList();

        await Assert.That(refused.Count).IsEqualTo(1);
        await Assert.That(refused[0].Message).Contains(error).Because(refused[0].Message);
        await Assert.That(status.Detail).Contains(error).Because(status.Detail);

        // And the end of what it said is still there: the frames and the runtime.
        await Assert.That(refused[0].Message).Contains("Node.js v24.21.0");

        // ⚠️ AND THE LINE STANDS APART FROM WHAT FOLLOWS IT, round 2 of the texts
        // review, #54 and #225: Node's line ends with no full stop, so with nothing
        // between them it read as one sentence with "The end of what it said". Planted
        // red 2026-10-10 against the line run straight into it.
        await Assert.That(status.Detail).Contains($"{error}\nThe end of what it said: ").Because(status.Detail);
        await Assert.That(refused[0].Message).Contains($"{error}\nThe end of what it said: ").Because(refused[0].Message);
    }

    /// <summary>
    /// A provisioning that throws is told in the failure's own words, and names no .NET
    /// type.
    /// </summary>
    /// <remarks>
    /// <b>Round 2 of the texts review, 2026-10-10, #53.</b> The detail read
    /// <i>Provisioning chromium failed: InvalidOperationException: ...</i>, and a session
    /// call hands that detail to the refusal a model reads
    /// (<see cref="SessionErrors.BrowserRuntimeDidNotStart"/>), whose own cause stopped
    /// carrying a type name on 2026-10-10. The installer that cannot be started is the
    /// failure the suite can provoke: the provisioner's seam throws, as a launch that
    /// Windows refuses does. Planted red 2026-10-10 against the detail with the type in it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AProvisioningThatThrowsIsToldInItsOwnWordsWithNoTypeName()
    {
        const string Said = "the suite's installer would not start";

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-throws");

        var root = Path.Combine(scratch.Path, "browsers");

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log)
        {
            StartInstaller = (_, _) => throw new InvalidOperationException(Said),
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(status.Detail).IsEqualTo($"Installing {SessionManager.DefaultBrowser} failed: {Said}").Because(status.Detail);
    }

    [Test]
    public async Task TheStallCapStopsADownloadThatNeverProgresses()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-stall-cap");

        var root = Path.Combine(scratch.Path, "browsers");
        FakeInstaller? started = null;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                StallCap = TimeSpan.FromMilliseconds(200),
                Poll = TimeSpan.FromMilliseconds(20),
            })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.Hanging()),
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);

        // It says what it measured and not how long it waited: the old
        // absolute cap could only report elapsed time, which was the same
        // sentence for a link that was working and one that had died.
        await Assert.That(status.Detail).Contains("wrote nothing at all under");

        // The installer was STOPPED and not merely abandoned. A watcher that
        // gave up without closing the job would leave a 200 MB download running
        // with nobody left to receive it -- which is the exact shape a cap exists
        // to prevent, and it is invisible in the status.
        await Assert.That(started!.WasStopped).IsTrue();
    }

    /// <summary>
    /// How many polls the unbounded arm below drives. Simulated, so the number
    /// is a claim about the detector and not a cost.
    /// </summary>
    /// <remarks>
    /// A thousand polls each one tick short of a ten-minute budget is <b>six
    /// days and twenty hours</b> of simulated running, against a cap of ten
    /// minutes. It costs milliseconds, because no clock in it is real.
    /// </remarks>
    private const int UnboundedPolls = 1_000;

    /// <summary>
    /// A slow install that keeps writing outlives a cap many times shorter than
    /// its own total -- unboundedly, and without a real clock anywhere.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the arm that is red against a total-time ceiling, and it is
    /// the whole reason the cap changed.</b> The old <c>AbsoluteCap</c> stopped
    /// an install that had taken longer than the cap, whatever it was doing, so
    /// it fired on exactly one case -- a link that was slow and working.
    /// </para>
    /// <para>
    /// ⚠️ <b>Rewritten 2026-08-20, and it is the fix for this test and not a
    /// tidy-up</b> *(previously: sixty real writes 25 ms apart against a real
    /// 1-second stall cap, justified as "a RATIO, not a duration, and that is
    /// what makes it safe at unbounded suite parallelism")*. The ratio reasoning
    /// was sound and insufficient: a ratio between two <b>real</b> clocks is
    /// still a race, and this arm went red once in nine consecutive full-suite
    /// runs with the product behaving perfectly -- the double's 25 ms gap
    /// stretching past the product's 1 s cap on a machine running five hundred
    /// tests at once.
    /// </para>
    /// <para>
    /// <b>Both of the detector's inputs are now seams, and one alone would not
    /// have been enough.</b> It judges an install on a clock <i>and</i> on bytes
    /// under the browsers root, so freezing the clock while a real double writes
    /// to a real directory would leave half the race in place. With
    /// <see cref="ProvisioningTimers.Clock"/> and
    /// <see cref="BrowserProvisioner.WeighBrowsersRoot"/> both replaced, the test
    /// drives the detector in <b>lockstep</b>: the product asks for a weight,
    /// and the answer to that question is where this test moves the clock.
    /// </para>
    /// <para>
    /// <b>The assertion is stronger than the one it replaces, which is the
    /// point.</b> "Survived sixty writes" is a bounded claim about a number
    /// somebody chose; this survives <see cref="UnboundedPolls"/> polls each one
    /// tick short of the whole budget -- nearly seven simulated days -- and the
    /// number could be raised by three orders of magnitude without costing a
    /// second of wall clock. <b>Nothing here can be flaky</b>: there is no real
    /// duration anywhere in it, so there is no load under which it behaves
    /// differently.
    /// </para>
    /// <para>
    /// ⚠️ <b>Corrected 2026-10-13 by addition</b> (previously the paragraph above,
    /// with nothing after it): there is no real duration in it, and there is an
    /// order the scheduler picks. Whether the provisioner polls once more between
    /// the release and the install's landing is the scheduler's, and the bound on
    /// the clock held only when it did; it was red once, in the first release run
    /// of 2.0.0's third attempt, at exactly what a thousand polls give. The bound
    /// is that figure now, so the order no longer decides it.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASlowInstallThatKeepsWritingIsNotStoppedHoweverLongItTakes()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-slow-but-working");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var clock = new ManualClock();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var cap = TimeSpan.FromMinutes(10);
        var polls = 0;
        var bytes = 0L;
        FakeInstaller? started = null;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                StallCap = cap,

                // ⚠️ Effectively infinite, and deliberately: this arm is about
                // the STALL cap, and the simulated clock passes ten real minutes
                // per poll -- so a lifelike extraction cap would fire on the
                // second poll after the tree appears and this test would be
                // measuring the wrong number.
                ExtractionCap = TimeSpan.FromDays(3_650),

                // A tenth of the budget, so one advance below fires the poll
                // ticker ten times and not six hundred. Nothing depends on
                // the figure; it only bounds how much work a manual clock does
                // per advance.
                Poll = TimeSpan.FromMinutes(1),

                // Every look of this arm is one tick short of ten minutes, and all of it
                // has to count: the product's own minute, which is there for a computer
                // that slept, would leave nothing for the cap to judge.
                LongestLook = cap * 2,
                Clock = clock,
            })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.SucceedingWhenReleased(directory, release.Task)),

            // ⚠️ THE LOCKSTEP. The product asks what the root weighs; answering
            // is where the clock moves. Every answer is one byte more than the
            // last and lands one tick short of the whole budget later, which is
            // the worst case a working install can present and the one a
            // total-time cap kills.
            WeighBrowsersRoot = (_, _) =>
            {
                if (Interlocked.Increment(ref polls) == UnboundedPolls)
                {
                    // Nearly seven simulated days in and still alive: let the
                    // install land so the state below is `Installed` and not
                    // a run this test abandoned.
                    _ = release.TrySetResult();
                }

                clock.Advance(cap - TimeSpan.FromTicks(ManualClock.OneTick));

                return Interlocked.Increment(ref bytes);
            },
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed);
        await Assert.That(started!.WasStopped).IsFalse();

        // The run really was a thousand polls long, each one tick short of the cap.
        // Without this the arm would pass against a detector that fired on the
        // first poll, because a stopped install and an install that never
        // started look the same from outside. ⚠️ Corrected 2026-10-13 (previously
        // "longer than the cap, by a factor of a thousand", held as more than
        // cap * UnboundedPolls): a thousand polls move the clock by exactly
        // (cap - one tick) * UnboundedPolls, so the old bound held only when the
        // provisioner polled once more before it saw the install land, and the
        // release run of 2.0.0 at bed09d9e found it had not.
        await Assert.That(Volatile.Read(ref polls)).IsGreaterThanOrEqualTo(UnboundedPolls);
        await Assert.That(clock.GetElapsedTime(0)).IsGreaterThanOrEqualTo((cap - TimeSpan.FromTicks(ManualClock.OneTick)) * UnboundedPolls);
    }

    /// <summary>
    /// And it dies on the first poll after the budget passes with no bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The other half of the same statement, on the same two seams.</b> The
    /// arm above says a detector that fires on a working install is broken; this
    /// one says a detector that never fires is equally broken, and it pins
    /// <i>when</i>: the poll on which the budget is exceeded, and not the one
    /// before or several after.
    /// </para>
    /// <para>
    /// <b>The poll count is the assertion, and it is exact.</b> A detector with
    /// an off-by-one in either direction, or one that needed two consecutive
    /// silent polls, changes this number -- which is a thing no wall-clock test
    /// of this could ever have asserted.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheStallCapFiresOnTheFirstPollAfterTheBudgetPassesWithNoBytes()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-stall-instant");

        var root = Path.Combine(scratch.Path, "browsers");
        var clock = new ManualClock();
        var cap = TimeSpan.FromMinutes(10);
        var polls = 0;
        FakeInstaller? started = null;

        // Three polls of real progress, then silence. The three are there so the
        // stall is a TRANSITION and not the initial state, which is the shape
        // a real dead socket has.
        const int Moving = 3;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                StallCap = cap,
                ExtractionCap = TimeSpan.FromDays(3_650),
                Poll = TimeSpan.FromMinutes(1),

                // As in the arm above: a whole look counts here.
                LongestLook = cap * 2,
                Clock = clock,
            })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.Hanging()),

            WeighBrowsersRoot = (_, previous) =>
            {
                var poll = Interlocked.Increment(ref polls);

                // One tick short of the budget while it is working, one tick
                // past it once it stops. So the first silent poll is also the
                // first poll at which the detector may fire, and "the instant
                // they stop" is a fact about this run and not a hope.
                clock.Advance(poll <= Moving
                    ? cap - TimeSpan.FromTicks(ManualClock.OneTick)
                    : cap + TimeSpan.FromTicks(ManualClock.OneTick));

                return poll <= Moving ? poll : previous;
            },
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(status.Detail).Contains("wrote nothing at all under");
        await Assert.That(started!.WasStopped).IsTrue();

        // ⚠️ THE EXACT POLL. One before the first silent one is the baseline
        // read, three are the moving ones, and the fourth is the first silence --
        // so the detector must fire having asked exactly Moving + 1 times.
        await Assert.That(Volatile.Read(ref polls)).IsEqualTo(Moving + 1);
    }

    /// <summary>
    /// The refusal a browser call meets while provisioning runs is a progress
    /// report.
    /// </summary>
    /// <remarks>
    /// <b>Asserted against a sample the test can predict, which is why the
    /// installer writes a known number of bytes and then holds.</b> Elapsed time
    /// and the rate derived from it are not predictable in a suite, so what is
    /// asserted is the byte figure, the total it is quoted against, and that a
    /// rate was given at all -- the three things the maintainer asked for. A test
    /// that asserted the rate would be asserting the speed of the machine.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheRefusalWhileProvisioningReportsBytesAgainstTheMeasuredTotal()
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            installer: (browser, root) => FakeInstaller.WritingThenWaiting(
                Path.Combine(root, BrowserProvisioner.DownloadDirectoryName, browser, "chrome-win64.zip"),
                bytes: 4_096,
                held.Task),
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);
        var directory = Path.Combine(sessions.Root, "reads-a-progress-report");

        _ = await CallAsync(rig, SessionToolSurface.Init, Init(sessions, "reads-a-progress-report"));

        // The watcher polls every 20 ms and the sentence is composed from its
        // last sample, so this waits for a sample to exist and not for a
        // duration.
        var text = await Eventually(
            async () => TextOf(await CallAsync(rig, "browser_navigate", Navigate(directory))),
            said => said.Contains("Progress:", StringComparison.Ordinal));

        try
        {
            // Bytes written by THIS attempt, against the measured download total,
            // as a percentage, with elapsed and a rate.
            // ⚠️ The total is read from the product and not spelled here, so a
            // re-measured browser revision moves this assertion with the constant
            // instead of reddening it. Corrected 2026-09-17 (previously the
            // literal "0.0 MB of 203.8 MB downloaded (0%)", which went red on the
            // 1237 -> 1244 roll and had to be hand-edited to match).
            await Assert.That(text).Contains(
                $"0.0 MB of {BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Chromium)} downloaded (0%)");
            await Assert.That(text).Contains("Mbps observed");

            // And the old sentence is gone: it said the same thing at 8 s and at
            // 25 minutes, which is what made it useless on the fourth call.
            await Assert.That(text).DoesNotContain("Wait about ten seconds");
        }
        finally
        {
            held.SetResult();
        }
    }

    /// <summary>
    /// An unpacking that goes on writing for 42 minutes, the worst that was reckoned for a busy
    /// disk, is not stopped by the product's own caps.
    /// </summary>
    /// <remarks>
    /// The installer runs at Low disk priority since 2026-12-26, and Windows serves such a
    /// request once in 500 ms while other programs keep the disk busy: 331 MB, none of it in
    /// memory, at an assumed 64 KiB a request. Watched red against the ten minutes the cap was. The clock is the arm's own, a
    /// minute a look, and stands still from the 42nd look until the installer has ended, so
    /// how long that takes decides nothing.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnUnpackingAsSlowAsABusyDiskMakesItIsNotStopped()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-slow-unpacking");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var clock = new ManualClock();
        var unpacked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var minutes = 0;
        FakeInstaller? started = null;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers { Poll = TimeSpan.FromMinutes(1), Clock = clock })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.SucceedingWhenReleased(directory, release.Task)),

            // Each look finds a minute gone and something written. The first one finds the
            // browser's directory there, which is where the unpacking starts.
            WeighBrowsersRoot = (weighed, previous) =>
            {
                var look = Interlocked.Increment(ref minutes);

                if (look is 1)
                {
                    _ = Directory.CreateDirectory(directory);
                }

                if (look < 42)
                {
                    clock.Advance(TimeSpan.FromMinutes(1));
                }
                else
                {
                    _ = unpacked.TrySetResult();
                }

                return previous + 1;
            },
        };

        var provisioning = provisioner.WaitAsync(SessionManager.DefaultBrowser);

        // A cap that fires ends the provisioning before the 42nd look.
        if (await Task.WhenAny(provisioning, unpacked.Task) == unpacked.Task)
        {
            release.SetResult();

            while (!started!.HasExited)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10));
            }

            clock.Advance(TimeSpan.FromMinutes(1));
        }

        var status = await provisioning;

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail ?? "it says nothing about why");
        await Assert.That(started!.WasStopped).IsFalse();
        await Assert.That(Volatile.Read(ref minutes)).IsGreaterThanOrEqualTo(42);
    }

    /// <summary>
    /// An install goes on after the computer slept for two hours in the middle of it,
    /// whether or not a byte landed just before.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The clock the caps are measured with goes on while the
    /// computer sleeps and the installer does not, so the first look after the sleep found
    /// the stall cap passed when nothing had been written around it, and the unpacking's hour
    /// when something had. Either way the install was stopped and its folder deleted. The
    /// clock is the arm's own; a cap that fires ends the provisioning before the fourth look.
    /// </remarks>
    /// <param name="wroteAroundIt">Whether the look after the sleep finds something written.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnInstallGoesOnAfterTheComputerSlept(bool wroteAroundIt)
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-slept");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var clock = new ManualClock();
        var awake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var looks = 0;
        FakeInstaller? started = null;

        // The product's own caps and its own longest look.
        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers { Poll = TimeSpan.FromMinutes(1), Clock = clock })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.SucceedingWhenReleased(directory, release.Task)),

            WeighBrowsersRoot = (_, previous) =>
            {
                switch (Interlocked.Increment(ref looks))
                {
                    case 1:
                        Directory.CreateDirectory(directory);
                        return 1;

                    case 2:
                        clock.Advance(TimeSpan.FromMinutes(1));
                        return previous + 1;

                    case 3:
                        // The lid was closed in here.
                        clock.Advance(TimeSpan.FromHours(2));
                        return wroteAroundIt ? previous + 1 : previous;

                    default:
                        awake.TrySetResult();
                        return previous;
                }
            },
        };

        var provisioning = provisioner.WaitAsync(SessionManager.DefaultBrowser);

        if (await Task.WhenAny(provisioning, awake.Task) == awake.Task)
        {
            release.SetResult();

            while (!started!.HasExited)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10));
            }

            clock.Advance(TimeSpan.FromMinutes(1));
        }

        var status = await provisioning;

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
        await Assert.That(started!.WasStopped).IsFalse();
    }

    /// <summary>
    /// A process that waits for another one's install goes on waiting after the computer
    /// slept, and installs when the other lets go.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28</b>, with <see cref="AnInstallGoesOnAfterTheComputerSlept"/>: the
    /// waiter measures the holder with the same clock and the same cap, so it gave up on an
    /// install that had slept with it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AProcessWaitingOnAnotherOneGoesOnAfterTheComputerSlept()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-waiter-slept");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var clock = new ManualClock();
        var awake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var letGo = false;
        var looks = 0;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                // Far away, because the install at the end looks as often as its double
                // needs to land, a minute of this clock each time.
                ExtractionCap = TimeSpan.FromDays(3_650),
                Poll = TimeSpan.FromMinutes(1),
                Clock = clock,
            })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero)),
            PruneRevisions = _ => Task.CompletedTask,

            WeighBrowsersRoot = (_, previous) =>
            {
                if (Volatile.Read(ref letGo))
                {
                    clock.Advance(TimeSpan.FromMinutes(1));
                    return previous + 1;
                }

                switch (Interlocked.Increment(ref looks))
                {
                    case 1:
                        return 1;

                    case 2:
                        clock.Advance(TimeSpan.FromHours(2));
                        return previous;

                    default:
                        awake.TrySetResult();
                        return previous;
                }
            },
        };

        var claim = await ProvisioningClaim.TakeAsync(root, SessionManager.DefaultBrowser);

        try
        {
            await Assert.That(claim.Held).IsTrue();

            var provisioning = provisioner.WaitAsync(SessionManager.DefaultBrowser);

            if (await Task.WhenAny(provisioning, awake.Task) == awake.Task)
            {
                await claim.DisposeAsync();
                Volatile.Write(ref letGo, true);
                clock.Advance(TimeSpan.FromMinutes(1));
            }

            var status = await provisioning;

            await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
        }
        finally
        {
            await claim.DisposeAsync();
        }
    }

    /// <summary>
    /// An install that failed is told to the next browser call, with its reason and with
    /// what the next call does, and that call starts nothing.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The call that would have read the reason replaced the failed
    /// attempt with a new one and answered for that one, so every call said that the download
    /// had started and to call again. <c>ErrorCatalogueTests</c> hands the failed state in
    /// through a seam and never met the replacement. This one is the real provisioner over an
    /// installer that fails.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnInstallThatFailedIsToldToTheNextBrowserCallWithItsReason()
    {
        const string Said = "Error: getaddrinfo ENOTFOUND cdn.playwright.dev";

        var installs = 0;

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            Answering,
            opensDefaultSession: false,
            installer: (_, root) =>
            {
                Interlocked.Increment(ref installs);
                return FakeInstaller.Failing(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), Said);
            },
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);
        var directory = Init(sessions, "told-that-it-failed")["directory"]!.GetValue<string>();

        _ = await CallAsync(rig, SessionToolSurface.Init, Init(sessions, "told-that-it-failed"));
        _ = await EndedAsync(sessions.Provisioner);

        var first = await CallAsync(rig, "browser_navigate", Navigate(directory));

        await Assert.That((bool?)first["isError"]).IsTrue();
        await Assert.That(TextOf(first)).Contains(Said);
        await Assert.That(TextOf(first)).Contains("BrowserAI waits before it downloads again");
        await Assert.That(TextOf(first)).DoesNotContain("The download has started");

        // Inside the pause the next call gets the same answer and downloads nothing.
        var second = await CallAsync(rig, "browser_navigate", Navigate(directory));

        await Assert.That(TextOf(second)).Contains(Said);

        // And a session that is opened meanwhile is told as well.
        var another = await CallAsync(rig, SessionToolSurface.Init, Init(sessions, "told-at-its-init"));

        await Assert.That(TextOf(another)).Contains("browserProvisioning: failed -- ");
        await Assert.That(TextOf(another)).Contains(Said);
        await Assert.That(TextOf(another)).Contains("BrowserAI waits before it downloads again");

        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(1);
    }

    /// <summary>
    /// After an install that failed, the next one waits until the failure has been told and
    /// the pause is over, and the answers count down to it.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> With a full disk each install downloads its archive up to
    /// five times, and every call after a failure started the next one. The clock is the
    /// arm's own, and the installer fails when the arm lets it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheNextInstallAfterAFailureWaitsUntilItWasToldAndThePauseIsOver()
    {
        const string Said = "There is not enough space on the disk.";

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-pause");
        using var gate = new SemaphoreSlim(0);

        var root = Path.Combine(scratch.Path, "browsers");
        var clock = new ManualClock();
        var installs = 0;

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, new ProvisioningTimers { Clock = clock })
        {
            StartInstaller = async (_, _) =>
            {
                _ = Interlocked.Increment(ref installs);
                await gate.WaitAsync();
                throw new IOException(Said);
            },
        };

        var pause = SessionTimes.ProvisioningRetryPause;

        await Assert.That((await provisioner.EnsureAsync(SessionManager.DefaultBrowser)).State).IsEqualTo(ProvisioningState.Provisioning);

        _ = gate.Release();
        _ = await EndedAsync(provisioner);

        // Nobody has been told yet, so an hour later the reason still comes first; and the
        // pause is over by then, so the next call starts the download.
        clock.Advance(TimeSpan.FromHours(1));

        var told = await provisioner.EnsureAsync(SessionManager.DefaultBrowser);

        await Assert.That(told.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(told.Detail).Contains(Said);
        await Assert.That(told.NextAttemptIn).IsNull();
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(1);

        await Assert.That((await provisioner.EnsureAsync(SessionManager.DefaultBrowser)).State).IsEqualTo(ProvisioningState.Provisioning);

        _ = gate.Release();
        _ = await EndedAsync(provisioner);

        // Told at once this time, so the pause decides, to the last second of it.
        told = await provisioner.EnsureAsync(SessionManager.DefaultBrowser);

        await Assert.That(told.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(told.NextAttemptIn).IsEqualTo(pause);

        clock.Advance(pause - TimeSpan.FromSeconds(1));
        told = await provisioner.EnsureAsync(SessionManager.DefaultBrowser);

        await Assert.That(told.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(told.NextAttemptIn).IsEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(2);

        clock.Advance(TimeSpan.FromSeconds(1));

        await Assert.That((await provisioner.EnsureAsync(SessionManager.DefaultBrowser)).State).IsEqualTo(ProvisioningState.Provisioning);

        _ = gate.Release();
        _ = await EndedAsync(provisioner);

        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(3);
    }

    /// <summary>
    /// A browser that BrowserAI downloaded and that was removed afterwards is downloaded
    /// again by the next call.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> A process kept the install it had made for as long as it ran,
    /// so it answered that no download was running, and that the next call would start one,
    /// until the background ended.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABrowserThatWasRemovedAfterItsInstallIsDownloadedAgain()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-removed");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var installs = 0;

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref installs);
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero));
            },
            PruneRevisions = _ => Task.CompletedTask,
        };

        await Assert.That((await provisioner.WaitAsync(SessionManager.DefaultBrowser)).State).IsEqualTo(ProvisioningState.Installed);

        // What a cleaning program does.
        await TreeDelete.RemoveAsync(directory, []);
        await Assert.That(Directory.Exists(directory)).IsFalse();

        var again = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(again.State).IsEqualTo(ProvisioningState.Installed).Because(again.Detail);
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(2);
    }

    /// <summary>
    /// A browser that is complete stays, and is told as installed, when a helper fetched
    /// after it fails; the next background fetches the helper and leaves the browser alone.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> Upstream ends with code 1 for a helper that failed five times,
    /// and BrowserAI deleted the browser for it, 331 MB that sessions could already be
    /// running, while saying that it had left no marker.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACompleteBrowserStaysWhenAHelperAfterItFails()
    {
        const string Said = "Error: Download failure, code=1";

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-helper-failed");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var executable = Path.Combine(directory, "chrome.exe");
        var installs = 0;

        using (var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref installs);
                return Task.FromResult<IInstallerRun>(FakeInstaller.FailingAfterTheBrowser(directory, Said));
            },
            PruneRevisions = _ => Task.CompletedTask,
        })
        {
            var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

            await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
            await Assert.That(File.Exists(executable)).IsTrue();

            // What is missing is said, with the reason, and nothing false about the browser.
            await Assert.That(status.Detail).Contains(ProvisionedBrowsers.Recorder);
            await Assert.That(status.Detail).Contains(Said);
            await Assert.That(status.Detail).DoesNotContain(BrowsersManifest.InstallationCompleteMarker);

            // And the helper waits out the pause, as a browser does.
            _ = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

            await Assert.That(Volatile.Read(ref installs)).IsEqualTo(1);
        }

        using var next = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref installs);
                return Task.FromResult<IInstallerRun>(FakeInstaller.SucceedingForAll(BrowserAiPaths.SharedComponentDirectoriesIn(root), TimeSpan.Zero));
            },
            PruneRevisions = _ => Task.CompletedTask,
        };

        var whole = await next.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(whole.State).IsEqualTo(ProvisioningState.Installed).Because(whole.Detail);
        await Assert.That(whole.Detail).DoesNotContain(ProvisionedBrowsers.Recorder);
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(2);
        await Assert.That(File.Exists(executable)).IsTrue();
    }

    /// <summary>
    /// A cap that stops an install after the browser is complete leaves the browser where it is.
    /// </summary>
    /// <remarks><b>Added 2026-12-28</b>, for the delete that follows a cap or a shutdown.</remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACompleteBrowserStaysWhenTheInstallIsStoppedAfterIt()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-helper-hung");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        FakeInstaller? started = null;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                StallCap = TimeSpan.FromMilliseconds(200),
                Poll = TimeSpan.FromMilliseconds(20),
            })
        {
            // The browser is complete before the double is handed over, so the cap cannot
            // come first, and then nothing more is written.
            StartInstaller = async (_, _) =>
            {
                await InstallationMarker.WriteAsync(directory);
                return started = FakeInstaller.Hanging();
            },
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(started!.WasStopped).IsTrue();
        await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
        await Assert.That(status.Detail).Contains("wrote nothing at all under");
        await Assert.That(status.Detail).DoesNotContain("Nothing usable was left on disk");
    }

    /// <summary>
    /// A Firefox whose <c>winldd</c> never arrived is not called installed: the helper is
    /// fetched first, because upstream refuses to start Firefox without it.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> A background that was ended between Firefox's marker and
    /// <c>winldd</c> left this behind, and nothing ever fetched it. A Chromium in the same
    /// state is installed, because it starts without <c>winldd</c>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFirefoxWithoutTheHelperItStartsWithIsNotCalledInstalled()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-firefox-helper");

        var root = Path.Combine(scratch.Path, "browsers");
        var firefox = Path.Combine(root, $"firefox-{BrowserAiPaths.FirefoxRevision}");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var installs = 0;

        await InstallationMarker.WriteAsync(firefox);
        await InstallationMarker.WriteAsync(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName));

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref installs);
                return Task.FromResult<IInstallerRun>(FakeInstaller.SucceedingWhenReleased(firefox, release.Task));
            },
            PruneRevisions = _ => Task.CompletedTask,
        };

        await Assert.That((await provisioner.PeekAsync(ProvisionedBrowsers.Chromium)).State).IsEqualTo(ProvisioningState.Installed);

        var status = await provisioner.EnsureAsync(ProvisionedBrowsers.Firefox);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Provisioning).Because(status.Detail);
        await Assert.That(status.Detail).Contains(ProvisionedBrowsers.LibraryCheck);
        await Assert.That(status.OnlyMissing).IsEqualTo(ProvisionedBrowsers.LibraryCheck);

        // ⚠️ And the browser call that meets it, since 2026-12-28: it was told that Firefox had
        // to be downloaded first, with the size of the whole browser.
        var told = await RefusalForAsync(status);

        await Assert.That(told).Contains($"which is at '{firefox}' and is not downloaded again").Because(told);
        await Assert.That(told).Contains($"What it still needs to start is {ProvisionedBrowsers.LibraryCheck}").Because(told);
        await Assert.That(told).DoesNotContain(BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Firefox)).Because(told);
        await Assert.That(told).DoesNotContain("being unpacked").Because(told);
        await Assert.That(told).DoesNotContain("its own copy first").Because(told);

        // The other side: a browser that is on its way itself is told with its size.
        var whole = await RefusalForAsync(new ProvisioningStatus(ProvisionedBrowsers.Firefox, ProvisioningState.Provisioning, firefox, status.Detail));

        await Assert.That(whole).Contains(BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Firefox)).Because(whole);

        release.SetResult();

        var installed = await provisioner.WaitAsync(ProvisionedBrowsers.Firefox);

        await Assert.That(installed.State).IsEqualTo(ProvisioningState.Installed).Because(installed.Detail);
        await Assert.That(Volatile.Read(ref installs)).IsEqualTo(1);
    }

    /// <summary>What a session's browser call is answered with while its family stands as <paramref name="status"/> says.</summary>
    /// <param name="status">What the provisioner says of the family.</param>
    /// <returns>The refusal.</returns>
    private static async Task<string> RefusalForAsync(ProvisioningStatus status)
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, provisioningProbe: _ => status);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "meets-an-install");

        var opened = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Init,
            ["arguments"] = new JsonObject
            {
                ["directory"] = directory,
                ["purpose"] = "meets a browser that is being installed",
                ["browser"] = status.Browser,
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            },
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true);

        var refused = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = "about:blank", ["session"] = directory, ["why"] = "the suite meeting a browser that is being installed" },
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();

        return string.Concat((refused["content"]?.AsArray() ?? []).Select(block => (string?)block?["text"] ?? string.Empty));
    }

    [Test]
    public async Task TheExtractionCapStartsWhenTheBrowserDirectoryAppears()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-extraction-cap");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        FakeInstaller? started = null;

        using var provisioner = new BrowserProvisioner(
            RepositoryPayload.Layout,
            root,
            log,
            new ProvisioningTimers
            {
                // Deliberately far apart: an extraction cap that only fired
                // because the stall one did would pass this test while
                // measuring nothing.
                StallCap = TimeSpan.FromMinutes(45),
                ExtractionCap = TimeSpan.FromMilliseconds(200),
                Poll = TimeSpan.FromMilliseconds(20),
            })
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(started = FakeInstaller.StallingInExtraction(directory)),
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(status.Detail).Contains("Extracting");
        await Assert.That(started!.WasStopped).IsTrue();
        await Assert.That(Directory.Exists(directory)).IsFalse();
    }

    [Test]
    public async Task TwoProvisionersOverOneRootProduceOneInstall()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-one-install");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);

        // Counted per test and not off FakeInstaller's own total: the suite
        // runs in parallel and other tests are creating doubles at the same
        // moment, so a global counter measures the run instead of this pair.
        var starts = 0;

        // Two provisioners is what two BrowserAI processes look like from the
        // machine's point of view: they share a browsers root and know nothing
        // about each other except through the Global\ mutex.
        using var first = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref starts);
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.FromMilliseconds(300)));
            },
        };

        using var second = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref starts);
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.FromMilliseconds(300)));
            },
        };

        var both = await Task.WhenAll(
            first.WaitAsync(SessionManager.DefaultBrowser),
            second.WaitAsync(SessionManager.DefaultBrowser));

        await Assert.That(both[0].State).IsEqualTo(ProvisioningState.Installed);
        await Assert.That(both[1].State).IsEqualTo(ProvisioningState.Installed);

        // One download, not two. The loser watches for the winner's marker
        // instead of fetching a second copy of 203.8 MB into the same
        // directory, which is precisely how a half-extracted tree acquires an
        // INSTALLATION_COMPLETE.
        await Assert.That(starts).IsEqualTo(1);
    }

    /// <summary>
    /// A holder that lets go of the provisioning mutex without leaving a complete
    /// tree is overtaken, not waited on forever.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>This is the regression test for a sixty-minute product hang, and it
    /// was found by running the suite with every test at once and not by
    /// review.</b> Failing to take the mutex was read as <i>somebody is
    /// downloading and a marker is coming</i>. It is not the same statement: the
    /// holder keeps the mutex through its revision prune, which walks every
    /// process on the machine, so there is a real window in which the holder is
    /// finished and no marker will ever appear. A caller that had just deleted
    /// the tree -- which is exactly what <c>browserai_reinstall_browser</c>
    /// does -- then sat in the outer deadline this design no longer has, with no
    /// browser installed.
    /// </para>
    /// <para>
    /// <b>What makes this test the right shape is that it never mentions the
    /// prune.</b> The prune is only how the window is reached today; the defect
    /// is the inference. So the claim is held by
    /// <see cref="ProvisioningClaim"/> -- the product's own cross-process
    /// contract, taken from a thread of its own exactly as another BrowserAI
    /// process would take it -- and then released with the tree still incomplete,
    /// which is the condition and not one route to it.
    /// </para>
    /// <para>
    /// <b>And it asserts the install happened here.</b> "It returned Installed"
    /// would also pass against a provisioner that waited for a marker somebody
    /// else wrote, so the installer-start count is what distinguishes being
    /// overtaken from being lucky.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AHolderThatLetsGoWithoutInstallingIsOvertakenRatherThanWaitedOnForever()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-holder-let-go");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var starts = 0;

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) =>
            {
                _ = Interlocked.Increment(ref starts);
                return Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero));
            },
        };

        // Taken before anything asks for it, and released while the tree is
        // still incomplete. Nothing is ever going to write a marker here.
        var claim = await ProvisioningClaim.TakeAsync(root, SessionManager.DefaultBrowser);

        try
        {
            // The claim is real, or this test would be asserting nothing at all.
            await Assert.That(claim.Held).IsTrue();
            await Assert.That(Directory.Exists(directory)).IsFalse();

            var provisioning = provisioner.WaitAsync(SessionManager.DefaultBrowser);

            // It must be watching and not installing: the mutex is held, and
            // a provisioner that started an install here would be the second
            // downloader the mutex exists to prevent.
            await Assert.That(Volatile.Read(ref starts)).IsEqualTo(0);

            await claim.DisposeAsync();

            // ⚠️ The bound is the provisioner's OWN outer deadline, not a
            // budget written here, and that is what makes this test bearable in
            // a suite that runs everything at once: Quick() sets it to 30 s, so
            // a regression comes back as `Failed` after thirty seconds instead
            // of hanging. Measured against the injected fault on 2026-08-17 --
            // the pre-fix inference restored, this test failed at 30.4 s with
            // "Expected to be equal to Installed but received Failed". In a
            // shipped build the same path is sixty minutes with no browser
            // installed. Nothing here reads a stopwatch, so nothing here can be
            // made red by a loaded machine.
            var status = await provisioning;

            await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed);

            // Installed HERE. Without this the assertion above passes against
            // the very behaviour that hung.
            await Assert.That(Volatile.Read(ref starts)).IsEqualTo(1);
            await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
        }
        finally
        {
            await claim.DisposeAsync();
        }
    }

    /// <summary>
    /// A process waiting out another one does not claim to be downloading.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The status sentence was stating a fact that was not true.</b> Every
    /// unfinished attempt rendered <i>"... is being downloaded into '...'"</i>,
    /// including the one where this process has started nothing at all: it lost
    /// the machine-wide provisioning mutex and is watching for the holder's
    /// marker. What the holder is doing is unknowable from here -- downloading,
    /// extracting, or walking every process on the machine inside its revision
    /// prune -- and the same window is what produced the sixty-minute hang two
    /// tests above, so it is neither hypothetical nor rare.
    /// </para>
    /// <para>
    /// ⚠️ <b>The state word became <c>provisioning</c> on 2026-08-18 (previously
    /// <c>downloading</c>, and this test's remarks said it was staying).</b> The
    /// bucketing did not move -- every consumer still branches on
    /// <i>installed</i> / <i>not yet</i> / <i>failed</i>, and this loser still
    /// belongs in the middle -- so what changed is only that the word no longer
    /// names one of the five phases it covers. <c>QUESTIONS.md</c> §9 carries the
    /// decision. The sentence remains the discriminator, which is why this test
    /// still reads it and not the word.
    /// </para>
    /// <para>
    /// <b>And the sentence now has to carry the recovery, which is the half a
    /// rename could quietly lose.</b> <c>downloading</c> told a model by itself
    /// that it was waiting on bytes and should try again later; <c>provisioning</c>
    /// says only <i>not yet</i>. So both unfinished branches state what to do
    /// next, and this test asserts it on the branch where <b>nothing at all is
    /// happening in this process</b> -- the one where a reader has least to go on.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AProcessWaitingOnAnotherOneDoesNotSayItIsDownloading()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-waiting-detail");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero)),
        };

        var claim = await ProvisioningClaim.TakeAsync(root, SessionManager.DefaultBrowser);

        try
        {
            await Assert.That(claim.Held).IsTrue();

            // Starts the attempt, which loses the mutex on its own thread. Ensure
            // answers immediately by design, so the phase it reports is whatever
            // the background thread has reached -- which is why this reads Peek in
            // a loop instead of asserting on the first answer.
            var started = await provisioner.EnsureAsync(SessionManager.DefaultBrowser);

            await Assert.That(started.State).IsEqualTo(ProvisioningState.Provisioning);

            var patience = Stopwatch.StartNew();
            ProvisioningStatus waiting;

            while (true)
            {
                waiting = await provisioner.PeekAsync(SessionManager.DefaultBrowser);

                if (waiting.Detail.Contains("holds the provisioning lock", StringComparison.Ordinal))
                {
                    break;
                }

                // A hang detector, never an assertion: nothing below reads this
                // clock, so a loaded machine cannot turn this test red -- it can
                // only make it take longer to reach the same answer.
                if (patience.Elapsed > TestDefaults.InProcessHang)
                {
                    throw new TimeoutException(
                        $"The attempt never reported that it was waiting on another process. Last status: {waiting.State} -- {waiting.Detail}");
                }

                await Task.Delay(TimeSpan.FromMilliseconds(20));
            }

            // The sentence does not claim a download that this process has not
            // started and cannot see.
            await Assert.That(waiting.State).IsEqualTo(ProvisioningState.Provisioning);
            await Assert.That(waiting.Detail).DoesNotContain("is being downloaded");
            await Assert.That(waiting.Detail).Contains("watching for its completion marker");

            // And it says what to do next. Without this the rename from
            // `downloading` to `provisioning` would leave a model reading the
            // most opaque of the five phases with a state and no action.
            await Assert.That(waiting.Detail).Contains("call the same tool again on the same session");
        }
        finally
        {
            await claim.DisposeAsync();
        }
    }

    [Test]
    public async Task TheMutexNameIsPerBrowsersRootRatherThanPerBrowser()
    {
        // ⚠️ Found by the suite and not by review. Keyed on the family
        // alone, every rig in this suite serialised against every other one, and
        // the losers sat watching for a marker in their OWN root that the winner
        // was never going to write -- reported as "downloading" until the outer
        // deadline, on tests that had nothing to do with provisioning.
        var oneRoot = BrowserProvisioner.MutexNameFor(@"C:\a\browsers", "chromium");
        var anotherRoot = BrowserProvisioner.MutexNameFor(@"C:\b\browsers", "chromium");
        var anotherBrowser = BrowserProvisioner.MutexNameFor(@"C:\a\browsers", "firefox");

        await Assert.That(oneRoot).IsNotEqualTo(anotherRoot);
        await Assert.That(oneRoot).IsNotEqualTo(anotherBrowser);

        // Global\, with no Local\ fallback anywhere in this product: a
        // logon-session-scoped name would let a Remote Desktop session and the
        // console session install into one directory at once, each reporting
        // success.
        await Assert.That(oneRoot).StartsWith(LockScopes.GlobalPrefix);

        // Case-folded, because Windows paths are.
        await Assert.That(BrowserProvisioner.MutexNameFor(@"C:\A\Browsers", "Chromium")).IsEqualTo(oneRoot);
    }

    [Test]
    public async Task TheInstallerInheritsNoDownloadHostAndNoStallTimeoutOverride()
    {
        var environment = ChildEnvironment.Build(
            [new KeyValuePair<string, string>(ChildLaunch.BrowsersPathVariable, @"C:\browsers")]);

        // Upstream's per-socket stall timeout is 30 s and BrowserAI sets
        // nothing, so the figure stays upstream's instead of being duplicated
        // into a constant of ours that would drift the day theirs moved.
        await Assert.That(environment.ContainsKey(BrowserProvisioner.UpstreamStallTimeoutVariable)).IsFalse();
        await Assert.That(BrowserProvisioner.UpstreamStallTimeout).IsEqualTo(TimeSpan.FromSeconds(30));

        // And the mirror list survives: retries rotate through it, so a single
        // download host turns five attempts into five attempts at one dead
        // server.
        foreach (var name in ChildEnvironment.Refused.Where(name => name.Contains("DOWNLOAD_HOST", StringComparison.Ordinal)))
        {
            await Assert.That(environment.ContainsKey(name)).IsFalse();
        }

        await Assert.That(environment[ChildLaunch.BrowsersPathVariable]).IsEqualTo(@"C:\browsers");
    }

    [Test]
    public async Task ARelativeBrowsersRootIsRefusedRatherThanResolved()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));

        // A relative PLAYWRIGHT_BROWSERS_PATH resolves against INIT_CWD --
        // inherited from whatever npm ancestor last ran -- before the child's own
        // directory, so it lands a 430 MiB tree somewhere nobody chose and
        // reports nothing.
        var refused = Assert.Throws<ArgumentException>(() =>
        {
            using var never = new BrowserProvisioner(RepositoryPayload.Layout, "browsers", log);
        });

        await Assert.That(refused!.Message).Contains("INIT_CWD");
    }

    /// <summary>
    /// Programs the double to answer the two tools these tests call, because it
    /// answers only tools a test asked for.
    /// </summary>
    /// <remarks>
    /// Both results are deliberately trivial: what is under test is whether the
    /// call reaches the child at all, and a rich payload would only make the
    /// failure harder to read.
    /// </remarks>
    private static void Answering(FakePlaywrightChild child)
    {
        child.Tools["browser_navigate"] = new FakeToolBehaviour
        {
            RawResult = """{"content":[{"type":"text","text":"Page URL: data:text/html,<h1>ok</h1>"}],"isError":false}""",
        };

        child.Tools["browser_get_config"] = new FakeToolBehaviour
        {
            RawResult = """{"content":[{"type":"text","text":"### Config the child resolved"}],"isError":false}""",
        };
    }

    /// <summary>
    /// The provisioner's timers for an in-process arm: polled fast, and watched
    /// by a hang detector, not by a budget.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b><c>OuterDeadline</c> corrected 2026-08-18 (previously 30 s).</b>
    /// Nothing here asserts that it fires -- the arms that exercise a cap
    /// configure that cap explicitly -- so its only job is to stop a wedged
    /// provisioner hanging the run. Thirty seconds is reachable at unbounded
    /// suite parallelism: this loop calls <c>Thread.Sleep</c> on a pool thread
    /// between polls, and the pool grows by about one worker a second, so under
    /// 419 concurrent tests a fake install that costs milliseconds can still be
    /// scheduled late. When it expired, the provisioner reported <i>"another
    /// process has been provisioning for more than 0 minutes"</i>, which is a
    /// product message about a condition that did not exist.
    /// <c>Poll</c> stays at 20 ms because it is a sampling rate, not a bound: it
    /// can make the arm slower, never redder.
    /// </remarks>
    /// <returns>The timers.</returns>
    /// <summary>
    /// The rule an abandoned provisioning mutex obeys, all four combinations.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Asserted on the predicate and not on an interleaving, because the
    /// interleaving cannot be staged.</b> The tree becomes complete when the
    /// holder writes its marker, and the holder abandons the mutex when it dies;
    /// reaching <c>Install</c> with both true at once means landing in the
    /// microseconds between another process's marker write and this process's
    /// acquire, and nothing can put a test there.
    /// <c>Ensure</c> short-circuits on a complete tree, so the end-to-end route
    /// is closed by construction. What <i>is</i> assertable is the rule itself --
    /// and it is the rule that was wrong: an abandoned mutex was taken as
    /// sufficient, and the marker was consulted one line after the tree had gone
    /// ([the adversarial review](../../docs/reviews/2026-08-18-adversarial-locking.md),
    /// A2).
    /// </para>
    /// <para>
    /// The arm that <i>is</i> reachable end to end -- abandoned over an unmarked
    /// tree -- is asserted below, so the branch is known to be wired and not
    /// merely correct in isolation.
    /// </para>
    /// </remarks>
    [Test]
    public async Task AnAbandonedMutexIsOnlyAReasonToDeleteAnUnmarkedTree()
    {
        using var scratch = await ScratchDirectory.CreateAsync("provision-abandoned-predicate");

        var complete = Path.Combine(scratch.Path, "complete");
        var unmarked = Path.Combine(scratch.Path, "unmarked");

        _ = Directory.CreateDirectory(complete);
        _ = Directory.CreateDirectory(unmarked);
        await File.WriteAllTextAsync(Path.Combine(complete, BrowsersManifest.InstallationCompleteMarker), string.Empty);

        // The defect: an abandoned mutex over a COMPLETE tree used to be a
        // reason to delete 203.8 MB that ~100 processes may be running out of.
        // What it actually means is that the holder died inside its prune.
        await Assert.That(BrowserProvisioner.AbandonedTreeIsUnusable(MutexAcquisition.AcquiredAbandoned, complete)).IsFalse();

        // The recovery this branch exists for, unchanged.
        await Assert.That(BrowserProvisioner.AbandonedTreeIsUnusable(MutexAcquisition.AcquiredAbandoned, unmarked)).IsTrue();

        // And an ordinary acquisition is never a reason to delete anything, on
        // either tree.
        await Assert.That(BrowserProvisioner.AbandonedTreeIsUnusable(MutexAcquisition.Acquired, unmarked)).IsFalse();
        await Assert.That(BrowserProvisioner.AbandonedTreeIsUnusable(MutexAcquisition.Acquired, complete)).IsFalse();
    }

    [Test]
    public async Task AnAbandonedMutexOverAnUnmarkedTreeStillDeletesItAndInstallsAgain()
    {
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("provision-abandoned-unmarked");

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var residue = Path.Combine(directory, "half-extracted.bin");

        _ = Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(residue, "what a holder that died mid-extraction left behind");

        // Held open across the abandonment, because a named mutex is
        // reference-counted by its handles: if the abandoning thread held the
        // last one the kernel object dies with it and the next Create makes a
        // brand new, unabandoned object -- the same trap SessionLockTests
        // records having fallen into.
        using var keepAlive = MachineMutex.Create(BrowserProvisioner.MutexNameFor(root, ProvisionedBrowsers.Chromium));

        await AbandonInAProbeAsync(BrowserProvisioner.MutexNameFor(root, ProvisionedBrowsers.Chromium), scratch.Path);

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log, Quick())
        {
            StartInstaller = (_, _) => Task.FromResult<IInstallerRun>(FakeInstaller.Succeeding(directory, TimeSpan.Zero)),
            PruneRevisions = _ => Task.CompletedTask,
        };

        var status = await provisioner.WaitAsync(SessionManager.DefaultBrowser);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed);

        // The unmarked residue went, which is what makes this a recovery and
        // not a re-run on top of somebody's wreckage.
        await Assert.That(File.Exists(residue)).IsFalse();
        await Assert.That(File.Exists(Path.Combine(directory, BrowsersManifest.InstallationCompleteMarker))).IsTrue();
    }

    /// <summary>
    /// Abandons a named mutex: a holder that ends while owning one is the whole
    /// of what <c>AbandonedMutexException</c> reports.
    /// </summary>
    /// <remarks>
    /// <b>A probe that holds it is killed since 2026-10-11</b>, as
    /// <c>SessionLockTests</c> abandons a gate, the maintainer's decision 54: a mutex is
    /// taken only by a wait, and this suite waits on no thread of its own. <i>Previously
    /// a thread of this process took the mutex and ended, and the caller joined it.</i>
    /// </remarks>
    /// <param name="name">The <c>Global\</c> name to abandon.</param>
    /// <param name="scratch">Where the probe writes what it took.</param>
    /// <returns>The abandonment, once the holder is gone.</returns>
    private static async Task AbandonInAProbeAsync(string name, string scratch)
    {
        var ready = Path.Combine(scratch, "abandoning-holder.json");
        int pid;
        long created;

        using (var scope = new JobObjectScope())
        {
            _ = await scope.LaunchAsync(Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe"), scratch, "session-hold-named", name, ready);

            var report = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

            if ((string?)report["acquisition"] is not nameof(MutexAcquisition.Acquired))
            {
                throw new InvalidOperationException(
                    $"The probe that was to abandon '{name}' reported '{report["acquisition"]}', so the mutex is not held by it and this test would measure the wrong branch.");
            }

            pid = (int)report["pid"]!;
            created = ProcessIdentity.CreationTimeOf(pid);

            // A mutex is abandoned when the thread owning it dies without
            // releasing. Nothing short of a real process death produces that.
            ProcessIdentity.Terminate(pid, created);
        }

        var clock = Stopwatch.StartNew();

        while (ProcessIdentity.IsAlive(pid, created))
        {
            if (clock.Elapsed > TestDefaults.ProcessHang)
            {
                throw new TimeoutException($"The probe that was to abandon '{name}' was still running {TestDefaults.ProcessHang} after being terminated.");
            }

            await Task.Delay(20);
        }
    }

    private static ProvisioningTimers Quick() => new()
    {
        Poll = TimeSpan.FromMilliseconds(20),

        // ⚠️ `StallCap` since 2026-08-19 (previously `OuterDeadline`, which is
        // gone). It is doing the same job here as before: nothing in these arms
        // asserts that it fires, so its only role is to stop a wedged provisioner
        // hanging the run.
        StallCap = TestDefaults.ProcessHang,
    };

    /// <summary>
    /// Calls something until its answer satisfies a predicate, or the hang
    /// detector expires.
    /// </summary>
    /// <remarks>
    /// <b>A gate and not a duration.</b> The sentence under test is composed
    /// from the watcher's last sample, and the watcher runs on a thread of its
    /// own -- so "sleep and then assert" would be asserting the scheduler at
    /// unbounded suite parallelism. What this waits for is the condition.
    /// </remarks>
    /// <param name="call">What to call.</param>
    /// <param name="until">What the answer has to satisfy.</param>
    /// <returns>The first answer that satisfied it.</returns>
    private static async Task<string> Eventually(Func<Task<string>> call, Func<string, bool> until)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var last = string.Empty;

        while (clock.Elapsed < TestDefaults.ProcessHang)
        {
            last = await call();

            if (until(last))
            {
                return last;
            }

            await Task.Delay(20);
        }

        throw new InvalidOperationException($"No answer satisfied the condition inside {TestDefaults.ProcessHang}. The last one was: {last}");
    }

    /// <summary>
    /// Waits until the default family's install has ended, asking the way that tells nobody.
    /// </summary>
    /// <param name="provisioner">The provisioner whose install it is.</param>
    /// <returns>The state it ended in.</returns>
    private static async Task<string> EndedAsync(BrowserProvisioner provisioner) =>
        await Eventually(
            async () => (await provisioner.PeekAsync(SessionManager.DefaultBrowser)).State.ToString(),
            state => state is not nameof(ProvisioningState.Provisioning));

    private static JsonObject Init(RigSessionEnvironment sessions, string name) => new()
    {
        ["directory"] = Path.Combine(sessions.Root, name),
        ["purpose"] = "a session created while the browser is still downloading",
        ["headed"] = false,
        ["transcript"] = false,
        ["captureNetwork"] = false,
        ["idleMinutes"] = 10,
    };

    private static JsonObject Navigate(string directory) => new()
    {
        ["url"] = "data:text/html,<h1>ok</h1>",
        ["session"] = directory,
        ["why"] = "the suite exercising this call",
    };

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    /// <summary>
    /// The first-run download size the product quotes at a caller is the figure
    /// the knowledge base publishes, per family.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two places name one number, so they are held against each other</b> --
    /// the same shape as <c>SqliteTests</c> holding the vendored
    /// <c>SQLITE_VERSION</c> against the pin in <c>drift-check.json</c>.
    /// <see cref="BrowserProvisioner.FirstRunDownloadBytes"/> reaches a caller
    /// inside <see cref="SessionErrors.ProvisioningInProgress"/>, a sentence
    /// that reads as a measurement whatever is in it;
    /// <c>kb/playwright/provisioning-and-timings.md</c> is where the measurement
    /// actually lives. <c>FirefoxSessionTests.EveryFamilyThisBuildProvisionsHasAMeasuredDownloadSize</c>
    /// proves a figure EXISTS per family and can say nothing about whether it is
    /// the one somebody measured; this says it is.
    /// </para>
    /// <para>
    /// ⚠️ <b>Added 2026-09-17, planted red against the 1237/1539 constants and
    /// watched.</b> The 2026-09-16 re-measurement at chromium 1244 and firefox
    /// 1544 moved both figures -- 203,824,344 → 207,274,189 and 127,247,129 →
    /// 129,502,321 -- and nothing in the tree would have noticed the constants
    /// staying behind. A browser revision moves these on upstream's schedule and
    /// not on ours, so the failure mode is a refusal quoting a measured-looking
    /// number that was measured of a browser this build no longer provisions.
    /// </para>
    /// <para>
    /// <b>It reads the published sentence as its anchor.</b> Rewording the
    /// article's measurement clause fails this test instead of silently
    /// unhooking it, which is the rule <c>RecordedCountTests</c> is built on.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheQuotedFirstRunDownloadSizeIsTheFigureTheKnowledgeBasePublishes()
    {
        var article = await File.ReadAllTextAsync(Path.Combine(
            RepositoryLayout.Root.FullName, "kb", "playwright", "provisioning-and-timings.md"));

        var chromium = ChromiumDownloadTotal().Match(article);
        var firefox = FirefoxDownloadTotal().Match(article);

        await Assert.That(chromium.Success)
            .IsTrue()
            .Because(
                "kb/playwright/provisioning-and-timings.md no longer carries the Chromium measurement clause this "
                + "test reads as its anchor. Rewording it is what would unhook the check, so the reword fails here.");

        await Assert.That(firefox.Success)
            .IsTrue()
            .Because(
                "kb/playwright/provisioning-and-timings.md no longer carries the Firefox total row this test reads "
                + "as its anchor. Rewording it is what would unhook the check, so the reword fails here.");

        await Assert.That(BrowserProvisioner.FirstRunDownloadBytes[ProvisionedBrowsers.Chromium])
            .IsEqualTo(Bytes(chromium))
            .Because(
                "BrowserProvisioner.FirstRunDownloadBytes quotes a Chromium first-run download at every caller who "
                + "is refused while provisioning runs, and the kb article is where that figure is measured. "
                + "Re-measure -- docs/probes/2026-09-16-provisioning is the rig -- and move BOTH.");

        await Assert.That(BrowserProvisioner.FirstRunDownloadBytes[ProvisionedBrowsers.Firefox])
            .IsEqualTo(Bytes(firefox))
            .Because(
                "BrowserProvisioner.FirstRunDownloadBytes quotes a Firefox first-run download at every caller who "
                + "is refused while provisioning runs, and the kb article is where that figure is measured. "
                + "Re-measure -- docs/probes/2026-09-16-provisioning is the rig -- and move BOTH.");

        // The rendered sentence fragment a caller actually reads, against the MB
        // the same anchor publishes. A constant correct to the byte can still
        // render a stale string if the formatter changes under it.
        await Assert.That(BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Chromium))
            .IsEqualTo($"{chromium.Groups["mb"].Value} MB");

        await Assert.That(BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Firefox))
            .IsEqualTo($"{firefox.Groups["mb"].Value} MB");

        // ⚠️ Not vacuous, and proved off synthetic text and not by doctoring
        // the article: the two anchors must really read a number, and must read
        // DIFFERENT ones, or a regex that matched the same clause twice would
        // satisfy every assertion above.
        await Assert.That(Bytes(chromium)).IsNotEqualTo(Bytes(firefox));
        await Assert.That(Bytes(chromium)).IsGreaterThan(0);
    }

    /// <summary>
    /// A poll tick that arrives after the ticker was disposed does nothing, where it
    /// ended the process.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-10-11, after the second PowerShell run of the release gate at
    /// <c>d1bae44f</c> ended on it</b>, 652 tests in: <i>"Unhandled exception.
    /// System.ObjectDisposedException: Cannot access a disposed object. Object name:
    /// 'Microsoft.Win32.SafeHandles.SafeWaitHandle'."</i>, at
    /// <c>EventWaitHandle.Set()</c> in the ticker's timer callback, from
    /// <c>TimerQueue.FireNextTimers</c>. The ticker's <c>Dispose</c> closed its event
    /// after disposing the timer, and a system timer's <c>Dispose</c> does not wait for
    /// a tick already handed to the thread pool. An exception on a timer thread ends the
    /// process, and in the product that process is the background.
    /// </para>
    /// <para>
    /// <b>No timing in it</b>: <see cref="ManualClock.FireAfterDispose"/> delivers that
    /// tick when the arm asks. The period is the product's own,
    /// <see cref="SessionTimes.ProvisioningPoll"/>.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task APollTickThatArrivesAfterItsTickerIsDisposedDoesNothing()
    {
        var clock = new ManualClock();
        var ticker = new BrowserProvisioner.PollTicker(clock, SessionTimes.ProvisioningPoll);

        ticker.Dispose();

        // Today this throws the gate's ObjectDisposedException out of the tick itself.
        var late = clock.FireAfterDispose();

        await Assert.That(late).IsEqualTo(1)
            .Because("the ticker arms one timer, and its tick has to have run for this arm to be about anything");
    }

    /// <summary>The byte count one anchor published, with its thousands separators removed.</summary>
    /// <param name="match">The anchor match.</param>
    /// <returns>The count.</returns>
    private static long Bytes(Match match) =>
        long.Parse(match.Groups["bytes"].Value.Replace(",", string.Empty, StringComparison.Ordinal), CultureInfo.InvariantCulture);

    /// <summary>
    /// The Chromium first-run total, as the article's measurement clause states
    /// it: the three archives summed, and the rounded MB in the headline.
    /// </summary>
    [GeneratedRegex(
        @"by exact `content-length` from the CDN: (?<mb>[\d.]+)\s+MB\s+down\.\*\*.*?=\s*\*\*(?<bytes>[\d,]+) B\*\*",
        RegexOptions.Singleline)]
    private static partial Regex ChromiumDownloadTotal();

    /// <summary>The Firefox first-run total, as the article's per-archive table totals it.</summary>
    [GeneratedRegex(@"\|\s*\*\*total\*\*\s*\|\s*\*\*(?<bytes>[\d,]+) B = (?<mb>[\d.]+) MB\*\*")]
    private static partial Regex FirefoxDownloadTotal();


    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));
}
