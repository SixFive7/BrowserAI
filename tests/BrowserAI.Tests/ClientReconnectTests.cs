// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Registration;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// What a real Claude Code and a real Codex do when BrowserAI goes away and comes back, driven against the
/// published binary: whether the client connects again, whether the refusal reaches the model, and
/// whether the retry works.
/// </summary>
/// <remarks>
/// Nothing here touches the person's own files. Each client has scratch homes, the model is a local HTTP
/// stub, and the background and its relays get a data root under scratch. That data root matters most:
/// BrowserAI sweeps stray browsers of every session under its data root when it starts, so with the default
/// one a test would end the developer's own browsers.
///
/// The published build is not installed, so its relay starts no background. Each test starts one itself and
/// hands the relay its pipe. The tool called is <c>browserai_list</c>, because it needs no session, no
/// browser and no download.
/// </remarks>
internal sealed class ClientReconnectTests
{
    /// <summary>The scripts these tests run: the shim, the model stub and the driver of the Codex app-server.</summary>
    private static string Rig { get; } =
        Path.Combine(RepositoryLayout.Root.FullName, "tests", "BrowserAI.Tests", "Harness", "RealApps");

    /// <summary>
    /// A server that exits in the middle of a session is what an update leaves behind. The registered command is
    /// <c>shim.js</c>, which starts the published server and ends it after one answered call; the client then
    /// connects again and gets a new one.
    /// </summary>
    /// <remarks>
    /// The shim is each relay's parent and a new process every time, so the second relay finds no record of an
    /// earlier list and refuses. A client whose record names this very list is held by
    /// <c>RelayTests.AClientThatListedThisSameListThroughAnEarlierRelayHasItsFirstCallPassedOn</c>.
    ///
    /// Claude Code 2.1.358 opens with <c>server/discover</c> at 2026-07-28, and with <c>initialize</c> at 2025-11-25
    /// when <c>MCP_PROTOCOL_NEGOTIATION=legacy</c> says so. It also falls back to <c>initialize</c> when the first
    /// answer takes 3 s, so a slow machine can move one connection to the older revision, and the test allows
    /// that. It lists the tools after <c>notifications/tools/list_changed</c>, which older versions did not.
    /// <c>internals/facts/ai-apps.md</c> says how to check this again.
    ///
    /// <c>MCP_TIMEOUT</c> is raised because a headless Claude Code goes on without the server's tools after its own
    /// 30 s, and then no call reaches BrowserAI at all.
    /// </remarks>
    /// <param name="negotiation">What <c>MCP_PROTOCOL_NEGOTIATION</c> is set to, or null for a client left to itself.</param>
    /// <param name="opening">The request the client opens with.</param>
    [Test]
    [Property("Ring", "Installed")]
    [Arguments(null, NewOpening)]
    [Arguments("legacy", OldOpening)]
    public async Task ARealClaudeCodeMeetsTheRefusalOnceAndItsRetryGoesThrough(string? negotiation, string opening)
    {
        var client = await SuiteEnvironment.RequireClientCommandLineAsync();

        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var run = $"suite-cc-{Guid.NewGuid():N}"[..20];
        var work = Directory.CreateDirectory(Path.Combine(await ScratchRoot.PathAsync(), run));

        try
        {
            await RefusedOnceAndRetriedAsync(client, negotiation, opening, run, work);
        }
        catch (Exception failure)
        {
            throw await KeptOnRed.KeepAsync(work.FullName, failure, "claude-reconnect");
        }
    }

    /// <summary>The run of a real Claude Code, whose folder is kept when the test fails.</summary>
    private static async Task RefusedOnceAndRetriedAsync(string client, string? negotiation, string opening, string run, DirectoryInfo work)
    {
        var homes = await ScratchHomes.CreateAsync(Path.Combine(work.FullName, "homes"));
        var project = Directory.CreateDirectory(Path.Combine(work.FullName, "proj")).FullName;
        var sessions = Directory.CreateDirectory(Path.Combine(work.FullName, "sessions")).FullName;
        var appRoot = await ScratchRoot.CreateUnderProfileAsync(run);

        var arguments = new JsonObject { ["directory"] = sessions }.ToJsonString();
        var call = $"tool:mcp__browserai__{SessionToolSurface.List}:{arguments}";

        // The background both relays reach, the first and the one re-dialled.
        await using var background = await BackgroundOverAsync(appRoot, work);

        var mcp = Path.Combine(work.FullName, "mcp.json");

        await File.WriteAllTextAsync(mcp, new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["browserai"] = new JsonObject
                {
                    ["type"] = "stdio",
                    ["command"] = RepositoryPayload.Layout.NodeExecutable,
                    ["args"] = new JsonArray(Path.Combine(Rig, "shim.js")),
                    ["env"] = new JsonObject
                    {
                        ["SHIM_SERVER"] = PublishedSlice.Executable,
                        ["SHIM_SERVER_ARGS"] = background.RelayArguments,
                        ["SHIM_LOGDIR"] = work.FullName,
                        ["SHIM_TAG"] = run,
                        ["SHIM_DIE_AFTER_CALLS"] = "1",
                        ["SHIM_DIED_MARKER"] = Path.Combine(work.FullName, "died-once"),
                    },
                },
            },
        }.ToJsonString());

        var events = Path.Combine(work.FullName, $"{run}.events.log");

        using var stub = await StartNodeAsync(
            Path.Combine(Rig, "apistub.js"),
            work,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["STUB_LOGDIR"] = work.FullName,
                ["STUB_TAG"] = run,

                // Four calls: one the first server answers, one that meets its closed pipe, one the second server
                // refuses, and the retry. Then a sentence, so that the turn ends.
                ["STUB_SCRIPT"] = $"{call}||{call}||{call}||{call}||text:done",
            });

        // The client starts once the stub listens, so a slow stub does not meet the client's own limits.
        const string Listening = "LISTENING on ";
        var address = (await UntilTheLogSays(events, Listening, stub)).Split(Listening)[1].Split(' ')[0];

        var environment = new Dictionary<string, string>(homes.Environment, StringComparer.OrdinalIgnoreCase)
        {
            ["ANTHROPIC_BASE_URL"] = $"http://{address}",
            ["ANTHROPIC_API_KEY"] = "stub-key-not-real",
            ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1",
            ["MCP_TIMEOUT"] = TestDefaults.ProcessHang.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture),
        };

        if (negotiation is not null)
        {
            environment["MCP_PROTOCOL_NEGOTIATION"] = negotiation;
        }

        using var claude = await StartProcessAsync(client, project, environment,
        [
            "-p",
            "--mcp-config", mcp,
            "--strict-mcp-config",
            "--model", "sonnet",
            "--tools", string.Empty,
            "--allowedTools", $"mcp__browserai__{SessionToolSurface.List}",
            "--permission-mode", "acceptEdits",
            "--output-format", "stream-json",
            "--verbose",
            "List the BrowserAI sessions under the directory, four times.",
        ]);

        await WaitFor(claude, "the real client's headless run");

        var wire = await WireAsync(Path.Combine(work.FullName, $"{run}.wire.jsonl"));
        var connections = wire.Select(frame => frame.Shim).Distinct().ToList();

        // Everything below is about a second server, so without a second connection it would assert nothing.
        await Assert.That(connections.Count).IsEqualTo(2)
            .Because($"the client had to re-dial BrowserAI for this arm to be about anything. What it said: {await claude.SaidAsync()}");

        // Both connections spoke the revision this run is about, or the older one from the moment the client
        // stopped waiting for a slow server.
        foreach (var connection in connections)
        {
            await SpokeOneRevisionAsync(
                [.. wire.Where(frame => frame.Shim == connection)],
                [.. wire.Where(frame => frame.Shim != connection)],
                opening,
                ClaudeCodeWaits);
        }

        // Every tool, on the connection the client listed first.
        await Assert.That(ListedOn(wire.Where(frame => frame.Shim == connections[0]))).IsEquivalentTo(WholeSurface());

        var second = wire.Where(frame => frame.Shim == connections[^1]).ToList();

        // The refusal is for a connection that calls before it lists. A list after the first call is allowed,
        // in any number. Both go from client to server, so the shim logged them in the order they were sent.
        var firstCall = second.FindIndex(frame => frame.Method == "tools/call");

        await Assert.That(firstCall).IsGreaterThanOrEqualTo(0)
            .Because("the re-dialled connection has to call BrowserAI for this arm to be about anything");
        await Assert.That(second.Take(firstCall).Count(frame => frame.Method == "tools/list")).IsEqualTo(0)
            .Because("the refusal is for a connection that calls before it lists, and a re-dialled connection that listed first would leave every claim below about nothing");
        await Assert.That(second.Count(frame => frame.Method == "notifications/tools/list_changed")).IsEqualTo(1);

        // The refusal reached the model, read from the request bodies the stub captured. The version in it is
        // the one the second server named on the wire, because the published binary can be a commit behind the
        // test host.
        var served = second.Select(frame => frame.ServerVersion).FirstOrDefault(version => version is not null);

        await Assert.That(served).IsNotNull()
            .Because("the re-dialled server's answers name its version, the one to initialize or every one from 2026-07-28 on, and the shim records it; without it this arm would be comparing against a guess");

        var refusal = SessionErrors.ToolListPredatesThisServer(
            SessionToolSurface.List,
            served!,
            KnownClients.ClaudeCode);

        var received = await ToolResultsAsync(Path.Combine(work.FullName, $"{run}.requests.jsonl"));

        // The refusal's sentences come first and the server's tool list after them.
        await Assert.That(received.Count(text => text.StartsWith(refusal, StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(received.Single(text => text.StartsWith(refusal, StringComparison.Ordinal)))
            .Contains("\n\nThe tools this BrowserAI has now:\n- " + SessionToolSurface.Init + ": ");

        // The retry was forwarded: the tool's ordinary answer arrives after the refusal.
        await Assert.That(received.Any(text => text.Contains("No BrowserAI sessions under", StringComparison.Ordinal))).IsTrue();
        await Assert.That(received.FindIndex(text => text.StartsWith(refusal, StringComparison.Ordinal)) < received.FindLastIndex(text => text.Contains("No BrowserAI sessions under", StringComparison.Ordinal))).IsTrue();
    }

    /// <summary>
    /// Codex asks for the tool list before its first call, so it never meets the refusal. The run goes through
    /// <c>codex app-server</c>, whose <c>mcpServer/tool/call</c> connects and calls without a model.
    /// </summary>
    /// <remarks>
    /// codex-cli 0.180.0-alpha.5.1 opens with <c>server/discover</c> at 2026-07-28, and with <c>initialize</c> when
    /// the server's table hands it <c>CODEX_MCP_PROTOCOL_VERSION</c> with an earlier revision. A server that
    /// refuses 2026-07-28 is ended and started a second time, so one server for a thread shows that it was not
    /// refused.
    /// </remarks>
    /// <param name="revision">What <c>CODEX_MCP_PROTOCOL_VERSION</c> is set to in the server's table, or null for a client left to itself.</param>
    /// <param name="opening">The request the client opens with.</param>
    [Test]
    [Property("Ring", "Installed")]
    [Arguments(null, NewOpening)]
    [Arguments("2025-06-18", OldOpening)]
    public async Task ARealCodexThreadListsAtFirstConnectAndIsNeverRefused(string? revision, string opening)
    {
        var codex = await SuiteEnvironment.RequireCodexCommandLineAsync();

        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var run = $"suite-cx-{Guid.NewGuid():N}"[..20];
        var work = Directory.CreateDirectory(Path.Combine(await ScratchRoot.PathAsync(), run));

        try
        {
            await ListsAndIsNeverRefusedAsync(codex, revision, opening, run, work);
        }
        catch (Exception failure)
        {
            throw await KeptOnRed.KeepAsync(work.FullName, failure, "codex-lists");
        }
    }

    /// <summary>The run of a real Codex thread, whose folder is kept when the test fails.</summary>
    private static async Task ListsAndIsNeverRefusedAsync(string codex, string? revision, string opening, string run, DirectoryInfo work)
    {
        var homes = await ScratchHomes.CreateAsync(Path.Combine(work.FullName, "homes"));
        var home = homes.CodexHome;
        var sessions = Directory.CreateDirectory(Path.Combine(work.FullName, "sessions")).FullName;
        var appRoot = await ScratchRoot.CreateUnderProfileAsync(run);

        await using var background = await BackgroundOverAsync(appRoot, work);

        // Codex's own limits are the suite's hang detector. The driver waits longer than both together, and the test
        // longer than the driver, so that the one that runs out is the one that can say on what.
        var codexWaits = TestDefaults.ProcessHang;
        var driverWaits = (codexWaits * 2) + TestDefaults.InProcessHang;

        // Every path goes in as a JSON string, because a bare backslash would end a TOML value early.
        await File.WriteAllTextAsync(Path.Combine(home, "config.toml"), string.Join(
            '\n',
            "approval_policy = \"never\"",
            "sandbox_mode = \"read-only\"",
            // Codex reads AGENTS.md from the git root down to its working directory, which is inside this
            // repository. A budget of zero keeps the repository's instructions out of the client.
            "project_doc_max_bytes = 0",
            string.Empty,
            "[mcp_servers.browserai]",
            $"command = {Quote(RepositoryPayload.Layout.NodeExecutable)}",
            $"args = [{Quote(Path.Combine(Rig, "shim.js"))}]",
            "env = { "
                + $"SHIM_SERVER = {Quote(PublishedSlice.Executable)}, "
                + $"SHIM_SERVER_ARGS = {Quote(background.RelayArguments)}, "
                + $"SHIM_LOGDIR = {Quote(work.FullName)}, "
                + $"SHIM_TAG = {Quote(run)}, "
                + (revision is null ? string.Empty : $"CODEX_MCP_PROTOCOL_VERSION = {Quote(revision)}, ")
                + "SHIM_DIE_AFTER_CALLS = \"0\" }",
            $"startup_timeout_sec = {codexWaits.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)}",
            $"tool_timeout_sec = {codexWaits.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)}",
            string.Empty));

        var steps = new JsonArray(
            new JsonObject { ["m"] = "initialize", ["timeout"] = driverWaits.TotalMilliseconds, ["p"] = new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "browserai-suite", ["title"] = "suite", ["version"] = "1" } } },
            new JsonObject { ["m"] = "thread/start", ["timeout"] = driverWaits.TotalMilliseconds, ["p"] = new JsonObject() },
            new JsonObject
            {
                ["m"] = "mcpServer/tool/call",
                ["timeout"] = driverWaits.TotalMilliseconds,
                ["p"] = new JsonObject
                {
                    ["threadId"] = "$THREAD",
                    ["server"] = "browserai",
                    ["tool"] = SessionToolSurface.List,
                    ["arguments"] = new JsonObject { ["directory"] = sessions },
                },
            }).ToJsonString();

        using var driver = await StartNodeAsync(
            Path.Combine(Rig, "appserver.js"),
            work,
            new Dictionary<string, string>(homes.Environment, StringComparer.OrdinalIgnoreCase)
            {
                ["CODEX_EXE"] = codex,
                ["DRIVER_LOG"] = Path.Combine(work.FullName, $"{run}.driver.log"),
            },
            steps);

        await WaitFor(driver, "the real Codex app-server run");

        var driverLog = await File.ReadAllTextAsync(Path.Combine(work.FullName, $"{run}.driver.log"));

        // A call that nobody answered is in this log alone, and everything below would only miss what it brings.
        await Assert.That(driverLog).DoesNotContain("TIMEOUT id=");
        await Assert.That(driverLog).Contains("No BrowserAI sessions under");

        var wire = await WireAsync(Path.Combine(work.FullName, $"{run}.wire.jsonl"));

        // It connected once, at the revision this run is about. When a server has not answered in 8 s, Codex
        // 0.180.0-alpha.5.1 sends it initialize, ends it and starts a second one: a slow machine, and no
        // refusal of BrowserAI's.
        var servers = wire.Select(frame => frame.Shim).Distinct().ToList();

        var opened = wire.Where(frame => frame.Shim == servers.FirstOrDefault()).ToList();
        var others = wire.Where(frame => frame.Shim != servers.FirstOrDefault()).ToList();

        if (StoppedWaitingAt(opened, others, CodexWaits) is not null)
        {
            others = servers.Count > 1 ? opened : others;
            wire = [.. wire.Where(frame => frame.Shim == servers[^1])];
        }
        else
        {
            await Assert.That(servers.Count).IsEqualTo(1);
        }

        await SpokeOneRevisionAsync(wire, others, opening, CodexWaits);
        await Assert.That(ListedOn(wire)).IsEquivalentTo(WholeSurface());

        var listed = wire.FindIndex(frame => frame.Method == "tools/list");
        var called = wire.FindIndex(frame => frame.Method == "tools/call");

        await Assert.That(listed).IsGreaterThanOrEqualTo(0);
        await Assert.That(called).IsGreaterThan(listed);

        // The refusal never came: no notification, and the call was answered.
        await Assert.That(wire.Any(frame => frame.Method == "notifications/tools/list_changed")).IsFalse();

        await Assert.That(driverLog).DoesNotContain("has never asked BrowserAI for its tool list");
    }

    /// <summary>
    /// An update waits while the background holds a relay or a kept session, so a BrowserAI that outlives its
    /// Codex would hold every update.
    /// </summary>
    /// <remarks>
    /// Codex ends its server from outside and gives it no end of input to act on (codex-cli 0.155.0-alpha.9.2), so
    /// what counts is that the process is gone and that the background has recorded it.
    ///
    /// The registration is the product's own, over an install folder whose <c>current</c> is a junction to the
    /// published binary, with the data root and the background's pipe added as arguments. They cannot be
    /// environment variables: Codex passes a server a fixed list of variables only.
    ///
    /// Nothing is timed against the machine. The driver holds the app-server until the test has read the relay
    /// and says so in a file, and every other wait is a hang detector.
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    public async Task ABrowserAiRegisteredInCodexServesACallAndLeavesNothingThatHoldsAnUpdate()
    {
        var codex = await SuiteEnvironment.RequireCodexCommandLineAsync();

        // RegisterAI's own limit has to end a run before this process stops waiting for it.
        await Assert.That(TestDefaults.RegisterAiWait - TestDefaults.RegisterAiTimeout)
            .IsGreaterThan(ProcessBounds.RegisterAiBudget - McpRegistrar.ToolTimeout)
            .Because("a RegisterAI this arm stops while it starts Codex can leave Codex suspended, so RegisterAI's own --timeout has to end the run first, with more room than the product leaves");

        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var run = $"suite-cu-{Guid.NewGuid():N}"[..20];
        var work = Directory.CreateDirectory(Path.Combine(await ScratchRoot.PathAsync(), run));

        try
        {
            await ServesACallAndLeavesNothingAsync(codex, run, work);
        }
        catch (Exception failure)
        {
            // The junction to the published binary goes first, so that copying the kept folder cannot walk into it.
            _ = ScratchDirectory.RemoveTree(Path.Combine(work.FullName, "install", RegistrationTarget.CurrentDirectoryName));

            throw await KeptOnRed.KeepAsync(work.FullName, failure, "codex-registered");
        }
    }

    /// <summary>The run of a registered BrowserAI in a real Codex, whose folder is kept when the test fails.</summary>
    private static async Task ServesACallAndLeavesNothingAsync(string codex, string run, DirectoryInfo work)
    {
        var homes = await ScratchHomes.CreateAsync(Path.Combine(work.FullName, "homes"));
        var home = homes.CodexHome;
        var sessions = Directory.CreateDirectory(Path.Combine(work.FullName, "sessions")).FullName;
        var install = Directory.CreateDirectory(Path.Combine(work.FullName, "install")).FullName;
        var appRoot = await ScratchRoot.CreateUnderProfileAsync(run);

        await using var background = await BackgroundOverAsync(appRoot, work);

        var current = Path.Combine(install, RegistrationTarget.CurrentDirectoryName);

        await PathAliases.JunctionAsync(current, PublishedSlice.Directory);

        // project_doc_max_bytes = 0: see ARealCodexThreadListsAtFirstConnectAndIsNeverRefused.
        await File.WriteAllTextAsync(Path.Combine(home, "config.toml"), "approval_policy = \"never\"\nsandbox_mode = \"read-only\"\nproject_doc_max_bytes = 0\n");

        // Registered the product's way.
        var image = Path.Combine(current, RegistrationTarget.AppFileName);
        var server = Path.Combine(current, RegistrationTarget.AppFileName);
        // RegisterAI gets the scratch folder of every app it knows, so that no version of it can reach the
        // person's own files, and it gets the suite's hang detector for every run, because its speed under the
        // load of a full suite is not what this test asks.
        var tool = new PatientRegisterAi(homes.Tool(RegisterAiTool.Beside(image).Executable));

        // RegisterAI names the configuration it reads. That is checked before anything is written, because a
        // variable that did not reach it would leave the person's own.
        var before = (await RegistrationReader.ReadAsync(tool, install, server)).Clients.Single(app => app.Client == TestApps.Codex);

        await Assert.That(before.UserScope.File).IsEqualTo(Path.Combine(home, "config.toml"));

        var registered = await TestApps.ApplyAsync(TestApps.Codex, RegistrationIntent.Install, image, tool, NullLogger.Instance);

        await Assert.That(registered.Status).IsEqualTo(RegistrationStatus.Registered).Because(registered.Detail);

        var listed = (await RegistrationReader.ReadAsync(tool, install, server)).Clients.Single(app => app.Client == TestApps.Codex);

        await Assert.That(listed.UserScope.Command).IsEqualTo(server);
        await Assert.That(listed.UserScope.Ownership).IsEqualTo(RegistrationOwnership.OursAndPresent);

        // The same entry, rewritten with the data root and the background's pipe as arguments.
        //
        // RegisterAI gets --timeout, because its own default is 30 s for a whole run and a --replace with Codex
        // starts Codex four times. This process waits longer than that: see TestDefaults.RegisterAiWait. --startup-timeout gives
        // Codex the same patience with the server.
        var sandboxed = await tool.RunAsync(
            [
                "register", "--name", McpRegistrar.ServerName, "--harness", TestApps.Codex.Key,
                "--owned-root", install, "--replace",
                "--timeout", TestDefaults.RegisterAiTimeout.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture),
                "--startup-timeout", TestDefaults.RegisterAiTimeout.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture),
                "--", server, RegistrationTarget.McpArgument, BrowserAiPaths.DataRootArgument, appRoot,
                BrowserAI.Background.BackgroundPipe.PipeArgument, background.Pipe,
            ],
            TestDefaults.RegisterAiWait);

        await Assert.That(ToolDocuments.TryRead(sandboxed, out var rewritten, out var problem)).IsTrue().Because(problem);
        await Assert.That(rewritten!.For(TestApps.Codex.Key)!.Action).IsEqualTo("replaced")
            .Because($"RegisterAI's document: {sandboxed.Output}{Environment.NewLine}its standard error: {sandboxed.Error}");

        // Started by the real client, with one call. The last step holds the app-server until the test has read
        // the relay and written this file.
        var patience = TestDefaults.ProcessHang.TotalMilliseconds;
        var relayRead = Path.Combine(work.FullName, "relay-read");

        var steps = new JsonArray(
            new JsonObject { ["m"] = "initialize", ["timeout"] = patience, ["p"] = new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "browserai-suite", ["title"] = "suite", ["version"] = "1" } } },
            new JsonObject { ["m"] = "thread/start", ["timeout"] = patience, ["p"] = new JsonObject() },
            new JsonObject
            {
                ["m"] = "mcpServer/tool/call",
                ["timeout"] = patience,
                ["p"] = new JsonObject
                {
                    ["threadId"] = "$THREAD",
                    ["server"] = McpRegistrar.ServerName,
                    ["tool"] = SessionToolSurface.List,
                    ["arguments"] = new JsonObject { ["directory"] = sessions },
                },
            },
            new JsonObject { ["until"] = relayRead }).ToJsonString();

        var driverLog = Path.Combine(work.FullName, $"{run}.driver.log");

        using var driver = await StartNodeAsync(
            Path.Combine(Rig, "appserver.js"),
            work,
            new Dictionary<string, string>(homes.Environment, StringComparer.OrdinalIgnoreCase)
            {
                ["CODEX_EXE"] = codex,
                ["DRIVER_LOG"] = driverLog,

                // Long enough that the app-server's own exit is on the log before the driver could kill it.
                ["DRIVER_KILL_AFTER_MS"] = patience.ToString("F0", CultureInfo.InvariantCulture),
            },
            steps);

        // While it serves, the background holds its relay.
        await UntilTheLogSays(driverLog, "RESP id=3", driver);

        var (pid, created) = await RelayOfAsync(appRoot, background);

        await Assert.That(ProcessLiveness.IsAlive(pid, created)).IsTrue()
            .Because("the positive control: while Codex serves, the relay the background recorded is alive, or the check below proves nothing");

        await File.WriteAllTextAsync(relayRead, "read");
        await WaitFor(driver, "the real Codex app-server run");

        var log = await File.ReadAllTextAsync(driverLog);

        await Assert.That(log).Contains("No BrowserAI sessions under");

        // The app-server left by itself after the end of its input, before the kill.
        var exited = log.IndexOf("APPSERVER EXIT code=0", StringComparison.Ordinal);
        var killed = log.IndexOf("KILLING the app-server", StringComparison.Ordinal);

        await Assert.That(exited).IsGreaterThanOrEqualTo(0);
        await Assert.That(killed < 0 || exited < killed).IsTrue();

        // After Codex, the relay is gone and the background holds nothing.
        await Assert.That(await ProcessIdentity.WaitUntilGoneAsync(pid, created, TestDefaults.ProcessHang)).IsTrue()
            .Because($"BrowserAI's relay, pid {pid.ToString(CultureInfo.InvariantCulture)}, outlived the Codex app-server that started it, and a relay that outlives its host holds every update");

        var went = await RelayWentAsync(appRoot, background, pid);

        await Assert.That(went).Contains("0 relay(s) and 0 session(s) are left")
            .Because("the background's update core reads its relays and its kept sessions, and Codex left it neither");

        // The control: the liveness check can also answer yes.
        await Assert.That(ProcessLiveness.IsAlive(Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess())).IsTrue();
    }

    /// <summary>
    /// The pid and creation time of the relay the background recorded as connected. The pair, because Windows may
    /// have given the pid to another process by the time it is asked about.
    /// </summary>
    /// <remarks>
    /// Both logs may lag behind the answer the test has seen, so this reads again until the relay it finds is
    /// alive, and after the hang detector returns the last one recorded.
    /// </remarks>
    private static async Task<(int Pid, long Created)> RelayOfAsync(string appRoot, ArmBackground background)
    {
        var said = string.Empty;
        (int Pid, long Created)? started = null;

        _ = await WaitForAsync(async () =>
        {
            said = await ProcessLogRecords.InAsync(Path.Combine(appRoot, "logs"), background.Process.Id, background.Created);
            started = LastRelayIn(said) is { } relay ? await StartOfAsync(appRoot, relay) : null;

            return started is { } found && ProcessLiveness.IsAlive(found.Pid, found.Created);
        });

        return started
            ?? throw new InvalidOperationException($"The background recorded no relay connecting under '{appRoot}', or none that wrote a start line. Its records:{Environment.NewLine}{said}");
    }

    /// <summary>
    /// The pid of the last relay the background's records say connected, or null. The last, because Codex ends a
    /// server that has not answered in 8 s and starts a second one.
    /// </summary>
    private static int? LastRelayIn(string said) =>
        System.Text.RegularExpressions.Regex.Matches(said, @"Relay (?<pid>\d+)-\d+ connected") is { Count: > 0 } connected
            ? int.Parse(connected[^1].Groups["pid"].Value, CultureInfo.InvariantCulture)
            : null;

    [Test]
    public async Task TheRelayReadWhileCodexServesIsTheLastOneThatConnected()
    {
        const string Second = "Relay 4242-1 connected, for codex (client pid 7).\nRelay 4242-1 disconnected; 0 relay(s) and 0 session(s) are left.\nRelay 5151-2 connected, for codex (client pid 7).\n";

        await Assert.That(LastRelayIn(Second)).IsEqualTo(5151);
        await Assert.That(LastRelayIn("The background started.\n")).IsNull();
    }

    /// <summary>The background's record that one relay has gone, waited for with a hang detector.</summary>
    private static async Task<string> RelayWentAsync(string appRoot, ArmBackground background, int relay)
    {
        var needle = string.Create(CultureInfo.InvariantCulture, $"Relay {relay}-");
        string? line = null;

        await WaitUntilAsync(
            async () =>
            {
                line = (await ProcessLogRecords.InAsync(Path.Combine(appRoot, "logs"), background.Process.Id, background.Created))
                    .Split('\n')
                    .FirstOrDefault(record => record.Contains(needle, StringComparison.Ordinal) && record.Contains(" disconnected; ", StringComparison.Ordinal));

                return line is not null;
            },
            $"The background recorded no going of relay {relay.ToString(CultureInfo.InvariantCulture)}, whose pipe closes when it ends",
            TestDefaults.RealClientHang);

        return line!;
    }

    /// <summary>The pid and creation time a process wrote on its own start line, or null while there is none.</summary>
    private static async Task<(int Pid, long Created)?> StartOfAsync(string appRoot, int processId)
    {
        var header = string.Create(CultureInfo.InvariantCulture, $" pid={processId}@");

        // Read shared: the background and the relay are still appending to these files.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(appRoot, "logs"), "*.log"))
        {
            foreach (var line in (await TestFiles.ReadSharedAsync(file)).Split('\n'))
            {
                if (!line.Contains(" started. pid=", StringComparison.Ordinal) || !line.Contains(header, StringComparison.Ordinal))
                {
                    continue;
                }

                var stamp = line.IndexOf(" pid=", StringComparison.Ordinal);
                var at = line.IndexOf('@', stamp, StringComparison.Ordinal);
                var end = line.IndexOf(' ', at, StringComparison.Ordinal);

                return (
                    int.Parse(line[(stamp + 5)..at], CultureInfo.InvariantCulture),
                    long.Parse(line[(at + 1)..end], CultureInfo.InvariantCulture));
            }
        }

        return null;
    }

    /// <summary>
    /// Waits until the log of a script says something, and gives the whole log. It fails when the script has gone, or when
    /// the driver has given up a call, which it writes as <c>TIMEOUT</c>.
    /// </summary>
    private static async Task<string> UntilTheLogSays(string path, string needle, ClientRun writer)
    {
        var said = "<none>";

        var came = await WaitForAsync(
            async () =>
            {
                var gone = writer.HasExited;

                said = File.Exists(path) ? await TestFiles.ReadSharedAsync(path) : "<none>";

                return said.Contains(needle, StringComparison.Ordinal)
                    || (gone || said.Contains("TIMEOUT id=", StringComparison.Ordinal)
                        ? throw new InvalidOperationException($"The script {(gone ? "exited" : "gave a call up")} before its log said '{needle}'. Its log: {said}{Environment.NewLine}{await writer.SaidAsync()}")
                        : false);
            },
            TestDefaults.RealClientHang);

        return came
            ? said
            : throw new TimeoutException($"'{path}' did not say '{needle}' within {TestDefaults.RealClientHang}. It says: {said}{Environment.NewLine}{await writer.SaidAsync()}");
    }

    /// <summary>What a client opens with at 2026-07-28: a request that asks what the server speaks.</summary>
    private const string NewOpening = "server/discover";

    /// <summary>What a client opens with at every earlier revision.</summary>
    private const string OldOpening = "initialize";

    /// <summary>The revision that <see cref="NewOpening"/> is served at, which every request names from there on.</summary>
    private const string NewRevision = "2026-07-28";

    /// <summary>
    /// How long Claude Code 2.1.358 waits for the answer to its opening before it sends <c>initialize</c>.
    /// <c>internals/facts/ai-apps.md</c> has it, and how to check it again.
    /// </summary>
    private static readonly TimeSpan ClaudeCodeWaits = TimeSpan.FromSeconds(3);

    /// <summary>The same for codex-cli 0.180.0-alpha.5.1.</summary>
    private static readonly TimeSpan CodexWaits = TimeSpan.FromSeconds(8);

    /// <summary>
    /// The place where a client that opened at 2026-07-28 stopped waiting and sent <c>initialize</c>, or
    /// <see langword="null"/> for a client that waited or never asked.
    /// </summary>
    /// <remarks>
    /// A refusal is never excused: it is an error answer, and the server names its version in a result only.
    ///
    /// An answer can cross the client's <c>initialize</c> on the way. On the wire that looks the same as a client
    /// that read the answer and did not want it. It is excused when the server had been up for half as long as the client
    /// waits, because one that does not want an answer says so as soon as it has it, and this server answers long before
    /// that on a PC that is not busy. It is half, because the client counts from the start of the process and the shim from
    /// the start of Node in it, which a busy PC puts seconds apart. It is excused too when another connection of the same run
    /// took that answer and went on at 2026-07-28.
    /// </remarks>
    /// <param name="connection">The frames of the connection.</param>
    /// <param name="others">The frames of every other connection of the run.</param>
    /// <param name="waits">How long the client waits for the first answer.</param>
    private static int? StoppedWaitingAt(List<WireFrame> connection, List<WireFrame> others, TimeSpan waits)
    {
        var initialize = connection.FindIndex(frame => frame.Request && frame.Method == OldOpening);

        if (initialize <= 0)
        {
            return null;
        }

        var before = connection.Take(initialize).ToList();
        var asked = before.Count(frame => frame.Request && frame.Method == NewOpening);
        var served = before.Count(frame => !frame.Request && frame.Method is null && frame.ServerVersion is not null);

        if (asked + served != before.Count)
        {
            return null;
        }

        return served is 0 || connection[initialize].Up >= waits / 2 || others.Any(frame => frame.Request && frame.Method != NewOpening && frame.Revision == NewRevision)
            ? initialize
            : null;
    }

    /// <summary>The rule both tests over real clients use, held here without a client.</summary>
    [Test]
    public async Task OnlyAnAnswerThatCrossedTheClientsLimitIsExcusedAndARefusalNever()
    {
        const string Served = "2.0.1";
        var waits = TimeSpan.FromSeconds(3);

        var ask = new WireFrame(1, Request: true, NewOpening, NewRevision, ServerVersion: null, Tools: null);
        var served = new WireFrame(1, Request: false, Method: null, Revision: null, Served, Tools: null);
        var refused = served with { ServerVersion = null };
        var older = new WireFrame(1, Request: true, OldOpening, Revision: null, ServerVersion: null, Tools: null);
        var note = older with { Request = false, Method = "notifications/initialized" };
        var call = new WireFrame(2, Request: true, "tools/call", NewRevision, ServerVersion: null, Tools: null);

        List<WireFrame> stayed = [ask, served, call];
        List<WireFrame> wentBack = [ask, served, older, note, call with { Revision = null }];

        // Nothing answered yet, whatever the other connection did.
        await Assert.That(StoppedWaitingAt([ask, older, served], [], waits)).IsEqualTo(1);

        // The answer crossed the client's own limit, and its other connection took it.
        await Assert.That(StoppedWaitingAt(wentBack, stayed, waits)).IsEqualTo(2);

        // It crossed on both connections of the run, each time after the client's whole wait.
        List<WireFrame> late = [ask, served, older with { Up = waits / 2 }, note, call with { Revision = null }];

        await Assert.That(StoppedWaitingAt(late, late, waits)).IsEqualTo(2);

        // The same frames with nothing to show that the client takes such an answer, and sent before its wait was over.
        await Assert.That(StoppedWaitingAt(wentBack, [], waits)).IsNull();
        await Assert.That(StoppedWaitingAt(wentBack, wentBack, waits)).IsNull();
        await Assert.That(StoppedWaitingAt(wentBack, [ask, served], waits)).IsNull();
        await Assert.That(StoppedWaitingAt([ask, served, older with { Up = (waits / 2) - TimeSpan.FromTicks(1) }], [], waits)).IsNull();

        // A refusal, whatever the other connection did and however late it came.
        await Assert.That(StoppedWaitingAt([ask, refused, older], stayed, waits)).IsNull();
        await Assert.That(StoppedWaitingAt([ask, refused, older with { Up = waits }], stayed, waits)).IsNull();

        // A client that opens at the older revision, and one that stayed at the newer.
        await Assert.That(StoppedWaitingAt([older, served], stayed, waits)).IsNull();
        await Assert.That(StoppedWaitingAt(stayed, stayed, waits)).IsNull();
    }

    /// <summary>
    /// The connection opened with this request, and every request on it named the revision of that opening, or
    /// none at the older revisions, which have no place for it.
    /// </summary>
    private static async Task SpokeOneRevisionAsync(List<WireFrame> connection, List<WireFrame> others, string opening, TimeSpan waits)
    {
        var requests = connection.Where(frame => frame.Request).ToList();

        await Assert.That(requests.Count).IsGreaterThan(0);
        await Assert.That(requests[0].Method).IsEqualTo(opening)
            .Because("this run is about a client that opens this way; a client that no longer does has changed what it does by itself, which the facts about the AI apps say how to measure again");

        var stopped = StoppedWaitingAt(connection, others, waits);
        var revision = opening == NewOpening && stopped is null ? NewRevision : null;

        if (stopped is { } at)
        {
            requests = [.. connection.Skip(at).Where(frame => frame.Request)];
        }

        await Assert.That(requests.Where(request => request.Revision != revision).Select(request => request.Method).ToList()).IsEmpty()
            .Because($"every request of this connection carries {revision ?? "no revision of its own"}");
    }

    /// <summary>The names in the first <c>tools/list</c> answer of a connection, or none when nothing listed.</summary>
    private static IReadOnlyList<string> ListedOn(IEnumerable<WireFrame> connection) =>
        connection.Select(frame => frame.Tools).FirstOrDefault(tools => tools is not null) ?? [];

    /// <summary>The names of every tool this build lists, BrowserAI's own and Playwright's.</summary>
    private static IReadOnlyList<string> WholeSurface() =>
        [.. SessionToolSurface.Rewrite(UpstreamToolList.Compiled.Result(), ToolVerdicts.Compiled)["tools"]!.AsArray().Select(tool => (string)tool!["name"]!)];

    /// <summary>One frame the shim saw, reduced to what these tests read.</summary>
    /// <param name="Shim">The shim process it passed through, one for each server.</param>
    /// <param name="Request">Whether it is a request of the client's, with a method and an id.</param>
    /// <param name="Method">The JSON-RPC method, or null for a response.</param>
    /// <param name="Revision">The revision a request named for itself, or null.</param>
    /// <param name="ServerVersion">
    /// The version the server named: on the <c>initialize</c> answer alone at the older revisions, and on every
    /// result from 2026-07-28 on.
    /// </param>
    /// <param name="Tools">The names a <c>tools/list</c> answer holds, or null on any other frame.</param>
    private readonly record struct WireFrame(int Shim, bool Request, string? Method, string? Revision, string? ServerVersion, IReadOnlyList<string>? Tools)
    {
        /// <summary>How long the shim had been up when the frame passed.</summary>
        public TimeSpan Up { get; init; }
    }

    /// <summary>The shim's wire log, in order.</summary>
    private static async Task<List<WireFrame>> WireAsync(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var frames = new List<WireFrame>();

        foreach (var line in await File.ReadAllLinesAsync(path))
        {
            if (line.Length is 0 || JsonNode.Parse(line) is not JsonObject row)
            {
                continue;
            }

            var frame = row["frame"] as JsonObject;

            frames.Add(new WireFrame(
                (int?)row["shim"] ?? 0,
                (string?)row["direction"] == "client->server" && frame?["method"] is not null && frame["id"] is not null,
                (string?)frame?["method"],
                (string?)frame?["revision"],
                (string?)frame?["serverVersion"],
                frame?["tools"] is JsonArray tools ? [.. tools.Select(name => (string)name!)] : null)
            {
                Up = TimeSpan.FromSeconds((double?)row["up"] ?? 0),
            });
        }

        return frames;
    }

    /// <summary>
    /// Every <c>tool_result</c> the model was sent, oldest first. Only the last request is read, because each turn
    /// sends the whole conversation again.
    /// </summary>
    private static async Task<List<string>> ToolResultsAsync(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var lines = (await File.ReadAllLinesAsync(path)).Where(line => line.Length is not 0).ToList();

        if (lines.Count is 0 || JsonNode.Parse(lines[^1]) is not JsonObject last)
        {
            return [];
        }

        var results = new List<string>();

        foreach (var message in last["body"]?["messages"]?.AsArray() ?? [])
        {
            if (message?["content"] is not JsonArray blocks)
            {
                continue;
            }

            foreach (var block in blocks)
            {
                if (block is not JsonObject typed || (string?)typed["type"] != "tool_result")
                {
                    continue;
                }

                results.Add(typed["content"] switch
                {
                    JsonArray parts => string.Concat(parts.Select(part => (string?)part?["text"] ?? string.Empty)),
                    JsonValue text => (string?)text ?? string.Empty,
                    _ => string.Empty,
                });
            }
        }

        return results;
    }

    /// <summary>A TOML string, with every backslash and quote escaped.</summary>
    private static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    /// <summary>
    /// A published background over a scratch data root, in a job of the test's own. The relay gets the same data
    /// root, because the background refuses a relay that names another.
    /// </summary>
    private static async Task<ArmBackground> BackgroundOverAsync(string appRoot, DirectoryInfo work) => await ArmBackground.StartAsync(appRoot, work);

    /// <summary>A background a test started, and what a relay needs to reach it.</summary>
    private sealed class ArmBackground : IAsyncDisposable
    {
        private readonly JobObject _job;

        private ArmBackground(JobObject job, LaunchedProcess process, string pipe, string appRoot)
        {
            _job = job;
            Process = process;
            Pipe = pipe;
            AppRoot = appRoot;
            Created = ProcessIdentity.CreationTimeOf(process.Id);
        }

        public LaunchedProcess Process { get; }

        public string Pipe { get; }

        /// <summary>Its creation time, the other half of its identity.</summary>
        public long Created { get; }

        /// <summary>Its data root.</summary>
        public string AppRoot { get; }

        /// <summary>A relay's arguments, as the JSON array that the shim takes.</summary>
        public string RelayArguments =>
            new JsonArray(Program.McpArgument, BrowserAiPaths.DataRootArgument, AppRoot, BrowserAI.Background.BackgroundPipe.PipeArgument, Pipe).ToJsonString();

        /// <summary>Starts one and waits for its pipe.</summary>
        public static async Task<ArmBackground> StartAsync(string appRoot, DirectoryInfo work)
        {
            var job = JobObject.CreateKillOnClose();

            try
            {
                var environment = PublishedSlice.InheritedEnvironment();

                foreach (var inherited in ClientRun.ParentClientVariables)
                {
                    _ = environment.Remove(inherited);
                }

                var pipe = PublishedBackground.NewPipeName();
                var process = await PublishedBackground.StartAsync(job, work.FullName, environment, pipe, [BrowserAiPaths.DataRootArgument, appRoot]);

                return new ArmBackground(job, process, pipe, appRoot);
            }
            catch
            {
                job.Dispose();
                throw;
            }
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            _job.Dispose();
            Process.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Starts one of the node scripts.</summary>
    private static async Task<ClientRun> StartNodeAsync(string script, DirectoryInfo work, Dictionary<string, string> environment, string? argument = null) =>
        await StartProcessAsync(
            RepositoryPayload.Layout.NodeExecutable,
            work.FullName,
            environment,
            argument is null ? [script] : [script, argument]);

    /// <summary>Starts a process with these variables added to the environment.</summary>
    private static async Task<ClientRun> StartProcessAsync(
        string executable,
        string workingDirectory,
        Dictionary<string, string> environment,
        IReadOnlyList<string> arguments) =>
        await ClientRun.StartAsync(executable, workingDirectory, environment, arguments);

    /// <summary>
    /// Waits for a real client to finish, with a hang detector, and says which one did not and what it had said. How long
    /// it took goes to the output.
    /// </summary>
    private static async Task WaitFor(ClientRun started, string what)
    {
        var waited = Stopwatch.StartNew();

        if (!await started.WaitForExitAsync(TestDefaults.RealClientHang))
        {
            throw new TimeoutException(
                $"{what} had not exited after {TestDefaults.RealClientHang.TotalMinutes.ToString("F0", CultureInfo.InvariantCulture)} minutes. "
                + "That bound is a hang detector and not a promptness claim: these runs take seconds. Something is waiting for input, or the stub never answered. "
                + $"What it said so far: {await started.SaidAsync()}");
        }

        await (TestContext.Current?.OutputWriter.WriteLineAsync($"{what} took {waited.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s") ?? Task.CompletedTask);
    }
}
