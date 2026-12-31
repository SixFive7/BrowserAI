// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Background;
using BrowserAI.Clients;
using BrowserAI.Interop;
using BrowserAI.Page;
using BrowserAI.Proxy;
using BrowserAI.Registration;
using BrowserAI.Relay;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The background's pipe in this process: a <see cref="BackgroundServer"/> over a
/// <see cref="SessionHost"/> on a rig's session doubles.
/// </summary>
/// <remarks>
/// <para>
/// Everything behind the pipe is the product's, composed as <c>Program.RunTheBackgroundAsync</c>
/// does it. <see cref="FakeBackgroundVerbs"/> answers <c>show</c> and <c>stop</c>, and the sessions
/// are <see cref="RigSessionEnvironment"/>'s doubles, so no browser and no published binary starts.
/// </para>
/// <para>
/// The pipe has a name of the test's own, a GUID behind <see cref="BackgroundPipe.NamePrefix"/>,
/// unless a test needs the name the product composes from two roots. So no two tests and no real
/// install share one.
/// </para>
/// </remarks>
internal sealed class BackgroundServerRig : IAsyncDisposable
{
    /// <summary>The build every rig's background says it is.</summary>
    public const string Build = "9.9.9-background-tests";

    private readonly ILoggerFactory _loggerFactory;
    private readonly bool _ownsSessions;
    private readonly ConcurrentQueue<string> _withdrawn = new();
    private int _changes;
    private int _disposed;

    private BackgroundServer? _server;

    private BackgroundServerRig(RigSessionEnvironment sessions, bool ownsSessions, string pipeName, string? dataRoot, FakeBackgroundVerbs verbs, ConversationReader reader)
    {
        Sessions = sessions;
        _ownsSessions = ownsSessions;
        Verbs = verbs;

        _loggerFactory = LoggerFactory.Create(builder =>
        {
            _ = builder.SetMinimumLevel(LogLevel.Trace);
            _ = builder.AddProvider(new TUnitLoggerProvider());
            _ = builder.AddProvider(Logs);
        });

        sessions.CaptureSessionRecordsInto(Logs);

        Host = SessionHost.Create(_loggerFactory, sessions.Environment);
        Identity = new BackgroundIdentity(pipeName, Build, dataRoot ?? sessions.Environment.Paths.RootAppDir);
        Roster = new RelayRoster(Clock, reader, _loggerFactory.CreateLogger<RelayRoster>());
        Roster.TellUpdatesThrough(() => _ = Interlocked.Increment(ref _changes), _withdrawn.Enqueue);
    }

    /// <summary>
    /// The clock the roster reads, and the one that bounds a connection's first message when the
    /// test asks for it.
    /// </summary>
    public ManualClock Clock { get; } = new();

    public RigSessionEnvironment Sessions { get; }

    public SessionHost Host { get; }

    public BackgroundIdentity Identity { get; }

    /// <summary>The relays, as the update core reads them.</summary>
    public RelayRoster Roster { get; }

    public FakeBackgroundVerbs Verbs { get; }

    public BackgroundServer Server => _server ?? throw new InvalidOperationException("The rig's background was never made.");

    public CapturingLoggerProvider Logs { get; } = new();

    /// <summary>How many times the roster told the update core of a change.</summary>
    public int Changes => Volatile.Read(ref _changes);

    /// <summary>Every relay the roster said withdrew its yes, in order.</summary>
    public IReadOnlyList<string> Withdrawn => [.. _withdrawn];

    /// <summary>Starts a background over a rig's sessions.</summary>
    /// <remarks>
    /// The server is made once the rig is, so that the rig's own disposal cleans up after a server
    /// that cannot be made.
    /// </remarks>
    /// <param name="pipeName">
    /// The pipe, or <see langword="null"/> for one of the test's own.
    /// </param>
    /// <param name="dataRoot">
    /// The data root it says it serves, or <see langword="null"/> for the rig's.
    /// </param>
    /// <param name="sessions">
    /// The sessions, which the caller then owns, or <see langword="null"/> for doubles that this
    /// rig owns.
    /// </param>
    /// <param name="verbs">
    /// The verbs, or <see langword="null"/> for ones that hand out
    /// <see cref="FakeBackgroundVerbs.DefaultAddress"/>.
    /// </param>
    /// <param name="accepted">
    /// Awaited once a connection is accepted and before it is served
    /// (<see cref="BackgroundServer.Accepted"/>).
    /// </param>
    /// <param name="serving">
    /// Awaited before a connection's first message is read
    /// (<see cref="BackgroundServer.Serving"/>).
    /// </param>
    /// <param name="boundOnTheClock">
    /// Whether the bound on a connection's first message runs on <see cref="Clock"/> and not on the
    /// machine's clock.
    /// </param>
    /// <param name="beforeItAccepts">
    /// Runs with the pipe's name before the listener waits for a client.
    /// </param>
    /// <param name="nextInstance">
    /// Makes every instance of the pipe after the first
    /// (<see cref="BackgroundServer.NextInstance"/>), so that a test can make one fail.
    /// </param>
    /// <param name="greeted">
    /// Awaited once a relay's greeting is answered and before the relay is in the roster
    /// (<see cref="BackgroundServer.Greeted"/>).
    /// </param>
    /// <param name="reader">
    /// Reads the conversations' names, or <see langword="null"/> for the product's own reader.
    /// </param>
    public static async Task<BackgroundServerRig> StartAsync(
        string? pipeName = null,
        string? dataRoot = null,
        RigSessionEnvironment? sessions = null,
        FakeBackgroundVerbs? verbs = null,
        Func<Task>? accepted = null,
        bool boundOnTheClock = false,
        Func<Task>? serving = null,
        Action<string>? beforeItAccepts = null,
        Func<string, SafeFileHandle>? nextInstance = null,
        Func<Task>? greeted = null,
        ConversationReader? reader = null)
    {
        var pipe = pipeName ?? PublishedBackground.NewPipeName();
        var owns = sessions is null;

        // The rig owns what it made and disposes it, or it is disposed below. The rule does not
        // follow the move into the rig.
#pragma warning disable CA2000
        var used = sessions ?? await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
#pragma warning restore CA2000

        BackgroundServerRig rig;

        try
        {
            rig = new BackgroundServerRig(used, owns, pipe, dataRoot, verbs ?? new FakeBackgroundVerbs(), reader ?? ConversationReader.Files);
        }
        catch
        {
            if (owns)
            {
                await used.DisposeAsync();
            }

            throw;
        }

        try
        {
            rig._server = new BackgroundServer(rig.Host, rig.Identity, rig.Roster, rig.Verbs, rig._loggerFactory)
            {
                Accepted = accepted,
                Serving = serving,
                Greeted = greeted,
                Clock = boundOnTheClock ? rig.Clock : TimeProvider.System,
                NextInstance = nextInstance ?? NamedPipes.CreateStreamInstance,
            };

            beforeItAccepts?.Invoke(pipe);
            rig._server.Start();
            return rig;
        }
        catch
        {
            await rig.DisposeAsync();
            throw;
        }
    }

    public Task<BackgroundPipeClient> ConnectAsync() => BackgroundPipeClient.ConnectAsync(Identity.PipeName);

    /// <summary>A relay's greeting to this background, as the relay engine writes it.</summary>
    public string Hello(string? build = null, string? dataRoot = null, DateTimeOffset? idleAt = null) =>
        BackgroundPipeClient.Hello(build ?? Identity.Build, dataRoot ?? Identity.DataRoot, idleAt ?? Clock.GetUtcNow());

    /// <summary>
    /// A relay whose greeting was accepted and whose handshake is done, which is the state after a
    /// client's first turn.
    /// </summary>
    public async Task<BackgroundPipeClient> ConnectARelayAsync(DateTimeOffset? idleAt = null)
    {
        var relay = await ConnectAsync();

        try
        {
            await relay.SendAsync(Hello(idleAt: idleAt));

            var answer = await relay.NextAsync();

            if (answer.Result is null)
            {
                throw new InvalidOperationException($"The background refused the rig's own greeting: {answer.Text}");
            }

            _ = await relay.InitializeAsync();

            return relay;
        }
        catch
        {
            relay.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Waits until the background has armed the first-message bound of
    /// <paramref name="connections"/> connections on <see cref="Clock"/>.
    /// </summary>
    /// <remarks>
    /// Armed and not only made: the clock counts a timer when it is made and gives it its moment a
    /// step later, and a clock moved in between would arm it from the moved time. Only the newest
    /// timer is read, so a test opens its connections one at a time and waits after each.
    /// </remarks>
    public Task FirstMessageBoundsArmedAsync(int connections) =>
        WaitUntilAsync(
            () => Clock.TimersCreated >= connections && Clock.UntilTheNewestTimerFires() is not null,
            $"the background never armed the bound on the first message of connection {connections.ToString(CultureInfo.InvariantCulture)}");

    /// <summary>
    /// The one relay the roster holds. It throws when there is none, or more than one.
    /// </summary>
    public RelayState OnlyRelay() => Roster.Connected().Single();

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // A connection held inside a verb would hold the server's disposal with it.
        Verbs.Release();

        _ = await RigEnd.RunAsync(
            "The rig of a background",
            Clock,
            ("the disposal of the background's server", async () => await (_server?.DisposeAsync() ?? ValueTask.CompletedTask)),
            ("the disposal of the session host", () => Host.DisposeAsync().AsTask()));

        if (_ownsSessions)
        {
            await Sessions.DisposeAsync();
        }

        _loggerFactory.Dispose();
        Logs.Dispose();
    }
}

/// <summary>
/// What a background answers a person's start and a stop with, as the test sets it, and a record of
/// every call.
/// </summary>
/// <param name="events">
/// A queue that several doubles write to, so that a test reads one order across them, or
/// <see langword="null"/>.
/// </param>
internal sealed class FakeBackgroundVerbs(ConcurrentQueue<string>? events = null) : IBackgroundVerbs
{
    /// <summary>The address handed out unless a test says otherwise.</summary>
    public const string DefaultAddress = "http://127.0.0.1:47110/background-tests";

    private readonly ConcurrentQueue<string?> _pages = new();
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _state = (int)BackgroundState.Serving;
    private int _stops;
    private int _holding;

    /// <summary>Every event of every double sharing the queue, in order.</summary>
    public ConcurrentQueue<string> Events { get; } = events ?? new();

    /// <inheritdoc />
    public BackgroundState State
    {
        get => (BackgroundState)Volatile.Read(ref _state);
        set => Volatile.Write(ref _state, (int)value);
    }

    /// <summary>The address <see cref="ShowAsync"/> hands out, or <see langword="null"/> to refuse.</summary>
    public string? Address { get; set; } = DefaultAddress;

    /// <summary>The refusal <see cref="ShowAsync"/> gives when it hands out no address.</summary>
    public string Refusal { get; set; } = "The suite's background refuses to open a page.";

    /// <summary>Whether <see cref="ShowAsync"/> waits for <see cref="Release"/> before it answers, as a hung background does.</summary>
    public bool HoldsShow
    {
        get => Volatile.Read(ref _holding) is not 0;
        set => Volatile.Write(ref _holding, value ? 1 : 0);
    }

    /// <summary>Every page asked for, in order; <see langword="null"/> for the status page.</summary>
    public IReadOnlyList<string?> Pages => [.. _pages];

    public int Stops => Volatile.Read(ref _stops);

    /// <inheritdoc />
    public async Task<(string? Address, string? Refusal)> ShowAsync(string? page)
    {
        _pages.Enqueue(page);
        Events.Enqueue($"show {page ?? "status"}");

        if (HoldsShow)
        {
            try
            {
                await _released.Task.WaitAsync(TestDefaults.InProcessHang);
            }
            catch (TimeoutException failure)
            {
                throw new TimeoutException("Nothing released the suite's held show.", failure);
            }
        }

        return Address is { } address ? (address, null) : (null, Refusal);
    }

    /// <inheritdoc />
    public void Stop()
    {
        _ = Interlocked.Increment(ref _stops);
        Events.Enqueue("stop");
    }

    /// <summary>
    /// What the start of a folder link is answered with. Every link is refused unless the test says
    /// otherwise.
    /// </summary>
    public Func<LinkAsk, Task<LinkAnswer>> Link { get; set; } =
        static _ => Task.FromResult<LinkAnswer>(new LinkAnswer.Refused("The suite's background refuses every folder link."));

    public IReadOnlyList<LinkAsk> Links => [.. _links];

    private readonly ConcurrentQueue<LinkAsk> _links = new();

    /// <inheritdoc />
    public Task<LinkAnswer> LinkAsync(LinkAsk ask)
    {
        _links.Enqueue(ask);
        Events.Enqueue($"link {PageLinks.NameOf(ask.Verb)}");
        return Link(ask);
    }

    /// <summary>Lets a held <see cref="ShowAsync"/> answer.</summary>
    public void Release() => _ = _released.TrySetResult();
}

/// <summary>
/// The Task Scheduler as a person's start and the hooks meet it. It records every call, registers
/// into memory, and starts what the test says a start starts.
/// </summary>
/// <param name="events">
/// A queue that several doubles write to, so that a test reads one order across them, or
/// <see langword="null"/>.
/// </param>
internal sealed class ScriptedLogonTasks(ConcurrentQueue<string>? events = null) : ILogonTasks
{
    /// <summary>Every call, as <c>verb name [argument]</c>, in the order asked.</summary>
    public ConcurrentQueue<string> Events { get; } = events ?? new();

    /// <summary>What each registered name was given.</summary>
    public ConcurrentDictionary<string, string> Registered { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What a run answers in place of the default, which is started for a registered name and not
    /// registered for any other.
    /// </summary>
    public Func<string, string, TaskReport>? RunAnswer { get; set; }

    /// <summary>What a run that started does, as the task's action would: awaited before the run returns.</summary>
    public Func<string, string, Task>? Started { get; set; }

    /// <summary>What happens at the moment a run is asked, before it is answered.</summary>
    public Action<string, string>? Asked { get; set; }

    /// <inheritdoc />
    public Task<TaskReport> RegisterAsync(string name, string definition)
    {
        Events.Enqueue($"register {name}");
        Registered[name] = definition;
        return Task.FromResult(new TaskReport(TaskChange.Registered, $"The task '{name}' is registered."));
    }

    /// <inheritdoc />
    public Task<TaskReport> RegisterMissingAsync(string name, string definition)
    {
        Events.Enqueue($"register {name}");
        _ = Registered.TryAdd(name, definition);
        return Task.FromResult(new TaskReport(TaskChange.Registered, $"The task '{name}' is registered."));
    }

    /// <inheritdoc />
    public Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false)
    {
        Events.Enqueue($"replace {name}");

        if (!Registered.TryGetValue(name, out var before))
        {
            return Task.FromResult(new TaskReport(TaskChange.NotRegistered, $"There is no task '{name}' to replace."));
        }

        Registered[name] = ScratchLogonTasks.IsDisabled(before) ? disabledDefinition : definition;
        return Task.FromResult(new TaskReport(TaskChange.Registered, $"The task '{name}' is registered."));
    }

    /// <inheritdoc />
    public Task<TaskReport> RemoveAsync(string name)
    {
        Events.Enqueue($"remove {name}");

        return Task.FromResult(Registered.TryRemove(name, out _)
            ? new TaskReport(TaskChange.Removed, $"The task '{name}' is removed.")
            : new TaskReport(TaskChange.Absent, $"There was no task '{name}' to remove."));
    }

    /// <inheritdoc />
    public async Task<TaskReport> RunAsync(string name, string argument)
    {
        Events.Enqueue($"run {name} {argument}");
        Asked?.Invoke(name, argument);

        var report = RunAnswer?.Invoke(name, argument)
            ?? (Registered.ContainsKey(name)
                ? new TaskReport(TaskChange.Started, $"The task '{name}' was started with '{argument}'.")
                : new TaskReport(TaskChange.NotRegistered, $"There is no task '{name}' to start."));

        if (report.Change is TaskChange.Started && Started is { } started)
        {
            await started(name, argument);
        }

        return report;
    }
}

/// <summary>
/// One connection to a background's pipe, opened as a relay opens it, and read and written frame by
/// frame with no product type.
/// </summary>
/// <remarks>
/// The framing is the suite's own <see cref="FrameChannel"/>, so that a mistake the product makes
/// on both sides cannot pass for correct. Only the open is the product's.
/// </remarks>
internal sealed class BackgroundPipeClient : IDisposable
{
    private readonly FileStream _stream;
    private readonly FrameChannel _channel;
    private readonly HashSet<string> _announced = [with(StringComparer.Ordinal)];
    private int _requests;
    private int _disposed;

    private BackgroundPipeClient(SafeFileHandle handle)
    {
        try
        {
            _stream = new FileStream(handle, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);
        }
        catch
        {
            // The stream never took the handle, so nothing else will close it.
            handle.Dispose();
            throw;
        }

        _channel = new FrameChannel(_stream, _stream);
    }

    /// <summary>
    /// Opens the client end of a background's pipe, and tries again while every instance is busy.
    /// </summary>
    public static async Task<BackgroundPipeClient> ConnectAsync(string pipeName)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            var handle = NamedPipes.OpenClient(pipeName, out var error, out _);

            try
            {
                if (!handle.IsInvalid)
                {
                    var owned = handle;

                    // The client owns it from here, and closes it on every path.
                    handle = null;
                    Patience.WaitedFor("a free instance of a background's pipe", waited.Elapsed);

                    return new BackgroundPipeClient(owned);
                }
            }
            finally
            {
                handle?.Dispose();
            }

            // A hang detector: the listener makes its next instance right after it accepts one, so
            // a busy name is soon free.
            if (error is not NamedPipes.ErrorPipeBusy || waited.Elapsed > TestDefaults.InProcessHang)
            {
                throw new IOException($"No background serves '{pipeName}': Win32 error {error.ToString(CultureInfo.InvariantCulture)}, after {Patience.Seconds(waited.Elapsed)}.");
            }

            await Task.Delay(ProcessBounds.PipeBusyRetry);
        }
    }

    /// <summary>A relay's greeting, with every member the relay engine writes.</summary>
    public static string Hello(string build, string? dataRoot, DateTimeOffset idleAt) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = RelayWire.IdPrefix + "hello",
        ["method"] = RelayProtocol.Hello,
        ["params"] = new JsonObject
        {
            ["build"] = build,
            ["relayPid"] = 4242,
            ["clientPid"] = ClientPid,
            ["client"] = new JsonObject { ["name"] = ClientName, ["version"] = ClientVersion },
            ["reconnect"] = nameof(RelayReconnect.McpReconnect),
            ["folder"] = Folder,
            ["dataRoot"] = dataRoot,
            ["idleAt"] = RelayWire.Instant(idleAt),
        },
    }.ToJsonString();

    public const int ClientPid = 2424;

    public const string ClientName = "claude-code";

    public const string ClientVersion = "2.1.290";

    public const string Folder = @"C:\Projects\BackgroundTests";

    /// <summary>
    /// Whether every result that the background announced counts as received once the test has read it, as
    /// when a relay's client still waits for it. Otherwise the test says what became of each itself.
    /// </summary>
    public bool ReceivesResults { get; set; } = true;

    /// <summary>What a relay says of an answer that the background announced as a kept result. The id is JSON.</summary>
    /// <param name="id">The request.</param>
    /// <param name="received">Whether the client got the answer.</param>
    /// <param name="read">The number of the last message that the relay had read from its client by then, or <see langword="null"/> to say none.</param>
    public static string ResultReceived(string id, bool received, long? read = null) =>
        "{\"jsonrpc\":\"2.0\",\"method\":\"browserai/result-received\",\"params\":{\"requestId\":" + id + ",\"received\":" + (received ? "true" : "false") + (read is { } last ? ",\"read\":" + last.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty) + "}}";

    /// <summary>Writes one frame, given without its newline.</summary>
    public Task SendAsync(string json) =>
        WithinTheHangLimitAsync($"room in the pipe for {json}", async hang =>
        {
            await _channel.WriteFrameAsync(json, hang);
            return true;
        });

    /// <summary>
    /// Bounds one read or write. A bare cancellation says neither what was awaited nor for how long, so it becomes a
    /// sentence that does.
    /// </summary>
    private static async Task<T> WithinTheHangLimitAsync<T>(string what, Func<CancellationToken, Task<T>> exchange)
    {
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        var waited = Stopwatch.StartNew();

        try
        {
            return await exchange(hang.Token);
        }
        catch (OperationCanceledException) when (hang.IsCancellationRequested)
        {
            throw new TimeoutException($"{Patience.RanOut(what, waited.Elapsed, TestDefaults.InProcessHang)}.");
        }
    }

    /// <summary>Writes part of a frame: the text as it is, with no newline.</summary>
    public Task SendPartAsync(string text) =>
        WithinTheHangLimitAsync($"room in the pipe for {text}", async hang =>
        {
            await _stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(text), hang);
            await _stream.FlushAsync(hang);
            return true;
        });

    /// <summary>
    /// Reads the next frame, and throws when the background closed the connection. The announcement of a kept
    /// result is taken in here, and answered when the result has been read.
    /// </summary>
    /// <param name="what">What the caller waits for, for the sentence of a read that found nothing in time.</param>
    public async Task<WireFrame> NextAsync(string what = "the background's next message")
    {
        while (true)
        {
            var frame = await WithinTheHangLimitAsync(what, _channel.ReadFrameAsync) is { } read
                ? new WireFrame(read)
                : throw new InvalidOperationException("The background closed this connection with no further frame.");

            if (frame.Method is RelayProtocol.KeptResult)
            {
                _ = _announced.Add(frame.Params!["requestId"]!.ToJsonString());
                continue;
            }

            if (frame.Method is null && frame.Json["id"]?.ToJsonString() is { } id && _announced.Remove(id) && ReceivesResults)
            {
                await SendAsync(ResultReceived(id, received: true));
            }

            return frame;
        }
    }

    /// <summary>
    /// Reads frames until one answers the request with this id, and returns the ones before it as
    /// well.
    /// </summary>
    public async Task<(WireFrame Answer, List<WireFrame> Before)> AnswerToAsync(string id)
    {
        var before = new List<WireFrame>();

        while (true)
        {
            var frame = await NextAsync($"the background's answer to {id}");

            if (frame.Method is null && string.Equals(frame.IdText, id, StringComparison.Ordinal))
            {
                return (frame, before);
            }

            before.Add(frame);
        }
    }

    /// <summary>
    /// Sends a request and reads up to its answer. A tool call that answers <c>still_running</c>, as any call can on a busy
    /// PC, is followed to its own result; a test about that answer uses <see cref="SendAsync"/> and <see cref="AnswerToAsync"/>.
    /// </summary>
    public async Task<WireFrame> RequestAsync(string method, JsonObject? parameters)
    {
        var began = Stopwatch.StartNew();
        var answer = await askAsync(parameters);

        while (method is "tools/call" && StillRunning.Under(answer.Json) is { } call)
        {
            if (began.Elapsed > TestDefaults.BrowserHang)
            {
                throw new TimeoutException($"'{method}' still ran {TestDefaults.BrowserHang.TotalMinutes:F0} minutes after its first answer: {answer.Text}");
            }

            StillRunning.FollowedAgain((string?)parameters?["name"] ?? method, began.Elapsed);
            answer = await askAsync(StillRunning.Fetching(call, parameters));
        }

        return answer;

        async Task<WireFrame> askAsync(JsonObject? asked)
        {
            var id = $"suite-{Interlocked.Increment(ref _requests).ToString(CultureInfo.InvariantCulture)}";

            await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = asked }.ToJsonString());

            return (await AnswerToAsync(id)).Answer;
        }
    }

    /// <summary>Asks the MCP server behind the link for a sign of life. It has then taken everything sent before this.</summary>
    public Task<WireFrame> PingAsync() => RequestAsync("ping", []);

    /// <summary>
    /// The handshake a relay replays for its client: <c>initialize</c>, its answer, and
    /// <c>notifications/initialized</c>.
    /// </summary>
    public async Task<WireFrame> InitializeAsync()
    {
        var answer = await RequestAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = TestDefaults.CallerProtocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = ClientName, ["version"] = ClientVersion },
        });

        await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        return answer;
    }

    /// <summary>
    /// Whether the background has closed this connection with nothing more written.
    /// </summary>
    public async Task<bool> ClosedAsync()
    {
        try
        {
            return await WithinTheHangLimitAsync("the end of a connection that the background closes", _channel.ReadFrameAsync) is null;
        }
        catch (IOException)
        {
            // A pipe whose server end has gone reads as broken, which is closed.
            return true;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        _channel.Dispose();
        _stream.Dispose();
    }
}

/// <summary>A background's record written by hand, in the shape the background writes.</summary>
/// <remarks>
/// A background that is gone is this process's pid with a creation time it never had. Windows gives
/// pids out again, so that is what the record of an ended process looks like.
/// </remarks>
internal static class HandWrittenRecord
{
    public static DateTimeOffset StartedAt { get; } = new(2026, 10, 9, 6, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Writes a record. What is <see langword="null"/> is left out, except the build, which is then
    /// the rig's own.
    /// </summary>
    public static async Task WriteAsync(string path, int processId, long createdFileTime, string? ended = null, int? exitCode = null, DateTimeOffset? exitedAt = null, string? build = null, long? signedInAt = null)
    {
        var record = new JsonObject
        {
            ["pid"] = processId,
            ["created"] = createdFileTime,
            ["startedAt"] = StartedAt.ToString("O", CultureInfo.InvariantCulture),
            ["build"] = build ?? BackgroundServerRig.Build,
            ["image"] = @"C:\Users\someone\BrowserAI\current\BrowserAI.exe",
        };

        if (signedInAt is { } signedIn)
        {
            record["signedInAt"] = signedIn;
        }

        if (ended is not null)
        {
            record["ended"] = ended;
            record["endedAt"] = StartedAt.AddHours(1).ToString("O", CultureInfo.InvariantCulture);
        }

        if (exitCode is { } code)
        {
            record["exitCode"] = code;
        }

        if (exitedAt is { } at)
        {
            record["exitedAt"] = at.ToString("O", CultureInfo.InvariantCulture);
        }

        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, record.ToJsonString(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// Writes the record of a background that is gone and recorded no clean end: a crash.
    /// </summary>
    public static async Task GoneAsync(string path, int? exitCode = null, DateTimeOffset? exitedAt = null, long? signedInAt = null) =>
        await WriteAsync(path, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess() - 1, ended: null, exitCode, exitedAt, build: null, signedInAt);
}
