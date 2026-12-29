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
        const string Page = "Page URL: data:text/html,<h1>ok</h1>";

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
    /// An answer that is no JSON-RPC message goes no further, because any part of it may be wrong. Its call ends with an
    /// error all the same: the browser server has answered and will not do so again. The next call is not touched.
    /// </summary>
    [Test]
    public async Task AnAnswerThatCannotBeReadEndsItsCallAndNoOther()
    {
        const string Page = "Page URL: data:text/html,<h1>ok</h1>";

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
