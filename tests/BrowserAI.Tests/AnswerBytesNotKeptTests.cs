// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Tests.Harness;
using ModelContextProtocol;

namespace BrowserAI.Tests;

/// <summary>
/// An answer of the browser server whose bytes BrowserAI could not keep still reaches the caller, and the
/// log says that BrowserAI wrote it itself. One that it could not read at all ends its call with an error.
/// </summary>
/// <remarks>
/// The bytes are taken from the first of <c>result</c> and <c>error</c> in the frame. JSON-RPC 1.0 writes
/// both and makes one of them <c>null</c>, and with that one in front there are no bytes for the answer.
/// JSON-RPC 2.0 forbids such a frame, and the MCP SDK reads it all the same.
/// </remarks>
internal sealed class AnswerBytesNotKeptTests
{
    private const string WrittenAgain = "was not captured, so it is being answered from a re-serialised result";

    /// <summary>The second call is the control: with its bytes kept, the log gets no such line.</summary>
    [Test]
    public async Task AResultWhoseBytesWereNotKeptReachesTheCallerAndTheLogSaysSo()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(static child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                RawMembers = $$"""
                    "error":null,"result":{"content":[{"type":"text","text":"{{Page}}"}]}
                    """,
            });

        var answer = await rig.Client.SendAsync("tools/call", Navigate(rig));

        await Assert.That(answer.Error).IsNull().Because(answer.Envelope.ToJsonString());
        await Assert.That(TextOf(answer.Result)).IsEqualTo(Page);
        await Assert.That(LinesLogged(rig)).IsEqualTo(1);

        rig.Child.Tools["browser_navigate"] = new FakeToolBehaviour
        {
            RawResult = $$"""{"content":[{"type":"text","text":"{{Page}}"}]}""",
        };

        var kept = await rig.Client.SendAsync("tools/call", Navigate(rig));

        await Assert.That(TextOf(kept.Result)).IsEqualTo(Page);
        await Assert.That(LinesLogged(rig)).IsEqualTo(1);
    }

    /// <summary>
    /// The caller and the session's record get the browser server's own words, without what the MCP SDK puts before them.
    /// The log gets the SDK's exception.
    /// </summary>
    [Test]
    public async Task AnErrorWhoseBytesWereNotKeptReachesTheCallerInTheBrowserServersWords()
    {
        const string Refusal = "the fake child refused this navigation";

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(static child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                RawMembers = $$"""
                    "result":null,"error":{"code":-32000,"message":"{{Refusal}}"}
                    """,
            });

        var answer = await rig.Client.SendAsync("tools/call", Navigate(rig));

        await Assert.That(answer.Result).IsNull().Because(answer.Envelope.ToJsonString());
        await Assert.That((int?)answer.Error?["code"]).IsEqualTo(-32000);
        await Assert.That((string?)answer.Error?["message"]).IsEqualTo(Refusal);
        await Assert.That((await RecordedSession.SettledRowAsync(rig.Session!, "browser_navigate")).Failure).IsEqualTo(Refusal);
        await Assert.That(LinesLogged(rig)).IsEqualTo(1);
        await Assert.That(rig.Logs.Records.Single(SaysWrittenAgain).Exception).IsAssignableTo<McpProtocolException>();
    }

    /// <summary>
    /// The caller and the session's record get an error in the browser server's own bytes. BrowserAI also reads it, and what it
    /// cannot read costs the call nothing: .NET takes no value out of an object that has one name twice.
    /// </summary>
    [Test]
    public async Task AnErrorWithOneNameTwiceStillReachesTheCaller()
    {
        const string Twice = """{"code":-32000,"message":"first","message":"second"}""";

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(static child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour { RawMembers = $"\"error\":{Twice}" });

        var answer = await rig.Client.SendAsync("tools/call", Navigate(rig));

        await Assert.That(FrameChannel.TextOf(answer.Frame)).Contains(Twice);
        await Assert.That((await RecordedSession.SettledRowAsync(rig.Session!, "browser_navigate")).Failure).IsEqualTo(Twice);
    }

    /// <summary>
    /// An answer that is no JSON-RPC message goes no further, because any part of it may be wrong. Its call ends with an
    /// error all the same: the browser server has answered and will not do so again. The next call is not touched.
    /// </summary>
    [Test]
    public async Task AnAnswerThatCannotBeReadEndsItsCallAndNoOther()
    {
        // One closing brace too many.
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(static child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                RawMembers = $$$"""
                    "result":{"content":[{"type":"text","text":"{{{Page}}}"}]}}
                    """,
            });

        var answer = await rig.Client.SendAsync("tools/call", Navigate(rig));

        await Assert.That(answer.Result).IsNull().Because(answer.Envelope.ToJsonString());
        await Assert.That((int?)answer.Error?["code"]).IsEqualTo(-32700);
        await Assert.That((string?)answer.Error?["message"]).IsEqualTo(Unreadable);
        await Assert.That((await RecordedSession.SettledRowAsync(rig.Session!, "browser_navigate")).Failure).IsEqualTo(Unreadable);

        rig.Child.Tools["browser_navigate"] = new FakeToolBehaviour
        {
            RawResult = $$"""{"content":[{"type":"text","text":"{{Page}}"}]}""",
        };

        await Assert.That(TextOf((await rig.Client.SendAsync("tools/call", Navigate(rig))).Result)).IsEqualTo(Page);
    }

    /// <summary>
    /// Playwright writes the <c>id</c> behind the result, so damage in the result stands before it. A line that names
    /// no call that is waited for ends none, also when it quotes one: that is text.
    /// </summary>
    [Test]
    public async Task AnAnswerThatCannotBeReadEndsItsCallAlsoWhenTheIdStandsBehindTheDamage()
    {
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(static child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                RawLineFor = static id => $$"""{"result":{"content":[{"type":"text","text":"half"},},"jsonrpc":"2.0","id":{{id}}}""",
            });

        var answer = await rig.Client.SendAsync("tools/call", Navigate(rig));

        await Assert.That(answer.Result).IsNull().Because(answer.Envelope.ToJsonString());
        await Assert.That((int?)answer.Error?["code"]).IsEqualTo(-32700);
        await Assert.That((string?)answer.Error?["message"]).IsEqualTo(Unreadable);
        await Assert.That((await RecordedSession.SettledRowAsync(rig.Session!, "browser_navigate")).Failure).IsEqualTo(Unreadable);

        rig.Child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = PageAnswer, HoldUntil = goOn.Task };

        var reached = rig.Child.FramesReceived.Count;
        var next = rig.Client.SendAsync("tools/call", Navigate(rig));

        await WaitUntilAsync(() => rig.Child.FramesReceived.Count > reached, "the second call never reached the browser server");

        var id = (string)JsonNode.Parse(rig.Child.FramesReceived[^1])!["id"]!;

        await rig.Child.SendRawAsync($$$"""{"method":"notifications/progress","params":{"message":"\"id\":\"{{{id}}}\""]},"jsonrpc":"2.0"}""");
        await rig.Child.SendRawAsync("no message at all");
        goOn.SetResult();

        await Assert.That(TextOf((await next).Result)).IsEqualTo(Page);
    }

    /// <summary>
    /// A web page decides how long an answer is. One that is longer than BrowserAI takes is thrown away while it is
    /// read, wherever its <c>id</c> stands, and the call hears how long it was. The next call is not touched.
    /// </summary>
    /// <param name="idFirst">Whether the <c>id</c> stands before the result.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnAnswerThatIsTooLongEndsItsCallWithItsLength(bool idFirst)
    {
        const int Longest = 256 * 1024;

        var sessions = await RigSessionEnvironment.CreateAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                RawLineFor = id =>
                {
                    var result = $$"""{"content":[{"type":"text","text":"- Page Title: {{new string('x', 3 * 1024 * 1024)}}"}]}""";

                    return idFirst
                        ? $$"""{"jsonrpc":"2.0","id":{{id}},"result":{{result}}}"""
                        : $$"""{"result":{{result}},"jsonrpc":"2.0","id":{{id}}}""";
                },
            });

        sessions.LongestAnswer = Longest;

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        const string TooLong =
            "The session's browser server answered this call with 3 MiB, and BrowserAI takes at most 0.3 MiB in one answer. The answer was thrown away, so what the call did is not known. The session goes on. Ask for less of the page, or give the tool a 'filename' if it takes one. When every call on this page ends like this, open another page.";

        var answer = await rig.Client.SendAsync("tools/call", Navigate(rig));

        await Assert.That(answer.Result).IsNull();
        await Assert.That((int?)answer.Error?["code"]).IsEqualTo(-32603);
        await Assert.That((string?)answer.Error?["message"]).IsEqualTo(TooLong);
        await Assert.That((await RecordedSession.SettledRowAsync(rig.Session!, "browser_navigate")).Failure).IsEqualTo(TooLong);

        // As long as it may be, to the byte, and then the ordinary answer.
        rig.Child.Tools["browser_navigate"] = new FakeToolBehaviour
        {
            RawLineFor = static id =>
            {
                var around = $$"""{"result":{"content":[{"type":"text","text":""}]},"jsonrpc":"2.0","id":{{id}}}""".Length;

                return $$"""{"result":{"content":[{"type":"text","text":"{{new string('y', Longest - around)}}"}]},"jsonrpc":"2.0","id":{{id}}}""";
            },
        };

        await Assert.That(TextOf((await rig.Client.SendAsync("tools/call", Navigate(rig))).Result)).StartsWith("yyy");

        rig.Child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = PageAnswer };

        await Assert.That(TextOf((await rig.Client.SendAsync("tools/call", Navigate(rig))).Result)).IsEqualTo(Page);
    }

    private const string Page = "Page URL: data:text/html,<h1>ok</h1>";

    private const string PageAnswer = $$"""{"content":[{"type":"text","text":"{{Page}}"}]}""";

    /// <summary>What a caller reads of an answer of the browser server that BrowserAI could not read.</summary>
    private const string Unreadable =
        "The session's browser server answered this call with something that BrowserAI could not read, so what the call did is not known. The session goes on. Look at the page before you make the call again.";

    private static int LinesLogged(McpTestHarness rig) => rig.Logs.Records.Count(SaysWrittenAgain);

    private static bool SaysWrittenAgain(LogRecord record) => record.Message.Contains(WrittenAgain, StringComparison.Ordinal);

    private static JsonObject Navigate(McpTestHarness rig) => new()
    {
        ["name"] = "browser_navigate",
        ["arguments"] = new JsonObject
        {
            ["session"] = rig.Session,
            ["why"] = "the suite reading an answer whose bytes were not kept",
            ["url"] = "data:text/html,<h1>ok</h1>",
        },
    };
}
