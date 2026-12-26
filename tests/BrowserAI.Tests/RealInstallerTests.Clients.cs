// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Coordination;
using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// An installed BrowserAI between the real clients: the background the Task Scheduler
/// starts at sign-in, the registration the install hook wrote, a real Claude Code and a
/// real Codex, each ending the server it started its own way.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-26 for what the build of 2026-10-03 left owed</b>: an arm through a real
/// task and a real client with a test pack, that ends the client's program the way each
/// client does and finds the session as it was left. The arms beside this one run the same
/// install and the same task with the suite as the client, so what is new here is the
/// clients: which command they start, what they give it, and how they end it.
/// </para>
/// <para>
/// <b>Nothing of the person's is read or written.</b> Codex runs over the scratch home the
/// installer was given and Claude Code over one of its own, Claude Code's model is the arm
/// itself (<see cref="ScriptedModel"/>), and Codex is asked for tool calls through its
/// app-server, which needs no model. Every session is headless, and both clients start without a
/// console window.
/// </para>
/// </remarks>
internal sealed partial class RealInstallerTests
{
    /// <summary>The page the clients hand to each other.</summary>
    private const string HandedPage = "handed-on";

    /// <summary>
    /// One session goes from client to client with its page still loaded: a Claude Code that
    /// finishes, a Codex that is closed, a Claude Code that is killed in the middle of a
    /// turn, a Codex that is killed, and a last client that finds what the fourth one left.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What each client leaves is a value in the page's own memory</b>, and the next one
    /// reads it before it writes its own. A browser that was closed and reopened, or a page
    /// that was loaded again, has none, whatever its address and its text say; and the site
    /// is asked for the page once in the whole arm.
    /// </para>
    /// <para>
    /// <b>What is read of each end</b>: the server the client started is the install's own
    /// executable by its full path, started by that client; it is gone, by pid and creation
    /// time, while the client's job is still open where the client ended it itself, so the
    /// arm's own cleaning up is never what ended it; and the background judged its going and
    /// kept the session. The background is one process from the first client to the last.
    /// </para>
    /// <para>
    /// <b>Hang detectors and nothing else.</b> No assertion says how fast anything was, the
    /// session never closes for being idle, and the client that is killed is killed while
    /// the arm holds its turn. How each server said it ended goes to the arm's output, which
    /// the run's own HTML report carries for a passed arm too.
    /// </para>
    /// <para>
    /// <b>Watched red four times on 2026-12-26</b>, each against a pack with one thing planted
    /// in it. A background that closes the browser of a client that went: the second client,
    /// the Codex that is closed, was refused its read. One that loads the page again in the same
    /// browser: that client found nothing in the page's memory. One that loads the page once
    /// more in a second tab, beside the one the clients hand on: every client found its value,
    /// and the site had been asked for the page five times. And an install whose RegisterAI
    /// gives no answer in time, to the install hook and to the background alike: the arm failed
    /// as soon as the background's pass had ended, with what both had recorded.
    /// Another plant left it green, and has to: with a relay that ignores the end of its input,
    /// the server of the Claude Code that finishes ended without recording an end of its input.
    /// Whether Claude Code's own kill or the end of its job took it was not read.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    [NotInParallel]
    public async Task ASessionGoesFromOneRealClientToTheNextWithItsPageStillLoaded()
    {
        var setup = await SuiteEnvironment.RequireReleaseInstallerAsync();
        var claude = await SuiteEnvironment.RequireClientCommandLineAsync();
        var codex = await SuiteEnvironment.RequireCodexCommandLineAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        await using var install = await SuiteInstall.InstallAsync(setup, "real-clients");

        await Assert.That(install.SetupExitCode).IsEqualTo(0).Because(await install.EvidenceAsync());
        await SeedTheProvisionedChromiumAsync(install.DataRoot);

        // ---- The task runs, as its sign-in trigger runs it.
        var run = await ScheduledTasks.Instance.RunAsync(install.TaskName, StartedByTheSuite);

        await Assert.That(run.Change).IsEqualTo(TaskChange.Started).Because(run.Detail);
        await Assert.That(await WaitForAsync(install.BackgroundRunsAsync)).IsTrue().Because(await install.EvidenceAsync());

        var background = await TheSchedulersBackgroundAsync(install, StartedByTheSuite);

        // The install hook registers BrowserAI within a budget, and on a machine too busy for
        // it the background's own pass does. A background makes one pass, at its start, so once
        // that has ended there is nothing left to wait for.
        _ = await WaitForAsync(async () => await BothClientsStartAsync(install) || await ThePassEndedAsync(install, background));

        await Assert.That(await BothClientsStartAsync(install)).IsTrue()
            .Because($"the install hook or the background's pass registers BrowserAI with both clients. {await RegistrationSaidAsync(install)}");

        using var site = LoopbackSite.Start();
        using var sessions = await ScratchDirectory.CreateAsync("real-clients-session");

        var session = Path.Combine(sessions.Path, "handed-from-client-to-client");
        var marks = Enumerable.Range(0, 4).Select(number => $"LEFT-{number.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}").ToList();

        // ---- 1. A Claude Code that opens the session, finishes its work and ends.
        using (var model = ScriptedModel.Start())
        using (var client = await StartClaudeCodeAsync(claude, install, model, "claude-finishes"))
        {
            var turn = await model.NextTurnAsync(client);

            await Assert.That(turn.Tools).Contains(ScriptedModel.ToolPrefix + SessionToolSurface.Init)
                .Because("the install's registration is what gives this client BrowserAI's tools");

            // Twice, because BrowserAI holds back once an open whose browser is never closed
            // for being idle, which this one asks for so that no countdown can end what the
            // arm reads, however slow the machine is.
            var open = new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "the real clients' session, handed from one to the next",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                [IdleSetting.ParameterName] = IdleSetting.NeverWord,
            };

            await turn.CallAsync(SessionToolSurface.Init, open);
            turn = await model.NextTurnAsync(client);
            await Assert.That(turn.LastToolResult).DoesNotContain(session);
            await turn.CallAsync(SessionToolSurface.Init, open);

            turn = await model.NextTurnAsync(client);
            await Assert.That(turn.LastToolResult).Contains(session);
            await turn.CallAsync("browser_navigate", new JsonObject
            {
                ["session"] = session,
                ["url"] = site.Url(HandedPage),
                ["why"] = "the suite's first client opening the page it hands on",
            });

            turn = await model.NextTurnAsync(client);
            await Assert.That(turn.LastToolResult).Contains(HandedPage);
            await turn.CallAsync("browser_evaluate", ReadAndLeave(session, marks[0]));

            turn = await model.NextTurnAsync(client);
            await Assert.That(turn.LastToolResult).Contains(FoundNothing)
                .Because("a page that has just been loaded holds no client's value, which is what a reload of it would answer too");

            var server = await ServerOfAsync(install, background, client.JobProcessIds());

            // Its model has nothing more to ask, so the client ends, and ends its server first.
            await turn.SayAsync("done");
            await Assert.That(await client.WaitForExitAsync(TestDefaults.RealClientHang)).IsTrue().Because(await client.SaidAsync());
            await TheServerWentAndTheSessionStayedAsync(install, background, server, "a Claude Code that finished its work");
        }

        // ---- 2. A Codex whose own client closes it.
        await using (var client = await StartCodexAsync(codex, install, "codex-closes"))
        {
            var thread = await StartAThreadAsync(client);

            await Assert.That(await EvaluateAsync(client, thread, ReadAndLeave(session, marks[1]))).Contains(Found(marks[0]))
                .Because("the page still holds what the Claude Code that finished left in its memory");

            var server = await ServerOfAsync(install, background, client.JobProcessIds());

            await Assert.That(await client.CloseAndWaitForExitAsync(TestDefaults.RealClientHang)).IsTrue()
                .Because("a Codex app-server ends once its own client has closed it");
            await TheServerWentAndTheSessionStayedAsync(install, background, server, "a Codex that was closed");
        }

        // ---- 3. A Claude Code that is killed while it waits for its model.
        using (var model = ScriptedModel.Start())
        using (var client = await StartClaudeCodeAsync(claude, install, model, "claude-is-killed"))
        {
            var turn = await model.NextTurnAsync(client);
            await turn.CallAsync("browser_evaluate", ReadAndLeave(session, marks[2]));

            var held = await model.NextTurnAsync(client);
            await Assert.That(held.LastToolResult).Contains(Found(marks[1]))
                .Because("the page still holds what the Codex that was closed left in its memory");

            var server = await ServerOfAsync(install, background, client.JobProcessIds());

            ProcessIdentity.Terminate(server.StartedBy, server.StartedByCreated);
            await TheServerWentAndTheSessionStayedAsync(install, background, server, "a Claude Code that was killed in the middle of a turn");
        }

        // ---- 4. A Codex that is killed.
        await using (var client = await StartCodexAsync(codex, install, "codex-is-killed"))
        {
            var thread = await StartAThreadAsync(client);

            await Assert.That(await EvaluateAsync(client, thread, ReadAndLeave(session, marks[3]))).Contains(Found(marks[2]))
                .Because("the page still holds what the Claude Code that was killed left in its memory");

            var server = await ServerOfAsync(install, background, client.JobProcessIds());

            ProcessIdentity.Terminate(server.StartedBy, server.StartedByCreated);
            await TheServerWentAndTheSessionStayedAsync(install, background, server, "a Codex that was killed");
        }

        // ---- The last client, the suite itself, which cleans the session up too.
        await using (var last = await install.StartRelayAsync())
        {
            _ = await last.InitializeAsync(SliceRun.OfferedProtocolVersion);

            await Assert.That(TextOf(await CallOkAsync(last, "browser_evaluate", ReadAndLeave(session, "nothing more")))).Contains(Found(marks[3]))
                .Because("the page still holds what the Codex that was killed left in its memory");

            await Assert.That(site.Requests.Count(request => request.Name is HandedPage)).IsEqualTo(1)
                .Because("the page was loaded once, by the first client");

            _ = await CallOkAsync(last, SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = session,
                ["why"] = "the suite cleaning up its session",
            });
        }

        // The background is the one the task started, from the first client to the last.
        await Assert.That(ProcessIdentity.IsAlive(background.ProcessId, background.CreatedFileTime)).IsTrue();
        await Assert.That((await BackgroundRecord.ReadAsync(install.Record))?.ProcessId).IsEqualTo(background.ProcessId);

        var (stopped, detail) = await BackgroundStop.AskAndWaitAsync(install.Pipe, install.Record, TestDefaults.ProcessHang);

        await Assert.That(stopped).IsEqualTo(BackgroundStopOutcome.Ended).Because(detail);
    }

    /// <summary>Whether both scratch client configurations start the install's own BrowserAI.</summary>
    /// <param name="install">The install.</param>
    /// <returns>Whether they do; no while RegisterAI has either file open or half written.</returns>
    private static async Task<bool> BothClientsStartAsync(SuiteInstall install)
    {
        try
        {
            return await ClaudeEntryInAsync(install.ClaudeConfig) is { } claude
                && await CodexEntryInAsync(install.CodexHome) is { } codex
                && claude.Split('\n')[0] == Normalised(install.App)
                && codex.Split('\n')[0] == Normalised(install.App);
        }
        catch (Exception failure) when (failure is IOException or JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The records a background's pass over the clients' entries ends with, by the numbers
    /// <c>RegistrationLog</c> gives them: nothing had to change or could, or the settings were
    /// not followed, or the pass threw; and after a pass that ran, how each client stands, the
    /// last of them Codex.
    /// </summary>
    private static readonly Regex APassEnded = new(@"BrowserAI\.Registration\[(?:8|10|17|18|19|23|24)\]|BrowserAI\.Registration\[9\] .*: codex=");

    /// <summary>Whether the pass the background makes at its start has ended, whatever came of it.</summary>
    /// <param name="install">The install.</param>
    /// <param name="background">The background.</param>
    /// <returns>Whether it has.</returns>
    private static async Task<bool> ThePassEndedAsync(SuiteInstall install, BackgroundRecordState background) =>
        APassEnded.IsMatch(await BackgroundSaidAsync(install, background));

    /// <summary>What the install hook and the background recorded about the registration, for a failure message.</summary>
    /// <param name="install">The install.</param>
    /// <returns>Their records, the hook's first.</returns>
    private static async Task<string> RegistrationSaidAsync(SuiteInstall install)
    {
        var said = new List<string>();

        foreach (var file in Directory.EnumerateFiles(new LocalAppDataPaths(install.DataRoot).LogDirectory, "browserai-*.log").Order(StringComparer.Ordinal))
        {
            said.AddRange((await ReadSharedAsync(file)).Split('\n').Where(line => line.Contains("BrowserAI.Registration[", StringComparison.Ordinal)).Select(line => line.TrimEnd('\r')));
        }

        return $"{Environment.NewLine}--- what the hook and the background recorded about it ---{Environment.NewLine}{string.Join(Environment.NewLine, said)}";
    }

    /// <summary>What a read answers of a page no client has left a value in.</summary>
    private const string FoundNothing = "found: nothing";

    /// <summary>What a read answers of a page that holds a value.</summary>
    /// <param name="mark">The value.</param>
    /// <returns>The text.</returns>
    private static string Found(string mark) => $"found: {mark}";

    /// <summary>
    /// The arguments of the one call every client makes: read what the page holds, and leave
    /// a value of this client's own.
    /// </summary>
    /// <remarks>
    /// The value that is expected is never in the call, because Playwright's answer quotes
    /// the code it ran.
    /// </remarks>
    /// <param name="session">The session.</param>
    /// <param name="mark">What to leave.</param>
    /// <returns>The arguments.</returns>
    private static JsonObject ReadAndLeave(string session, string mark) => new()
    {
        ["session"] = session,
        ["function"] = $"() => {{ const found = window.leftByAClient ?? 'nothing'; window.leftByAClient = '{mark}'; return 'found: ' + found; }}",
        ["why"] = "the suite's client reading what the one before it left in the page",
    };

    /// <summary>Starts a real Claude Code, headless, with the server entry the install hook wrote.</summary>
    /// <remarks>
    /// <para>
    /// <b>The entry is copied into a file of its own and handed over as the only
    /// configuration</b>, because the arm's working folder is inside the repository, whose
    /// own project servers this client must not start. Its command and its arguments are the
    /// hook's, read out of the scratch configuration it wrote them in. The client gets a home
    /// of its own, seeded as every scratch configuration is, so the one the hook wrote is
    /// left for the uninstall hook to find as it wrote it.
    /// </para>
    /// <para>
    /// <b><c>MCP_TIMEOUT</c> is the suite's hang detector</b>, so a slow start of the server
    /// is waited for and does not leave the client without BrowserAI's tools. Seen 2026-12-26
    /// with a stand-in that answers after 40 s: the client's first request waited for it and
    /// carried its tool, and without the variable it went out after some 30 s with none.
    /// </para>
    /// <para>
    /// <b>The two variables the installer was given are taken out of its environment</b>, as
    /// they are for every other client of the install: the server has to find its data root
    /// from the entry's own arguments, or the arm would pass on what a person's client lacks.
    /// </para>
    /// </remarks>
    /// <param name="claude">The client.</param>
    /// <param name="install">The install.</param>
    /// <param name="model">Its model.</param>
    /// <param name="label">A word for its working folder.</param>
    /// <returns>The run.</returns>
    private static async Task<ClientRun> StartClaudeCodeAsync(string claude, SuiteInstall install, ScriptedModel model, string label)
    {
        var folder = Directory.CreateDirectory(Path.Combine(install.Logs, label)).FullName;
        var hooks = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(install.ClaudeConfig, OnboardedClientConfig.FileName)));
        var entry = hooks?["mcpServers"]?[McpRegistrar.ServerName];

        await Assert.That((string?)entry?["command"]).IsEqualTo(install.App)
            .Because("the client has to start what the install registered, or this arm is about another program");

        var configuration = Path.Combine(folder, "mcp.json");

        await File.WriteAllTextAsync(configuration, new JsonObject
        {
            ["mcpServers"] = new JsonObject { [McpRegistrar.ServerName] = entry!.DeepClone() },
        }.ToJsonString());

        return await ClientRun.StartAsync(claude, folder, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RegistrationTests.ConfigDirectoryVariable] = await OnboardedClientConfig.SeedAsync(Path.Combine(folder, "home")),
            ["ANTHROPIC_BASE_URL"] = model.Address,
            ["ANTHROPIC_API_KEY"] = "stub-key-not-real",
            ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1",
            ["MCP_TIMEOUT"] = TestDefaults.ProcessHang.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture),
        },
        [
            "-p",
            "--mcp-config", configuration,
            "--strict-mcp-config",
            "--model", "sonnet",
            "--tools", string.Empty,
            "--allowedTools", string.Join(',', new[] { SessionToolSurface.Init, "browser_navigate", "browser_evaluate" }.Select(tool => ScriptedModel.ToolPrefix + tool)),
            "--permission-mode", "acceptEdits",
            "--output-format", "stream-json",
            "--verbose",
            "Work in the BrowserAI session.",
        ],
        without: [BrowserAiPaths.AppRootOverride, UpdateConfiguration.FeedVariable]);
    }

    /// <summary>Starts a real Codex app-server over the home the install hook registered BrowserAI in.</summary>
    /// <remarks>
    /// The settings are given on its command line, so the home holds the hook's registration
    /// and nothing the arm wrote. The budget of zero keeps the repository's instruction files
    /// out of the client, whose working folder is inside the repository. The limit on a
    /// server's start is the suite's hang detector and is laid over the entry, whose command
    /// and arguments stay the hook's: without it Codex gives a server 30 s, twice, and then
    /// answers the call with an error, seen 2026-12-26 with a stand-in that answers after 40 s.
    /// </remarks>
    /// <param name="codex">The client.</param>
    /// <param name="install">The install.</param>
    /// <param name="label">A word for its working folder.</param>
    /// <returns>The app-server, which speaks JSON-RPC over its standard streams.</returns>
    private static async Task<RawStdioClient> StartCodexAsync(string codex, SuiteInstall install, string label)
    {
        var environment = ClientEnvironment();

        foreach (var inherited in ClientRun.ParentClientVariables)
        {
            _ = environment.Remove(inherited);
        }

        environment[RegistrationTests.CodexHomeVariable] = install.CodexHome;

        return await RawStdioClient.StartAsync(
            codex,
            [
                "-c", "approval_policy=\"never\"",
                "-c", "sandbox_mode=\"read-only\"",
                "-c", "project_doc_max_bytes=0",
                "-c", $"mcp_servers.{McpRegistrar.ServerName}.startup_timeout_sec={TestDefaults.ProcessHang.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)}",
                "app-server", "--listen", "stdio://",
            ],
            Directory.CreateDirectory(Path.Combine(install.Logs, label)).FullName,
            environment);
    }

    /// <summary>Greets an app-server and starts a thread in it.</summary>
    /// <param name="codex">The app-server.</param>
    /// <returns>The thread's id.</returns>
    private static async Task<string> StartAThreadAsync(RawStdioClient codex)
    {
        _ = await codex.RoundTripAsync("initialize", new JsonObject
        {
            ["clientInfo"] = new JsonObject { ["name"] = "browserai-suite", ["title"] = "suite", ["version"] = "1" },
        });
        await codex.NotifyAsync("initialized");

        var started = await codex.RoundTripAsync("thread/start", new JsonObject());

        return (string?)started["thread"]?["id"]
            ?? throw new InvalidOperationException($"Codex started a thread and named none: {started.ToJsonString()}");
    }

    /// <summary>Has a Codex thread call <c>browser_evaluate</c>, and requires an answer that is not an error.</summary>
    /// <param name="codex">The app-server.</param>
    /// <param name="thread">The thread.</param>
    /// <param name="arguments">The call's arguments.</param>
    /// <returns>The answer's text.</returns>
    private static async Task<string> EvaluateAsync(RawStdioClient codex, string thread, JsonObject arguments)
    {
        var result = await codex.RoundTripAsync("mcpServer/tool/call", new JsonObject
        {
            ["threadId"] = thread,
            ["server"] = McpRegistrar.ServerName,
            ["tool"] = "browser_evaluate",
            ["arguments"] = arguments,
        });

        return (bool?)result["isError"] is true
            ? throw new InvalidOperationException($"Codex's call was refused: {TextOf(result)}{Environment.NewLine}{codex.StandardErrorSoFar()}")
            : TextOf(result);
    }

    /// <summary>The server a client started, by what tells it from a later process with its pid.</summary>
    /// <param name="ProcessId">Its pid.</param>
    /// <param name="Created">Its creation time.</param>
    /// <param name="StartedBy">The pid of the client's program that started it.</param>
    /// <param name="StartedByCreated">That program's creation time.</param>
    private sealed record ClientsServer(int ProcessId, long Created, int StartedBy, long StartedByCreated);

    /// <summary>
    /// The one BrowserAI a client runs: the install's executable by its full path, started by
    /// that client, and connected to the background the task started.
    /// </summary>
    /// <remarks>
    /// The program that started the server is read from the server and is not taken to be the
    /// one the arm started: a command line that is a launcher, as Codex's can be, starts the
    /// client proper as a child, and it is the client proper that ends its server and that a
    /// kill has to reach.
    /// </remarks>
    /// <param name="install">The install.</param>
    /// <param name="background">The background.</param>
    /// <param name="job">The processes in the client's job.</param>
    /// <returns>The server.</returns>
    private static async Task<ClientsServer> ServerOfAsync(SuiteInstall install, BackgroundRecordState background, IReadOnlyList<int> job)
    {
        var servers = job
            .Where(pid => ProcessCommandLine.ImagePathOf(pid) is { } image && Normalised(image) == Normalised(install.App))
            .ToList();

        await Assert.That(servers.Count).IsEqualTo(1)
            .Because($"the client runs one BrowserAI, the install's, among its processes {string.Join(", ", job.Select(pid => $"{pid} {ProcessCommandLine.ImagePathOf(pid)}"))}");

        var startedBy = ParentProcess.IdOf(servers[0]);

        await Assert.That(job).Contains(startedBy)
            .Because($"a program of the client's started it, and pid {startedBy}, which did, is none of the client's processes");

        var server = new ClientsServer(servers[0], ProcessIdentity.CreationTimeOf(servers[0]), startedBy, ProcessIdentity.CreationTimeOf(startedBy));

        await Assert.That(await BackgroundSaidAsync(install, background)).Contains($"Relay {server.ProcessId.ToString(CultureInfo.InvariantCulture)}-")
            .Because("the calls the client made went through this server to the background the task started");

        return server;
    }

    /// <summary>
    /// Holds that a client's server is gone, that the background has judged its going, and
    /// that it kept the session; and says how the server ended.
    /// </summary>
    /// <param name="install">The install.</param>
    /// <param name="background">The background.</param>
    /// <param name="server">The server.</param>
    /// <param name="client">The client, in words.</param>
    /// <returns>The assertion task.</returns>
    private static async Task TheServerWentAndTheSessionStayedAsync(SuiteInstall install, BackgroundRecordState background, ClientsServer server, string client)
    {
        await Assert.That(await ProcessIdentity.WaitUntilGoneAsync(server.ProcessId, server.Created, TestDefaults.ProcessHang)).IsTrue()
            .Because($"the BrowserAI of {client}, pid {server.ProcessId}, goes with its client");

        var went = new Regex($@"Relay {server.ProcessId.ToString(CultureInfo.InvariantCulture)}-\d+ disconnected; .*$", RegexOptions.Multiline);

        await Assert.That(await WaitForAsync(async () => went.IsMatch(await BackgroundSaidAsync(install, background)))).IsTrue()
            .Because($"the background records the going of every client. {await install.EvidenceAsync()}");
        await Assert.That(went.Match(await BackgroundSaidAsync(install, background)).Value).Contains("0 relay(s) and 1 session(s) are left")
            .Because($"the session of {client} is kept with its browser up (S a)");

        var said = await ProcessLogRecords.InAsync(new LocalAppDataPaths(install.DataRoot).LogDirectory, server.ProcessId, server.Created);

        await (TestContext.Current?.OutputWriter.WriteLineAsync($"The BrowserAI of {client} said last: {said.TrimEnd().Split('\n')[^1].TrimEnd()}") ?? Task.CompletedTask);
    }

    /// <summary>What the background the task started has recorded in its data root's log so far.</summary>
    /// <param name="install">The install.</param>
    /// <param name="background">The background.</param>
    /// <returns>Its records.</returns>
    private static Task<string> BackgroundSaidAsync(SuiteInstall install, BackgroundRecordState background) =>
        ProcessLogRecords.InAsync(new LocalAppDataPaths(install.DataRoot).LogDirectory, background.ProcessId, background.CreatedFileTime);
}
