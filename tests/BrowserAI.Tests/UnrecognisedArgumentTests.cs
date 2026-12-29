// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// A call with an argument its tool's schema does not have is refused and nothing runs, for BrowserAI's own
/// tools and for every forwarded one.
/// </summary>
/// <remarks>
/// Upstream drops an unknown argument without a word, so without this check the call would go ahead and the
/// model would never learn of its mistake. The check reads the list the caller was given, with <c>session</c>
/// and <c>why</c> added to every forwarded tool, and no written table.
/// </remarks>
internal sealed class UnrecognisedArgumentTests
{
    /// <summary>
    /// One of BrowserAI's own tools refuses an argument it does not take, names it, lists what it does take, and
    /// runs nothing.
    /// </summary>
    [Test]
    public async Task AnArgumentAnAuthoredToolDoesNotTakeIsRefusedAndNothingRuns()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "never-created");

        var refused = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session an init with an unknown argument must not create",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
            ["tracing"] = true,
            ["notAnArgument"] = "x",
        });

        var text = TextOf(refused);

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(text).StartsWith("Syntax error:");
        await Assert.That(text).Contains($"'{SessionToolSurface.Init}' has no argument named 'tracing' or 'notAnArgument'");
        await Assert.That(text).Contains("nothing ran");

        // The tool's whole definition, made from the list it is served in.
        await Assert.That(text).Contains($"\n\n{SessionToolSurface.Init}: ");
        await Assert.That(text).Contains("\n- 'directory' (required, string): Absolute path of the session directory");
        await Assert.That(text).Contains("\n- 'transcript' (required, boolean): ");

        // `tracing` is one more name the schema does not have: the refusal does not guess which argument was meant.
        // Only its own sentences are read, and not the definition below them.
        var own = text[..text.IndexOf("\n\n", StringComparison.Ordinal)];

        await Assert.That(own).DoesNotContain("renamed");
        await Assert.That(own).DoesNotContain("previously");
        await Assert.That(own).DoesNotContain("instead of");
        await Assert.That(own).DoesNotContain("transcript");

        // Nothing ran: the directory was never made.
        await Assert.That(Directory.Exists(directory)).IsFalse();
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(0);

        // A tool that only reads refuses the same way.
        var list = await CallAsync(rig, SessionToolSurface.List, new JsonObject
        {
            ["directory"] = sessions.Root,
            ["recursive"] = true,
        });

        await Assert.That((bool?)list["isError"]).IsTrue();
        await Assert.That(TextOf(list)).StartsWith($"Syntax error: '{SessionToolSurface.List}' has no argument named 'recursive'");
        await Assert.That(TextOf(list)).EndsWith("\nArguments:\n- 'directory' (required, string): Absolute path of the tree to look under. A drive root lists everything on that volume.");

        // The same call without the two names creates the session.
        var created = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the same init, with only the arguments it takes",
            ["transcript"] = true,
            ["headed"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)created["isError"]).IsNotEqualTo(true);
        await Assert.That(Directory.Exists(directory)).IsTrue();
    }

    /// <summary>
    /// A forwarded tool refuses an argument its schema does not have. The call is recorded on its session as refused
    /// and never reaches the child.
    /// </summary>
    /// <remarks>
    /// Upstream's real tool list is used. Its schema marks <c>scale</c> of <c>browser_take_screenshot</c> as
    /// required although it has a default, so leaving out a required argument is not refused here.
    /// </remarks>
    [Test]
    public async Task AnArgumentAForwardedToolDoesNotTakeIsRefusedRecordedAndNeverForwarded()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools["browser_take_screenshot"] = new FakeToolBehaviour();
            },
            opensDefaultSession: false,
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            sessions: sessions);

        var directory = Path.Combine(sessions.Root, "forwarded-unknown");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "meets a forwarded call with an argument its schema does not have",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var refused = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite navigating with an argument the schema does not have",
            ["url"] = "data:text/html,x",
            ["waitUntil"] = "load",
        });

        var text = TextOf(refused);

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(text).StartsWith(
            "Syntax error: 'browser_navigate' has no argument named 'waitUntil', so nothing ran and nothing changed. "
            + "Call it again with only the arguments its definition lists:\n\n"
            + "browser_navigate: Navigate to a URL\n"
            + "Arguments:\n"
            + "- 'url' (required, string): The URL to navigate to\n"
            + "- 'session' (required, string): The session directory, exactly as browserai_init or browserai_resume returned it.");
        await Assert.That(text).Contains("\n- 'why' (required, string): Why you are making this call");

        // Never forwarded, and recorded on the session it named.
        await Assert.That(sessions.SessionChildren[0].ToolCallsReceived).DoesNotContain("browser_navigate");

        var row = (await RecordedSession.LogOfAsync(directory)).Single(entry => entry.Tool == "browser_navigate");

        await Assert.That(row.Outcome).IsEqualTo(SessionStore.Failed);
        await Assert.That(row.Failure).IsEqualTo(text);
        await Assert.That(row.Why).IsEqualTo("the suite navigating with an argument the schema does not have");

        // The same call without that argument is forwarded, and so is one that leaves out a required one.
        var forwarded = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite navigating with only the arguments the schema has",
            ["url"] = "data:text/html,x",
        });

        await Assert.That((bool?)forwarded["isError"]).IsNotEqualTo(true);
        await Assert.That(sessions.SessionChildren[0].ToolCallsReceived).Contains("browser_navigate");

        var screenshot = await CallAsync(rig, "browser_take_screenshot", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite leaving out a required argument that has a default",
        });

        await Assert.That(TextOf(screenshot)).DoesNotContain("Syntax error");
        await Assert.That(sessions.SessionChildren[0].ToolCallsReceived).Contains("browser_take_screenshot");
    }

    /// <summary>
    /// A call that is refused for its arguments is one failed row in the log of the open session it names, whichever tool
    /// it names. A call that names no open session is in BrowserAI's own log.
    /// </summary>
    [Test]
    public async Task ACallRefusedForItsArgumentsIsInTheLogOfTheOpenSessionItNames()
    {
        const string Navigate = "browser_navigate";
        const string Why = "the suite asking for what is refused";

        await using var sessions = await RigSessionEnvironment.CreateAsync(child => child.Tools[Navigate] = new FakeToolBehaviour());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = rig.Session!;

        (string Tool, JsonObject Arguments)[] calls =
        [
            // An argument the tool does not take.
            (SessionToolSurface.Close, new() { ["session"] = directory, ["why"] = Why, ["headed"] = true }),
            (SessionToolSurface.CatchUp, new() { ["session"] = directory, ["why"] = Why, ["entries"] = 5 }),
            (SessionToolSurface.ChangePurpose, new() { ["session"] = directory, ["why"] = Why, ["purpose"] = "another", ["append"] = true }),
            (SessionToolSurface.Destroy, new() { ["directory"] = directory, ["why"] = Why, ["force"] = true }),

            // No reason, or one that is no text.
            (SessionToolSurface.Close, new() { ["session"] = directory }),
            (SessionToolSurface.CatchUp, new() { ["session"] = directory }),
            (SessionToolSurface.ChangePurpose, new() { ["session"] = directory, ["purpose"] = "another" }),
            (SessionToolSurface.Destroy, new() { ["directory"] = directory }),
            (SessionToolSurface.Resume, new() { ["directory"] = directory, ["headed"] = false, ["transcript"] = false, ["captureNetwork"] = false, ["idleMinutes"] = 10 }),
            (SessionToolSurface.Close, new() { ["session"] = directory, ["why"] = 5 }),
            (Navigate, new() { ["session"] = directory, ["why"] = 5, ["url"] = "data:text/html,x" }),

            // Something else that is missing or wrong. A look that got as far as reading writes that row itself.
            (SessionToolSurface.ChangePurpose, new() { ["session"] = directory, ["why"] = Why }),
            (SessionToolSurface.Resume, new() { ["directory"] = directory, ["why"] = Why }),
            (SessionToolSurface.CatchUp, new() { ["session"] = directory, ["why"] = Why, ["page"] = 99 }),
        ];

        var wrong = new List<string>();

        foreach (var (tool, arguments) in calls)
        {
            var before = (await RecordedSession.LogOfAsync(directory)).Count;
            var said = arguments["why"]?.GetValueKind() is JsonValueKind.String ? Why : string.Empty;
            var called = $"{tool} {arguments.ToJsonString()}";

            var refused = await CallAsync(rig, tool, arguments);

            var rows = (await RecordedSession.LogOfAsync(directory)).Skip(before).ToList();

            if ((bool?)refused["isError"] is not true
                || rows is not [{ Outcome: SessionStore.Failed } row]
                || row.Tool != tool
                || row.Why != said
                || row.Failure != TextOf(refused))
            {
                wrong.Add($"{called}{Environment.NewLine}  answered: {TextOf(refused)}{Environment.NewLine}  recorded: {string.Join(" | ", rows)}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();

        // Nothing ran: the session is still open, and its browser server got none of them.
        await Assert.That(sessions.SessionChildren.Single().ToolCallsReceived).DoesNotContain(Navigate);
        await Assert.That(TextOf(await CallAsync(rig, Navigate, new() { ["session"] = directory, ["why"] = Why, ["url"] = "data:text/html,x" }))).DoesNotContain("closed");

        // No session, no session's log.
        _ = await CallAsync(rig, SessionToolSurface.Close, new() { ["session"] = Path.Combine(sessions.Root, "no-session-here") });

        await Assert.That(rig.Logs.Logged($"'{SessionToolSurface.Close}' was refused and nothing ran: {SessionErrors.WhyMissing(SessionToolSurface.Close)}")).IsTrue();
    }

    /// <summary>
    /// A long text in a call that is refused is whole in the answer that quotes it, and in part in BrowserAI's own log, which
    /// is one for every session.
    /// </summary>
    [Test]
    public async Task ALongTextInARefusedCallIsWholeInTheAnswerAndInPartInTheLog()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);

        // Below this level, which is the lowest one that BrowserAI logs at, the MCP SDK writes whole messages.
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions, minimumLevel: LogLevel.Debug);

        var text = new string('x', 100_000);
        var folder = JsonSerializer.Serialize(Path.Combine(sessions.Root, "never-created"));

        (string Tool, string Arguments, bool IsQuoted)[] calls =
        [
            // A browser, an argument, a tool and a session that do not exist.
            (SessionToolSurface.Init, $@"""directory"":{folder},""purpose"":""p"",""headed"":false,""transcript"":false,""captureNetwork"":false,""idleMinutes"":10,""browser"":""{text}""", true),
            (SessionToolSurface.Close, $@"""{text}"":1", true),
            (text, @"""why"":""w""", true),
            ("browser_navigate", $@"""session"":""{text}"",""why"":""w"",""url"":""data:text/html,x""", true),

            // A tool with a reason that is no text, and with two of them.
            (text, @"""why"":5", false),
            (text, @"""why"":""v"",""why"":""w""", true),
        ];

        var wrong = new List<string>();
        var id = 7_000;

        foreach (var (tool, arguments, isQuoted) in calls)
        {
            var before = rig.Logs.Records.Count;

            id++;
            await rig.Client.SendRawAsync($@"{{""jsonrpc"":""2.0"",""id"":{id},""method"":""tools/call"",""params"":{{""name"":""{tool}"",""arguments"":{{{arguments}}}}}}}");

            var answer = await rig.Client.AwaitAsync(id, "tools/call");
            var said = answer.Result is { } result ? TextOf(result) : string.Empty;
            var lines = rig.Logs.Records.Skip(before).Select(static record => record.Message).ToList();

            // A line has two such texts at the most, and a sentence around them.
            if ((bool?)answer.Result?["isError"] is not true
                || said.Contains(text, StringComparison.Ordinal) != isQuoted
                || !lines.Any(line => line.Contains(text[..ProxyLog.LoggedCharacters] + "...", StringComparison.Ordinal))
                || lines.Any(static line => line.Length > (2 * ProxyLog.LoggedCharacters) + 200))
            {
                wrong.Add($"{tool[..Math.Min(tool.Length, 30)]}: an answer of {said.Length} characters, and lines of {string.Join(", ", lines.Select(static line => line.Length))}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, wrong)).IsEmpty();
    }

    /// <summary>
    /// The list the caller was given decides what an argument is: <c>waitUntil</c> is forwarded where the list has it
    /// and refused where it does not.
    /// </summary>
    /// <remarks>
    /// Upstream's real <c>browser_navigate</c> takes <c>url</c> only, and the test above refuses <c>waitUntil</c> on
    /// it. The list here has a <c>browser_navigate</c> that takes both.
    /// </remarks>
    [Test]
    public async Task TheListTheCallerWasGivenDecidesAndNotAHandWrittenOne()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools["browser_navigate"] = new FakeToolBehaviour(),
            opensDefaultSession: false,
            toolsList: """{"tools":[{"name":"browser_navigate","description":"Navigate to a URL","inputSchema":{"type":"object","properties":{"url":{"type":"string"},"waitUntil":{"type":"string"}},"required":["url"],"additionalProperties":false}}]}""");

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            sessions: sessions);

        var directory = Path.Combine(sessions.Root, "another-list");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "meets a list whose navigate takes waitUntil",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var forwarded = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite passing an argument this list carries",
            ["url"] = "data:text/html,x",
            ["waitUntil"] = "load",
        });

        await Assert.That((bool?)forwarded["isError"]).IsNotEqualTo(true);
        await Assert.That(sessions.SessionChildren[0].ToolCallsReceived).Contains("browser_navigate");

        var refused = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite passing an argument no list carries",
            ["url"] = "data:text/html,x",
            ["timeout"] = 5,
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).StartsWith("Syntax error: 'browser_navigate' has no argument named 'timeout'");
        await Assert.That(TextOf(refused)).Contains("\n- 'url' (required, string)\n- 'waitUntil' (string)\n- 'session' (required, string): ");
    }

    /// <summary>
    /// A forwarded call that spells <c>session</c> wrong is told in one answer that the name is unknown and that
    /// <c>session</c> is required.
    /// </summary>
    /// <remarks>
    /// The syntax is checked first. Told only that a session is missing, the caller would meet this refusal one call
    /// later.
    /// </remarks>
    [Test]
    public async Task ACallThatMisspellsSessionIsToldTheNameAndWhatIsRequiredInOneAnswer()
    {
        await using var rig = await McpTestHarness.ThroughTheProxyAsync();

        var refused = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["sessionDirectory"] = "C:\\work\\checkout",
            ["why"] = "the suite misspelling session",
            ["url"] = "data:text/html,x",
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).StartsWith("Syntax error: 'browser_navigate' has no argument named 'sessionDirectory'");
        await Assert.That(TextOf(refused)).Contains("\n- 'session' (required, string): ");
    }

    /// <summary>
    /// The refusal that holds a tool's whole definition reaches a model whole, for every tool.
    /// </summary>
    /// <remarks>
    /// Claude Code 2.1.288 hands a model an error result of up to about 10,000 characters whole and cuts the middle
    /// out of a longer one. Codex does the same a little above that. See
    /// <see cref="ClientTruncationBudget.ErrorResultCharacters"/>.
    /// </remarks>
    [Test]
    public async Task EveryDefinitionCarryingRefusalFitsWhatAClientHandsAModelWhole()
    {
        var rewritten = SessionToolSurface.Rewrite(
            JsonNode.Parse(await UpstreamSurface.SnapshotToolsListResultAsync())!.AsObject(),
            RepositoryVerdicts.Committed);

        var signatures = ToolSignatures.From(rewritten);
        var over = new List<string>();
        var longest = 0;

        foreach (var name in (rewritten["tools"]?.AsArray() ?? []).Select(tool => (string)tool!["name"]!))
        {
            var refusal = SessionErrors.UnrecognisedArguments(name, ["an_argument_no_schema_declares"], signatures.Find(name)!);

            longest = Math.Max(longest, refusal.Length);

            if (refusal.Length > ClientTruncationBudget.ErrorResultCharacters)
            {
                over.Add($"{name}: {refusal.Length} characters");
            }
        }

        await Assert.That(string.Join(", ", over)).IsEmpty();

        // The longest is a real refusal, so the walk was not empty.
        await Assert.That(longest).IsGreaterThan(2_000);
    }

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));
}
