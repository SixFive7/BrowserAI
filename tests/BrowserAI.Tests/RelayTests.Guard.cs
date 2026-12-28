// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Relay;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Every call has an answer 45 s after it reached the relay, or 5 s later when the
/// background is alive: what the relay answers itself when the background does not, and
/// what it tells the background about a call that had waited.
/// </summary>
/// <remarks>
/// <para>
/// <b>250, 2026-12-28.</b> DeepSeek Harness gives up on a call after 60 s, and a call that
/// is given up is lost with its result. The background answers a slow call itself; these
/// arms hold what happens when it cannot, which no background of the product's can be made
/// to do on demand, so every background here is the suite's.
/// </para>
/// <para>
/// <b>Each arm was seen red on 2026-12-28</b> against the engine as it was, which had no
/// such bound: a call passed on had no answer before the background had been silent for
/// 150 s, one an update agreement held had none at all, and no <c>browserai/waited</c> was
/// sent. One arm was green from its first run and says in its own remarks how it was planted
/// red.
/// </para>
/// </remarks>
internal sealed partial class RelayTests
{
    private const string Wait = "browserai_wait_for_result";

    /// <summary>The moment a background that is alive has had its chance to answer first.</summary>
    private static readonly TimeSpan WithTheGrace = RelayConstants.AnswerWithin + RelayConstants.AnswerGrace;

    /// <summary>
    /// A call passed on to a background that says nothing any more is answered at the bound
    /// and not a tick before, with a sentence that says it may have run; its late answer is
    /// dropped, nothing is cancelled, and a call its client cancelled is answered no more.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACallASilentBackgroundNeverAnswersIsAnsweredAtTheBound()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await rig.SendAsync(RelayRig.CallFrame("2"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("2");

        await rig.SendAsync(RelayRig.CancelFrame("2"));
        await Assert.That((await background.NextAsync()).Method).IsEqualTo("notifications/cancelled");

        await rig.StepAsync(RelayConstants.AnswerWithin - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(OneTick);
        var answered = await OnlyAnswerAsync(rig, "1");

        await Assert.That(answered.IsToolError).IsTrue();
        await Assert.That(answered.ToolText).IsEqualTo(
            "BrowserAI's background process has not answered 'browser_navigate' in the 45 seconds since that call came in, so what became of it is not known. "
            + "Nothing was stopped, and its answer will not reach you any more. "
            + "The call had already been passed on, so it may have run, in part or in full, and may still be running: read browserai_catch_up for its session before you repeat it.");
        Match(answered.ToolText, nameof(RelayErrors.Unanswered), RelayErrors.Unanswered("browser_navigate", RelayConstants.AnswerWithin));

        // Nothing but probes reached the background since: the call was not cancelled in it.
        await Assert.That(string.Join(Environment.NewLine, await SaidButProbesAsync(background, "r1"))).IsEmpty();

        // Its answer comes after all, and the client has had one.
        await background.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"late"}]}}""");
        _ = await SaidButProbesAsync(background, "r2");
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
    }

    /// <summary>
    /// A background that answers its probes has the grace to answer the call first: its
    /// answer inside it goes to the client as it was written, and only past it does the
    /// relay answer.
    /// </summary>
    /// <remarks>
    /// Only the background can answer a slow call with the value its result is fetched by, so
    /// its answer has to win from the relay's.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABackgroundThatIsAliveHasTheGraceToAnswerFirst()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

        await KeepAnsweringAsync(rig, background, RelayConstants.ProbeInterval * 4);
        await rig.StepAsync(WithTheGrace - (RelayConstants.ProbeInterval * 4) - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        const string StillRunning = """{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"still_running"}]}}""";
        await background.SendAsync(StillRunning);
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(StillRunning);

        // The same background, and a call it answers nothing on although it lives.
        await rig.StepAsync(OneTick);
        await rig.SendAsync(RelayRig.CallFrame("2"));
        await Assert.That((await NextAboutCallsAsync(background)).IdText).IsEqualTo("2");

        await KeepAnsweringAsync(rig, background, RelayConstants.ProbeInterval * 4);
        await rig.StepAsync(WithTheGrace - (RelayConstants.ProbeInterval * 4) - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(OneTick);
        var answered = await OnlyAnswerAsync(rig, "2");

        Match(answered.ToolText, nameof(RelayErrors.Unanswered), RelayErrors.Unanswered("browser_navigate", WithTheGrace));
        await Assert.That(answered.ToolText).Contains("in the 50 seconds since that call came in");
    }

    /// <summary>
    /// A background is silent when it has left two probes unanswered, counted from the last
    /// one it answered.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task SilenceIsCountedFromTheLastProbeTheBackgroundAnswered()
    {
        // Answered for 20 s: 25 s of silence at the bound. For 30 s: 15 s, which is not enough.
        await answeredAtAsync(answers: 2, RelayConstants.AnswerWithin);
        await answeredAtAsync(answers: 3, WithTheGrace);

        static async Task answeredAtAsync(int answers, TimeSpan moment)
        {
            await using var rig = RelayRig.Start();
            var (background, _) = await rig.ConnectedAsync();
            _ = await rig.ListAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

            await KeepAnsweringAsync(rig, background, RelayConstants.ProbeInterval * answers);
            await rig.StepAsync(moment - (RelayConstants.ProbeInterval * answers) - OneTick);
            await Assert.That(await rig.BarrierAsync()).IsEmpty();

            await rig.StepAsync(OneTick);
            Match((await OnlyAnswerAsync(rig, "1")).ToolText, nameof(RelayErrors.Unanswered), RelayErrors.Unanswered("browser_navigate", moment));
        }
    }

    /// <summary>
    /// The bound counts from the call's arrival at the relay and not from when it was passed
    /// on, so a call that was held first has its answer no later than any other.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheBoundCountsFromTheCallsArrivalAndNotFromItsPassingOn()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        var call = RelayRig.CallFrame("1");
        await rig.SendAsync(call);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        var held = TimeSpan.FromSeconds(30);
        await rig.StepAsync(held - RelayConstants.LookWhileHolding);
        var background = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);
        _ = await background.GreetAsync();
        await PassedOnAfterWaitingAsync(background, call, held);

        // Silent for 15 s at 45 s, which is short of silence, so the grace runs out first.
        await rig.StepAsync(WithTheGrace - held - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(OneTick);
        Match((await OnlyAnswerAsync(rig, "1")).ToolText, nameof(RelayErrors.Unanswered), RelayErrors.Unanswered("browser_navigate", WithTheGrace));
    }

    /// <summary>
    /// After the relay has answered a call itself it goes on asking whether the background is
    /// alive until one probe has been answered, and then stops; the next call is passed on.
    /// </summary>
    /// <remarks>
    /// Without it, a background that fell silent under one call would never be called hung:
    /// nothing is outstanding once that call has been answered. That it is called hung is
    /// <see cref="AHungBackgroundIsReportedAfterTheHangBoundAndAnsweringAProbeClearsIt"/>.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheRelayGoesOnProbingAfterItsOwnAnswerUntilOneProbeIsAnswered()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

        await rig.StepAsync(RelayConstants.AnswerWithin);
        _ = await OnlyAnswerAsync(rig, "1");

        // Two more probes with nothing outstanding: the fifth and the sixth.
        await rig.StepAsync((RelayConstants.ProbeInterval * 6) - RelayConstants.AnswerWithin);

        for (var probe = 1; probe <= 6; probe++)
        {
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo($"{RelayWire.IdPrefix}ping-{probe}");
        }

        await background.SendAsync(Frames.Empty($"{RelayWire.IdPrefix}ping-6"));
        _ = await AskAsync(background, "r1");

        // Answered: no probe follows, and a call goes to the background as ever.
        await rig.StepAsync(RelayConstants.ProbeInterval * 3);
        _ = await AskAsync(background, "r2");

        var second = RelayRig.CallFrame("2");
        await rig.SendAsync(second);
        await Assert.That((await NextAboutCallsAsync(background)).Text).IsEqualTo(second);
    }

    /// <summary>
    /// A wait for a result that the relay answers itself is cancelled in the background, so
    /// that a background that comes back does not count the result as handed over; no other
    /// call is cancelled, and the sentence says to call the wait again.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task OnlyAWaitForAResultIsCancelledInTheBackgroundWhenTheRelayAnswersIt()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await rig.SendAsync(RelayRig.CallFrame("\"two\"", Wait));
        await rig.SendAsync(RelayRig.CallFrame("3", Wait));

        for (var call = 0; call < 3; call++)
        {
            await Assert.That((await background.NextAsync()).Method).IsEqualTo("tools/call");
        }

        await rig.StepAsync(RelayConstants.AnswerWithin);
        var answered = await rig.BarrierAsync();

        await Assert.That(string.Join(' ', answered.Select(frame => frame.IdText))).IsEqualTo("1 two 3");

        foreach (var wait in answered.Skip(1))
        {
            await Assert.That(wait.IsToolError).IsTrue();
            await Assert.That(wait.ToolText).IsEqualTo(
                "BrowserAI's background process has not answered 'browserai_wait_for_result' in the 45 seconds since that call came in, so whether the result is ready is not known. "
                + "Nothing was stopped. Call browserai_wait_for_result again with the same 'call'.");
            Match(wait.ToolText, nameof(RelayErrors.Unanswered), RelayErrors.Unanswered(Wait, RelayConstants.AnswerWithin));
        }

        var said = await SaidButProbesAsync(background, "r1");

        await Assert.That(string.Join(' ', said.Select(frame => frame.Method))).IsEqualTo("notifications/cancelled notifications/cancelled");
        await Assert.That(string.Join(' ', said.Select(frame => frame.Params!["requestId"]!.ToJsonString()))).IsEqualTo("\"two\" 3");
    }

    /// <summary>
    /// A wait the background never answered because it hung is cancelled in it as well, and
    /// its sentence says to call the wait again once the background answers.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AWaitTheHangSentenceAnswersIsCancelledInTheBackgroundToo()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        // One call to start the silence with, and the wait a second before the hang bound.
        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");
        await rig.StepAsync(RelayConstants.HangBound - TimeSpan.FromSeconds(1));
        _ = await rig.BarrierAsync();

        await rig.SendAsync(RelayRig.CallFrame("2", Wait));
        await Assert.That((await NextAboutCallsAsync(background)).IdText).IsEqualTo("2");
        await rig.StepAsync(TimeSpan.FromSeconds(1));

        var answered = await OnlyAnswerAsync(rig, "2");

        Match(answered.ToolText, nameof(RelayErrors.Hung), RelayErrors.Hung(Wait, wasPassedOn: true, RelayRig.Facts.LogPath));
        await Assert.That(answered.ToolText).Contains("Once it answers again, call browserai_wait_for_result again with the same 'call'.");
        await Assert.That(answered.ToolText).DoesNotContain("part of it may have happened");

        var said = await SaidButProbesAsync(background, "r1");

        await Assert.That(said.Count).IsEqualTo(1);
        await Assert.That(said[0].Method).IsEqualTo("notifications/cancelled");
        await Assert.That(said[0].Params!["requestId"]!.ToJsonString()).IsEqualTo("2");
    }

    /// <summary>
    /// A call the relay held is passed on right behind a message that says how long it had
    /// waited, its id as the client wrote it; one that arrives while the relay is connected
    /// is passed on alone.
    /// </summary>
    /// <remarks>
    /// The background's 45 s start when the call reached the relay, and only the relay knows
    /// when that was.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACallTheRelayHeldIsPassedOnBehindHowLongItHadWaited()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        var first = RelayRig.CallFrame("1");
        await rig.SendAsync(first);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await rig.StepAsync(TimeSpan.FromMilliseconds(1500));

        var second = RelayRig.CallFrame("\"two\"");
        await rig.SendAsync(second);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        var background = rig.Finder.Offer();
        await rig.StepAsync(TimeSpan.FromMilliseconds(250));
        _ = await background.GreetAsync();

        await PassedOnAfterWaitingAsync(background, first, TimeSpan.FromMilliseconds(1750));
        await PassedOnAfterWaitingAsync(background, second, TimeSpan.FromMilliseconds(250));

        var third = RelayRig.CallFrame("3");
        await rig.SendAsync(third);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(third);
    }

    /// <summary>
    /// A call an update agreement held is passed on right behind how long it had waited, and
    /// a notification held beside it is passed on alone.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACallAnUpdateAgreementHeldIsPassedOnBehindHowLongItHadWaited()
    {
        await using var rig = RelayRig.Start();
        var background = await AgreedAsync(rig);

        var call = RelayRig.CallFrame("1");
        await rig.SendAsync(call);
        await Assert.That((await background.NextAsync()).Method).IsEqualTo("browserai/withdraw");

        const string Roots = """{"jsonrpc":"2.0","method":"notifications/roots/list_changed"}""";
        await rig.SendAsync(Roots);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(TimeSpan.FromSeconds(2));
        await background.SendAsync("""{"jsonrpc":"2.0","method":"browserai/called-off"}""");

        await PassedOnAfterWaitingAsync(background, call, TimeSpan.FromSeconds(2));
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(Roots);
    }

    /// <summary>
    /// A call an update agreement holds is answered at the bound as not run, and is not
    /// passed on when the update is called off after that.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACallAnUpdateAgreementHoldsIsAnsweredAtTheBoundAsNotRun()
    {
        await using var rig = RelayRig.Start();
        var background = await AgreedAsync(rig);

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That((await background.NextAsync()).Method).IsEqualTo("browserai/withdraw");

        await rig.StepAsync(RelayConstants.AnswerWithin - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(OneTick);
        var answered = await OnlyAnswerAsync(rig, "1");

        await Assert.That(answered.IsToolError).IsTrue();
        await Assert.That(answered.ToolText).IsEqualTo(
            "BrowserAI was about to install an update when this call came, and whether that goes ahead was not decided in the 45 seconds the call was held, so 'browser_navigate' was NOT run: nothing reached a browser. "
            + "Call it again: BrowserAI holds that call for up to 45 seconds too, and passes it on as soon as its background process takes it.");
        Match(answered.ToolText, nameof(RelayErrors.UpdateBeingAgreed), RelayErrors.UpdateBeingAgreed("browser_navigate", RelayConstants.AnswerWithin));

        await background.SendAsync("""{"jsonrpc":"2.0","method":"browserai/called-off"}""");
        await Assert.That(string.Join(Environment.NewLine, await SaidButProbesAsync(background, "r1"))).IsEmpty();
    }

    /// <summary>
    /// A background that says nothing more once the relay has agreed to an update is probed
    /// from the first call the relay had to answer for it, and called hung in the end: the
    /// next call is told so at once and waits no 45 s.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABackgroundThatFallsSilentInAnUpdateAgreementIsCalledHungInTheEnd()
    {
        await using var rig = RelayRig.Start();
        _ = await AgreedAsync(rig);

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await rig.StepAsync(RelayConstants.AnswerWithin);
        _ = await OnlyAnswerAsync(rig, "1");

        await rig.StepAsync(RelayConstants.HangBound);
        await rig.SendAsync(RelayRig.CallFrame("2"));

        Match((await OnlyAnswerAsync(rig, "2")).ToolText, nameof(RelayErrors.Hung), RelayErrors.Hung("browser_navigate", wasPassedOn: false, RelayRig.Facts.LogPath));
    }

    /// <summary>
    /// A held call whose reason has not been found out the grace after its deadline is
    /// answered without it, as not run, and the reason that comes later changes nothing.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AHeldCallWhoseReasonIsNotThereInTimeIsAnsweredWithoutIt()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.NotRunning(TaskState.Disabled, FakeBackgroundFinder.TaskName, null);

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await rig.StepAsync(RelayConstants.HoldBound - OneTick);

        // The question asked at the deadline is not answered. The rig's own step waits for
        // the finder, so the arm moves the clock itself, each time behind a barrier.
        rig.Finder.HoldExplanations();
        rig.Clock.Advance(OneTick);
        await rig.Finder.ExplanationWaiting.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        rig.Clock.Advance(RelayConstants.AnswerGrace - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        rig.Clock.Advance(OneTick);
        var answered = await OnlyAnswerAsync(rig, "1");

        await Assert.That(answered.IsToolError).IsTrue();
        await Assert.That(answered.ToolText).IsEqualTo(
            "No background process of BrowserAI answered in the 50 seconds this call was held, and why is not known yet, so 'browser_navigate' was NOT run: nothing reached a browser. "
            + "Call it again: BrowserAI holds that call for up to 45 seconds too, and passes it on as soon as its background process takes it.");
        Match(answered.ToolText, nameof(RelayErrors.NoReasonYet), RelayErrors.NoReasonYet("browser_navigate", WithTheGrace));

        rig.Finder.ReleaseExplanations();
        await rig.SettledAsync();
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
    }

    /// <summary>
    /// A call whose background ended while it ran is answered with the general sentence when
    /// the reason has not been found out in time; the reason itself is the next call's.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnInterruptedCallWhoseReasonIsNotThereInTimeIsAnsweredWithoutIt()
    {
        var at = new DateTimeOffset(2026, 12, 28, 6, 0, 0, TimeSpan.Zero);
        const string Log = @"C:\Data\BrowserAI-relay-tests\logs\browserai-20261228.log";

        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

        var ran = TimeSpan.FromSeconds(44);
        await rig.StepAsync(ran);

        rig.Finder.Absence = new BackgroundAbsence.Crashed(at, 3, Log);
        rig.Finder.HoldExplanations();
        background.GoAway();
        await rig.Finder.ExplanationWaiting.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        rig.Clock.Advance(WithTheGrace - ran - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        rig.Clock.Advance(OneTick);
        var answered = await OnlyAnswerAsync(rig, "1");

        Match(answered.ToolText, nameof(RelayErrors.StoppedDuringTheCall), RelayErrors.StoppedDuringTheCall("browser_navigate"));
        await Assert.That(answered.ToolText).Contains("BrowserAI holds the next call for up to 45 seconds");

        rig.Finder.ReleaseExplanations();
        await rig.SettledAsync();
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.SendAsync(RelayRig.CallFrame("2"));
        Match((await rig.NextAsync()).ToolText, nameof(RelayErrors.Crashed), RelayErrors.Crashed(at, 3, Log));
    }

    /// <summary>
    /// A background process that has not opened its pipe is a person's to end only once it is
    /// as old as the hang bound; before that, and when its age is not known, the answer says
    /// that it is still starting and sends nobody anywhere.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AProcessWithNoPipeIsAPersonsToEndOnlyOnceItIsOldEnough()
    {
        // The call is answered one hold bound after the clock's start.
        var oldEnough = DateTimeOffset.UnixEpoch + RelayConstants.HoldBound - RelayConstants.HangBound;

        var old = await answeredAsync(new BackgroundAbsence.Starting(4321, oldEnough));

        await Assert.That(old).StartsWith(
            "BrowserAI's background process (pid 4321) has been running for more than 150 seconds and never opened its pipe in the 45 seconds this call was held, so 'browser_navigate' was NOT run: nothing reached a browser. ");
        await Assert.That(old).Contains("end that process (pid 4321) in Task Manager");
        Match(old, nameof(RelayErrors.NoPipe), RelayErrors.NoPipe("browser_navigate", 4321, RelayRig.Facts.LogPath, RelayConstants.HoldBound));

        foreach (var starting in new[] { new BackgroundAbsence.Starting(4321, oldEnough + OneTick), new BackgroundAbsence.Starting(4321) })
        {
            var young = await answeredAsync(starting);

            await Assert.That(young).IsEqualTo(
                "BrowserAI's background process (pid 4321) is still starting and did not open its pipe in the 45 seconds this call was held, so 'browser_navigate' was NOT run: nothing reached a browser. "
                + "Call it again: BrowserAI holds that call for up to 45 seconds too, and passes it on as soon as its background process takes it.");
            Match(young, nameof(RelayErrors.StillStarting), RelayErrors.StillStarting("browser_navigate", 4321, RelayConstants.HoldBound));
        }

        static async Task<string> answeredAsync(BackgroundAbsence absence)
        {
            await using var rig = RelayRig.Start();
            rig.Finder.Absence = absence;

            _ = await rig.InitializeAsync();
            _ = await rig.ListAsync();
            await rig.SettledAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));
            await Assert.That(await rig.BarrierAsync()).IsEmpty();
            await rig.StepAsync(RelayConstants.HoldBound);

            return (await OnlyAnswerAsync(rig, "1")).ToolText;
        }
    }

    /// <summary>
    /// The bound's timer that fires a little before its moment is armed again, and the call is
    /// answered when the moment comes.
    /// </summary>
    /// <remarks>Most real timers fire early by the clock the relay reads (<see cref="ManualClock.FireEarly"/>).</remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABoundWhoseTimerFiresEarlyIsArmedAgain()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

        await rig.StepAsync(RelayConstants.AnswerWithin - OneTick);
        rig.Clock.FireEarly(OneTick);
        await rig.SettledAsync();
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(OneTick);
        _ = await OnlyAnswerAsync(rig, "1");
    }

    /// <summary>
    /// A relay that a background refuses for its build has sent that background its greeting
    /// and nothing else: no call, no word about how long one waited, no handshake. What it
    /// held is answered with the background's own sentence, here as version 2.0.0 writes it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A relay and a background of two versions can meet</b> while an update is installed or
    /// taken back. Each version since 2.0.0 compares the two builds and serves only its own,
    /// so no message one of them does not know ever reaches it from the other.
    /// </para>
    /// <para>
    /// <b>Green from the start</b>, because this is what 2.0.0 does already. Planted red on
    /// 2026-12-28 against an engine that sent its held calls right behind the greeting: the
    /// background read one of them where the end of the pipe was due.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARelayRefusedForItsBuildHasSentNothingButItsGreeting()
    {
        // BackgroundServer.Judge and its answer at the tag v2.0.0, with the two builds of this meeting.
        const string Sentence = "This background is BrowserAI 2.0.0 and the client's BrowserAI is 9.9.9-relay-tests, and the two speak to each other only within one version.";

        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await rig.SendAsync(RelayRig.CallFrame("2"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(TimeSpan.FromSeconds(3));
        var background = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);

        var hello = await background.NextAsync();

        await Assert.That(hello.Method).IsEqualTo("browserai/hello");
        await Assert.That(Json.Text(hello.Params, "build")).IsEqualTo(RelayRig.Facts.Build);

        await background.SendAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = hello.IdText,
            ["error"] = new JsonObject { ["code"] = -32600, ["message"] = Sentence, ["data"] = new JsonObject { ["refusal"] = "build" } },
        }.ToJsonString());

        foreach (var id in new[] { "1", "2" })
        {
            var refused = await rig.NextAsync();

            await Assert.That(refused.IdText).IsEqualTo(id);
            await Assert.That(refused.IsToolError).IsTrue();
            await Assert.That(refused.ToolText).IsEqualTo(
                "'browser_navigate' was NOT run: nothing reached a browser. BrowserAI's background process refused this connection and said: " + Sentence);
        }

        // The end of the pipe is the next thing the background reads.
        await Assert.That(await background.ClosedAsync()).IsTrue();
    }

    /// <summary>The one frame the client has been sent, which must answer this call.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="id">The call's id.</param>
    /// <returns>The answer.</returns>
    private static async Task<WireFrame> OnlyAnswerAsync(RelayRig rig, string id)
    {
        var said = await rig.BarrierAsync();

        await Assert.That(said.Count).IsEqualTo(1).Because($"the client was sent {said.Count} frames where the answer to {id} was due. The engine held: {rig.EngineState()}");
        await Assert.That(said[0].IdText).IsEqualTo(id);
        return said[0];
    }

    /// <summary>The background's next frame that is neither a probe nor an activity report.</summary>
    /// <param name="background">The background.</param>
    /// <returns>The frame.</returns>
    private static async Task<WireFrame> NextAboutCallsAsync(FakeBackground background)
    {
        while (true)
        {
            var frame = await background.NextAsync();

            if (frame.Method is not ("ping" or "browserai/activity"))
            {
                return frame;
            }
        }
    }

    /// <summary>
    /// Asks the relay something as the background, and reads up to the answer, which can only
    /// come after everything the relay sent before it.
    /// </summary>
    /// <param name="background">The background.</param>
    /// <param name="id">The question's id.</param>
    /// <returns>Every frame before the answer but the probes and the activity reports.</returns>
    private static async Task<List<WireFrame>> SaidButProbesAsync(FakeBackground background, string id)
    {
        await background.SendAsync(Frames.ReadyToEnd(id));

        var said = new List<WireFrame>();

        while (true)
        {
            var frame = await NextAboutCallsAsync(background);

            if (frame.IdText == id && frame.Result is not null)
            {
                return said;
            }

            said.Add(frame);
        }
    }

    /// <summary>Reads the two frames a call that had waited is passed on as: how long it waited, and then the call.</summary>
    /// <param name="background">The background.</param>
    /// <param name="call">The call, as the client wrote it.</param>
    /// <param name="waited">How long it had waited.</param>
    /// <returns>The assertion task.</returns>
    private static async Task PassedOnAfterWaitingAsync(FakeBackground background, string call, TimeSpan waited)
    {
        var said = await background.NextAsync();
        var id = JsonNode.Parse(call)!["id"]!.ToJsonString();

        await Assert.That(said.Method).IsEqualTo("browserai/waited").Because(said.Text);
        await Assert.That(said.IdText).IsNull().Because(said.Text);
        await Assert.That(said.Params!.ToJsonString()).IsEqualTo($$"""{"requestId":{{id}},"milliseconds":{{(long)waited.TotalMilliseconds}}}""");
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(call);
    }

    /// <summary>Connects a rig whose relay has said yes to ending for an update.</summary>
    /// <param name="rig">The rig.</param>
    /// <returns>The background it said it to.</returns>
    private static async Task<FakeBackground> AgreedAsync(RelayRig rig)
    {
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.StepAsync(RelayConstants.IdleCountdown);
        await Assert.That((bool?)(await AskAsync(background, "agreed")).Result!["ready"]).IsTrue();
        return background;
    }
}
