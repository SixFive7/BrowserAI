// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Updates;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// One relay engine in this process, between a hand-written client and any number of
/// hand-written backgrounds, on a clock that only the test moves. No process, named pipe or
/// file is involved. The handshake is the product's own.
/// </summary>
/// <remarks>
/// After moving the clock with <see cref="StepAsync"/> the engine has handled everything the
/// move caused. After writing a frame, wait for its answer or for <see cref="BarrierAsync"/>.
/// A test that moves <see cref="Clock"/> itself can meet the engine in the middle of a step.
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
            new AwakeClock(Clock, Clock.AwakeTimestamp),
            _logs.CreateLogger(nameof(RelayEngine)));

        Running = Engine.RunAsync(_stop.Token);

        // The client's output closes with the relay, as on a process's exit, so a test that
        // waits for a frame that never comes fails at once.
        _ = Running.ContinueWith(
            static (_, state) => ((Stream)state!).Dispose(),
            _clientHop.ServerWrites,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>The log every rig's relay names, whatever moment it is asked for.</summary>
    public const string LogPath = @"C:\Data\BrowserAI-relay-tests\logs";

    /// <summary>What every rig's relay knows of itself: an installed build.</summary>
    public static RelayFacts Facts { get; } = new(
        Build: "9.9.9-relay-tests",
        RelayPid: 4242,
        ClientPid: 2424,
        Folder: @"C:\Projects\RelayTests",
        DataRoot: @"C:\Data\BrowserAI-relay-tests",
        LogAt: static _ => LogPath);

    /// <summary>The executable of a build that is not installed.</summary>
    public const string CheckoutExecutable = @"C:\Source\BrowserAI\src\BrowserAI\bin\Debug\BrowserAI.exe";

    /// <summary>The same for a build that is not installed, which names the command that starts its background.</summary>
    public static RelayFacts NotInstalledFacts { get; } = Facts with
    {
        DeveloperStart = $"\"{CheckoutExecutable}\" --background --data-root \"{Facts.DataRoot}\"",
    };

    /// <summary>What the default classifier answers for any client: Claude Code in a terminal.</summary>
    public static RelayReconnect Classification => RelayReconnect.McpReconnect;

    /// <summary>The clock every countdown in the engine runs on. The PC has been on for an hour when the relay starts.</summary>
    public ManualClock Clock { get; } = ManualClock.RunningFor(TimeSpan.FromHours(1));

    public FakeBackgroundFinder Finder { get; } = new();

    /// <summary>
    /// The record of the tool list the client was last answered. It is empty unless the test
    /// passes one in, so the relay refuses a call that comes before a list.
    /// </summary>
    public FakeToolListRecord Record { get; }

    public RelayEngine Engine { get; }

    /// <summary>The client's end: it writes the relay's input and reads its output.</summary>
    public FrameChannel Client { get; }

    /// <summary>The gate in the relay's output, when the rig was started with one.</summary>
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

    /// <summary>The tool list every rig's relay answers with: one tool of ours and one forwarded.</summary>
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

    /// <summary>The moment this long after the clock's start, as the relay writes moments.</summary>
    public static string At(TimeSpan since) => RelayWire.Instant(DateTimeOffset.UnixEpoch + since);

    /// <summary>A client's <c>initialize</c>.</summary>
    public static string InitializeFrame(string clientName, string clientVersion) =>
        "{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + TestDefaults.CallerProtocolVersion
        + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"" + clientName + "\",\"version\":\"" + clientVersion + "\"}}}";

    /// <summary>A client's <c>tools/call</c>. The id is JSON: a number, or a string in quotes.</summary>
    public static string CallFrame(string id, string tool = "browser_navigate") =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool
        + "\",\"arguments\":{\"url\":\"https://example.invalid/\",\"session\":\"C:\\\\s\",\"why\":\"the relay suite\"}}}";

    /// <summary>A client's cancellation of one request, whose id is JSON.</summary>
    public static string CancelFrame(string id) =>
        "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":" + id + ",\"reason\":\"the suite\"}}";

    /// <summary>
    /// Starts a rig. Every argument left out gets the rig's own; <paramref name="gated"/> sends
    /// the relay's output through <see cref="Gate"/>, and <paramref name="giveWay"/> stands for
    /// the lowering of the relay's priorities.
    /// </summary>
    public static RelayRig Start(
        Func<string?, ClientReading>? readClient = null,
        bool gated = false,
        RelayFacts? facts = null,
        Func<JsonObject>? toolList = null,
        FakeToolListRecord? record = null,
        Func<int>? giveWay = null) => new(readClient, gated, facts, toolList, record, giveWay);

    /// <summary>Writes one frame as the client.</summary>
    public async Task SendAsync(string json)
    {
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        await Client.WriteFrameAsync(json, hang.Token);
    }

    /// <summary>Reads the next frame the relay wrote to the client.</summary>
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
            // Says what the engine held, because the timeout alone explains nothing.
            throw new TimeoutException($"The relay wrote no frame within the hang detector. The engine held: {EngineState()}", waited);
        }

        return frame is null
            ? throw new InvalidOperationException($"The relay closed the client's output with no further frame; its run is {await DescribeAsync(Running)}.")
            : new WireFrame(frame);
    }

    /// <summary>
    /// The client's handshake: <c>initialize</c>, whose answer is returned, and
    /// <c>notifications/initialized</c>.
    /// </summary>
    public async Task<WireFrame> InitializeAsync(string clientName = "BrowserAI.RelayTests", string clientVersion = "1.0")
    {
        await SendAsync(InitializeFrame(clientName, clientVersion));
        var answer = await NextAsync();
        await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        return answer;
    }

    /// <summary>Asks for the tool list as the client.</summary>
    public async Task<WireFrame> ListAsync()
    {
        await SendAsync($$"""{"jsonrpc":"2.0","id":"list-{{++_lists}}","method":"tools/list"}""");
        return await NextAsync();
    }

    /// <summary>
    /// Sends a <c>ping</c> and returns every frame that came before its answer. The relay writes
    /// that answer only after it has handled everything the client sent before.
    /// </summary>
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

    /// <summary>Moves the clock and waits until the engine has handled everything the move caused.</summary>
    /// <remarks>
    /// It fires one due timer at a time and moves the clock only while the engine is settled. The
    /// engine reads the clock for a delay and the timer reads it again to add that delay, so a
    /// move between the two sets the timer past its moment and a held call misses its deadline.
    /// </remarks>
    public async Task StepAsync(TimeSpan by)
    {
        var target = Clock.AwakeTimestamp() + by.Ticks;

        await SettledAsync();

        while (Clock.FireTheNextDueBy(target))
        {
            await SettledAsync();
        }
    }

    public async Task SettledAsync() => await Engine.SettledAsync().WaitAsync(TestDefaults.InProcessHang);

    /// <summary>
    /// Waits until at least this many events wait in the engine's queue, for a test that holds
    /// the engine at <see cref="Gate"/>.
    /// </summary>
    public async Task QueuedAsync(int count)
    {
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        while (Engine.EventsWaiting < count)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1), hang.Token);
        }
    }

    /// <summary>Waits for the engine's run to end.</summary>
    public async Task<RelayEnd> EndedAsync() => await Running.WaitAsync(TestDefaults.InProcessHang);

    /// <summary>Ends the client's input, as a client that exits does.</summary>
    public void EndTheClientsInput() => Client.CloseOutput();

    /// <summary>Fires the token the engine was started with.</summary>
    public async Task CancelAsync() => await _stop.CancelAsync();

    /// <summary>Offers a background, sends the client's <c>initialize</c> and does the greeting, which it returns.</summary>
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
        // A gate left shut holds the loop inside a write, where the stop below cannot reach it.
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
    /// What the engine holds, for a failure message: its phase, held and forwarded calls, and
    /// timers. Read through reflection, so a field that was renamed shows as absent.
    /// </summary>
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
