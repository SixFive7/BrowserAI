// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Relay;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The states between the ordinary ones: a background still greeting, a pipe that
/// closes on an agreement, a client that cannot be written to, a finder that fails.
/// </summary>
internal sealed partial class RelayTests
{
    /// <summary>
    /// What the client sends that is neither a call nor answered by the relay is
    /// dropped while the relay is not connected, and never reaches a background that
    /// has not answered its greeting.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task NotificationsAndAnswersAreDroppedUntilTheRelayIsConnected()
    {
        await using var rig = RelayRig.Start();
        var background = rig.Finder.Offer();
        _ = await rig.InitializeAsync();

        // The background holds its answer to the greeting, so the relay is greeting.
        var hello = await background.NextAsync();

        await rig.SendAsync("""{"jsonrpc":"2.0","method":"notifications/roots/list_changed"}""");
        await rig.SendAsync("""{"jsonrpc":"2.0","id":"bg-0","result":{"roots":[]}}""");
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await background.SendAsync(Frames.HelloAnswer(hello.IdText!, FakeBackground.Pid));

        // The replay is the first thing after the greeting: neither went on.
        var replay = await background.NextAsync();

        await Assert.That(replay.Method).IsEqualTo("initialize");
        await background.SendAsync(Frames.ReplayAnswer(replay.IdText!));
        await Assert.That((await background.NextAsync()).Method).IsEqualTo("notifications/initialized");

        // Connected, the same notification goes on.
        const string Roots = """{"jsonrpc":"2.0","method":"notifications/roots/list_changed"}""";
        await rig.SendAsync(Roots);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(Roots);
    }

    /// <summary>
    /// A held call whose deadline comes while the background it found has not answered
    /// its greeting is answered as not run, to be called again, and never passed on.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Not with the hang's sentence since 250, 2026-12-28</b> (previously with it, when
    /// the deadline was the hang bound's own 150 s): a background that is slow for 45 s is not
    /// hung, and no person is sent anywhere for it.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AHeldCallWhoseDeadlineComesDuringTheGreetingIsAnsweredAsNotRunAndNotAsAHang()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        // Look by look, so that the look that finds the background comes one look
        // before the call's deadline.
        var looks = (int)((RelayConstants.HoldBound - RelayConstants.LookWhileHolding) / RelayConstants.LookWhileHolding);

        for (var look = 1; look < looks; look++)
        {
            await rig.StepAsync(RelayConstants.LookWhileHolding);
        }

        var background = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);

        var hello = await background.NextAsync();

        await Assert.That(hello.Method).IsEqualTo("browserai/hello");

        await rig.StepAsync(RelayConstants.LookWhileHolding - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(OneTick);
        var answered = await rig.NextAsync();

        await Assert.That(answered.IdText).IsEqualTo("1");
        await Assert.That(answered.IsToolError).IsTrue();
        await Assert.That(answered.ToolText).IsEqualTo(
            "BrowserAI's background process is running, but it was not ready to take calls within the 45 seconds this one was held, so 'browser_navigate' was NOT run: nothing reached a browser. "
            + "Call it again: BrowserAI holds that call for up to 45 seconds too, and passes it on as soon as its background process takes it.");
        Match(answered.ToolText, nameof(RelayErrors.SlowToAnswer), RelayErrors.SlowToAnswer("browser_navigate", RelayConstants.HoldBound));

        // Greeted late, the background is never handed the answered call: the next
        // frame after the handshake answers its own question.
        await background.AnswerGreetingAsync(hello);
        await Assert.That((await AskAsync(background, "r1")).IdText).IsEqualTo("r1");
    }

    /// <summary>
    /// A background that never answers its greeting is reported hung after the hang
    /// bound, and a call held for it is answered then, before its own deadline; one whose
    /// own deadline came first was answered at that, with nothing said of a hang.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABackgroundThatNeverAnswersItsGreetingIsReportedHungAndItsHeldCallsAnswered()
    {
        await using var rig = RelayRig.Start();
        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        var background = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileIdle);
        await Assert.That((await background.NextAsync()).Method).IsEqualTo("browserai/hello");

        // Held, since the greeting has not been answered, and answered at its own deadline,
        // which is long before the hang bound since 250, 2026-12-28.
        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await rig.StepAsync(RelayConstants.HoldBound);
        Match((await OnlyAnswerAsync(rig, "1")).ToolText, nameof(RelayErrors.SlowToAnswer), RelayErrors.SlowToAnswer("browser_navigate", RelayConstants.HoldBound));

        // A second one, a second before the hang bound runs out.
        await rig.StepAsync(RelayConstants.HangBound - RelayConstants.HoldBound - TimeSpan.FromSeconds(1));
        await rig.SendAsync(RelayRig.CallFrame("2"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(TimeSpan.FromSeconds(1) - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(OneTick);
        Match((await OnlyAnswerAsync(rig, "2")).ToolText, nameof(RelayErrors.Hung), RelayErrors.Hung("browser_navigate", wasPassedOn: false, RelayRig.Facts.LogPath));
    }

    /// <summary>
    /// A pipe that closes while the relay has agreed to end hands what it held back to
    /// the client's side: the call waits for the next background and goes to it.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task APipeThatClosesOnAnAgreementKeepsWhatItHeldForTheNextBackground()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.StepAsync(RelayConstants.IdleCountdown);
        await Assert.That((bool?)(await AskAsync(background, "r1")).Result!["ready"]).IsTrue();

        var call = RelayRig.CallFrame("1");
        await rig.SendAsync(call);
        await Assert.That((await background.NextAsync()).Method).IsEqualTo("browserai/withdraw");

        rig.Finder.Absence = new BackgroundAbsence.Starting();
        background.GoAway();

        // The relay closes its end once it has handled the closing, and has settled
        // once the call it held is held again.
        await Assert.That(await background.ClosedAsync()).IsTrue();
        await rig.SettledAsync();
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        var next = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);
        _ = await next.GreetAsync();

        await PassedOnAfterWaitingAsync(next, call, RelayConstants.LookWhileHolding);
    }

    /// <summary>A client whose output cannot be written has gone, and the relay ends.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AClientWhoseOutputCannotBeWrittenEndsTheRelay()
    {
        await using var rig = RelayRig.Start(gated: true);
        var (background, _) = await rig.ConnectedAsync();

        rig.Gate!.Break();
        await rig.SendAsync("""{"jsonrpc":"2.0","id":"p1","method":"ping"}""");

        await Assert.That((await rig.EndedAsync()).Reason).IsEqualTo(RelayEnding.ClientWentAway);
        await Assert.That(await background.ClosedAsync()).IsTrue();
    }

    /// <summary>
    /// A finder that fails is read as no background: a failed look is looked again,
    /// and a failed explanation reads as a task nobody could read.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFinderThatFailsIsReadAsNoBackgroundAndATaskNobodyCouldRead()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.FailsToLook = true;
        rig.Finder.FailsToExplain = true;

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();
        await Assert.That(rig.Finder.Looks).IsEqualTo(1);

        await rig.StepAsync(RelayConstants.LookWhileIdle);
        await Assert.That(rig.Finder.Looks).IsEqualTo(2);

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(RelayConstants.HoldBound);
        var answered = await rig.NextAsync();

        await Assert.That(answered.IdText).IsEqualTo("1");
        Match(answered.ToolText, nameof(RelayErrors.NotRunning), RelayErrors.NotRunning("browser_navigate", TaskState.Unknown, string.Empty, null, RelayConstants.HoldBound));
    }

    /// <summary>
    /// Nothing a client's frame carries, and nothing the classifier read, reaches the
    /// relay's log: a record names a frame by its method and id.
    /// </summary>
    /// <remarks>
    /// The root's measurement of 2026-10-08: a Claude Code server inherits a messaging
    /// socket and its secret token in its environment. The classifier reads the
    /// client's environment and command line, so its failure is logged by type and
    /// code; a call's arguments are the client's data and are never logged at all.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task NothingTheClientSentOrTheClassifierReadReachesTheLog()
    {
        const string Token = "relay-suite-secret-token-4711";
        const string Argument = "relay-suite-secret-argument-0815";

        await using var rig = RelayRig.Start(readClient: _ => throw new InvalidOperationException($"CLAUDE_CODE_MESSAGING_SOCKET_TOKEN={Token}"));
        rig.Finder.Absence = new BackgroundAbsence.Crashed(DateTimeOffset.UnixEpoch, 1, RelayRig.Facts.LogPath);

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1").Replace("https://example.invalid/", "https://example.invalid/" + Argument, StringComparison.Ordinal));
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("1");
        await rig.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/call\",\"params\":{\"name\":\"" + Argument);
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("9");

        var records = rig.Logs;

        // The log was written: the classifier's failure, the call answered in place
        // and the unreadable frame are all in it.
        await Assert.That(records.Count(record => record.Message.Contains(nameof(InvalidOperationException), StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(records.Count(record => record.Message.Contains("answered call 1", StringComparison.Ordinal))).IsEqualTo(1);

        var leaked = records
            .Where(record => (record.Message + record.Exception).Contains(Token, StringComparison.Ordinal)
                || (record.Message + record.Exception).Contains(Argument, StringComparison.Ordinal))
            .Select(record => record.Message);

        await Assert.That(string.Join(Environment.NewLine, leaked)).IsEmpty();
    }

    /// <summary>
    /// A call that arrives while the finder is still answering for an earlier one is
    /// asked about again once that answer is in, so an answer read before the call
    /// arrived never decides it.
    /// </summary>
    /// <remarks>
    /// Here the finder reads "starting" for the first call, the crash is recorded while
    /// it is still answering, and the second call arrives: both calls are answered at
    /// once with the crash, from the second question. Found as a flake, 1 run in 10 of
    /// <see cref="ACrashIsAnsweredAtOnceAndSoIsEveryCallHeldBeforeIt"/>, which leaves the
    /// order of the two answers to the thread pool.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACallThatArrivesWhileTheFinderIsAnsweringIsAskedAboutAgain()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        rig.Finder.HoldExplanations();
        await rig.SendAsync(RelayRig.CallFrame("1"));
        await rig.Finder.ExplanationWaiting.WaitAsync(TestDefaults.InProcessHang);

        var at = new DateTimeOffset(2026, 10, 8, 15, 0, 0, TimeSpan.Zero);
        const string Log = @"C:\Data\BrowserAI-relay-tests\logs\browserai-20261008.log";
        rig.Finder.Absence = new BackgroundAbsence.Crashed(at, 7, Log);

        await rig.SendAsync(RelayRig.CallFrame("2"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        rig.Finder.ReleaseExplanations();

        var first = await rig.NextAsync();
        var second = await rig.NextAsync();

        await Assert.That(first.IdText).IsEqualTo("1");
        await Assert.That(second.IdText).IsEqualTo("2");
        Match(first.ToolText, nameof(RelayErrors.Crashed), RelayErrors.Crashed(at, 7, Log));
        Match(second.ToolText, nameof(RelayErrors.Crashed), RelayErrors.Crashed(at, 7, Log));
    }

    /// <summary>
    /// A held call whose deadline comes while the finder is answering a question asked
    /// before it waits for a question asked at or after its deadline.
    /// </summary>
    /// <remarks>
    /// Item 5 of the build brief: <i>"At a deadline, Explain() again"</i>. Here the
    /// finder is asked for a second call a tick before the first call's deadline and
    /// reads a ready task; the task is disabled after the deadline has come; the first
    /// call is answered with the disabled task, from the question asked at its deadline.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADeadlineThatComesWhileTheFinderIsAnsweringIsAskedAboutAgain()
    {
        const string TaskName = FakeBackgroundFinder.TaskName;

        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.NotRunning(TaskState.Ready, TaskName, null);

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await rig.StepAsync(RelayConstants.HoldBound - OneTick);

        rig.Finder.HoldExplanations();
        await rig.SendAsync(RelayRig.CallFrame("2"));
        await rig.Finder.ExplanationWaiting.WaitAsync(TestDefaults.InProcessHang);

        // The first call's deadline comes while that question is open; the barrier
        // returns once the relay has handled it.
        rig.Clock.Advance(OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        rig.Finder.Absence = new BackgroundAbsence.NotRunning(TaskState.Disabled, TaskName, null);
        rig.Finder.ReleaseExplanations();

        var answered = await rig.NextAsync();

        await Assert.That(answered.IdText).IsEqualTo("1");
        Match(answered.ToolText, nameof(RelayErrors.NotRunning), RelayErrors.NotRunning("browser_navigate", TaskState.Disabled, TaskName, null, RelayConstants.HoldBound));

        // The second call's own deadline is still a hold bound away.
        await rig.SettledAsync();
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
    }
}
