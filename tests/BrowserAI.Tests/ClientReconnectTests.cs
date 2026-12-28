// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Registration;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// What a <b>real</b> client does when BrowserAI goes away and comes back, driven
/// against the published binary.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is the half <c>StaleToolListTests</c> cannot claim.</b> That file
/// drives a stub client and establishes that BrowserAI refuses once, with the
/// right sentence, and sends the notification. Whether a real client re-dials at
/// all, whether the sentence reaches the model, and whether the retry it asks for
/// then works are facts about somebody else's binary, and only that binary can
/// answer them.
/// </para>
/// <para>
/// <b>The maintainer's own ask, 2026-09-24, verbatim:</b> <i>"MAke sure to test
/// Q261 from a subagent once implemented and make sure to have test coverage."</i>
/// The measurement he asked for was taken by hand through
/// <c>internals/probes/2026-09-24-q261</c> and is in
/// <c>internals/evidence/2026-09-24-q261</c>; these two arms are the part of it a run
/// can repeat.
/// </para>
/// <para>
/// ⚠️ <b>NOTHING HERE TOUCHES THE MAINTAINER'S OWN STATE, and each half of that
/// is a deliberate override.</b> <c>CLAUDE_CONFIG_DIR</c> is a scratch directory
/// seeded through <see cref="ScratchHomes"/>; <c>CODEX_HOME</c> is a
/// scratch directory with a <c>config.toml</c> this file writes; the model is a
/// local HTTP stub, so <b>no credential is used and no inference happens
/// anywhere</b>; and <see cref="BrowserAiPaths.DataRootArgument"/> points the
/// server BrowserAI's own data root at <see cref="ScratchRoot.ProfileScratchAsync"/>
/// (<i>the argument since 2026-10-08, step 5 of the one-binary build; previously
/// <c>BROWSERAI_ROOT</c> in each client's configuration</i>).
/// </para>
/// <para>
/// ⚠️ <b>The app-root override is not tidiness -- it is the one thing that keeps
/// these arms off another agent's browsers.</b> <c>Program.Main</c> starts the
/// stray sweep in the background at startup and that sweep is machine-wide by
/// design: it hunts browsers belonging to <i>any</i> session under the app root it
/// was given. Left at the default, an arm here would sweep the developer's own.
/// The override is set on the CHILD's environment and never on this process's, so
/// no other arm can inherit it -- which is the defect
/// <see cref="HouseRuleTests.EveryArmInAFileThatOverridesTheEnvironmentRunsBesideNothing"/>
/// exists for, avoided and not serialised around.
/// </para>
/// <para>
/// ⚠️ <b>A relay and a background since 2026-10-09.</b> What a client starts is a
/// relay, which holds no session and starts nothing (S a), and a build that is not
/// installed starts no background (D11 a). So every arm here starts the background
/// itself, in a job of the arm's own and over the same scratch data root, and hands
/// the relay its pipe: through <c>Q261_SERVER_ARGS</c> where the shim starts it, and
/// in the registration's arguments where the client starts it the product's way. The
/// re-dialled server of the first arm is a second relay to the same background, and
/// the stale-list refusal it answers is the relay's (Q261 b).
/// </para>
/// <para>
/// <b>The tool both arms call is <c>browserai_list</c>, and the choice is
/// load-bearing.</b> It resolves no session, starts no browser and provisions
/// nothing, so neither arm can trip a 200 MB download or leave a profile behind --
/// and it is still an ordinary <c>tools/call</c>, which is all Q261's door looks
/// at.
/// </para>
/// </remarks>
internal sealed class ClientReconnectTests
{
    /// <summary>Where the rig this file drives lives.</summary>
    private static string Rig { get; } =
        Path.Combine(RepositoryLayout.Root.FullName, "internals", "probes", "2026-09-24-q261");

    /// <summary>
    /// The <c>--timeout</c> the Codex registration arm hands RegisterAI for its own
    /// <c>register --replace</c>: the suite's hang detector, the maintainer's 171.
    /// </summary>
    private static TimeSpan SandboxTimeout { get; } = TestDefaults.ProcessHang;

    /// <summary>
    /// How long that arm waits for the same run: RegisterAI's own limit and one more
    /// <see cref="McpRegistrar.ToolTimeout"/>, so that RegisterAI's limit ends the run
    /// first.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-21, the build's choice, for his review</b> (previously the wait
    /// was <see cref="TestDefaults.ProcessHang"/> as well, so the two limits fell in the
    /// same instant). A RegisterAI that BrowserAI ends at its wait while RegisterAI is
    /// starting a client leaves that client suspended for good, a row of the hazard
    /// index. RegisterAI 0.3.0 stops the client it is running at its limit and waits up
    /// to five seconds more for that client's output, read in its source on 2026-12-21,
    /// so the room left past its limit is a whole product <c>--timeout</c>, more than the
    /// product leaves its own calls: the shape of the suite's second ask which clients
    /// are installed, <c>SuiteEnvironment.SecondAskWait</c>.
    /// </remarks>
    private static TimeSpan SandboxWait { get; } = SandboxTimeout + McpRegistrar.ToolTimeout;

    /// <summary>
    /// A real Claude Code whose server exited mid-session meets the refusal once,
    /// and the retry it asks for succeeds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The server is made to exit from outside, because BrowserAI has no switch
    /// for it and must not grow one.</b> The registered command is
    /// <c>shim.js</c>, which starts the published server, forwards stdio and ends
    /// that server after it has answered one <c>tools/call</c>. The client then
    /// meets a closed transport, re-dials its registered command, and gets a fresh
    /// server -- which is the shape an update leaves behind.
    /// </para>
    /// <para>
    /// ⚠️ <b>What this arm does NOT assert, and it was measured and not
    /// assumed:</b> that the client re-lists on
    /// <c>notifications/tools/list_changed</c>. Measured 2026-09-24 @ 2.1.281,
    /// 3/3, with 5.1 s of idle connection left between the refusal and the retry:
    /// <b>no <c>tools/list</c> reached the re-dialled server at all.</b> So the
    /// thing that recovers the turn is the refusal, and this arm asserts the
    /// refusal and the retry. The notification is still asserted to have been
    /// SENT, because that is BrowserAI's own behaviour and the reason the wording
    /// mentions it.
    /// </para>
    /// <para>
    /// ⚠️ <i>Added 2026-12-21 @ Claude Code 2.1.353 by addition:</i> <b>the client now
    /// lists after the notification, and this arm allows it.</b> On the re-dialled
    /// connection a <c>tools/list</c> follows the notification within 2 ms, 3/3 in this
    /// arm's own runs and 3/3 with the connection held idle 5.2 s before the retry, and in
    /// those three a second one follows 1.0 s after the handshake, which the client's
    /// debug log calls <i>"Synthesized tools refetch (no notification received)"</i>.
    /// Until that day the arm held the number of <c>tools/list</c> on the re-dialled
    /// connection to 0, and at 2.1.353 it went red on a list that comes after the
    /// refusal. It holds since that no <c>tools/list</c> comes before the connection's
    /// first <c>tools/call</c>, which is the condition the refusal exists for, and allows
    /// any number after it, so nothing it holds depends on how long the connection stays
    /// open: the build's choice, for his review. The runs are in
    /// <c>internals/kb/mcp/protocol.md</c>, beside the 2.1.281 ones.
    /// </para>
    /// <para>
    /// ⚠️ <i>Added 2026-10-13 by addition, the maintainer's 127 c:</i> <b>the shim is each
    /// relay's parent here, and a new process at every launch</b>, so the record the first
    /// relay wrote is keyed by the first shim and the re-dialled relay finds no record of
    /// its own client. It is refused as Q261 b refuses, which is the branch this arm holds
    /// for a real client since that day: a relay with no record. The other branch, a client
    /// whose record names the relay's own list, needs the relay started by the client
    /// itself, with no process between them, and is held in process by
    /// <c>RelayTests.AClientThatListedThisSameListThroughAnEarlierRelayHasItsFirstCallPassedOn</c>.
    /// Against a real Claude Code it is checked by hand and by no arm, the maintainer's
    /// 151 b of 2026-10-13, in his words verbatim <i>"151 b"</i>: re-verification row 149
    /// says how.
    /// </para>
    /// <para>
    /// ⚠️ <b>AT BOTH REVISIONS since 2026-12-25, when BrowserAI offered 2026-07-28 again.</b>
    /// Claude Code 2.1.358 opens with <c>server/discover</c> at 2026-07-28 by itself and
    /// takes <c>initialize</c> at 2025-11-25 only when it is told to
    /// (<c>MCP_PROTOCOL_NEGOTIATION=legacy</c>), so the arm runs once each way. Each run
    /// asserts how the client opened before anything else, and that both connections
    /// spoke that revision to the end, so a client that changes what it does by itself
    /// turns this arm red and does not quietly take one revision's coverage away. Until
    /// that day BrowserAI was pinned to 2025-11-25 and the client fell back to it, which
    /// this arm could not say, because it only asked for an <c>initialize</c> somewhere
    /// on the connection. The first connection is held to the whole surface as well: the
    /// reason 2026-07-28 was taken off in October was real clients that listed no tool.
    /// </para>
    /// <para>
    /// ⚠️ <b>The client waits 3 s for the answer to that opening and then sends
    /// <c>initialize</c></b>, measured 2026-12-26 at 2.1.358, and on a loaded machine a
    /// relay behind the shim is not up in 3 s: the first run of this arm met that on its
    /// re-dialled connection. Such a connection is held to 2025-11-25 from there on, and
    /// everything below holds at either. What each revision looks like on the wire of the
    /// published binary is <c>ProtocolSplitTests</c>' to hold, whatever the machine is doing.
    /// </para>
    /// <para>
    /// <b>The client waits for a slow server as long as the suite's hang detector</b>, since
    /// 2026-12-28 (previously its own 30 s): <c>MCP_TIMEOUT</c>, as the real installer's arm
    /// gives it. After its 30 s a headless client goes on with none of the server's tools, so
    /// the model's calls reach nothing and the wire stays empty, which is the red of 2026-11-18
    /// (internals/HAZARDS.md): no dial at all, on a machine near the end of its memory. How fast the
    /// server comes up is not what the arm asks. A red keeps the run's folder, with the wire,
    /// the stub's requests and the client's streams in it.
    /// </para>
    /// </remarks>
    /// <param name="negotiation">What <c>MCP_PROTOCOL_NEGOTIATION</c> is set to, or null for a client left to itself.</param>
    /// <param name="opening">The request the client opens with.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(null, NewOpening)]
    [Arguments("legacy", OldOpening)]
    public async Task ARealClaudeCodeMeetsTheRefusalOnceAndItsRetryGoesThrough(string? negotiation, string opening)
    {
        var client = await SuiteEnvironment.RequireClientCommandLineAsync();

        PublishedSlice.EnsureFresh();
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

    /// <summary>The run of a real Claude Code, whose folder the arm keeps on a red.</summary>
    /// <param name="client">The client's command line.</param>
    /// <param name="negotiation">What <c>MCP_PROTOCOL_NEGOTIATION</c> is set to, or null for a client left to itself.</param>
    /// <param name="opening">The request the client opens with.</param>
    /// <param name="run">The run's name, which its files carry.</param>
    /// <param name="work">The run's folder.</param>
    /// <returns>The assertion task.</returns>
    private static async Task RefusedOnceAndRetriedAsync(string client, string? negotiation, string opening, string run, DirectoryInfo work)
    {
        var port = FreePort();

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
                        ["Q261_SERVER"] = PublishedSlice.Executable,
                        ["Q261_SERVER_ARGS"] = background.RelayArguments,
                        ["Q261_LOGDIR"] = work.FullName,
                        ["Q261_TAG"] = run,
                        ["Q261_DIE_AFTER_CALLS"] = "1",
                        ["Q261_DIED_MARKER"] = Path.Combine(work.FullName, "died-once"),
                    },
                },
            },
        }.ToJsonString());

        using var stub = await StartNodeAsync(
            Path.Combine(Rig, "apistub.js"),
            work,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["STUB_PORT"] = port.ToString(CultureInfo.InvariantCulture),
                ["STUB_LOGDIR"] = work.FullName,
                ["STUB_TAG"] = run,

                // Four calls: one the first server answers, one that meets its
                // closed pipe, the one the re-dialled server refuses, and the
                // retry. Then a sentence, so the turn ends instead of timing out.
                ["STUB_SCRIPT"] = $"{call}||{call}||{call}||{call}||text:done",
            });

        var environment = new Dictionary<string, string>(homes.Environment, StringComparer.OrdinalIgnoreCase)
        {
            ["ANTHROPIC_BASE_URL"] = $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}",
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

        // ⚠️ THE PREMISE, ASSERTED BEFORE ANYTHING ELSE. Every claim below is
        // about a SECOND server, and a client that did not re-dial produces one --
        // at which point the arm would pass by asserting nothing.
        await Assert.That(connections.Count).IsEqualTo(2)
            .Because($"the client had to re-dial BrowserAI for this arm to be about anything. What it said: {await claude.SaidAsync()}");

        // The other premise: the revision this run is about is the one both connections
        // spoke, from the first request to the last, or from the moment the client stopped
        // waiting for a server that was slow to come up.
        foreach (var connection in connections)
        {
            await SpokeOneRevisionAsync(
                [.. wire.Where(frame => frame.Shim == connection)],
                [.. wire.Where(frame => frame.Shim != connection)],
                opening);
        }

        // Every tool, on the connection the client listed first.
        await Assert.That(ListedOn(wire.Where(frame => frame.Shim == connections[0]))).IsEquivalentTo(WholeSurface());

        var second = wire.Where(frame => frame.Shim == connections[^1]).ToList();

        // The condition Q261 exists for, read off the wire: the re-dialled
        // connection handshakes and calls before it asks for a tool list.
        // Corrected 2026-12-21 @ Claude Code 2.1.353 (previously "and never asks for
        // a tool list", with the number of tools/list held to 0): the client lists
        // after the notification since, so a list after the first call is allowed,
        // in any number. Both frames go from the client to the server, so the order
        // the shim logged them in is the order the client sent them.
        var firstCall = second.FindIndex(frame => frame.Method == "tools/call");

        await Assert.That(firstCall).IsGreaterThanOrEqualTo(0)
            .Because("the re-dialled connection has to call BrowserAI for this arm to be about anything");
        await Assert.That(second.Take(firstCall).Count(frame => frame.Method == "tools/list")).IsEqualTo(0)
            .Because("the refusal is for a connection that calls before it lists, and a re-dialled connection that listed first would leave every claim below about nothing");
        await Assert.That(second.Count(frame => frame.Method == "notifications/tools/list_changed")).IsEqualTo(1);

        // And the refusal reached the MODEL, which is the only place it matters.
        // Read out of the request bodies the stub captured, which are exactly what
        // the model was sent.
        //
        // ⚠️ THE VERSION IN IT IS THE ONE THE RE-DIALLED SERVER NAMED ON THE WIRE
        // -- N16, 2026-09-24 (previously BuildVersion.Current, the TEST HOST's). The
        // refusal names the version of the server that wrote it, and that is the
        // published binary, which a commit touching no source can leave one
        // version behind the tree: measured the same day, 1.1.1-alpha.0.72 against
        // a host built as 1.1.1-alpha.0.73, and this arm went red in both shells
        // over a sentence that was right. The freshness guard now refuses that
        // state by name; this is the half that makes the arm right by construction.
        var served = second.Select(frame => frame.ServerVersion).FirstOrDefault(version => version is not null);

        await Assert.That(served).IsNotNull()
            .Because("the re-dialled server's answers name its version, the one to initialize or every one from 2026-07-28 on, and the shim records it; without it this arm would be comparing against a guess");

        var refusal = SessionErrors.ToolListPredatesThisServer(
            SessionToolSurface.List,
            served!,
            KnownClients.ClaudeCode);

        var received = await ToolResultsAsync(Path.Combine(work.FullName, $"{run}.requests.jsonl"));

        // Its sentences and, since 2026-10-04 (2 b), the server's tool list after
        // them, which ToolListInRefusalsTests holds tool by tool.
        await Assert.That(received.Count(text => text.StartsWith(refusal, StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(received.Single(text => text.StartsWith(refusal, StringComparison.Ordinal)))
            .Contains("\n\nThe tools this BrowserAI has now:\n- " + SessionToolSurface.Init + ": ");

        // The retry the sentence asks for was forwarded and answered: the same
        // tool's ordinary answer arrives after the refusal.
        await Assert.That(received.Any(text => text.Contains("No BrowserAI sessions under", StringComparison.Ordinal))).IsTrue();
        await Assert.That(received.FindIndex(text => text.StartsWith(refusal, StringComparison.Ordinal)) < received.FindLastIndex(text => text.Contains("No BrowserAI sessions under", StringComparison.Ordinal))).IsTrue();
    }

    /// <summary>
    /// A real Codex thread asks for the tool list at first connect, so it never
    /// meets the refusal.
    /// </summary>
    /// <remarks>
    /// <b>Driven through <c>codex app-server</c>, which needs no model at all.</b>
    /// <c>mcpServer/tool/call</c> makes the client connect and call without a turn,
    /// so this arm has no HTTP stub, no credential and nothing scripted for a
    /// model to do. What it establishes is an ordering -- <c>tools/list</c> before
    /// the first <c>tools/call</c> -- and the absence of the refusal, which
    /// together are the whole of why Codex needs no refusal and gets none.
    /// <para>
    /// ⚠️ <b>AT BOTH REVISIONS since 2026-12-25.</b> codex-cli 0.180.0-alpha.5.1 opens
    /// with <c>server/discover</c> at 2026-07-28 by itself, and with <c>initialize</c>
    /// where the server's own table hands it <c>CODEX_MCP_PROTOCOL_VERSION</c> with an
    /// earlier revision. The arm asserts which one opened, that the connection spoke it to
    /// the end, that one server was started for the thread and that it listed the whole
    /// surface. One server is the part the pin of October cost: refused at 2026-07-28,
    /// Codex ends that server and starts a second one to open with <c>initialize</c>.
    /// </para>
    /// </remarks>
    /// <param name="revision">What <c>CODEX_MCP_PROTOCOL_VERSION</c> is set to in the server's table, or null for a client left to itself.</param>
    /// <param name="opening">The request the client opens with.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(null, NewOpening)]
    [Arguments("2025-06-18", OldOpening)]
    public async Task ARealCodexThreadListsAtFirstConnectAndIsNeverRefused(string? revision, string opening)
    {
        var codex = await SuiteEnvironment.RequireCodexCommandLineAsync();

        PublishedSlice.EnsureFresh();
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var run = $"suite-cx-{Guid.NewGuid():N}"[..20];
        var work = Directory.CreateDirectory(Path.Combine(await ScratchRoot.PathAsync(), run));
        var homes = await ScratchHomes.CreateAsync(Path.Combine(work.FullName, "homes"));
        var home = homes.CodexHome;
        var sessions = Directory.CreateDirectory(Path.Combine(work.FullName, "sessions")).FullName;
        var appRoot = await ScratchRoot.CreateUnderProfileAsync(run);

        await using var background = await BackgroundOverAsync(appRoot, work);

        // TOML, and the quoting is why it is written here and not composed by a
        // helper: every path goes in as a JSON string so a backslash cannot end a
        // value early, which is the one way this file can fail silently.
        await File.WriteAllTextAsync(Path.Combine(home, "config.toml"), string.Join(
            '\n',
            "approval_policy = \"never\"",
            "sandbox_mode = \"read-only\"",
            // Codex reads AGENTS.md from the git root down to its working directory when
            // a thread starts (codex-rs 0.155.0-alpha.9.2, agents_md.rs), and this one is
            // inside the repository. A budget of zero keeps the repository's instructions
            // out of the client, as before the instruction files were renamed.
            "project_doc_max_bytes = 0",
            string.Empty,
            "[mcp_servers.browserai]",
            $"command = {Quote(RepositoryPayload.Layout.NodeExecutable)}",
            $"args = [{Quote(Path.Combine(Rig, "shim.js"))}]",
            "env = { "
                + $"Q261_SERVER = {Quote(PublishedSlice.Executable)}, "
                + $"Q261_SERVER_ARGS = {Quote(background.RelayArguments)}, "
                + $"Q261_LOGDIR = {Quote(work.FullName)}, "
                + $"Q261_TAG = {Quote(run)}, "
                + (revision is null ? string.Empty : $"CODEX_MCP_PROTOCOL_VERSION = {Quote(revision)}, ")
                + "Q261_DIE_AFTER_CALLS = \"0\" }",
            "startup_timeout_sec = 60",
            "tool_timeout_sec = 120",
            string.Empty));

        var steps = new JsonArray(
            new JsonObject { ["m"] = "initialize", ["p"] = new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "browserai-suite", ["title"] = "suite", ["version"] = "1" } } },
            new JsonObject { ["m"] = "thread/start", ["p"] = new JsonObject() },
            new JsonObject
            {
                ["m"] = "mcpServer/tool/call",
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

        var wire = await WireAsync(Path.Combine(work.FullName, $"{run}.wire.jsonl"));

        // The premise: it connected at all, once, at the revision this run is about.
        // Without this the assertions below are true of an empty file. A server that was
        // not up in the 8 s Codex waits for the answer to its opening is sent `initialize`
        // and then ended for a second one (measured 2026-12-26 at 0.180.0-alpha.5.1), and
        // that is a slow machine and no refusal of BrowserAI's.
        var servers = wire.Select(frame => frame.Shim).Distinct().ToList();

        var opened = wire.Where(frame => frame.Shim == servers.FirstOrDefault()).ToList();
        var others = wire.Where(frame => frame.Shim != servers.FirstOrDefault()).ToList();

        if (StoppedWaitingAt(opened, others) is not null)
        {
            others = servers.Count > 1 ? opened : others;
            wire = [.. wire.Where(frame => frame.Shim == servers[^1])];
        }
        else
        {
            await Assert.That(servers.Count).IsEqualTo(1);
        }

        await SpokeOneRevisionAsync(wire, others, opening);
        await Assert.That(ListedOn(wire)).IsEquivalentTo(WholeSurface());

        var listed = wire.FindIndex(frame => frame.Method == "tools/list");
        var called = wire.FindIndex(frame => frame.Method == "tools/call");

        await Assert.That(listed).IsGreaterThanOrEqualTo(0);
        await Assert.That(called).IsGreaterThan(listed);

        // And so the refusal never fired: no notification, and the call was
        // answered and not refused.
        await Assert.That(wire.Any(frame => frame.Method == "notifications/tools/list_changed")).IsFalse();

        var driverLog = await File.ReadAllTextAsync(Path.Combine(work.FullName, $"{run}.driver.log"));

        await Assert.That(driverLog).Contains("No BrowserAI sessions under");
        await Assert.That(driverLog).DoesNotContain("has never asked BrowserAI for its tool list");
    }

    /// <summary>
    /// A BrowserAI registered in Codex the product's own way serves a call, does
    /// not outlive the Codex that started it, and leaves nothing that could hold
    /// an update.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's ask, verbatim:</b> <i>"I want the same update effects to
    /// be tested on coded."</i> An update applies only when no other BrowserAI is
    /// live, and a live instance is a HELD marker under the app root -- so the
    /// update effect of a Codex-hosted server is two questions: does the process
    /// go when its host goes, and does anything it leaves stay held.
    /// </para>
    /// <para>
    /// ⚠️ <b>THE PREMISE THIS ARM WAS WRITTEN AGAINST DID NOT HOLD, AND IT WAS
    /// MEASURED AND NOT ASSUMED.</b> It was briefed as "exits on stdin EOF the way
    /// Codex ends it". Measured 2026-09-24 @ codex-cli 0.155.0-alpha.9.2, 3/3,
    /// against the published server under a scratch <c>CODEX_HOME</c>: after the
    /// app-server's own stdin EOF it exits cleanly within about 50 ms, and the
    /// BrowserAI server is gone about 100 ms after that EOF -- with NO
    /// end-of-stream line and no client-exit line in its own log, and its live
    /// marker left behind. Codex TERMINATES it; the server never meets an EOF it
    /// could act on. What the update lane needs survives that: the process is
    /// gone, and the marker it left is not held, so the census does not count it.
    /// </para>
    /// <para>
    /// <b>Registered through <c>McpRegistrar</c> and the RegisterAI the published slice
    /// carries, into a scratch home forced on every run of the tool</b> -- never on
    /// this process's environment, so this file needs no <c>[NotInParallel]</c> and no
    /// other arm inherits it. The install root's <c>current\</c> is a junction to the
    /// published slice, so the registrar composes and checks the server exactly as it
    /// does for an install, finds RegisterAI where an install has it, and Codex starts
    /// the published binary with its payload beside it. <i>Corrected 2026-10-03
    /// (previously "forced on every call the runner makes"), when the runner of each
    /// client's command line went to RegisterAI.</i>
    /// </para>
    /// <para>
    /// ⚠️ <b><c>BROWSERAI_ROOT</c> is added to that registration with Codex's
    /// own <c>--env</c>, and the arm cannot do without it.</b> Codex hands a stdio
    /// server a fixed allowlist of variables and nothing else -- measured
    /// 2026-09-24 @ codex-cli 0.155.0-alpha.9.2, 3/3, with a stand-in server that
    /// recorded what it was given: exactly 20 variables, <c>APPDATA</c> to
    /// <c>WINDIR</c>, and a <c>BROWSERAI_ROOT</c> set on the app-server was not
    /// among them. A server started without it would run its stray sweep over the
    /// developer's own app root.
    /// </para>
    /// <para>
    /// <b>Both directions of the marker check are in the arm.</b> While the server
    /// is serving, the product's own reclaim pass finds its marker HELD; after
    /// Codex has ended, the same pass finds it not held and takes it. A check that
    /// could only ever answer "not held" would pass against a server that never
    /// wrote one.
    /// </para>
    /// <para>
    /// ⚠️ <b>No marker since 2026-10-09, and the question moved to the background's
    /// roster</b> (previously the two directions above). Nothing in the product joins
    /// the live-instance census since the one resident background (S a): what holds an
    /// update is what the background's update core reads, every relay with its
    /// countdown and every kept session (H1), and the background writes what it still
    /// holds each time a relay goes. So the positive control is the relay the
    /// background recorded as connected, alive while Codex serves; and after Codex,
    /// that relay is gone and the background's record of it going leaves no relay and
    /// no session. The registration is the product's own, with the background's pipe
    /// added beside the variable Codex would otherwise drop.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10 for the positive control</b>, which the plant of
    /// 2026-10-09 did not reach separately, against a relay that ended once it had passed
    /// on its first answer: Codex got the call's answer, and the relay the background had
    /// recorded as connected was already gone, <i>"Expected to be true, because the
    /// positive control: while Codex serves, the relay the background recorded is alive,
    /// or the check below proves nothing but found False"</i>. That relay is the shape
    /// the two checks after Codex would have passed over.
    /// </para>
    /// <para>
    /// ⚠️ <b>Nothing in the arm is timed against the machine since 2026-12-28.</b> The driver
    /// holds the app-server until the arm has read the relay and says so in a file
    /// (<i>previously it slept 6 s after the answer, and a test host that took longer read a
    /// relay that had ended</i>); it leaves with the app-server and kills one that stays only
    /// after the hang detector (<i>previously 10 s</i>); every call it makes, and Codex's own
    /// limit on a server's start, has the hang detector too (<i>previously the driver's 120 s
    /// and Codex's 30 s</i>); and the relay is waited for where it was looked at once. A red
    /// keeps the run's folder, the driver's log in it: until that day the log went with the
    /// scratch, and two reds of this arm were read without it.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABrowserAiRegisteredInCodexServesACallAndLeavesNothingThatHoldsAnUpdate()
    {
        var codex = await SuiteEnvironment.RequireCodexCommandLineAsync();

        // Held before anything is started: RegisterAI's own limit ends the arm's
        // registration before this process stops waiting for it.
        await Assert.That(SandboxWait - SandboxTimeout)
            .IsGreaterThan(McpRegistrar.ToolBudget - McpRegistrar.ToolTimeout)
            .Because("a RegisterAI this arm stops while it starts Codex can leave Codex suspended, so RegisterAI's own --timeout has to end the run first, with more room than the product leaves");

        PublishedSlice.EnsureFresh();
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var run = $"suite-cu-{Guid.NewGuid():N}"[..20];
        var work = Directory.CreateDirectory(Path.Combine(await ScratchRoot.PathAsync(), run));

        try
        {
            await ServesACallAndLeavesNothingAsync(codex, run, work);
        }
        catch (Exception failure)
        {
            // Its junction to the published slice first, so nothing that copies the kept
            // folder walks into the slice.
            _ = ScratchDirectory.RemoveTree(Path.Combine(work.FullName, "install", RegistrationTarget.CurrentDirectoryName));

            throw await KeptOnRed.KeepAsync(work.FullName, failure, "codex-registered");
        }
    }

    /// <summary>The run of a registered BrowserAI in a real Codex, whose folder the arm keeps on a red.</summary>
    /// <param name="codex">Codex's command line.</param>
    /// <param name="run">The run's name, which its files carry.</param>
    /// <param name="work">The run's folder.</param>
    /// <returns>The assertion task.</returns>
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

        // ---- Registered the product's way --------------------------------------
        var image = Path.Combine(current, RegistrationTarget.AppFileName);
        var server = Path.Combine(current, RegistrationTarget.AppFileName);
        // ⚠️ EVERY APP'S FOLDER, since 2026-12-21 (previously CODEX_HOME alone), and since
        // 2026-12-26 of every app the payload's RegisterAI knows. The arm asks nothing of
        // the others, and every start of RegisterAI in this suite is handed the whole set
        // anyway, so that no release of it can reach the person's own files.
        //
        // ⚠️ AND EVERY RUN OF THE ARM HAS THE SUITE'S HANG DETECTOR, since 2026-12-28
        // (previously the one that rewrites the entry alone, below). The product's own 30 s
        // are what a person waits, and how fast RegisterAI is under a full suite's load is not
        // what the arm asks: the registration ran past them in two full runs of that day.
        var tool = new PatientRegisterAi(homes.Tool(RegisterAiTool.Beside(image).Executable));

        // ⚠️ THE HOME IS PROVEN BEFORE ANYTHING IS WRITTEN: RegisterAI names the
        // configuration it reads, and a variable that did not reach it would name
        // the person's own.
        var before = (await RegistrationReader.ReadAsync(tool, install, server)).Clients.Single(app => app.Client == TestApps.Codex);

        await Assert.That(before.UserScope.File).IsEqualTo(Path.Combine(home, "config.toml"));

        var registered = await TestApps.ApplyAsync(TestApps.Codex, RegistrationIntent.Install, image, tool, NullLogger.Instance);

        await Assert.That(registered.Status).IsEqualTo(RegistrationStatus.Registered).Because(registered.Detail);

        var listed = (await RegistrationReader.ReadAsync(tool, install, server)).Clients.Single(app => app.Client == TestApps.Codex);

        await Assert.That(listed.UserScope.Command).IsEqualTo(server);
        await Assert.That(listed.UserScope.Ownership).IsEqualTo(RegistrationOwnership.OursAndPresent);

        // The sandbox, added through RegisterAI and Codex's own flag and not by
        // writing its file: the same entry, rewritten with the data root as an
        // argument (since step 5; previously the one variable Codex would otherwise
        // drop, BROWSERAI_ROOT, which no running BrowserAI reads any more), and since
        // 2026-10-09 the pipe of the background the arm started, which a build that is
        // not installed is given (D11 a).
        //
        // ⚠️ THE ARM'S OWN RUN, BOUNDED BY THE SUITE'S HANG DETECTOR -- 2026-10-11
        // (previously McpRegistrar.ToolBudget, the product's 14 s). This call is not the
        // product's: no step of an install makes it, and what the arm asks of it is that
        // the entry is rewritten, not how fast. Under the full suite's load it ran past
        // the 14 s twice of three PowerShell halves in the first gates after the
        // maintainer's decision 54, at async-ps-1 and async-ps-4, and in its own class
        // it ended inside it (the hazard index, the real Codex arm's RegisterAI run).
        //
        // ⚠️ AND RegisterAI'S OWN BUDGET IS THAT BOUND TOO, since 2026-10-14, the
        // maintainer's 171. The bound above was only how long this process waits for
        // RegisterAI; with no --timeout RegisterAI gives its whole run 30 s, its own
        // default, and a --replace with Codex is four runs of Codex. A run that outlasts
        // it is answered "failed", the answer the arm met in the PowerShell half of the
        // gate at 24202002, 46.8 s into the arm (the hazard index). Its document is
        // quoted on a red. Planted red 2026-10-14 in a filtered run, with a Codex the rig
        // slowed by 12 s a run, named to this run with RegisterAI's own --harness-exe (--client-exe then) in a
        // change never committed: with no --timeout the action read "failed", Codex
        // stopped while writing the entry, 30.9 s into the arm; with the ten minutes, the
        // same four slow runs read "replaced".
        //
        // ⚠️ AND THIS PROCESS WAITS PAST THAT BUDGET, since 2026-12-21 (previously
        // TestDefaults.ProcessHang for both, so the two limits fell in the same instant):
        // SandboxWait says why.
        //
        // ⚠️ AND CODEX WAITS FOR THE SERVER AS LONG, since 2026-12-28, with RegisterAI's
        // --startup-timeout (previously Codex's own 30 s, twice). How fast a published
        // server starts under the suite's load is not what the arm asks.
        var sandboxed = await tool.RunAsync(
            [
                "register", "--name", McpRegistrar.ServerName, "--harness", TestApps.Codex.Key,
                "--owned-root", install, "--replace",
                "--timeout", SandboxTimeout.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture),
                "--startup-timeout", SandboxTimeout.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture),
                "--", server, RegistrationTarget.McpArgument, BrowserAiPaths.DataRootArgument, appRoot,
                BrowserAI.Coordination.BackgroundPipe.PipeArgument, background.Pipe,
            ],
            SandboxWait);

        await Assert.That(ToolDocuments.TryRead(sandboxed, out var rewritten, out var problem)).IsTrue().Because(problem);
        await Assert.That(rewritten!.For(TestApps.Codex.Key)!.Action).IsEqualTo("replaced")
            .Because($"RegisterAI's document: {sandboxed.Output}{Environment.NewLine}its standard error: {sandboxed.Error}");

        // ---- Started by the real client, one call ------------------------------
        // Every step waits as long as the hang detector, and the last one holds the
        // app-server until the arm has read the relay and written this file.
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

                // Long enough that the app-server's own exit, if it comes, is on
                // the log before the driver's kill could have caused it, and the
                // driver leaves with the app-server and waits no longer.
                ["DRIVER_KILL_AFTER_MS"] = patience.ToString("F0", CultureInfo.InvariantCulture),
                ["DRIVER_LEAVES_WITH_APPSERVER"] = "1",
            },
            steps);

        // ---- While it serves: the background holds its relay ----------------------
        await UntilTheLogSays(driverLog, "RESP id=3", driver);

        var (pid, created) = await RelayOfAsync(appRoot, background);

        await Assert.That(ProcessLiveness.IsAlive(pid, created)).IsTrue()
            .Because("the positive control: while Codex serves, the relay the background recorded is alive, or the check below proves nothing");

        await File.WriteAllTextAsync(relayRead, "read");
        await WaitFor(driver, "the real Codex app-server run");

        var log = await File.ReadAllTextAsync(driverLog);

        // It served the call.
        await Assert.That(log).Contains("No BrowserAI sessions under");

        // The app-server left on its own after its stdin EOF, before the kill.
        var exited = log.IndexOf("APPSERVER EXIT code=0", StringComparison.Ordinal);
        var killed = log.IndexOf("KILLING the app-server", StringComparison.Ordinal);

        await Assert.That(exited).IsGreaterThanOrEqualTo(0);
        await Assert.That(killed < 0 || exited < killed).IsTrue();

        // ---- After Codex: the relay is gone, and the background holds nothing ----
        await Assert.That(await ProcessIdentity.WaitUntilGoneAsync(pid, created, TestDefaults.ProcessHang)).IsTrue()
            .Because($"BrowserAI's relay, pid {pid.ToString(CultureInfo.InvariantCulture)}, outlived the Codex app-server that started it, and a relay that outlives its host holds every update");

        var went = await RelayWentAsync(appRoot, background, pid);

        await Assert.That(went).Contains("0 relay(s) and 0 session(s) are left")
            .Because("the background's update core reads its relays and its kept sessions, and Codex left it neither");

        // The control for the liveness read itself: it can say "alive".
        await Assert.That(ProcessLiveness.IsAlive(Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess())).IsTrue();
    }

    /// <summary>
    /// The relay the background recorded as connected, as the pid and creation time
    /// the relay stamped on its own start line.
    /// </summary>
    /// <remarks>
    /// <b>The pair and never the pid alone</b>, read off the <c>pid=N@FILETIME</c>
    /// stamp every line of the process log carries: a pid on its own can be
    /// Windows' next process by the time it is asked about, and a liveness answer
    /// about a stranger is worse than none. ⚠️ <i>Corrected 2026-10-09 (previously
    /// <c>ServerStartedIn</c>, the first start line under the root): the background
    /// writes the first one, so the relay is found through the background's record
    /// of it.</i> <i>Corrected 2026-12-28 (previously read once, and the first relay the
    /// background had recorded)</i>: both logs may be a moment behind the answer the arm
    /// has seen, so the reading is repeated until the relay it names is alive, and
    /// <see cref="LastRelayIn"/> says why it is the last one.
    /// </remarks>
    /// <param name="appRoot">The app root both were given.</param>
    /// <param name="background">The background.</param>
    /// <returns>The relay's pid and creation time: one that is alive, or after the hang detector the last one recorded.</returns>
    private static async Task<(int Pid, long Created)> RelayOfAsync(string appRoot, ArmBackground background)
    {
        using var deadline = new CancellationTokenSource(TestDefaults.InProcessHang);

        while (true)
        {
            var over = deadline.IsCancellationRequested;
            var said = await ProcessLogRecords.InAsync(Path.Combine(appRoot, "logs"), background.Process.Id, background.Created);
            var started = LastRelayIn(said) is { } relay ? await StartOfAsync(appRoot, relay) : null;

            if (started is { } found && (over || ProcessLiveness.IsAlive(found.Pid, found.Created)))
            {
                return found;
            }

            if (over)
            {
                throw new InvalidOperationException($"The background recorded no relay connecting under '{appRoot}', or none that wrote a start line. Its records:{Environment.NewLine}{said}");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), CancellationToken.None);
        }
    }

    /// <summary>The pid of the last relay a background's records say connected.</summary>
    /// <remarks>
    /// <b>The last one and not the first</b> (2026-12-28): a server that has not answered
    /// Codex's opening in 8 s is ended and a second one started, measured 2026-12-26, so on a
    /// slow machine the first relay is gone by the time a call is answered.
    /// </remarks>
    /// <param name="said">The background's records.</param>
    /// <returns>The pid, or null where none connected.</returns>
    private static int? LastRelayIn(string said) =>
        System.Text.RegularExpressions.Regex.Matches(said, @"Relay (?<pid>\d+)-\d+ connected") is { Count: > 0 } connected
            ? int.Parse(connected[^1].Groups["pid"].Value, CultureInfo.InvariantCulture)
            : null;

    /// <summary>
    /// The relay the Codex arm reads is the last one the background recorded, and none
    /// where none connected.
    /// </summary>
    /// <remarks>It needs no Codex, so which relay is read is held on every machine.</remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheRelayReadWhileCodexServesIsTheLastOneThatConnected()
    {
        const string Second = "Relay 4242-1 connected, for codex (client pid 7).\nRelay 4242-1 disconnected; 0 relay(s) and 0 session(s) are left.\nRelay 5151-2 connected, for codex (client pid 7).\n";

        await Assert.That(LastRelayIn(Second)).IsEqualTo(5151);
        await Assert.That(LastRelayIn("The background started.\n")).IsNull();
    }

    /// <summary>The background's record of one relay going, once it is written.</summary>
    /// <remarks>A hang detector and not a promptness claim, on the bound <see cref="WaitFor"/> uses.</remarks>
    /// <param name="appRoot">The app root the background was given.</param>
    /// <param name="background">The background.</param>
    /// <param name="relay">The relay's pid.</param>
    /// <returns>The record's line.</returns>
    private static async Task<string> RelayWentAsync(string appRoot, ArmBackground background, int relay)
    {
        var needle = string.Create(CultureInfo.InvariantCulture, $"Relay {relay}-");
        using var deadline = new CancellationTokenSource(TestDefaults.RealClientHang);

        while (true)
        {
            var line = (await ProcessLogRecords.InAsync(Path.Combine(appRoot, "logs"), background.Process.Id, background.Created))
                .Split('\n')
                .FirstOrDefault(record => record.Contains(needle, StringComparison.Ordinal) && record.Contains(" disconnected; ", StringComparison.Ordinal));

            if (line is not null)
            {
                return line;
            }

            if (deadline.IsCancellationRequested)
            {
                throw new TimeoutException($"The background recorded no going of relay {relay.ToString(CultureInfo.InvariantCulture)}. That bound is a hang detector: a relay's pipe closes when it ends.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), CancellationToken.None);
        }
    }

    /// <summary>The pid and creation time one process stamped on its own start line.</summary>
    /// <param name="appRoot">The app root it was given.</param>
    /// <param name="processId">The pid.</param>
    /// <returns>The pid and its creation time, or null where no start line of it is written yet.</returns>
    private static async Task<(int Pid, long Created)?> StartOfAsync(string appRoot, int processId)
    {
        var header = string.Create(CultureInfo.InvariantCulture, $" pid={processId}@");

        // Read shared: the background and the relay are both alive and appending to
        // these files while the arm reads them (2026-10-09; the reader this replaced
        // ran once the one server it looked for had gone).
        foreach (var file in Directory.EnumerateFiles(Path.Combine(appRoot, "logs"), "*.log"))
        {
            foreach (var line in (await ReadSharedAsync(file)).Split('\n'))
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
    /// Waits until the driver's log carries a line, or the driver has gone or has given a
    /// call up, which it writes as <c>TIMEOUT</c>.
    /// </summary>
    /// <remarks>
    /// <b>A hang detector and not a promptness claim</b>, on the same derived
    /// bound <see cref="WaitFor"/> uses.
    /// </remarks>
    /// <param name="path">The log.</param>
    /// <param name="needle">What to wait for.</param>
    /// <param name="writer">The process that writes it.</param>
    /// <returns>The wait.</returns>
    private static async Task UntilTheLogSays(string path, string needle, ClientRun writer)
    {
        using var deadline = new CancellationTokenSource(TestDefaults.RealClientHang);

        while (!deadline.IsCancellationRequested)
        {
            var gone = writer.HasExited;
            var said = File.Exists(path) ? await ReadSharedAsync(path) : "<none>";

            if (said.Contains(needle, StringComparison.Ordinal))
            {
                return;
            }

            if (gone || said.Contains("TIMEOUT id=", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"The driver {(gone ? "exited" : "gave a call up")} before its log said '{needle}'. Its log: {said}");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token).ConfigureAwait(false);
        }

        throw new TimeoutException($"'{path}' never said '{needle}'. That bound is a hang detector: the real run takes seconds.");
    }

    /// <summary>A file another process is still appending to, read without taking it.</summary>
    /// <param name="path">The file.</param>
    /// <returns>Its text.</returns>
    private static async Task<string> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);

        return await reader.ReadToEndAsync();
    }

    /// <summary>What a client opens with at 2026-07-28: a request that asks what the server speaks.</summary>
    private const string NewOpening = "server/discover";

    /// <summary>What a client opens with at every earlier revision.</summary>
    private const string OldOpening = "initialize";

    /// <summary>The revision that opening is served at, which every request names from there on.</summary>
    private const string NewRevision = "2026-07-28";

    /// <summary>
    /// Where a client that opened at 2026-07-28 stopped waiting for its answer and sent
    /// <c>initialize</c>: before the server had answered anything, or while its answer was
    /// on the way.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A refusal is never excused</b>, so a client that goes back to the older revision
    /// after BrowserAI refused the newer one, which is what the pin of October had it do,
    /// stays red: a refusal is an error answer, and the server names its version in a result
    /// only.
    /// </para>
    /// <para>
    /// ⚠️ <b>AN ANSWER THAT CROSSED THE CLIENT'S LIMIT IS EXCUSED SINCE 2026-12-27, AND
    /// ONLY ON THE WORD OF THE OTHER CONNECTION.</b> <i>Previously nothing answered before
    /// the <c>initialize</c> was the whole of the condition.</i> In the Git Bash half of the
    /// run at <c>9a34109a</c> the answer passed the shim 2.712 s after the request and
    /// Claude Code's <c>initialize</c> 1 ms after the answer: the client counts its 3 s from
    /// before the shim is up, so the shim's times cannot say how long it had waited. Such a
    /// crossing looks the same on the wire as a client that read the answer and would not
    /// have it. What tells them apart is the same client with the same server in the same
    /// run: it took that answer on its other connection and went on at 2026-07-28. Where no
    /// other connection says so, the arm stays red.
    /// </para>
    /// </remarks>
    /// <param name="connection">The connection's frames, in order.</param>
    /// <param name="others">The frames of the run's other connections, in order.</param>
    /// <returns>The place of the <c>initialize</c>, or <see langword="null"/> for a client that waited, or never asked.</returns>
    private static int? StoppedWaitingAt(List<WireFrame> connection, List<WireFrame> others)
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

        return served is 0 || others.Any(frame => frame.Request && frame.Method != NewOpening && frame.Revision == NewRevision)
            ? initialize
            : null;
    }

    /// <summary>
    /// A client that stopped waiting is told from one that would not have the answer: an
    /// answer that crossed its <c>initialize</c> is excused when the run's other connection
    /// took the same answer, and a refusal never is.
    /// </summary>
    /// <remarks>
    /// The first connection below is the one of 2026-12-27, frame for frame. It needs no
    /// client, so what the two arms over real clients excuse is held on every machine.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task OnlyAnAnswerThatCrossedTheClientsLimitIsExcusedAndARefusalNever()
    {
        const string Served = "2.0.1";

        var ask = new WireFrame(1, Request: true, NewOpening, NewRevision, ServerVersion: null, Tools: null);
        var served = new WireFrame(1, Request: false, Method: null, Revision: null, Served, Tools: null);
        var refused = served with { ServerVersion = null };
        var older = new WireFrame(1, Request: true, OldOpening, Revision: null, ServerVersion: null, Tools: null);
        var note = older with { Request = false, Method = "notifications/initialized" };
        var call = new WireFrame(2, Request: true, "tools/call", NewRevision, ServerVersion: null, Tools: null);

        List<WireFrame> stayed = [ask, served, call];
        List<WireFrame> wentBack = [ask, served, older, note, call with { Revision = null }];

        // Nothing answered yet, whatever the other connection did.
        await Assert.That(StoppedWaitingAt([ask, older, served], [])).IsEqualTo(1);

        // The answer crossed the client's own limit, and its other connection took it.
        await Assert.That(StoppedWaitingAt(wentBack, stayed)).IsEqualTo(2);

        // The same frames with nothing to show that the client takes such an answer.
        await Assert.That(StoppedWaitingAt(wentBack, [])).IsNull();
        await Assert.That(StoppedWaitingAt(wentBack, wentBack)).IsNull();
        await Assert.That(StoppedWaitingAt(wentBack, [ask, served])).IsNull();

        // A refusal, whatever the other connection did.
        await Assert.That(StoppedWaitingAt([ask, refused, older], stayed)).IsNull();

        // A client that opens at the older revision, and one that stayed at the newer.
        await Assert.That(StoppedWaitingAt([older, served], stayed)).IsNull();
        await Assert.That(StoppedWaitingAt(stayed, stayed)).IsNull();
    }

    /// <summary>
    /// A connection opened the way it was meant to, and every request on it named the
    /// revision of that opening, or none at the revisions that have no place for one.
    /// </summary>
    /// <param name="connection">The connection's frames, in order.</param>
    /// <param name="others">The frames of the run's other connections, in order.</param>
    /// <param name="opening">The request it opens with.</param>
    /// <returns>The assertion task.</returns>
    private static async Task SpokeOneRevisionAsync(List<WireFrame> connection, List<WireFrame> others, string opening)
    {
        var requests = connection.Where(frame => frame.Request).ToList();

        await Assert.That(requests.Count).IsGreaterThan(0);
        await Assert.That(requests[0].Method).IsEqualTo(opening)
            .Because("this run is about a client that opens this way; a client that no longer does has changed what it does by itself, which the kb's section on both revisions says how to measure again");

        var stopped = StoppedWaitingAt(connection, others);
        var revision = opening == NewOpening && stopped is null ? NewRevision : null;

        if (stopped is { } at)
        {
            requests = [.. connection.Skip(at).Where(frame => frame.Request)];
        }

        await Assert.That(requests.Where(request => request.Revision != revision).Select(request => request.Method).ToList()).IsEmpty()
            .Because($"every request of this connection carries {revision ?? "no revision of its own"}");
    }

    /// <summary>The names of the tools the first <c>tools/list</c> answer of a connection holds.</summary>
    /// <param name="connection">The connection's frames, in order.</param>
    /// <returns>The names, or none when nothing listed.</returns>
    private static IReadOnlyList<string> ListedOn(IEnumerable<WireFrame> connection) =>
        connection.Select(frame => frame.Tools).FirstOrDefault(tools => tools is not null) ?? [];

    /// <summary>The names of every tool this build answers <c>tools/list</c> with, BrowserAI's own and upstream's.</summary>
    /// <returns>The names.</returns>
    private static IReadOnlyList<string> WholeSurface() =>
        [.. SessionToolSurface.Rewrite(UpstreamToolList.Compiled.Result(), ToolVerdicts.Compiled)["tools"]!.AsArray().Select(tool => (string)tool!["name"]!)];

    /// <summary>One frame the shim saw, reduced to what these arms read.</summary>
    /// <param name="Shim">Which shim process it passed through, which is which server.</param>
    /// <param name="Request">Whether it is a request of the client's, with a method and an id.</param>
    /// <param name="Method">The JSON-RPC method, or null for a response.</param>
    /// <param name="Revision">The revision a request named for itself, and null where it named none.</param>
    /// <param name="ServerVersion">
    /// The version the server named in the answer: on its <c>initialize</c> answer alone
    /// at the older revisions, on every result from 2026-07-28 on, and null on every
    /// other frame.
    /// </param>
    /// <param name="Tools">The names a <c>tools/list</c> answer holds, and null on every other frame.</param>
    private readonly record struct WireFrame(int Shim, bool Request, string? Method, string? Revision, string? ServerVersion, IReadOnlyList<string>? Tools);

    /// <summary>The shim's wire log, in order.</summary>
    /// <param name="path">The log the shim wrote.</param>
    /// <returns>Every frame it recorded.</returns>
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
                frame?["tools"] is JsonArray tools ? [.. tools.Select(name => (string)name!)] : null));
        }

        return frames;
    }

    /// <summary>
    /// Every <c>tool_result</c> the model was sent, in order, deduplicated by
    /// position and not by value.
    /// </summary>
    /// <remarks>
    /// <b>Read from the API request bodies and not from the client's output</b>,
    /// because those bodies are literally what the model saw -- the client's own
    /// stream is a rendering of it. Each turn resends the whole conversation, so
    /// the LAST turn's message list carries every result exactly once, which is why
    /// only that one is read.
    /// </remarks>
    /// <param name="path">The stub's request capture.</param>
    /// <returns>The results, oldest first.</returns>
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
    /// <param name="value">The value.</param>
    /// <returns>The quoted literal.</returns>
    private static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    /// <summary>
    /// A published background over a scratch data root, in a job of the arm's own, on
    /// a pipe nothing else serves.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-09.</b> The data root reaches it the way it reaches the relay,
    /// through the suite's variable on its own environment, and never through this
    /// process's: the background judges the relay's greeting against its data root,
    /// so the two must name the same one.
    /// </remarks>
    /// <param name="appRoot">The scratch data root, under the user's profile.</param>
    /// <param name="work">Its working directory.</param>
    /// <returns>The background.</returns>
    private static async Task<ArmBackground> BackgroundOverAsync(string appRoot, DirectoryInfo work) => await ArmBackground.StartAsync(appRoot, work);

    /// <summary>A background an arm started, and what a relay needs to reach it.</summary>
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

        /// <summary>The background.</summary>
        public LaunchedProcess Process { get; }

        /// <summary>Its pipe.</summary>
        public string Pipe { get; }

        /// <summary>Its creation time, the other half of its identity.</summary>
        public long Created { get; }

        /// <summary>Its data root, a scratch root under the profile, with no space in it.</summary>
        public string AppRoot { get; }

        /// <summary>
        /// A relay's arguments, space-separated as the shim takes them: <c>--mcp</c>, the
        /// data root and the pipe. <i>The data root since 2026-10-08, step 5 (previously
        /// each client's configuration carried the suite's <c>BROWSERAI_ROOT</c>).</i>
        /// </summary>
        public string RelayArguments => $"{Program.McpArgument} {BrowserAiPaths.DataRootArgument} {AppRoot} {BrowserAI.Coordination.BackgroundPipe.PipeArgument} {Pipe}";

        /// <summary>Starts one and waits for its pipe.</summary>
        /// <param name="appRoot">The scratch data root.</param>
        /// <param name="work">Its working directory.</param>
        /// <returns>The background.</returns>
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

    /// <summary>A port nothing is listening on, taken by binding it and letting go.</summary>
    /// <remarks>
    /// <b>Bound and released, and not picked from a range</b>, because the suite
    /// runs in parallel and two arms choosing the same number is a flake that looks
    /// like a client defect. The window between the release and the stub's own bind
    /// is the residual and is named and not implied.
    /// </remarks>
    /// <returns>The port.</returns>
    private static int FreePort()
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        return ((IPEndPoint)probe.LocalEndPoint!).Port;
    }

    /// <summary>Starts a node script from the rig.</summary>
    /// <param name="script">The script.</param>
    /// <param name="work">Its working directory.</param>
    /// <param name="environment">What to add to the inherited environment.</param>
    /// <param name="argument">One argument, for the driver that takes its steps that way.</param>
    /// <returns>The run.</returns>
    private static async Task<ClientRun> StartNodeAsync(string script, DirectoryInfo work, Dictionary<string, string> environment, string? argument = null) =>
        await StartProcessAsync(
            RepositoryPayload.Layout.NodeExecutable,
            work.FullName,
            environment,
            argument is null ? [script] : [script, argument]);

    /// <summary>Starts a process through the harness, with no console.</summary>
    /// <param name="executable">What to start.</param>
    /// <param name="workingDirectory">Where.</param>
    /// <param name="environment">What to add to the inherited environment.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>The run.</returns>
    private static async Task<ClientRun> StartProcessAsync(
        string executable,
        string workingDirectory,
        Dictionary<string, string> environment,
        IReadOnlyList<string> arguments) =>
        await ClientRun.StartAsync(executable, workingDirectory, environment, arguments);

    /// <summary>
    /// Waits for a real client to finish, or says which one did not.
    /// </summary>
    /// <remarks>
    /// <b>A hang detector and not a promptness claim.</b> The bound is
    /// <see cref="TestDefaults.RealClientHang"/>, which is derived and not written
    /// here; what these runs actually take is seconds.
    /// </remarks>
    /// <param name="started">The run.</param>
    /// <param name="what">What it was, for the failure.</param>
    /// <returns>The wait.</returns>
    private static async Task WaitFor(ClientRun started, string what)
    {
        if (!await started.WaitForExitAsync(TestDefaults.RealClientHang))
        {
            throw new TimeoutException(
                $"{what} had not exited after {TestDefaults.RealClientHang.TotalMinutes.ToString("F0", CultureInfo.InvariantCulture)} minutes. "
                + "That bound is a hang detector and not a promptness claim: these runs take seconds. Something is waiting for input, or the stub never answered.");
        }
    }

    /// <summary>RegisterAI with <see cref="SandboxTimeout"/> for every run in place of the product's own time.</summary>
    /// <param name="inner">The real tool.</param>
    private sealed class PatientRegisterAi(IRegisterAi inner) : IRegisterAi
    {
        /// <inheritdoc />
        public string Executable => inner.Executable;

        /// <inheritdoc />
        public Task<ToolRun> RunAsync(IReadOnlyList<string> arguments, TimeSpan budget)
        {
            string[] patient = [.. arguments];
            var timeout = Array.IndexOf(patient, "--timeout");

            if (timeout >= 0)
            {
                patient[timeout + 1] = SandboxTimeout.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);
            }

            return inner.RunAsync(patient, SandboxWait);
        }
    }
}
