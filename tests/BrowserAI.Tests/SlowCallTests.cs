// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Background;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Tests;

/// <summary>
/// A call that takes longer than 45 seconds: what its caller is told, how its result is fetched once, and what
/// the call holds while it runs. This is the background's half; the relay's is in <see cref="RelayTests"/>.
/// </summary>
/// <remarks>
/// Everything runs on a <see cref="ManualClock"/> over the background's own pipe. The session's browser server
/// is a fake that holds a call until the test lets it go, so nothing waits out the 45 seconds or the hour.
/// </remarks>
internal sealed partial class SlowCallTests
{
    private const string Navigate = "browser_navigate";

    private const string Snapshot = "browser_snapshot";

    private const string Page = "data:text/html,<h1>ok</h1>";

    /// <summary>
    /// An answer with everything that parsing and writing again would lose: an image, a member that no contract
    /// knows, a number in its own spelling and a character outside ASCII.
    /// </summary>
    private const string RawAnswer =
        """{"content":[{"type":"text","text":"done \u00e9 é"},{"type":"image","data":"iVBORw0KGgo=","mimeType":"image/png","x-unknown":{"a":1.50}}],"isError":false,"_meta":{"k":1.0}}""";

    /// <summary>The result of a tool that failed, which is a result like any other.</summary>
    private const string RawFailure =
        """{"content":[{"type":"text","text":"### Error\nTimeoutError: page.goto: Timeout 60000ms exceeded."}],"isError":true}""";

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

        // Once the work is done, the wait answers with the call's own result at once.
        await relay.SendAsync(WaitCall("wait-2", value));
        await rig.WaitIsArmedAsync();
        rig.Release(Navigate);

        var (result, _) = await relay.AnswerToAsync("wait-2");

        await Assert.That(result.Text).IsEqualTo(FrameOf("wait-2", RawAnswer));
    }

    /// <summary>The bytes are exactly those that the call itself would have answered.</summary>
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

            // The same call again, now answered at once, shows what the first would have been. It has to come after
            // the fetch: before it, it would get the first one's result.
            await relay.SendAsync(Call("quick", directory, Navigate));

            var (quick, _) = await relay.AnswerToAsync("quick");

            await Assert.That(fetched.Text).IsEqualTo(quick.Text.Replace("\"quick\"", "\"fetch\"", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// The repeat has another <c>why</c> and its arguments in another order, because what a call asks for is
    /// compared and not how it is written.
    /// </summary>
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

        // One call reached the browser's server, and the session's record has one row.
        await Assert.That(rig.Received(Navigate)).IsEqualTo(1);
        await Assert.That((await RecordedSession.LogOfAsync(directory)).Count(static row => row.Tool == Navigate)).IsEqualTo(1);

        // The repeat fetched the result, so there is nothing under the value any more, and the same call is new.
        await rig.KeepsAsync(0, "the result is kept after a repeat had it");
        await Assert.That((await relay.RequestAsync("tools/call", Wait(value))).ToolText).IsEqualTo(SessionErrors.NoResultUnderThatCall());

        await relay.SendAsync(Repeat("anew", directory));

        await Assert.That((await relay.AnswerToAsync("anew")).Answer.Text).IsEqualTo(FrameOf("anew", RawAnswer));
        await Assert.That(rig.Received(Navigate)).IsEqualTo(2);
    }

    [Test]
    public async Task ACallThatEndedGivesItsResultToTheSameCallUntilItsCallerMadeAnother()
    {
        await using var rig = await SlowRig.StartAsync(NumberedAnswers());
        using var relay = await rig.Background.ConnectARelayAsync();
        using var other = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "ended");
        var first = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        rig.Release(Navigate);
        await rig.IsReadyAsync(first);

        // The result is there a moment before its call lets the session go, and only then the countdown runs.
        await WaitUntilAsync(() => rig.Background.Host.Sessions.Find(directory)!.Idle!.ClosesAt is not null, "the call is done and the countdown does not run");

        // Somebody else's equal call is a call of its own. It is refused, because this caller drives the
        // session, and it does not get the result. A wait for another result is no other call.
        await other.SendAsync(Call("theirs", directory, Navigate));

        var (theirs, _) = await other.AnswerToAsync("theirs");

        await Assert.That(theirs.IsToolError).IsTrue().Because(theirs.Text);
        await Assert.That(theirs.ToolText).StartsWith($"'{directory}' is open in BrowserAI and another conversation (");
        await Assert.That(rig.Received(Navigate)).IsEqualTo(1);

        await Assert.That((await relay.RequestAsync("tools/call", Wait(new string('0', 32)))).ToolText).IsEqualTo(SessionErrors.NoResultUnderThatCall());

        // The repeat names the session, so the countdown starts again as with every call that does.
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        await relay.SendAsync(Repeat("again", directory));

        await Assert.That((await relay.AnswerToAsync("again")).Answer.Text).IsEqualTo(FrameOf("again", OfTheCallBefore(RawAnswerNumber(1))));
        await Assert.That(rig.Received(Navigate)).IsEqualTo(1);
        await Assert.That(rig.Background.Host.Sessions.Find(directory)!.Idle!.ClosesAt).IsEqualTo(rig.Clock.GetUtcNow() + TimeSpan.FromMinutes(SessionTimes.HiddenIdleMinutes));

        // Another call in between can have changed what the same call would do now, so it runs.
        var second = await rig.GoSlowAsync(relay, "slow-2", directory, Snapshot);

        rig.Release(Snapshot);
        await rig.IsReadyAsync(second);
        await relay.SendAsync(Call("between", directory, Navigate));
        _ = await relay.AnswerToAsync("between");
        await relay.SendAsync(Call("runs", directory, Snapshot));

        await Assert.That((await relay.AnswerToAsync("runs")).Answer.Text).IsEqualTo(FrameOf("runs", RawAnswerNumber(4)));
        await Assert.That(rig.Received(Snapshot)).IsEqualTo(2);

        // The first one's result is still under its value.
        await Assert.That((await FetchAsync(relay, "fetch", second)).Answer.Text).IsEqualTo(FrameOf("fetch", RawAnswerNumber(2)));
    }

    /// <summary>
    /// A wait that fetches the result of another call changes nothing that the same call would do now, so it is no call in
    /// between.
    /// </summary>
    [Test]
    public async Task AWaitThatFetchesAnotherResultIsNoCallInBetween()
    {
        await using var rig = await SlowRig.StartAsync(NumberedAnswers());
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "fetches-another");
        var snapshot = await rig.GoSlowAsync(relay, "slow-1", directory, Snapshot);
        var navigation = await rig.GoSlowAsync(relay, "slow-2", directory, Navigate);

        rig.Release(Snapshot);
        await rig.IsReadyAsync(snapshot);
        rig.Release(Navigate);
        await rig.IsReadyAsync(navigation);

        await Assert.That((await FetchAsync(relay, "fetch", snapshot)).Answer.Text).IsEqualTo(FrameOf("fetch", RawAnswerNumber(1)));
        await relay.SendAsync(Repeat("again", directory));

        await Assert.That((await relay.AnswerToAsync("again")).Answer.Text).IsEqualTo(FrameOf("again", OfTheCallBefore(RawAnswerNumber(2))));
        await Assert.That(rig.Received(Navigate)).IsEqualTo(1);
    }

    /// <summary>
    /// An app can send a snapshot and a navigation in one turn. The snapshot is then one of the page before, also when
    /// its caller hears <c>still_running</c> only after both have come, so the same snapshot sent later is a new one.
    /// </summary>
    [Test]
    public async Task ACallThatCameBeforeStillRunningWentOutIsOneInBetweenToo()
    {
        // The navigation gives the first answer.
        await using var rig = await SlowRig.StartAsync(NumberedAnswers());
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "one-turn");

        await rig.SendSlowAsync(relay, "before", directory, Snapshot);
        await rig.SendSlowAsync(relay, "navigates", directory, Navigate);
        rig.Release(Navigate);
        _ = await relay.AnswerToAsync("navigates");

        rig.Clock.Advance(RelayConstants.AnswerWithin);

        var before = ValueIn((await relay.AnswerToAsync("before")).Answer);

        rig.Release(Snapshot);
        await rig.IsReadyAsync(before);
        await relay.SendAsync(Call("after", directory, Snapshot));

        await Assert.That((await relay.AnswerToAsync("after")).Answer.Text).IsEqualTo(FrameOf("after", RawAnswerNumber(3)));
        await Assert.That(rig.Received(Snapshot)).IsEqualTo(2);

        // The first one's result is still under its value.
        await Assert.That((await FetchAsync(relay, "fetch", before)).Answer.Text).IsEqualTo(FrameOf("fetch", RawAnswerNumber(2)));
    }

    [Test]
    public async Task WhileTheFirstRunsAnotherCallInBetweenChangesNothingAndOtherArgumentsAreAnotherCall()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "between");
        var value = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        await relay.SendAsync(Call("elsewhere", directory, Navigate, url: "data:text/html,<h1>other</h1>"));
        await WaitUntilAsync(() => rig.Received(Navigate) is 2, "a call for another page was taken for a repeat");

        await relay.SendAsync(Repeat("again", directory));
        await rig.WaitIsArmedAsync();
        rig.Release(Navigate);

        await Assert.That((await relay.AnswerToAsync("again")).Answer.Text).IsEqualTo(FrameOf("again", OfTheCallBefore(RawAnswer)));
        await Assert.That(rig.Received(Navigate)).IsEqualTo(2);
        await rig.KeepsAsync(0, $"the result under '{value}' was handed over and is kept all the same");
    }

    /// <summary>
    /// Two equal calls sent before either was answered can both be meant. After their <c>still_running</c>, the
    /// next one is a repeat of the newest.
    /// </summary>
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

        // The newest came after the first one, so the next is no repeat of that one: it runs.
        await relay.SendAsync(Repeat("once-more", directory));

        await Assert.That((await relay.AnswerToAsync("once-more")).Answer.Text).IsEqualTo(FrameOf("once-more", RawAnswer));
        await Assert.That(rig.Received(Navigate)).IsEqualTo(4);
        await Assert.That((await FetchAsync(relay, "fetch", one)).Answer.Text).IsEqualTo(FrameOf("fetch", RawAnswer));
    }

    /// <summary>
    /// A name that comes twice further down in the arguments is the browser server's to judge. Such a call is a repeat
    /// like any other, and the comparison with the first one does not end the connection.
    /// </summary>
    [Test]
    public async Task ACallWithANameTwiceFurtherDownIsRepeatedLikeAnyOther()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "name-twice");

        await relay.SendAsync(call("slow"));
        await WaitUntilAsync(() => rig.Received(Navigate) is 1, "the call never reached the session's browser server");
        rig.Clock.Advance(RelayConstants.AnswerWithin);
        _ = ValueIn((await relay.AnswerToAsync("slow")).Answer);

        await relay.SendAsync(call("again"));
        await rig.WaitIsArmedAsync();
        rig.Release(Navigate);

        await Assert.That((await relay.AnswerToAsync("again")).Answer.Text).IsEqualTo(FrameOf("again", OfTheCallBefore(RawAnswer)));
        await Assert.That(rig.Received(Navigate)).IsEqualTo(1);

        string call(string id) => Call(id, directory, Navigate, "twice").Replace("\"twice\"", """{"a":1,"a":2}""", StringComparison.Ordinal);
    }

    /// <summary>
    /// Half a character beside a name that comes twice passes the look at a call. It is no repeat of anything, and the
    /// comparison with the first one does not end the connection.
    /// </summary>
    [Test]
    public async Task ACallWithHalfACharacterBesideANameTwiceIsNoRepeatAndCostsNoOtherCall()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "half-a-character");
        var value = await rig.GoSlowAsync(relay, "slow", directory, Navigate);

        await relay.SendAsync(Call("odd", directory, Navigate, "twice").Replace("\"twice\"", """{"a":1,"a":2,"b":"\ud83d"}""", StringComparison.Ordinal));
        rig.Release(Navigate);

        // An error of its own, because half a character cannot be written to the browser server. A repeat would have the
        // first one's result, and could share it with the fetch below.
        await Assert.That((int?)(await relay.AnswerToAsync("odd")).Answer.Error?["code"]).IsEqualTo(-32603);

        await rig.IsReadyAsync(value);

        await Assert.That((await FetchAsync(relay, "fetch", value)).Answer.Text).IsEqualTo(FrameOf("fetch", RawAnswer));
    }

    /// <summary>
    /// The sentence that a repeat reads is a block behind a tool's own error. A JSON-RPC error has no blocks, so
    /// there it stands in the message.
    /// </summary>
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
    /// A repeat that waits in a session somebody destroys is told that its call did not get through. One that the
    /// client cancels leaves the result where it is.
    /// </summary>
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
        await WaitUntilAsync(() => rig.Slow.Waiting is 0, "a cancelled repeat still waits");
        rig.Release(Snapshot);
        await rig.IsReadyAsync(value);
        await Assert.That((await FetchAsync(relay, "fetch", value)).Answer.Text).IsEqualTo(FrameOf("fetch", RawAnswer));

        var directory = await rig.OpenAsync(relay, "destroyed");

        _ = await rig.GoSlowAsync(relay, "slow-2", directory, Navigate);
        await relay.SendAsync(Repeat("again", directory));
        await rig.WaitIsArmedAsync();
        await HeldFiles.WaitUntilOthersLetGoAsync(directory);

        await relay.SendAsync(Request("destroy", new JsonObject
        {
            ["name"] = SessionToolSurface.Destroy,
            ["arguments"] = new JsonObject { ["directory"] = directory, ["why"] = "the suite deleting a session a repeat waits in" },
        }));

        var (told, before) = await relay.AnswerToAsync("again");
        var gone = before.SingleOrDefault(static frame => frame.IdText is "destroy") ?? (await relay.AnswerToAsync("destroy")).Answer;

        await Assert.That(gone.IsToolError).IsFalse().Because(gone.ToolText);

        // The destroy ends the browser server, and with it the first call, before it forgets that call. So the
        // repeat hears either how the first one ended or that its session was deleted.
        var said = told.Error is { } error ? (string?)error["message"] : told.IsToolError ? told.ToolText : null;

        await Assert.That(said).IsNotNull().Because(told.Text);
        await Assert.That(said!).Contains(directory);
        await Assert.That(rig.Received(Navigate)).IsEqualTo(1);
        await rig.KeepsAsync(0, "the destroyed session's result is kept");
    }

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
    /// The relay answers a wait or a repeat itself when the background's answer is not there in time, and drops that
    /// answer when it comes. So a result that was written to the pipe has not been fetched yet: it stays under its
    /// value until the relay says that its client has it, for another conversation as well.
    /// </summary>
    /// <param name="repeated">Whether the call was sent again, and not waited for under its value.</param>
    /// <param name="gone">Whether the relay's connection closes without a word, and it does not say that its client has no result.</param>
    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task AResultThatDidNotReachTheClientStaysUnderItsValue(bool repeated, bool gone)
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();
        using var other = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "not-received");
        var value = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        rig.Release(Navigate);
        await rig.IsReadyAsync(value);

        relay.ReceivesResults = false;
        await relay.SendAsync(repeated ? Repeat("dropped", directory) : WaitCall("dropped", value));

        await Assert.That((await relay.AnswerToAsync("dropped")).Answer.Text).IsEqualTo(FrameOf("dropped", repeated ? OfTheCallBefore(RawAnswer) : RawAnswer));

        if (gone)
        {
            relay.Dispose();
            await WaitUntilAsync(() => rig.Background.Roster.Count is 1, "the relay that left is still on the roster");
        }
        else
        {
            await relay.SendAsync(BackgroundPipeClient.ResultReceived("\"dropped\"", received: false));
            _ = await FramesBeforeABarrierAsync(relay);
        }

        await Assert.That((await FetchAsync(other, "fetch", value)).Answer.Text).IsEqualTo(FrameOf("fetch", RawAnswer));
        await rig.KeepsAsync(0, "the result is kept after a client had it");
        await Assert.That(rig.Received(Navigate)).IsEqualTo(1);
    }

    /// <summary>
    /// A result that did not reach its client is kept no longer than any other: an hour from when it was ready, and
    /// not after its session was deleted.
    /// </summary>
    /// <param name="destroyed">Whether its session is deleted, and not the hour over.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AResultThatDidNotReachTheClientGoesWithItsHourAndItsSession(bool destroyed)
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "not-received");
        var value = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        rig.Release(Navigate);
        await rig.IsReadyAsync(value);
        rig.Clock.Advance(SessionTimes.ResultKeptFor / 2);

        relay.ReceivesResults = false;
        _ = await FetchAsync(relay, "dropped", value);
        await relay.SendAsync(BackgroundPipeClient.ResultReceived("\"dropped\"", received: false));
        _ = await FramesBeforeABarrierAsync(relay);
        await Assert.That(rig.Slow.Count).IsEqualTo(1);

        if (destroyed)
        {
            await HeldFiles.WaitUntilOthersLetGoAsync(directory);

            var gone = await relay.RequestAsync("tools/call", Destroy(directory));

            await Assert.That(gone.IsToolError).IsFalse().Because(gone.ToolText);
        }
        else
        {
            rig.Clock.Advance(SessionTimes.ResultKeptFor / 2);
        }

        await Assert.That(rig.Slow.Count).IsEqualTo(0);
        await Assert.That((await relay.RequestAsync("tools/call", Wait(value))).ToolText).IsEqualTo(SessionErrors.NoResultUnderThatCall());
    }

    /// <summary>
    /// An app may send a navigation and a new snapshot in one turn while it has not fetched the snapshot from
    /// before. Whether a call repeats a slow one goes by the order in which the calls came, and not by which of them
    /// is handled first.
    /// </summary>
    /// <param name="otherFirst">Whether the other call came before the one that may be a repeat.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task WhetherACallIsARepeatGoesByTheOrderInWhichTheCallsCame(bool otherFirst)
    {
        var clock = new ManualClock();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: await RigSessionEnvironment.CreateAsync(clock: clock));

        var ran = new List<string>();

        _ = await TurnedLateAsync(rig, clock, AskOf(9001, Snapshot, rig.Session!), call => call.AnswerAsync(CallAnswer.Text("the page before", isError: false)));

        var other = AskOf(9002, Navigate, rig.Session!);
        var again = AskOf(9003, Snapshot, rig.Session!);

        JsonRpcRequest[] calls = otherFirst ? [other, again] : [again, other];

        foreach (var call in calls)
        {
            rig.Proxy.Connection.Arrived(call);
        }

        // The one that came last is handled first.
        foreach (var call in calls.Reverse())
        {
            await rig.Host.SlowCalls.ServeAsync(rig.Proxy.Connection, rig.Server, call, answerAsync, CancellationToken.None);
        }

        await Assert.That(string.Join(' ', ran)).IsEqualTo(otherFirst ? $"{Snapshot} {Navigate}" : Navigate);

        Task answerAsync(CallInHand call, CancellationToken cancellationToken)
        {
            ran.Add(call.Tool);
            return call.AnswerAsync(CallAnswer.Text("the page now", isError: false));
        }
    }

    /// <summary>
    /// A call that waited in the relay for the background can have so little of its 45 seconds left that they are over
    /// before its work has read which session it is about. Its result goes with that session all the same.
    /// </summary>
    [Test]
    public async Task ACallThatWasLateBeforeItsSessionWasReadIsForgottenWithThatSession()
    {
        var clock = new ManualClock();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: await RigSessionEnvironment.CreateAsync(clock: clock));

        var late = await TurnedLateAsync(rig, clock, AskOf(9001, Snapshot, rig.Session!), call =>
        {
            call.Names(rig.Session);
            return call.AnswerAsync(CallAnswer.Text("done", isError: false));
        });

        await Assert.That(rig.Host.SlowCalls.IsReady(late.Value!)).IsTrue();
        await HeldFiles.WaitUntilOthersLetGoAsync(rig.Session!);

        var destroyed = await rig.Client.RoundTripAsync("tools/call", Destroy(rig.Session!));

        await Assert.That((bool?)destroyed["isError"]).IsFalse().Because(destroyed.ToJsonString());
        await Assert.That(rig.Host.SlowCalls.Count).IsEqualTo(0).Because("the result of a call about a deleted session is kept");
    }

    /// <summary>
    /// BrowserAI's own tools take a folder in any spelling, and a delete names it in the ordinary one. The result goes
    /// with its session all the same. The call has waited in the relay for all of its 45 seconds, so it is late at once.
    /// </summary>
    [Test]
    public async Task TheResultOfACallThatSpelledItsSessionAnotherWayGoesWithThatSession()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var destroyed = await rig.OpenAsync(relay, "destroyed");
        var stays = await rig.OpenAsync(relay, "stays");
        var gone = await lookedAtAsync("destroyed");
        var kept = await lookedAtAsync("stays");

        await HeldFiles.WaitUntilOthersLetGoAsync(destroyed);

        var answer = await relay.RequestAsync("tools/call", Destroy(destroyed));

        await Assert.That(answer.IsToolError).IsFalse().Because(answer.ToolText);
        await Assert.That((await relay.RequestAsync("tools/call", Wait(gone))).ToolText).IsEqualTo(SessionErrors.NoResultUnderThatCall());
        await Assert.That((await relay.RequestAsync("tools/call", Wait(kept))).ToolText).Contains(stays);

        async Task<string> lookedAtAsync(string name)
        {
            var waited = Stopwatch.StartNew();
            var look = 0;

            while (waited.Elapsed < TestDefaults.InProcessHang)
            {
                if (look++ > 0)
                {
                    Patience.AskedAgain("a look that was done before anybody said that it was late", "one look");
                }

                var id = $"{name}-{look}";

                await relay.SendAsync(rig.ReachedTheRelay(id, ago: RelayConstants.AnswerWithin));
                await relay.SendAsync(Request(id, new JsonObject
                {
                    ["name"] = SessionToolSurface.CatchUp,
                    ["arguments"] = new JsonObject { ["session"] = Path.Combine(rig.Sessions.Root, "elsewhere", "..", name), ["why"] = "the suite looking back" },
                }));

                var (said, _) = await relay.AnswerToAsync(id);

                // On a busy PC the look can be done before anybody comes to say that it is late.
                if (said.ToolText is ['{', ..])
                {
                    var value = ValueIn(said);

                    await OutputLine.SayAsync($"Look {look.ToString(CultureInfo.InvariantCulture)} at '{name}' was the first one that was late.");
                    await rig.IsReadyAsync(value);
                    return value;
                }
            }

            throw new TimeoutException($"{look.ToString(CultureInfo.InvariantCulture)} looks at '{name}' were all done before anybody came to say that they were late.");
        }
    }

    /// <summary>
    /// A call can have read its session and not be late yet when that session is deleted. It gives nothing out once it
    /// is late, and when it fails after that the log promises nobody its error. An <c>init</c> at that moment waits for the
    /// delete and makes a session of its own.
    /// </summary>
    /// <param name="tool">The tool of the call that runs meanwhile.</param>
    /// <param name="kept">Whether its result is kept.</param>
    /// <param name="fails">Whether its work fails once it goes on.</param>
    [Test]
    [Arguments(SessionToolSurface.CatchUp, false, false)]
    [Arguments(SessionToolSurface.CatchUp, false, true)]
    [Arguments(SessionToolSurface.Init, true, false)]
    [Arguments(SessionToolSurface.Init, true, true)]
    public async Task ACallThatTurnsLateAfterItsSessionWasDeletedHasNoResult(string tool, bool kept, bool fails)
    {
        const string Said = "what the session held";

        var clock = new ManualClock();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: await RigSessionEnvironment.CreateAsync(clock: clock));

        var read = new TaskCompletionSource<CallInHand>(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = AskOf(9001, tool, rig.Session!);

        rig.Proxy.Connection.Arrived(request);

        var served = rig.Host.SlowCalls.ServeAsync(
            rig.Proxy.Connection,
            rig.Server,
            request,
            async (call, _) =>
            {
                call.Names(rig.Session);
                read.SetResult(call);
                await goOn.Task;

                if (fails)
                {
                    throw new InvalidOperationException(Said);
                }

                await call.AnswerAsync(CallAnswer.Text(Said, isError: false));
            },
            CancellationToken.None);

        CallInHand late;

        try
        {
            late = await read.Task.WaitAsync(TestDefaults.InProcessHang);

            await HeldFiles.WaitUntilOthersLetGoAsync(rig.Session!);

            var destroyed = await rig.Client.RoundTripAsync("tools/call", Destroy(rig.Session!));

            await Assert.That((bool?)destroyed["isError"]).IsFalse().Because(destroyed.ToJsonString());

            clock.Advance(RelayConstants.AnswerWithin);
            await served.WaitAsync(TestDefaults.InProcessHang);

            // The caller of a call with no result left is not sent to fetch one.
            var answer = (await rig.Client.AwaitAsync(9001, "tools/call")).Result!;
            var said = TextOf(answer);

            await Assert.That(said).IsEqualTo(kept
                ? StillRunningText.Of(late.Value!, tool, RelayConstants.AnswerWithin, rig.Session!)
                : StillRunningText.OfADeletedSession(tool, rig.Session!));
            await Assert.That((bool?)answer["isError"] is true).IsEqualTo(!kept);
            await Assert.That(said.Contains(SessionToolSurface.WaitForResult, StringComparison.Ordinal)).IsEqualTo(kept);
        }
        finally
        {
            goOn.SetResult();
        }

        await late.WorkIsDone.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(late.IsLate).IsTrue();

        var fetched = await rig.Client.SendAsync("tools/call", Wait(late.Value!));

        if (kept && fails)
        {
            await Assert.That(fetched.Error).IsNotNull();
        }
        else
        {
            await Assert.That(TextOf(fetched.Result!)).IsEqualTo(kept ? Said : SessionErrors.NoResultUnderThatCall());
        }

        var failures = rig.Logs.Records.Where(static line => line.Exception is InvalidOperationException { Message: Said }).ToList();

        await Assert.That(failures.Count).IsEqualTo(fails ? 1 : 0);

        if (fails)
        {
            await Assert.That(failures[0].Message.Contains("Whoever asks for its result", StringComparison.Ordinal)).IsEqualTo(kept);
        }

        await Assert.That(rig.Host.SlowCalls.Count).IsEqualTo(0);
    }

    /// <summary>
    /// An <c>init</c> has made its session some time before it answers. When that session is deleted in between, nobody
    /// is told that it is ready, and the same call sent again meanwhile does not make the session anew.
    /// </summary>
    [Test]
    public async Task AnInitWhoseSessionWasDeletedBeforeItAnsweredHasNoResult()
    {
        const string Said = "the session is ready";

        var clock = new ManualClock();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: await RigSessionEnvironment.CreateAsync(clock: clock));

        var directory = SessionPath.For(rig.Session + "-deleted-before-its-init-answered").FullPath;

        // Read back from its text, as a call that came over the wire is.
        var asks = JsonNode.Parse(Init(directory, headed: false).ToJsonString())!.AsObject();
        var made = new TaskCompletionSource<(CallInHand Call, ToolOutcome Outcome)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new JsonRpcRequest { Id = new RequestId(9001), Method = RequestMethods.ToolsCall, Params = asks };

        rig.Proxy.Connection.Arrived(request);

        var served = rig.Host.SlowCalls.ServeAsync(
            rig.Proxy.Connection,
            rig.Server,
            request,
            async (call, token) =>
            {
                call.Names(directory);
                made.SetResult((call, await rig.Host.Sessions.InvokeAsync(call, SessionToolSurface.Init, asks["arguments"]!.AsObject(), token)));
                await goOn.Task;
                await call.AnswerAsync(CallAnswer.Text(Said, isError: false));
            },
            CancellationToken.None);

        CallInHand late;
        JsonObject repeated;
        JsonObject destroyed;

        try
        {
            // Whichever ends first, so that an init that throws says so.
            await await Task.WhenAny(made.Task, served).WaitAsync(TestDefaults.InProcessHang);

            (late, var outcome) = await made.Task;

            await Assert.That(outcome.IsError).IsFalse().Because(outcome.Text);

            clock.Advance(RelayConstants.AnswerWithin);
            await served.WaitAsync(TestDefaults.InProcessHang);

            var again = await rig.Client.BeginAsync("tools/call", Init(directory, headed: false));

            await WaitUntilAsync(() => rig.Host.SlowCalls.Waiting is 1, "the same call sent again never joined the first one");
            await HeldFiles.WaitUntilOthersLetGoAsync(directory);

            var destroying = await rig.Client.BeginAsync("tools/call", Destroy(directory));

            // Read together: two readers of one pipe would each throw the other's answer away.
            var answers = (await rig.Client.AwaitManyAsync([again, destroying])).ToDictionary(static answer => answer.Id, static answer => answer.Envelope["result"]!.AsObject());

            (repeated, destroyed) = (answers[again], answers[destroying]);
        }
        finally
        {
            // Also after a failure: the end of the rig waits for the first call, by a clock that nobody moves then.
            goOn.SetResult();
        }

        await late.WorkIsDone.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That((bool?)destroyed["isError"]).IsFalse().Because(destroyed.ToJsonString());
        await Assert.That(TextOf(repeated)).IsEqualTo(SessionErrors.SessionWasDeletedWhileTheCallWaited(directory, another: false));
        await Assert.That((bool?)repeated["isError"]).IsTrue();
        await Assert.That(Directory.Exists(directory)).IsFalse();
        await Assert.That(late.IsLate).IsTrue();
        await Assert.That(TextOf(await rig.Client.RoundTripAsync("tools/call", Wait(late.Value!)))).IsEqualTo(SessionErrors.NoResultUnderThatCall());
        await Assert.That(rig.Host.SlowCalls.Count).IsEqualTo(0);
    }

    /// <summary>
    /// A call goes on when its client has gone, and no relay says so then. An update waits for it all the same, and
    /// installs as soon as it is done, without a look that is due only minutes later.
    /// </summary>
    /// <remarks>
    /// The calls, the roster and the update core are the product's own. The session is left out of what the core reads,
    /// because its countdown would hold the update as well, and a call that installs a browser again has none.
    /// </remarks>
    /// <param name="late">Whether the client was answered <c>still_running</c> before it went.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnUpdateWaitsForACallWhoseClientHasGone(bool late)
    {
        await using var rig = await SlowRig.StartAsync();
        using var core = new BackgroundUpdateRig();
        using var leaving = await rig.Background.ConnectARelayAsync();

        var calls = new BackgroundSessions(rig.Background.Host);
        var directory = await rig.OpenAsync(leaving, "goes-on-alone");

        if (late)
        {
            _ = await rig.GoSlowAsync(leaving, "slow", directory, Navigate);
        }
        else
        {
            await rig.SendSlowAsync(leaving, "slow", directory, Navigate);
        }

        leaving.Dispose();
        await WaitUntilAsync(() => rig.Background.Roster.Count is 0, "the client that left is still on the roster");

        core.Sessions.CallsThatRun = () => calls.RunningCalls;
        core.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await core.StartAsync(relays: rig.Background.Roster);

        rig.Background.Roster.TellUpdatesThrough(updates.Changed, static _ => { });

        await Assert.That(core.EventsStartingWith("apply")).IsEmpty().Because("the update would cut the call off");
        await Assert.That(updates.ReadCountdown().WaitAt(core.Clock.GetUtcNow()).Wait).IsEqualTo(UpdateWait.CallRunning);

        rig.Release(Navigate);

        await WaitUntilAsync(
            () =>
            {
                core.Settle();
                return core.EventsStartingWith("apply").Count is 1;
            },
            "nothing told the update that the call had ended");
        await Assert.That(calls.RunningCalls).IsEqualTo(0);
    }

    /// <summary>The same holds for a wait whose client went.</summary>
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
        await WaitUntilAsync(() => rig.Background.Roster.Count is 1, "the client that left is still on the roster");

        // By the time the barrier is answered, the cancelled request has been let go of.
        await Assert.That(await FramesBeforeABarrierAsync(relay)).IsEmpty();
        await WaitUntilAsync(() => rig.Slow.Waiting is 0, "a cancelled wait still waits");

        rig.Release(Navigate);
        await rig.IsReadyAsync(value);
        await Assert.That(rig.Slow.Count).IsEqualTo(1);

        var (fetched, before) = await FetchAsync(relay, "fetch", value);

        await Assert.That(before).IsEmpty().Because("the cancelled wait was answered all the same");
        await Assert.That(fetched.Text).IsEqualTo(FrameOf("fetch", RawAnswer));
    }

    /// <summary>It makes no difference which connection each of them came through.</summary>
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
    /// That holds for a result that is ready and for a call that still runs. The destroy's own answer still comes.
    /// </summary>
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

        await HeldFiles.WaitUntilOthersLetGoAsync(destroyed);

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
    /// An <c>init</c> takes longer than the bound and its client goes. Nobody drives the session once it is open,
    /// so it is let go.
    /// </summary>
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
        await WaitUntilAsync(() => rig.Clock.TimersCreated > armed, "the init's bound was never armed");

        // The bound runs before the work begins, and the answer names the folder only once it has begun.
        await WaitUntilAsync(() => Directory.Exists(directory), "the init never began");
        rig.Clock.Advance(RelayConstants.AnswerWithin);

        var (slow, _) = await leaving.AnswerToAsync("init");
        var value = ValueIn(slow);

        // An init names its session as well, with the folder it was given.
        await Assert.That((string?)JsonNode.Parse(slow.ToolText)!["session"]).IsEqualTo(directory);

        leaving.Dispose();
        await WaitUntilAsync(() => rig.Background.Roster.Count is 1, "a client that went is still on the roster");
        opening.SetResult();

        var opened = await next.RequestAsync("tools/call", Wait(value));

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);
        await Assert.That(opened.ToolText).Contains(directory);
        await WaitUntilAsync(() => rig.Background.Host.Sessions.HeldCount is 0, "a session opened for a client that had gone is held for nobody");
    }

    [Test]
    public async Task TheResultOfACallWhoseClientWentIsFetchedByAnother()
    {
        await using var rig = await SlowRig.StartAsync();
        using var next = await rig.Background.ConnectARelayAsync();
        using var leaving = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(leaving, "went");
        var value = await rig.GoSlowAsync(leaving, "slow-1", directory, Navigate);

        leaving.Dispose();
        await WaitUntilAsync(() => rig.Background.Roster.Count is 1, "a client that went is still on the roster");

        await next.SendAsync(WaitCall("fetch", value));
        await rig.WaitIsArmedAsync();
        rig.Release(Navigate);

        await Assert.That((await next.AnswerToAsync("fetch")).Answer.Text).IsEqualTo(FrameOf("fetch", RawAnswer));

        // Its row in the session's record says how it ended, as every call's does.
        await SlowRig.SettledAsync(directory, Navigate, SessionStore.Successful);
    }

    /// <summary>
    /// A repeat is known by its connection. An app that connected again may be another conversation, so its same
    /// call runs, and the value still gives the first one's result.
    /// </summary>
    [Test]
    public async Task AfterTheAppConnectedAgainTheSameCallRunsAndTheValueGivesTheFirstOnesResult()
    {
        await using var rig = await SlowRig.StartAsync(NumberedAnswers());
        using var before = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(before, "connected-again");
        var value = await rig.GoSlowAsync(before, "slow-1", directory, Navigate);

        rig.Release(Navigate);
        await rig.IsReadyAsync(value);
        before.Dispose();
        await WaitUntilAsync(() => rig.Background.Roster.Count is 0, "a client that went is still on the roster");

        using var after = await rig.Background.ConnectARelayAsync();
        await after.SendAsync(Repeat("again", directory));

        await Assert.That((await after.AnswerToAsync("again")).Answer.Text).IsEqualTo(FrameOf("again", RawAnswerNumber(2)));
        await Assert.That(rig.Received(Navigate)).IsEqualTo(2);
        await Assert.That((await FetchAsync(after, "fetch", value)).Answer.Text).IsEqualTo(FrameOf("fetch", RawAnswerNumber(1)));
    }

    /// <summary>
    /// Whoever has the value can take the result, so it stands in the answer to its caller and nowhere else.
    /// </summary>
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

        // Only BrowserAI's own lines count. The MCP SDK's trace lines hold whole messages, and the product runs at
        // a level that writes none of them.
        var lines = rig.Background.Logs.Records
            .Where(record => record.Category.StartsWith("BrowserAI", StringComparison.Ordinal))
            .Select(record => $"{record.Message} {record.Exception}")
            .ToArray();

        await Assert.That(lines.Length).IsGreaterThan(0);
        await Assert.That(lines.Where(line => line.Contains(value, StringComparison.Ordinal))).IsEmpty();

        // The tool's name is on the disk, which shows that the search can find something.
        await relay.RequestAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Close,
            ["arguments"] = new JsonObject { ["session"] = directory, ["why"] = "the suite reading the files" },
        });

        await Assert.That(await FilesContainAsync(directory, Navigate)).IsTrue();
        await Assert.That(await FilesContainAsync(directory, value)).IsFalse();
    }

    /// <summary>
    /// The 45 seconds count from the moment the request reached the relay, so all the time that went by before the call was
    /// taken up comes off that call's bound and no other's: what the relay held it for, and what it then waited for a
    /// background that is slow to read. An unknown message cannot come from a real relay, because a
    /// relay of another build is refused at its greeting; see
    /// <see cref="BackgroundServerTests.EachRefusalCarriesItsSentenceAndItsKindAndNoRefusedRelayIsAdmitted"/>.
    /// </summary>
    [Test]
    public async Task TheTimeACallWasOnItsWayComesOffItsBoundAndAnUnknownMessageIsDropped()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "waited");

        rig.Clock.Advance(TimeSpan.FromSeconds(20));

        // Twenty seconds in the relay, and ten more before the background comes to it.
        await relay.SendAsync(rig.ReachedTheRelay("held", ago: TimeSpan.FromSeconds(20)));
        _ = await relay.PingAsync();
        rig.Clock.Advance(TimeSpan.FromSeconds(10));
        await rig.SendSlowAsync(relay, "held", directory, Navigate);

        // Another call beside it, behind a message that no build has and behind notices that hold no moment.
        await relay.SendAsync("""{"jsonrpc":"2.0","method":"browserai/of-another-build","params":{"requestId":"passed-on","at":0}}""");

        foreach (var odd in new[] { "\"0\"", "0.5", "-1", "[0]", "99999999999999999999" })
        {
            await relay.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"browserai/arrived\",\"params\":{\"requestId\":\"passed-on\",\"at\":" + odd + "}}");
        }

        await rig.SendSlowAsync(relay, "passed-on", directory, Snapshot);

        rig.Clock.Advance(TimeSpan.FromSeconds(15) - TimeSpan.FromMilliseconds(1));
        await Assert.That(await FramesBeforeABarrierAsync(relay)).IsEmpty().Because("the call was answered before its 45 seconds were over");
        rig.Clock.Advance(TimeSpan.FromMilliseconds(1));

        var (held, _) = await relay.AnswerToAsync("held");

        await Assert.That((int?)JsonNode.Parse(held.ToolText)!["runningSeconds"]).IsEqualTo(45);
        await Assert.That(await FramesBeforeABarrierAsync(relay)).IsEmpty().Because("a call with no moment that can be read was answered on the other's time");

        rig.Clock.Advance(TimeSpan.FromSeconds(30));

        await Assert.That((int?)JsonNode.Parse((await relay.AnswerToAsync("passed-on")).Answer.ToolText)!["runningSeconds"]).IsEqualTo(45);
    }

    /// <summary>
    /// A busy PC can let this process stand still between any two of its steps, also while it takes a call up. What goes by
    /// then counts once.
    /// </summary>
    [Test]
    public async Task ACallsAgeIsReadInOnePieceWhateverGoesByWhileItIsTakenUp()
    {
        const string Said = "the result itself";

        var clock = ManualClock.RunningFor(TimeSpan.FromHours(1));
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: await RigSessionEnvironment.CreateAsync(clock: clock));

        var began = new TaskCompletionSource<CallInHand>(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = AskOf(9001, SessionToolSurface.CatchUp, rig.Session!);

        // Thirty seconds in the relay, and five more while the call is taken up here.
        rig.Proxy.Connection.ReachedTheRelay(request.Id, new RelayArrival((clock.AwakeTimestamp() / TimeSpan.TicksPerMillisecond) - 30_000, Number: 1));
        rig.Proxy.Connection.Arrived(request);
        clock.AtTheNextReading(() => clock.Advance(TimeSpan.FromSeconds(5)));

        var served = rig.Host.SlowCalls.ServeAsync(
            rig.Proxy.Connection,
            rig.Server,
            request,
            async (call, _) =>
            {
                began.SetResult(call);
                await goOn.Task;
                await call.AnswerAsync(CallAnswer.Text(Said, isError: false));
            },
            CancellationToken.None);

        try
        {
            var call = await began.Task.WaitAsync(TestDefaults.InProcessHang);

            await Assert.That(call.SinceItCame()).IsEqualTo(TimeSpan.FromSeconds(35));
            clock.Advance(TimeSpan.FromSeconds(7));
            await Assert.That(call.IsLate).IsFalse().Because("the call was said to be still running 42 seconds after it came");
        }
        finally
        {
            goOn.SetResult();
        }

        await served.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(TextOf((await rig.Client.AwaitAsync(9001, "tools/call")).Result!)).IsEqualTo(Said);
    }

    /// <summary>
    /// The relay says a moment and the background compares it with its own clock, so both have to read one clock of the
    /// PC. This process reads what Windows counts for every process: the time awake since Windows started.
    /// </summary>
    [Test]
    public async Task TheClockThatARelayTellsAMomentOnIsWindowsOwnAndTheSameInEveryProcess()
    {
        // Windows moves the one it hands out only at a tick of its timer, so the two can differ by a tick.
        var tick = TimeSpan.FromMilliseconds(16).Ticks;

        await Assert.That(QueryUnbiasedInterruptTime(out var before)).IsTrue();
        var read = AwakeClock.OfThisPc.GetTimestamp();
        await Assert.That(QueryUnbiasedInterruptTime(out var after)).IsTrue();

        await Assert.That(read).IsBetween((long)before - tick, (long)after + tick);
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool QueryUnbiasedInterruptTime(out ulong ticks);

    /// <summary>
    /// An app may send the calls of one turn without waiting in between, and a click has to come before the typing
    /// after it. No call waits for the answer of the one before, and a refused one among them holds nobody up.
    /// </summary>
    [Test]
    public async Task TheCallsOfASessionReachItsBrowserInTheOrderTheyCame()
    {
        const int Calls = 50;

        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "in-order");
        var sent = new List<string>();

        for (var call = 0; call < Calls; call++)
        {
            var url = string.Create(CultureInfo.InvariantCulture, $"data:text/html,{call}");

            if (call % 10 is 5)
            {
                await relay.SendAsync(Call($"refused-{url}", directory, "browser_of_no_version"));
            }

            sent.Add(url);
            await relay.SendAsync(Call(url, directory, Navigate, url));
        }

        await WaitUntilAsync(() => rig.Received(Navigate) is Calls, "not every call reached the session's browser server");
        await Assert.That(string.Join('\n', AddressesAt(rig.Sessions.SessionChildren.Single()))).IsEqualTo(string.Join('\n', sent));
    }

    /// <summary>
    /// A call holds up the calls behind it to its own session, and those of no other. One that is cancelled while it
    /// waits lets the next one go, and that one still waits for the first.
    /// </summary>
    [Test]
    public async Task ACallWaitsForItsOwnSessionsCallsOnlyAndACancelledOneGivesUpItsTurn()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var held = await rig.OpenAsync(relay, "held");
        var other = await rig.OpenAsync(relay, "other");
        var child = rig.Sessions.SessionChildren[0];

        using (var writer = SqliteDatabase.OpenForWriting(SessionPath.For(held).DataFile))
        {
            // Holds the store's write lock, so the first call waits with its row and has not been sent.
            writer.Execute("BEGIN IMMEDIATE;");

            await relay.SendAsync(Call("held-1", held, Navigate, "data:text/html,1"));
            await relay.SendAsync(Call("held-2", held, Navigate, "data:text/html,2"));
            await relay.SendAsync(Call("held-3", held, Navigate, "data:text/html,3"));
            await WaitUntilAsync(() => rig.Slow.Running is 3, "the three calls never began");

            // The cancel has to be through before the first call goes, or the second gets its turn after all.
            await relay.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"held-2","reason":"the suite"}}""");
            await WaitUntilAsync(() => rig.Slow.Running is 2, "the cancelled call never gave up its turn");

            await rig.SendSlowAsync(relay, "other-1", other, Snapshot);
            await Assert.That(AddressesAt(child)).IsEmpty().Because("a call went out before the one that came first");

            writer.Execute("COMMIT;");
        }

        await WaitUntilAsync(() => rig.Received(Navigate) is 2, "a call behind a cancelled one never reached the session's browser server");
        await Assert.That(string.Join('\n', AddressesAt(child))).IsEqualTo("data:text/html,1\ndata:text/html,3");
    }

    /// <summary>
    /// A call that is held back once goes through when it is made again, because its caller has read why. When the
    /// warning is fetched on another connection, that one has read it, and the one that made the call has not.
    /// </summary>
    [Test]
    public async Task AWarningThatAnotherConnectionFetchedCountsForThatOne()
    {
        await using var rig = await SlowRig.StartAsync();
        using var other = await rig.Background.ConnectARelayAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "warned");
        string value;

        using (var writer = SqliteDatabase.OpenForWriting(SessionPath.For(directory).DataFile))
        {
            // The store's write lock keeps the resume at its row in the session's record, and so past the bound.
            writer.Execute("BEGIN IMMEDIATE;");

            var armed = rig.Clock.TimersCreated;

            await relay.SendAsync(Request("held", Resume(directory)));
            await WaitUntilAsync(() => rig.Clock.TimersCreated > armed, "the resume's bound was never armed");
            rig.Clock.Advance(RelayConstants.AnswerWithin);
            value = ValueIn((await relay.AnswerToAsync("held")).Answer);

            writer.Execute("COMMIT;");
        }

        await Assert.That((await FetchAsync(other, "fetch", value)).Answer.ToolText).StartsWith(SettingsHoldBack.HeldBackOnce);

        var again = await relay.RequestAsync("tools/call", Resume(directory));

        await Assert.That(again.ToolText).StartsWith(SettingsHoldBack.HeldBackOnce).Because("a caller that never read the warning was taken for one that had");

        // The session is free once its client has gone.
        relay.Dispose();
        await WaitUntilAsync(() => rig.Background.Host.Sessions.Find(directory) is null, "the session was never let go");

        var through = await other.RequestAsync("tools/call", Resume(directory));

        await Assert.That(through.IsToolError).IsFalse().Because(through.ToolText);
    }

    /// <summary>
    /// The relay can have answered a call itself by the time its warning comes, and its client then never reads that. Such
    /// a warning was not given, so the same call is held back again.
    /// </summary>
    [Test]
    public async Task AWarningThatDidNotReachTheClientIsGivenAgain()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "not-warned");

        relay.ReceivesResults = false;
        await relay.SendAsync(Request("dropped", Resume(directory)));
        await Assert.That((await relay.AnswerToAsync("dropped")).Answer.ToolText).StartsWith(SettingsHoldBack.HeldBackOnce);
        await relay.SendAsync(BackgroundPipeClient.ResultReceived("\"dropped\"", received: false));
        _ = await FramesBeforeABarrierAsync(relay);

        relay.ReceivesResults = true;

        var again = await relay.RequestAsync("tools/call", Resume(directory));

        await Assert.That(again.ToolText).StartsWith(SettingsHoldBack.HeldBackOnce).Because("a warning that no client read was taken for one that was given");

        var through = await relay.RequestAsync("tools/call", Resume(directory));

        await Assert.That(through.IsToolError).IsFalse().Because(through.ToolText);
    }

    /// <summary>
    /// After <c>still_running</c> the request has its answer, so a cancel of it has nothing left to end.
    /// </summary>
    [Test]
    public async Task ACancelBeforeTheBoundEndsTheCallAndOneAfterItReachesNothing()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "cancels");
        var child = rig.Sessions.SessionChildren.Single();

        await rig.SendSlowAsync(relay, "before", directory, Snapshot);
        await relay.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"before","reason":"the suite"}}""");
        await WaitUntilAsync(() => Cancels(child) is 1, "a cancel before the bound never reached the browser's server");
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
    /// <c>still_running</c> does not carry the reminder, because going back to no window would end the call. The
    /// result carries it when the window is up at the moment it is handed over.
    /// </summary>
    [Test]
    public async Task TheReminderOfAVisibleWindowStandsBehindTheResultAndNotBehindStillRunning()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "visible", headed: true);
        var said = await rig.AnsweredSlowAsync(relay, "slow-1", directory, Navigate);
        var afterwards = await rig.GoSlowAsync(relay, "slow-2", directory, Snapshot);

        // The browser is up, and so is the window; the answer is one block and says nothing of it.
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

    [Test]
    public async Task ASlowCallHoldsTheCountdownAndAnUpdateWhileItsClientIsThere()
    {
        await using var rig = await SlowRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "held");
        _ = await rig.GoSlowAsync(relay, "slow-1", directory, Navigate);

        await Assert.That(rig.Background.OnlyRelay().CallInFlight).IsTrue().Because("still_running was counted as the end of the call");

        // The relay no longer holds a call, so its own answer says that it could end.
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

        // Three hours in which nobody asked for the result: the client that made the call is still there.
        rig.Clock.Advance(SessionTimes.ResultKeptFor * 3);

        var session = rig.Background.Host.Sessions.Find(directory)!;

        await Assert.That(session.Closed).IsNull();
        await Assert.That(session.Idle!.ClosesAt).IsNull().Because("the countdown runs under a call");

        var told = rig.Background.Changes;

        rig.Release(Navigate);
        await WaitUntilAsync(() => !rig.Background.OnlyRelay().CallInFlight, "the call is done and is still counted");
        await WaitUntilAsync(() => rig.Background.Changes > told, "nothing told the update that the call had ended");
        await WaitUntilAsync(() => session.Idle!.ClosesAt is not null, "the call is done and the countdown does not run");
    }

    /// <summary>After that hour the session's own countdown runs out, and closing the browser ends the call.</summary>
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
        await WaitUntilAsync(() => session.IsDetached, "the session still counts as driven by a client that went");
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

        // The hour is over, and the session's own idle time starts.
        rig.Clock.AdvanceTicks(ManualClock.OneTick);
        await Assert.That(session.Idle!.ClosesAt).IsNotNull();

        rig.Clock.Advance(session.Idle!.Period);
        await WaitUntilAsync(() => rig.Background.Host.Sessions.HeldCount is 0, "nobody is there, nobody asked for an hour, the countdown ran out, and the session is held");
        await SlowRig.SettledAsync(directory, Navigate, SessionStore.Failed);

        var ended = await next.RequestAsync("tools/call", Wait(value));

        await Assert.That(ended.Error?["message"]?.GetValue<string>()).IsEqualTo(SessionErrors.BrowserServerEndedDuringTheCall(Navigate, directory));
    }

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

    private static string ValueIn(WireFrame answer) =>
        JsonNode.Parse(answer.ToolText) is JsonObject said && (string?)said["status"] is "still_running"
            ? (string?)said["call"] ?? throw new InvalidOperationException($"The answer carries no value: {answer.Text}")
            : throw new InvalidOperationException($"The answer is not still_running: {answer.Text}");

    private static string FrameOf(string id, string result) => $$"""{"jsonrpc":"2.0","id":"{{id}}","result":{{result}}}""";

    /// <summary>Everything that the background sent before it answered a request made now.</summary>
    private static async Task<List<WireFrame>> FramesBeforeABarrierAsync(BackgroundPipeClient relay)
    {
        var id = $"barrier-{Guid.NewGuid():N}";

        await relay.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "ping" }.ToJsonString());

        return (await relay.AnswerToAsync(id)).Before;
    }

    /// <summary>The address of every <see cref="Navigate"/> that a session's browser server was asked for, in the order it read them.</summary>
    private static List<string> AddressesAt(FakePlaywrightChild child) =>
        [.. child.FramesReceived
            .Select(frame => JsonNode.Parse(frame)!["params"])
            .Where(asked => (string?)asked?["name"] is Navigate)
            .Select(asked => (string)asked!["arguments"]!["url"]!)];

    private static async Task<(WireFrame Answer, List<WireFrame> Before)> FetchAsync(BackgroundPipeClient relay, string id, string value)
    {
        await relay.SendAsync(WaitCall(id, value));
        return await relay.AnswerToAsync(id);
    }

    /// <summary>
    /// Hands over a call whose work begins only once its caller has read <c>still_running</c>, and returns it when
    /// its result is there.
    /// </summary>
    private static async Task<CallInHand> TurnedLateAsync(McpTestHarness rig, ManualClock clock, JsonRpcRequest request, Func<CallInHand, Task> work)
    {
        var begins = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handed = new TaskCompletionSource<CallInHand>(TaskCreationOptions.RunContinuationsAsynchronously);

        rig.Proxy.Connection.Arrived(request);

        // The bound is armed before the work begins, so the clock may move once the work has the call.
        var served = rig.Host.SlowCalls.ServeAsync(
            rig.Proxy.Connection,
            rig.Server,
            request,
            async (call, _) =>
            {
                handed.SetResult(call);
                await begins.Task;
                await work(call);
            },
            CancellationToken.None);

        var late = await handed.Task.WaitAsync(TestDefaults.InProcessHang);

        clock.Advance(RelayConstants.AnswerWithin);
        await served.WaitAsync(TestDefaults.InProcessHang);
        begins.SetResult();
        _ = await late.Ready.WaitAsync(TestDefaults.InProcessHang);

        return late;
    }

    /// <summary>A call as the background's pump hands it over, with an id that the rig's client does not come to.</summary>
    private static JsonRpcRequest AskOf(long id, string tool, string directory) => new()
    {
        Id = new RequestId(id),
        Method = RequestMethods.ToolsCall,
        Params = JsonNode.Parse(Call("not used", directory, tool))!["params"]!.DeepClone(),
    };

    private static JsonObject Destroy(string directory) => new()
    {
        ["name"] = SessionToolSurface.Destroy,
        ["arguments"] = new JsonObject { ["directory"] = directory, ["why"] = "the suite deleting a session" },
    };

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

    /// <summary>A resume that asks for one setting that <see cref="Init"/> does not.</summary>
    private static JsonObject Resume(string directory) => new()
    {
        ["name"] = SessionToolSurface.Resume,
        ["arguments"] = new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite asking for another setting",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = true,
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

    /// <summary>What <see cref="Call"/> asks of <see cref="Navigate"/>, with another reason and in another order.</summary>
    private static string Repeat(string id, string directory) =>
        Request(id, new JsonObject
        {
            ["name"] = Navigate,
            ["arguments"] = new JsonObject { ["url"] = Page, ["why"] = "the suite sending the same call again", ["session"] = directory },
        });

    /// <summary>
    /// A browser server that numbers its answers, in the order in which it gives them. With one answer for every call, a
    /// test cannot tell whose result it got.
    /// </summary>
    private static FakeToolBehaviour NumberedAnswers()
    {
        var given = 0;

        return new FakeToolBehaviour { RawResultFor = _ => RawAnswerNumber(Interlocked.Increment(ref given)) };
    }

    private static string RawAnswerNumber(int number) =>
        $$"""{"content":[{"type":"text","text":"answer {{number}}"}],"isError":false}""";

    /// <summary>A result with the sentence behind it that a repeat reads.</summary>
    private static string OfTheCallBefore(string result) =>
        Encoding.UTF8.GetString(VisibleWindowReminder.After(Encoding.UTF8.GetBytes(result), CallAnswer.OfTheCallBefore)!);

    /// <summary>
    /// A background on the test's own clock, whose sessions hold every call of the two tools until the test lets
    /// that tool go.
    /// </summary>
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
            var rig = new SlowRig(ManualClock.RunningFor(TimeSpan.FromHours(1)));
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

        /// <summary>What a relay says right before a call: when it had come, so long ago.</summary>
        public string ReachedTheRelay(string id, TimeSpan ago) => new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = "browserai/arrived",
            ["params"] = new JsonObject { ["requestId"] = id, ["at"] = (Clock.AwakeTimestamp() - ago.Ticks) / TimeSpan.TicksPerMillisecond },
        }.ToJsonString();

        /// <summary>Makes a call and waits until the session's browser server has it.</summary>
        public async Task SendSlowAsync(BackgroundPipeClient relay, string id, string directory, string tool)
        {
            var before = Received(tool);

            await relay.SendAsync(Call(id, directory, tool));
            await WaitUntilAsync(() => Received(tool) > before, $"'{tool}' never reached the session's browser server");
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

        /// <summary>
        /// Waits until so many requests wait for a result, each with its own bound running. Only then may the clock
        /// move.
        /// </summary>
        public Task WaitIsArmedAsync(int waiting = 1) =>
            WaitUntilAsync(() => Slow.Waiting == waiting, $"{waiting} request(s) should wait for a result, and that many never did");

        public Task IsReadyAsync(string value) =>
            WaitUntilAsync(() => Slow.IsReady(value), "the work is done and its result is not there");

        /// <summary>
        /// Waits until so many values are left. A result is let go of only after its answer was written, so its caller
        /// can read that answer a moment before the value is gone.
        /// </summary>
        public Task KeepsAsync(int values, string whatWentWrong) =>
            WaitUntilAsync(() => Slow.Count == values, whatWentWrong);

        /// <summary>Waits until a tool's row in the session's record says how it ended.</summary>
        public static async Task SettledAsync(string directory, string tool, string outcome)
        {
            var says = string.Empty;

            if (!await WaitForAsync(async () => (says = (await RecordedSession.LogOfAsync(directory)).Last(entry => entry.Tool == tool).Outcome) == outcome))
            {
                throw new TimeoutException($"The row of '{tool}' says '{says}' and not '{outcome}'.");
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Background.DisposeAsync();
            await Sessions.DisposeAsync();
        }

        public int Received(string tool) =>
            Sessions.SessionChildren.Sum(child => child.ToolCallsReceived.Count(received => received == tool));
    }
}
