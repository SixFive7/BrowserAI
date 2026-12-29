// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// The idle close of a session's browser, and what the end of a client or of its input does to a relay and to
/// the session it drove.
/// </summary>
/// <remarks>
/// The tests drive the timer in milliseconds on a clock of their own, and the product ships ten minutes and the
/// real clock. A test value that leaked into the product would show in nothing else, so the shipped values are
/// asserted, and also that no file under <c>src/</c> assigns them.
/// </remarks>
internal sealed partial class BrowserIdleTimerTests
{
    private static readonly string ProbePath = Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe");

    /// <summary>
    /// The idle period of every test that drives a <see cref="ManualClock"/>. Nothing sleeps for it: it is the unit
    /// the clock is moved in.
    /// </summary>
    private static readonly TimeSpan ShortPeriod = TimeSpan.FromMilliseconds(800);

    /// <summary>How long a real browser tree gets to go away once it has been asked to.</summary>
    private static readonly TimeSpan TeardownPatience = TestDefaults.ProcessHang;

    /// <summary>
    /// What only the log says: the idle close's own <c>browser_close</c> had no answer within its cap.
    /// </summary>
    private const string UnansweredIdleClose = "did not answer its idle close within";

    /// <summary>
    /// Both the constant and the source: the constant can be right while the product passes another value.
    /// </summary>
    [Test]
    public async Task TheShippedIdlePeriodIsTenMinutesAndNothingInTheProductChangesIt()
    {
        await Assert.That(BrowserIdleTimer.DefaultIdlePeriod).IsEqualTo(TimeSpan.FromMinutes(10));

        // An assignment and not a mention: SessionManager reads the property, and its declaration initialises it.
        var texts = await TestFiles.ReadAllTextAsync(RepositoryLayout.ProductSourceFiles);

        var offenders = RepositoryLayout.ProductSourceFiles
            .Where(file => IdlePeriodAssignment().IsMatch(texts[file.FullName]))
            .Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName))
            .Order(StringComparer.Ordinal);

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    /// <summary>
    /// A test clock in the product would stop its only idle timer for ever, and a browser that is never closed looks
    /// the same as one in use.
    /// </summary>
    [Test]
    public async Task TheShippedClockIsTheRealOneAndNothingInTheProductReplacesIt()
    {
        // The declaration, read from the source: the scan below cannot see an initialiser, because
        // `{ get; init; } =` has something other than whitespace before the `=`.
        var seam = RepositoryLayout.ProductSourceFiles
            .Single(file => file.Name is "SessionEnvironment.cs");

        await Assert.That(await File.ReadAllTextAsync(seam.FullName))
            .Contains("public TimeProvider Clock { get; init; } = TimeProvider.System;");

        // The control: a pattern that cannot match would find no offender in any tree.
        await Assert.That(ClockAssignment().IsMatch("            Clock = new ManualClock(),")).IsTrue();

        // And what it has to leave alone: the declaration, and a longer name that ends in the property's name.
        await Assert.That(ClockAssignment().IsMatch("    public TimeProvider Clock { get; init; } = TimeProvider.System;")).IsFalse();
        await Assert.That(ClockAssignment().IsMatch("        var manualClock = new ManualClock();")).IsFalse();

        var texts = await TestFiles.ReadAllTextAsync(RepositoryLayout.ProductSourceFiles);

        var offenders = RepositoryLayout.ProductSourceFiles
            .Where(file => ClockAssignment().IsMatch(texts[file.FullName]))
            .Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName))
            .Order(StringComparer.Ordinal);

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    /// <summary>
    /// The tool the timer calls has the name Playwright gives it: after a rename the close would be answered with an
    /// error that only the log sees, and browsers would stay open for ever.
    /// </summary>
    [Test]
    public async Task TheCloseToolIsUpstreamsOwnAndOnlyBrowserAiCallsIt()
    {
        await Assert.That(await UpstreamSurface.DefaultSurfaceAsync()).Contains(LiveSession.BrowserCloseTool);

        // A client may not call it, and does not see it: browserai_close replaces it. The timer calls the session's
        // own child, which asks no verdict.
        await Assert.That(RepositoryVerdicts.Committed.Decide(LiveSession.BrowserCloseTool).IsAllowed).IsFalse();
        await Assert.That(RepositoryVerdicts.Committed.IsWithheldFromTheSurface(LiveSession.BrowserCloseTool)).IsTrue();
    }

    /// <summary>
    /// A session that is driven is never closed, and one that goes quiet is closed once. Either half alone would pass
    /// against a timer that always fires, or against one that never does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the test moves the clock, so that "one tick short of the period" means that also on a busy PC.
    /// </para>
    /// <para>
    /// <c>BrowserProxy</c> counts a call as running until its answer is out, which can be after this test has read
    /// it. A timer that fires in between starts again for a whole period, correctly, so the clock is moved until the
    /// close comes and not once.
    /// </para>
    /// </remarks>
    [Test]
    public async Task EveryToolCallResetsTheTimerAndOnlyASessionThatGoesQuietIsClosed()
    {
        var clock = new ManualClock();

        await using var rig = await RigSessionEnvironment.CreateAsync(
            configure: child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            browserIdlePeriod: ShortPeriod,
            clock: clock);

        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var session = Path.Combine(rig.Root, "driven");

        _ = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browserai_init",
            ["arguments"] = new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "the session driven continuously",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            },
        });

        var child = rig.SessionChildren[^1];

        // Three periods pass over three calls. Each advance stops one tick short of the deadline that the call set,
        // so a timer that ignored the call would fire on the second.
        const int Calls = 3;

        for (var call = 1; call <= Calls; call++)
        {
            _ = await harness.Client.RoundTripAsync("tools/call", new JsonObject
            {
                ["name"] = "browser_navigate",
                ["arguments"] = new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>", ["session"] = session, ["why"] = "the suite exercising this call" },
            });

            clock.AdvanceTicks(ShortPeriod.Ticks - ManualClock.OneTick);

            await Assert.That(child.HasStopped).IsFalse();
        }

        // Every frame the client has had so far, for the silence asserted below.
        var framesBefore = harness.Client.FramesReceived.Count;

        // And now nothing at all.
        await WaitUntilAsync(
            () =>
            {
                clock.Advance(ShortPeriod);
                return child.HasStopped;
            },
            TestDefaults.InProcessHang,
            "the idle close never ended the session's child, however far the clock was moved");

        // One close, however long it is left: the timer stays off until the next call. The round trip after the
        // twenty periods lets through whatever the close had still queued.
        clock.Advance(ShortPeriod * 20);

        _ = await harness.Client.RoundTripAsync("tools/list");

        // The client hears nothing of the close, so the one new frame is the answer to the list.
        await Assert.That(harness.Client.FramesReceived.Count).IsEqualTo(framesBefore + 1);

        await WaitUntilAsync(
            async () => (await RecordedSession.LogOfAsync(session)).Any(row => row.Tool == CloseReasons.LogRowTool && row.Outcome != SessionStore.InFlight),
            TestDefaults.InProcessHang,
            "the idle close never settled its row");

        await Assert.That((await RecordedSession.LogOfAsync(session)).Count(row => row.Tool == CloseReasons.LogRowTool)).IsEqualTo(1);

        // The close asked the browser to close itself, once, so that it writes what it still holds.
        await Assert.That(child.ToolCallsReceived.Count(tool => tool == LiveSession.BrowserCloseTool)).IsEqualTo(1);
    }

    /// <summary>
    /// Without this row the log would have a gap that nobody can explain. It is written the way every other row is:
    /// in flight before the close, and settled after it.
    /// </summary>
    [Test]
    public async Task AnIdleCloseWritesItsOwnRowSoTheLogSaysBrowserAiClosedTheBrowser()
    {
        var clock = new ManualClock();

        await using var rig = await RigSessionEnvironment.CreateAsync(
            configure: child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            browserIdlePeriod: ShortPeriod,
            clock: clock);

        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var session = Path.Combine(rig.Root, "closed-by-the-timer");

        _ = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browserai_init",
            ["arguments"] = new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "a session left to go idle",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            },
        });

        // One call starts the timer: a session that was never driven has no browser to close.
        _ = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>", ["session"] = session, ["why"] = "the call that arms the timer" },
        });

        var child = rig.SessionChildren[^1];

        await WaitUntilAsync(
            () =>
            {
                clock.Advance(ShortPeriod);
                return child.HasStopped;
            },
            TestDefaults.InProcessHang,
            "the idle close never ended the session's child, however far the clock was moved");

        // The row is settled on the way back, so the read waits for the outcome.
        await WaitUntilAsync(
            async () => (await RecordedSession.LogOfAsync(session)).Any(row =>
                row.Tool == CloseReasons.LogRowTool && row.Outcome != SessionStore.InFlight),
            TestDefaults.InProcessHang,
            "the idle close never settled its row");

        var closes = (await RecordedSession.LogOfAsync(session))
            .Where(row => row.Tool == CloseReasons.LogRowTool)
            .ToList();

        await Assert.That(closes.Count).IsEqualTo(1);
        await Assert.That(closes[0].Outcome).IsEqualTo(SessionStore.Successful);

        // It names BrowserAI and the timer, because no client gave this reason.
        await Assert.That(closes[0].Why).Contains("idle");
        await Assert.That(closes[0].Why).Contains("BrowserAI");

        // It names the way back, and does not promise that nothing was lost: the next call can find another page
        // than the one that was open.
        await Assert.That(closes[0].Why).Contains(SessionToolSurface.Resume);
        await Assert.That(closes[0].Why).DoesNotContain("Nothing was lost");

        // And browserai_catch_up, which is where a caller reads the log, shows it.
        var text = TextOf(await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.CatchUp,
            ["arguments"] = new JsonObject { ["session"] = session, ["why"] = "the suite reading back what the idle close wrote" },
        }));

        await Assert.That(text).Contains(CloseReasons.LogRowTool);

        // The control: the caller's own navigation stands beside it as a row of its own.
        await Assert.That(text).Contains("the call that arms the timer");
        await Assert.That((await RecordedSession.LogOfAsync(session)).Count(row => row.Tool == "browser_navigate")).IsEqualTo(1);
    }

    /// <summary>
    /// A slow page, a download or a <c>browser_wait_for</c> can take longer than the period. The double holds the
    /// call until the test lets it go.
    /// </summary>
    [Test]
    public async Task ACallThatOutlivesThePeriodIsNotClosedUnderneath()
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new ManualClock();

        await using var rig = await RigSessionEnvironment.CreateAsync(
            configure: child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { HoldUntil = held.Task };
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            browserIdlePeriod: ShortPeriod,
            clock: clock);

        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var id = await harness.Client.BeginAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>", ["session"] = harness.Session!, ["why"] = "the suite exercising this call" },
        });

        // The double records the call before it holds it. Moving the clock before that would move it while nothing
        // ran, and a close would then be right.
        await WaitUntilAsync(
            () => harness.Child.ToolCallsReceived.Contains("browser_navigate"),
            TestDefaults.InProcessHang,
            "the held call never reached the child, so nothing was outstanding to protect");

        // Three whole periods, and then the only thing that ends the call.
        clock.Advance(ShortPeriod * 3);

        await Assert.That(harness.Child.HasStopped).IsFalse();

        held.SetResult();

        var answer = await harness.Client.AwaitAsync(id, "browser_navigate");

        await Assert.That(answer.Error).IsNull();

        // The period starts again when the call is answered, so the close still comes. The clock is moved more than
        // once, because the call can still count as running just after its answer.
        await WaitUntilAsync(
            () =>
            {
                clock.Advance(ShortPeriod);
                return harness.Child.HasStopped;
            },
            TestDefaults.InProcessHang,
            "the timer never re-armed after the held call was answered, however far the clock was moved");
    }

    /// <summary>
    /// A child that is ended through its input alone can lose what the browser had not written yet, so the close
    /// asks first. Both halves of its patience are held: one tick short of the cap the child still runs, and after
    /// the answer it ends with the clock standing still.
    /// </summary>
    [Test]
    public async Task AnIdleCloseAsksTheBrowserToCloseItselfAndEndsTheChildOnceItHasAnswered()
    {
        var clock = new ManualClock();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = await RigSessionEnvironment.CreateAsync(
            configure: child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour { HoldUntil = answer.Task };
            },
            browserIdlePeriod: ShortPeriod,
            clock: clock);

        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        _ = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>", ["session"] = harness.Session!, ["why"] = "the call that starts the browser and arms the timer" },
        });

        var child = harness.Child;

        await ClockUntilTheIdleCloseArmsItsCapAsync(clock, child);

        await WaitUntilAsync(
            () => child.ToolCallsReceived.Contains(LiveSession.BrowserCloseTool) || child.HasStopped,
            TestDefaults.InProcessHang,
            "the idle close neither asked the browser to close nor ended the child");

        await Assert.That(child.ToolCallsReceived).Contains(LiveSession.BrowserCloseTool);

        // One tick short of the cap the close armed, and the child is still there.
        var left = clock.UntilTheNewestTimerFires();

        await Assert.That(left.HasValue)
            .IsTrue()
            .Because("the cap the idle close armed was no longer running once the close had reached the child, so nothing was waiting for the answer");
        await Assert.That(left!.Value).IsLessThanOrEqualTo(SessionTimes.BrowserCloseCap);

        // The loop that fired the close moves the clock a period at a time and stops once the cap is armed, so at
        // most one period of it has passed.
        await Assert.That(left.Value).IsGreaterThanOrEqualTo(SessionTimes.BrowserCloseCap - ShortPeriod);

        clock.AdvanceTicks(left.Value.Ticks - ManualClock.OneTick);

        _ = await harness.Client.RoundTripAsync("tools/list");

        await Assert.That(child.HasStopped).IsFalse();

        // Its browser still runs, so no reinstall may have the browsers yet.
        await Assert.That(await rig.BrowsersAreFreeAsync()).IsFalse();

        // The browser answers, and the clock is not moved again.
        answer.SetResult();

        await WaitUntilAsync(
            () => child.HasStopped,
            TestDefaults.InProcessHang,
            "the idle close did not end the child once the browser had answered its close");

        await Assert.That(child.ToolCallsReceived.Count(tool => tool == LiveSession.BrowserCloseTool)).IsEqualTo(1);
        await Assert.That(child.BrowserIsOpen).IsFalse();
        await Assert.That(harness.Logs.Logged(UnansweredIdleClose)).IsFalse();

        await WaitUntilAsync(
            async () => (await RecordedSession.LogOfAsync(harness.Session!)).Any(row =>
                row.Tool == CloseReasons.LogRowTool && row.Outcome == SessionStore.Successful),
            TestDefaults.InProcessHang,
            "the idle close never settled its row");

        // And the session that is left stops no reinstall.
        await Assert.That(await rig.BrowsersAreFreeAsync()).IsTrue();
    }

    /// <summary>
    /// A pause that the debugger armed holds every next action, a close included: <c>browser_close</c> had no answer
    /// after 10 s in 18 of 18 runs (<c>@playwright/mcp</c> 0.0.82 and 0.0.83), while a paused child whose input
    /// closed exited within 1.5 s. The cap is for this case, and the double holds the close open in its place.
    /// </summary>
    [Test]
    public async Task AnIdleCloseThatIsNeverAnsweredEndsTheChildWhenItsCapRunsOut()
    {
        var clock = new ManualClock();
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = await RigSessionEnvironment.CreateAsync(
            configure: child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour { HoldUntil = never.Task };
            },
            browserIdlePeriod: ShortPeriod,
            clock: clock);

        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        _ = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>", ["session"] = harness.Session!, ["why"] = "the call that starts the browser and arms the timer" },
        });

        var child = harness.Child;

        await ClockUntilTheIdleCloseArmsItsCapAsync(clock, child);

        await WaitUntilAsync(
            () => child.ToolCallsReceived.Contains(LiveSession.BrowserCloseTool) || child.HasStopped,
            TestDefaults.InProcessHang,
            "the idle close neither asked the browser to close nor ended the child");

        await Assert.That(child.ToolCallsReceived).Contains(LiveSession.BrowserCloseTool);

        var left = clock.UntilTheNewestTimerFires();

        await Assert.That(left.HasValue)
            .IsTrue()
            .Because("the cap the idle close armed was no longer running once the close had reached the child, so nothing was waiting for the answer");

        // The cap is a minute, and at most one period of it has passed.
        await Assert.That(left!.Value).IsLessThanOrEqualTo(SessionTimes.BrowserCloseCap);
        await Assert.That(left.Value).IsGreaterThanOrEqualTo(SessionTimes.BrowserCloseCap - ShortPeriod);

        clock.AdvanceTicks(left.Value.Ticks - ManualClock.OneTick);

        _ = await harness.Client.RoundTripAsync("tools/list");

        await Assert.That(child.HasStopped).IsFalse();

        // The cap runs out. The child was told that the close is cancelled before its input was closed.
        clock.AdvanceTicks(ManualClock.OneTick);

        await WaitUntilAsync(
            () => child.HasStopped,
            TestDefaults.InProcessHang,
            "the idle close did not end the child once its cap had run out");

        await Assert.That(harness.Logs.Logged(UnansweredIdleClose)).IsTrue();
        await Assert.That(child.MethodsReceived).Contains("notifications/cancelled");

        // And the session is closed as after any idle close: the row is settled, and the next call is refused with
        // the way back.
        await WaitUntilAsync(
            async () => (await RecordedSession.LogOfAsync(harness.Session!)).Any(row =>
                row.Tool == CloseReasons.LogRowTool && row.Outcome != SessionStore.InFlight),
            TestDefaults.InProcessHang,
            "the idle close never settled its row");

        var refused = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>", ["session"] = harness.Session!, ["why"] = "the call after an idle close the browser never answered" },
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains(SessionToolSurface.Resume);
    }

    /// <summary>
    /// Moves the clock a period at a time until the idle close has armed its cap or the child has stopped.
    /// </summary>
    /// <remarks>
    /// It looks before it moves. The close runs on a thread of its own once the timer fires, so a loop that moved
    /// first would run the cap down while the close was still arming it.
    /// </remarks>
    private static Task ClockUntilTheIdleCloseArmsItsCapAsync(ManualClock clock, FakePlaywrightChild child)
    {
        var timers = clock.TimersCreated;

        return WaitUntilAsync(
            () =>
            {
                if (clock.TimersCreated > timers || child.HasStopped)
                {
                    return true;
                }

                clock.Advance(ShortPeriod);
                return clock.TimersCreated > timers || child.HasStopped;
            },
            TestDefaults.InProcessHang,
            "the idle close neither armed a cap nor ended the child, however far the clock was moved");
    }

    /// <summary>Against a real browser.</summary>
    /// <remarks>
    /// Every question about processes is asked of this session's own job, because the suite runs several browsers at
    /// once out of the same folder.
    /// </remarks>
    [Test]
    public async Task AnIdleSessionEndsItsWholeChildAndTheNextCallIsRefusedUntilResume()
    {
        // On a PC with no provisioned Chromium this is SKIPPED and not passed, and a release run refuses that.
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        // Only the test moves the clock, so that the close comes when it asks for it and not between its checks.
        var clock = new ManualClock();
        var period = TimeSpan.FromSeconds(3);

        await using var rig = await RigSessionEnvironment.CreateAsync(
            browserIdlePeriod: period,
            clock: clock,
            realSessionChildren: true);

        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var navigate = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = SliceRun.TargetUrl, ["session"] = harness.Session!, ["why"] = "the suite exercising this call" },
        });

        await Assert.That((bool?)navigate["isError"]).IsNotEqualTo(true);

        var child = rig.RealSessionChildren.Single();
        var node = child.ProcessId!.Value;
        var nodeCreated = ProcessIdentity.CreationTimeOf(node);

        // The browser is up before anything is closed: a job that is already gone would have no survivors either.
        var members = child.JobProcessIds()
            .Where(pid => pid != node)
            .Select(pid => (Pid: pid, Created: TryCreationTimeOf(pid)))
            .Where(entry => entry.Created is not null)
            .Select(entry => (entry.Pid, Created: entry.Created!.Value))
            .ToList();

        await Assert.That(BrowsersIn(child, rig).Count).IsGreaterThan(0);

        // The clock is moved more than once, because a call can still count as running just after its answer, and
        // it stops when the close arms its cap, or it would run the cap down while the real browser is closing.
        var timers = clock.TimersCreated;

        await WaitUntilAsync(
            () =>
            {
                if (clock.TimersCreated > timers || !ProcessIdentity.IsAlive(node, nodeCreated))
                {
                    return true;
                }

                clock.Advance(period);
                return clock.TimersCreated > timers || !ProcessIdentity.IsAlive(node, nodeCreated);
            },
            TeardownPatience,
            "the idle close never asked the browser to close and the node child was still running, however far the clock was moved");

        await WaitUntilAsync(
            () => !ProcessIdentity.IsAlive(node, nodeCreated),
            TeardownPatience,
            "the node child was still running long after the session went idle");

        // The clock never reached the cap, so the browser's own answer let the child be ended.
        await Assert.That(harness.Logs.Logged(UnansweredIdleClose)).IsFalse();

        // The browser tree went with it: every process the job held is gone.
        var survivors = new List<int>();

        await WaitUntilAsync(
            () =>
            {
                survivors = [.. members.Where(entry => ProcessIdentity.IsAlive(entry.Pid, entry.Created)).Select(entry => entry.Pid)];
                return survivors.Count is 0;
            },
            TeardownPatience,
            "something in the session's job outlived the idle close");

        await Assert.That(string.Join(", ", survivors)).IsEmpty();

        // And the next call is refused, naming the way back.
        var refused = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = SliceRun.TargetUrl, ["session"] = harness.Session!, ["why"] = "the suite calling a closed session" },
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains(SessionToolSurface.Resume);

        var resumed = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Resume,
            ["arguments"] = new JsonObject { ["directory"] = harness.Session!, ["why"] = "the suite resuming the session the timer closed", ["headed"] = false, ["transcript"] = false, ["captureNetwork"] = false, ["idleMinutes"] = 10 },
        });

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true);
        await Assert.That(rig.RealSessionChildren.Count).IsEqualTo(2);

        var again = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = SliceRun.TargetUrl, ["session"] = harness.Session!, ["why"] = "the suite exercising this call" },
        });

        await Assert.That((bool?)again["isError"]).IsNotEqualTo(true);
        await Assert.That(BrowsersIn(rig.RealSessionChildren[^1], rig).Count).IsGreaterThan(0);
    }

    /// <summary>
    /// What a browser that crashed or was closed already leaves. A close here would start a browser to close it, and
    /// its row would say that BrowserAI had closed one. A line at debug level is the only trace that the timer fired.
    /// </summary>
    [Test]
    public async Task AnIdleTimerThatFindsOnlyTheNodeChildClosesNothingAndWritesNoRow()
    {
        var clock = new ManualClock();

        await using var rig = await RigSessionEnvironment.CreateAsync(
            configure: child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.CallsOpenABrowser = false;
            },
            opensDefaultSession: false,
            browserIdlePeriod: ShortPeriod,
            clock: clock);

        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var session = Path.Combine(rig.Root, "nothing-up");

        _ = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browserai_init",
            ["arguments"] = new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "a session whose browser is not up when the timer fires",
                ["debug"] = true,
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            },
        });

        _ = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>", ["session"] = session, ["why"] = "the call that arms the timer" },
        });

        await WaitUntilAsync(
            () =>
            {
                clock.Advance(ShortPeriod);
                return harness.Logs.Logged("so nothing was closed and no row was written");
            },
            TestDefaults.InProcessHang,
            "the timer never fired, however far the clock was moved");

        var child = rig.SessionChildren[^1];

        await Assert.That(child.HasStopped).IsFalse();
        await Assert.That(child.ToolCallsReceived).DoesNotContain(LiveSession.BrowserCloseTool);
        await Assert.That((await RecordedSession.LogOfAsync(session)).Any(row => row.Tool == CloseReasons.LogRowTool)).IsFalse();

        // And the session was not closed: the next call reaches the same child.
        var again = await harness.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>", ["session"] = session, ["why"] = "the call after a timer that closed nothing" },
        });

        await Assert.That((bool?)again["isError"]).IsNotEqualTo(true);
        await Assert.That(child.ToolCallsReceived.Count(tool => tool == "browser_navigate")).IsEqualTo(2);
    }

    /// <summary>The generated config a launch was given, read back from disk.</summary>
    private static async Task<JsonObject> ConfigOfAsync(BrowserAI.Protocol.ChildProcessOptions launch)
    {
        var file = launch.Arguments[launch.Arguments.ToList().IndexOf("--config") + 1];

        return JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();
    }

    /// <summary>
    /// The end of the input ends the relay and nothing else: the session's node child and its browser stay up in the
    /// background.
    /// </summary>
    /// <remarks>
    /// The background writes that a relay went, with the sessions it still holds, once it has judged what that relay
    /// drove. The survivors are read after that line: earlier, a session that the background was still closing would
    /// pass.
    /// </remarks>
    [Test]
    public async Task StdinEofEndsTheRelayAndLeavesItsSessionToTheBackground()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("idle-eof");

        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());

        var relay = client.ProcessId;
        var relayCreated = ProcessIdentity.CreationTimeOf(relay);
        var background = client.BackgroundProcessId
            ?? throw new InvalidOperationException("The published relay was started with no background beside it.");
        var backgroundCreated = ProcessIdentity.CreationTimeOf(background);

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var session = Path.Combine(scratch.Path, "eof-session");

        await CallOkAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the session a relay's end of input leaves to the background",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            [IdleSetting.ParameterName] = 10,
        });

        await CallOkAsync(client, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            ["session"] = session,
            ["why"] = "the suite bringing a browser up before the relay's input ends",
        });

        // Read while the browser is up: the node child and the browser, which a background that closed the session
        // would end.
        var tree = SessionTreeIn(client.JobProcessIds());

        // Closing stdin, and nothing else. No kill anywhere on this path.
        await Assert.That(await client.CloseAndWaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(client.ExitCode).IsEqualTo(0);

        await Assert.That(await ProcessLogRecords.ForAsync(relay, relayCreated)).Contains(RelayEndedOnEndOfInput);

        var went = await WaitForRecordAsync(background, backgroundCreated, RelayWent(relay), TeardownPatience);

        await Assert.That(went).Contains(OneSessionLeft)
            .Because("a session whose relay went with its browser up is kept in the background (S a)");

        await Assert.That(ProcessIdentity.IsAlive(background, backgroundCreated)).IsTrue();
        await Assert.That(string.Join(", ", tree.Where(member => !ProcessIdentity.IsAlive(member.Pid, member.Created)).Select(member => member.Pid))).IsEmpty()
            .Because("the session's node child and browser are the background's, and nothing ended them");
    }

    /// <summary>
    /// The relay holds a handle on its client and ends when the client is gone, also when its input never ends.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A pipe ends only when its last write handle closes. So a wrapper starts the relay, copies the write end of its
    /// stdin into this test and is then killed: the client is gone and the pipe is still open. The test asserts that
    /// the handle is still its own when the relay has exited, and that the relay's log names the client's exit and
    /// not the end of its input.
    /// </para>
    /// <para>
    /// The background runs in a job of the test's own and the relay in the wrapper's, so that nothing done to the
    /// client reaches the session through a job.
    /// </para>
    /// </remarks>
    [Test]
    public async Task KillingTheClientEndsTheRelayWithoutWaitingForEofAndLeavesTheSessionToTheBackground()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("client-liveness");
        using var backgroundJob = JobObject.CreateKillOnClose();

        var environment = PublishedSlice.InheritedEnvironment();
        var pipe = PublishedBackground.NewPipeName();
        var record = PublishedBackground.RecordFor(environment, [], pipe);

        using var background = await PublishedBackground.StartAsync(backgroundJob, scratch.Path, environment, pipe, []);

        var backgroundCreated = ProcessIdentity.CreationTimeOf(background.Id);

        try
        {
            using var scope = new JobObjectScope();

            var reportPath = Path.Combine(scratch.Path, "report.json");

            var wrapper = await scope.LaunchAsync(
                ProbePath,
                scratch.Path,
                [
                    "client-parent",
                    PublishedSlice.Executable,
                    scratch.Path,
                    Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    reportPath,
                    pipe,
                ]);

            var wrapperCreated = ProcessIdentity.CreationTimeOf(wrapper.Id);

            // Through ProbeReport: a file's name is there before its writer has finished with it.
            var report = (JsonObject)await ProbeReport.ReadAsync(reportPath, TestDefaults.ProcessHang);

            // Handed to this process by the wrapper, and this process's to close.
            var standardInput = (nint)(long)report["standardInputHandle"]!;
            var job = (nint)(long)report["jobHandle"]!;

            try
            {
                await Assert.That((bool)report["navigated"]!).IsTrue().Because(report.ToJsonString());

                // The wrapper is the relay's parent. A watch on another process would fire at another moment and look the
                // same in everything else.
                await Assert.That((int)report["wrapperPid"]!).IsEqualTo(wrapper.Id);

                var relay = (int)report["browserAiPid"]!;
                var relayCreated = ProcessIdentity.CreationTimeOf(relay);

                // The session's tree is the background's, in the test's own job.
                var tree = SessionTreeIn(backgroundJob.ProcessIds());

                // The relay is alive now. One that had died already would pass everything below.
                await Assert.That(ProcessIdentity.IsAlive(relay, relayCreated)).IsTrue();

                // TerminateProcess on the wrapper: it runs no code afterwards, so nothing it does can be the explanation.
                ProcessIdentity.Terminate(wrapper.Id, wrapperCreated);

                await WaitUntilAsync(
                    () => !ProcessIdentity.IsAlive(relay, relayCreated),
                    TeardownPatience,
                    "the relay outlived the client it holds a handle on, with its stdin still open");

                // Asked at the moment the relay's exit is seen: a write handle that is still open means that its input did
                // not end.
                await Assert.That(HandleIsOurs(standardInput)).IsTrue();

                var relaySaid = await ProcessLogRecords.ForAsync(relay, relayCreated);

                await Assert.That(relaySaid).Contains($"The MCP client, pid {wrapper.Id}, has exited");
                await Assert.That(relaySaid).DoesNotContain(RelayEndedOnEndOfInput);

                var went = await WaitForRecordAsync(background.Id, backgroundCreated, RelayWent(relay), TeardownPatience);

                await Assert.That(went).Contains(OneSessionLeft)
                    .Because("a session whose relay went with its browser up is kept in the background (S a)");

                await Assert.That(ProcessIdentity.IsAlive(background.Id, backgroundCreated)).IsTrue();
                await Assert.That(string.Join(", ", tree.Where(member => !ProcessIdentity.IsAlive(member.Pid, member.Created)).Select(member => member.Pid))).IsEmpty()
                    .Because("the session's node child and browser are the background's, and nothing ended them");
            }
            finally
            {
                // The wrapper's job first: closing it ends a relay that a failed assertion left behind.
                NativeHandle.Close(job);
                NativeHandle.Close(standardInput);
            }
        }
        finally
        {
            // The background's job ends it, and the session's tree with it.
            backgroundJob.Dispose();
            DeleteRecord(record);
        }
    }

    /// <summary>What a relay writes when its client's input has ended.</summary>
    private const string RelayEndedOnEndOfInput = "Relay: the client closed its input, so the relay ends.";

    /// <summary>The background's record of a relay going, with what it still holds.</summary>
    private const string OneSessionLeft = "0 relay(s) and 1 session(s) are left";

    /// <summary>
    /// The start of the background's record of one relay going: its name for a relay begins with the pid.
    /// </summary>
    private static string RelayWent(int relay) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Relay {relay}-");

    /// <summary>
    /// The session's node child and browser among a job's members, with their creation times. It never returns an
    /// empty list; it throws.
    /// </summary>
    private static List<(int Pid, long Created)> SessionTreeIn(IEnumerable<int> members)
    {
        var tree = new List<(int Pid, long Created)>();
        var browsers = BrowserAiPaths.BrowsersDirectory;

        foreach (var pid in members)
        {
            var image = ProcessCommandLine.ImagePathOf(pid);
            var line = ProcessCommandLine.Of(pid);

            var isNode = image?.EndsWith(@"payload\node\node.exe", StringComparison.OrdinalIgnoreCase) is true;
            var isBrowser = image?.StartsWith(browsers, StringComparison.OrdinalIgnoreCase) is true
                && line?.Contains("--remote-debugging-pipe", StringComparison.Ordinal) is true
                && line?.Contains("--type=", StringComparison.Ordinal) is not true;

            if ((isNode || isBrowser) && TryCreationTimeOf(pid) is { } created)
            {
                tree.Add((pid, created));
            }
        }

        // A node child and a browser, or the liveness checks would look at nothing.
        if (tree.Count < 2)
        {
            throw new InvalidOperationException(
                $"The session's node child and browser should both be up, and the job held only these of them: {string.Join(", ", tree.Select(member => member.Pid))}.");
        }

        return tree;
    }

    /// <summary>Waits for a record of one process that says a relay went and carries a given text.</summary>
    private static async Task<string> WaitForRecordAsync(int processId, long created, string text, TimeSpan patience)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            var line = (await ProcessLogRecords.ForAsync(processId, created))
                .Split('\n')
                .FirstOrDefault(record => record.Contains(text, StringComparison.Ordinal) && record.Contains(" disconnected; ", StringComparison.Ordinal));

            if (line is not null)
            {
                return line;
            }

            if (waited.Elapsed > patience)
            {
                throw new TimeoutException($"Process {processId} wrote no record carrying '{text}' within {waited.Elapsed.TotalSeconds:F1} s.");
            }

            await Task.Delay(100);
        }
    }

    /// <summary>Calls a tool and requires an answer that is not an error.</summary>
    private static async Task CallOkAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var result = await client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

        if ((bool?)result["isError"] is true)
        {
            throw new InvalidOperationException($"'{tool}' was refused: {TextOf(result)}{Environment.NewLine}{client.StandardErrorSoFar()}");
        }
    }

    /// <summary>
    /// Deletes a background's record: a background that its job ended leaves one that says it crashed.
    /// </summary>
    private static void DeleteRecord(string record)
    {
        try
        {
            File.Delete(record);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Left where it is: a stale record names a pid that is gone.
        }
    }

    /// <summary>
    /// The behaviour cannot tell a wait on a handle from a poll, so the source is read as well. A ping would not do:
    /// MCP removed the method in revision 2026-07-28, so a client need not answer one.
    /// </summary>
    [Test]
    public async Task TheClientWatchIsAHandleRatherThanAPingAndFiresExactlyOnce()
    {
        // The relay does ping its own background while a call runs. Both are BrowserAI and speak revision
        // 2025-11-25, which has the method. Only these two files may.
        string[] relaysProbe =
        [
            Path.Combine("src", "BrowserAI", "Relay", "RelayEngine.Background.cs"),
            Path.Combine("src", "BrowserAI", "Relay", "RelayEngine.Client.cs"),
        ];

        var texts = await TestFiles.ReadAllTextAsync(RepositoryLayout.ProductSourceFiles);

        var pinging = RepositoryLayout.ProductSourceFiles
            .Where(file => texts[file.FullName] is var text
                && (text.Contains("\"ping\"", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("RequestMethods.Ping", StringComparison.Ordinal)
                    || text.Contains("PingAsync", StringComparison.Ordinal)))
            .Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName))
            .Where(file => !relaysProbe.Contains(file, StringComparer.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal);

        await Assert.That(string.Join(Environment.NewLine, pinging)).IsEmpty();

        using var scope = new JobObjectScope();
        using var logs = new CapturingLoggerProvider();
        using var factory = LoggerFactory.Create(builder => _ = builder.AddProvider(logs));

        // cmd.exe with no arguments reads its stdin for ever, and the scope holds the write end, so it stays alive
        // without a timer or a script.
        var client = await scope.LaunchAsync(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            Path.GetTempPath());

        var created = ProcessIdentity.CreationTimeOf(client.Id);
        var fires = 0;

        // With the creation time, because the watcher checks that the pid is the process it was told about before it
        // arms anything. ProcessLivenessTests has the refusals.
        using var watcher = ClientLivenessWatcher.ForProcess(
            client.Id,
            created,
            () => Interlocked.Increment(ref fires),
            factory.CreateLogger("watch"))!;

        await Assert.That(watcher).IsNotNull();
        await Assert.That(watcher.ProcessId).IsEqualTo(client.Id);
        await Assert.That(watcher.HasFired).IsFalse();

        ProcessIdentity.Terminate(client.Id, created);

        await WaitUntilAsync(
            () => Volatile.Read(ref fires) > 0,
            TestDefaults.ProcessHang,
            "the watch never fired after the process it holds a handle on was terminated");

        await Assert.That(watcher.HasFired).IsTrue();

        // Left alone for a while: a watch that armed itself again would show here.
        await Task.Delay(500);

        await Assert.That(Volatile.Read(ref fires)).IsEqualTo(1);
    }

    /// <summary>Every browser process in one session's job, matched by full image path.</summary>
    private static List<int> BrowsersIn(BrowserAI.Proxy.ChildConnection child, RigSessionEnvironment rig)
    {
        var members = child.JobProcessIds().ToHashSet();

        return [.. BrowserProcesses.RunningFrom(rig.Environment.Paths.BrowsersDirectory)
            .Where(entry => members.Contains(entry.ProcessId))
            .Select(entry => entry.ProcessId)];
    }

    private static long? TryCreationTimeOf(int processId)
    {
        try
        {
            return ProcessIdentity.CreationTimeOf(processId);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // It exited between the job's list and this call. Its pid can be reused, so it is not recorded.
            return null;
        }
    }

    private static bool HandleIsOurs(nint handle) => NativeHandle.IsValid(handle);

    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));

    private static Task WaitUntilAsync(Func<bool> condition, TimeSpan patience, string whatWentWrong) =>
        WaitUntilAsync(() => Task.FromResult(condition()), patience, whatWentWrong);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan patience, string whatWentWrong)
    {
        var waited = Stopwatch.StartNew();

        while (!await condition())
        {
            if (waited.Elapsed > patience)
            {
                throw new TimeoutException($"{whatWentWrong} -- after {waited.Elapsed.TotalSeconds:F1} s.");
            }

            await Task.Delay(100);
        }
    }

    /// <summary>An assignment to the idle period, and not a mention of it.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"BrowserIdlePeriod\s*=[^=]")]
    private static partial System.Text.RegularExpressions.Regex IdlePeriodAssignment();

    /// <summary>An assignment to the clock, and not a mention of it.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\bClock\s*=[^=]")]
    private static partial System.Text.RegularExpressions.Regex ClockAssignment();

}
