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
}
