// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Background;
using BrowserAI.Registration;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// An installed BrowserAI between the real clients: the background the Task Scheduler starts, the
/// registration the install hook wrote, and a real Claude Code and a real Codex that each end the
/// server they started in their own way.
/// </summary>
/// <remarks>
/// Nothing of the person's is read or written. Codex runs over the scratch home the installer was
/// given and Claude Code over one of its own, Claude Code's model is the test itself
/// (<see cref="ScriptedModel"/>), and Codex is asked for tool calls through its app-server, which
/// needs no model.
/// </remarks>
internal sealed partial class RealInstallerTests
{
    /// <summary>The page the clients hand to each other.</summary>
    private const string HandedPage = "handed-on";

    /// <summary>
    /// One session goes from client to client with its page still loaded: a Claude Code that finishes, a
    /// Codex that is closed, a Claude Code that is killed in the middle of a turn, a Codex that is
    /// killed, and a last client that finds what the fourth one left.
    /// </summary>
    /// <remarks>
    /// Each client leaves a value in the page's own memory, and the next one reads it. A browser that
    /// was opened again, or a page that was loaded again, has none, whatever its address and its text
    /// say. The server of each client has to be gone while the client's job is still open, so that the
    /// test's own cleaning up is never what ended it. How each server said it ended goes to the output.
    /// </remarks>
    [Test]
    [Property("Ring", "Installed")]
    public async Task ASessionGoesFromOneRealClientToTheNextWithItsPageStillLoaded()
    {
        var setup = await SuiteEnvironment.RequireReleaseInstallerAsync();
        var claude = await SuiteEnvironment.RequireClientCommandLineAsync();
        var codex = await SuiteEnvironment.RequireCodexCommandLineAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        await using var install = await SuiteInstall.InstallAsync(setup, "real-clients");

        await Assert.That(install.SetupExitCode).IsEqualTo(0).Because(await install.EvidenceAsync());
        await SeedTheProvisionedChromiumAsync(install.DataRoot);

        // The task runs, as its sign-in trigger runs it.
        var run = await PatientScheduler.Real.RunAsync(install.TaskName, StartedByTheSuite);

        await Assert.That(run.Change).IsEqualTo(TaskChange.Started).Because(run.Detail);
        await Assert.That(await WaitForAsync(install.BackgroundRunsAsync, TestDefaults.ProcessHang)).IsTrue().Because($"{run.Detail} {await install.EvidenceAsync()}");

        var background = await TheSchedulersBackgroundAsync(install, StartedByTheSuite);

        // The install hook registers BrowserAI within a budget, and on a machine too busy for it the
        // background does.
        background = await BothClientsGetTheirEntryAsync(install.Place, background);

        using var site = LoopbackSite.Start();
        using var sessions = await ScratchDirectory.CreateAsync("real-clients-session");

        var session = Path.Combine(sessions.Path, "handed-from-client-to-client");
        var marks = Enumerable.Range(0, 4).Select(number => $"LEFT-{number.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}").ToList();

        // 1. A Claude Code that opens the session, finishes its work and ends.
        using (var model = ScriptedModel.Start())
        using (var client = await StartClaudeCodeAsync(claude, install, model, "claude-finishes"))
        {
            var turn = await model.NextTurnAsync(client);

            await Assert.That(turn.Tools).Contains(ScriptedModel.ToolPrefix + SessionToolSurface.Init)
                .Because("the install's registration is what gives this client BrowserAI's tools");

            // Twice, because BrowserAI holds back once an open whose browser is never closed for being idle.
            // This one asks for that, so that no countdown ends what the test reads on a slow machine.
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
            turn = await TurnWithTheResultAsync(model, client);
            await Assert.That(turn.LastToolResult).DoesNotContain(session);
            await turn.CallAsync(SessionToolSurface.Init, open);

            turn = await TurnWithTheResultAsync(model, client);
            await Assert.That(turn.LastToolResult).Contains(session);
            await turn.CallAsync("browser_navigate", new JsonObject
            {
                ["session"] = session,
                ["url"] = site.Url(HandedPage),
                ["why"] = "the suite's first client opening the page it hands on",
            });

            turn = await TurnWithTheResultAsync(model, client);
            await Assert.That(turn.LastToolResult).Contains(HandedPage);
            await turn.CallAsync("browser_evaluate", ReadAndLeave(session, marks[0]));

            turn = await TurnWithTheResultAsync(model, client);
            await Assert.That(turn.LastToolResult).Contains(FoundNothing)
                .Because("a page that has just been loaded holds no client's value, which is what a reload of it would answer too");

            var server = await ServerOfAsync(install, background, client.JobProcessIds());

            // The model asks for nothing more, so the client ends, and ends its server first.
            await turn.SayAsync("done");
            await Assert.That(await client.WaitForExitAsync(TestDefaults.RealClientHang)).IsTrue().Because(await client.SaidAsync());
            await TheServerWentAndTheSessionStayedAsync(install, background, server, "a Claude Code that finished its work");
        }

        // 2. A Codex whose own client closes it.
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

        // 3. A Claude Code that is killed while it waits for its model.
        using (var model = ScriptedModel.Start())
        using (var client = await StartClaudeCodeAsync(claude, install, model, "claude-is-killed"))
        {
            var turn = await model.NextTurnAsync(client);
            await turn.CallAsync("browser_evaluate", ReadAndLeave(session, marks[2]));

            var held = await TurnWithTheResultAsync(model, client);
            await Assert.That(held.LastToolResult).Contains(Found(marks[1]))
                .Because("the page still holds what the Codex that was closed left in its memory");

            var server = await ServerOfAsync(install, background, client.JobProcessIds());

            ProcessIdentity.Terminate(server.StartedBy, server.StartedByCreated);
            await TheServerWentAndTheSessionStayedAsync(install, background, server, "a Claude Code that was killed in the middle of a turn");
        }

        // 4. A Codex that is killed.
        await using (var client = await StartCodexAsync(codex, install, "codex-is-killed"))
        {
            var thread = await StartAThreadAsync(client);

            await Assert.That(await EvaluateAsync(client, thread, ReadAndLeave(session, marks[3]))).Contains(Found(marks[2]))
                .Because("the page still holds what the Claude Code that was killed left in its memory");

            var server = await ServerOfAsync(install, background, client.JobProcessIds());

            ProcessIdentity.Terminate(server.StartedBy, server.StartedByCreated);
            await TheServerWentAndTheSessionStayedAsync(install, background, server, "a Codex that was killed");
        }

        // The last client is the suite itself, which cleans the session up too.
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

    /// <summary>
    /// Starts an install's background as its sign-in trigger does, holds that it registers BrowserAI with every
    /// app, and stops it through its pipe.
    /// </summary>
    private static async Task TheNextStartRegistersAsync(InstalledPlace place)
    {
        var background = await StartThroughTheTaskAsync(place);

        background = await BothClientsGetTheirEntryAsync(place, background);
        await EveryAppIsAsAskedAfterThePassAsync(place, background);

        var (stopped, detail) = await BackgroundStop.AskAndWaitAsync(place.Pipe, place.Record, TestDefaults.ProcessHang);

        await Assert.That(stopped).IsEqualTo(BackgroundStopOutcome.Ended).Because(detail);
    }

    /// <summary>
    /// Starts an install's background as its sign-in trigger does, waits until it has written its record, and
    /// gives that.
    /// </summary>
    private static async Task<BackgroundRecordState> StartThroughTheTaskAsync(InstalledPlace place)
    {
        var run = await PatientScheduler.Real.RunAsync(place.TaskName, StartedByTheSuite);

        await Assert.That(run.Change).IsEqualTo(TaskChange.Started).Because(run.Detail);
        await Assert.That(await WaitForAsync(async () => await BackgroundRecord.ReadAsync(place.Record) is { Ended: null }, TestDefaults.ProcessHang)).IsTrue()
            .Because($"the task that the install hook registered starts the background. {run.Detail} {await RegistrationSaidAsync(place)}");

        return await BackgroundRecord.ReadAsync(place.Record)
            ?? throw new InvalidOperationException($"The record {place.Record} was there a moment ago and is not any more.");
    }

    /// <summary>
    /// Holds that both clients start the install's BrowserAI, by the install hook or by a pass that the background makes
    /// at its start. When the hook left it to the background, that goes to the output.
    /// </summary>
    /// <returns>The background that runs now.</returns>
    private static async Task<BackgroundRecordState> BothClientsGetTheirEntryAsync(InstalledPlace place, BackgroundRecordState background)
    {
        var began = Stopwatch.GetTimestamp();
        var byTheHook = await BothClientsStartAsync(place);

        background = await UntilAPassHadTimeAsync(place, background, () => BothClientsStartAsync(place));

        await Assert.That(await BothClientsStartAsync(place)).IsTrue()
            .Because($"the install hook or the background's pass registers BrowserAI with both clients. {place.HowTheHookEnded}. {await RegistrationSaidAsync(place)}");

        if (!byTheHook)
        {
            await SayAsync($"The install hook left a client without its entry, and the background had both done {Stopwatch.GetElapsedTime(began).TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s after the test asked. {place.HowTheHookEnded}. {await RegistrationSaidAsync(place)}");
        }

        return background;
    }

    /// <summary>
    /// Holds that the pass the background makes at its start left every app as it was asked for: RegisterAI found
    /// nothing to change in any, or the pass wrote a record that says so of each.
    /// </summary>
    private static async Task EveryAppIsAsAskedAfterThePassAsync(InstalledPlace place, BackgroundRecordState background)
    {
        background = await UntilAPassHadTimeAsync(place, background);

        await Assert.That(await ThePassEndedAsync(place, background)).IsTrue()
            .Because($"the background makes one pass over the apps at its start. {await RegistrationSaidAsync(place)}");

        if ((await BackgroundSaidAsync(place, background)).Contains(NothingToChange, StringComparison.Ordinal))
        {
            return;
        }

        var written = await File.ReadAllTextAsync(RegistrationRecord.PathFor(place.DataRoot));
        using var record = JsonDocument.Parse(written);

        await Assert.That(record.RootElement.GetProperty("intent").GetString()).IsEqualTo(nameof(RegistrationIntent.Start)).Because(await RegistrationSaidAsync(place));
        await Assert.That(record.RootElement.GetProperty("isWhatWasAskedFor").GetBoolean()).IsTrue().Because(written);
    }

    /// <summary>
    /// Waits for the one pass that a background makes at its start, and starts the background again as long as RegisterAI
    /// ran out of time in it: BrowserAI registers what is missing at its next start. A pass that failed for any other
    /// reason is the last one.
    /// </summary>
    /// <param name="place">The install.</param>
    /// <param name="background">The background whose pass it is.</param>
    /// <param name="enough">What ends the wait before the pass has ended, or <see langword="null"/> for nothing.</param>
    /// <returns>The background that runs now.</returns>
    private static async Task<BackgroundRecordState> UntilAPassHadTimeAsync(InstalledPlace place, BackgroundRecordState background, Func<Task<bool>>? enough = null)
    {
        var began = Stopwatch.GetTimestamp();

        while (true)
        {
            var current = background;

            _ = await WaitForAsync(async () => (enough is not null && await enough()) || await ThePassEndedAsync(place, current), TestDefaults.ProcessHang);

            // A pass that had nothing to change writes no record, and the one that is there can be of the pass before it.
            if ((enough is not null && await enough())
                || !await ThePassEndedAsync(place, background)
                || (await BackgroundSaidAsync(place, background)).Contains(NothingToChange, StringComparison.Ordinal)
                || await WhatThePassHadNoTimeForAsync(place) is not { } late
                || Stopwatch.GetElapsedTime(began) > TestDefaults.ProcessHang)
            {
                return background;
            }

            Patience.AskedAgain("the AI apps' entries, at another start of the background", "RegisterAI's own time");
            await SayAsync($"RegisterAI ran out of time in the pass of background {background.ProcessId.ToString(CultureInfo.InvariantCulture)}, so the background starts again: {late}");

            background = await StartAgainAsync(place);
        }
    }

    /// <summary>
    /// What the record of a background's pass says that RegisterAI had no time for, or <see langword="null"/> when it says
    /// that of no app, or when the record that is there is the install hook's.
    /// </summary>
    private static async Task<string?> WhatThePassHadNoTimeForAsync(InstalledPlace place)
    {
        var path = RegistrationRecord.PathFor(place.DataRoot);

        if (!File.Exists(path) || JsonNode.Parse(await ReadOnceOthersLetGoAsync(path)) is not { } record || (string?)record["intent"] != nameof(RegistrationIntent.Start))
        {
            return null;
        }

        var said = (record["clients"]?.AsArray() ?? [])
            .Select(client => (string?)client?["error"])
            .Prepend((string?)record["problem"])
            .Where(sentence => sentence is not null && RanOutOfTime.Any(words => sentence.Contains(words, StringComparison.Ordinal)))
            .ToList();

        return said.Count is 0 ? null : string.Join(" ", said);
    }

    /// <summary>Stops an install's background through its pipe and starts it again through its task.</summary>
    private static async Task<BackgroundRecordState> StartAgainAsync(InstalledPlace place)
    {
        var (stopped, detail) = await BackgroundStop.AskAndWaitAsync(place.Pipe, place.Record, TestDefaults.ProcessHang);

        await Assert.That(stopped).IsEqualTo(BackgroundStopOutcome.Ended).Because(detail);
        await TheSchedulerSawTheRunEndAsync(place);

        return await StartThroughTheTaskAsync(place);
    }

    /// <summary>Waits until the scheduler has seen the last run of the task end. It ignores a start for as long as it has not.</summary>
    private static async Task TheSchedulerSawTheRunEndAsync(InstalledPlace place) =>
        await Assert.That(await WaitForAsync(async () => await StoredTasks.LastRunOfAsync(place.TaskName) is { Result: 0 }, TestDefaults.ProcessHang)).IsTrue()
            .Because($"the background ended, and the scheduler's last result of '{place.TaskName}' becomes 0. It is {(await StoredTasks.LastRunOfAsync(place.TaskName))?.Result.ToString(CultureInfo.InvariantCulture) ?? "<no such task>"}.");

    /// <summary>What the background logs when every app has the entry that BrowserAI asks for.</summary>
    private const string NothingToChange = "RegisterAI had nothing to change in any AI app (Start)";

    /// <summary>
    /// Whether both scratch client configurations start the install's own BrowserAI over its own data root. No
    /// while RegisterAI has either file open or half written.
    /// </summary>
    private static async Task<bool> BothClientsStartAsync(InstalledPlace place)
    {
        try
        {
            return await ClaudeEntryInAsync(place.Homes.ClaudeConfig) == place.RelayCommand
                && await CodexEntryInAsync(place.Homes.CodexHome) == place.RelayCommand;
        }
        catch (Exception failure) when (failure is IOException or JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The lines that end a background's pass over the clients' entries: nothing had to change or could,
    /// the settings were not followed, the pass threw, or its record was written or could not be.
    /// </summary>
    private static readonly Regex APassEnded = new(@"BrowserAI\.Registration\[(?:8|9|10|17|18|19|37)\]");

    /// <summary>Whether the pass the background makes at its start has ended, whatever came of it.</summary>
    private static async Task<bool> ThePassEndedAsync(InstalledPlace place, BackgroundRecordState background) =>
        APassEnded.IsMatch(await BackgroundSaidAsync(place, background));

    /// <summary>What the install hook and the background recorded about the registration, for a failure message.</summary>
    private static async Task<string> RegistrationSaidAsync(InstalledPlace place)
    {
        var said = new List<string>();

        foreach (var file in Directory.EnumerateFiles(place.LogDirectory, "browserai-*.log").Order(StringComparer.Ordinal))
        {
            said.AddRange((await TestFiles.ReadSharedAsync(file)).Split('\n').Where(line => line.Contains("BrowserAI.Registration[", StringComparison.Ordinal)).Select(line => line.TrimEnd('\r')));
        }

        return $"{Environment.NewLine}--- what the hook and the background recorded about it ---{Environment.NewLine}{string.Join(Environment.NewLine, said)}";
    }

    /// <summary>What a read answers of a page no client has left a value in.</summary>
    private const string FoundNothing = "found: nothing";

    /// <summary>What a read answers of a page that holds a value.</summary>
    private static string Found(string mark) => $"found: {mark}";

    /// <summary>
    /// The arguments of the one call every client makes: read what the page holds, and leave a value of
    /// this client's own.
    /// </summary>
    /// <remarks>
    /// The value that is expected is never in the call, because Playwright's answer quotes the code it
    /// ran.
    /// </remarks>
    private static JsonObject ReadAndLeave(string session, string mark) => new()
    {
        ["session"] = session,
        ["function"] = $"() => {{ const found = window.leftByAClient ?? 'nothing'; window.leftByAClient = '{mark}'; return 'found: ' + found; }}",
        ["why"] = "the suite's client reading what the one before it left in the page",
    };

    /// <summary>Starts a real Claude Code, headless, with the server entry the install hook wrote.</summary>
    /// <remarks>
    /// <para>
    /// The entry is copied into a file and handed over as the only configuration, because the working
    /// folder is inside the repository, whose own project servers this client must not start. The client
    /// gets a home of its own, so that the uninstall hook finds the other one as the install hook wrote
    /// it. The installer's variables are taken out of its environment: the server has to find its data
    /// root from the entry's own arguments, as at a person's client.
    /// </para>
    /// <para>
    /// <c>MCP_TIMEOUT</c> is the suite's hang detector. Without it the client sends its first request
    /// after some 30 s, with none of BrowserAI's tools, when the server is slow to start.
    /// </para>
    /// <para>
    /// The tool that waits for a result is allowed too, because a slow call answers that it is still running.
    /// </para>
    /// </remarks>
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

        var homes = await ScratchHomes.CreateAsync(Path.Combine(folder, "homes"));

        return await ClientRun.StartAsync(claude, folder, new Dictionary<string, string>(homes.Environment, StringComparer.OrdinalIgnoreCase)
        {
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
            "--allowedTools", string.Join(',', new[] { SessionToolSurface.Init, SessionToolSurface.WaitForResult, "browser_navigate", "browser_evaluate" }.Select(tool => ScriptedModel.ToolPrefix + tool)),
            "--permission-mode", "acceptEdits",
            "--output-format", "stream-json",
            "--verbose",
            "Work in the BrowserAI session.",
        ],
        without: [BrowserAiPaths.AppRootOverride, UpdateConfiguration.FeedVariable, AppHomes.InstallerVariable]);
    }

    /// <summary>
    /// The client's next turn that holds the result of its last call. While BrowserAI says that the call is still running,
    /// the client fetches its result, as that answer asks a model to do: the first page of a cold browser can take longer
    /// than one answer may.
    /// </summary>
    private static async Task<ScriptedModel.Turn> TurnWithTheResultAsync(ScriptedModel model, ClientRun client)
    {
        var began = Stopwatch.GetTimestamp();

        while (true)
        {
            var turn = await model.NextTurnAsync(client);

            if (StillRunningUnder(turn.LastToolResult) is not { } call || Stopwatch.GetElapsedTime(began) > TestDefaults.RealClientHang)
            {
                return turn;
            }

            Patience.AskedAgain("the result of a real client's call", "the time of one answer");
            await SayAsync($"Claude Code's call ran past one answer, so its result is fetched: {turn.LastToolResult}");
            await turn.CallAsync(SessionToolSurface.WaitForResult, new JsonObject { [SessionToolSurface.CallParameter] = call });
        }
    }

    /// <summary>The value to fetch a result with, or <see langword="null"/> for a text that is a result.</summary>
    private static string? StillRunningUnder(string text) => StillRunning.Under(new JsonObject
    {
        ["result"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) },
    });

    /// <summary>Starts a real Codex app-server over the home the install hook registered BrowserAI in.</summary>
    /// <remarks>
    /// The settings are given on its command line, so the home holds the hook's registration and nothing
    /// of the test. The budget of zero keeps the repository's instruction files out of the client.
    /// Without a limit of the suite's on a server's start, Codex gives it 30 s, twice, and then answers
    /// the call with an error.
    /// </remarks>
    private static async Task<RawStdioClient> StartCodexAsync(string codex, SuiteInstall install, string label)
    {
        var environment = ClientEnvironment();

        foreach (var inherited in ClientRun.ParentClientVariables)
        {
            _ = environment.Remove(inherited);
        }

        _ = install.Homes.In(environment);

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

    /// <summary>Greets an app-server, starts a thread in it and gives the thread's id.</summary>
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

    /// <summary>
    /// Has a Codex thread call <c>browser_evaluate</c>, fetches its result while BrowserAI says that the call is still
    /// running, and requires an answer that is not an error.
    /// </summary>
    private static async Task<string> EvaluateAsync(RawStdioClient codex, string thread, JsonObject arguments)
    {
        var began = Stopwatch.GetTimestamp();
        var result = await CallThroughCodexAsync(codex, thread, "browser_evaluate", arguments);

        while (StillRunningUnder(TextOf(result)) is { } call && Stopwatch.GetElapsedTime(began) <= TestDefaults.RealClientHang)
        {
            Patience.AskedAgain("the result of a real client's call", "the time of one answer");
            await SayAsync($"Codex's call ran past one answer, so its result is fetched: {TextOf(result)}");
            result = await CallThroughCodexAsync(codex, thread, SessionToolSurface.WaitForResult, new JsonObject { [SessionToolSurface.CallParameter] = call });
        }

        return (bool?)result["isError"] is true
            ? throw new InvalidOperationException($"Codex's call was refused: {TextOf(result)}{Environment.NewLine}{codex.StandardErrorSoFar()}")
            : TextOf(result);
    }

    private static Task<JsonObject> CallThroughCodexAsync(RawStdioClient codex, string thread, string tool, JsonObject arguments) =>
        codex.RoundTripAsync("mcpServer/tool/call", new JsonObject
        {
            ["threadId"] = thread,
            ["server"] = McpRegistrar.ServerName,
            ["tool"] = tool,
            ["arguments"] = arguments,
        });

    /// <summary>The server a client started and the client's program that started it, each by pid and creation time.</summary>
    private sealed record ClientsServer(int ProcessId, long Created, int StartedBy, long StartedByCreated);

    /// <summary>
    /// The one BrowserAI a client runs: the install's executable by its full path, started by that
    /// client, and connected to the background the task started.
    /// </summary>
    /// <remarks>
    /// The program that started the server is read from the server. A command line can be a launcher, as
    /// Codex's can, which starts the client proper as a child, and a kill has to reach the client proper.
    /// </remarks>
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

        await Assert.That(await BackgroundSaidAsync(install.Place, background)).Contains($"Relay {server.ProcessId.ToString(CultureInfo.InvariantCulture)}-")
            .Because("the calls the client made went through this server to the background the task started");

        return server;
    }

    /// <summary>
    /// Holds that a client's server is gone, that the background has judged its going, and that it kept
    /// the session; and says how the server ended.
    /// </summary>
    private static async Task TheServerWentAndTheSessionStayedAsync(SuiteInstall install, BackgroundRecordState background, ClientsServer server, string client)
    {
        await Assert.That(await ProcessIdentity.WaitUntilGoneAsync(server.ProcessId, server.Created, TestDefaults.ProcessHang)).IsTrue()
            .Because($"the BrowserAI of {client}, pid {server.ProcessId}, goes with its client");

        var went = new Regex($@"Relay {server.ProcessId.ToString(CultureInfo.InvariantCulture)}-\d+ disconnected; .*$", RegexOptions.Multiline);

        await Assert.That(await WaitForAsync(async () => went.IsMatch(await BackgroundSaidAsync(install.Place, background)), TestDefaults.ProcessHang)).IsTrue()
            .Because($"the background records the going of every client. {await install.EvidenceAsync()}");
        await Assert.That(went.Match(await BackgroundSaidAsync(install.Place, background)).Value).Contains("0 relay(s) and 1 session(s) are left")
            .Because($"the session of {client} is kept with its browser up");

        var said = await ProcessLogRecords.InAsync(install.Place.LogDirectory, server.ProcessId, server.Created);

        await SayAsync($"The BrowserAI of {client} said last: {said.TrimEnd().Split('\n')[^1].TrimEnd()}");
    }

    /// <summary>What the background the task started has recorded in its data root's log so far.</summary>
    private static Task<string> BackgroundSaidAsync(InstalledPlace place, BackgroundRecordState background) =>
        ProcessLogRecords.InAsync(place.LogDirectory, background.ProcessId, background.CreatedFileTime);
}
