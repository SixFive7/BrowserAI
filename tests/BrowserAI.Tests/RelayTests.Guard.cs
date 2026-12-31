// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Every call has an answer 45 s after it reached the relay, or 5 s later when the background is
/// alive: what the relay answers itself when the background does not, and what it tells the
/// background about a call that had waited.
/// </summary>
/// <remarks>
/// DeepSeek Harness gives up on a call after 60 s, and a call that is given up is lost with its
/// result. The background answers a slow call itself. These tests are about what happens when it
/// cannot, which no real background does on demand, so every background here is the suite's.
/// </remarks>
internal sealed partial class RelayTests
{
    private const string Wait = "browserai_wait_for_result";

    /// <summary>The moment a background that is alive has had its chance to answer first.</summary>
    private static readonly TimeSpan WithTheGrace = RelayConstants.AnswerWithin + RelayConstants.AnswerGrace;

    /// <summary>
    /// A call passed on to a background that says nothing any more is answered at the bound and not a
    /// tick before, with a sentence that says it may have run. Its late answer is dropped, nothing is
    /// cancelled, and a call its client cancelled is not answered.
    /// </summary>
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

        // Nothing but probes has reached the background: the call was not cancelled in it.
        await Assert.That(string.Join(Environment.NewLine, await SaidButProbesAsync(background, "r1"))).IsEmpty();

        // Its answer comes after all, and the client has had one.
        await background.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"late"}]}}""");
        _ = await SaidButProbesAsync(background, "r2");
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
    }

    /// <summary>
    /// A background that answers its probes gets the extra time to answer the call first, and only
    /// after that does the relay answer.
    /// </summary>
    /// <remarks>
    /// The background's answer has to win, because only the background can answer a slow call with the
    /// value its result is fetched by.
    /// </remarks>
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
        await Assert.That(answered.ToolText).Contains("in the 55 seconds since that call came in");
    }

    /// <summary>
    /// The time the PC slept is not time the background had: a call that ran when it fell asleep is the
    /// background's to answer after the wake, for as long as any other.
    /// </summary>
    /// <remarks>
    /// The call after the wake sets the guard's timer anew, which is what shows a relay that counts the
    /// sleep: it would answer the first call at once.
    /// </remarks>
    [Test]
    public async Task ACallThatRunsWhileThePcSleepsIsStillTheBackgroundsToAnswer()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

        await rig.StepAsync(TimeSpan.FromSeconds(1));
        rig.Clock.Sleep(TimeSpan.FromHours(8));

        await rig.SendAsync(RelayRig.CallFrame("2"));
        await Assert.That((await NextAboutCallsAsync(background)).IdText).IsEqualTo("2");
        await Assert.That(await rig.BarrierAsync()).IsEmpty().Because("the relay gave a call up for the hours the PC slept");

        await KeepAnsweringAsync(rig, background, RelayConstants.ProbeInterval * 4);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        const string StillRunning = """{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"still_running"}]}}""";
        await background.SendAsync(StillRunning);
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(StillRunning);
    }

    /// <summary>
    /// A background is silent when it has left two probes unanswered, counted from the last one it
    /// answered.
    /// </summary>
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
    /// A list and a reinstall name no session, so there is no session's record to send their reader to. A list is called
    /// again, and what a reinstall did shows in the next call that needs the browser.
    /// </summary>
    [Test]
    [Arguments(SessionToolSurface.List, "Nothing was stopped, and its answer will not reach you any more. It changes nothing: call it again.")]
    [Arguments(SessionToolSurface.ReinstallBrowser, "Nothing was stopped, and its answer will not reach you any more. The call had already been passed on, so it may have removed the browser and may still be downloading a new one. Go on with your work before you repeat it: a call that needs that browser waits for its download, or says what is wrong with it.")]
    public async Task AnUnansweredCallWithoutASessionSendsNobodyToASessionsRecord(string tool, string ending)
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("1", tool));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");
        await rig.StepAsync(RelayConstants.AnswerWithin);

        var said = (await OnlyAnswerAsync(rig, "1")).ToolText;

        await Assert.That(said).EndsWith(ending);
        await Assert.That(said).DoesNotContain(SessionToolSurface.CatchUp);
    }

    /// <summary>
    /// The bound counts from the call's arrival at the relay and not from when it was passed on, so a
    /// call that was held first has its answer no later than any other.
    /// </summary>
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
        await PassedOnAfterWaitingAsync(rig, background, call, held);

        // Silent for 15 s at 45 s, which is short of silence, so the extra time runs out first.
        await rig.StepAsync(WithTheGrace - held - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(OneTick);
        Match((await OnlyAnswerAsync(rig, "1")).ToolText, nameof(RelayErrors.Unanswered), RelayErrors.Unanswered("browser_navigate", WithTheGrace));
    }

    /// <summary>
    /// After the relay has answered a call itself, it goes on asking whether the background is alive
    /// until one probe has been answered, and then stops.
    /// </summary>
    /// <remarks>
    /// Without it, a background that fell silent under one call would never be called hung, because
    /// nothing is outstanding once that call has been answered.
    /// </remarks>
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
    /// A wait for a result that the relay answers itself is cancelled in the background, because nobody waits
    /// for that answer any more. No other call is cancelled, and the sentence says to call the wait again.
    /// </summary>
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
    /// A wait that the relay answers with the hang sentence is cancelled in the background as well,
    /// and the sentence says to call the wait again once the background answers.
    /// </summary>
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

        Match(answered.ToolText, nameof(RelayErrors.Hung), RelayErrors.Hung(Wait, wasPassedOn: true, RelayRig.LogPath));
        await Assert.That(answered.ToolText).Contains("Once it answers again, call browserai_wait_for_result again with the same 'call'.");
        await Assert.That(answered.ToolText).DoesNotContain("part of it may have happened");

        var said = await SaidButProbesAsync(background, "r1");

        await Assert.That(said.Count).IsEqualTo(1);
        await Assert.That(said[0].Method).IsEqualTo("notifications/cancelled");
        await Assert.That(said[0].Params!["requestId"]!.ToJsonString()).IsEqualTo("2");
    }

    /// <summary>
    /// The background keeps a result until the relay says that its client has it. So what comes for a wait that the
    /// relay has answered itself is dropped, whatever it says, and the client's next wait is the background's to
    /// answer: that one may stand for another call, or the result may be gone with its session by then.
    /// </summary>
    /// <param name="late">What comes for the first wait.</param>
    /// <param name="open">Whether the next wait is open by then, or still has to come.</param>
    [Test]
    [Arguments("result", true)]
    [Arguments("result", false)]
    [Arguments("refusal", true)]
    [Arguments("refusal", false)]
    [Arguments("still running", false)]
    [Arguments("none", false)]
    public async Task WhatComesForAWaitTheRelayAnsweredIsDroppedAndTheNextWaitIsTheBackgroundsToAnswer(string late, bool open)
    {
        const string Result = """{"content":[{"type":"text","text":"the page"}],"isError":false}""";

        var said = late switch
        {
            "result" => Result,
            "refusal" => BrowserProxy.TextResult("'browserai_wait_for_result' was NOT run: it takes no 'typo'.", isError: true).ToJsonString(),
            "still running" => BrowserProxy.TextResult(StillRunningText.Of("abc", "browser_navigate", RelayConstants.AnswerWithin, @"C:\s"), isError: false).ToJsonString(),
            _ => BrowserProxy.TextResult(SessionErrors.NoResultUnderThatCall(), isError: true).ToJsonString(),
        };

        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(WaitFrame("1", "abc"));
        await Assert.That((await NextAboutCallsAsync(background)).IdText).IsEqualTo("1");
        await rig.StepAsync(RelayConstants.AnswerWithin);
        Match((await OnlyAnswerAsync(rig, "1")).ToolText, nameof(RelayErrors.Unanswered), RelayErrors.Unanswered(Wait, RelayConstants.AnswerWithin));

        if (open)
        {
            await rig.SendAsync(WaitFrame("2", "abc"));
            await Assert.That(await rig.BarrierAsync()).IsEmpty();
        }

        await background.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":" + said + "}");
        _ = await SaidButProbesAsync(background, "r1");
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        if (!open)
        {
            await rig.SendAsync(WaitFrame("2", "abc"));
            await Assert.That((await NextAboutCallsAsync(background)).Text).IsEqualTo(WaitFrame("2", "abc"));
        }

        await background.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":" + Result + "}");
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo("{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":" + Result + "}");
    }

    /// <summary>
    /// The background announces an answer that carries a result it keeps, and the relay says whether its client got
    /// it: not when the relay had answered the call itself, and not when the client had cancelled it. The word goes
    /// out before anything the client sends after it has read the answer. The client hears of none of it.
    /// </summary>
    /// <param name="tool">A wait for the result, or a tool that was called again.</param>
    /// <param name="id">The call's id, as JSON.</param>
    /// <param name="before">What happens before the answer comes.</param>
    [Test]
    [Arguments(Wait, "7", "nothing")]
    [Arguments(Wait, "7", "the relay answers")]
    [Arguments(Wait, "7", "the client cancels")]
    [Arguments("browser_navigate", "\"seven\"", "nothing")]
    [Arguments("browser_navigate", "\"seven\"", "the relay answers")]
    [Arguments("browser_navigate", "\"seven\"", "the client cancels")]
    public async Task TheRelaySaysWhetherItsClientGotAResultThatTheBackgroundKeeps(string tool, string id, string before)
    {
        const string Result = """{"content":[{"type":"text","text":"the page"}],"isError":false}""";

        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame(id, tool));
        await Assert.That((await NextAboutCallsAsync(background)).Text).IsEqualTo(RelayRig.CallFrame(id, tool));

        if (before is "the relay answers")
        {
            await rig.StepAsync(RelayConstants.AnswerWithin);
            Match((await rig.BarrierAsync()).Single().ToolText, nameof(RelayErrors.Unanswered), RelayErrors.Unanswered(tool, RelayConstants.AnswerWithin));
        }
        else if (before is "the client cancels")
        {
            await rig.SendAsync(RelayRig.CancelFrame(id));
        }

        _ = await rig.BarrierAsync();
        _ = await SaidButProbesAsync(background, "r1");

        await background.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"browserai/kept-result\",\"params\":{\"requestId\":" + id + "}}");
        await background.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":" + Result + "}");

        if (before is "nothing")
        {
            await Assert.That((await rig.NextAsync()).Text).IsEqualTo("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":" + Result + "}");
            await rig.SendAsync(RelayRig.CallFrame("8"));
        }

        var said = await SaidButProbesAsync(background, "r2");

        await Assert.That(said.Count).IsGreaterThan(0).Because("the background never heard what became of the result");
        await Assert.That(said[0].Method).IsEqualTo(RelayProtocol.ResultReceived);
        await Assert.That(said[0].Params!["requestId"]!.ToJsonString()).IsEqualTo(id);
        await Assert.That((bool?)said[0].Params!["received"]).IsEqualTo(before is "nothing");
        await Assert.That(said.Count(static frame => frame.Method is RelayProtocol.ResultReceived)).IsEqualTo(1);
        await Assert.That((await rig.BarrierAsync()).Where(static frame => frame.Method is not null)).IsEmpty();
    }

    /// <summary>
    /// On a busy PC an app can send more while the relay still writes an answer to it. The relay says which calls it had
    /// read by then, because such a call goes to the background after the word that the app has the answer. An app that
    /// cancelled the answered call meanwhile drops the answer, so it does not have it.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task WhatWasReadWhileAnAnswerWasStillBeingWrittenIsSaidToHaveComeBeforeIt(bool cancelled)
    {
        const string Result = """{"jsonrpc":"2.0","id":7,"result":{"content":[{"type":"text","text":"a warning"}],"isError":true}}""";

        await using var rig = RelayRig.Start(gated: true);
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("7"));
        await Assert.That((await NextAboutCallsAsync(background)).Text).IsEqualTo(RelayRig.CallFrame("7"));
        _ = await rig.BarrierAsync();
        await rig.SettledAsync();

        rig.Gate!.Hold();

        try
        {
            await background.SendAsync("""{"jsonrpc":"2.0","method":"browserai/kept-result","params":{"requestId":7}}""");
            await background.SendAsync(Result);
            await rig.Gate.Waiting.WaitAsync(TestDefaults.InProcessHang);

            await rig.SendAsync(cancelled ? RelayRig.CancelFrame("7") : RelayRig.CallFrame("8"));
            await rig.QueuedAsync(1);
        }
        finally
        {
            rig.Gate.Open();
        }

        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(Result);

        var said = await NextAboutCallsAsync(background);

        await Assert.That(said.Method).IsEqualTo(RelayProtocol.ResultReceived);
        await Assert.That((bool?)said.Params!["received"]).IsEqualTo(!cancelled);

        var read = (long)said.Params!["read"]!;

        if (cancelled)
        {
            await Assert.That((await NextAboutCallsAsync(background)).Text).IsEqualTo(RelayRig.CancelFrame("7"));
        }
        else
        {
            var beside = await NextAboutCallsAsync(background);

            await Assert.That(beside.Text).IsEqualTo(RelayRig.CallFrame("8"));
            await Assert.That(beside.Number).IsEqualTo(read);
        }

        // The answer to a later call of the same id is the app's again, and a call that comes after it has a number beyond it.
        await rig.SendAsync(RelayRig.CallFrame("9"));

        var after = await NextAboutCallsAsync(background);

        await Assert.That(after.Text).IsEqualTo(RelayRig.CallFrame("9"));
        await Assert.That(after.Number).IsEqualTo(read + 1);
    }

    /// <summary>
    /// An app can send the same call again as soon as it has a warning, and on a busy PC the relay can read that call before
    /// it gets its next turn to say that the app has the warning. That call is a reply to it, and is not held back again.
    /// </summary>
    [Test]
    public async Task ACallThatComesAtOnceAfterAnAnswerIsSaidToHaveComeAfterIt()
    {
        const string Result = """{"jsonrpc":"2.0","id":7,"result":{"content":[{"type":"text","text":"a warning"}],"isError":true}}""";

        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = RelayRig.Start(gated: true);
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("7"));
        await Assert.That((await NextAboutCallsAsync(background)).Text).IsEqualTo(RelayRig.CallFrame("7"));
        _ = await rig.BarrierAsync();
        await rig.SettledAsync();

        rig.Gate!.AfterAWrite = written => written.Span[^1] is (byte)'\n' ? goOn.Task : Task.CompletedTask;

        try
        {
            await background.SendAsync("""{"jsonrpc":"2.0","method":"browserai/kept-result","params":{"requestId":7}}""");
            await background.SendAsync(Result);
            await Assert.That((await rig.NextAsync()).Text).IsEqualTo(Result);

            await rig.SendAsync(RelayRig.CallFrame("8"));
            await rig.QueuedAsync(1);
        }
        finally
        {
            goOn.SetResult();
        }

        var said = await NextAboutCallsAsync(background);

        await Assert.That(said.Method).IsEqualTo(RelayProtocol.ResultReceived);
        await Assert.That((bool?)said.Params!["received"]).IsTrue();

        var again = await NextAboutCallsAsync(background);

        await Assert.That(again.Text).IsEqualTo(RelayRig.CallFrame("8"));
        await Assert.That(again.Number!.Value).IsGreaterThan((long)said.Params!["read"]!);
    }

    /// <summary>
    /// The task that reads the client reads a message, notes a cancellation and counts it under one lock. The word about an
    /// answer takes the count under that lock, and looks at the cancellations after it. Otherwise a message that came before
    /// the answer could be passed on as one that came after it, and the client would be said to have an answer that it drops.
    /// </summary>
    /// <remarks>Read in the source: no test can stop the reader between two of its steps.</remarks>
    [Test]
    public async Task AMessageIsReadNotedAndCountedInOneStepAndACallsTimeStartsBeforeIt()
    {
        var reading = await stepsAsync("RelayEngine.cs", "private void OnRead(byte[] bytes)");
        var telling = await stepsAsync("RelayEngine.Background.cs", "private async Task OnBackgroundResponseAsync(");

        var counting = await stepsAsync("RelayEngine.Background.cs", "private long CountOfWhatHasCome()");

        await Assert.That(inOrder(reading, "= Now;", "lock (_reading)", "RelayFrame.Read(", "_cancelsWaiting.TryAdd(", "_lastRead++;", "\n        }\n", "Post(")).IsTrue().Because(reading);
        await Assert.That(inOrder(counting, "lock (_reading)", "return _lastRead;")).IsTrue().Because(counting);
        await Assert.That(inOrder(telling, "CountOfWhatHasCome()", "SayWhetherItWasReceived(id, isAwaited")).IsTrue().Because(telling);
        await Assert.That(await stepsAsync("RelayEngine.Background.cs", "private void SayWhetherItWasReceived(")).Contains("_cancelsWaiting.ContainsKey(id)");

        static async Task<string> stepsAsync(string file, string method)
        {
            var code = await RepositoryLayout.ReadCodeAsync(new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "Relay", file)));
            var from = code.IndexOf(method, StringComparison.Ordinal);

            await Assert.That(from).IsGreaterThan(-1).Because(method);
            return code[from..code.IndexOf("\n    }", from, StringComparison.Ordinal)];
        }

        static bool inOrder(string code, params string[] steps)
        {
            var places = steps.Select(step => code.IndexOf(step, StringComparison.Ordinal)).ToList();

            return places.TrueForAll(static place => place >= 0) && places.SequenceEqual(places.Order());
        }
    }

    /// <summary>
    /// What a relay still had to tell the background when its client went goes out before the pipe closes, or the
    /// background would keep a result that the client has. A background that reads nothing any more does not hold the
    /// relay for longer than <see cref="RelayConstants.LastWordsBound"/>.
    /// </summary>
    /// <param name="reads">Whether the background reads on.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARelayWhoseClientWentTellsTheBackgroundWhatItStillHadToSay(bool reads)
    {
        const string Result = """{"jsonrpc":"2.0","id":7,"result":{"content":[{"type":"text","text":"the page"}],"isError":false}}""";

        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("7", Wait));
        await Assert.That((await NextAboutCallsAsync(background)).Text).IsEqualTo(RelayRig.CallFrame("7", Wait));
        _ = await rig.BarrierAsync();
        _ = await SaidButProbesAsync(background, "r1");

        background.Gate.Hold();

        try
        {
            await background.SendAsync("""{"jsonrpc":"2.0","method":"browserai/kept-result","params":{"requestId":7}}""");
            await background.SendAsync(Result);
            await Assert.That((await rig.NextAsync()).Text).IsEqualTo(Result);
            await background.Gate.Waiting.WaitAsync(TestDefaults.InProcessHang);

            rig.EndTheClientsInput();

            await WaitUntilAsync(
                () => rig.Running.IsCompleted || rig.Clock.UntilTheNewestTimerFires() == RelayConstants.LastWordsBound,
                "the relay neither ended nor waited for what it still had to say");
            await Assert.That(rig.Running.IsCompleted).IsFalse().Because("the relay ended with a word that it had not written");

            if (reads)
            {
                background.Gate.Open();

                var said = await NextAboutCallsAsync(background);

                await Assert.That(said.Method).IsEqualTo(RelayProtocol.ResultReceived);
                await Assert.That((int?)said.Params!["requestId"]).IsEqualTo(7);
                await Assert.That((bool?)said.Params!["received"]).IsTrue();
            }
            else
            {
                rig.Clock.Advance(RelayConstants.LastWordsBound);
            }

            await Assert.That((await rig.EndedAsync()).Reason).IsEqualTo(RelayEnding.ClientWentAway);
        }
        finally
        {
            // A write that waits here goes on into a pipe that has closed, and ends.
            background.Gate.Open();
        }

        await Assert.That(await background.ClosedAsync()).IsTrue();
    }

    /// <summary>
    /// A call is passed on right behind a message that says when it reached the relay, because the background's
    /// 45 s count from there and only the relay knows when that was.
    /// </summary>
    [Test]
    public async Task ACallTheRelayHeldIsPassedOnBehindWhenItHadCome()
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

        await PassedOnAfterWaitingAsync(rig, background, first, TimeSpan.FromMilliseconds(1750));
        await PassedOnAfterWaitingAsync(rig, background, second, TimeSpan.FromMilliseconds(250));

        var third = RelayRig.CallFrame("3");
        await rig.SendAsync(third);
        await PassedOnAfterWaitingAsync(rig, background, third, TimeSpan.Zero);
    }

    /// <summary>
    /// A call an update agreement held is passed on right behind when it had come, and a
    /// notification held beside it is passed on alone.
    /// </summary>
    [Test]
    public async Task ACallAnUpdateAgreementHeldIsPassedOnBehindWhenItHadCome()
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

        await PassedOnAfterWaitingAsync(rig, background, call, TimeSpan.FromSeconds(2));
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(Roots);
    }

    /// <summary>
    /// A call an update agreement holds is answered at the bound as not run, and is not passed on when
    /// the update is called off after that.
    /// </summary>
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
    /// A background that falls silent once the relay has agreed to an update is probed from the first
    /// call the relay had to answer for it, and called hung in the end: the next call is told so at
    /// once.
    /// </summary>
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

        Match((await OnlyAnswerAsync(rig, "2")).ToolText, nameof(RelayErrors.Hung), RelayErrors.Hung("browser_navigate", wasPassedOn: false, RelayRig.LogPath));
    }

    /// <summary>
    /// A held call whose reason is still not known 5 s after its deadline is answered without it, as
    /// not run, and a reason that comes later changes nothing.
    /// </summary>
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

        // The question asked at the deadline is not answered. The rig's own step waits for the finder,
        // so the test moves the clock itself, each time behind a barrier.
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
            "No background process of BrowserAI answered in the 55 seconds this call was held, and why is not known yet, so 'browser_navigate' was NOT run: nothing reached a browser. "
            + "Call it again: BrowserAI holds that call for up to 45 seconds too, and passes it on as soon as its background process takes it.");
        Match(answered.ToolText, nameof(RelayErrors.NoReasonYet), RelayErrors.NoReasonYet("browser_navigate", WithTheGrace));

        rig.Finder.ReleaseExplanations();
        await rig.SettledAsync();
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
    }

    /// <summary>
    /// A call whose background ended while it ran is answered with the general sentence when the
    /// reason has not been found out in time. The next call gets the reason.
    /// </summary>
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
    /// Only a background process that has gone without its pipe for the hang bound is a person's to end. Before that the
    /// answer says that it is still starting. Without its age nobody knows whether its pipe is there, and nothing is said
    /// of either.
    /// </summary>
    [Test]
    public async Task AProcessWithNoPipeIsAPersonsToEndOnlyOnceItIsOldEnough()
    {
        // The call is answered one hold bound after the clock's start.
        var oldEnough = DateTimeOffset.UnixEpoch + RelayConstants.HoldBound - RelayConstants.HangBound;

        var old = await answeredAsync(new BackgroundAbsence.Starting(4321, oldEnough));

        await Assert.That(old).StartsWith(
            "BrowserAI's background process (pid 4321) has been running for more than 150 seconds and never opened its pipe in the 45 seconds this call was held, so 'browser_navigate' was NOT run: nothing reached a browser. ");
        await Assert.That(old).Contains("end that process (pid 4321) in Task Manager");
        Match(old, nameof(RelayErrors.NoPipe), RelayErrors.NoPipe("browser_navigate", 4321, RelayRig.LogPath, RelayConstants.HoldBound));

        var young = await answeredAsync(new BackgroundAbsence.Starting(4321, oldEnough + OneTick));

        await Assert.That(young).IsEqualTo(
            "BrowserAI's background process (pid 4321) is still starting and did not open its pipe in the 45 seconds this call was held, so 'browser_navigate' was NOT run: nothing reached a browser. "
            + "Call it again: BrowserAI holds that call for up to 45 seconds too, and passes it on as soon as its background process takes it.");
        Match(young, nameof(RelayErrors.StillStarting), RelayErrors.StillStarting("browser_navigate", 4321, RelayConstants.HoldBound));

        Match(
            await answeredAsync(new BackgroundAbsence.Starting(4321)),
            nameof(RelayErrors.NoReasonYet),
            RelayErrors.NoReasonYet("browser_navigate", RelayConstants.HoldBound));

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
    /// The bound's timer that fires a little before its moment is armed again, and the call is answered
    /// when the moment comes. Most real timers fire early by the clock the relay reads
    /// (<see cref="ManualClock.FireEarly"/>).
    /// </summary>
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
    /// A relay that a background refuses for its build has sent that background its greeting and
    /// nothing else. What it held is answered with the background's own sentence.
    /// </summary>
    /// <remarks>
    /// A relay and a background of two versions can meet while an update is installed or taken back.
    /// Every version from 2.0.0 on serves only its own build, so neither ever gets a message it does
    /// not know, as long as nothing is sent before the greeting is answered.
    /// </remarks>
    [Test]
    public async Task ARelayRefusedForItsBuildHasSentNothingButItsGreeting()
    {
        // How version 2.0.0 writes its refusal, with the two builds of this meeting.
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

    /// <summary>A client's wait for the result under a value. The id is JSON.</summary>
    private static string WaitFrame(string id, string value) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + Wait + "\",\"arguments\":{\"call\":\"" + value + "\"}}}";

    /// <summary>The one frame the client has been sent, which must answer this call.</summary>
    private static async Task<WireFrame> OnlyAnswerAsync(RelayRig rig, string id)
    {
        var said = await rig.BarrierAsync();

        await Assert.That(said.Count).IsEqualTo(1).Because($"the client was sent {said.Count} frames where the answer to {id} was due. The engine held: {rig.EngineState()}");
        await Assert.That(said[0].IdText).IsEqualTo(id);
        return said[0];
    }

    /// <summary>The background's next frame that is neither a probe nor an activity report.</summary>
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
    /// Asks the relay something as the background, and reads up to the answer, which can only come
    /// after everything the relay sent before it. Returns those frames without the probes and the
    /// activity reports.
    /// </summary>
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

    /// <summary>
    /// Reads a call as it is passed on, and checks the moment that the relay says it had come: so long ago, on the clock
    /// that every process of the PC reads. A report of activity may stand before it.
    /// </summary>
    private static async Task PassedOnAfterWaitingAsync(RelayRig rig, FakeBackground background, string call, TimeSpan waited)
    {
        var said = await NextAboutCallsAsync(background);

        await Assert.That(said.Text).IsEqualTo(call);
        await Assert.That(said.ArrivedAt).IsEqualTo((rig.Clock.AwakeTimestamp() - waited.Ticks) / TimeSpan.TicksPerMillisecond);
    }

    /// <summary>Connects a rig whose relay has said yes to ending for an update.</summary>
    private static async Task<FakeBackground> AgreedAsync(RelayRig rig)
    {
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await rig.StepAsync(RelayConstants.IdleCountdown);
        await Assert.That((bool?)(await AskAsync(background, "agreed")).Result!["ready"]).IsTrue();
        return background;
    }
}
