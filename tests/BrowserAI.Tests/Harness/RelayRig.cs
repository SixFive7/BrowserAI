// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Relay;
using BrowserAI.Updates;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// One relay engine in this process, between a hand-written client and any number
/// of hand-written backgrounds, on a clock only the test moves.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing here is a process, a named pipe or a file.</b> The client is a
/// <see cref="FrameChannel"/> on one <see cref="PipeDuplex"/>; each background is a
/// <see cref="FrameChannel"/> on another, handed to the engine by
/// <see cref="FakeBackgroundFinder"/> when the engine next looks. The handshake is the
/// product's own <see cref="SdkHandshake"/>, so the answers to <c>initialize</c> and
/// <c>ping</c> are the SDK's as production gives them.
/// </para>
/// <para>
/// <b>Two ways to know the engine has acted, and an arm uses the right one.</b> After
/// moving the clock, <see cref="StepAsync"/> waits for the engine to settle: every
/// event the move caused is handled and every finder call is back. After writing a
/// frame, an arm waits for an answer to it, or for <see cref="BarrierAsync"/>, a
/// <c>ping</c> whose answer can only come after everything the client sent before it.
/// Neither is a wait on the wall clock.
/// </para>
/// <para>
/// ⚠️ <b>And the clock moves only while the engine is settled</b>, added 2026-10-14 by
/// addition: <see cref="StepAsync"/> waits for the engine before it moves the clock and
/// after each timer it fires, so no reading the engine takes of the clock meets a move.
/// An arm that moves <see cref="Clock"/> itself has none of that.
/// </para>
/// </remarks>
internal sealed class RelayRig : IAsyncDisposable
{
    private readonly PipeDuplex _clientHop = new("client hop (client and relay)");
    private readonly CancellationTokenSource _stop = new();
    private readonly SdkHandshake _handshake = SdkHandshake.Start();
    private readonly CapturingLoggerProvider _logs = new();
    private readonly List<string?> _classified = [];
    private readonly Lock _gate = new();

    private int _barriers;
    private int _lists;

    private RelayRig(Func<string?, ClientReading>? readClient, bool gated, RelayFacts? facts, Func<JsonObject>? toolList, FakeToolListRecord? record, Func<int>? giveWay)
    {
        Client = new FrameChannel(_clientHop.ClientReads, _clientHop.ClientWrites);
        Gate = gated ? new GatedStream(_clientHop.ServerWrites) : null;
        Record = record ?? new FakeToolListRecord();

        Engine = new RelayEngine(
            _clientHop.ServerReads,
            Gate ?? _clientHop.ServerWrites,
            Finder,
            _handshake,
            toolList ?? ToolList,
            readClient ?? Classify,
            facts ?? Facts,
            Record,
            giveWay ?? (static () => 0),
            Clock,
            _logs.CreateLogger(nameof(RelayEngine)));

        Running = Engine.RunAsync(_stop.Token);

        // The client's end of stdout closes when the relay is over, as it does when the
        // process exits, so an arm waiting for a frame that is never coming fails at
        // once with the relay's own outcome.
        _ = Running.ContinueWith(
            static (_, state) => ((Stream)state!).Dispose(),
            _clientHop.ServerWrites,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>The facts every rig's relay is built with, an installed build's.</summary>
    public static RelayFacts Facts { get; } = new(
        Build: "9.9.9-relay-tests",
        RelayPid: 4242,
        ClientPid: 2424,
        Folder: @"C:\Projects\RelayTests",
        DataRoot: @"C:\Data\BrowserAI-relay-tests",
        LogPath: @"C:\Data\BrowserAI-relay-tests\logs");

    /// <summary>The executable of a build that is not installed, as a developer's checkout has it.</summary>
    public const string CheckoutExecutable = @"C:\Source\BrowserAI\src\BrowserAI\bin\Debug\BrowserAI.exe";

    /// <summary>The same facts for a build that is not installed, which names the command that starts its background.</summary>
    public static RelayFacts NotInstalledFacts { get; } = Facts with
    {
        DeveloperStart = $"\"{CheckoutExecutable}\" --background --data-root \"{Facts.DataRoot}\"",
    };

    /// <summary>What the default classifier answers for any client: a terminal Claude Code.</summary>
    public static RelayReconnect Classification => RelayReconnect.McpReconnect;

    /// <summary>The clock every countdown in the engine runs on.</summary>
    public ManualClock Clock { get; } = new();

    /// <summary>The finder the engine looks through.</summary>
    public FakeBackgroundFinder Finder { get; } = new();

    /// <summary>
    /// The record of the tool list the rig's client was last answered: an empty one of the
    /// rig's own unless the arm handed one in, so a relay of the rig's finds no record and
    /// refuses a call before a list as Q261 b does (127 c, 2026-10-12).
    /// </summary>
    public FakeToolListRecord Record { get; }

    /// <summary>The engine under test.</summary>
    public RelayEngine Engine { get; }

    /// <summary>The client's end: it writes the relay's input and reads its output.</summary>
    public FrameChannel Client { get; }

    /// <summary>The relay's output, held at a gate the arm controls, when the rig was started with one.</summary>
    public GatedStream? Gate { get; }

    /// <summary>The engine's run.</summary>
    public Task<RelayEnd> Running { get; }

    /// <summary>Every record the engine logged, in order.</summary>
    public IReadOnlyList<LogRecord> Logs => _logs.Records;

    /// <summary>Every client name the default classifier was asked about, in order.</summary>
    public IReadOnlyList<string?> Classified
    {
        get
        {
            lock (_gate)
            {
                return [.. _classified];
            }
        }
    }

    /// <summary>The tool list every rig's relay answers with: two tools, one of ours and one forwarded.</summary>
    /// <returns>A fresh copy.</returns>
    public static JsonObject ToolList() => new()
    {
        ["tools"] = new JsonArray(
            new JsonObject
            {
                ["name"] = "browserai_init",
                ["description"] = "Opens a session.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["directory"] = new JsonObject { ["type"] = "string" } },
                },
            },
            new JsonObject
            {
                ["name"] = "browser_navigate",
                ["description"] = "Navigate to a URL.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["url"] = new JsonObject { ["type"] = "string" },
                        ["session"] = new JsonObject { ["type"] = "string" },
                        ["why"] = new JsonObject { ["type"] = "string" },
                    },
                },
            }),
    };

    /// <summary>The instant <paramref name="since"/> after the clock's start, as the relay writes instants.</summary>
    /// <param name="since">How long after the start.</param>
    /// <returns>Its text.</returns>
    public static string At(TimeSpan since) => RelayWire.Instant(DateTimeOffset.UnixEpoch + since);

    /// <summary>A client's <c>initialize</c>.</summary>
    /// <param name="clientName">Its <c>clientInfo.name</c>.</param>
    /// <param name="clientVersion">Its <c>clientInfo.version</c>.</param>
    /// <returns>The frame.</returns>
    public static string InitializeFrame(string clientName, string clientVersion) =>
        "{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + TestDefaults.CallerProtocolVersion
        + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"" + clientName + "\",\"version\":\"" + clientVersion + "\"}}}";

    /// <summary>A client's <c>tools/call</c>.</summary>
    /// <param name="id">Its id, as JSON: a number, or a string in quotes.</param>
    /// <param name="tool">The tool it names.</param>
    /// <returns>The frame.</returns>
    public static string CallFrame(string id, string tool = "browser_navigate") =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool
        + "\",\"arguments\":{\"url\":\"https://example.invalid/\",\"session\":\"C:\\\\s\",\"why\":\"the relay suite\"}}}";

    /// <summary>A client's cancellation of one request.</summary>
    /// <param name="id">The request's id, as JSON.</param>
    /// <returns>The frame.</returns>
    public static string CancelFrame(string id) =>
        "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":" + id + ",\"reason\":\"the suite\"}}";

    /// <summary>Starts a rig.</summary>
    /// <param name="readClient">The classifier, when an arm needs its own; otherwise one that records and answers <see cref="Classification"/>.</param>
    /// <param name="gated">Whether the relay's output passes through <see cref="Gate"/>.</param>
    /// <param name="facts">What the relay knows of itself, or <see langword="null"/> for <see cref="Facts"/>.</param>
    /// <param name="toolList">The tool list the relay answers with, or <see langword="null"/> for <see cref="ToolList"/>.</param>
    /// <param name="record">
    /// The record of the tool list the client was last answered, when an arm stands two
    /// rigs for one client's relays one after another; otherwise an empty one of the rig's own.
    /// </param>
    /// <param name="giveWay">What stands for the lowering of the relay's priorities, or <see langword="null"/> for one that succeeds and touches nothing.</param>
    /// <returns>The rig, running.</returns>
    public static RelayRig Start(
        Func<string?, ClientReading>? readClient = null,
        bool gated = false,
        RelayFacts? facts = null,
        Func<JsonObject>? toolList = null,
        FakeToolListRecord? record = null,
        Func<int>? giveWay = null) => new(readClient, gated, facts, toolList, record, giveWay);

    /// <summary>Writes one frame as the client.</summary>
    /// <param name="json">The frame.</param>
    /// <returns>The write.</returns>
    public async Task SendAsync(string json)
    {
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        await Client.WriteFrameAsync(json, hang.Token);
    }

    /// <summary>Reads the next frame the relay wrote to the client.</summary>
    /// <returns>The frame.</returns>
    public async Task<WireFrame> NextAsync()
    {
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        byte[]? frame;

        try
        {
            frame = await Client.ReadFrameAsync(hang.Token);
        }
        catch (OperationCanceledException waited) when (hang.IsCancellationRequested)
        {
            // ⚠️ Since 2026-10-13: a read the hang detector ends says what the engine held, so
            // the next one explains itself; the gate at e092de31 met one that said nothing.
            throw new TimeoutException($"The relay wrote no frame within the hang detector. The engine held: {EngineState()}", waited);
        }

        return frame is null
            ? throw new InvalidOperationException($"The relay closed the client's output with no further frame; its run is {await DescribeAsync(Running)}.")
            : new WireFrame(frame);
    }

    /// <summary>
    /// The client's handshake: <c>initialize</c>, its answer, and
    /// <c>notifications/initialized</c>.
    /// </summary>
    /// <param name="clientName">The client's name.</param>
    /// <param name="clientVersion">The client's version.</param>
    /// <returns>The answer to <c>initialize</c>.</returns>
    public async Task<WireFrame> InitializeAsync(string clientName = "BrowserAI.RelayTests", string clientVersion = "1.0")
    {
        await SendAsync(InitializeFrame(clientName, clientVersion));
        var answer = await NextAsync();
        await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        return answer;
    }

    /// <summary>Asks for the tool list as the client.</summary>
    /// <returns>The answer.</returns>
    public async Task<WireFrame> ListAsync()
    {
        await SendAsync($$"""{"jsonrpc":"2.0","id":"list-{{++_lists}}","method":"tools/list"}""");
        return await NextAsync();
    }

    /// <summary>
    /// Sends a <c>ping</c> and reads up to its answer, which the relay can only write
    /// after it has handled everything the client sent before it.
    /// </summary>
    /// <returns>Every frame that arrived before the answer.</returns>
    public async Task<List<WireFrame>> BarrierAsync()
    {
        var id = $"barrier-{++_barriers}";
        await SendAsync($$"""{"jsonrpc":"2.0","id":"{{id}}","method":"ping"}""");

        var before = new List<WireFrame>();

        while (true)
        {
            var frame = await NextAsync();

            if (frame.IdText == id && frame.Result is not null)
            {
                return before;
            }

            before.Add(frame);
        }
    }

    /// <summary>Moves the clock and waits for the engine to have handled everything the move caused.</summary>
    /// <remarks>
    /// ⚠️ <b>The clock moves only while the engine is settled, one due timer at a time</b>,
    /// since 2026-10-14 (previously the whole step was taken at once, <c>Clock.Advance(by)</c>,
    /// and then the engine was waited for). The engine arms a timer for a moment by reading
    /// the clock for the delay, and the timer adds the delay to a reading of its own, both on
    /// the engine's thread, while the old step moved the clock on the arm's, so a step taken
    /// between the two readings put the timer past its moment by however far the step went.
    /// It is the one kind of order a reading of the code found that leaves a held call
    /// unanswered at its deadline, as
    /// <c>RelayTests.AnEndAnotherVersionWroteIsHeldAndNamedByThatVersionAtTheDeadline</c>
    /// was in the gate at <c>e092de31</c>, and
    /// <c>RelayTests.AHeldCallIsAnsweredAtItsDeadlineWhenAStepMeetsTheRelayArmingItsHoldTimer</c>
    /// takes a step at that moment.
    /// </remarks>
    /// <param name="by">How far.</param>
    /// <returns>A task that completes once the engine has settled.</returns>
    public async Task StepAsync(TimeSpan by)
    {
        var target = Clock.GetTimestamp() + by.Ticks;

        await SettledAsync();

        while (Clock.FireTheNextDueBy(target))
        {
            await SettledAsync();
        }
    }

    /// <summary>Waits for the engine to settle.</summary>
    /// <returns>A task that completes once it has.</returns>
    public async Task SettledAsync() => await Engine.SettledAsync().WaitAsync(TestDefaults.InProcessHang);

    /// <summary>Waits until at least this many events wait in the engine's queue.</summary>
    /// <remarks>
    /// <b>Only for an arm that holds the engine at <see cref="Gate"/></b>, to know that
    /// frames it wrote are queued behind the write it holds. It polls a count; nothing
    /// is asserted on how long that takes.
    /// </remarks>
    /// <param name="count">How many.</param>
    /// <returns>A task that completes once they are queued.</returns>
    public async Task QueuedAsync(int count)
    {
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        while (Engine.EventsWaiting < count)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1), hang.Token);
        }
    }

    /// <summary>Waits for the engine's run to end.</summary>
    /// <returns>How it ended.</returns>
    public async Task<RelayEnd> EndedAsync() => await Running.WaitAsync(TestDefaults.InProcessHang);

    /// <summary>Ends the client's input, as a client that exits does.</summary>
    public void EndTheClientsInput() => Client.CloseOutput();

    /// <summary>Fires the token the engine was started with.</summary>
    /// <returns>The cancellation.</returns>
    public async Task CancelAsync() => await _stop.CancelAsync();

    /// <summary>
    /// Offers a background and greets it: the engine finds it at its first look after
    /// <c>initialize</c>, which this sends.
    /// </summary>
    /// <param name="clientName">The client's name.</param>
    /// <param name="pid">The pid the background answers with.</param>
    /// <returns>The background, greeted, and the greeting it received.</returns>
    public async Task<(FakeBackground Background, WireFrame Hello)> ConnectedAsync(string clientName = "BrowserAI.RelayTests", int pid = FakeBackground.Pid)
    {
        var background = Finder.Offer();
        await InitializeAsync(clientName);
        var hello = await background.GreetAsync(pid);
        return (background, hello);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // A gate an arm left shut would hold the loop inside a write, where the stop
        // below never reaches it, and the wait for it would bury the arm's own failure.
        Gate?.Open();
        await _stop.CancelAsync();

        try
        {
            _ = await Running.WaitAsync(TestDefaults.InProcessHang);
        }
        finally
        {
            Finder.Dispose();
            await _clientHop.CompleteWritersAsync();
            Client.Dispose();
            await _handshake.DisposeAsync();
            _logs.Dispose();
            _stop.Dispose();
        }
    }

    /// <summary>
    /// What the engine holds, read through reflection for a failure message: its phase, every
    /// held call's deadline and whether that deadline was asked about, when each call it passed on
    /// had arrived and whether it doubts the background, whether a question to the
    /// finder is out and another is owed, its pending work, its epoch, and each timer's due time
    /// against the clock's.
    /// </summary>
    /// <remarks>
    /// <b>Read in the harness and never in the product</b>: the fields are the engine's own, and a
    /// name that moves reads as absent here, which costs a failure message its detail and no arm.
    /// </remarks>
    /// <returns>The state, on one line per part.</returns>
    internal string EngineState()
    {
        const System.Reflection.BindingFlags Fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var type = Engine.GetType();
        var text = new System.Text.StringBuilder();

        string field(string name) => type.GetField(name, Fields)?.GetValue(Engine)?.ToString() ?? "(absent)";

        _ = text.Append("phase ").Append(field("_phase"))
            .Append(", explaining ").Append(field("_explaining"))
            .Append(", explain again ").Append(field("_explainAgain"))
            .Append(", pending ").Append(field("_pending"))
            .Append(", epoch ").Append(field("_epoch"))
            .Append(", hung ").Append(field("_hung"))
            .Append(", doubted ").Append(field("_doubted"))
            .Append(", clock at tick ").Append(Clock.GetTimestamp());

        if (type.GetField("_held", Fields)?.GetValue(Engine) is System.Collections.IEnumerable held)
        {
            foreach (var call in held)
            {
                var kind = call.GetType();
                _ = text.Append("; held, deadline ").Append(kind.GetProperty("Deadline")?.GetValue(call))
                    .Append(", asked ").Append(kind.GetProperty("DeadlineAsked")?.GetValue(call));
            }
        }

        if (type.GetField("_forwarded", Fields)?.GetValue(Engine) is System.Collections.IDictionary passedOn)
        {
            foreach (System.Collections.DictionaryEntry entry in passedOn)
            {
                _ = text.Append("; passed on, arrived ").Append(entry.Value?.GetType().GetProperty("ArrivedAt")?.GetValue(entry.Value));
            }
        }

        if (type.GetField("_timers", Fields)?.GetValue(Engine) is System.Collections.IDictionary timers)
        {
            foreach (System.Collections.DictionaryEntry entry in timers)
            {
                var due = entry.Value?.GetType().GetProperty("DueAt")?.GetValue(entry.Value);
                _ = text.Append("; timer ").Append(entry.Key).Append(" due at tick ").Append(due ?? "(none)");
            }
        }

        return text.ToString();
    }

    private static async Task<string> DescribeAsync(Task<RelayEnd> running) => running.Status switch
    {
        TaskStatus.RanToCompletion => $"ended: {await running}",
        TaskStatus.Faulted => $"faulted: {running.Exception}",
        TaskStatus.Canceled => "cancelled",
        _ => "still running",
    };

    private ClientReading Classify(string? clientName)
    {
        lock (_gate)
        {
            _classified.Add(clientName);
        }

        return new ClientReading(Classification);
    }
}
