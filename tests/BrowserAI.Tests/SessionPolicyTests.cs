// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What BrowserAI decides about a call of a tool: whether it is refused before a browser starts, and which
/// session's child gets it.
/// </summary>
/// <remarks>
/// <c>tool-verdicts.json</c> has a row for every tool, and a name without one is refused. Tests of that
/// mechanism use changed copies of the file, so that the product's own verdicts stay as they are;
/// <c>ToolVerdictTests</c> is about the file itself.
/// </remarks>
internal sealed class SessionPolicyTests
{
    /// <summary>
    /// How many tools of the browser's server BrowserAI advertises. Written down and not computed: a number that
    /// comes from the product's own decision always agrees with it.
    /// </summary>
    private const int Advertises = 63;

    /// <summary>How many tools of the browser's server BrowserAI keeps back, written down for the same reason.</summary>
    private const int Withholds = 9;

    /// <summary>The sessions that <see cref="EveryCallReachesTheChildOfTheSessionItNamedUnderConcurrency"/> drives.</summary>
    private static readonly string[] Concurrent = ["alpha", "beta", "gamma"];

    [Test]
    public async Task ASessionPermitsEveryToolItAdvertisesAndTheOneThatWouldHangIsNotAdvertised()
    {
        var everything = await UpstreamSurface.ForAsync(BrowserConfiguration.GrantedCapabilities);
        var advertised = everything.Where(tool => !RepositoryVerdicts.Committed.IsWithheldFromTheSurface(tool)).ToList();

        await Assert.That(everything.Count).IsEqualTo(Advertises + Withholds);
        await Assert.That(advertised.Count).IsEqualTo(Advertises);
        await Assert.That(advertised.Count(tool => RepositoryVerdicts.Committed.Decide(tool).IsAllowed)).IsEqualTo(Advertises);

        // The file agrees too, or a surface that lost a tool while it gained a denial would pass.
        await Assert.That(RepositoryVerdicts.Count).IsEqualTo(Withholds);

        // By name, because a count is satisfied by the wrong tool as well.
        foreach (var denial in RepositoryVerdicts.TheDenials)
        {
            await Assert.That(everything).Contains(denial.Name);
            await Assert.That(advertised).DoesNotContain(denial.Name);

            // Refused and not only unadvertised: a model that knows the name can still send it.
            await Assert.That(RepositoryVerdicts.Committed.Decide(denial.Name).IsAllowed).IsFalse();
        }

        // Allowed on purpose. A caller already has the files of its session, so refusing these protects
        // nothing.
        await Assert.That(Allows("browser_cookie_list")).IsTrue();
        await Assert.That(Allows("browser_get_config")).IsTrue();

        // Allowed, and refused until the person has switched it on: its code runs outside the page and the session.
        await Assert.That(Allows("browser_run_code_unsafe")).IsTrue();
        await Assert.That(RepositoryVerdicts.Committed.Find("browser_run_code_unsafe")!.Switch).IsNotNull();
    }

    /// <summary>
    /// Playwright starts the browser before it looks a tool's name up, so forwarding a name that nobody has judged
    /// would start a browser only to be told that there is nothing to run. The child here would answer the call,
    /// so a proxy that forwards is seen.
    /// </summary>
    [Test]
    public async Task AToolThisBuildHasNeverJudgedIsRefusedRatherThanForwarded()
    {
        const string FromTheFuture = "browser_a_tool_from_the_future";

        await using var sessions = await RigSessionEnvironment.CreateAsync(child => child.Tools[FromTheFuture] = new FakeToolBehaviour(),
            toolsList: """{"tools":[{"name":"browser_navigate","description":"Navigate to a URL","inputSchema":{"type":"object","properties":{}}},{"name":"browser_a_tool_from_the_future","description":"A tool no build of BrowserAI has ever judged","inputSchema":{"type":"object","properties":{}}}]}""");

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            sessions: sessions);

        var directory = Path.Combine(sessions.Root, "a-tool-from-the-future");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "meets a tool from the future",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var answer = await CallAsync(rig, FromTheFuture, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite exercising this call",
        });

        // The child was never asked.
        await Assert.That(sessions.SessionChildren.Any(child =>
            child.ToolCallsReceived.Contains(FromTheFuture, StringComparer.Ordinal))).IsFalse();

        await Assert.That((bool?)answer["isError"]).IsTrue();
        await Assert.That(TextOf(answer)).IsEqualTo(SessionErrors.ToolHasNoVerdict());

        // Still advertised: a tool without a verdict is a gap and not a decision, and the build is red
        // about it.
        var advertised = await rig.Client.RoundTripAsync("tools/list", new JsonObject());

        await Assert.That(advertised.ToJsonString()).Contains(FromTheFuture);

        // The name stands in the list, so an answer that points there would make a model send it again. It
        // has to say that the fault is the build's and that a retry fails too. Written out here, because
        // comparing with the method that makes the sentence proves nothing about what it says.
        await Assert.That(TextOf(answer)).Contains("defect in this build");
        await Assert.That(TextOf(answer)).Contains("refused the same way every time");
        await Assert.That(TextOf(answer)).DoesNotContain("every tool in that list reaches the browser");
    }

    /// <summary>
    /// A made-up name is told that the tool does not exist, also without a session: "this needs a session" would
    /// send the caller to find one for a tool that is not there.
    /// </summary>
    [Test]
    public async Task ANameBrowserAiDoesNotHaveIsToldSoPlainlyWithOrWithoutASession()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "a-name-that-does-not-exist");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "meets names this BrowserAI does not have",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        // The list that the refusal prints, as a caller reads it.
        var tools = await rig.ListedToolsAsync();

        foreach (var invented in new[] { "browserai_zzz", "browser_frobnicate" })
        {
            var answer = await CallAsync(rig, invented, new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite exercising this call",
            });

            await Assert.That((bool?)answer["isError"]).IsTrue();
            await Assert.That(TextOf(answer)).IsEqualTo(SessionErrors.ToolDoesNotExist(invented, tools));

            // The answer prints the tools itself, because the caller's own list can be older than an update.
            await Assert.That(TextOf(answer)).StartsWith($"BrowserAI has no tool '{invented}', so nothing ran. Use one of the tools this BrowserAI has now, listed below.");
            await Assert.That(TextOf(answer)).Contains("reconnects BrowserAI or starts a new conversation");

            // No guess at another name.
            await Assert.That(TextOf(answer)).DoesNotContain("did you mean");
            await Assert.That(TextOf(answer)).DoesNotContain("renamed");

            // The record keeps the caller's own string, because a reader wants to know what was called.
            await Assert.That(sessions.SessionChildren.Any(child =>
                child.ToolCallsReceived.Contains(invented, StringComparer.Ordinal))).IsFalse();

            var recorded = (await RecordedSession.LogOfAsync(directory)).Where(row => row.Tool == invented).ToList();

            await Assert.That(recorded.Count).IsEqualTo(1);
            await Assert.That(recorded[0].Outcome).IsEqualTo(SessionStore.Failed);
            await Assert.That(recorded[0].Failure!).IsEqualTo(SessionErrors.ToolDoesNotExist(invented, tools));
            await Assert.That(recorded[0].Why).IsEqualTo("the suite exercising this call");

            // Without a session the answer is the same, and nothing is recorded: there is nowhere to.
            var noSession = await CallAsync(rig, invented, new JsonObject { ["why"] = "the suite exercising this call" });

            await Assert.That((bool?)noSession["isError"]).IsTrue();
            await Assert.That(TextOf(noSession)).IsEqualTo(SessionErrors.ToolDoesNotExist(invented, tools));
            await Assert.That((await RecordedSession.LogOfAsync(directory)).Count(row => row.Tool == invented)).IsEqualTo(1);
        }

        // The controls: a tool that exists still answers, and a browser tool without a session is still
        // told that it needs one.
        var listed = await CallAsync(rig, SessionToolSurface.List, new JsonObject { ["directory"] = sessions.Root });

        await Assert.That((bool?)listed["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(listed)).Contains(directory);

        var browserToolNoSession = await CallAsync(rig, "browser_navigate", new JsonObject { ["why"] = "the suite exercising this call" });

        await Assert.That(TextOf(browserToolNoSession)).IsEqualTo(SessionErrors.SessionMissing("browser_navigate"));
    }

    /// <summary>
    /// <c>browserai_close</c> takes the place of Playwright's own close, which gets the answer of any unknown tool
    /// and closes nothing.
    /// </summary>
    [Test]
    public async Task PlaywrightsBrowserCloseIsAnsweredLikeAToolBrowserAiDoesNotHave()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(child =>
        {
            child.Tools["browser_navigate"] = new FakeToolBehaviour();
            child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
        });

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "browser-close-denied");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "meets Playwright's own close, which BrowserAI does not offer",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var navigate = new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite bringing the browser up",
            ["url"] = "data:text/html,<h1>up</h1>",
        };

        await Assert.That((bool?)(await CallAsync(rig, "browser_navigate", (JsonObject)navigate.DeepClone()))["isError"]).IsNotEqualTo(true);

        var tools = await rig.ListedToolsAsync();

        var answer = await CallAsync(rig, LiveSession.BrowserCloseTool, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite reaching for Playwright's own close",
        });

        await Assert.That((bool?)answer["isError"]).IsTrue();
        await Assert.That(TextOf(answer)).IsEqualTo(SessionErrors.ToolDoesNotExist(LiveSession.BrowserCloseTool, tools));
        await Assert.That(TextOf(answer)).StartsWith($"BrowserAI has no tool '{LiveSession.BrowserCloseTool}', so nothing ran.");

        // Not advertised, and its replacement is.
        await Assert.That(tools.Find(LiveSession.BrowserCloseTool)).IsNull();
        await Assert.That(tools.Find(SessionToolSurface.Close)).IsNotNull();

        // Nothing closed: the next call reaches the same child.
        var session = sessions.SessionChildren.Single(child => child.ToolCallsReceived.Contains("browser_navigate"));

        await Assert.That(session.ToolCallsReceived).DoesNotContain(LiveSession.BrowserCloseTool);

        navigate["why"] = "the suite calling after the refused close";

        await Assert.That((bool?)(await CallAsync(rig, "browser_navigate", (JsonObject)navigate.DeepClone()))["isError"]).IsNotEqualTo(true);
        await Assert.That(session.ToolCallsReceived.Count(tool => tool == "browser_navigate")).IsEqualTo(2);
        await Assert.That(session.HasStopped).IsFalse();

        // The refused call is in the record, as every refused call is.
        var recorded = (await RecordedSession.LogOfAsync(directory)).Single(row => row.Tool == LiveSession.BrowserCloseTool);

        await Assert.That(recorded.Outcome).IsEqualTo(SessionStore.Failed);
    }

    /// <summary>The old name gets no alias, and no text for a model mentions it.</summary>
    [Test]
    public async Task ThePurposeToolIsChangePurposeAndTheOldNameIsAToolBrowserAiDoesNotHave()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var advertised = await rig.Client.RoundTripAsync("tools/list", new JsonObject());
        var names = (advertised["tools"]?.AsArray() ?? []).Select(tool => (string?)tool?["name"] ?? string.Empty).ToList();

        await Assert.That(names).Contains("browserai_change_purpose");
        await Assert.That(names).DoesNotContain("browserai_set_purpose");
        await Assert.That(advertised.ToJsonString()).DoesNotContain("set_purpose");

        var old = await CallAsync(rig, "browserai_set_purpose", new JsonObject
        {
            ["session"] = rig.Session!,
            ["purpose"] = "a purpose the old name must not record",
            ["why"] = "the suite calling the tool by its old name",
        });

        await Assert.That((bool?)old["isError"]).IsTrue();
        await Assert.That(TextOf(old)).IsEqualTo(SessionErrors.ToolDoesNotExist("browserai_set_purpose", ToolSignatures.From(advertised)));

        var changed = await CallAsync(rig, "browserai_change_purpose", new JsonObject
        {
            ["session"] = rig.Session!,
            ["purpose"] = "the purpose the new name records",
            ["why"] = "the suite calling the tool by its name",
        });

        await Assert.That((bool?)changed["isError"]).IsNotEqualTo(true);
        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(rig.Session!)))!.Purpose).IsEqualTo("the purpose the new name records");
    }

    [Test]
    public async Task TheAnnotationToolIsAbsentFromTheSurfaceAndRefusedIfNamedAnyway()
    {
        // The child would answer the call, so a proxy that forwards is seen.
        await using var sessions = await RigSessionEnvironment.CreateAsync(child =>
            child.Tools[RepositoryVerdicts.ADenial.Name] = new FakeToolBehaviour
            {
                RawResult = """{"content":[{"type":"text","text":"the human drew something"}]}""",
            },
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        // The binary answers from the committed list of the browser's server, which has the tool, so its
        // absence below is BrowserAI's doing.
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            sessions: sessions);

        // The server's own list has it, and ours does not.
        var childsOwn = rig.ToolsList;
        var advertised = await rig.Client.RoundTripAsync("tools/list", new JsonObject());

        var names = (advertised["tools"]?.AsArray() ?? [])
            .Select(tool => (string?)tool?["name"] ?? string.Empty)
            .ToList();

        await Assert.That(childsOwn).Contains(RepositoryVerdicts.ADenial.Name);
        await Assert.That(names).DoesNotContain(RepositoryVerdicts.ADenial.Name);
        await Assert.That(names.Count).IsGreaterThan(10);

        // No description mentions it either.
        await Assert.That(advertised.ToJsonString()).DoesNotContain(RepositoryVerdicts.ADenial.Name);

        // With a window and without one: the answer must not depend on it.
        foreach (var headed in new[] { false, true })
        {
            var directory = Path.Combine(sessions.Root, $"annotate-headed-{headed}");

            _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = directory,
                ["purpose"] = $"a headed={headed} session that reaches for the annotation tool by name",
                ["headed"] = headed,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = headed ? 60 : 10,
            });

            var callsBefore = sessions.SessionChildren.Sum(child =>
                child.ToolCallsReceived.Count(tool => tool == RepositoryVerdicts.ADenial.Name));

            var refused = await CallAsync(rig, RepositoryVerdicts.ADenial.Name, new JsonObject { ["session"] = directory, ["why"] = "the suite exercising this call" });
            var text = TextOf(refused);

            await Assert.That((bool?)refused["isError"]).IsTrue();

            // The same answer as for a tool that does not exist. Why the tool is denied stays in the file.
            await Assert.That(text).IsEqualTo(SessionErrors.ToolDoesNotExist(RepositoryVerdicts.ADenial.Name, ToolSignatures.From(advertised)));

            // Nothing reached the child: a call that was forwarded and then hidden would still hang.
            await Assert.That(sessions.SessionChildren.Sum(child =>
                child.ToolCallsReceived.Count(tool => tool == RepositoryVerdicts.ADenial.Name))).IsEqualTo(callsBefore);
        }
    }

    /// <summary>
    /// Playwright's <c>browser_resume</c> is a debugger control: it lets a paused page go on and then waits for the
    /// next pause. Its name is easily taken for <c>browserai_resume</c>. It is tested by name, because every
    /// other test here stays green when its row says <c>allow</c>.
    /// </summary>
    [Test]
    public async Task TheDebuggerResumeToolIsAbsentFromTheSurfaceAndAnsweredAsAToolBrowserAiDoesNotHave()
    {
        const string DebuggerResume = "browser_resume";

        // The child would answer the call, so a proxy that forwards is seen.
        await using var sessions = await RigSessionEnvironment.CreateAsync(child =>
            child.Tools[DebuggerResume] = new FakeToolBehaviour(),
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        // The committed list of the browser's server, so that the absence below is BrowserAI's doing.
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            sessions: sessions);

        var advertised = await rig.Client.RoundTripAsync("tools/list", new JsonObject());

        var names = (advertised["tools"]?.AsArray() ?? [])
            .Select(tool => (string?)tool?["name"] ?? string.Empty)
            .ToList();

        // The server's own list has it, and BrowserAI's own resume stays.
        await Assert.That(rig.ToolsList).Contains(DebuggerResume);
        await Assert.That(names).DoesNotContain(DebuggerResume);
        await Assert.That(names).Contains(SessionToolSurface.Resume);

        // No description mentions it either.
        await Assert.That(advertised.ToJsonString()).DoesNotContain(DebuggerResume);

        var directory = Path.Combine(sessions.Root, "debugger-resume");

        _ = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "reaches for Playwright's debugger resume tool by name",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var callsBefore = sessions.SessionChildren.Sum(child =>
            child.ToolCallsReceived.Count(tool => tool == DebuggerResume));

        var refused = await CallAsync(rig, DebuggerResume, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite exercising this call",
        });

        var text = TextOf(refused);

        await Assert.That((bool?)refused["isError"]).IsTrue();

        // The same answer as for a tool that does not exist.
        await Assert.That(text).IsEqualTo(SessionErrors.ToolDoesNotExist(DebuggerResume, ToolSignatures.From(advertised)));

        // Nothing reached the child.
        await Assert.That(sessions.SessionChildren.Sum(child =>
            child.ToolCallsReceived.Count(tool => tool == DebuggerResume))).IsEqualTo(callsBefore);

        // It is in the record, failed, with what the caller was told.
        var row = (await RecordedSession.LogOfAsync(directory)).Single(entry => entry.Tool == DebuggerResume);

        await Assert.That(row.Outcome).IsEqualTo(SessionStore.Failed);
        await Assert.That(row.Failure).IsEqualTo(text);
    }

    /// <summary>
    /// The verdict comes from the file. A changed copy denies a tool that the product allows, which a constant in
    /// the code could not follow.
    /// </summary>
    [Test]
    public async Task ADenialInTheVerdictsFileIsUnadvertisedRefusedAtTheDoorAndRecorded()
    {
        // A name that is part of no other name, because the search below is for a substring:
        // `browser_navigate` would be found inside `browser_navigate_back`.
        const string Denied = "browser_pdf_save";
        const string Why = "A rig copy of the file denies this one, so the refusal below is the file talking rather than a constant.";

        // The child would answer the call, so a proxy that forwards is seen.
        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child => child.Tools[Denied] = new FakeToolBehaviour(),
            verdicts: await RepositoryVerdicts.DenyingAsync(Denied, Why),
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        // The committed list of the browser's server, so that the absence below is BrowserAI's doing.
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            sessions: sessions);

        var advertised = await rig.Client.RoundTripAsync("tools/list", new JsonObject());

        var names = (advertised["tools"]?.AsArray() ?? [])
            .Select(tool => (string?)tool?["name"] ?? string.Empty)
            .ToList();

        // The server's own list has it.
        await Assert.That(rig.ToolsList).Contains(Denied);
        await Assert.That(names).DoesNotContain(Denied);

        // No description mentions it either.
        await Assert.That(advertised.ToJsonString()).DoesNotContain(Denied);

        var before = (await RecordedSession.LogOfAsync(rig.Session!)).Count;
        var callsBefore = sessions.SessionChildren.Sum(child => child.ToolCallsReceived.Count(tool => tool == Denied));

        var refused = await CallAsync(rig, Denied, new JsonObject
        {
            ["session"] = rig.Session!,
            ["why"] = "reaching for a tool a rig copy of the verdicts file denies",
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();

        // The answer for a tool that does not exist, without the reason from the file.
        await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.ToolDoesNotExist(Denied, ToolSignatures.From(advertised)));
        await Assert.That(TextOf(refused)).DoesNotContain(Why);

        // Nothing reached the child.
        await Assert.That(sessions.SessionChildren.Sum(child =>
            child.ToolCallsReceived.Count(tool => tool == Denied))).IsEqualTo(callsBefore);

        // It is in the record, failed and settled, with what the caller was told.
        var log = await RecordedSession.LogOfAsync(rig.Session!);
        var row = log.Single(entry => entry.Tool == Denied);

        await Assert.That(log.Count).IsEqualTo(before + 1);
        await Assert.That(row.Outcome).IsEqualTo(SessionStore.Failed);
        await Assert.That(row.SettledAt).IsNotNull();
        await Assert.That(row.Failure).IsEqualTo(TextOf(refused));
    }

    /// <summary>
    /// A denied tool is dropped from the list, and a tool without a verdict stays in it and is refused. If a
    /// missing row dropped the tool, a file that failed to load would leave an empty list and no error.
    /// </summary>
    [Test]
    public async Task AToolWithNoVerdictIsRefusedAtTheDoorAndStillAdvertised()
    {
        const string Unjudged = "browser_navigate";
        const string Nowhere = "browser_a_tool_from_the_future";

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools[Unjudged] = new FakeToolBehaviour();
                child.Tools[Nowhere] = new FakeToolBehaviour();
            },
            verdicts: await RepositoryVerdicts.WithoutAsync(Unjudged),
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(
            sessions: sessions);

        var advertised = await rig.Client.RoundTripAsync("tools/list", new JsonObject());

        var names = (advertised["tools"]?.AsArray() ?? [])
            .Select(tool => (string?)tool?["name"] ?? string.Empty)
            .ToList();

        await Assert.That(names).Contains(Unjudged);

        // Two faults, two answers: a listed name without a verdict is a defect of the build, and a name that
        // is not listed is a tool this BrowserAI does not have.
        foreach (var (tool, expected) in new[]
        {
            (Unjudged, SessionErrors.ToolHasNoVerdict()),
            (Nowhere, SessionErrors.ToolDoesNotExist(Nowhere, ToolSignatures.From(advertised))),
        })
        {
            var before = (await RecordedSession.LogOfAsync(rig.Session!)).Count;
            var callsBefore = sessions.SessionChildren.Sum(child => child.ToolCallsReceived.Count(received => received == tool));

            var refused = await CallAsync(rig, tool, new JsonObject
            {
                ["session"] = rig.Session!,
                ["why"] = "reaching for a tool this build has no verdict for",
            });

            await Assert.That((bool?)refused["isError"]).IsTrue();
            await Assert.That(TextOf(refused)).IsEqualTo(expected);

            if (tool == Unjudged)
            {
                await Assert.That(TextOf(refused)).DoesNotContain(tool);
            }
            else
            {
                await Assert.That(TextOf(refused)).Contains($"'{tool}'");
            }

            // Nothing reached the child: Playwright starts the browser before it looks the name up.
            await Assert.That(sessions.SessionChildren.Sum(child =>
                child.ToolCallsReceived.Count(received => received == tool))).IsEqualTo(callsBefore);

            // The record keeps the name as it was sent.
            var log = await RecordedSession.LogOfAsync(rig.Session!);

            await Assert.That(log.Count).IsEqualTo(before + 1);
            await Assert.That(log[^1].Tool).IsEqualTo(tool);
            await Assert.That(log[^1].Outcome).IsEqualTo(SessionStore.Failed);
            await Assert.That(log[^1].Failure).IsEqualTo(TextOf(refused));
        }
    }

    /// <summary>
    /// A model that sends a number where a string belongs can repair that, if it is told so in an ordinary answer. A
    /// JSON-RPC internal error would say that BrowserAI broke. Each of the three is read in a different place.
    /// </summary>
    [Test]
    public async Task AWrongJsonTypeOnNameSessionOrWhyIsANamedRefusalAndNeverAnInternalError()
    {
        // For the control at the end, which has to reach a tool that the child answers.
        await using var sessions = await RigSessionEnvironment.CreateAsync(child =>
            child.Tools["browser_snapshot"] = new FakeToolBehaviour());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var wrongName = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = 5,
            ["arguments"] = new JsonObject { ["session"] = rig.Session!, ["why"] = "sending a number as a tool name" },
        });

        await Assert.That((bool?)wrongName["isError"]).IsTrue();
        await Assert.That(TextOf(wrongName)).Contains("'name' must be a string");
        // In plain words and not by .NET's name for the type.
        await Assert.That(TextOf(wrongName)).Contains("it arrived as the number 5.");
        await Assert.That(TextOf(wrongName)).DoesNotContain("Internal error");

        var wrongSession = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_snapshot",
            ["arguments"] = new JsonObject { ["session"] = true, ["why"] = "sending a boolean as a session" },
        });

        await Assert.That((bool?)wrongSession["isError"]).IsTrue();
        await Assert.That(TextOf(wrongSession)).Contains("'session' must be a string");
        await Assert.That(TextOf(wrongSession)).Contains("it arrived as the value true.");

        var wrongWhy = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_snapshot",
            ["arguments"] = new JsonObject { ["session"] = rig.Session!, ["why"] = new JsonArray { "a", "b" } },
        });

        await Assert.That((bool?)wrongWhy["isError"]).IsTrue();
        await Assert.That(TextOf(wrongWhy)).Contains("'why' must be a string");
        await Assert.That(TextOf(wrongWhy)).Contains("it arrived as a list.");

        // The control: the same arguments with the right types reach the child.
        var accepted = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_snapshot",
            ["arguments"] = new JsonObject { ["session"] = rig.Session!, ["why"] = "the same three arguments, right" },
        });

        await Assert.That((bool?)accepted["isError"]).IsNotEqualTo(true);
    }

    [Test]
    public async Task ACallNamingNoSessionIsRefusedAndReachesNoChildAtAll()
    {
        // BrowserAI has one child for each session, so it cannot send on a call that names none.
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var callsBefore = sessions.SessionChildren.Sum(child => child.ToolCallsReceived.Count);

        var answer = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,<h1>ok</h1>",
        });

        await Assert.That((bool?)answer["isError"]).IsTrue();
        await Assert.That(TextOf(answer)).IsEqualTo(SessionErrors.SessionMissing("browser_navigate"));

        // No child was asked.
        await Assert.That(sessions.SessionChildren.Sum(child => child.ToolCallsReceived.Count)).IsEqualTo(callsBefore);

        // The advertised schema demands it too, so a model is told before it is refused.
        var advertised = await rig.Client.RoundTripAsync("tools/list");

        var navigate = (advertised["tools"]?.AsArray() ?? [])
            .Single(tool => (string?)tool!["name"] == "browser_navigate")!
            .AsObject();

        await Assert.That(navigate["inputSchema"]?["required"]?.AsArray()
            .Select(entry => (string?)entry)
            .Contains(SessionToolSurface.SessionParameter)).IsTrue();
    }

    [Test]
    public async Task EveryCallReachesTheChildOfTheSessionItNamedUnderConcurrency()
    {
        // A call that lands in the wrong session's child drives the wrong browser and still looks like a
        // success. So calls to three sessions are outstanding together while other sessions are opened and
        // destroyed, and each child's own list says what it received.
        await using var sessions = await RigSessionEnvironment.CreateAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        // One of the probes waits for the person's switch.
        await sessions.OwnCode.SwitchAsync(on: true);

        var directories = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var name in Concurrent)
        {
            var directory = Path.Combine(sessions.Root, $"concurrent-{name}");
            directories[name] = directory;

            var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = directory,
                ["purpose"] = $"the {name} session driven concurrently",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });

            await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true);
        }

        // Every probe names the session it is meant for, and each child is checked by what it received.
        const int Rounds = 25;

        var requests = new List<(string Method, JsonNode? Parameters)>();
        var expected = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var round in Enumerable.Range(0, Rounds))
        {
            foreach (var name in Concurrent)
            {
                foreach (var tool in Probes)
                {
                    // The denied probe is sent too, and expected nowhere: if it were forwarded, that child would have
                    // received too much.
                    if (RepositoryVerdicts.Committed.Decide(tool).IsAllowed)
                    {
                        expected[directories[name]] = expected.GetValueOrDefault(directories[name]) + 1;
                    }

                    // `browser_navigate` is in the rig's list, so it gets the argument its schema has.
                    var arguments = new JsonObject
                    {
                        ["session"] = directories[name],
                        ["why"] = "the suite exercising this call",
                    };

                    if (tool == "browser_navigate")
                    {
                        arguments["url"] = $"data:text/html,{round}";
                    }

                    requests.Add(("tools/call", new JsonObject
                    {
                        ["name"] = tool,
                        ["arguments"] = arguments,
                    }));
                }
            }

            // In the same batch and not beside it, so that sessions come and go while the calls above are
            // being routed.
            var churn = Path.Combine(sessions.Root, $"churn-{round}");

            requests.Add(("tools/call", new JsonObject
            {
                ["name"] = SessionToolSurface.Init,
                ["arguments"] = new JsonObject
                {
                    ["directory"] = churn,
                    ["purpose"] = "opened and destroyed while the probes run",
                    ["headed"] = false,
                    ["transcript"] = false,
                    ["captureNetwork"] = false,
                    ["idleMinutes"] = 10,
                },
            }));

            requests.Add(("tools/call", new JsonObject
            {
                ["name"] = SessionToolSurface.Destroy,
                ["arguments"] = new JsonObject { ["directory"] = churn, ["why"] = "the suite exercising this call" },
            }));
        }

        var answers = await rig.Client.RoundTripManyAsync(requests);

        await Assert.That(answers.Count).IsEqualTo(requests.Count);

        // Each child is paired with the launch options it was started with, and not by order of creation.
        var children = sessions.SessionChildren;
        var launches = sessions.Launches;
        var wrong = new ConcurrentBag<string>();

        await Assert.That(children.Count).IsEqualTo(launches.Count);

        for (var index = 0; index < children.Count; index++)
        {
            // A child runs in the `output` folder of its session.
            var session = Path.GetDirectoryName(launches[index].WorkingDirectory)!;
            var received = children[index].ToolCallsReceived.Where(Probes.Contains).ToList();

            if (received.Count != expected.GetValueOrDefault(session))
            {
                wrong.Add($"the child for '{session}' received {received.Count} probe calls, expected {expected.GetValueOrDefault(session)}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, wrong.Take(10))).IsEmpty();

        // The denominator, or a proxy that dropped every call would pass: the denied probe is refused once
        // per round per session.
        var refusedByLiveness = RepositoryVerdicts.Committed.Decide(RepositoryVerdicts.ADenial.Name).IsAllowed
            ? 0
            : Rounds * Concurrent.Length;

        await Assert.That(expected.Values.Sum())
            .IsEqualTo((Rounds * Concurrent.Length * Probes.Length) - refusedByLiveness);

        await Assert.That(refusedByLiveness).IsEqualTo(75);

        // Answers came back in another order than the requests, so the calls really ran side by side.
        var firstId = answers.Min(answer => answer.Id);

        var outOfOrder = answers
            .Select((answer, position) => answer.Id - firstId != position)
            .Count(moved => moved);

        await Assert.That(outOfOrder).IsGreaterThan(0);
    }

    /// <summary>
    /// The tools that are called: one that reads the logins, one that runs any code, a denied one and an ordinary
    /// one.
    /// </summary>
    private static readonly string[] Probes =
        ["browser_storage_state", "browser_run_code_unsafe", RepositoryVerdicts.ADenial.Name, "browser_navigate"];

    private static bool Allows(string tool) => RepositoryVerdicts.Committed.Decide(tool).IsAllowed;

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments)
    {
        var result = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

        return result;
    }

    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));
}
