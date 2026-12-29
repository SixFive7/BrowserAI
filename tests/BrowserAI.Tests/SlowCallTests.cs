// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A call that takes longer than 45 seconds: what its caller is told, how its result is
/// fetched once, and what it holds while it runs. The background's half; the relay's is in
/// <see cref="RelayTests"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Decided 2026-12-28 by the maintainer, 250 and 269</b>, in his words verbatim on 269:
/// <i>"269 the result stay in mem for max 1 hour. And can only be fetched once. Once fetched
/// the mem is released. I see no reason why it should be able to fetch twice. Make sure the
/// number is long random and long enough to not be guessable by other chats to prevent
/// stealing data."</i>
/// </para>
/// <para>
/// <b>Every arm runs on a <see cref="ManualClock"/></b> that it moves to the moment it is
/// about, over the background's own pipe and a session whose browser server is a double that
/// holds the call until the arm lets it go, so no arm waits out the 45 seconds or the hour.
/// </para>
/// </remarks>
internal sealed partial class SlowCallTests
{
    private const string Navigate = "browser_navigate";

    private const string Snapshot = "browser_snapshot";

    /// <summary>The page every <see cref="Navigate"/> goes to that names no other.</summary>
    private const string Page = "data:text/html,<h1>ok</h1>";

    /// <summary>An answer with everything a rewrite would lose: an image, a member no contract knows, a number spelled its own way and a character outside ASCII.</summary>
    private const string RawAnswer =
        """{"content":[{"type":"text","text":"done \u00e9 é"},{"type":"image","data":"iVBORw0KGgo=","mimeType":"image/png","x-unknown":{"a":1.50}}],"isError":false,"_meta":{"k":1.0}}""";

    /// <summary>The result of a tool that failed, which is a result like any other.</summary>
    private const string RawFailure =
        """{"content":[{"type":"text","text":"### Error\nTimeoutError: page.goto: Timeout 60000ms exceeded."}],"isError":true}""";

    /// <summary>
    /// A call that is not done 45 seconds after it came answers <c>still_running</c> with the
    /// decided text, and not a moment sooner; its value is 32 hexadecimal characters; and the
    /// tool that takes that value answers the call's own result.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACallThatIsNotDoneAfterTheBoundSaysThatItIsStillRunningAndItsResultIsFetched()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "slow");

        await rig.SendSlowAsync(relay, "slow-1", directory, Navigate);

        // One tick short of the bound nothing has been said.
        rig.Clock.Advance(RelayConstants.AnswerWithin - TimeSpan.FromTicks(ManualClock.OneTick));
        await Assert.That(await FramesBeforeABarrierAsync(relay)).IsEmpty();

        rig.Clock.AdvanceTicks(ManualClock.OneTick);

        var (answer, _) = await relay.AnswerToAsync("slow-1");
        var value = ValueIn(answer);
        var session = JsonSerializer.Serialize(directory);

        await Assert.That(answer.IsToolError).IsFalse();
        await Assert.That(answer.Result!["content"]!.AsArray().Count).IsEqualTo(1);
        await Assert.That(Hexadecimal().IsMatch(value)).IsTrue().Because(value);
        await Assert.That(answer.ToolText).IsEqualTo(
            $$"""{"status":"still_running","call":"{{value}}","tool":"browser_navigate","runningSeconds":45,"session":{{session}},"advice":"Nothing went wrong: browser_navigate is still running. Call browserai_wait_for_result with this 'call' to get its result, which can be fetched once. It answers within 45 seconds too, so call it again while it says still_running. Do not call browser_navigate again."}""");

        // It is still running, so the wait says so too, 45 seconds after it came.
        await relay.SendAsync(WaitCall("wait-1", value));
        await rig.WaitIsArmedAsync();
        rig.Clock.Advance(RelayConstants.AnswerWithin);

        var (still, _) = await relay.AnswerToAsync("wait-1");

        await Assert.That(still.IsToolError).IsFalse();
        await Assert.That(ValueIn(still)).IsEqualTo(value);
        await Assert.That(still.ToolText).IsEqualTo(answer.ToolText.Replace("\"runningSeconds\":45", "\"runningSeconds\":90", StringComparison.Ordinal));

        // And once the work is done, the wait answers with the call's own result at once.
        await relay.SendAsync(WaitCall("wait-2", value));
        await rig.WaitIsArmedAsync();
        rig.Release(Navigate);

        var (result, _) = await relay.AnswerToAsync("wait-2");

        await Assert.That(result.Text).IsEqualTo(FrameOf("wait-2", RawAnswer));
    }

    /// <summary>
    /// What the wait hands over is byte for byte what the call itself would have answered:
    /// a result with an image, a tool's own error, and a browser server's JSON-RPC error.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheResultIsHandedOverUnchangedErrorsAndImagesIncluded()
    {
        await handedOver(new FakeToolBehaviour { RawResult = RawAnswer });
        await handedOver(new FakeToolBehaviour { RawResult = RawFailure });
        await handedOver(new FakeToolBehaviour { ErrorCode = -32001, ErrorMessage = "The browser server's own words.", RawErrorData = """{"x":1.50}""" });

        static async Task handedOver(FakeToolBehaviour behaviour)
        {
            await using var rig = await SlowRig.StartAsync(behaviour);
            using var relay = await rig.Background.ConnectARelayAsync();

            var directory = await rig.OpenAsync(relay, "unchanged");
            var value = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

            rig.Release(Navigate);

            var (fetched, _) = await FetchAsync(relay, "fetch", value);

            // The same call again, now answered at once, is what the first would have been. After
            // the fetch: before it, it would be given the first one's result.
            await relay.SendAsync(Call("quick", directory, Navigate));

            var (quick, _) = await relay.AnswerToAsync("quick");

            await Assert.That(fetched.Text).IsEqualTo(quick.Text.Replace("\"quick\"", "\"fetch\"", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// The same call sent again after its <c>still_running</c> runs nothing: it waits for the
    /// first one's result, says <c>still_running</c> with the same value when that takes too
    /// long, and gets the result with a sentence that says so. The value is gone then, and the
    /// same call sent once more is a new one.
    /// </summary>
    /// <remarks>
    /// <b>Point 3 of the contract with OutlookAI</b>, the maintainer's 267 of 2026-12-28. The
    /// repeat here has another <c>why</c> and its arguments in another order, because what the
    /// call asks for is compared and not how it is written.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheSameCallSentAgainWaitsForTheFirstAndRunsNothing()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "repeated");
        var value = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        await relay.SendAsync(Repeat("again-1", directory));
        await rig.WaitIsArmedAsync();
        rig.Clock.Advance(RelayConstants.AnswerWithin);

        var (still, _) = await relay.AnswerToAsync("again-1");

        await Assert.That(ValueIn(still)).IsEqualTo(value).Because("the repeat was given a value of its own");
        await Assert.That((int?)JsonNode.Parse(still.ToolText)!["runningSeconds"]).IsEqualTo(90);

        // A repeat of a repeat is still the first one's.
        await relay.SendAsync(Repeat("again-2", directory));
        await rig.WaitIsArmedAsync();
        rig.Release(Navigate);

        await Assert.That((await relay.AnswerToAsync("again-2")).Answer.Text).IsEqualTo(FrameOf("again-2", OfTheCallBefore(RawAnswer)));

        // One call reached the browser's server, and one row is in the session's record.
        await Assert.That(rig.Received(Navigate)).IsEqualTo(1);
        await Assert.That((await RecordedSession.LogOfAsync(directory)).Count(static row => row.Tool == Navigate)).IsEqualTo(1);

        // It was fetched by that, so there is nothing under the value any more.
        await rig.KeepsAsync(0, "the result is kept after a repeat had it");
        await Assert.That((await relay.RequestAsync("tools/call", Wait(value))).ToolText).IsEqualTo(SessionErrors.NoResultUnderThatCall());

        await relay.SendAsync(Repeat("anew", directory));

        await Assert.That((await relay.AnswerToAsync("anew")).Answer.Text).IsEqualTo(FrameOf("anew", RawAnswer));
        await Assert.That(rig.Received(Navigate)).IsEqualTo(2);
    }

    /// <summary>
    /// A call that ended and whose result nobody fetched gives that result to the same call sent
    /// again, as long as its caller made no other call since; a wait for some result is no other
    /// call, and another connection's call neither gets it nor stands in the way.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACallThatEndedGivesItsResultToTheSameCallUntilItsCallerMadeAnother()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();
        using var other = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "ended");
        var first = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        rig.Release(Navigate);
        await rig.IsReadyAsync(first);

        // Somebody else's equal call is a call of its own, which is refused because this caller
        // drives the session, and is not handed the result.
        await other.SendAsync(Call("theirs", directory, Navigate));

        var (theirs, _) = await other.AnswerToAsync("theirs");

        await Assert.That(theirs.IsToolError).IsTrue().Because(theirs.Text);
        await Assert.That(theirs.ToolText).StartsWith($"'{directory}' is open in BrowserAI and another conversation (");
        await Assert.That(rig.Received(Navigate)).IsEqualTo(1);

        await Assert.That((await relay.RequestAsync("tools/call", Wait(new string('0', 32)))).ToolText).IsEqualTo(SessionErrors.NoResultUnderThatCall());

        // It names the session, so the countdown starts again as with every call that does.
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        await relay.SendAsync(Repeat("again", directory));

        await Assert.That((await relay.AnswerToAsync("again")).Answer.Text).IsEqualTo(FrameOf("again", OfTheCallBefore(RawAnswer)));
        await Assert.That(rig.Received(Navigate)).IsEqualTo(1);
        await Assert.That(rig.Background.Host.Sessions.Find(directory)!.Idle!.ClosesAt).IsEqualTo(rig.Clock.GetUtcNow() + TimeSpan.FromMinutes(SessionTimes.HiddenIdleMinutes));

        // Another call in between can have changed what the same call would do now, so it runs.
        var second = await rig.GoSlowAsync(relay, "slow-2", directory, Snapshot);

        rig.Release(Snapshot);
        await rig.IsReadyAsync(second);
        await relay.SendAsync(Call("between", directory, Navigate));
        _ = await relay.AnswerToAsync("between");
        await relay.SendAsync(Call("runs", directory, Snapshot));

        await Assert.That((await relay.AnswerToAsync("runs")).Answer.Text).IsEqualTo(FrameOf("runs", RawAnswer));
        await Assert.That(rig.Received(Snapshot)).IsEqualTo(2);

        // And the first one's result is still under its value.
        await Assert.That((await FetchAsync(relay, "fetch", second)).Answer.Text).IsEqualTo(FrameOf("fetch", RawAnswer));
    }

    /// <summary>
    /// While the first still runs, another call in between does not make the same call a new
    /// one; and one whose arguments ask for something else is a call of its own.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WhileTheFirstRunsAnotherCallInBetweenChangesNothingAndOtherArgumentsAreAnotherCall()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "between");
        var value = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        await relay.SendAsync(Call("elsewhere", directory, Navigate, url: "data:text/html,<h1>other</h1>"));
        await BackgroundServerRig.WaitUntilAsync(() => rig.Received(Navigate) is 2, "a call for another page was taken for a repeat");

        await relay.SendAsync(Repeat("again", directory));
        await rig.WaitIsArmedAsync();
        rig.Release(Navigate);

        await Assert.That((await relay.AnswerToAsync("again")).Answer.Text).IsEqualTo(FrameOf("again", OfTheCallBefore(RawAnswer)));
        await Assert.That(rig.Received(Navigate)).IsEqualTo(2);
        await rig.KeepsAsync(0, $"the result under '{value}' was handed over and is kept all the same");
    }

    /// <summary>
    /// Two equal calls sent before either was answered both run, because both can be meant, and
    /// so do two of which the client cancelled the first; the next one after their
    /// <c>still_running</c> is a repeat of the newest.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TwoEqualCallsSentSideBySideBothRunAndACancelledOneIsJoinedByNone()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "side-by-side");

        await rig.SendSlowAsync(relay, "cancelled", directory, Navigate);
        await relay.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"cancelled","reason":"the suite"}}""");
        await SlowRig.SettledAsync(directory, Navigate, SessionStore.Failed);

        // Each reaches the browser's server, which is what makes it a run.
        await rig.SendSlowAsync(relay, "one", directory, Navigate);
        await rig.SendSlowAsync(relay, "two", directory, Navigate);
        await Assert.That(rig.Received(Navigate)).IsEqualTo(3);

        rig.Clock.Advance(RelayConstants.AnswerWithin);

        var one = ValueIn((await relay.AnswerToAsync("one")).Answer);
        var two = ValueIn((await relay.AnswerToAsync("two")).Answer);

        await Assert.That(one).IsNotEqualTo(two);

        await relay.SendAsync(Repeat("again", directory));
        await rig.WaitIsArmedAsync();
        rig.Release(Navigate);

        await Assert.That((await relay.AnswerToAsync("again")).Answer.Text).IsEqualTo(FrameOf("again", OfTheCallBefore(RawAnswer)));
        await Assert.That(rig.Received(Navigate)).IsEqualTo(3);
        await rig.KeepsAsync(1, "the newest one's result was handed over, and the first one's alone should be left");
        await Assert.That((await relay.RequestAsync("tools/call", Wait(two))).ToolText).IsEqualTo(SessionErrors.NoResultUnderThatCall());
        await rig.IsReadyAsync(one);
    }

    /// <summary>
    /// A failure is handed to a repeat as it came with the same sentence: behind a tool's own
    /// error as a block, and behind a browser server's JSON-RPC error in its message, which has
    /// no blocks.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARepeatIsToldOfAFailureInTheSameWay()
    {
        await Assert.That(await toldAsync(new FakeToolBehaviour { RawResult = RawFailure })).IsEqualTo(FrameOf("again", OfTheCallBefore(RawFailure)));

        var error = JsonNode.Parse(await toldAsync(new FakeToolBehaviour { ErrorCode = -32001, ErrorMessage = "The browser server's own words.", RawErrorData = """{"x":1.50}""" }))!["error"]!;

        await Assert.That((int?)error["code"]).IsEqualTo(-32001);
        await Assert.That((string?)error["message"]).EndsWith($"The browser server's own words. {CallAnswer.OfTheCallBefore}");
        await Assert.That((double?)error["data"]!["x"]).IsEqualTo(1.5);

        static async Task<string> toldAsync(FakeToolBehaviour behaviour)
        {
            await using var rig = await SlowRig.StartAsync(behaviour);
            using var relay = await rig.Background.ConnectARelayAsync();

            var directory = await rig.OpenAsync(relay, "failed");
            var value = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

            rig.Release(Navigate);
            await rig.IsReadyAsync(value);
            await relay.SendAsync(Repeat("again", directory));

            var (answer, _) = await relay.AnswerToAsync("again");

            await Assert.That(rig.Received(Navigate)).IsEqualTo(1);
            return answer.Text;
        }
    }

    /// <summary>
    /// A repeat that waits in a session somebody destroys hears that its call did not get
    /// through, and nothing runs twice; and one the client cancels has taken nothing.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARepeatIsLeftWithNothingOfACallThatWasForgottenAndTakesNothingWhenItIsCancelled()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var stays = await rig.OpenAsync(relay, "stays");
        var value = await rig.GoSlowAsync(relay, "slow-1", stays, Snapshot);

        await relay.SendAsync(Call("cancelled", stays, Snapshot));
        await rig.WaitIsArmedAsync();
        await relay.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"cancelled","reason":"the suite"}}""");
        await BackgroundServerRig.WaitUntilAsync(() => rig.Slow.Waiting is 0, "a cancelled repeat still waits");
        rig.Release(Snapshot);
        await rig.IsReadyAsync(value);
        await Assert.That((await FetchAsync(relay, "fetch", value)).Answer.Text).IsEqualTo(FrameOf("fetch", RawAnswer));

        var directory = await rig.OpenAsync(relay, "destroyed");

        _ = await rig.GoSlowAsync(relay, "slow-2", directory, Navigate);
        await relay.SendAsync(Repeat("again", directory));
        await rig.WaitIsArmedAsync();

        await relay.SendAsync(Request("destroy", new JsonObject
        {
            ["name"] = SessionToolSurface.Destroy,
            ["arguments"] = new JsonObject { ["directory"] = directory, ["why"] = "the suite deleting a session a repeat waits in" },
        }));

        var (told, before) = await relay.AnswerToAsync("again");
        var gone = before.SingleOrDefault(static frame => frame.IdText is "destroy") ?? (await relay.AnswerToAsync("destroy")).Answer;

        await Assert.That(gone.IsToolError).IsFalse().Because(gone.ToolText);

        // The destroy ends the browser server, and with it the first call, before it forgets that
        // call. So the repeat hears how the first one ended; and where the forgetting came first,
        // what any call is told on a session that is gone. Both name the session.
        var said = told.Error is { } error ? (string?)error["message"] : told.IsToolError ? told.ToolText : null;

        await Assert.That(said).IsNotNull().Because(told.Text);
        await Assert.That(said!).Contains(directory);
        await Assert.That(rig.Received(Navigate)).IsEqualTo(1);
        await rig.KeepsAsync(0, "the destroyed session's result is kept");
    }

    /// <summary>A result is fetched once: the second time there is nothing under the value, and the answer says so.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AResultIsFetchedOnceAndIsGoneFromMemoryThen()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "once");
        var value = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        await Assert.That(rig.Slow.Count).IsEqualTo(1);
        rig.Release(Navigate);

        var first = await relay.RequestAsync("tools/call", Wait(value));
        await Assert.That(first.Result!.ToJsonString()).IsEqualTo(JsonNode.Parse(RawAnswer)!.ToJsonString());
        await rig.KeepsAsync(0, "the result is kept after it was handed over");

        var second = await relay.RequestAsync("tools/call", Wait(value));
        await Assert.That(second.IsToolError).IsTrue();
        await Assert.That(second.ToolText).IsEqualTo(SessionErrors.NoResultUnderThatCall());
    }

    /// <summary>
    /// A wait its client cancelled has fetched nothing, and neither has one whose client
    /// went: the result is still there for the next.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACancelledWaitHasFetchedNothing()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();
        using var leaving = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "cancelled");
        var value = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        await relay.SendAsync(WaitCall("cancelled", value));
        await rig.WaitIsArmedAsync();
        await leaving.SendAsync(WaitCall("left", value));
        await rig.WaitIsArmedAsync(2);

        await relay.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"cancelled","reason":"the suite"}}""");
        leaving.Dispose();
        await BackgroundServerRig.WaitUntilAsync(() => rig.Background.Roster.Count is 1, "the client that left is still on the roster");

        // The cancelled request has been let go of by the time the barrier is answered.
        await Assert.That(await FramesBeforeABarrierAsync(relay)).IsEmpty();
        await BackgroundServerRig.WaitUntilAsync(() => rig.Slow.Waiting is 0, "a cancelled wait still waits");

        rig.Release(Navigate);
        await rig.IsReadyAsync(value);
        await Assert.That(rig.Slow.Count).IsEqualTo(1);

        var (fetched, before) = await FetchAsync(relay, "fetch", value);

        await Assert.That(before).IsEmpty().Because("the cancelled wait was answered all the same");
        await Assert.That(fetched.Text).IsEqualTo(FrameOf("fetch", RawAnswer));
    }

    /// <summary>
    /// Two requests that wait for the same call when it is done both get its result, whatever
    /// connection each came through, and the next finds nothing.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TwoWaitsForTheSameCallAtTheSameMomentBothGetTheResult()
    {
        await using var rig = await SlowRig.StartAsync();
        using var one = await rig.Background.ConnectARelayAsync();
        using var other = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(one, "two-waiting");
        var value = await rig.GoSlowAsync(one, "slow-1", directory, Navigate);

        await one.SendAsync(WaitCall("wait-one", value));
        await rig.WaitIsArmedAsync();
        await other.SendAsync(WaitCall("wait-other", value));
        await rig.WaitIsArmedAsync(2);

        rig.Release(Navigate);

        await Assert.That((await one.AnswerToAsync("wait-one")).Answer.Text).IsEqualTo(FrameOf("wait-one", RawAnswer));
        await Assert.That((await other.AnswerToAsync("wait-other")).Answer.Text).IsEqualTo(FrameOf("wait-other", RawAnswer));

        await rig.KeepsAsync(0, "the result is kept after both had it");
        await Assert.That((await one.RequestAsync("tools/call", Wait(value))).ToolText).IsEqualTo(SessionErrors.NoResultUnderThatCall());
    }

    /// <summary>
    /// A value nobody was given is an error that says what may have become of a result and
    /// repeats nothing of the value; one that is no string, none at all, and an argument the
    /// tool does not have are refused as with every other tool.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AValueThatStandsForNothingIsAnErrorThatDoesNotRepeatIt()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        const string Unknown = "0123456789abcdef0123456789abcdef";

        var unknown = await relay.RequestAsync("tools/call", Wait(Unknown));

        await Assert.That(unknown.IsToolError).IsTrue();
        await Assert.That(unknown.ToolText).IsEqualTo(
            "There is no result under that 'call'. A result can be fetched once, within an hour after it is ready, and BrowserAI forgets all of them when it closes. browserai_catch_up shows which calls were made in a session and how each of them ended.");

        var number = await relay.RequestAsync("tools/call", new JsonObject { ["name"] = SessionToolSurface.WaitForResult, ["arguments"] = new JsonObject { ["call"] = 5 } });

        await Assert.That(number.IsToolError).IsTrue();
        await Assert.That(number.ToolText).IsEqualTo("'call' must be a string, and it arrived as the number 5. Nothing was done.");

        var none = await relay.RequestAsync("tools/call", new JsonObject { ["name"] = SessionToolSurface.WaitForResult, ["arguments"] = new JsonObject() });

        await Assert.That(none.IsToolError).IsTrue();
        await Assert.That(none.ToolText).Contains("'call' is required");

        var more = await relay.RequestAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.WaitForResult,
            ["arguments"] = new JsonObject { ["call"] = Unknown, ["why"] = "the tool asks for no why" },
        });

        await Assert.That(more.IsToolError).IsTrue();
        await Assert.That(more.ToolText).Contains("why");
        await Assert.That(more.ToolText).DoesNotContain(Unknown);
    }

    /// <summary>
    /// A result nobody fetches is released one hour after it was ready, by a timer and not by
    /// the next call, and until then it is there.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AResultNobodyFetchesIsReleasedAnHourAfterItIsReadyByATimer()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "an-hour");
        var kept = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);
        var lost = await rig.GoSlowAsync(relay, "slow-2", directory, Snapshot);

        // Two hours of work are no part of the hour: it starts when the result is there.
        rig.Clock.Advance(SessionTimes.ResultKeptFor * 2);
        rig.Release(Navigate);
        rig.Release(Snapshot);
        await rig.IsReadyAsync(kept);
        await rig.IsReadyAsync(lost);

        rig.Clock.Advance(SessionTimes.ResultKeptFor - TimeSpan.FromTicks(ManualClock.OneTick));

        var (fetched, _) = await FetchAsync(relay, "fetch", kept);

        await Assert.That(fetched.Text).IsEqualTo(FrameOf("fetch", RawAnswer));
        await rig.KeepsAsync(1, "one of two results was fetched, and not one is left");

        // No call is made: the clock alone releases it.
        rig.Clock.AdvanceTicks(ManualClock.OneTick);
        await Assert.That(rig.Slow.Count).IsEqualTo(0);
        await Assert.That((await relay.RequestAsync("tools/call", Wait(lost))).ToolText).IsEqualTo(SessionErrors.NoResultUnderThatCall());
    }

    /// <summary>
    /// A session that is destroyed takes its results with it, one that is ready and one of a
    /// call that was still running; another session's result stays, and so does the answer of
    /// the destroy itself.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADestroyedSessionTakesItsResultsWithItAndNoOther()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var destroyed = await rig.OpenAsync(relay, "destroyed");
        var stays = await rig.OpenAsync(relay, "stays");
        var ready = await rig.GoSlowAsync(relay, "slow-1", destroyed, Navigate);
        var other = await rig.GoSlowAsync(relay, "slow-2", stays, Navigate);

        rig.Release(Navigate);
        await rig.IsReadyAsync(ready);
        await rig.IsReadyAsync(other);

        var running = await rig.GoSlowAsync(relay, "slow-3", destroyed, Snapshot);
        var gone = await relay.RequestAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Destroy,
            ["arguments"] = new JsonObject { ["directory"] = destroyed, ["why"] = "the suite deleting a session with results" },
        });

        await Assert.That(gone.IsToolError).IsFalse().Because(gone.ToolText);
        await rig.KeepsAsync(1, "the destroyed session's results are kept");

        await Assert.That((await relay.RequestAsync("tools/call", Wait(ready))).ToolText).IsEqualTo(SessionErrors.NoResultUnderThatCall());
        await Assert.That((await relay.RequestAsync("tools/call", Wait(running))).ToolText).IsEqualTo(SessionErrors.NoResultUnderThatCall());

        var (fetched, _) = await FetchAsync(relay, "fetch", other);

        await Assert.That(fetched.Text).IsEqualTo(FrameOf("fetch", RawAnswer));
    }

    /// <summary>
    /// An <c>init</c> that takes longer than the bound, made by a client that then goes: its
    /// session is let go once it is open, because nobody drives it, and its answer is there
    /// for whoever has the value.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASessionOpenedAfterItsClientWentIsLetGoAndItsAnswerIsKept()
    {
        await using var rig = await SlowRig.StartAsync();
        using var next = await rig.Background.ConnectARelayAsync();
        using var leaving = await rig.Background.ConnectARelayAsync();

        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        rig.Sessions.HoldEveryChildUntil = opening.Task;

        var directory = SessionPath.For(Path.Combine(rig.Sessions.Root, "opened-for-nobody")).FullPath;
        var armed = rig.Clock.TimersCreated;

        await leaving.SendAsync(Request("init", Init(directory, headed: false)));
        await BackgroundServerRig.WaitUntilAsync(() => rig.Clock.TimersCreated > armed, "the init's bound was never armed");

        // The bound runs before the work begins, and the answer names the folder only once it has.
        await BackgroundServerRig.WaitUntilAsync(() => Directory.Exists(directory), "the init never began");
        rig.Clock.Advance(RelayConstants.AnswerWithin);

        var (slow, _) = await leaving.AnswerToAsync("init");
        var value = ValueIn(slow);

        // An init names its session as well, with the folder it was given.
        await Assert.That((string?)JsonNode.Parse(slow.ToolText)!["session"]).IsEqualTo(directory);

        leaving.Dispose();
        await BackgroundServerRig.WaitUntilAsync(() => rig.Background.Roster.Count is 1, "a client that went is still on the roster");
        opening.SetResult();

        var opened = await next.RequestAsync("tools/call", Wait(value));

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);
        await Assert.That(opened.ToolText).Contains(directory);
        await BackgroundServerRig.WaitUntilAsync(() => rig.Background.Host.Sessions.HeldCount is 0, "a session opened for a client that had gone is held for nobody");
    }

    /// <summary>
    /// The result of a call whose client has gone is fetched by another, the work having gone
    /// on without it.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheResultOfACallWhoseClientWentIsFetchedByAnother()
    {
        await using var rig = await SlowRig.StartAsync();
        using var next = await rig.Background.ConnectARelayAsync();
        using var leaving = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(leaving, "went");
        var value = await rig.GoSlowAsync(leaving, "slow-1", directory, Navigate);

        leaving.Dispose();
        await BackgroundServerRig.WaitUntilAsync(() => rig.Background.Roster.Count is 1, "a client that went is still on the roster");

        await next.SendAsync(WaitCall("fetch", value));
        await rig.WaitIsArmedAsync();
        rig.Release(Navigate);

        await Assert.That((await next.AnswerToAsync("fetch")).Answer.Text).IsEqualTo(FrameOf("fetch", RawAnswer));

        // And its row in the session's record says how it ended, as every call's does.
        await SlowRig.SettledAsync(directory, Navigate, SessionStore.Successful);
    }

    /// <summary>
    /// The value stands in the answer to its caller and nowhere else: in no line of the log,
    /// in nothing on the session's disk, not in what <c>browserai_catch_up</c> reads back and
    /// not in an error. The wait is no row in the record, and the call's own row stays open
    /// until its work is done.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheValueIsInNoLogAndNoRecordAndTheWaitIsNoRow()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "secret");
        var value = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        await relay.SendAsync(WaitCall("wait-1", value));
        await rig.WaitIsArmedAsync();
        rig.Clock.Advance(RelayConstants.AnswerWithin);
        await Assert.That(ValueIn((await relay.AnswerToAsync("wait-1")).Answer)).IsEqualTo(value);

        await Assert.That((await RecordedSession.LogOfAsync(directory)).Single(row => row.Tool == Navigate).Outcome).IsEqualTo(SessionStore.InFlight);

        rig.Release(Navigate);
        await SlowRig.SettledAsync(directory, Navigate, SessionStore.Successful);
        _ = await FetchAsync(relay, "fetch", value);

        var again = await relay.RequestAsync("tools/call", Wait(value));
        var catchUp = await relay.RequestAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.CatchUp,
            ["arguments"] = new JsonObject { ["session"] = directory, ["why"] = "the suite reading what was recorded" },
        });

        await Assert.That(again.ToolText).DoesNotContain(value);
        await Assert.That(catchUp.ToolText).Contains(Navigate);
        await Assert.That(catchUp.ToolText).DoesNotContain(value);
        await Assert.That(catchUp.ToolText).DoesNotContain(SessionToolSurface.WaitForResult);
        await Assert.That((await RecordedSession.LogOfAsync(directory)).Select(row => row.Tool)).DoesNotContain(SessionToolSurface.WaitForResult);

        // ⚠️ The SDK's own trace lines carry whole messages, and the product runs at a level
        // that writes none of them; what is held here is every line of BrowserAI's own.
        var lines = rig.Background.Logs.Records
            .Where(record => record.Category.StartsWith("BrowserAI", StringComparison.Ordinal))
            .Select(record => $"{record.Message} {record.Exception}")
            .ToArray();

        await Assert.That(lines.Length).IsGreaterThan(0);
        await Assert.That(lines.Where(line => line.Contains(value, StringComparison.Ordinal))).IsEmpty();

        // The control for the search below: the tool's name is on the disk where the value is not.
        await relay.RequestAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Close,
            ["arguments"] = new JsonObject { ["session"] = directory, ["why"] = "the suite reading the files" },
        });

        await Assert.That(await FilesContainAsync(directory, Navigate)).IsTrue();
        await Assert.That(await FilesContainAsync(directory, value)).IsFalse();
    }

    /// <summary>
    /// The 45 seconds count from the moment the request reached the relay: what the relay says
    /// it had held a call for comes off them, for that call alone; and a message of BrowserAI's
    /// own that this build does not know is dropped, with the next call counted from its own
    /// arrival.
    /// </summary>
    /// <remarks>
    /// The second half is what a background would meet from a relay of a later build, and it
    /// never does: a relay of any other build is refused at its greeting, which
    /// <see cref="BackgroundServerTests.EachRefusalCarriesItsSentenceAndItsKindAndNoRefusedRelayIsAdmitted"/>
    /// holds.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheTimeACallHadWaitedInTheRelayComesOffItsBoundAndAnUnknownMessageIsDropped()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "waited");

        await relay.SendAsync("""{"jsonrpc":"2.0","method":"browserai/waited","params":{"requestId":"held","milliseconds":30000}}""");
        await rig.SendSlowAsync(relay, "held", directory, Navigate);

        // Another call beside it, which the relay did not hold, behind a message no build has.
        await relay.SendAsync("""{"jsonrpc":"2.0","method":"browserai/of-another-build","params":{"requestId":"passed-on","milliseconds":30000}}""");
        await rig.SendSlowAsync(relay, "passed-on", directory, Snapshot);

        rig.Clock.Advance(TimeSpan.FromSeconds(15));

        var (held, _) = await relay.AnswerToAsync("held");

        await Assert.That((int?)JsonNode.Parse(held.ToolText)!["runningSeconds"]).IsEqualTo(45);
        await Assert.That(await FramesBeforeABarrierAsync(relay)).IsEmpty().Because("the call the relay did not hold was answered on the other's time");

        rig.Clock.Advance(TimeSpan.FromSeconds(30));

        await Assert.That((int?)JsonNode.Parse((await relay.AnswerToAsync("passed-on")).Answer.ToolText)!["runningSeconds"]).IsEqualTo(45);
    }

    /// <summary>
    /// A call that names no session says none, and one the client cancels before the bound is
    /// cancelled in the browser's server, as always, and is never answered; a cancel that
    /// comes after <c>still_running</c> reaches nothing, because that request has its answer.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACancelBeforeTheBoundEndsTheCallAndOneAfterItReachesNothing()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "cancels");
        var child = rig.Sessions.SessionChildren.Single();

        await rig.SendSlowAsync(relay, "before", directory, Snapshot);
        await relay.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"before","reason":"the suite"}}""");
        await BackgroundServerRig.WaitUntilAsync(() => Cancels(child) is 1, "a cancel before the bound never reached the browser's server");
        await SlowRig.SettledAsync(directory, Snapshot, SessionStore.Failed);

        rig.Clock.Advance(RelayConstants.AnswerWithin * 2);
        await Assert.That(await FramesBeforeABarrierAsync(relay)).IsEmpty().Because("a call the client cancelled was answered");
        await Assert.That(rig.Slow.Count).IsEqualTo(0);

        var value = await rig.GoSlowAsync(relay, "after", directory, Navigate);

        await relay.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"after","reason":"the suite"}}""");
        _ = await FramesBeforeABarrierAsync(relay);

        rig.Release(Navigate);

        var (fetched, _) = await FetchAsync(relay, "fetch", value);

        await Assert.That(fetched.Text).IsEqualTo(FrameOf("fetch", RawAnswer));
        await Assert.That(Cancels(child)).IsEqualTo(1);
    }

    /// <summary>
    /// 255 b: <c>still_running</c> does not carry the reminder of a visible window, because
    /// going back to no window would end the call; the result carries it when it is handed
    /// over, exactly as the call's own answer would have, if the window is up at that moment.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheReminderOfAVisibleWindowStandsBehindTheResultAndNotBehindStillRunning()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "visible", headed: true);
        var said = await rig.AnsweredSlowAsync(relay, "slow-1", directory, Navigate);
        var afterwards = await rig.GoSlowAsync(relay, "slow-2", directory, Snapshot);

        // The browser is up, and so the window; the answer is one block and says nothing of it.
        await Assert.That(said.Result!["content"]!.AsArray().Count).IsEqualTo(1);
        await Assert.That(said.Text).DoesNotContain(VisibleWindowReminder.Text);

        var value = ValueIn(said);

        rig.Release(Navigate);
        await rig.IsReadyAsync(value);

        var (fetched, _) = await FetchAsync(relay, "fetch", value);
        var with = Encoding.UTF8.GetString(VisibleWindowReminder.After(Encoding.UTF8.GetBytes(RawAnswer))!);

        await Assert.That(fetched.Text).IsEqualTo(FrameOf("fetch", with));

        // The window goes before the second is fetched, so nothing is said of it.
        rig.Release(Snapshot);
        await rig.IsReadyAsync(afterwards);
        rig.Sessions.SessionChildren.Single().CloseTheWindow();

        await Assert.That((await FetchAsync(relay, "fetch-2", afterwards)).Answer.Text).IsEqualTo(FrameOf("fetch-2", RawAnswer));
    }

    /// <summary>
    /// A slow call holds its session's countdown and its relay's place in an update for as
    /// long as it runs and the client that made it is there, and the update hears when it ends.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASlowCallHoldsTheCountdownAndAnUpdateWhileItsClientIsThere()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "held");
        _ = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        await Assert.That(rig.Background.OnlyRelay().CallInFlight).IsTrue().Because("still_running was counted as the end of the call");

        // The relay no longer holds a call, so its own yes says that it could end.
        var asked = rig.Background.Roster.AskReadyToEndAsync(rig.Background.OnlyRelay().Id, "9.9.10", CancellationToken.None);
        var question = await relay.NextAsync();

        await Assert.That(question.Method).IsEqualTo(RelayProtocol.ReadyToEnd);
        await relay.SendAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = question.IdText,
            ["result"] = new JsonObject { ["ready"] = true, ["idleAt"] = RelayWire.Instant(DateTimeOffset.UnixEpoch), ["callInFlight"] = false },
        }.ToJsonString());
        await Assert.That((await asked).CallInFlight).IsTrue().Because("a relay whose client's call still runs was let go for an update");

        // Three hours, asked after by nobody: the client that made it is still there.
        rig.Clock.Advance(SessionTimes.ResultKeptFor * 3);

        var session = rig.Background.Host.Sessions.Find(directory)!;

        await Assert.That(session.Closed).IsNull();
        await Assert.That(session.Idle!.ClosesAt).IsNull().Because("the countdown runs under a call");

        var told = rig.Background.Changes;

        rig.Release(Navigate);
        await BackgroundServerRig.WaitUntilAsync(() => !rig.Background.OnlyRelay().CallInFlight, "the call is done and is still counted");
        await Assert.That(rig.Background.Changes).IsGreaterThan(told).Because("nothing told the update that the call had ended");
        await BackgroundServerRig.WaitUntilAsync(() => session.Idle!.ClosesAt is not null, "the call is done and the countdown does not run");
    }

    /// <summary>
    /// A slow call whose client went holds the countdown for one hour after somebody last
    /// asked for it, and no longer: then the session's own countdown runs out, the browser is
    /// closed, which ends the call, and the session is let go.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASlowCallWhoseClientWentIsHeldForAnHourAfterItWasLastAskedForAndNoLonger()
    {
        await using var rig = await SlowRig.StartAsync();
        using var next = await rig.Background.ConnectARelayAsync();
        using var leaving = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(leaving, "wanted");
        var value = await rig.GoSlowAsync(leaving, "slow-1", directory, Navigate);
        var session = rig.Background.Host.Sessions.Find(directory)!;

        leaving.Dispose();
        await BackgroundServerRig.WaitUntilAsync(() => session.IsDetached, "the session still counts as driven by a client that went");
        await Assert.That(session.Idle!.ClosesAt).IsNotNull().Because("nobody is there and nobody asked, and the call holds the countdown");

        // Somebody asks, and that holds it again.
        await next.SendAsync(WaitCall("wait-1", value));
        await rig.WaitIsArmedAsync();
        await Assert.That(session.Idle!.ClosesAt).IsNull().Because("somebody asked for the result and the countdown still runs");
        rig.Clock.Advance(RelayConstants.AnswerWithin);
        await Assert.That(ValueIn((await next.AnswerToAsync("wait-1")).Answer)).IsEqualTo(value);

        rig.Clock.Advance(SessionTimes.ResultKeptFor - RelayConstants.AnswerWithin - TimeSpan.FromTicks(ManualClock.OneTick));
        await Assert.That(session.Closed).IsNull().Because("a call that was still wanted was cut off");
        await Assert.That(session.Idle!.ClosesAt).IsNull();

        // The hour is over, and the session's own ten minutes start.
        rig.Clock.AdvanceTicks(ManualClock.OneTick);
        await Assert.That(session.Idle!.ClosesAt).IsNotNull();

        rig.Clock.Advance(session.Idle!.Period);
        await BackgroundServerRig.WaitUntilAsync(() => rig.Background.Host.Sessions.HeldCount is 0, "nobody is there, nobody asked for an hour, the countdown ran out, and the session is held");
        await SlowRig.SettledAsync(directory, Navigate, SessionStore.Failed);

        var ended = await next.RequestAsync("tools/call", Wait(value));

        await Assert.That(ended.Error?["message"]?.GetValue<string>()).IsEqualTo(SessionErrors.BrowserServerEndedDuringTheCall(Navigate, directory));
    }

    /// <summary>The background's end ends the calls that still run, and each one's row says so.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheBackgroundsEndEndsTheCallsThatStillRun()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "ends-with-the-background");

        _ = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        await rig.Background.Server.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);
        await rig.Background.Host.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(rig.Slow.Count).IsEqualTo(0);
        await Assert.That((await RecordedSession.LogOfAsync(directory)).Single(row => row.Tool == Navigate).Outcome).IsEqualTo(SessionStore.Failed);
    }

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex Hexadecimal();

    private static int Cancels(FakePlaywrightChild child) =>
        child.MethodsReceived.Count(static method => method is "notifications/cancelled");

    /// <summary>The value in a <c>still_running</c> answer.</summary>
    private static string ValueIn(WireFrame answer) =>
        JsonNode.Parse(answer.ToolText) is JsonObject said && (string?)said["status"] is "still_running"
            ? (string?)said["call"] ?? throw new InvalidOperationException($"The answer carries no value: {answer.Text}")
            : throw new InvalidOperationException($"The answer is not still_running: {answer.Text}");

    private static string FrameOf(string id, string result) => $$"""{"jsonrpc":"2.0","id":"{{id}}","result":{{result}}}""";

    /// <summary>Everything the background sent before it answered a request made now.</summary>
    private static async Task<List<WireFrame>> FramesBeforeABarrierAsync(BackgroundPipeClient relay)
    {
        var id = $"barrier-{Guid.NewGuid():N}";

        await relay.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/list", ["params"] = new JsonObject() }.ToJsonString());

        return (await relay.AnswerToAsync(id)).Before;
    }

    private static async Task<(WireFrame Answer, List<WireFrame> Before)> FetchAsync(BackgroundPipeClient relay, string id, string value)
    {
        await relay.SendAsync(WaitCall(id, value));
        return await relay.AnswerToAsync(id);
    }

    private static async Task<bool> FilesContainAsync(string directory, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);

        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            using var copy = new MemoryStream();

            await stream.CopyToAsync(copy);

            if (copy.ToArray().AsSpan().IndexOf(bytes) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static JsonObject Wait(string value) => new()
    {
        ["name"] = SessionToolSurface.WaitForResult,
        ["arguments"] = new JsonObject { [SessionToolSurface.CallParameter] = value },
    };

    private static string WaitCall(string id, string value) => Request(id, Wait(value));

    private static string Request(string id, JsonObject call) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/call", ["params"] = call }.ToJsonString();

    private static JsonObject Init(string directory, bool headed) => new()
    {
        ["name"] = SessionToolSurface.Init,
        ["arguments"] = new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session a slow call runs in",
            ["headed"] = headed,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = SessionTimes.HiddenIdleMinutes,
        },
    };

    private static string Call(string id, string directory, string tool, string url = Page)
    {
        var arguments = new JsonObject { ["session"] = directory, ["why"] = "the suite making a call that takes its time" };

        if (tool is Navigate)
        {
            arguments["url"] = url;
        }

        return Request(id, new JsonObject { ["name"] = tool, ["arguments"] = arguments });
    }

    /// <summary>What <see cref="Call"/> asks of <see cref="Navigate"/>, for another reason and in another order.</summary>
    private static string Repeat(string id, string directory) =>
        Request(id, new JsonObject
        {
            ["name"] = Navigate,
            ["arguments"] = new JsonObject { ["url"] = Page, ["why"] = "the suite sending the same call again", ["session"] = directory },
        });

    /// <summary>A result with the sentence behind it that a repeat reads.</summary>
    private static string OfTheCallBefore(string result) =>
        Encoding.UTF8.GetString(VisibleWindowReminder.After(Encoding.UTF8.GetBytes(result), CallAnswer.OfTheCallBefore)!);

    /// <summary>A background on a clock of the arm's own, whose sessions hold every call of the two tools until the arm lets that tool go.</summary>
    private sealed class SlowRig : IAsyncDisposable
    {
        private readonly TaskCompletionSource _navigate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _snapshot = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private SlowRig(ManualClock clock)
        {
            Clock = clock;
        }

        public ManualClock Clock { get; }

        public RigSessionEnvironment Sessions { get; private set; } = null!;

        public BackgroundServerRig Background { get; private set; } = null!;

        public SlowCalls Slow => Background.Host.SlowCalls;

        public static async Task<SlowRig> StartAsync(FakeToolBehaviour? answer = null)
        {
            var rig = new SlowRig(new ManualClock());
            var behaviour = answer ?? new FakeToolBehaviour { RawResult = RawAnswer };

            rig.Sessions = await RigSessionEnvironment.CreateAsync(
                child =>
                {
                    child.Tools[Navigate] = behaviour with { HoldUntil = rig._navigate.Task };
                    child.Tools[Snapshot] = behaviour with { HoldUntil = rig._snapshot.Task };
                    child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
                },
                opensDefaultSession: false,
                clock: rig.Clock);

            try
            {
                rig.Background = await BackgroundServerRig.StartAsync(sessions: rig.Sessions);
                return rig;
            }
            catch
            {
                await rig.Sessions.DisposeAsync();
                throw;
            }
        }

        /// <summary>Lets every call of a tool go, now and from now on.</summary>
        public void Release(string tool) => (tool is Navigate ? _navigate : _snapshot).SetResult();

        public async Task<string> OpenAsync(BackgroundPipeClient relay, string name, bool headed = false)
        {
            var directory = SessionPath.For(Path.Combine(Sessions.Root, name)).FullPath;
            var opened = await relay.RequestAsync("tools/call", Init(directory, headed));

            return opened.IsToolError
                ? throw new InvalidOperationException($"The arm could not open '{directory}': {opened.ToolText}")
                : directory;
        }

        /// <summary>Makes a call and waits until the session's browser server has it.</summary>
        public async Task SendSlowAsync(BackgroundPipeClient relay, string id, string directory, string tool)
        {
            var before = Received(tool);

            await relay.SendAsync(Call(id, directory, tool));
            await BackgroundServerRig.WaitUntilAsync(() => Received(tool) > before, $"'{tool}' never reached the session's browser server");
        }

        /// <summary>Makes a call, lets the bound run out, and reads the value it is then answered with.</summary>
        public async Task<string> GoSlowAsync(BackgroundPipeClient relay, string id, string directory, string tool) =>
            ValueIn(await AnsweredSlowAsync(relay, id, directory, tool));

        /// <summary>The same, with the whole answer.</summary>
        public async Task<WireFrame> AnsweredSlowAsync(BackgroundPipeClient relay, string id, string directory, string tool)
        {
            await SendSlowAsync(relay, id, directory, tool);
            Clock.Advance(RelayConstants.AnswerWithin);

            return (await relay.AnswerToAsync(id)).Answer;
        }

        /// <summary>Waits until so many requests wait for a result, each with its own bound running, so the clock may move.</summary>
        public Task WaitIsArmedAsync(int waiting = 1) =>
            BackgroundServerRig.WaitUntilAsync(() => Slow.Waiting == waiting, $"{waiting} request(s) should wait for a result, and that many never did");

        /// <summary>Waits until a slow call's result is there to be fetched.</summary>
        public Task IsReadyAsync(string value) =>
            BackgroundServerRig.WaitUntilAsync(() => Slow.IsReady(value), "the work is done and its result is not there");

        /// <summary>
        /// Waits until so many values are left. A result is let go of once its answer has been
        /// written, so its caller can read that answer an instant before the value is gone.
        /// </summary>
        public Task KeepsAsync(int values, string whatWentWrong) =>
            BackgroundServerRig.WaitUntilAsync(() => Slow.Count == values, whatWentWrong);

        /// <summary>Waits until a tool's row in the session's record says how it ended.</summary>
        public static async Task SettledAsync(string directory, string tool, string outcome)
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();

            while (true)
            {
                var row = (await RecordedSession.LogOfAsync(directory)).Last(entry => entry.Tool == tool);

                if (row.Outcome == outcome)
                {
                    return;
                }

                if (waited.Elapsed > TestDefaults.InProcessHang)
                {
                    throw new TimeoutException($"The row of '{tool}' says '{row.Outcome}' and not '{outcome}'.");
                }

                await Task.Delay(TimeSpan.FromMilliseconds(20));
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Background.DisposeAsync();
            await Sessions.DisposeAsync();
        }

        /// <summary>How many calls of a tool reached a session's browser server.</summary>
        public int Received(string tool) =>
            Sessions.SessionChildren.Sum(child => child.ToolCallsReceived.Count(received => received == tool));
    }
}
