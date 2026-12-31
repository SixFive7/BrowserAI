// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;

namespace BrowserAI.Tests;

/// <summary>
/// The in-process layer: test client, BrowserAI and fake child over pipes, with no process and no
/// Node. Every capability of <see cref="FakePlaywrightChild"/> has a test here, but for its death
/// under a call, which <c>ErrorCatalogueTests</c> uses.
/// </summary>
/// <remarks>
/// This proves the framing, the serialisation and the proxy's handlers. Process launch, job
/// containment, standard error and exit codes need real processes and are proved elsewhere.
/// </remarks>
internal sealed class FakeChildHarnessTests
{
    private const string NavigateResult =
        """{"content":[{"type":"text","text":"Page URL: data:text/html,<h1>ok</h1>"}]}""";

    /// <summary>
    /// What this layer must not reach. Spelled in halves so that this file does not match its own
    /// scan; an exclusion for this file would be a hole in the rule.
    /// </summary>
    private static readonly string[] Forbidden =
    [
        "Job" + "Launcher",
        "Job" + "Object",
        "Launched" + "Process",
        "Process" + "StartInfo",
        "Raw" + "StdioClient",
        "Published" + "Slice",
        "Payload" + "Layout",
        "node" + ".exe",
    ];

    /// <summary>
    /// The caller's frames reach the child, and the child's answer reaches the caller.
    /// </summary>
    /// <remarks>
    /// There is no upper bound on the time here: a clock over four thread handoffs measures how
    /// busy the machine is. A rig that hangs is caught by <see cref="TestDefaults.InProcessHang"/>
    /// in the client, which names the method that did not answer.
    /// </remarks>
    [Test]
    public async Task ATestClientDrivesTheProxyToTheFakeChildAndBack()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult });

        var tools = await rig.Client.RoundTripAsync("tools/list");
        var call = await rig.Client.RoundTripAsync("tools/call", Call(rig, "browser_navigate"));

        // The child's two tools come after BrowserAI's own.
        await Assert.That(tools["tools"]!.AsArray().Count).IsEqualTo(SessionToolSurface.Names.Count + 2);
        await Assert.That(TextOf(call)).IsEqualTo("Page URL: data:text/html,<h1>ok</h1>");

        // The double really saw the call.
        await Assert.That(rig.Child.MethodsReceived).Contains("tools/call");
    }

    [Test]
    public async Task TheFakeChildServesACannedToolsList()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            toolsList: """{"tools":[{"name":"browser_take_screenshot","description":"Take a screenshot","inputSchema":{"type":"object","properties":{}}}]}""");

        var tools = await rig.Client.RoundTripAsync("tools/list");

        // Upstream's name, unchanged, after BrowserAI's own tools.
        await Assert.That(tools["tools"]!.AsArray().Count).IsEqualTo(SessionToolSurface.Names.Count + 1);
        await Assert.That(tools["tools"]![SessionToolSurface.Names.Count]!["name"]!.GetValue<string>())
            .IsEqualTo("browser_take_screenshot");
    }

    [Test]
    public async Task TheFakeChildReturnsAProgrammedResult()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools["browser_snapshot"] = new FakeToolBehaviour
            {
                RawResult = """{"content":[{"type":"text","text":"- heading \"ok\" [level=1]"}]}""",
            });

        var call = await rig.Client.RoundTripAsync("tools/call", Call(rig, "browser_snapshot"));

        await Assert.That(TextOf(call)).IsEqualTo("- heading \"ok\" [level=1]");

        // Success omits isError. A proxy that wrote it as false would already be changing the body.
        await Assert.That(call["isError"]).IsNull();
    }

    [Test]
    public async Task TheFakeChildInjectsAJsonRpcError()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour
            {
                ErrorCode = -32000,
                ErrorMessage = "the fake child refused this navigation",
                RawErrorData = """{"reason":"programmed"}""",
            });

        var response = await rig.Client.SendAsync("tools/call", Call(rig, "browser_navigate"));

        // Each part is asserted exactly, because each can get lost on its own on the way through
        // the proxy.
        await Assert.That(response.Error).IsNotNull();
        await Assert.That(response.Error!["code"]!.GetValue<int>()).IsEqualTo(-32000);

        // What the child sent, without the prefix "Request failed (remote): " that the SDK puts on
        // its exception: BrowserAI answers from the child's own error frame.
        await Assert.That(response.Error["message"]!.GetValue<string>())
            .IsEqualTo("the fake child refused this navigation");

        // `data` arrives unchanged too.
        await Assert.That(response.Error["data"]!.ToJsonString()).IsEqualTo("""{"reason":"programmed"}""");
    }

    [Test]
    public async Task TheFakeChildDelaysAResult()
    {
        var delay = TimeSpan.FromMilliseconds(150);
        var clock = new ManualClock();

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult, Delay = delay, DelayClock = clock });

        var before = rig.Client.FramesReceived.Count;
        var calling = rig.Client.RoundTripAsync("tools/call", Call(rig, "browser_navigate"));

        // On the test's own clock, because a slow round trip takes as long as the delay by itself. A child that does not
        // wait answers and arms no timer.
        await WaitUntilAsync(
            () => clock.UntilTheNewestTimerFires() is not null || calling.IsCompleted,
            "the fake child neither armed its delay nor answered");
        await Assert.That(clock.UntilTheNewestTimerFires()).IsEqualTo(delay);

        // The whole delay but its last moment, and no answer was written.
        clock.Advance(delay - TimeSpan.FromMilliseconds(1));
        await Assert.That(clock.UntilTheNewestTimerFires()).IsEqualTo(TimeSpan.FromMilliseconds(1));
        await Assert.That(rig.Client.FramesReceived.Count).IsEqualTo(before);

        clock.Advance(TimeSpan.FromMilliseconds(1));

        await Assert.That(TextOf(await calling)).IsEqualTo("Page URL: data:text/html,<h1>ok</h1>");
    }

    /// <summary>
    /// A call that takes longer than it may be waited for answers <c>still_running</c>, and the
    /// harness's client gives the test the child's result all the same.
    /// </summary>
    /// <remarks>
    /// Without this a busy PC hands a test the text of <c>still_running</c> in place of the result,
    /// and the test fails about something else.
    /// </remarks>
    [Test]
    public async Task TheClientFollowsACallThatIsStillRunningToTheChildsResult()
    {
        var clock = new ManualClock();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = NavigateResult, HoldUntil = held.Task },
            clock: clock);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var calling = rig.Client.RoundTripAsync("tools/call", Call(rig, "browser_navigate"));

        await WaitUntilAsync(
            () => rig.Child.ToolCallsReceived.Contains("browser_navigate"),
            "the call never reached the child");
        clock.Advance(RelayConstants.AnswerWithin + TimeSpan.FromSeconds(1));

        await WaitUntilAsync(
            () => rig.Client.FramesReceived.Any(static frame => StillRunning.Under(JsonNode.Parse(FrameChannel.TextOf(frame))!.AsObject()) is not null),
            "the caller was never told that the call still runs");
        held.SetResult();

        await Assert.That(TextOf(await calling)).IsEqualTo("Page URL: data:text/html,<h1>ok</h1>");
    }

    [Test]
    public async Task TheFakeChildReturnsAnUnknownContentType()
    {
        const string Unknown =
            """{"content":[{"type":"x-browserai-unknown","payload":"still here"}]}""";

        // Straight from the double: it really emits this block, byte for byte.
        await using (var direct = await McpTestHarness.DirectToTheChildAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = Unknown }))
        {
            var response = await direct.Client.SendAsync("tools/call", Call(direct, "browser_navigate"));

            await Assert.That(response.Frame.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Unknown)) >= 0).IsTrue();
        }

        // Through the proxy the block survives. The SDK's typed ContentBlock converter throws on a
        // type it does not know, and the caller would get an isError result without the block, so
        // the proxy must not read the content through it.
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools["browser_navigate"] = new FakeToolBehaviour { RawResult = Unknown });

        var throughTheProxy = await rig.Client.SendAsync("tools/call", Call(rig, "browser_navigate"));

        await Assert.That(throughTheProxy.Error).IsNull();
        await Assert.That(throughTheProxy.Result!["isError"]).IsNull();
        await Assert.That(throughTheProxy.Frame.AsSpan().IndexOf("x-browserai-unknown"u8) >= 0).IsTrue();
    }

    [Test]
    public async Task TheFakeChildReturnsAnOversizedPayload()
    {
        const int Size = 2 * 1024 * 1024;
        var text = new string('a', Size);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(child =>
            child.Tools["browser_snapshot"] = new FakeToolBehaviour
            {
                RawResult = $$"""{"content":[{"type":"text","text":{{JsonSerializer.Serialize(text)}}}]}""",
            });

        var call = await rig.Client.RoundTripAsync("tools/call", Call(rig, "browser_snapshot"));

        // A frame this large hangs a reader that takes one byte at a time, and deadlocks a pipe
        // with the default pause threshold of 64 KiB.
        await Assert.That(TextOf(call).Length).IsEqualTo(Size);
    }

    [Test]
    public async Task TheFakeChildAnswersServerDiscoverWithMethodNotFound()
    {
        await using var rig = await McpTestHarness.DirectToTheChildAsync();

        var response = await rig.Client.SendAsync("server/discover");

        // -32601, as @playwright/mcp 0.0.79 answers. BrowserAI's own end answers -32602, because
        // the SDK implements protocol 2026-07-28 and the child does not.
        await Assert.That(response.Error).IsNotNull();
        await Assert.That(response.Error!["code"]!.GetValue<int>()).IsEqualTo(-32601);
    }

    [Test]
    public async Task TheClientPinIsWhatSkipsTheDiscoverProbe()
    {
        // The SDK's own default.
        await Assert.That(new McpClientOptions().DiscoverProbeTimeout).IsEqualTo(TimeSpan.FromSeconds(5));

        // Pinned, as the product pins it: no probe is issued at all.
        await using (var pinned = await McpTestHarness.ThroughTheProxyAsync())
        {
            await Assert.That(pinned.Child.MethodsReceived).DoesNotContain("server/discover");
        }

        // Not pinned, against a double that answers: the probe is issued, so the check above can
        // fail.
        var (probedMethods, _) = await ConnectUnpinnedAsync(answersDiscover: true);
        await Assert.That(probedMethods).Contains("server/discover");

        // Not pinned, against a double that drops it: the connect waits the whole probe timeout and
        // reports nothing. The two milliseconds of slack are there because .NET's timer and
        // Stopwatch read different clocks, and a timeout can be seen to end a fraction of a
        // millisecond early.
        var (_, stalledFor) = await ConnectUnpinnedAsync(answersDiscover: false);
        await Assert.That(stalledFor).IsGreaterThanOrEqualTo(TestDefaults.DiscoverProbeTimeout - TimeSpan.FromMilliseconds(2));
    }

    [Test]
    public async Task TheRigDetectsAPipeNobodyClosed()
    {
        // The rig's own teardown check has to be able to fail: nobody has closed this hop.
        var hop = new PipeDuplex("a hop nobody closed");

        await Assert.That(hop.WhatIsStillLive()).IsNotNull();

        await hop.CompleteWritersAsync();

        await Assert.That(hop.WhatIsStillLive()).IsNull();
    }

    [Test]
    public async Task TheCapturingProviderRecordsWhatTheProxyLogged()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync();

        await Assert.That(rig.Logs.Logged($"negotiated={TestDefaults.ChildProtocolCeiling}")).IsTrue();
    }

    [Test]
    public async Task TheTUnitProviderRoutesRecordsIntoTheTestsOwnOutput()
    {
        var marker = $"tunit-logger-{Guid.NewGuid():N}";

        using (var provider = new TUnitLoggerProvider())
        {
            provider.CreateLogger("BrowserAI.Tests.Probe").LogProbe(marker);
        }

        await Assert.That(TestContext.Current!.GetStandardOutput()).Contains(marker);
    }

    [Test]
    public async Task NothingInThisLayerCanStartAProcessOrCreateAJob()
    {
        // No job and no process is left behind here, because this layer has no way to make one. The
        // files are named and not globbed, so that a renamed file fails this test and does not
        // silently leave the scan.
        string[] layer =
        [
            "tests/BrowserAI.Tests/FakeChildHarnessTests.cs",
            "tests/BrowserAI.Tests/LosslessPassthroughTests.cs",
            "tests/BrowserAI.Tests/Harness/JsonSpan.cs",
            "tests/BrowserAI.Tests/Harness/McpTestHarness.cs",
            "tests/BrowserAI.Tests/Harness/RigEnd.cs",
            "tests/BrowserAI.Tests/Harness/Patience.cs",
            "tests/BrowserAI.Tests/Harness/FakePlaywrightChild.cs",
            "tests/BrowserAI.Tests/Harness/PipeClientTransport.cs",
            "tests/BrowserAI.Tests/Harness/PipeDuplex.cs",
            "tests/BrowserAI.Tests/Harness/RawPipeClient.cs",
            "tests/BrowserAI.Tests/Harness/StillRunning.cs",
            "tests/BrowserAI.Tests/Harness/FrameChannel.cs",
            "tests/BrowserAI.Tests/Harness/TestDefaults.cs",
            "tests/BrowserAI.Tests/Harness/CapturingLoggerProvider.cs",
            "tests/BrowserAI.Tests/Harness/TUnitLoggerProvider.cs",
        ];

        var offenders = new List<string>();

        foreach (var relative in layer)
        {
            var file = new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, relative));

            if (!file.Exists)
            {
                offenders.Add($"{relative}: missing, so this scan no longer covers the layer it names");
                continue;
            }

            var code = await RepositoryLayout.ReadCodeAsync(file);

            offenders.AddRange(Forbidden
                .Where(needle => code.Contains(needle, StringComparison.Ordinal))
                .Select(needle => $"{relative}: reaches '{needle}', which this layer must not"));
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    /// <summary>
    /// A test run puts no window on the developer's screen and does not take the focus, whether the
    /// rig's children are real or doubles.
    /// </summary>
    [Test]
    public async Task NoRigOpensABrowserWindow()
    {
        await using var real = await RigSessionEnvironment.CreateAsync(realSessionChildren: true, opensDefaultSession: false);
        await using var doubles = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);

        await Assert.That(real.DefaultSessionHeaded).IsFalse();

        await Assert.That(doubles.DefaultSessionHeaded).IsFalse();

        // The value really reaches the browser: the product's own generator turns it into
        // upstream's `headless`.
        var generated = BrowserConfiguration.ForSession(
            SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), $"rig-headedness-{Guid.NewGuid():N}")),
            real.DefaultSessionHeaded,
            SessionManager.DefaultBrowser,
            transcript: false,
            RunOptions.Default);

        await Assert.That(generated.Opinions
            .Single(opinion => opinion.Path == "browser.launchOptions.headless")
            .Value.ToJsonString()).IsEqualTo("true");

        // `browser_close` is one of the denied tools. The idle close sends it to BrowserAI's own
        // child, which does not pass the verdicts.
        await Assert.That(RepositoryVerdicts.Committed.Decide("browser_navigate").Refusal).IsNull();
        await Assert.That(RepositoryVerdicts.TheDenials.Select(denial => denial.Name)).Contains(LiveSession.BrowserCloseTool);
    }

    /// <summary>
    /// One <c>tools/call</c> that names the rig's own session. A call without one is refused by
    /// BrowserAI and never reaches a child.
    /// </summary>
    private static JsonObject Call(McpTestHarness rig, string tool)
    {
        // An argument that a tool's schema does not have is refused, so only the tool that takes
        // `url` gets one.
        var arguments = tool is "browser_navigate"
            ? new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>" }
            : [];

        if (rig.Session is { } session)
        {
            arguments["session"] = session;
            arguments["why"] = "the suite exercising this call";
        }

        return new JsonObject { ["name"] = tool, ["arguments"] = arguments };
    }

    /// <summary>
    /// Connects an SDK client without a pinned protocol version straight to a double, and returns
    /// what the double heard and how long it took.
    /// </summary>
    private static async Task<(IReadOnlyList<string> Methods, TimeSpan Elapsed)> ConnectUnpinnedAsync(bool answersDiscover)
    {
        var hop = new PipeDuplex("probe hop");
        var child = new FakePlaywrightChild(hop) { AnswersDiscover = answersDiscover };
        child.Start();

        var stopwatch = Stopwatch.StartNew();

        var client = await McpClient.CreateAsync(
            new PipeClientTransport(hop),
            TestDefaults.ClientOptions(protocolVersion: null));

        stopwatch.Stop();

        await client.DisposeAsync();
        await hop.CompleteWritersAsync();
        await child.DisposeAsync();

        return (child.MethodsReceived, stopwatch.Elapsed);
    }
}

/// <summary>A log record for the provider tests, written the way the product writes them.</summary>
internal static partial class ProbeLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Probe record: {Marker}")]
    public static partial void LogProbe(this ILogger logger, string marker);
}
