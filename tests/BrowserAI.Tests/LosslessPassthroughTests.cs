// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Tests;

/// <summary>What the caller receives is what the child wrote, held on bytes.</summary>
/// <remarks>
/// <para>
/// A dropped tool, a dropped property, a content block of an unknown type that disappears, a
/// cancellation that never leaves the process: each looks like success, with no error anywhere.
/// </para>
/// <para>
/// The assertions are on byte spans, taken with <see cref="JsonSpan"/>, which shares nothing with the
/// product's own reader. Comparing two parsed objects would hide escaping, whitespace and number forms,
/// which are what a proxy must not change.
/// </para>
/// <para>
/// One answer is rewritten: upstream's <c>install-browser</c> advice in an error, which
/// <c>ProvisioningRemediationTests</c> holds.
/// </para>
/// </remarks>
internal sealed class LosslessPassthroughTests
{
    /// <summary>
    /// The two SDK client calls whose typed results lose data. Neither may appear in the product.
    /// </summary>
    private static readonly string[] LossyClientCalls = ["ListToolsAsync", "CallToolAsync"];

    /// <summary>The order the double serves its tools in.</summary>
    private static readonly List<string> ToolOrder = ["browser_navigate", "browser_click", "browser_snapshot"];

    /// <summary>
    /// One result with the characters the SDK's default encoder escapes, and three number forms that a
    /// parser does not give back.
    /// </summary>
    /// <remarks>
    /// An escape that the child chose to write has a test of its own, because a raw string literal cannot
    /// hold one.
    /// </remarks>
    private const string AwkwardResult =
        """{"content":[{"type":"text","text":"Page URL: `x` it's <b>&amp;</b> café -- ünïcødé"}],"structuredContent":{"ratio":1.0e2,"count":1.500,"negative":-0,"depth":{"a":{"b":[1,2,3]}}},"x-browserai-unknown-member":true}""";

    [Test]
    public async Task AResultArrivesAtTheCallerAsTheExactBytesTheChildWrote()
    {
        var (child, caller) = await RoundTripAsync(AwkwardResult);

        await Assert.That(caller).IsEquivalentTo(child);

        // The line above would also pass with both sides empty, so these name what must be there. First the
        // characters the SDK's default encoder escapes.
        await Assert.That(Text(caller)).Contains("`x` it's <b>&amp;</b>");
        await Assert.That(Text(caller)).Contains("ünïcødé");

        // Number forms that a parser which keeps only the value does not give back.
        await Assert.That(Text(caller)).Contains("1.0e2");
        await Assert.That(Text(caller)).Contains("1.500");
        await Assert.That(Text(caller)).Contains("-0");
        await Assert.That(Text(caller)).Contains("x-browserai-unknown-member");
    }

    [Test]
    public async Task AnEscapeTheChildChoseStaysAnEscape()
    {
        // A verbatim string, so that the backslashes reach the JSON and the child writes its escapes. A
        // JsonNode round trip would decode them and write the characters raw: the same value in other bytes.
        // So the payload is cut out of the frame, and is not parsed and written again.
        const string Escaped = @"{""content"":[{""type"":""text"",""text"":""caf\u00e9 \u2014 \/""}]}";

        var (child, caller) = await RoundTripAsync(Escaped);

        await Assert.That(caller).IsEquivalentTo(child);
        await Assert.That(Text(caller)).Contains(@"caf\u00e9");
        await Assert.That(Text(caller)).Contains(@"\u2014");
        await Assert.That(Text(caller)).Contains(@"\/");
    }

    [Test]
    public async Task AnUnknownContentTypeSurvivesTheTrip()
    {
        // The SDK's typed path deletes this block: ContentBlock's converter throws on an unknown type, and the
        // server turns that into a success with isError and without the block.
        const string Unknown =
            """{"content":[{"type":"x-browserai-unknown","payload":"still here"},{"type":"text","text":"and this"}]}""";

        var (child, caller) = await RoundTripAsync(Unknown);

        await Assert.That(caller).IsEquivalentTo(child);
        await Assert.That(Text(caller)).Contains("x-browserai-unknown");
        await Assert.That(Text(caller)).Contains("still here");
    }

    [Test]
    public async Task AnUnknownPropertyOnAKnownBlockSurvivesTheTrip()
    {
        // The SDK's converter keeps the block and drops the property, which is right for a client and loses
        // data in a proxy.
        const string Extra =
            """{"content":[{"type":"text","text":"ok","x-browserai-hint":{"kept":true},"annotations":{"audience":["user"]}}]}""";

        var (child, caller) = await RoundTripAsync(Extra);

        await Assert.That(caller).IsEquivalentTo(child);
        await Assert.That(Text(caller)).Contains("x-browserai-hint");
    }

    [Test]
    public async Task AnImagePayloadArrivesByteIdentical()
    {
        var image = Convert.ToBase64String(Enumerable.Range(0, 4096).Select(value => (byte)value).ToArray());

        // Embedded raw and not through JsonSerializer.Serialize, which would escape base64's '+' and '/' on
        // the double's side and hide what is measured.
        //
        // Three '$', because the literal ends in two closing braces of its own, and an interpolated raw string
        // allows one fewer than it has leading '$' characters.
        var result =
            $$$"""{"content":[{"type":"image","data":"{{{image}}}","mimeType":"image/png","annotations":{"priority":0.5}}],"isError":false}""";

        var (child, caller) = await RoundTripAsync(result);

        await Assert.That(caller).IsEquivalentTo(child);
        await Assert.That(image).Contains("+");
        await Assert.That(Text(caller)).Contains(image);
    }

    [Test]
    public async Task AnIsErrorBodyIsPreservedVerbatim()
    {
        // A tool's failure is data and not a protocol error: a success envelope with isError, and upstream's
        // own text for the model to read.
        const string Failure =
            """{"content":[{"type":"text","text":"Error: page.goto: net::ERR_NAME_NOT_RESOLVED at https://nope.invalid/"}],"isError":true,"x-browserai-cause":"dns"}""";

        var (child, caller) = await RoundTripAsync(Failure);

        await Assert.That(caller).IsEquivalentTo(child);
        await Assert.That(Text(caller)).Contains("\"isError\":true");
        await Assert.That(Text(caller)).Contains("x-browserai-cause");
    }

    [Test]
    public async Task AnOversizedPayloadArrivesByteIdentical()
    {
        const int Size = 2 * 1024 * 1024;
        var text = new string('a', Size);

        var (child, caller) = await RoundTripAsync(
            $$"""{"content":[{"type":"text","text":{{JsonSerializer.Serialize(text)}}}]}""");

        await Assert.That(caller.Length).IsGreaterThanOrEqualTo(Size);

        // Compared as spans: IsEquivalentTo walks a collection element by element and takes more than two
        // minutes at 2 MiB. The offset of the first difference is what a failure names.
        await Assert.That(FirstDifference(child, caller)).IsEqualTo(-1);
    }

    /// <summary>
    /// A call that names a file comes back byte-identical too, with the file where the child put it.
    /// </summary>
    [Test]
    public async Task ACallThatNamesAFileComesBackByteIdenticalWithNothingAppended()
    {
        // A character outside ASCII and a member no contract knows.
        const string Escaped =
            @"{""content"":[{""type"":""text"",""text"":""- [Screenshot](café.png) -- done""}],""x-browserai-unknown-member"":true}";

        await using var sessions = await RigSessionEnvironment.CreateAsync(child =>
            child.Tools["browser_take_screenshot"] = new FakeToolBehaviour
            {
                RawResult = Escaped,
                WritesArtifactBytes = 32,
            });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var response = await rig.Client.SendAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_take_screenshot",
            ["arguments"] = new JsonObject
            {
                [SessionToolSurface.SessionParameter] = rig.Session!,
                [SessionToolSurface.WhyParameter] = "the suite exercising this call",
                ["filename"] = "login.png",
            },
        });

        var child = JsonSpan.MemberOf(SentByChild(rig, "result"), "result");
        var caller = JsonSpan.MemberOf(response.Frame, "result");

        await Assert.That(caller).IsEquivalentTo(child);

        // Said separately, because two empty answers would be identical too.
        await Assert.That(Text(caller)).Contains(@"café.png");
        await Assert.That(Text(caller)).Contains("x-browserai-unknown-member");

        // The argument reached the child as the caller spelled it. A proxy that rewrote `filename` on the way
        // in would satisfy every assertion above.
        var forwarded = rig.Child.FramesReceived
            .Select(FrameChannel.TextOf)
            .Last(frame => frame.Contains("browser_take_screenshot", StringComparison.Ordinal));

        await Assert.That((string?)JsonNode.Parse(forwarded)!["params"]!["arguments"]!["filename"])
            .IsEqualTo("login.png");

        // In the output root itself, where the child resolved it, with no folder for its type.
        var expected = Path.Combine(rig.Session!, SessionLayout.OutputFolderName, "login.png");

        await Assert.That(File.Exists(expected)).IsTrue();
        await Assert.That(Directory.Exists(Path.Combine(rig.Session!, SessionLayout.OutputFolderName, "page"))).IsFalse();
    }

    /// <summary>
    /// An answer whose text holds half a character comes back as the child wrote it, on the two answers
    /// whose text BrowserAI reads.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The child is JavaScript, which cuts a string by its code units and can write half of a surrogate
    /// pair as an escape. .NET throws when it reads such a string, and BrowserAI reads the text of an error
    /// answer and of a screenshot's answer.
    /// </para>
    /// <para>
    /// The SDK (2.5.0) throws on such an answer itself where it records a trace or logs at
    /// <see cref="LogLevel.Trace"/>. The product does neither, so this test runs outside the test's own
    /// trace and at the product's level.
    /// </para>
    /// </remarks>
    [Test]
    [Arguments("browser_navigate", true)]
    [Arguments("browser_take_screenshot", false)]
    public async Task AnAnswerWithHalfACharacterInItsTextComesBackAsTheChildWroteIt(string tool, bool isError)
    {
        var result = @"{""content"":[{""type"":""text"",""text"":""### Page\n- Page Title: cut here \ud83d""}]"
            + (isError ? @",""isError"":true}" : "}");

        Activity.Current = null;

        await using var sessions = await RigSessionEnvironment.CreateAsync(child =>
            child.Tools[tool] = new FakeToolBehaviour { RawResult = result });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions, minimumLevel: LogLevel.Information);

        var response = await rig.Client.SendAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = new JsonObject
            {
                [SessionToolSurface.SessionParameter] = rig.Session!,
                [SessionToolSurface.WhyParameter] = "the suite exercising this call",
            },
        });

        await Assert.That(Text(JsonSpan.MemberOf(response.Frame, "result"))).IsEqualTo(result);
    }

    /// <summary>
    /// The index of the first differing byte, or <c>-1</c> when the two are identical. A difference in
    /// length alone is reported at the end of the shorter span.
    /// </summary>
    private static int FirstDifference(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        if (expected.SequenceEqual(actual))
        {
            return -1;
        }

        var shared = Math.Min(expected.Length, actual.Length);

        for (var i = 0; i < shared; i++)
        {
            if (expected[i] != actual[i])
            {
                return i;
            }
        }

        return shared;
    }

    [Test]
    public async Task AChildJsonRpcErrorReachesTheCallerUnchanged()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                ErrorCode = -32000,
                ErrorMessage = "the fake child refused this navigation",
                RawErrorData = """{"reason":"programmed","nested":{"depth":2}}""",
            });

        var response = await rig.Client.SendAsync("tools/call", Call(rig, "browser_navigate"));

        await Assert.That(response.Error).IsNotNull();

        // The bytes: code, message and data, all as the child wrote them.
        await Assert.That(JsonSpan.MemberOf(response.Frame, "error"))
            .IsEquivalentTo(JsonSpan.MemberOf(SentByChild(rig, "error"), "error"));

        // The SDK puts `Request failed (remote): ` in front of a message read off its exception, so the proxy
        // reads the child's frame instead. SdkErrorShapeTests holds that fact.
        await Assert.That(response.Error!["message"]!.GetValue<string>())
            .IsEqualTo("the fake child refused this navigation");

        await Assert.That(response.Error["code"]!.GetValue<int>()).IsEqualTo(-32000);
        await Assert.That(response.Error["data"]!.ToJsonString())
            .IsEqualTo("""{"reason":"programmed","nested":{"depth":2}}""");
    }

    [Test]
    public async Task CancellingACallIsObservedAtTheFakeChild()
    {
        // Held, not delayed: a child parked inside its own dispatch could not hear the notification this test
        // is about.
        using var release = new CancellationTokenSource();

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                RawResult = """{"content":[{"type":"text","text":"too late"}]}""",
                HoldUntil = Task.Delay(Timeout.Infinite, release.Token),
            });

        var id = await rig.Client.BeginAsync("tools/call", Call(rig, "browser_navigate"));

        await WaitUntilAsync(() => rig.Child.MethodsReceived.Contains("tools/call"));

        // The caller cancels as a caller does: a notification that names the id it sent.
        await rig.Client.NotifyAsync(
            "notifications/cancelled",
            new JsonObject { ["requestId"] = id, ["reason"] = "the test changed its mind" });

        await WaitUntilAsync(() => rig.Child.MethodsReceived.Contains("notifications/cancelled"));

        // It names the id BrowserAI sent to the child, and not merely some cancellation.
        var cancelled = rig.Child.FramesReceived
            .Select(frame => JsonNode.Parse(FrameChannel.TextOf(frame)))
            .Single(node => node?["method"]?.GetValue<string>() == "notifications/cancelled");

        var call = rig.Child.FramesReceived
            .Select(frame => JsonNode.Parse(FrameChannel.TextOf(frame)))
            .Single(node => node?["method"]?.GetValue<string>() == "tools/call");

        await Assert.That(cancelled!["params"]!["requestId"]!.GetValue<string>())
            .IsEqualTo(call!["id"]!.GetValue<string>());

        // Exactly one: the SDK sends this notification itself (ModelContextProtocol 2.4.0 and later), so a
        // product that sends one as well sends it twice.
        await Assert.That(rig.Child.MethodsReceived.Count(method => method == "notifications/cancelled")).IsEqualTo(1);

        await release.CancelAsync();
    }

    [Test]
    public async Task AChildProgressNotificationReachesTheCallerUnderTheCallersToken()
    {
        const string Token = "caller-chose-this";

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                RawResult = """{"content":[{"type":"text","text":"done"}]}""",
                ProgressUpdates = 2,
            });

        var parameters = Call(rig, "browser_navigate");
        parameters["_meta"] = new JsonObject { ["progressToken"] = Token };

        _ = await rig.Client.RoundTripAsync("tools/call", parameters);

        // The relay is asynchronous, so a notification may arrive after the result of its call, and a client
        // sees only what it reads.
        await rig.Client.ReadUntilAsync(() => ProgressFrames(rig).Count >= 2);

        var relayed = ProgressFrames(rig);

        await Assert.That(relayed.Count).IsGreaterThanOrEqualTo(2);

        // The caller's own token. With another one the caller would never match a progress report to its call.
        foreach (var frame in relayed)
        {
            await Assert.That(frame!["params"]!["progressToken"]!.GetValue<string>()).IsEqualTo(Token);
        }
    }

    /// <summary>A burst of notifications reaches the caller in the order the child wrote it.</summary>
    /// <remarks>
    /// The SDK starts the handling of each inbound message without waiting for it, so a burst can be
    /// relayed in any order. One burst comes out right most of the time on a quiet machine, so this sends
    /// 12 rounds of 16 and names every round that came out wrong.
    /// </remarks>
    [Test]
    public async Task ABurstOfChildNotificationsReachesTheCallerInTheOrderTheChildWroteIt()
    {
        const int Burst = 16;
        const int Rounds = 12;

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                RawResult = """{"content":[{"type":"text","text":"done"}]}""",
                ProgressUpdates = Burst,
            });

        var expected = Enumerable.Range(1, Burst).ToList();
        var outOfOrder = new List<string>();

        for (var round = 1; round <= Rounds; round++)
        {
            var before = ProgressFrames(rig).Count;

            var parameters = Call(rig, "browser_navigate");
            parameters["_meta"] = new JsonObject { ["progressToken"] = $"round-{round.ToString(CultureInfo.InvariantCulture)}" };

            _ = await rig.Client.RoundTripAsync("tools/call", parameters);

            // A client sees only what it reads, and the relay is asynchronous.
            await rig.Client.ReadUntilAsync(() => ProgressFrames(rig).Count >= before + Burst);

            var arrived = ProgressFrames(rig)
                .Skip(before)
                .Take(Burst)
                .Select(frame => frame!["params"]!["progress"]!.GetValue<int>())
                .ToList();

            if (!arrived.SequenceEqual(expected))
            {
                outOfOrder.Add($"round {round.ToString(CultureInfo.InvariantCulture)}: {string.Join(",", arrived)}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, outOfOrder))
            .IsEmpty()
            .Because("the child wrote 1..16 and the caller must read 1..16, however the SDK dispatched them");

        // The control: a rig that stopped relaying would report no wrong round.
        await Assert.That(ProgressFrames(rig).Count).IsEqualTo(Burst * Rounds);
    }

    [Test]
    public async Task AChildThatDiesMidCallProducesANamedErrorRatherThanASuccess()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour { DieWithoutAnswering = true });

        var response = await rig.Client.SendAsync("tools/call", Call(rig, "browser_navigate"));

        // A JSON-RPC error. The SDK by itself makes a success of it, with isError inside the body.
        await Assert.That(response.Result).IsNull();
        await Assert.That(response.Error).IsNotNull();
        await Assert.That(response.Error!["code"]!.GetValue<int>()).IsEqualTo((int)McpErrorCode.InternalError);

        // In words a model can act on: the tool, the session, and the call that brings the session back. The
        // exception's name belongs in the log.
        var message = response.Error["message"]!.GetValue<string>();

        await Assert.That(message).DoesNotContain("Exception").Because(message);
        await Assert.That(message).Contains("'browser_navigate'").Because(message);
        await Assert.That(message).Contains(SessionPath.For(rig.Session!).FullPath).Because(message);
        await Assert.That(message).Contains(SessionToolSurface.Resume).Because(message);
        await Assert.That(rig.Child.HasStopped).IsTrue();
    }

    /// <summary>
    /// <c>tools/list</c> is the one answer that is rewritten, and upstream's names, order and extension
    /// members survive it.
    /// </summary>
    /// <remarks>
    /// BrowserAI puts its own tools in front and adds <c>session</c> and <c>why</c> to every upstream
    /// schema, after the tool's own properties. The rewrite works on the parsed <see cref="JsonNode"/>,
    /// because a typed round trip drops members it does not know. The rig hands it a list in the place of
    /// the one compiled into the product.
    /// </remarks>
    [Test]
    public async Task ToolsListKeepsUpstreamsNamesOrderAndExtensionsThroughTheRewrite()
    {
        // The order matters: callers cache prompts on it, and a rewrite that reordered would cost a cache miss
        // on every call, with no error.
        const string Tools =
            """{"tools":[{"name":"browser_navigate","description":"a","inputSchema":{"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","properties":{"url":{"type":"string","x-vendor-hint":"absolute"}},"required":["url"]},"x-tool-extension":{"kept":true}},{"name":"browser_click","description":"b","inputSchema":{"type":"object","properties":{}}},{"name":"browser_snapshot","description":"c","inputSchema":{"type":"object","properties":{}}}]}""";

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(toolsList: Tools);

        var response = await rig.Client.SendAsync("tools/list");

        var names = response.Result!["tools"]!.AsArray()
            .Select(tool => tool!["name"]!.GetValue<string>())
            .ToList();

        await Assert.That(names).IsEquivalentTo([.. SessionToolSurface.Names, .. ToolOrder]);

        // A typed ListToolsResult round trip drops the first of these, because the SDK's Tool keeps no unknown
        // members.
        await Assert.That(Text(JsonSpan.MemberOf(response.Frame, "result"))).Contains("x-tool-extension");
        await Assert.That(Text(JsonSpan.MemberOf(response.Frame, "result"))).Contains("x-vendor-hint");

        var navigate = response.Result["tools"]![SessionToolSurface.Names.Count]!;

        // `session` and `why` are appended, so `url` keeps its position, and both are required beside what
        // upstream already required.
        await Assert.That(string.Join(",", navigate["inputSchema"]!["properties"]!.AsObject().Select(property => property.Key)))
            .IsEqualTo("url,session,why");

        await Assert.That(navigate["inputSchema"]!["required"]!.ToJsonString()).IsEqualTo("""["url","session","why"]""");

        // A tool that declares no properties gains both as well.
        var click = response.Result["tools"]![SessionToolSurface.Names.Count + 1]!;
        await Assert.That(click["inputSchema"]!["properties"]!["session"]).IsNotNull();
        await Assert.That(click["inputSchema"]!["properties"]!["why"]).IsNotNull();
        await Assert.That(click["inputSchema"]!["required"]!.ToJsonString()).IsEqualTo("""["session","why"]""");
    }

    /// <summary>
    /// A tool with a BrowserAI note keeps upstream's own description, unchanged, with the note after it,
    /// and everything else about the tool is what the child listed.
    /// </summary>
    /// <remarks>
    /// A note stands beside the tool's verdict in <c>tool-verdicts.json</c> and is BrowserAI's advice about
    /// that one tool.
    /// </remarks>
    [Test]
    public async Task ANotedToolKeepsUpstreamsDescriptionAndGainsTheNoteAfterIt()
    {
        const string Tools =
            """{"tools":[{"name":"browser_take_screenshot","description":"upstream's own words","inputSchema":{"type":"object","properties":{"fullPage":{"type":"boolean","x-vendor-hint":"kept"}}},"x-tool-extension":{"kept":true}},{"name":"browser_snapshot","description":"c","inputSchema":{"type":"object","properties":{}}}]}""";

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(toolsList: Tools);

        var response = await rig.Client.SendAsync("tools/list");
        var tools = response.Result!["tools"]!.AsArray();
        var screenshot = tools.Single(tool => (string?)tool!["name"] == "browser_take_screenshot")!;
        var snapshot = tools.Single(tool => (string?)tool!["name"] == "browser_snapshot")!;
        var note = RepositoryVerdicts.Committed.Find("browser_take_screenshot")!.Note!;

        await Assert.That((string?)screenshot["description"]).IsEqualTo("upstream's own words" + SessionToolSurface.NoteMarker + note);
        await Assert.That((string?)snapshot["description"]).IsEqualTo("c");

        // Everything else is the child's: the extension, and the schema's own member.
        await Assert.That(screenshot["x-tool-extension"]!.ToJsonString()).IsEqualTo("""{"kept":true}""");
        await Assert.That((string?)screenshot["inputSchema"]!["properties"]!["fullPage"]!["x-vendor-hint"]).IsEqualTo("kept");
    }

    [Test]
    public async Task ThereIsNoTypedToolHandlerLeftToFallBackTo()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync();
        var options = rig.Proxy.ServerOptions();

        // With no typed handler, a filter that stopped answering gives the caller -32601, which is loud, and
        // not a quietly re-serialised answer.
        await Assert.That(options.Handlers.ListToolsHandler is null).IsTrue();
        await Assert.That(options.Handlers.CallToolHandler is null).IsTrue();

        // The filter that takes their place is registered on the options, where a server without dependency
        // injection can reach it. WithMessageFilters is an extension in the hosting package.
        await Assert.That(options.Filters.Message.IncomingFilters.Count).IsEqualTo(1);

        // Still advertised: Capabilities.Tools decides that, whether or not a handler exists.
        await Assert.That(options.Capabilities?.Tools).IsNotNull();
    }

    [Test]
    public async Task TheProductNeverCallsTheOverloadThatDropsToolsSilently()
    {
        // The SDK's convenience ListToolsAsync drops tools whose x-mcp-header annotations fail its validation,
        // without an error. The product calls neither overload: it sends tools/list as a raw JsonRpcRequest.
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            offenders.AddRange(LossyClientCalls
                .Where(needle => code.Contains(needle, StringComparison.Ordinal))
                .Select(needle => $"{Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName)}: calls '{needle}'"));
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    [Test]
    public async Task AFrameThatFailsToParseIsAnsweredRatherThanOnlyLogged()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync();

        // Valid JSON up to and including the id, then not. A transport that only logs this leaves the sender
        // waiting for an answer that never comes.
        await rig.Client.SendRawAsync("""{"jsonrpc":"2.0","id":4242,"method":"tools/list","params":{"broken":}""");

        var answer = await rig.Client.AwaitAsync(4242, "the malformed frame");

        await Assert.That(answer.Error).IsNotNull();
        await Assert.That(answer.Error!["code"]!.GetValue<int>()).IsEqualTo((int)McpErrorCode.ParseError);
        await Assert.That(rig.Logs.Logged("could not be parsed and was dropped")).IsTrue();

        // The session survives it: one bad frame must not end a conversation.
        var tools = await rig.Client.RoundTripAsync("tools/list");
        await Assert.That(tools["tools"]!.AsArray().Count).IsEqualTo(SessionToolSurface.Names.Count + 2);
    }

    [Test]
    public async Task AFrameWithNoRecoverableIdIsDroppedLoudlyRatherThanAnswered()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync();

        // Nothing to answer to. An invented id would resolve a request the caller never made.
        await rig.Client.SendRawAsync("""{"jsonrpc":"2.0","method":"tools/list","params":{""");

        var tools = await rig.Client.RoundTripAsync("tools/list");

        await Assert.That(tools["tools"]!.AsArray().Count).IsEqualTo(SessionToolSurface.Names.Count + 2);
        await Assert.That(rig.Logs.Logged("could not be parsed and was dropped")).IsTrue();
        await Assert.That(rig.Logs.Logged("answered -32700")).IsFalse();
    }

    /// <summary>
    /// One <c>tools/call</c>, naming the rig's own session. Without a session BrowserAI refuses the call
    /// and it never reaches the child.
    /// </summary>
    private static JsonObject Call(McpTestHarness rig, string tool)
    {
        var arguments = new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>" };

        if (rig.Session is { } session)
        {
            arguments["session"] = session;
            arguments["why"] = "the suite exercising this call";
        }

        return new JsonObject { ["name"] = tool, ["arguments"] = arguments };
    }

    /// <summary>
    /// Neither injected parameter reaches the child, and everything the caller wrote beside them does.
    /// </summary>
    /// <remarks>
    /// The child's own schema does not know <c>session</c> and <c>why</c>, and what it does with an unknown
    /// key is upstream's decision for each tool. This reads the frame the double received, because the
    /// parameters are taken off a copy inside the proxy.
    /// </remarks>
    [Test]
    public async Task NeitherInjectedParameterReachesTheChildAndEverythingElseDoes()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync();

        _ = await rig.Client.SendAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject
            {
                ["url"] = "data:text/html,<h1>ok</h1>",
                [SessionToolSurface.SessionParameter] = rig.Session!,
                [SessionToolSurface.WhyParameter] = "establishing that the page loads at all before anything else is tried",
            },
        });

        var forwarded = rig.Child.FramesReceived
            .Select(FrameChannel.TextOf)
            .Last(frame => frame.Contains("browser_navigate", StringComparison.Ordinal));

        var arguments = JsonNode.Parse(forwarded)!["params"]!["arguments"]!.AsObject();

        await Assert.That(arguments[SessionToolSurface.SessionParameter]).IsNull();
        await Assert.That(arguments[SessionToolSurface.WhyParameter]).IsNull();

        // The whole frame: a `why` left anywhere in the forwarded params is one upstream may act on.
        await Assert.That(forwarded).DoesNotContain("establishing that the page loads");

        // The positive control. An argument the tool's schema does not carry is refused before anything is
        // forwarded, which UnrecognisedArgumentTests holds.
        await Assert.That((string?)arguments["url"]).IsEqualTo("data:text/html,<h1>ok</h1>");
        await Assert.That(arguments.Select(argument => argument.Key)).IsEquivalentTo((string[])["url"]);
    }

    /// <summary>
    /// The metadata a request at <c>2026-07-28</c> says of itself never reaches a child, and whatever else
    /// a client puts in <c>_meta</c> does.
    /// </summary>
    /// <remarks>
    /// The child was told at its start that it speaks <c>2025-11-25</c> and which client opened it, so
    /// these keys would contradict its own handshake. They belong to the connection between BrowserAI and
    /// its caller.
    /// </remarks>
    [Test]
    public async Task TheRequestsOwnMetadataOfTheNewRevisionNeverReachesTheChild()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync();

        var envelope = new JsonObject
        {
            ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
            ["io.modelcontextprotocol/clientInfo"] = new JsonObject { ["name"] = "claude-code", ["version"] = "2.1.358" },
            ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
            ["io.modelcontextprotocol/logLevel"] = "info",
        };

        // With nothing beside it, none of it arrives.
        _ = await rig.Client.SendAsync("tools/call", carrying(envelope.DeepClone().AsObject()));
        await Assert.That(metaOf(lastCall()).ToJsonString()).IsEqualTo("{}").Because(lastCall().ToJsonString());

        // With the client's own key beside it, that key is what arrives.
        var mixed = envelope.DeepClone().AsObject();
        mixed["claudecode/toolUseId"] = "toolu_1";
        _ = await rig.Client.SendAsync("tools/call", carrying(mixed));
        await Assert.That(metaOf(lastCall()).ToJsonString()).IsEqualTo("""{"claudecode/toolUseId":"toolu_1"}""");

        // Without what the SDK's own client writes there in this process: its trace context, which it adds
        // while something listens to its activities, and the test framework does.
        static JsonObject metaOf(JsonNode call)
        {
            var meta = call["params"]!["_meta"]?.DeepClone().AsObject() ?? [];

            foreach (var key in (string[])["traceparent", "tracestate", "baggage"])
            {
                _ = meta.Remove(key);
            }

            return meta;
        }

        JsonObject carrying(JsonObject meta)
        {
            var parameters = Call(rig, "browser_navigate");
            parameters["_meta"] = meta;
            return parameters;
        }

        JsonNode lastCall() => JsonNode.Parse(rig.Child.FramesReceived
            .Select(FrameChannel.TextOf)
            .Last(frame => frame.Contains("browser_navigate", StringComparison.Ordinal)))!;
    }

    private static string Text(byte[] span) => Encoding.UTF8.GetString(span);

    private static List<JsonNode?> ProgressFrames(McpTestHarness rig) =>
        [.. rig.Client.FramesReceived
            .Select(frame => JsonNode.Parse(FrameChannel.TextOf(frame)))
            .Where(node => node?["method"]?.GetValue<string>() == "notifications/progress")];

    /// <summary>The last frame the double sent that carries the named member.</summary>
    private static byte[] SentByChild(McpTestHarness rig, string member) =>
        rig.Child.FramesSent.Last(frame => JsonSpan.Has(frame, member));

    /// <summary>
    /// Drives one <c>tools/call</c> and returns the <c>result</c> span from each end of the proxy.
    /// </summary>
    private static async Task<(byte[] Child, byte[] Caller)> RoundTripAsync(string rawResult)
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = rawResult });

        var response = await rig.Client.SendAsync("tools/call", Call(rig, "browser_navigate"));

        if (response.Error is { } error)
        {
            throw new InvalidOperationException($"The call failed instead of returning a result: {error.ToJsonString()}");
        }

        return (JsonSpan.MemberOf(SentByChild(rig, "result"), "result"), JsonSpan.MemberOf(response.Frame, "result"));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TestDefaults.InProcessHang;

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The condition never became true within the rig's patience.");
            }

            await Task.Delay(5);
        }
    }
}

/// <summary>What the SDK does with a remote error, which the product works around.</summary>
/// <remarks>
/// The product does not travel this path, so nothing else would notice a change of the SDK's that makes
/// the workaround unnecessary.
/// </remarks>
internal sealed class SdkErrorShapeTests
{
    [Test]
    public async Task TheSdkStillPrefixesARemoteErrorMessageAndStillKeepsItsData()
    {
        var hop = new PipeDuplex("sdk error hop");
        var child = new FakePlaywrightChild(hop);

        child.Tools["browser_navigate"] = new FakeToolBehaviour
        {
            ErrorCode = -32000,
            ErrorMessage = "the fake child refused this navigation",
            RawErrorData = """{"reason":"programmed"}""",
        };

        child.Start();

        var client = await McpClient.CreateAsync(
            new PipeClientTransport(hop),
            TestDefaults.ClientOptions(TestDefaults.ChildProtocolCeiling));

        try
        {
            var request = new JsonRpcRequest
            {
                Id = new RequestId("sdk-error-1"),
                Method = RequestMethods.ToolsCall,
                Params = new JsonObject
                {
                    ["name"] = "browser_navigate",
                    ["arguments"] = new JsonObject(),
                },
            };

            var failure = await Assert.ThrowsAsync<McpProtocolException>(
                async () => await client.SendRequestAsync(request));

            // The prefix: a proxy that read its message off this exception would have to strip it.
            await Assert.That(failure!.Message).IsEqualTo("Request failed (remote): the fake child refused this navigation");
            await Assert.That((int)failure.ErrorCode).IsEqualTo(-32000);

            // `data` is taken apart into Exception.Data and is not lost.
            await Assert.That(failure.Data.Count).IsGreaterThan(0);
        }
        finally
        {
            await client.DisposeAsync();
            await hop.CompleteWritersAsync();
            await child.DisposeAsync();
        }
    }
}
