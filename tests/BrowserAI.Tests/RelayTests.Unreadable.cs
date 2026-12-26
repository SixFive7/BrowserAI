// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Tests.Harness;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Tests;

/// <summary>
/// The relay and JSON that .NET hands over to nobody: a key or a value that is half of a
/// surrogate pair, and an object with one key twice.
/// </summary>
/// <remarks>
/// <b>Each is legal JSON, so each parses, and each throws where it is read</b>, which is
/// anywhere the relay looks for a member beside it. A relay that ends on one costs its
/// client every tool of the conversation, so these arms put one in every object the relay
/// reads and hold that the next request is answered.
/// </remarks>
internal sealed partial class RelayTests
{
    private const string HalfAKey = "\"\\ud800\":1";
    private const string HalfAValue = "\"x\":\"\\ud83d\"";
    private const string AKeyTwice = "\"x\":1,\"x\":2";

    /// <summary>The members of an object that cannot be read, without a comma around them.</summary>
    private static string[] Unreadable { get; } = [HalfAKey, HalfAValue, AKeyTwice];

    /// <summary>
    /// Nothing that cannot be read ends a relay before the opening or at the old revision,
    /// wherever in a frame it stands, and what belongs to the background goes on to it as it
    /// was written.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-26, for a relay that ended on it</b>: since the relay reads a request's
    /// metadata before the opening, the first message of a connection could end it with half a
    /// character as a key of its <c>params</c>, which the SDK's server, where that message went
    /// before, answers.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WhatCannotBeReadEndsNoRelayAtTheOldRevision()
    {
        string[] requested = ["ping", "tools/list", "resources/list", "server/discover", "no/such-method"];
        string[] answeredHere = ["ping", "tools/list", "server/discover"];
        string[] noObject = ["[1]", "{\"_meta\":[1]}", "{\"_meta\":\"\\ud83d\"}", "\"\\ud83d\""];
        string[] notified = ["notifications/cancelled", "notifications/progress", "no/such-notification"];

        await using var rig = RelayRig.Start();
        var id = 100;

        List<string> requests =
        [
            .. from method in requested
               from members in Unreadable
               from parameters in new[] { "{" + members + "}", "{\"_meta\":{" + members + "}}", "{\"_meta\":{\"progressToken\":1," + members + "}}" }
               select "{\"jsonrpc\":\"2.0\",\"id\":" + ++id + ",\"method\":\"" + method + "\",\"params\":" + parameters + "}",
            .. from method in answeredHere
               from parameters in noObject
               select "{\"jsonrpc\":\"2.0\",\"id\":" + ++id + ",\"method\":\"" + method + "\",\"params\":" + parameters + "}",
        ];

        List<string> dropped =
        [
            "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":\"\\ud83d\"}}",
            "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":[1]}",
            .. from method in notified
               from members in Unreadable
               select "{\"jsonrpc\":\"2.0\",\"method\":\"" + method + "\",\"params\":{" + members + ",\"requestId\":7}}",
            .. from members in Unreadable
               select "{\"jsonrpc\":\"2.0\",\"id\":7,\"result\":{" + members + "}}",
        ];

        await eachIsAnsweredOnceAsync();

        foreach (var frame in dropped)
        {
            await rig.SendAsync(frame);
            await Assert.That(await rig.BarrierAsync()).IsEmpty().Because(frame);
        }

        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await eachIsAnsweredOnceAsync();

        // What the relay does not answer goes to the background, as the client wrote it.
        foreach (var frame in dropped)
        {
            await rig.SendAsync(frame);
            await Assert.That((await background.NextAsync()).Text).IsEqualTo(frame);
        }

        foreach (var parameters in from members in Unreadable
                                   from shape in new[] { "{" + members + ",\"name\":\"browser_navigate\"}", "{\"name\":\"browser_navigate\",\"_meta\":{" + members + "}}", "{\"name\":\"browser_navigate\",\"arguments\":{" + members + "}}" }
                                   select shape)
        {
            var call = "{\"jsonrpc\":\"2.0\",\"id\":" + ++id + ",\"method\":\"tools/call\",\"params\":" + parameters + "}";
            var answer = "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{" + HalfAKey + "," + HalfAValue + ",\"_meta\":{" + HalfAKey + "}}}";

            await rig.SendAsync(call);
            await Assert.That((await background.NextAsync()).Text).IsEqualTo(call);
            await background.SendAsync(answer);
            await Assert.That((await rig.NextAsync()).Text).IsEqualTo(answer);
        }

        async Task eachIsAnsweredOnceAsync()
        {
            foreach (var frame in requests)
            {
                await rig.SendAsync(frame);
                var answers = await rig.BarrierAsync();

                await Assert.That(answers.Count).IsEqualTo(1).Because(frame);
                await Assert.That(frame).Contains($"\"id\":{answers[0].IdText},");
            }
        }
    }

    /// <summary>
    /// An <c>initialize</c> whose client is no text, or that carries anything else that cannot
    /// be read, is answered and ends no relay.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-26, for a relay that ended on one</b>: it reads the client's name and
    /// version for itself, and half a character in either threw outside everything that
    /// catches.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnInitializeThatCannotBeReadEndsNoRelay()
    {
        string[] parameters =
        [
            "\"clientInfo\":{\"name\":\"\\ud83d\",\"version\":\"1\"}",
            "\"clientInfo\":{\"name\":\"a\",\"version\":\"\\ud83d\"}",
            "\"clientInfo\":[1]",
            .. from members in Unreadable
               from shape in new[] { "\"clientInfo\":{\"name\":\"a\",\"version\":\"1\"," + members + "}", "\"clientInfo\":{\"name\":\"a\",\"version\":\"1\"}," + members }
               select shape,
        ];

        foreach (var members in parameters)
        {
            await isAnsweredAsync("{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + TestDefaults.CallerProtocolVersion + "\",\"capabilities\":{}," + members + "}}");
        }

        static async Task isAnsweredAsync(string frame)
        {
            await using var rig = RelayRig.Start();

            await rig.SendAsync(frame);
            await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("0").Because(frame);

            // And the client can still open the connection as it should have.
            var answer = await rig.InitializeAsync();

            await Assert.That(Json.Text(answer.Result, "protocolVersion")).IsEqualTo(TestDefaults.CallerProtocolVersion).Because(frame);
            await Assert.That((await rig.ListAsync()).Result).IsNotNull();
        }
    }

    /// <summary>
    /// Nothing that cannot be read ends a relay at the new revision: in a request's
    /// parameters it is passed over, in its metadata it is refused, and in what the client
    /// says of itself it costs the background a member and nothing else.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task WhatCannotBeReadEndsNoRelayAtTheNewRevision()
    {
        foreach (var members in Unreadable)
        {
            await isSurvivedAsync(members);
        }

        static async Task isSurvivedAsync(string members)
        {
            await using var rig = RelayRig.Start();
            var background = rig.Finder.Offer();

            // In front of the metadata, in the request that opens the connection.
            await rig.SendAsync(NewFrame("1", "tools/list", members + ","));
            await IsAtTheNewRevisionAsync(await rig.NextAsync());
            _ = await background.GreetAsync();

            // In the metadata itself. A value that cannot be read is one nobody asked for; an
            // object with a key that cannot be, or with one twice, is not one the revision knows.
            await rig.SendAsync(NewFrame("2", "tools/list", extra: "," + members));
            var listed = await rig.NextAsync();

            await Assert.That(listed.IdText).IsEqualTo("2");
            await Assert.That((int?)listed.Error?["code"]).IsEqualTo(members is HalfAValue ? (int?)null : -32602).Because(listed.Text);

            await rig.SendAsync(NewFrame("3", "tools/list", extra: ",\"progressToken\":\"\\ud83d\""));
            await IsAtTheNewRevisionAsync(await rig.NextAsync());

            foreach (var method in new[] { "resources/list", "server/discover" })
            {
                await rig.SendAsync(NewFrame("4", method, members + ","));
                await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("4");
            }

            await rig.SendAsync(NewFrame("5", "subscriptions/listen", "\"notifications\":{" + members + "},"));
            var listening = await rig.NextAsync();

            await Assert.That(listening.Method ?? listening.IdText).IsEqualTo(listening.Error is null ? "notifications/subscriptions/acknowledged" : "5");

            // A call goes on as it was written, and an answer gains what the revision requires
            // around whatever it holds.
            var call = NewFrame("6", "tools/call", members + ",\"name\":\"browser_navigate\",\"arguments\":{" + members + "},");
            await rig.SendAsync(call);
            await Assert.That((await background.NextAsync()).Text).IsEqualTo(call);
            await background.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":6,\"result\":{" + members + "}}");
            await Assert.That((await rig.NextAsync()).Text).IsEqualTo("{\"jsonrpc\":\"2.0\",\"id\":6,\"result\":{" + Dressed + "," + members + "}}");

            await rig.SendAsync(NewCall("7"));
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo("7");
            await background.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":7,\"result\":{\"_meta\":{" + members + "}}}");
            await Assert.That((await rig.NextAsync()).Text).IsEqualTo("{\"jsonrpc\":\"2.0\",\"id\":7,\"result\":{" + Dressed[..^1] + "," + members + "}}}");

            await rig.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":\"\\ud83d\"," + members + "}}");
            await Assert.That(await NewBarrierAsync(rig)).IsEmpty();
        }
    }

    /// <summary>
    /// A client whose <c>clientInfo</c> holds half a character is refused and can say it again;
    /// one whose <c>clientInfo</c> has a key twice is served, and introduced to the background
    /// in a frame that can be read.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-26, for a relay that ended on the second</b>, which the SDK's own reader
    /// takes: the relay looks the client's name up for itself, and no lookup in an object with a
    /// key twice succeeds.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AClientThatSaysSomethingUnreadableOfItselfEndsNoRelay()
    {
        await using var rig = RelayRig.Start();
        var background = rig.Finder.Offer();

        foreach (var members in new[] { HalfAKey, HalfAValue })
        {
            await rig.SendAsync(NewFrame("1", "tools/list", client: client(members)));
            var refused = await rig.NextAsync();

            await Assert.That((int?)refused.Error?["code"]).IsEqualTo(-32602).Because(refused.Text);
        }

        await Assert.That(rig.Classified).IsEmpty();

        await rig.SendAsync(NewFrame("2", "tools/list", client: client(AKeyTwice)));
        await IsAtTheNewRevisionAsync(await rig.NextAsync());

        var hello = await background.NextAsync();

        await Assert.That(hello.Method).IsEqualTo("browserai/hello");
        await background.SendAsync(Frames.HelloAnswer(hello.IdText!, FakeBackground.Pid));

        // The SDK's own reader has to take it, as the background's does.
        var replay = await background.NextAsync();
        var message = JsonLines.Parse(new ReadOnlySequence<byte>(replay.Bytes)) as JsonRpcRequest;

        await Assert.That(message?.Method).IsEqualTo("initialize").Because(replay.Text);
        await Assert.That(replay.Text).Contains("\"clientInfo\":" + client(AKeyTwice));

        static string client(string members) => "{\"name\":\"claude-code\",\"version\":\"2.1.358\"," + members + "}";
    }

    /// <summary>
    /// Before any opening, a request that carries what only the new revision has a request say
    /// of itself is judged by that revision, unless it names an old one.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-26</b>, when a request at a revision nobody knows was answered with a
    /// list in the old shape, and so was one that named its client and no revision: only a date
    /// of <c>2026-07-28</c> or later was read as the new revision. The specification has the
    /// first refused with the revisions the server has and the second as malformed.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARequestBeforeTheOpeningIsJudgedByWhatItSaysOfItself()
    {
        const string LevelKey = "io.modelcontextprotocol/logLevel";

        await using var rig = RelayRig.Start();
        var id = 0;

        foreach (var (method, members) in new[] { ("tools/list", string.Empty), ("server/discover", string.Empty), ("tools/call", "\"name\":\"browser_navigate\",\"arguments\":{},"), ("ping", string.Empty) })
        {
            await rig.SendAsync(NewFrame($"{++id}", method, members, revision: "1900-01-01"));
            var unknown = await rig.NextAsync();

            await Assert.That((int?)unknown.Error?["code"]).IsEqualTo(-32022).Because(unknown.Text);
            await Assert.That(unknown.Error!["data"]!.ToJsonString()).IsEqualTo(BothRevisionsFor("1900-01-01"));

            foreach (var meta in new[] { $"\"{CapabilitiesKey}\":{{}}", $"\"{ClientKey}\":{ClaudeCode}", $"\"{LevelKey}\":\"info\"", $"\"{RevisionKey}\":7", $"\"{RevisionKey}\":null", $"\"{RevisionKey}\":\"\\ud83d\"" })
            {
                await rig.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":" + ++id + ",\"method\":\"" + method + "\",\"params\":{" + members + "\"_meta\":{" + meta + "}}}");
                var malformed = await rig.NextAsync();

                await Assert.That((int?)malformed.Error?["code"]).IsEqualTo(-32602).Because($"{meta} was answered {malformed.Text}");
            }
        }

        // None of them chose anything: nobody was introduced, and the list is still the old one.
        await rig.SettledAsync();
        await Assert.That(rig.Classified).IsEmpty();
        await Assert.That(rig.Finder.Looks).IsEqualTo(0);

        var plain = (await rig.ListAsync()).Text.Replace("\"list-1\"", "1", StringComparison.Ordinal);

        await Assert.That(plain).DoesNotContain("resultType");

        foreach (var old in new[] { "2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25" })
        {
            await rig.SendAsync(NewFrame("1", "tools/list", revision: old));
            await Assert.That((await rig.NextAsync()).Text).IsEqualTo(plain);
        }

        // Metadata that no revision keeps for itself says nothing of any.
        await rig.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"progressToken":1,"threadId":"t"}}}""");
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(plain);
    }

    /// <summary>
    /// A client that gives another name in a probe is introduced by it whole at its next
    /// request: the greeting and the <c>initialize</c> behind it name one client.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-26</b>, when the probe's name was kept and the <c>initialize</c> written
    /// for the first name with it, so the next background was greeted by one client and
    /// introduced to another.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AClientThatRenamesItselfInAProbeIsIntroducedWhole()
    {
        const string Other = """{"name":"codex-mcp-client","version":"0.180.0"}""";

        await using var rig = RelayRig.Start();
        var first = await ConnectedAtTheNewRevisionAsync(rig);

        await rig.SendAsync(NewFrame("1", "server/discover", client: Other));
        await IsAtTheNewRevisionAsync(await rig.NextAsync());

        // The probe commits nobody, so the background that is there is the first client's.
        await rig.SettledAsync();
        await Assert.That(string.Join(' ', rig.Classified)).IsEqualTo(KnownClients.ClaudeCode);

        await rig.SendAsync(NewFrame("2", "tools/list", client: Other));
        await IsAtTheNewRevisionAsync(await rig.NextAsync());
        await rig.SettledAsync();
        await Assert.That(string.Join(' ', rig.Classified)).IsEqualTo($"{KnownClients.ClaudeCode} codex-mcp-client");

        var second = rig.Finder.Offer();
        first.GoAway();
        await Assert.That(await first.ClosedAsync()).IsTrue();
        await rig.StepAsync(RelayConstants.LookWhileIdle);

        var hello = await second.NextAsync();

        await Assert.That(Json.Text(hello.Params?["client"], "name")).IsEqualTo("codex-mcp-client");
        await second.SendAsync(Frames.HelloAnswer(hello.IdText!, FakeBackground.Pid));

        var replay = await second.NextAsync();

        await Assert.That(replay.Params?["clientInfo"]?.ToJsonString()).IsEqualTo(Other).Because(replay.Text);
    }

    /// <summary>What an answer to a request at a revision BrowserAI does not have says of the ones it does.</summary>
    /// <param name="requested">The revision asked for.</param>
    /// <returns>The error's <c>data</c>.</returns>
    private static string BothRevisionsFor(string requested) =>
        $$"""{"supported":["{{NewRevision}}","{{TestDefaults.CallerProtocolVersion}}"],"requested":"{{requested}}"}""";
}
