// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The relay at MCP revision <c>2026-07-28</c>, where no <c>initialize</c> opens a
/// connection and every request says who sent it and at which revision.
/// </summary>
/// <remarks>
/// <para>
/// <b>What these arms hold is the difference between the two revisions, and that there
/// is no other.</b> A result to a request at <c>2026-07-28</c> carries
/// <c>resultType</c> and the server's own name, and every other byte of it is the byte
/// the same answer has at <c>2025-11-25</c>. Whatever used to hang on
/// <c>initialize</c> hangs on the first request that carries the revision instead: who
/// the client is, the greeting, and the first call before a list.
/// </para>
/// <para>
/// The arms at <c>2025-11-25</c> are the rest of this class and none of them changed,
/// which is what says that an old client sees what it saw.
/// </para>
/// </remarks>
internal sealed partial class RelayTests
{
    /// <summary>The revision whose requests carry their own metadata, spelled here and not read from the product.</summary>
    private const string NewRevision = "2026-07-28";

    private const string RevisionKey = "io.modelcontextprotocol/protocolVersion";
    private const string ClientKey = "io.modelcontextprotocol/clientInfo";
    private const string CapabilitiesKey = "io.modelcontextprotocol/clientCapabilities";
    private const string ServerKey = "io.modelcontextprotocol/serverInfo";
    private const string SubscriptionKey = "io.modelcontextprotocol/subscriptionId";

    private const string ClaudeCode = """{"name":"claude-code","version":"2.1.358"}""";

    /// <summary>What a result at the new revision opens with, for the arms that hold its bytes.</summary>
    private static string Dressed { get; } =
        "\"resultType\":\"complete\",\"_meta\":{\"" + ServerKey + "\":{\"name\":\"BrowserAI\",\"version\":\"" + BuildVersion.Current + "\"}}";

    /// <summary>
    /// Every request a client makes at the new revision before it has a background is
    /// answered at that revision: the opening, the tool list, and the methods the
    /// revision took away.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AClientThatOpensAtTheNewRevisionIsAnsweredAtItWithNoBackgroundAtAll()
    {
        await using var rig = RelayRig.Start();

        await rig.SendAsync(NewFrame("\"probe\"", "server/discover"));
        var discover = await rig.NextAsync();

        await Assert.That(discover.IdText).IsEqualTo("probe");
        await Assert.That(discover.Result?["supportedVersions"]?.ToJsonString()).IsEqualTo($"[\"{NewRevision}\"]").Because(discover.Text);
        await Assert.That(discover.Result!["capabilities"]!.ToJsonString()).IsEqualTo("""{"tools":{"listChanged":true}}""");
        await Assert.That(Json.Text(discover.Result, "instructions")).IsEqualTo(ServerInstructions.Text);
        await Assert.That((int?)discover.Result["ttlMs"]).IsEqualTo(0);
        await Assert.That(Json.Text(discover.Result, "cacheScope")).IsEqualTo("private");
        await IsAtTheNewRevisionAsync(discover);

        // A probe commits nobody: no client has been read and no background looked for.
        await rig.SettledAsync();
        await Assert.That(rig.Classified).IsEmpty();

        await rig.SendAsync(NewFrame("1", "tools/list"));
        var list = await rig.NextAsync();

        await Assert.That(list.IdText).IsEqualTo("1");
        await Assert.That(Json.Same(list.Result!["tools"], RelayRig.ToolList()["tools"])).IsTrue();
        await Assert.That((int?)list.Result["ttlMs"]).IsEqualTo(0);
        await Assert.That(Json.Text(list.Result, "cacheScope")).IsEqualTo("private");
        await IsAtTheNewRevisionAsync(list);

        // Both name the same server.
        await Assert.That(Json.Same(list.Result["_meta"]![ServerKey], discover.Result["_meta"]![ServerKey])).IsTrue();

        // The revision has no ping and no logging, and nothing serves a resource. An
        // error is an error at either revision.
        foreach (var method in new[] { "ping", "logging/setLevel", "resources/list", "no/such-method" })
        {
            await rig.SendAsync(NewFrame("2", method));
            var refused = await rig.NextAsync();

            await Assert.That((int?)refused.Error?["code"]).IsEqualTo(-32601).Because(refused.Text);
            await Assert.That(refused.Json.ContainsKey("result")).IsFalse();
        }
    }

    /// <summary>
    /// An answer of the background's gains what the new revision requires and keeps every
    /// other byte, whatever its result already carries.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnAnswerAtTheNewRevisionGainsItsResultTypeAndKeepsEveryOtherByte()
    {
        (string Sent, string Expected)[] cases =
        [
            // Spacing and escapes a re-serialiser would change.
            ("{ \"content\" : [{\"type\":\"text\",\"text\":\"Page URL: `x` it's \\u0063af\u00e9\"}] }",
                "{" + Dressed + ", \"content\" : [{\"type\":\"text\",\"text\":\"Page URL: `x` it's \\u0063af\u00e9\"}] }"),
            ("{}", "{" + Dressed + "}"),
            ("{ }", "{" + Dressed + " }"),

            // Metadata of the child's own keeps its members, and no key arrives twice.
            ("""{"content":[],"_meta":{"a":1}}""",
                "{\"resultType\":\"complete\",\"content\":[],\"_meta\":{\"" + ServerKey + "\":{\"name\":\"BrowserAI\",\"version\":\"" + BuildVersion.Current + "\"},\"a\":1}}"),
            ("""{"content":[],"_meta":{}}""",
                "{\"resultType\":\"complete\",\"content\":[],\"_meta\":{\"" + ServerKey + "\":{\"name\":\"BrowserAI\",\"version\":\"" + BuildVersion.Current + "\"}}}"),
            ("""{"resultType":"complete","content":[]}""",
                "{\"_meta\":{\"" + ServerKey + "\":{\"name\":\"BrowserAI\",\"version\":\"" + BuildVersion.Current + "\"}},\"resultType\":\"complete\",\"content\":[]}"),
        ];

        await using var rig = RelayRig.Start();
        var background = await ConnectedAtTheNewRevisionAsync(rig);

        for (var at = 0; at < cases.Length; at++)
        {
            var id = $"{at + 10}";
            var call = NewCall(id);

            await rig.SendAsync(call);
            await Assert.That((await background.NextAsync()).Text).IsEqualTo(call);

            await background.SendAsync($$"""{"jsonrpc":"2.0", "id":{{id}},"result":{{cases[at].Sent}} }""");
            await Assert.That((await rig.NextAsync()).Text).IsEqualTo($$"""{"jsonrpc":"2.0", "id":{{id}},"result":{{cases[at].Expected}} }""");
        }

        // An error is the background's, byte for byte.
        const string Failure = """{"jsonrpc":"2.0", "id":99,"error":{"code":-32602,"message":"Unknown tool"}}""";
        await rig.SendAsync(NewCall("99"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("99");
        await background.SendAsync(Failure);
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(Failure);
    }

    /// <summary>
    /// With no <c>initialize</c> to replay, the background is introduced to the client
    /// from what the client's first request says of it, and at the revision the relay and
    /// the background speak.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheFirstRequestAtTheNewRevisionIntroducesItsClientToTheBackground()
    {
        // A client that names itself, and one that does not, which the revision allows.
        (string? Client, string? Name, string? Version, string Introduced)[] cases =
        [
            (ClaudeCode, "claude-code", "2.1.358", ClaudeCode),
            ("""{"name":"codex-mcp-client","version":"0.180.0","title":"Codex"}""", "codex-mcp-client", "0.180.0", """{"name":"codex-mcp-client","version":"0.180.0","title":"Codex"}"""),
            (null, null, null, """{"name":"","version":""}"""),
        ];

        foreach (var (client, name, version, introduced) in cases)
        {
            await isIntroducedAsync(client, name, version, introduced);
        }

        // A local function, so each case has a rig of its own and disposes it.
        static async Task isIntroducedAsync(string? client, string? name, string? version, string introduced)
        {
            await using var rig = RelayRig.Start();
            var background = rig.Finder.Offer();

            await rig.SendAsync(NewFrame("1", "tools/list", client: client));
            await IsAtTheNewRevisionAsync(await rig.NextAsync());

            var hello = await background.NextAsync();

            await Assert.That(hello.Method).IsEqualTo("browserai/hello");
            await Assert.That(Json.Text(hello.Params?["client"], "name")).IsEqualTo(name);
            await Assert.That(Json.Text(hello.Params?["client"], "version")).IsEqualTo(version);
            await Assert.That(Json.Text(hello.Params, "reconnect")).IsEqualTo(nameof(RelayReconnect.McpReconnect));
            await Assert.That(rig.Classified).IsEquivalentTo([name]);

            await background.SendAsync(Frames.HelloAnswer(hello.IdText!, FakeBackground.Pid));
            var replay = await background.NextAsync();

            await Assert.That(replay.Method).IsEqualTo("initialize");
            await Assert.That(Json.Text(replay.Params, "protocolVersion")).IsEqualTo(TestDefaults.CallerProtocolVersion);
            await Assert.That(replay.Params?["capabilities"]?.ToJsonString()).IsEqualTo("{}");
            await Assert.That(replay.Params?["clientInfo"]?.ToJsonString()).IsEqualTo(introduced);

            await background.SendAsync(Frames.ReplayAnswer(replay.IdText!));
            await Assert.That((await background.NextAsync()).Method).IsEqualTo("notifications/initialized");

            // The client's own request goes on as it was written, metadata included.
            var call = NewCall("2", client: client);
            await rig.SendAsync(call);
            await Assert.That((await background.NextAsync()).Text).IsEqualTo(call);

            // A second request introduces nobody again.
            await rig.SettledAsync();
            await Assert.That(rig.Classified.Count).IsEqualTo(1);
        }
    }

    /// <summary>
    /// The first call before a list is refused once at the new revision as well, and the
    /// change is announced only on a subscription that asked for it.
    /// </summary>
    /// <remarks>
    /// A client at the new revision takes no notification it did not subscribe to, so a
    /// client with no subscription is sent none, and the refusal does not say that one
    /// was sent.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheFirstCallBeforeAListIsRefusedOnceAtTheNewRevisionAndAnnouncedOnlyWhereItWasAskedFor()
    {
        await using (var rig = RelayRig.Start())
        {
            // What Claude Code sends to a server it started again: its opening, its
            // subscription and its opening once more, and then the call.
            await rig.SendAsync(NewFrame("\"probe\"", "server/discover"));
            _ = await rig.NextAsync();
            await rig.SendAsync(NewFrame("\"listen:0\"", "subscriptions/listen", "\"notifications\":{\"toolsListChanged\":true},"));
            _ = await rig.NextAsync();
            await rig.SendAsync(NewFrame("0", "server/discover"));
            _ = await rig.NextAsync();

            await rig.SendAsync(NewCall("1"));
            var changed = await rig.NextAsync();

            await Assert.That(changed.Method).IsEqualTo("notifications/tools/list_changed").Because(changed.Text);
            await Assert.That(changed.Params?.ToJsonString()).IsEqualTo("{\"_meta\":{\"" + SubscriptionKey + "\":\"listen:0\"}}");

            var refused = await rig.NextAsync();

            await Assert.That(refused.IdText).IsEqualTo("1");
            await Assert.That(refused.IsToolError).IsTrue();
            await IsAtTheNewRevisionAsync(refused);
            await Assert.That(refused.ToolText).IsEqualTo(SessionErrors.ToolListPredatesThisServer(
                "browser_navigate",
                RelayRig.Facts.Build,
                KnownClients.ClaudeCode,
                ToolSignatures.From(RelayRig.ToolList())));

            // Once: the next call waits for a background as any call does.
            await rig.SendAsync(NewCall("2"));
            await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
        }

        // Each client is told its own fix, and none that it was sent what it was not.
        await isToldAsync(ClaudeCode, "Your client re-dialled BrowserAI on its own, and the connection is live. Do not assume that this refreshed your list");
        await isToldAsync("""{"name":"codex-mcp-client","version":"0.180.0"}""", "START A NEW THREAD if a tool you expected is missing: your client takes its tool list once per thread, and a new thread lists fresh. Until then, treat a missing tool as gone and not as a mistake of yours. Then make the call again: it goes through.");
        await isToldAsync(client: null, "Ask BrowserAI for its tool list before calling again, and call from the list that comes back");

        static async Task isToldAsync(string? client, string remedy)
        {
            await using var rig = RelayRig.Start();

            // A subscription to something else is not one to this.
            await rig.SendAsync(NewFrame("7", "subscriptions/listen", "\"notifications\":{\"promptsListChanged\":true},", client));
            _ = await rig.NextAsync();

            await rig.SendAsync(NewCall("1", client));
            var refused = await rig.NextAsync();

            await Assert.That(refused.IdText).IsEqualTo("1").Because(refused.Text);
            await Assert.That(refused.IsToolError).IsTrue();
            await Assert.That(refused.ToolText).Contains(remedy);
            await Assert.That(refused.ToolText).DoesNotContain("list_changed");
            await Assert.That(refused.ToolText).DoesNotContain("notification");
        }
    }

    /// <summary>
    /// A subscription is acknowledged with what BrowserAI honours of it, holds up nothing
    /// the client asks after it, and ends without an answer when the client cancels it.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASubscriptionIsAcknowledgedHoldsUpNothingAndEndsInSilenceWhenItIsCancelled()
    {
        await using var rig = RelayRig.Start();
        var background = await ConnectedAtTheNewRevisionAsync(rig);

        await rig.SendAsync(NewFrame("5", "subscriptions/listen", "\"notifications\":{\"toolsListChanged\":true,\"promptsListChanged\":true,\"resourceSubscriptions\":[\"file:///x\"]},"));
        var acknowledged = await rig.NextAsync();

        await Assert.That(acknowledged.Method).IsEqualTo("notifications/subscriptions/acknowledged").Because(acknowledged.Text);
        await Assert.That(acknowledged.Params?.ToJsonString()).IsEqualTo("{\"_meta\":{\"" + SubscriptionKey + "\":5},\"notifications\":{\"toolsListChanged\":true}}");

        await rig.SendAsync(NewFrame("6", "tools/list"));
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("6");

        await rig.SendAsync(RelayRig.CancelFrame("5"));
        await Assert.That(await NewBarrierAsync(rig)).IsEmpty();

        // The subscription was the relay's, so its end is no business of the background's.
        await rig.SendAsync(NewCall("7"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("7");

        // A subscription that names no filter is refused, as every request without a
        // required member is.
        await rig.SendAsync(NewFrame("8", "subscriptions/listen"));
        var refused = await rig.NextAsync();

        await Assert.That(refused.IdText).IsEqualTo("8");
        await Assert.That((int?)refused.Error?["code"]).IsEqualTo(-32602).Because(refused.Text);
    }

    /// <summary>
    /// An open subscription is not a call in flight, so it holds no update up, and the
    /// relay's end closes it with an answer and then with a cancellation that names it.
    /// </summary>
    /// <remarks>
    /// <b>The cancellation since 2026-12-26</b>: the revision has a server send one for a
    /// subscription it ends, and an answer as well.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnOpenSubscriptionHoldsNoUpdateUpAndIsAnsweredWhenTheRelayEndsForOne()
    {
        await using var rig = RelayRig.Start();
        var background = await ConnectedAtTheNewRevisionAsync(rig);

        await rig.SendAsync(NewFrame("\"listen:0\"", "subscriptions/listen", "\"notifications\":{\"toolsListChanged\":true},"));
        await Assert.That((await rig.NextAsync()).Method).IsEqualTo("notifications/subscriptions/acknowledged");

        await rig.StepAsync(RelayConstants.IdleCountdown);
        await Assert.That((bool?)(await AskAsync(background, "r1")).Result!["ready"]).IsTrue();

        // A call the agreement holds, and then the commit.
        await rig.SendAsync(NewCall("1"));
        await Assert.That((await background.NextAsync()).Method).IsEqualTo("browserai/withdraw");
        await background.SendAsync("""{"jsonrpc":"2.0","method":"browserai/end","params":{"now":false,"version":"3.0.0"}}""");

        var answered = await rig.NextAsync();

        await Assert.That(answered.IdText).IsEqualTo("1");
        await Assert.That(answered.ToolText).IsEqualTo(RelayErrors.UpdateInstalling("browser_navigate", "3.0.0", KnownClients.ClaudeCode));
        await IsAtTheNewRevisionAsync(answered);

        var closed = await rig.NextAsync();

        await Assert.That(closed.IdText).IsEqualTo("listen:0");
        await Assert.That(Json.Text(closed.Result?["_meta"], SubscriptionKey)).IsEqualTo("listen:0").Because(closed.Text);
        await IsAtTheNewRevisionAsync(closed);

        var cancelled = await rig.NextAsync();

        await Assert.That(cancelled.Method).IsEqualTo("notifications/cancelled").Because(cancelled.Text);
        await Assert.That(cancelled.IdText).IsNull();
        await Assert.That(Json.Text(cancelled.Params, "requestId")).IsEqualTo("listen:0");
        await Assert.That((await rig.EndedAsync()).Reason).IsEqualTo(RelayEnding.ForAnUpdate);
    }

    /// <summary>
    /// Every answer the relay gives in the background's place carries the new revision's
    /// result type: held to its deadline, crashed under, unanswered, hung on, cut off by an
    /// update.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryAnswerInTheBackgroundsPlaceIsAtTheRevisionOfItsCall()
    {
        var at = new DateTimeOffset(2026, 12, 25, 14, 0, 0, TimeSpan.Zero);
        const string Log = @"C:\Data\BrowserAI-relay-tests\logs\browserai-20261225.log";

        // Held, and answered at its deadline.
        await using (var rig = RelayRig.Start())
        {
            rig.Finder.Absence = new BackgroundAbsence.Starting(4321, DateTimeOffset.UnixEpoch - RelayConstants.HangBound);
            await rig.SendAsync(NewFrame("0", "tools/list"));
            _ = await rig.NextAsync();
            await rig.SettledAsync();

            await rig.SendAsync(NewCall("1"));
            await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
            await rig.StepAsync(RelayConstants.HoldBound);

            await answersAsync(rig, "1", RelayErrors.NoPipe("browser_navigate", 4321, RelayRig.Facts.LogPath, RelayConstants.HoldBound));

            // The same, for a process that is still young.
            rig.Finder.Absence = new BackgroundAbsence.Starting(4321, DateTimeOffset.UnixEpoch);
            await rig.SendAsync(NewCall("2"));
            await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
            await rig.StepAsync(RelayConstants.HoldBound);

            await answersAsync(rig, "2", RelayErrors.StillStarting("browser_navigate", 4321, RelayConstants.HoldBound));

            // With no reason found out in time.
            await rig.SendAsync(NewCall("3"));
            await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
            await rig.SettledAsync();
            rig.Finder.HoldExplanations();
            rig.Clock.Advance(RelayConstants.HoldBound);
            await rig.Finder.ExplanationWaiting.WaitAsync(TestDefaults.InProcessHang);
            await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
            rig.Clock.Advance(RelayConstants.AnswerGrace);

            await answersAsync(rig, "3", RelayErrors.NoReasonYet("browser_navigate", WithTheGrace));
            rig.Finder.ReleaseExplanations();
        }

        // Held while the background it found did not finish its greeting; and one held long
        // enough to be passed on behind how long it had waited, with its own metadata.
        await using (var rig = RelayRig.Start())
        {
            var background = rig.Finder.Offer();
            await rig.SendAsync(NewFrame("0", "tools/list"));
            _ = await rig.NextAsync();
            var hello = await background.NextAsync();

            await rig.SendAsync(NewCall("1"));
            await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
            await rig.StepAsync(RelayConstants.HoldBound);
            await answersAsync(rig, "1", RelayErrors.SlowToAnswer("browser_navigate", RelayConstants.HoldBound));

            // The probes it left unanswered were asked with no greeting done: read past them.
            var call = NewCall("2");
            await rig.SendAsync(call);
            await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
            await rig.StepAsync(TimeSpan.FromSeconds(1));
            await background.SendAsync(Frames.HelloAnswer(hello.IdText!, FakeBackground.Pid));
            var replay = await NextAboutCallsAsync(background);
            await background.SendAsync(Frames.ReplayAnswer(replay.IdText!));
            await Assert.That((await background.NextAsync()).Method).IsEqualTo("notifications/initialized");
            await PassedOnAfterWaitingAsync(background, call, TimeSpan.FromSeconds(1));
        }

        // Held by an update agreement nobody went through with.
        await using (var rig = RelayRig.Start())
        {
            var background = await ConnectedAtTheNewRevisionAsync(rig);
            await rig.StepAsync(RelayConstants.IdleCountdown);
            await Assert.That((bool?)(await AskAsync(background, "r1")).Result!["ready"]).IsTrue();

            await rig.SendAsync(NewCall("1"));
            await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
            await rig.StepAsync(RelayConstants.AnswerWithin);
            await answersAsync(rig, "1", RelayErrors.UpdateBeingAgreed("browser_navigate", RelayConstants.AnswerWithin));
        }

        // Passed on when the pipe closed under it, and the next one refused at once.
        await using (var rig = RelayRig.Start())
        {
            var background = await ConnectedAtTheNewRevisionAsync(rig);
            await rig.SendAsync(NewCall("1"));
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

            rig.Finder.Absence = new BackgroundAbsence.Crashed(at, 3, Log);
            background.GoAway();
            await answersAsync(rig, "1", RelayErrors.CrashedDuringTheCall("browser_navigate", at, 3, Log));

            await rig.SendAsync(NewCall("2"));
            await answersAsync(rig, "2", RelayErrors.Crashed(at, 3, Log));
        }

        // A background that stopped answering: at the bound every call has, a wait for a result
        // beside an ordinary call, and at the hang bound.
        await using (var rig = RelayRig.Start())
        {
            var background = await ConnectedAtTheNewRevisionAsync(rig);
            await rig.SendAsync(NewCall("1"));
            await rig.SendAsync(NewFrame("2", "tools/call", $"\"name\":\"{Wait}\",\"arguments\":{{\"call\":\"c\"}},"));
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo("2");

            await rig.StepAsync(RelayConstants.AnswerWithin);
            await answersAsync(rig, "1", RelayErrors.Unanswered("browser_navigate", RelayConstants.AnswerWithin));
            await answersAsync(rig, "2", RelayErrors.Unanswered(Wait, RelayConstants.AnswerWithin));

            await rig.StepAsync(RelayConstants.HangBound - RelayConstants.AnswerWithin - OneTick);
            await rig.SendAsync(NewCall("3"));
            await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
            await rig.StepAsync(OneTick);
            await answersAsync(rig, "3", RelayErrors.Hung("browser_navigate", wasPassedOn: true, RelayRig.Facts.LogPath));
        }

        // Cut off by an update a person chose to install now.
        await using (var rig = RelayRig.Start())
        {
            var background = await ConnectedAtTheNewRevisionAsync(rig);
            await rig.SendAsync(NewCall("1"));
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

            await background.SendAsync("""{"jsonrpc":"2.0","method":"browserai/end","params":{"now":true,"version":"3.0.0"}}""");
            await answersAsync(rig, "1", RelayErrors.UpdateInstallingDuringTheCall("browser_navigate", "3.0.0", KnownClients.ClaudeCode));
        }

        static async Task answersAsync(RelayRig rig, string id, string sentence)
        {
            var answered = await rig.NextAsync();

            await Assert.That(answered.IdText).IsEqualTo(id);
            await Assert.That(answered.IsToolError).IsTrue();
            await Assert.That(answered.ToolText).IsEqualTo(sentence);
            await IsAtTheNewRevisionAsync(answered);
        }
    }

    /// <summary>
    /// What the client sent behind the update's commit is answered at the revision it was
    /// sent at: a call, the list, the opening and a subscription.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WhatArrivesBehindTheCommitIsAnsweredAtTheRevisionItWasSentAt()
    {
        await using var rig = RelayRig.Start(gated: true);
        var background = await ConnectedAtTheNewRevisionAsync(rig);

        // The loop is held inside a write, so what follows is queued behind the commit.
        rig.Gate!.Hold();
        await rig.SendAsync(NewFrame("1", "tools/list"));
        await rig.Gate.Waiting.WaitAsync(TestDefaults.InProcessHang);

        await background.SendAsync("""{"jsonrpc":"2.0","method":"browserai/end","params":{"now":true,"version":"3.0.0"}}""");
        await rig.QueuedAsync(1);
        await rig.SendAsync(NewCall("2"));
        await rig.SendAsync(NewFrame("3", "tools/list"));
        await rig.SendAsync(NewFrame("4", "server/discover"));
        await rig.SendAsync(NewFrame("5", "subscriptions/listen", "\"notifications\":{\"toolsListChanged\":true},"));
        await rig.QueuedAsync(5);
        rig.Gate.Open();

        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("1");

        var call = await rig.NextAsync();
        await Assert.That(call.ToolText).IsEqualTo(RelayErrors.UpdateInstalling("browser_navigate", "3.0.0", KnownClients.ClaudeCode));
        await IsAtTheNewRevisionAsync(call);

        var list = await rig.NextAsync();
        await Assert.That(list.IdText).IsEqualTo("3");
        await IsAtTheNewRevisionAsync(list);

        var discover = await rig.NextAsync();
        await Assert.That(discover.IdText).IsEqualTo("4");
        await IsAtTheNewRevisionAsync(discover);

        await Assert.That((await rig.NextAsync()).Method).IsEqualTo("notifications/subscriptions/acknowledged");
        var closed = await rig.NextAsync();
        await Assert.That(closed.IdText).IsEqualTo("5");
        await Assert.That((int?)closed.Result?["_meta"]?[SubscriptionKey]).IsEqualTo(5);
        await IsAtTheNewRevisionAsync(closed);
    }

    /// <summary>
    /// After a client cancels a call at the new revision it hears nothing more about it:
    /// no late answer and no progress. A call still running keeps its progress.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACancelledCallAtTheNewRevisionIsHeardOfNoMore()
    {
        await using var rig = RelayRig.Start();
        var background = await ConnectedAtTheNewRevisionAsync(rig);

        await rig.SendAsync(NewCall("1", extra: ",\"progressToken\":\"one\""));
        await rig.SendAsync(NewCall("2", extra: ",\"progressToken\":2"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("2");

        const string First = """{"jsonrpc":"2.0","method":"notifications/progress","params":{"progressToken":"one", "progress":1}}""";
        const string Second = """{"jsonrpc":"2.0","method":"notifications/progress","params":{"progressToken":2, "progress":1}}""";

        await background.SendAsync(First);
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(First);

        var cancel = RelayRig.CancelFrame("1");
        await rig.SendAsync(cancel);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(cancel);

        await background.SendAsync(First);
        await background.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"content":[]}}""");
        await background.SendAsync(Second);
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(Second);

        await background.SendAsync("""{"jsonrpc":"2.0","id":2,"result":{"content":[]}}""");
        var answered = await rig.NextAsync();
        await Assert.That(answered.IdText).IsEqualTo("2");
        await IsAtTheNewRevisionAsync(answered);

        // A held call is dropped, as it is at the old revision.
        rig.Finder.Absence = new BackgroundAbsence.Starting(4321);
        background.GoAway();
        await rig.SendAsync(NewCall("3"));
        await rig.SendAsync(RelayRig.CancelFrame("3"));
        await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
        await rig.StepAsync(RelayConstants.HoldBound);
        await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
    }

    /// <summary>
    /// The new revision has no request from a server and no notification a client did not
    /// ask for, so neither passes: the background is told so, and the client hears
    /// nothing.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task NothingTheNewRevisionHasNoPlaceForReachesItsClient()
    {
        await using var rig = RelayRig.Start();
        var background = await ConnectedAtTheNewRevisionAsync(rig);

        await background.SendAsync("""{"jsonrpc":"2.0","id":"bg-1","method":"roots/list"}""");
        var refused = await background.NextAsync();

        await Assert.That(refused.IdText).IsEqualTo("bg-1");
        await Assert.That((int?)refused.Error?["code"]).IsEqualTo(-32601);

        await background.SendAsync("""{"jsonrpc":"2.0","method":"notifications/tools/list_changed"}""");
        await background.SendAsync("""{"jsonrpc":"2.0","method":"notifications/message","params":{"level":"info","data":"x"}}""");
        await background.SendAsync("""{"jsonrpc":"2.0","method":"notifications/progress","params":{"progressToken":"nobodys","progress":1}}""");
        await background.SendAsync(Frames.ReadyToEnd("r1"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("r1");

        await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
    }

    /// <summary>
    /// A request whose metadata the revision does not allow is refused whatever its
    /// method, by the SDK's own words, and never reaches the background.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARequestWhoseMetadataIsWrongIsRefusedWhateverItsMethod()
    {
        (string Method, string Members)[] methods =
        [
            ("tools/list", string.Empty),
            ("tools/call", "\"name\":\"browser_navigate\",\"arguments\":{},"),
            ("subscriptions/listen", "\"notifications\":{\"toolsListChanged\":true},"),
            ("resources/list", string.Empty),
            ("server/discover", string.Empty),
        ];

        await using var rig = RelayRig.Start();
        var id = 0;

        foreach (var (method, members) in methods)
        {
            // A revision BrowserAI does not have: named, with both of those it has. Corrected
            // 2026-12-26 (previously the new one alone), so that a client that knows neither
            // the one it asked for nor the new one learns that initialize opens the other.
            await rig.SendAsync(NewFrame($"{++id}", method, members, revision: "2027-01-01"));
            var unsupported = await rig.NextAsync();

            await Assert.That(unsupported.IdText).IsEqualTo($"{id}");
            await Assert.That((int?)unsupported.Error?["code"]).IsEqualTo(-32022).Because(unsupported.Text);
            await Assert.That(unsupported.Error!["data"]!.ToJsonString()).IsEqualTo(BothRevisionsFor("2027-01-01"));

            string[] malformed =
            [
                NewFrame($"{++id}", method, members, capabilities: null),
                NewFrame($"{++id}", method, members, capabilities: "null"),
                NewFrame($"{++id}", method, members, capabilities: "7"),
                NewFrame($"{++id}", method, members, client: """{"name":"claude-code"}"""),
                NewFrame($"{++id}", method, members, client: "\"claude-code\""),

                // Half of a surrogate pair, which the SDK answers with no reason at all.
                NewFrame($"{++id}", method, members, client: """{"name":"\ud83d","version":"1"}"""),
            ];

            foreach (var frame in malformed)
            {
                await rig.SendAsync(frame);
                var refused = await rig.NextAsync();

                await Assert.That((int?)refused.Error?["code"]).IsEqualTo(-32602).Because($"{frame} was answered {refused.Text}");
            }
        }

        // None of them introduced anybody.
        await rig.SettledAsync();
        await Assert.That(rig.Classified).IsEmpty();
        await Assert.That(rig.Finder.Looks).IsEqualTo(0);
    }

    /// <summary>
    /// <c>initialize</c> chooses the old revision for the connection, and from then on
    /// the metadata a request carries is a stranger's: the answers are the old ones, byte
    /// for byte. Before it, a request that names an old revision is answered as it was.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task InitializeChoosesTheOldRevisionWhateverTheRequestsAfterItCarry()
    {
        await using var rig = RelayRig.Start();

        // A client that tried the new revision's opening and went back, as one does whose
        // wait for an answer ran out.
        await rig.SendAsync(NewFrame("\"probe\"", "server/discover"));
        await IsAtTheNewRevisionAsync(await rig.NextAsync());

        var (background, _) = await rig.ConnectedAsync(KnownClients.ClaudeCode);

        var plain = (await rig.ListAsync()).Text.Replace("\"list-1\"", "4", StringComparison.Ordinal);
        await rig.SendAsync(NewFrame("4", "tools/list"));
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(plain);

        const string Answer = """{"jsonrpc":"2.0","id":5,"result":{"content":[]} }""";
        await rig.SendAsync(NewCall("5"));
        await Assert.That((await background.NextAsync()).IdText).IsEqualTo("5");
        await background.SendAsync(Answer);
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(Answer);

        await rig.SendAsync("""{"jsonrpc":"2.0","id":6,"method":"ping"}""");
        var pong = (await rig.NextAsync()).Text;
        await rig.SendAsync(NewFrame("6", "ping"));
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(pong);
        await Assert.That(pong).DoesNotContain("resultType");

        await using var other = RelayRig.Start();
        await other.SendAsync(NewFrame("1", "tools/list", revision: "2025-11-25"));
        await Assert.That((await other.NextAsync()).Text).IsEqualTo(plain.Replace("\"id\":4", "\"id\":1", StringComparison.Ordinal));
    }

    /// <summary>
    /// Once a client has spoken the new revision, a request with no metadata is malformed;
    /// and <c>initialize</c> still takes the connection to the old one.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARequestWithNoMetadataIsRefusedOnceTheConnectionSpeaksTheNewRevision()
    {
        await using var rig = RelayRig.Start();

        await rig.SendAsync(NewFrame("1", "tools/list"));
        await IsAtTheNewRevisionAsync(await rig.NextAsync());

        foreach (var frame in new[] { """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", RelayRig.CallFrame("2"), """{"jsonrpc":"2.0","id":2,"method":"ping"}""" })
        {
            await rig.SendAsync(frame);
            await Assert.That((int?)(await rig.NextAsync()).Error?["code"]).IsEqualTo(-32602);
        }

        var initialize = await rig.InitializeAsync(KnownClients.ClaudeCode, "2.1.358");

        await Assert.That(Json.Text(initialize.Result, "protocolVersion")).IsEqualTo(TestDefaults.CallerProtocolVersion);
        await Assert.That((await rig.ListAsync()).Result!.ContainsKey("resultType")).IsFalse();
    }

    /// <summary>
    /// Every request at the new revision counts as the client's activity: the revision has
    /// no <c>ping</c>, and nothing takes its place.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryRequestAtTheNewRevisionRestartsTheCountdown()
    {
        await using var rig = RelayRig.Start();
        var background = await ConnectedAtTheNewRevisionAsync(rig);

        string[] frames =
        [
            NewFrame("1", "server/discover"),
            NewFrame("2", "tools/list"),
            NewFrame("3", "subscriptions/listen", "\"notifications\":{},"),
        ];

        for (var at = 0; at < frames.Length; at++)
        {
            await rig.StepAsync(TimeSpan.FromMinutes(1));
            await rig.SendAsync(frames[at]);
            _ = await rig.NextAsync();

            // The background's own question comes after the report, so a report that was
            // never sent shows as the answer arriving in its place.
            await background.SendAsync(Frames.ReadyToEnd($"r{at}"));
            await ReportedAsync(background, TimeSpan.FromMinutes(11 + at));
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo($"r{at}");
        }
    }

    /// <summary>A request at the new revision, with its metadata after its own members.</summary>
    /// <param name="id">Its id, as JSON.</param>
    /// <param name="method">Its method.</param>
    /// <param name="members">Its parameters before the metadata, as JSON members with a comma after each.</param>
    /// <param name="client">Its <c>clientInfo</c>, or <see langword="null"/> for none.</param>
    /// <param name="revision">The revision it names.</param>
    /// <param name="capabilities">Its client capabilities, or <see langword="null"/> for none.</param>
    /// <param name="extra">More metadata, as JSON members with a comma before each.</param>
    /// <returns>The frame.</returns>
    private static string NewFrame(
        string id,
        string method,
        string members = "",
        string? client = ClaudeCode,
        string revision = NewRevision,
        string? capabilities = "{}",
        string extra = "") =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"" + method + "\",\"params\":{" + members + "\"_meta\":{\"" + RevisionKey + "\":\"" + revision + "\""
        + (client is null ? string.Empty : ",\"" + ClientKey + "\":" + client)
        + (capabilities is null ? string.Empty : ",\"" + CapabilitiesKey + "\":" + capabilities)
        + extra + "}}}";

    /// <summary>A <c>tools/call</c> at the new revision, with the arguments <see cref="RelayRig.CallFrame"/> gives one.</summary>
    /// <param name="id">Its id, as JSON.</param>
    /// <param name="client">Its <c>clientInfo</c>, or <see langword="null"/> for none.</param>
    /// <param name="extra">More metadata, as JSON members with a comma before each.</param>
    /// <returns>The frame.</returns>
    private static string NewCall(string id, string? client = ClaudeCode, string extra = "") =>
        NewFrame(id, "tools/call", "\"name\":\"browser_navigate\",\"arguments\":{\"url\":\"https://example.invalid/\",\"session\":\"C:\\\\s\",\"why\":\"the relay suite\"},", client, extra: extra);

    /// <summary>Connects a rig whose client speaks the new revision and has listed.</summary>
    /// <param name="rig">The rig.</param>
    /// <returns>The background, greeted.</returns>
    private static async Task<FakeBackground> ConnectedAtTheNewRevisionAsync(RelayRig rig)
    {
        var background = rig.Finder.Offer();

        await rig.SendAsync(NewFrame("\"list\"", "tools/list"));
        var listed = await rig.NextAsync();

        await Assert.That(listed.IdText).IsEqualTo("list");
        await IsAtTheNewRevisionAsync(listed);

        _ = await background.GreetAsync();
        await rig.SettledAsync();
        return background;
    }

    /// <summary>
    /// Asks something the relay answers in place, whose answer can only come after
    /// everything the client sent before it: the new revision has no <c>ping</c>.
    /// </summary>
    /// <param name="rig">The rig.</param>
    /// <returns>Every frame that arrived before the answer.</returns>
    private static async Task<List<WireFrame>> NewBarrierAsync(RelayRig rig)
    {
        var id = $"barrier-{Guid.NewGuid():N}";
        await rig.SendAsync(NewFrame($"\"{id}\"", "resources/list"));

        var before = new List<WireFrame>();

        while (true)
        {
            var frame = await rig.NextAsync();

            if (frame.IdText == id)
            {
                return before;
            }

            before.Add(frame);
        }
    }

    /// <summary>Holds that a result carries what the new revision requires of every result.</summary>
    /// <param name="frame">The answer.</param>
    /// <returns>The assertion task.</returns>
    private static async Task IsAtTheNewRevisionAsync(WireFrame frame)
    {
        await Assert.That(Json.Text(frame.Result, "resultType")).IsEqualTo("complete").Because(frame.Text);
        await Assert.That(frame.Result!["_meta"]?[ServerKey]?.ToJsonString())
            .IsEqualTo("{\"name\":\"BrowserAI\",\"version\":\"" + BuildVersion.Current + "\"}")
            .Because(frame.Text);
    }
}
