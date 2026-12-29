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
/// The relay and JSON that parses and cannot be read: a key or a value that is half of a surrogate
/// pair, and an object with one key twice.
/// </summary>
/// <remarks>
/// Each is legal JSON, so .NET parses it and throws where it is read, which is anywhere the relay
/// looks for a member beside it. A relay that ends on one costs its client every tool of the
/// conversation, so these tests put one in every object the relay reads.
/// </remarks>
internal sealed partial class RelayTests
{
    private const string HalfAKey = "\"\\ud800\":1";
    private const string HalfAValue = "\"x\":\"\\ud83d\"";
    private const string AKeyTwice = "\"x\":1,\"x\":2";

    /// <summary>The members of an object that cannot be read, without a comma around them.</summary>
    private static string[] Unreadable { get; } = [HalfAKey, HalfAValue, AKeyTwice];

    /// <summary>
    /// Nothing that cannot be read ends a relay before the opening or at the old revision, wherever in
    /// a frame it stands, and what belongs to the background goes on to it as it was written.
    /// </summary>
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
    /// MCP has one message to a line. With anything behind it a line is refused whole: what is behind it may be a
    /// second message, and nobody would hear that it was dropped.
    /// </summary>
    [Test]
    public async Task ALineWithAnythingBehindItsMessageIsRefusedWhole()
    {
        string[] behind = ["x", "}", ",", "{}", " {\"jsonrpc\":\"2.0\",\"id\":\"second\",\"method\":\"ping\"}"];

        await using var rig = RelayRig.Start();
        var (background, _) = await rig.ConnectedAsync();

        foreach (var rest in behind)
        {
            await rig.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":\"list\",\"method\":\"tools/list\"}" + rest);
            await isRefusedAsync("list", rest);
        }

        await rig.SettledAsync();
        await Assert.That(rig.Record.Writes).IsEqualTo(0).Because("a list that was refused was recorded as answered");

        _ = await rig.ListAsync();

        foreach (var rest in behind)
        {
            await rig.SendAsync(RelayRig.CallFrame("\"call\"") + rest);
            await isRefusedAsync("call", rest);
        }

        // White space is nothing, and the next line is served.
        var call = RelayRig.CallFrame("1") + " \t";
        await rig.SendAsync(call);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(call).Because("a call that was refused was passed on");

        async Task isRefusedAsync(string id, string rest)
        {
            var answers = await rig.BarrierAsync();

            await Assert.That(answers.Count).IsEqualTo(1).Because(rest);
            await Assert.That(answers[0].IdText).IsEqualTo(id);
            await Assert.That((int?)answers[0].Error?["code"]).IsEqualTo(-32700).Because(answers[0].Text);
        }
    }

    /// <summary>
    /// A request whose id is neither a string nor a whole number of 64 bits is refused, whatever it asks for, and nothing of
    /// it runs: with no answer its sender would wait for ever. A number goes back as the client wrote it, and JSON-RPC 2.0
    /// has <c>null</c> for an id that is anything else.
    /// </summary>
    [Test]
    public async Task ARequestWithAnIdThatIsNoStringAndNo64BitIntegerIsRefused()
    {
        string[] numbers = ["9223372036854775808", "-9223372036854775809", "1.0", "1.5", "1e3"];
        string[] others = ["{\"a\":1}", "[1]", "true", "false"];
        List<(string Id, string Answered)> ids = [.. numbers.Select(static number => (number, number)), .. others.Select(static other => (other, "null"))];

        string[] methods = ["initialize", "ping", "tools/list", "tools/call", "no/such-method"];

        await using var rig = RelayRig.Start();

        await eachIsRefusedAsync();

        var (background, _) = await rig.ConnectedAsync();
        _ = await rig.ListAsync();

        await eachIsRefusedAsync();

        // MCP forbids an id that is null, and a message with one is a notification here: nobody waits for it by that id.
        const string NoId = "{\"jsonrpc\":\"2.0\",\"id\":null,\"method\":\"no/such-notification\"}";

        await rig.SendAsync(NoId);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(NoId).Because("a refused request was passed on");
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        // The largest number that an id can be.
        var call = RelayRig.CallFrame("9223372036854775807");

        await rig.SendAsync(call);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(call);

        async Task eachIsRefusedAsync()
        {
            foreach (var (id, answered) in ids)
            {
                foreach (var method in methods)
                {
                    var frame = $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"method\":\"{method}\",\"params\":{{\"name\":\"browser_navigate\",\"arguments\":{{}}}}}}";

                    await rig.SendAsync(frame);
                    var answers = await rig.BarrierAsync();

                    await Assert.That(answers.Count).IsEqualTo(1).Because(frame);
                    await Assert.That(answers[0].Text).StartsWith($"{{\"jsonrpc\":\"2.0\",\"id\":{answered},\"error\":{{\"code\":-32600,").Because(frame);
                    Match(Json.Text(answers[0].Error, "message") ?? string.Empty, nameof(RelayErrors.IdNotTaken), RelayErrors.IdNotTaken());
                }
            }
        }
    }

    /// <summary>
    /// An <c>initialize</c> whose client is no text, or that carries anything else that cannot be read,
    /// is answered and ends no relay.
    /// </summary>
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
    /// Nothing that cannot be read ends a relay at the new revision: in a request's parameters it is
    /// passed over, in its metadata it is refused, and in what the client says of itself it costs the
    /// background a member and nothing else.
    /// </summary>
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

            // In the metadata itself. A value that cannot be read is one nobody asked for; an object with
            // a key that cannot be, or with one twice, is not one the revision knows.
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

            // A call goes on as it was written, and an answer gains what the revision requires around
            // whatever it holds.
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
    /// A client whose <c>clientInfo</c> holds half a character is refused and can say it again. One whose
    /// <c>clientInfo</c> has a key twice is served, because the SDK's reader takes it, and is introduced
    /// to the background in a frame that can be read.
    /// </summary>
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
    /// Before any opening, a request whose metadata holds what only the new revision has is judged by
    /// that revision, unless it names an old one. The specification wants an unknown revision refused
    /// with the ones the server has, and metadata without a revision refused as malformed.
    /// </summary>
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
            await Assert.That(unknown.Error!["data"]!.ToJsonString()).IsEqualTo(EveryRevisionFor("1900-01-01"));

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

        // Metadata that belongs to no revision says nothing about one.
        await rig.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"progressToken":1,"threadId":"t"}}}""");
        await Assert.That((await rig.NextAsync()).Text).IsEqualTo(plain);
    }

    /// <summary>
    /// A client that gives another name in a probe is introduced by it whole at its next request: the
    /// greeting and the <c>initialize</c> behind it name one client.
    /// </summary>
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

    /// <summary>The <c>data</c> of the error a request gets at a revision BrowserAI does not have: the ones it does.</summary>
    private static string EveryRevisionFor(string requested) =>
        $$"""{"supported":["{{NewRevision}}","2025-11-25","2025-06-18","2025-03-26","2024-11-05"],"requested":"{{requested}}"}""";
}
