// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// What happens when something other than an MCP client starts BrowserAI: it exits, or it would run
/// until the machine is rebooted.
/// </summary>
/// <remarks>
/// <para>
/// Velopack's <c>Setup.exe</c> starts the installed program with a console and exits at once. A
/// console's standard input never reports end-of-file, and a launcher that is gone cannot be watched,
/// so neither signal that ends a conversation can arrive.
/// </para>
/// <para>
/// <c>CreateNoWindow</c> suppresses a console's window and not the console, so a windowless
/// <c>cmd.exe</c> hands a child a real console handle with nothing on the screen.
/// <see cref="OrphanedConsoleStart"/> is that rig.
/// </para>
/// </remarks>
internal sealed class InstallerHandoffTests
{
    /// <summary>
    /// The program clears the installer's variables after Velopack has read them, and before it starts
    /// anything.
    /// </summary>
    /// <remarks>
    /// Velopack's <c>Run</c> decides from these variables whether to call <c>OnFirstRun</c> and
    /// <c>OnRestarted</c>, so clearing them first makes both unreachable. A child inherits what is still
    /// set when it starts. Only two log lines of an installed run would show the wrong order, so the order
    /// is read out of the source.
    /// </remarks>
    [Test]
    public async Task TheInstallersVariablesAreClearedAfterVelopackReadsThemAndBeforeAnythingStarts()
    {
        // The arguments are read after the hooks and the clearing, and what they decide is the first thing
        // that can start a child.
        var source = await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "Program.cs"));

        var run = source.IndexOf("VelopackStartup.RunAndServeLifecycleHooksAsync(", StringComparison.Ordinal);
        var clear = source.IndexOf("        App.Program.ClearTheInstallersOwnVariables();", StringComparison.Ordinal);
        var launch = source.IndexOf("return ServesStdio(args)", StringComparison.Ordinal);

        await Assert.That(run).IsGreaterThan(-1);
        await Assert.That(clear).IsGreaterThan(-1);
        await Assert.That(launch).IsGreaterThan(-1);

        // After Run(), or Velopack never sees the variables it decides OnFirstRun and OnRestarted from.
        await Assert.That(clear).IsGreaterThan(run);

        // Before anything that can start a child, or the child inherits them.
        await Assert.That(clear).IsLessThan(launch);
    }

    [Test]
    public async Task TheFirstRunVariableIsReadExactlyAsVelopackWritesIt()
    {
        var before = Environment.GetEnvironmentVariable(VelopackStartup.FirstRunVariable);

        try
        {
            Environment.SetEnvironmentVariable(VelopackStartup.FirstRunVariable, null);
            await Assert.That(VelopackStartup.StartedByTheInstaller()).IsFalse();

            Environment.SetEnvironmentVariable(VelopackStartup.FirstRunVariable, "true");
            await Assert.That(VelopackStartup.StartedByTheInstaller()).IsTrue();

            // Velopack writes the lower-case literal. Another casing counts as the same value, and any other value
            // is not the installer.
            Environment.SetEnvironmentVariable(VelopackStartup.FirstRunVariable, "TRUE");
            await Assert.That(VelopackStartup.StartedByTheInstaller()).IsTrue();

            Environment.SetEnvironmentVariable(VelopackStartup.FirstRunVariable, "1");
            await Assert.That(VelopackStartup.StartedByTheInstaller()).IsFalse();

            Environment.SetEnvironmentVariable(VelopackStartup.FirstRunVariable, string.Empty);
            await Assert.That(VelopackStartup.StartedByTheInstaller()).IsFalse();
        }
        finally
        {
            Environment.SetEnvironmentVariable(VelopackStartup.FirstRunVariable, before);
        }
    }

    /// <summary>
    /// A client that hands the installer's variable on from its own environment is served like any other.
    /// </summary>
    [Test]
    public async Task ThePublishedBinaryServesTheClientThatStartedItWithTheInstallersVariableSet()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        PublishedSlice.EnsureFresh();

        using var root = await ScratchDirectory.CreateUnderProfileAsync("installer-variable-serves");

        var environment = PublishedSlice.InheritedEnvironment();
        environment[VelopackStartup.FirstRunVariable] = "true";

        // The harness puts the relay and the background it starts beside it in a kill-on-close job, so an
        // assertion that fails below leaves nothing running.
        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, [.. PublishedSlice.Mcp, BrowserAiPaths.DataRootArgument, root.Path], root.Path, environment);

        var relay = client.ProcessId;
        var relayCreated = ProcessIdentity.CreationTimeOf(relay);
        var logs = Path.Combine(root.Path, "logs");

        // Served: the handshake is answered, and the relay goes on to its background.
        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        // Until it says that it reached the background, or goes: a hang detector, not a budget.
        var deadline = DateTime.UtcNow + TestDefaults.ProcessHang;
        var said = await ProcessLogRecords.InAsync(logs, relay, relayCreated);

        while (DateTime.UtcNow < deadline && client.ExitCode is null && !said.Contains(ConnectedSentence, StringComparison.Ordinal))
        {
            await Task.Delay(50);
            said = await ProcessLogRecords.InAsync(logs, relay, relayCreated);
        }

        // Read once more, so that a relay that went says what it said.
        said = await ProcessLogRecords.InAsync(logs, relay, relayCreated);

        await Assert.That(client.ExitCode).IsNull().Because(said);
        await Assert.That(said).Contains(ConnectedSentence);
        await Assert.That(said).DoesNotContain(RetiredInstallerExitSentence);

        // It ends the way a served conversation ends: on end-of-file.
        await Assert.That(await client.CloseAndWaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(client.ExitCode).IsEqualTo(0);
    }

    /// <summary>The line a relay writes once it has reached its background and been answered.</summary>
    private const string ConnectedSentence = "Relay: connected to the background";

    /// <summary>
    /// The line of a start that ends because of the installer's variable, which no build may write.
    /// </summary>
    private const string RetiredInstallerExitSentence = "started by the installer";

    /// <summary>
    /// A client's start with no pipe on standard input is nobody to serve, and the program exits saying so.
    /// </summary>
    /// <remarks>
    /// This holds the order in the source. The tests below run it.
    /// </remarks>
    [Test]
    public async Task AClientsStartWithNoPipeOnStandardInputIsNobodyToServe()
    {
        var program = await RepositoryLayout.ReadCodeAsync(
            new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "Program.cs")));

        // The check stands on the one path that serves a client: after the sweep has branched off, and before
        // the relay. A console is not a pipe, so no second question about a console is needed.
        await Assert.That(program).Contains("if (!StandardInput.IsAPipe())");
        await Assert.That(program).DoesNotContain("StandardInput.IsAConsole()");

        var sweep = program.IndexOf("args.Contains(SweepArgument, StringComparer.Ordinal)", StringComparison.Ordinal);
        var check = program.IndexOf("if (!StandardInput.IsAPipe())", StringComparison.Ordinal);
        var relay = program.IndexOf("RunTheRelayAsync(args", StringComparison.Ordinal);

        await Assert.That(sweep).IsGreaterThan(-1);
        await Assert.That(check).IsGreaterThan(sweep);
        await Assert.That(relay).IsGreaterThan(check);

        // It says why, and it exits cleanly.
        var at = program.IndexOf("!StandardInput.IsAPipe()", StringComparison.Ordinal);

        await Assert.That(at).IsGreaterThan(-1);

        var decision = program[at..Math.Min(program.Length, at + 400)];

        await Assert.That(decision).Contains("StartupLog.NoPipeToServe");
        await Assert.That(decision).Contains("return 0;");

        // The launcher is watched by the relay alone, so a start with no pipe ends having opened nothing of
        // its launcher's.
        await Assert.That(program).DoesNotContain("ClientLivenessWatcher");

        var relayMode = await RepositoryLayout.ReadCodeAsync(
            new FileInfo(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "Program.Relay.cs")));

        await Assert.That(relayMode).Contains("ClientLivenessWatcher.ForParentProcess(");
    }

    /// <summary>
    /// The console question costs nothing, changes nothing, and answers the same thing twice.
    /// </summary>
    /// <remarks>
    /// Its answer cannot be asserted: a test host started by PowerShell's <c>Start-Process</c> with a
    /// hidden window inherits a console, and one started from Git Bash with its output piped inherits a
    /// pipe. A question that consumed a byte of standard input or changed a console mode would damage the
    /// protocol channel.
    /// </remarks>
    [Test]
    public async Task TheConsoleQuestionIsRepeatableAndHasNoSideEffect()
    {
        var first = StandardInput.IsAConsole();

        await Assert.That(StandardInput.IsAConsole()).IsEqualTo(first);
        await Assert.That(StandardInput.IsAConsole()).IsEqualTo(first);

        // The pipe question is about the same handle and must not consume it either.
        var pipe = StandardInput.IsAPipe();

        await Assert.That(StandardInput.IsAPipe()).IsEqualTo(pipe);
        await Assert.That(StandardInput.IsAPipe()).IsEqualTo(pipe);
    }

    /// <summary>
    /// A launcher that is gone and a console standard input: the program exits, with and without the
    /// installer's own variable.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nothing can wake a read on a console, so a shutdown that waits for the read loop decides to exit and
    /// then never does.
    /// </para>
    /// <para>
    /// The variable is not the trigger: Velopack's start after an install sets it, and the stub in an
    /// install root, which a person double-clicks, does not. The test asserts which decision was taken,
    /// because with a launcher that could still be watched the program would end for the ordinary reason.
    /// </para>
    /// </remarks>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ThePublishedBinaryExitsWhenItsLauncherIsGoneAndStdinIsAConsole(bool startedByTheInstaller)
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        using var root = await ScratchDirectory.CreateUnderProfileAsync("orphan-console");
        await using var run = await OrphanedConsoleStart.BeginAsync(root.Path, startedByTheInstaller, TestDefaults.ProcessHang);

        await Assert.That(run.Started).IsTrue();

        // The other outcomes are awaited as well, so that a wrong decision is a named failure at once, and not
        // a wait for a sentence that never arrives.
        const string Decision = "standard input is not a pipe, so there is no client to serve";

        await Assert.That(await run.WaitUntilItSaysOneOfAsync(TestDefaults.ProcessHang, Decision, RetiredInstallerExitSentence, "Watching the MCP client"))
            .IsEqualTo(Decision)
            .Because(await run.RecordsAsync());

        // And then the exit itself.
        await Assert.That(await run.WaitUntilItExitsAsync(TestDefaults.ProcessHang)).IsTrue();
    }

    /// <summary>
    /// A relay whose launcher has exited and still opens watches nothing, says which shape it saw, and
    /// serves its pipe until the pipe's end.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>OpenProcess</c> succeeds on a process that has exited for as long as somebody holds a handle to
    /// it. A watch armed on it fires at once, and a relay whose client gave it a live pipe would end before
    /// its first call.
    /// </para>
    /// <para>
    /// The rig (<see cref="OrphanedConsoleStart.BeginHandingOnPipesAsync"/>) keeps the launcher's handle,
    /// so its pid still opens, and holds the write end of the relay's standard input.
    /// </para>
    /// </remarks>
    [Test]
    public async Task ARelayWhoseLauncherExitedButStillOpensWatchesNothingAndServesItsInputToTheEnd()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        PublishedSlice.EnsureFresh();

        using var root = await ScratchDirectory.CreateUnderProfileAsync("orphan-corpse");

        var pipe = PublishedBackground.NewPipeName();

        await using var run = await OrphanedConsoleStart.BeginHandingOnPipesAsync(
            root.Path,
            TestDefaults.ProcessHang,
            [Program.McpArgument, BrowserAI.Coordination.BackgroundPipe.PipeArgument, pipe]);

        await Assert.That(run.Started).IsTrue();

        // Every decision the watch can write, so that a wrong one is named at once. Awaiting one sentence
        // would sit out the whole hang detector.
        var seen = await run.WaitUntilItSaysOneOfAsync(
            TestDefaults.ProcessHang,
            "has already exited",
            "Watching the MCP client",
            "could not be read: WaitForSingleObject",
            "A handle could not be opened on the MCP client",
            "could not identify the process that started it",
            "is a different process from the one that number named");

        await Assert.That(seen).IsEqualTo("has already exited").Because(await run.RecordsAsync());

        // A relay that watches nothing still serves: a background on its pipe, and the handshake that sends
        // the relay to it.
        using var backgroundJob = JobObject.CreateKillOnClose();

        var environment = PublishedSlice.InheritedEnvironment();

        using var background = await PublishedBackground.StartAsync(backgroundJob, root.Path, environment, pipe, [BrowserAiPaths.DataRootArgument, root.Path]);

        // Disposing the writer is the relay's end of input. The finally disposes it again when an assertion
        // throws first.
        var toRelay = new StreamWriter(run.StandardInput, Utf8NoBom) { NewLine = "\n", AutoFlush = true };
        using var fromRelay = new StreamReader(run.StandardOutput, Utf8NoBom, leaveOpen: true);

        try
        {
            await ServeOneHandshakeAndEndAsync(run, toRelay, fromRelay);
        }
        finally
        {
            await toRelay.DisposeAsync();
        }

        await Assert.That(await run.RecordsAsync()).DoesNotContain("Watching the MCP client");
    }

    /// <summary>UTF-8 with no byte-order mark, which is what the relay reads and writes.</summary>
    private static readonly System.Text.UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// The handshake that sends a relay to its background, the relay's record that it got there, and then
    /// the relay's end of input and its exit.
    /// </summary>
    private static async Task ServeOneHandshakeAndEndAsync(OrphanedConsoleStart run, StreamWriter toRelay, StreamReader fromRelay)
    {
        await toRelay.WriteLineAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "initialize",
            ["params"] = new JsonObject
            {
                ["protocolVersion"] = SliceRun.OfferedProtocolVersion,
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = RawStdioClient.DefaultClientName, ["version"] = "1" },
            },
        }.ToJsonString());

        using (var deadline = new CancellationTokenSource(TestDefaults.ProcessHang))
        {
            var answer = await ReadAnswerAsync(fromRelay, 1, deadline.Token);

            await Assert.That(answer["result"]).IsNotNull().Because(answer.ToJsonString());
        }

        await toRelay.WriteLineAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }.ToJsonString());

        await Assert.That(await run.WaitUntilItSaysAsync(ConnectedSentence, TestDefaults.ProcessHang)).IsTrue().Because(await run.RecordsAsync());
        await Assert.That(run.IsAlive()).IsTrue().Because(await run.RecordsAsync());

        // And its input's end is what ends it.
        await toRelay.DisposeAsync();

        await Assert.That(await run.WaitUntilItSaysAsync("Relay: the client closed its input, so the relay ends.", TestDefaults.ProcessHang)).IsTrue().Because(await run.RecordsAsync());
        await Assert.That(await run.WaitUntilItExitsAsync(TestDefaults.ProcessHang)).IsTrue();
    }

    /// <summary>Reads lines until the answer to one request arrives.</summary>
    private static async Task<JsonObject> ReadAnswerAsync(StreamReader reader, int id, CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (line.Length is not 0 && JsonNode.Parse(line) is JsonObject envelope && (int?)envelope["id"] == id)
            {
                return envelope;
            }
        }

        throw new InvalidOperationException($"The relay closed its standard output before answering request {id}.");
    }

    /// <summary>
    /// A run with nobody to serve starts no child, sweeps nothing, checks no feed and creates nothing but
    /// its log.
    /// </summary>
    /// <remarks>
    /// The order is what this holds: the program has to know that there is somebody to serve before it does
    /// any of these. A child's working directory is inside <c>instances\</c>, so without that folder no
    /// child was started.
    /// </remarks>
    [Test]
    public async Task ARunWithNobodyToServeStartsNothingAndCreatesNothingButItsLog()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        using var root = await ScratchDirectory.CreateUnderProfileAsync("orphan-costs");

        // The one shape of a gone launcher that the rig can guarantee. Both shapes are nobody to serve.
        await using var run = await OrphanedConsoleStart.BeginAsync(
            root.Path,
            startedByTheInstaller: false,
            TestDefaults.ProcessHang,
            LauncherCorpse.Openable);

        await Assert.That(run.Started).IsTrue();

        await Assert.That(await run.WaitUntilItSaysOneOfAsync(
            TestDefaults.ProcessHang,
            "standard input is not a pipe, so there is no client to serve",
            "Watching the MCP client"))
            .IsEqualTo("standard input is not a pipe, so there is no client to serve");

        var said = await run.RecordsAsync();

        await Assert.That(said).DoesNotContain("playwright-mcp[surface]: started");
        await Assert.That(said).DoesNotContain("Stray sweep:");
        await Assert.That(said).DoesNotContain("Checking for updates at");

        // Anything here but the log was made by a step that belongs after the check.
        var created = Directory.EnumerateFileSystemEntries(root.Path)
            .Select(Path.GetFileName)
            .Where(name => !string.Equals(name, "logs", StringComparison.OrdinalIgnoreCase))
            .ToList();

        await Assert.That(string.Join(", ", created)).IsEmpty();
    }

    /// <summary>Reads a log file that the writer may still hold open.</summary>
    private static async Task<string> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream);

        return await reader.ReadToEndAsync();
    }
}
