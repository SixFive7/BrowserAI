// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Page.Start;
using BrowserAI.Protocol;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// What a client hands its server in the environment, a messaging socket and its secret token among it,
/// never reaches a log, a report, a child or the background.
/// </summary>
/// <remarks>
/// <para>
/// Claude Code hands every server a messaging pipe and its token in the environment, so a server that
/// writes its environment anywhere writes the token there. These tests plant the variables in this
/// process and read back every place where a BrowserAI process writes what it is.
/// </para>
/// <para>
/// The class runs beside nothing, with a keyless <c>[NotInParallel]</c>: the variables are
/// process-wide, and every child another test started meanwhile would inherit them.
/// </para>
/// </remarks>
[NotInParallel]
internal sealed class InheritedEnvironmentTests
{
    /// <summary>The names a client's messaging socket and its token travel under.</summary>
    private static readonly string[] Names =
    [
        "CLAUDE_CODE_MESSAGING_SOCKET",
        "CLAUDE_CODE_MESSAGING_TOKEN",
        "CLAUDE_CODE_MESSAGING_SOCKET_TOKEN",
    ];

    /// <summary>
    /// The status report a person attaches when BrowserAI is not working carries nothing of the
    /// environment.
    /// </summary>
    [Test]
    public async Task TheStatusReportCarriesNothingOfTheEnvironment()
    {
        var token = NewToken();

        using var output = await ScratchDirectory.CreateAsync("environment-report");
        using var planted = Plant(token);

        var state = await AppState.ReadAsync(new FakeRegisterAi(), output.Path);
        var text = await File.ReadAllTextAsync(await StatusReport.WriteAsync(state, Path.Combine(output.Path, "report.json")));

        await Assert.That(text).Contains("\"schemaVersion\"").Because("the report was not written at all");
        await AssertCarriesNoneOfItAsync(text, token, "the status report");

        // The positive control: a search that could find nothing would fail here.
        var control = await File.ReadAllTextAsync(await StatusReport.WriteAsync(state with { DataRoot = Path.Combine(output.Path, token) }, Path.Combine(output.Path, "control.json")));

        await Assert.That(control).Contains(token);
    }

    /// <summary>
    /// The startup record every mode writes first and the background's own carry nothing of the
    /// environment.
    /// </summary>
    [Test]
    public async Task TheStartupRecordsCarryNothingOfTheEnvironment()
    {
        var token = NewToken();

        using var data = await ScratchDirectory.CreateAsync("environment-log");
        using var controlData = await ScratchDirectory.CreateAsync("environment-log-control");
        using var planted = Plant(token);

        string? written;

        // Exactly what the program hands the startup record.
        var image = Environment.ProcessPath ?? "<unknown>";
        var workingDirectory = Environment.CurrentDirectory;
        var sqlite = Sqlite.Version;
        var sqliteBuild = Sqlite.BuildReport;
        var priority = ProcessPriority.Report;
        var pipe = PublishedBackground.NewPipeName();
        var record = Path.Combine(data.Path, "background", "record.json");

        using (var log = ProcessLog.Create(new LocalAppDataPaths(data.Path), LogLevel.Information))
        {
            var startup = log.Factory.CreateLogger("BrowserAI.Startup");
            var background = log.Factory.CreateLogger("BrowserAI.Background");

            StartupLog.Started(startup, BuildVersion.Current, Environment.ProcessId, image, workingDirectory, sqlite, sqliteBuild, priority);
            var how = Program.HowStarted(PersonStart.StartedByPerson);

            BackgroundLog.Started(background, pipe, how, record);

            written = log.CurrentFile;
        }

        var text = await ReadSharedAsync(written!);

        await Assert.That(text).Contains($"BrowserAI {BuildVersion.Current} started.").Because("the startup record was not written at all");
        await Assert.That(text).Contains("BrowserAI's background serves");
        await Assert.That(text).Contains("; it was started by a person's start, and its record is ");
        await AssertCarriesNoneOfItAsync(text, token, "the process log");

        // The positive control.
        string? control;

        var carrying = Path.Combine(controlData.Path, token);

        using (var log = ProcessLog.Create(new LocalAppDataPaths(controlData.Path), LogLevel.Information))
        {
            var startup = log.Factory.CreateLogger("BrowserAI.Startup");

            StartupLog.AppRootOverridden(startup, Names[0], carrying);
            control = log.CurrentFile;
        }

        await Assert.That(await ReadSharedAsync(control!)).Contains(token);
    }

    /// <summary>
    /// A session's child is started with none of the client's messaging variables, while an allowed
    /// variable planted the same way reaches it, and nothing the session host logged carries the token.
    /// </summary>
    /// <remarks>
    /// The child's block is an allowlist (<see cref="ChildEnvironment"/>). <c>NODE_EXTRA_CA_CERTS</c> is
    /// the positive control: an allowed name that nothing in this process reads.
    /// </remarks>
    [Test]
    public async Task AChildIsStartedWithNoneOfTheMessagingVariables()
    {
        var token = NewToken();
        const string Allowed = "NODE_EXTRA_CA_CERTS";

        using var planted = Plant(token, (Allowed, @"C:\Users\someone\certificates-" + token + ".pem"));

        var block = ChildEnvironment.Build();

        await Assert.That(string.Join(" | ", block.Where(variable => variable.Value.Contains(token, StringComparison.Ordinal)).Select(variable => variable.Key)))
            .IsEqualTo(Allowed)
            .Because("the child's block carries the token under another name, or the planted control did not reach it");

        foreach (var name in Names)
        {
            await Assert.That(block.ContainsKey(name)).IsFalse().Because($"a child is handed {name}");
        }

        // The session the host opens hands its child the same block.
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var connection = await rig.ConnectAsync("claude-code");
        var directory = Path.Combine(sessions.Root, "inherited-environment");
        var opened = await connection.CallAsync(SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session opened while the client's messaging variables are set",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = SessionTimes.HiddenIdleMinutes,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(opened));

        var launch = sessions.Launches.Single();

        await Assert.That(launch.Environment.Keys.Intersect(Names, StringComparer.OrdinalIgnoreCase)).IsEmpty();
        await Assert.That(launch.Environment.TryGetValue(Allowed, out var allowed) && allowed.Contains(token, StringComparison.Ordinal)).IsTrue();
        await Assert.That(rig.Logs.Records.Where(record => (record.Message + record.Exception).Contains(token, StringComparison.Ordinal)).Select(record => record.Message)).IsEmpty();
    }

    /// <summary>
    /// The greeting carries every fact about the client, because the background never sees the client's
    /// environment. This holds that nothing else of that environment is in it.
    /// </summary>
    [Test]
    public async Task TheRelaysGreetingCarriesNothingOfTheEnvironment()
    {
        var token = NewToken();

        using var planted = Plant(token);
        await using var relay = RelayRig.Start();

        var (_, hello) = await relay.ConnectedAsync("claude-code");

        await Assert.That(hello.Method).IsEqualTo(Relay.RelayProtocol.Hello);
        await AssertCarriesNoneOfItAsync(hello.Text, token, "the relay's greeting");
    }

    /// <summary>
    /// What the relay reads of its client's environment to name the conversation carries nothing of the
    /// messaging variables.
    /// </summary>
    [Test]
    public async Task WhatTheRelayReadsToNameTheConversationCarriesNothingOfTheMessagingVariables()
    {
        var token = NewToken();

        string greeting;

        using (Plant(token))
        {
            var read = Relay.ClientRecognition.Read(Relay.ClientRecognition.ClaudeCode, Interop.ProcessLiveness.ReadParent(), Environment.GetEnvironmentVariable);

            greeting = new JsonObject { ["conversation"] = read.Conversation?.ToJson(), ["window"] = read.Window }.ToJsonString();
        }

        await Assert.That(greeting).Contains("claudeConfig").Because("the reading read nothing at all");
        await AssertCarriesNoneOfItAsync(greeting, token, "what the relay read for the conversation");

        // The positive control: a token planted in a variable the relay does read reaches the greeting.
        string control;

        using (Plant(token, (Relay.ClientRecognition.ConfigFolderVariable, @"C:\Users\someone\claude-" + token)))
        {
            control = Relay.ClientRecognition.Read(Relay.ClientRecognition.ClaudeCode, parent: null, Environment.GetEnvironmentVariable).Conversation!.ToJson().ToJsonString();
        }

        await Assert.That(control).Contains(token);
    }

    private static string NewToken() => $"suite-messaging-token-{Guid.NewGuid():N}";

    /// <summary>
    /// Plants the client's messaging variables, and any others a test names, until the scope is disposed.
    /// </summary>
    private static EnvironmentScope Plant(string token, params (string Name, string Value)[] others)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [Names[0]] = @"\\.\pipe\claude-code-messaging-" + token,
            [Names[1]] = token,
            [Names[2]] = token,
        };

        foreach (var (name, value) in others)
        {
            values[name] = value;
        }

        return new EnvironmentScope(values);
    }

    private static async Task AssertCarriesNoneOfItAsync(string text, string token, string what)
    {
        await Assert.That(text).DoesNotContain(token).Because($"{what} carries the client's messaging token");

        foreach (var name in Names)
        {
            await Assert.That(text).DoesNotContain(name).Because($"{what} names {name}");
        }
    }

    /// <summary>Reads a log file that may still be open for writing.</summary>
    private static async Task<string> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);

        return await reader.ReadToEndAsync();
    }
}
