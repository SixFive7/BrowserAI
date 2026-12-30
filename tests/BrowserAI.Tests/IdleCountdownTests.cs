// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A session's idle countdown: its own length in minutes or never, restarted by every call that names
/// the session, and read by the update.
/// </summary>
/// <remarks>
/// <para>
/// Every test drives a <see cref="ManualClock"/>. The hidden default lasts <see cref="ShortPeriod"/>
/// here, so one minute of a setting lasts a tenth of it, and a visible window's hour six of them.
/// </para>
/// <para>
/// Before every step to an exact deadline a test waits until no call holds the countdown
/// (<see cref="NoCallHoldsTheCountdownAsync"/>): a forwarded call lets go of it after its answer is on
/// the wire, so the answer alone does not say that the countdown is free.
/// </para>
/// </remarks>
internal sealed class IdleCountdownTests
{
    /// <summary>The nominal hidden default every test is configured with; nothing waits for it.</summary>
    private static readonly TimeSpan ShortPeriod = TimeSpan.FromMilliseconds(800);

    /// <summary>One minute of an idle setting in these tests: a tenth of the hidden default.</summary>
    private static readonly TimeSpan OneMinute = ShortPeriod / SessionTimes.HiddenIdleMinutes;

    /// <summary>
    /// The clock moves to each deadline exactly and then stands still while the close runs. A close is a
    /// round trip to the child, so a clock that keeps stepping while it waits can pass the next deadline
    /// before the first close is done.
    /// </summary>
    [Test]
    public async Task AVisibleWindowClosesAfterItsOwnHourAndNoLaunchCarriesUpstreamsTimeout()
    {
        var clock = new ManualClock();

        await using var rig = await SessionsAsync(clock);
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var visible = Path.Combine(rig.Root, "visible");
        var hidden = Path.Combine(rig.Root, "hidden");

        await InitAsync(harness, visible, headed: true);
        await InitAsync(harness, hidden, headed: false);

        await NavigateAsync(harness, visible, "the call that starts the visible browser");
        await NavigateAsync(harness, hidden, "the call that starts the hidden browser");

        var visibleChild = rig.SessionChildren[0];
        var hiddenChild = rig.SessionChildren[1];

        // The clock moves a minute so that the navigations' own scopes have gone. A call BrowserAI answers
        // itself then names both sessions at one moment this test knows.
        clock.Advance(OneMinute);
        _ = await harness.Client.RoundTripAsync("tools/list");
        await CatchUpAsync(harness, visible);
        await CatchUpAsync(harness, hidden);

        var named = clock.GetUtcNow();
        var hour = OneMinute * SessionTimes.VisibleIdleMinutes;

        // The hidden one goes first, at its ten minutes.
        await NoCallHoldsTheCountdownAsync(harness, visible, hidden);
        clock.Advance(ShortPeriod);
        await WaitUntilAsync(() => hiddenChild.HasStopped, "the hidden session was not idle-closed at its ten minutes");

        await Assert.That(visibleChild.HasStopped).IsFalse()
            .Because("a visible window closed at the hidden default instead of its own hour");

        // One tick short of its hour, measured from the call that named it: open, with its deadline at the
        // hour.
        await NoCallHoldsTheCountdownAsync(harness, visible);
        clock.AdvanceTicks((hour - ShortPeriod).Ticks - ManualClock.OneTick);
        _ = await harness.Client.RoundTripAsync("tools/list");

        await Assert.That(visibleChild.HasStopped).IsFalse()
            .Because("a visible window closed before its hour had passed");
        await Assert.That(CountdownOf(harness, visible).ClosesAt).IsEqualTo(named + hour);

        // And the visible one at its hour.
        await NoCallHoldsTheCountdownAsync(harness, visible);
        clock.AdvanceTicks(ManualClock.OneTick);
        await WaitUntilAsync(() => visibleChild.HasStopped, "the visible window was not idle-closed at its hour");

        await Assert.That((await RecordedSession.LogOfAsync(visible)).Any(row => row.Tool == CloseReasons.LogRowTool)).IsTrue();

        // The refusal after it says that nobody had used the window either.
        var refused = await NavigateAsync(harness, visible, "the call after the visible window's idle close");

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains($"because no call had named the session for {SessionErrors.Duration(OneMinute * SessionTimes.VisibleIdleMinutes)}, and {CloseReasons.NobodyUsedTheWindow}");

        // Neither launch carries upstream's own timeout: upstream restarts it only on a call it receives, and
        // an agent may set a longer time.
        foreach (var launch in rig.Launches)
        {
            await Assert.That((int?)(await ConfigOfAsync(launch))["timeouts"]?["idle"]).IsEqualTo(BrowserAI.Runtime.BrowserConfiguration.NoIdleTimeout);
        }
    }

    /// <summary>
    /// An idle setting in minutes is the countdown's length, one tick short and one tick past, and a
    /// session set to never is never closed for being idle.
    /// </summary>
    [Test]
    public async Task AnIdleSettingIsTheCountdownsLengthAndNeverMeansNever()
    {
        var clock = new ManualClock();

        await using var rig = await SessionsAsync(clock);
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var three = Path.Combine(rig.Root, "three-minutes");
        var never = Path.Combine(rig.Root, "never");

        await InitAsync(harness, three, headed: false, idle: 3);
        await InitAsync(harness, never, headed: false, idle: IdleSetting.NeverWord);

        // A navigation starts each browser, and the clock moves a minute so that its own scope has gone before
        // the countdown is read.
        await NavigateAsync(harness, never, "the call that starts the browser set to never");
        await NavigateAsync(harness, three, "the call that starts the three-minute browser");

        var threeChild = rig.SessionChildren[0];
        var neverChild = rig.SessionChildren[1];

        clock.Advance(OneMinute);
        _ = await harness.Client.RoundTripAsync("tools/list");

        // A call BrowserAI answers itself starts the countdown at a moment this test knows: one tick short of
        // three minutes after it, the browser is open.
        _ = await ResumeAsync(harness, three, headed: false, idle: 3);

        var named = clock.GetUtcNow();

        await NoCallHoldsTheCountdownAsync(harness, three);
        clock.AdvanceTicks((OneMinute * 3).Ticks - ManualClock.OneTick);
        _ = await harness.Client.RoundTripAsync("tools/list");

        await Assert.That(threeChild.HasStopped).IsFalse();

        // Moved to the deadline exactly and then held still while the close runs, or a slow close would carry
        // the clock past the ten minutes the next assertion rules out.
        await NoCallHoldsTheCountdownAsync(harness, three);
        clock.AdvanceTicks(ManualClock.OneTick);
        await WaitUntilAsync(() => threeChild.HasStopped, "the three-minute session was not idle-closed at its three minutes");

        // Three of the minutes and not ten: the hidden default would have needed more.
        await Assert.That(clock.GetUtcNow() - named).IsEqualTo(OneMinute * 3);

        // Fifty hidden defaults later, the one set to never is still open.
        clock.Advance(ShortPeriod * 50);
        _ = await harness.Client.RoundTripAsync("tools/list");

        await Assert.That(neverChild.HasStopped).IsFalse();
        await Assert.That((await RecordedSession.LogOfAsync(never)).Any(row => row.Tool == CloseReasons.LogRowTool)).IsFalse();
    }

    [Test]
    public async Task AnIdleSettingThatIsNotMinutesOrNeverIsRefusedAndNothingIsCreated()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var wrong = new (string Label, JsonNode Value, string Arrived)[]
        {
            ("zero", 0, "the number 0"),
            ("negative", -5, "the number -5"),
            ("fraction", 1.5, "the number 1.5"),
            ("digits in a string", "10", "the string '10'"),
            ("another word", "sometimes", "the string 'sometimes'"),
            ("a boolean", false, "the value false"),
            ("past a 32-bit count", 3_000_000_000L, "the number 3000000000"),
            ("an object", new JsonObject { ["minutes"] = 10 }, "an object"),
            ("a list", new JsonArray { 10 }, "a list"),
        };

        foreach (var (label, value, arrived) in wrong)
        {
            var directory = Path.Combine(rig.Root, $"refused-{label.Replace(' ', '-')}");

            var answer = await CallAsync(harness, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = directory,
                ["purpose"] = "never created, because its idle setting is not one",
                [IdleSetting.ParameterName] = value,
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
            });

            await Assert.That((bool?)answer["isError"]).IsTrue().Because(label);
            await Assert.That(TextOf(answer)).StartsWith($"'{IdleSetting.ParameterName}' must be a whole number of minutes from 1 to {int.MaxValue.ToString(CultureInfo.InvariantCulture)}, or \"never\"").Because(label);
            await Assert.That(TextOf(answer)).Contains($"and it arrived as {arrived}. Nothing was done.").Because(label);
            await Assert.That(File.Exists(Path.Combine(directory, SessionLayout.DataFileName))).IsFalse().Because(label);
        }

        // The positive control: the word in another case is the word. An idle time longer than the default is
        // held back once at init, and the same call sent again goes through.
        var capitals = new JsonObject
        {
            ["directory"] = Path.Combine(rig.Root, "never-in-capitals"),
            ["purpose"] = "set to never, written in capitals",
            [IdleSetting.ParameterName] = "NEVER",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
        };

        var held = await CallAsync(harness, SessionToolSurface.Init, (JsonObject)capitals.DeepClone());

        await Assert.That(TextOf(held)).StartsWith(SettingsHoldBack.HeldBackOnce);

        var accepted = await CallAsync(harness, SessionToolSurface.Init, capitals);

        await Assert.That((bool?)accepted["isError"]).IsNotEqualTo(true).Because(TextOf(accepted));
        await Assert.That(TextOf(accepted)).Contains($"  {IdleSetting.ParameterName}: never -- this browser is never closed for being idle");
    }

    /// <summary>
    /// Every call that names a live session starts its countdown again, whatever the answer.
    /// </summary>
    /// <remarks>
    /// None of these calls is forwarded, so none holds the countdown through a call in flight: only the
    /// restart keeps the browser open over advances of one tick less than a whole period each.
    /// </remarks>
    [Test]
    public async Task EveryCallThatNamesALiveSessionStartsItsCountdownAgainWhateverTheAnswer()
    {
        var clock = new ManualClock();

        await using var rig = await SessionsAsync(clock);
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var directory = Path.Combine(rig.Root, "named-again-and-again");

        await InitAsync(harness, directory, headed: false);
        await NavigateAsync(harness, directory, "the call that starts the browser");

        var child = rig.SessionChildren[^1];

        // Let the navigation's own scope go before the clock is trusted.
        clock.Advance(OneMinute);
        _ = await harness.Client.RoundTripAsync("tools/list");

        var calls = new (string Tool, JsonObject Arguments)[]
        {
            (SessionToolSurface.Resume, new JsonObject { ["directory"] = directory, ["why"] = "a resume of a session that is live", ["headed"] = false, ["transcript"] = false, ["captureNetwork"] = false, [IdleSetting.ParameterName] = 10 }),
            (SessionToolSurface.CatchUp, new JsonObject { ["session"] = directory, ["why"] = "reading back what the session did" }),
            (SessionToolSurface.ChangePurpose, new JsonObject { ["session"] = directory, ["purpose"] = "a purpose set to keep the session named", ["why"] = "naming the session again" }),
            ("browser_frobnicate", new JsonObject { ["session"] = directory, ["why"] = "a tool BrowserAI does not have" }),
            (LiveSession.BrowserCloseTool, new JsonObject { ["session"] = directory, ["why"] = "a tool BrowserAI denies" }),
            ("browser_snapshot", new JsonObject { ["session"] = directory }),
        };

        foreach (var (tool, arguments) in calls)
        {
            _ = await CallAsync(harness, tool, arguments);

            clock.AdvanceTicks(ShortPeriod.Ticks - ManualClock.OneTick);

            await Assert.That(child.HasStopped).IsFalse()
                .Because($"'{tool}' named the session and its countdown ran out anyway, so the call did not start it again");
        }

        // With nothing more naming it, the countdown runs out.
        await AdvanceUntilAsync(clock, ShortPeriod, () => child.HasStopped, "the session was never idle-closed once the calls stopped");
    }

    /// <summary>
    /// A resume of a live session says that the session is already live and that the call started its idle
    /// countdown again, and names no time; one set to never says that it has no countdown.
    /// </summary>
    /// <remarks>
    /// The texts are asserted as literals as well as against the method that writes them, because a
    /// sentence compared with the method that produces it cannot tell a true sentence from a false one.
    /// </remarks>
    [Test]
    public async Task TheAlreadyLiveAnswerSaysTheCountdownStartedAgainAndNamesNoTime()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var up = Path.Combine(rig.Root, "browser-up");
        var notYet = Path.Combine(rig.Root, "browser-not-started");
        var never = Path.Combine(rig.Root, "set-to-never");

        await InitAsync(harness, up, headed: false);
        await NavigateAsync(harness, up, "the call that starts the browser");
        await InitAsync(harness, notYet, headed: false);
        await InitAsync(harness, never, headed: false, idle: IdleSetting.NeverWord);

        var upAnswer = TextOf(await ResumeAsync(harness, up, headed: false));
        var notYetAnswer = TextOf(await ResumeAsync(harness, notYet, headed: false));
        var neverAnswer = TextOf(await ResumeAsync(harness, never, headed: false, idle: IdleSetting.NeverWord));

        await Assert.That(upAnswer).StartsWith(SessionAnswers.AlreadyLive(browserUp: true, purposeChanged: false));
        await Assert.That(upAnswer).StartsWith(
            "The session is already live, so nothing changed: its browser, its tabs and its settings are as they were. "
            + "This call started its idle countdown again, as every call that names the session does.");

        await Assert.That(notYetAnswer).StartsWith(
            "The session is already live, so nothing changed: its browser is not up yet, and the first browser call starts it with the settings the session already has, or waits for a resume that is starting it. "
            + "This call started its idle countdown again, as every call that names the session does.");

        await Assert.That(neverAnswer).StartsWith(
            "The session is already live, so nothing changed: its browser is not up yet, and the first browser call starts it with the settings the session already has, or waits for a resume that is starting it. "
            + "It has no idle countdown, because its idle setting is never.");

        // No time, in either unit, in the lead line of any of them.
        foreach (var answer in new[] { upAnswer, notYetAnswer, neverAnswer })
        {
            var lead = answer.Split('\n')[0];

            await Assert.That(lead).DoesNotContain("minute");
            await Assert.That(lead).DoesNotContain("hour");
        }
    }

    /// <summary>
    /// What the update reads of every open session: its directory, its purpose, whether it has a window and
    /// when its countdown ends. The deadline is empty for never, and a closed session is not listed.
    /// </summary>
    [Test]
    public async Task TheCountdownsSayWhatEachOpenSessionHoldsAndMoveWithEveryCallThatNamesIt()
    {
        var clock = new ManualClock();

        await using var rig = await SessionsAsync(clock);
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var hidden = Path.Combine(rig.Root, "seam-hidden");
        var visible = Path.Combine(rig.Root, "seam-visible");
        var never = Path.Combine(rig.Root, "seam-never");
        var closed = Path.Combine(rig.Root, "seam-closed");

        await InitAsync(harness, hidden, headed: false);
        await InitAsync(harness, visible, headed: true);
        await InitAsync(harness, never, headed: false, idle: IdleSetting.NeverWord);
        await InitAsync(harness, closed, headed: false);

        _ = await CallAsync(harness, SessionToolSurface.Close, new JsonObject { ["session"] = closed, ["why"] = "a session the seam must leave out" });

        var opened = clock.GetUtcNow();
        var countdowns = harness.Host.Sessions.Countdowns().ToDictionary(countdown => countdown.Directory, StringComparer.OrdinalIgnoreCase);

        await Assert.That(string.Join(",", countdowns.Keys.Select(Path.GetFileName).Order(StringComparer.Ordinal)))
            .IsEqualTo("seam-hidden,seam-never,seam-visible");

        var h = countdowns[SessionPath.For(hidden).FullPath];
        var v = countdowns[SessionPath.For(visible).FullPath];
        var n = countdowns[SessionPath.For(never).FullPath];

        await Assert.That(h.Purpose).IsEqualTo("a session whose countdown the suite reads");
        await Assert.That(h.Visible).IsFalse();
        await Assert.That(v.Visible).IsTrue();
        await Assert.That(h.ClosesAt).IsEqualTo(opened + ShortPeriod);
        await Assert.That(v.ClosesAt).IsEqualTo(opened + (OneMinute * SessionTimes.VisibleIdleMinutes));
        await Assert.That(n.ClosesAt).IsNull();
        await Assert.That(h.BrowserIsOpen).IsFalse();

        // The page is told which session never closes, because an empty countdown also means one that is
        // closing or in use.
        var held = harness.Host.Sessions.Held().ToDictionary(session => Path.GetFileName(session.Directory), StringComparer.OrdinalIgnoreCase);

        await Assert.That(held["seam-never"].NeverCloses).IsTrue();
        await Assert.That(held["seam-hidden"].NeverCloses).IsFalse();
        await Assert.That(held["seam-visible"].NeverCloses).IsFalse();

        // A call that names the session moves its deadline, refused or not.
        clock.Advance(OneMinute * 4);

        _ = await CallAsync(harness, "browser_frobnicate", new JsonObject { ["session"] = hidden, ["why"] = "a refused call that still names the session" });

        var moved = harness.Host.Sessions.Countdowns().Single(countdown => string.Equals(countdown.Directory, SessionPath.For(hidden).FullPath, StringComparison.OrdinalIgnoreCase));

        await Assert.That(moved.ClosesAt).IsEqualTo(clock.GetUtcNow() + ShortPeriod);
        await Assert.That(moved.LastActivity).IsEqualTo(clock.GetUtcNow());
    }

    /// <summary>
    /// A person's input in a visible window, while it is in front, starts the session's countdown again;
    /// input in another window, or with a hidden session's browser in front, counts for nothing.
    /// </summary>
    /// <remarks>
    /// The desktop is a double (<see cref="RigDesktop"/>), so no test touches the keyboard or the mouse.
    /// Three hours of typing, each check one tick short of the hour after the last, without a close is
    /// possible only when the input counts.
    /// </remarks>
    [Test]
    public async Task APersonsInputInAVisibleWindowStartsItsCountdownAgainAndInputElsewhereDoesNot()
    {
        var clock = new ManualClock();

        await using var rig = await SessionsAsync(clock);
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var visible = Path.Combine(rig.Root, "typed-into");
        var hidden = Path.Combine(rig.Root, "never-typed-into");

        await InitAsync(harness, hidden, headed: false);
        await NavigateAsync(harness, hidden, "the call that starts the hidden browser");

        // A hidden session has no window to use, so it starts no check.
        await Assert.That(rig.Desktop.CheckIsRunning).IsFalse();

        await InitAsync(harness, visible, headed: true);
        await NavigateAsync(harness, visible, "the call that starts the visible browser");

        var hiddenChild = rig.SessionChildren[0];
        var visibleChild = rig.SessionChildren[1];

        await Assert.That(rig.Desktop.CheckIsRunning).IsTrue();

        // Input with the hidden browser in front counts for nothing: the hidden session closes at its ten
        // minutes all the same.
        rig.Desktop.InFront(hiddenChild.WindowProcessId);
        rig.Desktop.PersonTypes();
        rig.Desktop.Check();

        // The clock stands still while the close runs, so no step can carry it on towards the visible window's
        // hour.
        await NoCallHoldsTheCountdownAsync(harness, hidden, visible);
        clock.Advance(ShortPeriod);
        await WaitUntilAsync(() => hiddenChild.HasStopped, "the hidden session was not idle-closed at its ten minutes");

        // A call BrowserAI answers itself starts the visible countdown at a moment this test knows.
        _ = await ResumeAsync(harness, visible, headed: true);

        var hour = OneMinute * SessionTimes.VisibleIdleMinutes;

        rig.Desktop.InFront(visibleChild.WindowProcessId);

        for (var typed = 1; typed <= 3; typed++)
        {
            await NoCallHoldsTheCountdownAsync(harness, visible);
            clock.AdvanceTicks(hour.Ticks - ManualClock.OneTick);
            rig.Desktop.TimePasses();
            rig.Desktop.PersonTypes();
            rig.Desktop.Check();

            await Assert.That(visibleChild.HasStopped).IsFalse()
                .Because("the person typed into the window and its countdown ran out anyway");
        }

        // Input with another window in front counts for nothing: one tick short of the hour since the last
        // input that counted, and then past it, the window closes.
        await NoCallHoldsTheCountdownAsync(harness, visible);
        clock.AdvanceTicks(hour.Ticks - ManualClock.OneTick);
        rig.Desktop.InFront(4321);
        rig.Desktop.TimePasses();
        rig.Desktop.PersonTypes();
        rig.Desktop.Check();

        await NoCallHoldsTheCountdownAsync(harness, visible);
        clock.AdvanceTicks(ManualClock.OneTick * 2);

        await WaitUntilAsync(() => visibleChild.HasStopped, "input in another window kept the visible window open");

        // With no visible session left in it, the check stops.
        await Assert.That(rig.Desktop.CheckIsRunning).IsFalse();
    }

    /// <summary>
    /// A visible session that is torn down while its first call starts to watch the browser leaves nothing behind.
    /// The teardown lets go of the watches it finds and comes by only once, so the call lets go of its own.
    /// Otherwise the check of the desktop would go on until BrowserAI ends, for a session that is gone.
    /// </summary>
    [Test]
    public async Task ASessionTornDownWhileItsBrowserIsFirstWatchedLeavesNoCheckRunning()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var visible = Path.Combine(rig.Root, "torn-down-at-its-first-call");

        await InitAsync(harness, visible, headed: true);

        var live = harness.Host.Sessions.Find(visible)!;
        var child = rig.SessionChildren[^1];
        var watchedMeanwhile = false;
        Task? tornDown = null;

        // On the call's own thread: the teardown runs until it waits for the browser server, and it has looked for
        // both watches before that.
        child.WhileTheWatchStarts = () =>
        {
            watchedMeanwhile = child.IsWatched;
            tornDown = live.TearDownAsync().AsTask();
        };

        await NavigateAsync(harness, visible, "the call that starts the browser");
        await Assert.That(tornDown).IsNotNull();
        await tornDown!.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(watchedMeanwhile).IsTrue();
        await Assert.That(rig.Desktop.CheckIsRunning).IsFalse();
        await Assert.That(child.IsWatched).IsFalse();
    }

    /// <summary>
    /// The check runs every two seconds, so a person can type into the window after the last check and
    /// before the hour. The countdown therefore makes the check once more before it decides, or the window
    /// would close under their hands.
    /// </summary>
    [Test]
    public async Task InputInTheLastSecondsBeforeTheHourIsReadBeforeTheWindowIsClosed()
    {
        var clock = new ManualClock();

        await using var rig = await SessionsAsync(clock);
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var visible = Path.Combine(rig.Root, "typed-at-the-last-moment");

        await InitAsync(harness, visible, headed: true);
        await NavigateAsync(harness, visible, "the call that starts the visible browser");

        var child = rig.SessionChildren[^1];

        _ = await ResumeAsync(harness, visible, headed: true);

        var hour = OneMinute * SessionTimes.VisibleIdleMinutes;

        // The person types one tick before the hour runs out, and no check runs.
        rig.Desktop.InFront(child.WindowProcessId);
        await NoCallHoldsTheCountdownAsync(harness, visible);
        clock.AdvanceTicks(hour.Ticks - ManualClock.OneTick);
        rig.Desktop.TimePasses();
        rig.Desktop.PersonTypes();

        // The clock fires the countdown on this thread, so what it decided is readable at once: a deadline a
        // whole hour away, and not a close that has begun.
        await NoCallHoldsTheCountdownAsync(harness, visible);
        clock.AdvanceTicks(ManualClock.OneTick);

        var countdown = harness.Host.Sessions.Countdowns().Single(entry => string.Equals(entry.Directory, SessionPath.For(visible).FullPath, StringComparison.OrdinalIgnoreCase));

        await Assert.That(countdown.ClosesAt).IsEqualTo(clock.GetUtcNow() + hour)
            .Because("the countdown decided the window was idle with input in it that no check had read");

        _ = await harness.Client.RoundTripAsync("tools/list");

        await Assert.That(child.HasStopped).IsFalse();

        // With nothing more, the next hour closes it.
        rig.Desktop.TimePasses();
        await AdvanceUntilAsync(clock, OneMinute, () => child.HasStopped, "the visible window was never idle-closed once the input stopped");
    }

    private static async Task<RigSessionEnvironment> SessionsAsync(ManualClock clock) =>
        await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools["browser_snapshot"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false,
            browserIdlePeriod: ShortPeriod,
            clock: clock);

    private static async Task InitAsync(McpTestHarness harness, string directory, bool headed, JsonNode? idle = null)
    {
        var arguments = new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose countdown the suite reads",
            ["headed"] = headed,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            [IdleSetting.ParameterName] = headed ? 60 : 10,
        };

        if (idle is not null)
        {
            arguments[IdleSetting.ParameterName] = idle;
        }

        var answer = await CallAsync(harness, SessionToolSurface.Init, arguments);

        // An idle time longer than the mode's default is held back once at init, and the same call sent again
        // goes through. SettingsHoldBackTests holds that behaviour, so this helper sends it again.
        if ((bool?)answer["isError"] is true && TextOf(answer).StartsWith(SettingsHoldBack.HeldBackOnce, StringComparison.Ordinal))
        {
            answer = await CallAsync(harness, SessionToolSurface.Init, (JsonObject)arguments.DeepClone());
        }

        if ((bool?)answer["isError"] is true)
        {
            throw new InvalidOperationException($"The arm could not open '{directory}': {TextOf(answer)}");
        }
    }

    private static Task<JsonObject> ResumeAsync(McpTestHarness harness, string directory, bool headed, JsonNode? idle = null)
    {
        var arguments = new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming a session that is live",
            ["headed"] = headed,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            [IdleSetting.ParameterName] = headed ? 60 : 10,
        };

        if (idle is not null)
        {
            arguments[IdleSetting.ParameterName] = idle;
        }

        return CallAsync(harness, SessionToolSurface.Resume, arguments);
    }

    private static async Task CatchUpAsync(McpTestHarness harness, string directory)
    {
        var answer = await CallAsync(harness, SessionToolSurface.CatchUp, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite naming the session at a moment it knows",
        });

        if ((bool?)answer["isError"] is true)
        {
            throw new InvalidOperationException($"The arm could not name '{directory}': {TextOf(answer)}");
        }
    }

    private static SessionCountdown CountdownOf(McpTestHarness harness, string directory) =>
        harness.Host.Sessions.Countdowns().Single(entry => string.Equals(entry.Directory, SessionPath.For(directory).FullPath, StringComparison.OrdinalIgnoreCase));

    private static async Task<JsonObject> ConfigOfAsync(BrowserAI.Protocol.ChildProcessOptions launch)
    {
        var file = launch.Arguments[launch.Arguments.ToList().IndexOf("--config") + 1];

        return JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();
    }

    /// <summary>
    /// Waits, with the clock still, until no call holds the countdown of any of these sessions.
    /// </summary>
    /// <remarks>
    /// A forwarded call holds its session's countdown while it runs and lets go after its answer is on the
    /// wire. A step taken before that meets a countdown that is held or restarts from the moved clock, and
    /// the close the test waits for never comes. <c>IdleCloseAt</c> is empty while a call holds the
    /// countdown.
    /// </remarks>
    private static Task NoCallHoldsTheCountdownAsync(McpTestHarness harness, params string[] directories) =>
        WaitUntilAsync(
            () => directories.All(directory => harness.Host.Sessions.Held().Any(held =>
                string.Equals(held.Directory, SessionPath.For(directory).FullPath, StringComparison.OrdinalIgnoreCase)
                && held.IdleCloseAt is not null)),
            $"a call still held the countdown of {string.Join(" and ", directories.Select(Path.GetFileName))} before the arm stepped the clock to its deadline");

    /// <summary>
    /// Moves the clock a step at a time until an event, bounded by the suite's hang detector.
    /// </summary>
    /// <remarks>
    /// A step that meets a call still in flight starts the countdown again for a whole period, correctly,
    /// so one step may not be enough.
    /// </remarks>
    private static async Task AdvanceUntilAsync(ManualClock clock, TimeSpan step, Func<bool> condition, string whatWentWrong)
    {
        var waited = Stopwatch.StartNew();

        while (!condition())
        {
            if (waited.Elapsed > TestDefaults.InProcessHang)
            {
                throw new TimeoutException($"{whatWentWrong} -- after {waited.Elapsed.TotalSeconds:F1} s.");
            }

            clock.Advance(step);
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }
}
