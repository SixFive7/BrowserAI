// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The relay engine, in this process, against a hand-written client and hand-written backgrounds,
/// on a clock the tests move.
/// </summary>
/// <remarks>
/// Every test drives the whole engine through its two streams and asserts on the frames that come
/// out. The handshake is the product's own <see cref="SdkHandshake"/>. Each sentence of
/// <see cref="RelayErrors"/> has to be provoked by at least one test, which
/// <see cref="EveryRelayErrorsRowWasProvokedByAnArmAbove"/> checks.
/// </remarks>
internal sealed partial class RelayTests
{
    /// <summary>The rows the tests have matched, gathered for the census.</summary>
    private static readonly HashSet<string> Provoked = [with(StringComparer.Ordinal)];

    private static readonly Lock CensusGate = new();

    /// <summary>
    /// <c>initialize</c> is answered at the revision the client asked for, and at the newest that has an
    /// <c>initialize</c> when BrowserAI does not have that one. A client whose library knows only an older revision
    /// ends the connection when it gets another.
    /// </summary>
    /// <remarks>
    /// All on one connection, because a client may open again, and each answer goes by the last <c>initialize</c>.
    /// <c>2026-07-28</c> has none: a client that asks for it with <c>initialize</c> is told of the newest that has.
    /// </remarks>
    [Test]
    public async Task InitializeIsAnsweredAtTheRevisionTheClientAskedFor()
    {
        await using var rig = RelayRig.Start();

        (string Asked, string Answered)[] revisions =
        [
            ("\"2025-06-18\"", "2025-06-18"),
            ("\"2024-11-05\"", "2024-11-05"),
            ("\"2025-03-26\"", "2025-03-26"),
            ("\"2025-11-25\"", "2025-11-25"),
            ("\"2026-07-28\"", "2025-11-25"),
            ("\"1900-01-01\"", "2025-11-25"),
        ];

        foreach (var (asked, answered) in revisions)
        {
            await rig.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":" + asked
                + ",\"capabilities\":{},\"clientInfo\":{\"name\":\"an-older-app\",\"version\":\"1\"}}}");

            var answer = await rig.NextAsync();

            await Assert.That(Json.Text(answer.Result, "protocolVersion")).IsEqualTo(answered).Because(asked);
            await Assert.That(Json.Text(answer.Result, "instructions")).IsEqualTo(ServerInstructions.Text).Because(asked);

            await rig.SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await rig.SendAsync("""{"jsonrpc":"2.0","id":"p1","method":"ping"}""");
            await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("p1").Because(asked);

            await Assert.That((await rig.ListAsync()).Result!["tools"]).IsNotNull().Because(asked);
        }
    }

    /// <summary>
    /// <c>initialize</c>, <c>tools/list</c>, <c>ping</c> and the rest of what needs no background are
    /// answered at once with no background at all, so a client's first turn has the tools.
    /// </summary>
    [Test]
    public async Task TheHandshakeTheListAndPingAreAnsweredWithNoBackgroundAtAll()
    {
        await using var rig = RelayRig.Start();

        var initialize = await rig.InitializeAsync(KnownClients.ClaudeCode, "2.1.290");
        var result = initialize.Result!;

        await Assert.That(initialize.IdText).IsEqualTo("0");
        await Assert.That(Json.Text(result["serverInfo"], "name")).IsEqualTo("BrowserAI");
        await Assert.That(Json.Text(result["serverInfo"], "version")).IsEqualTo(BuildVersion.Current);
        await Assert.That(Json.Text(result, "instructions")).IsEqualTo(ServerInstructions.Text);
        await Assert.That(Json.Text(result, "protocolVersion")).IsEqualTo(TestDefaults.CallerProtocolVersion);
        await Assert.That(result["capabilities"]?["tools"]).IsNotNull();
        await Assert.That(result["capabilities"]!.AsObject().ContainsKey("logging")).IsFalse();

        // notifications/initialized is swallowed: the next frame is the list's answer.
        var list = await rig.ListAsync();

        await Assert.That(list.IdText).IsEqualTo("list-1");
        await Assert.That(Json.Same(list.Result, RelayRig.ToolList())).IsTrue();

        await rig.SendAsync("""{"jsonrpc":"2.0","id":"p1","method":"ping"}""");
        var pong = await rig.NextAsync();

        await Assert.That(pong.IdText).IsEqualTo("p1");
        await Assert.That(Json.Same(pong.Result, new JsonObject())).IsTrue();

        // Every other request is the SDK's to answer, and these two are methods nothing serves.
        await rig.SendAsync("""{"jsonrpc":"2.0","id":"r1","method":"resources/list"}""");
        var resources = await rig.NextAsync();

        await Assert.That(resources.IdText).IsEqualTo("r1");
        await Assert.That((int?)resources.Error?["code"]).IsEqualTo(-32601);

        await rig.SendAsync("""{"jsonrpc":"2.0","id":"u1","method":"no/such-method"}""");
        var unknown = await rig.NextAsync();

        await Assert.That(unknown.IdText).IsEqualTo("u1");
        await Assert.That((int?)unknown.Error?["code"]).IsEqualTo(-32601);

        // No background was reached and none was asked about.
        await rig.SettledAsync();
        await Assert.That(rig.Finder.Explained.Count).IsEqualTo(0);
    }

    /// <summary>
    /// A frame that is not a JSON-RPC message is answered with a parse error when its id can be found,
    /// and nothing is passed on.
    /// </summary>
    [Test]
    public async Task AFrameThatIsNotJsonRpcIsAnsweredWithAParseError()
    {
        await using var rig = RelayRig.Start();
        _ = await rig.InitializeAsync();

        // Cut off inside a string, so no JSON reader gets past it; the id comes first.
        await rig.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"broken");
        var answer = await rig.NextAsync();

        await Assert.That(answer.IdText).IsEqualTo("5");
        await Assert.That((int?)answer.Error?["code"]).IsEqualTo(-32700);

        Match(Json.Text(answer.Error, "message") ?? string.Empty, nameof(RelayErrors.UnreadableFrame), RelayErrors.UnreadableFrame());
    }

    /// <summary>
    /// A frame whose method, id or tool name is half of a surrogate pair ends no relay.
    /// </summary>
    /// <remarks>
    /// It is legal JSON, and JavaScript writes such an escape for a string cut in the middle of a
    /// character. .NET parses it and throws only when it is read as a string, with another exception
    /// than the one for a frame that is no JSON.
    /// </remarks>
    [Test]
    public async Task AFrameWhoseNamesAreNoTextEndsNoRelay()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();

        // The method, and the answer it can have: its id is readable after it.
        await rig.SendAsync("""{"jsonrpc":"2.0","method":"\ud83d","id":5}""");
        var answer = await rig.NextAsync();

        await Assert.That(answer.IdText).IsEqualTo("5");
        await Assert.That((int?)answer.Error?["code"]).IsEqualTo(-32700);

        // The id, which nobody can answer to, and a notification.
        await rig.SendAsync("""{"jsonrpc":"2.0","id":"\ud83d","method":"tools/list"}""");
        await rig.SendAsync("""{"jsonrpc":"2.0","method":"\ud83d"}""");
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        // The tool's name: a call like any other to the relay, which reads it for its own sentences
        // alone. After a list, or the relay would ask for one first.
        _ = await rig.ListAsync();

        const string Call = """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"\ud83d","arguments":{}}}""";
        await rig.SendAsync(Call);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(Call);
    }

    /// <summary>
    /// <c>ping</c> is answered by the relay, never passed on, and never counts as activity: a client
    /// that pings an idle server to keep it alive would otherwise hold every update for ever. Any other
    /// message moves the countdown, and the background is told.
    /// </summary>
    [Test]
    public async Task PingIsAnsweredInPlaceNeverPassedOnAndIsNotActivity()
    {
        await using var rig = RelayRig.Start();
        var (background, hello) = await rig.ConnectedAsync();

        await Assert.That(Json.Text(hello.Params, "idleAt")).IsEqualTo(RelayRig.At(TimeSpan.FromMinutes(10)));

        _ = await rig.ListAsync();
        await rig.StepAsync(TimeSpan.FromMinutes(5));

        await rig.SendAsync("""{"jsonrpc":"2.0","id":"p1","method":"ping"}""");
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("p1");

        // The background's next frame answers its own question, so neither the ping nor a report of it
        // went before; and the countdown has not moved.
        await background.SendAsync("""{"jsonrpc":"2.0","id":"r1","method":"browserai/ready-to-end"}""");
        var ready = await background.NextAsync();

        await Assert.That(ready.IdText).IsEqualTo("r1");
        await Assert.That(Json.Text(ready.Result, "idleAt")).IsEqualTo(RelayRig.At(TimeSpan.FromMinutes(10)));

        // A message that is not a ping moves it, and the background hears of it.
        _ = await rig.ListAsync();
        var report = await background.NextAsync();

        await Assert.That(report.Method).IsEqualTo("browserai/activity");
        await Assert.That(Json.Text(report.Params, "idleAt")).IsEqualTo(RelayRig.At(TimeSpan.FromMinutes(15)));
    }

    /// <summary>
    /// Every kind of message the client sends restarts the countdown. When it runs out, the relay only
    /// stops holding updates; it does not end.
    /// </summary>
    [Test]
    public async Task EveryOtherClientMessageRestartsTheCountdownAndItsEndEndsNothing()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        // A notification the client sends of its own accord.
        await rig.StepAsync(TimeSpan.FromMinutes(1));
        const string Roots = """{"jsonrpc":"2.0","method":"notifications/roots/list_changed"}""";
        await rig.SendAsync(Roots);
        await ReportedAsync(background, TimeSpan.FromMinutes(11));
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(Roots);

        // A call.
        await rig.StepAsync(TimeSpan.FromMinutes(1));
        await rig.SendAsync(RelayRig.CallFrame("1"));
        await ReportedAsync(background, TimeSpan.FromMinutes(12));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");
        await background.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"content":[]}}""");
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("1");

        // A cancellation.
        await rig.StepAsync(TimeSpan.FromMinutes(1));
        await rig.SendAsync(RelayRig.CancelFrame("99"));
        await ReportedAsync(background, TimeSpan.FromMinutes(13));
        await Assert.That((await background.NextAsync()).Method).IsEqualTo("notifications/cancelled");

        // An answer to something the background asked the client.
        await rig.StepAsync(TimeSpan.FromMinutes(1));
        await background.SendAsync("""{"jsonrpc":"2.0","id":"bg-1","method":"roots/list"}""");
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("bg-1");
        const string Roots2 = """{"jsonrpc":"2.0","id":"bg-1","result":{"roots":[]}}""";
        await rig.SendAsync(Roots2);
        await ReportedAsync(background, TimeSpan.FromMinutes(14));
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(Roots2);

        // Past the countdown, the relay still answers, and the run goes on.
        await rig.StepAsync(TimeSpan.FromMinutes(11));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await Assert.That((await rig.ListAsync()).IdText).IsEqualTo("list-2");
        await Assert.That(rig.Running.IsCompleted).IsFalse();
    }

    /// <summary>
    /// The first call of a connection that never asked for the tool list is refused once, after a
    /// list-changed notification, and the next is passed on. A second handshake starts the question
    /// again.
    /// </summary>
    /// <remarks>
    /// The rig's record is empty here. A client whose record names this relay's own list is let
    /// through: <see cref="AClientThatListedThisSameListThroughAnEarlierRelayHasItsFirstCallPassedOn"/>.
    /// </remarks>
    [Test]
    public async Task TheFirstCallOfAConnectionThatNeverListedIsRefusedOnce()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync(KnownClients.ClaudeCode);

        var expected = SessionErrors.ToolListPredatesThisServer(
            "browser_navigate",
            RelayRig.Facts.Build,
            KnownClients.ClaudeCode,
            ToolSignatures.From(RelayRig.ToolList()));

        await rig.SendAsync(RelayRig.CallFrame("1"));

        await Assert.That((await rig.NextAsync()).Method).IsEqualTo("notifications/tools/list_changed");

        var refused = await rig.NextAsync();

        await Assert.That(refused.IdText).IsEqualTo("1");
        await Assert.That(refused.IsToolError).IsTrue();
        await Assert.That(refused.ToolText).IsEqualTo(expected);

        // Once: the next call goes through, and it is the first thing the background has been sent
        // since its greeting.
        var second = RelayRig.CallFrame("2");
        await rig.SendAsync(second);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(second);

        // A second handshake on the same connection asks the question again.
        await rig.SendAsync(RelayRig.InitializeFrame(KnownClients.ClaudeCode, "2.1.290").Replace("\"id\":0", "\"id\":\"again\"", StringComparison.Ordinal));
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("again");

        await rig.SendAsync(RelayRig.CallFrame("3"));
        await Assert.That((await rig.NextAsync()).Method).IsEqualTo("notifications/tools/list_changed");
        await Assert.That((await rig.NextAsync()).ToolText).IsEqualTo(expected);

        var fourth = RelayRig.CallFrame("4");
        await rig.SendAsync(fourth);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(fourth);
    }

    /// <summary>
    /// A call and its answer pass byte for byte, and so does everything the background sends that is
    /// not the relay's own.
    /// </summary>
    [Test]
    public async Task CallsAnswersAndTheBackgroundsOwnTrafficPassByteForByte()
    {
        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        // Spacing and escapes a re-serialiser would change.
        const string Call = """{ "jsonrpc" : "2.0", "id":7,"method":"tools/call","params":{"name":"browser_navigate","arguments":{"url":"https://example.invalid/café"}}}""";
        await rig.SendAsync(Call);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(Call);

        const string Progress = """{"jsonrpc":"2.0","method":"notifications/progress","params":{"progressToken":7, "progress":1}}""";
        await background.SendAsync(Progress);
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(Progress);

        const string Answer = """{"jsonrpc":"2.0","id":7,"result":{"content":[{"type":"text","text":"Page URL: `x` it's café"}]} }""";
        await background.SendAsync(Answer);
        await Assert.That(SameBytes((await rig.NextAsync()).Bytes, Answer)).IsTrue();

        // A request the background makes of the client, and the client's answer.
        const string Ask = """{"jsonrpc":"2.0","id":"bg-1","method":"roots/list"}""";
        await background.SendAsync(Ask);
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(Ask);

        const string Reply = """{"jsonrpc":"2.0","id":"bg-1","result":{"roots":[]}}""";
        await rig.SendAsync(Reply);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(Reply);

        // A cancellation of a call in flight goes on as it was written.
        await rig.SendAsync(RelayRig.CallFrame("8"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("8");

        var cancel = RelayRig.CancelFrame("8");
        await rig.SendAsync(cancel);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(cancel);

        // What is the relay's own stops at the relay: a notification and a request under its prefix,
        // and an answer to an id of its own. The marker after them is the first thing the client sees.
        await background.SendAsync("""{"jsonrpc":"2.0","method":"browserai/something-new","params":{}}""");
        await background.SendAsync("""{"jsonrpc":"2.0","id":"q1","method":"browserai/what-is-this"}""");
        await background.SendAsync(Frames.Empty(RelayWire.IdPrefix + "nothing"));

        const string Marker = """{"jsonrpc":"2.0","method":"notifications/progress","params":{"progressToken":"marker","progress":2}}""";
        await background.SendAsync(Marker);
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(Marker);

        var unknown = await background.NextAsync();

        await Assert.That(unknown.IdText).IsEqualTo("q1");
        await Assert.That((int?)unknown.Error?["code"]).IsEqualTo(-32601);
    }

    /// <summary>The relay's numbers, each held against the limit it comes from.</summary>
    /// <remarks>
    /// DeepSeek Harness gives a call up after 60 s, so every call has an answer after 45 s, and a held
    /// call is a call. The hang bound is half of the 300 s Codex allows a tool call.
    /// </remarks>
    [Test]
    public async Task TheRelaysNumbersAreTheDecidedOnes()
    {
        var codexToolCallLimit = TimeSpan.FromSeconds(300);

        await Assert.That(RelayConstants.AnswerWithin).IsEqualTo(TimeSpan.FromSeconds(45));
        await Assert.That(RelayConstants.AnswerWithin + RelayConstants.AnswerMargin).IsEqualTo(ClientLimits.DeepSeekHarnessToolCall);
        await Assert.That(RelayConstants.AnswerGrace).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(RelayConstants.SilentAfter).IsEqualTo(TimeSpan.FromSeconds(20));
        await Assert.That(RelayConstants.HoldBound).IsEqualTo(RelayConstants.AnswerWithin);
        await Assert.That(RelayConstants.HangBound).IsEqualTo(codexToolCallLimit / 2);
        await Assert.That(RelayConstants.ProbeInterval).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(RelayConstants.LookWhileHolding).IsEqualTo(TimeSpan.FromMilliseconds(100));
        await Assert.That(RelayConstants.LookWhileIdle).IsEqualTo(TimeSpan.FromSeconds(2));
        await Assert.That(RelayConstants.IdleCountdown).IsEqualTo(TimeSpan.FromMinutes(10));
        await Assert.That(RelayConstants.ActivityReportGap).IsEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(RelayConstants.ToolListTimeToLive).IsEqualTo(TimeSpan.Zero);
    }

    /// <summary>
    /// The handshake is the SDK's own server, built from the options every caller-facing server of the
    /// product is built from, and it refuses the two methods it must never see.
    /// </summary>
    [Test]
    public async Task TheHandshakeIsTheSdksOwnAndNeverSeesTheToolMethods()
    {
        await using var handshake = SdkHandshake.Start();
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        var initialize = new WireFrame((await handshake.AnswerAsync(Utf8(RelayRig.InitializeFrame("BrowserAI.RelayTests", "1.0")), hang.Token))!);

        await Assert.That(Json.Text(initialize.Result, "protocolVersion")).IsEqualTo(TestDefaults.CallerProtocolVersion);
        await Assert.That(Json.Text(initialize.Result?["serverInfo"], "name")).IsEqualTo(BrowserProxy.CallerFacingOptions().ServerInfo!.Name);
        await Assert.That(initialize.Result!["capabilities"]!.AsObject().ContainsKey("logging")).IsFalse();

        await Assert.That(await handshake.AnswerAsync(Utf8("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""), hang.Token)).IsNull();

        // server/discover is answered, whatever the SDK and the options say to it.
        var discover = new WireFrame((await handshake.AnswerAsync(Utf8("""{"jsonrpc":"2.0","id":"d1","method":"server/discover","params":{}}"""), hang.Token))!);

        await Assert.That(discover.IdText).IsEqualTo("d1");
        await Assert.That(discover.Result is not null || discover.Error is not null).IsTrue();

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => handshake.AnswerAsync(Utf8("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}"""), hang.Token));
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => handshake.AnswerAsync(Utf8(RelayRig.CallFrame("3")), hang.Token));
    }

    /// <summary>
    /// The server that answers at <c>2026-07-28</c> is the SDK's own as well, never sees the methods
    /// the relay answers, a subscription among them, and refuses one it is handed to refuse without
    /// keeping it open.
    /// </summary>
    /// <remarks>
    /// The SDK's own handler of <c>subscriptions/listen</c> answers only when the subscription ends, and
    /// the relay's loop waits for each answer in turn, so one that reached it would stop the relay.
    /// </remarks>
    [Test]
    public async Task TheServerForTheNewRevisionNeverSeesWhatTheRelayAnswersAndKeepsNothingOpen()
    {
        await using var handshake = SdkHandshake.Start();
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        var discover = new WireFrame((await handshake.AnswerModernAsync(Utf8(NewFrame("1", "server/discover")), hang.Token))!);

        await Assert.That(discover.Result?["supportedVersions"]?.ToJsonString()).IsEqualTo($"[\"{NewRevision}\"]").Because(discover.Text);

        string[] routed = [NewFrame("2", "tools/list"), NewCall("3"), NewFrame("4", "subscriptions/listen", "\"notifications\":{},")];

        foreach (var frame in routed)
        {
            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => handshake.AnswerModernAsync(Utf8(frame), hang.Token));
        }

        var refused = new WireFrame(await handshake.RefuseAsync(Utf8(NewFrame("5", "subscriptions/listen", "\"notifications\":{\"toolsListChanged\":true},")), hang.Token));

        await Assert.That((int?)refused.Error?["code"]).IsEqualTo(-32602).Because(refused.Text);
    }

    /// <summary>The census: every row of <see cref="RelayErrors"/> was provoked by a test above.</summary>
    [Test]
    [DependsOn(nameof(AFrameThatIsNotJsonRpcIsAnsweredWithAParseError))]
    [DependsOn(nameof(AHeldCallIsAnsweredAtItsDeadlineWithWhatTheFinderSaysAndNotATickBefore))]
    [DependsOn(nameof(ACrashIsAnsweredAtOnceAndSoIsEveryCallHeldBeforeIt))]
    [DependsOn(nameof(ARefusedRootIsAnsweredAtOnceWithWhatWasRefusedAndItsRemedy))]
    [DependsOn(nameof(AnEndItsOwnVersionCannotReadIsABugAnsweredAtOnce))]
    [DependsOn(nameof(AnEndAnotherVersionWroteIsHeldAndNamedByThatVersionAtTheDeadline))]
    [DependsOn(nameof(ABuildThatIsNotInstalledIsAnsweredAtOnce))]
    [DependsOn(nameof(AnotherAccountsPipeIsAnsweredAtOnceWithWhoseItIs))]
    [DependsOn(nameof(AnInstallingUpdateIsAnsweredAtOnceInEachClientsWords))]
    [DependsOn(nameof(ARefusedGreetingAnswersTheHeldCallsAndTheRelayLooksAgain))]
    [DependsOn(nameof(APipeThatClosesUnderACallAnswersItWithWhatTheFinderSays))]
    [DependsOn(nameof(AHungBackgroundIsReportedAfterTheHangBoundAndAnsweringAProbeClearsIt))]
    [DependsOn(nameof(TheCommitAnswersWhatTheRelayHeldWithTheUpdateSentenceAndEndsIt))]
    [DependsOn(nameof(ACommitWithNowCutsOffACallInFlight))]
    [DependsOn(nameof(ACallASilentBackgroundNeverAnswersIsAnsweredAtTheBound))]
    [DependsOn(nameof(ACallAnUpdateAgreementHoldsIsAnsweredAtTheBoundAsNotRun))]
    [DependsOn(nameof(AHeldCallWhoseReasonIsNotThereInTimeIsAnsweredWithoutIt))]
    [DependsOn(nameof(AProcessWithNoPipeIsAPersonsToEndOnlyOnceItIsOldEnough))]
    [DependsOn(nameof(AHeldCallWhoseDeadlineComesDuringTheGreetingIsAnsweredAsNotRunAndNotAsAHang))]
    [DependsOn(nameof(ARequestWithAnIdThatIsNoStringAndNo64BitIntegerIsRefused))]
    public async Task EveryRelayErrorsRowWasProvokedByAnArmAbove()
    {
        var rows = typeof(RelayErrors)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);

        List<string> unprovoked;

        lock (CensusGate)
        {
            unprovoked = [.. rows.Where(row => !Provoked.Contains(row)).Order(StringComparer.Ordinal)];
        }

        await Assert.That(string.Join(Environment.NewLine, unprovoked)).IsEmpty();

        // The count too, so that a row that is deleted because nothing provokes it does not go unseen.
        await Assert.That(rows.Count).IsEqualTo(23);
    }

    /// <summary>Holds that a row came out as the catalogue writes it, and counts it for the census.</summary>
    private static void Match(string observed, string row, string expected)
    {
        if (!string.Equals(observed, expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The condition provoked for {row} did not produce that row.{Environment.NewLine}Expected: {expected}{Environment.NewLine}Observed: {observed}");
        }

        lock (CensusGate)
        {
            _ = Provoked.Add(row);
        }
    }

    /// <summary>
    /// Reads the background's next frame, which must be an activity report with this countdown, given
    /// as time since the clock's start.
    /// </summary>
    private static async Task ReportedAsync(FakeBackground background, TimeSpan idleAt)
    {
        var report = await background.NextAsync();

        await Assert.That(report.Method).IsEqualTo("browserai/activity");
        await Assert.That(Json.Text(report.Params, "idleAt")).IsEqualTo(RelayRig.At(idleAt));
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static bool SameBytes(byte[] observed, string sent) => observed.AsSpan().SequenceEqual(Utf8(sent));

    private static ClientReading Unclassifiable(string? clientName) =>
        throw new InvalidOperationException($"The suite's classifier refuses '{clientName}'.");
}
