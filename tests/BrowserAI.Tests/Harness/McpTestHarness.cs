// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Protocol;
using BrowserAI.Proxy;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The rig inside the test process: a test client, BrowserAI, and a fake child for each session,
/// connected by pipes. No other process is started.
/// </summary>
/// <remarks>
/// <para>
/// The disposal cancels the server's token, closes both ends of the caller's hop, waits for the
/// server task, and then disposes from the top down. Closing the hop is needed besides the
/// cancellation, because <see cref="StdioChannel.Over(Stream, Stream)"/> does not own the streams
/// it is given and nothing else closes them.
/// </para>
/// <para>
/// The disposal throws when something is still alive after it, so no test can leave a pipe open
/// unseen. When a test has already failed, that exception hides the test's own.
/// </para>
/// </remarks>
internal sealed class McpTestHarness : IAsyncDisposable
{
    private readonly List<PipeDuplex> _hops = [];
    private readonly CancellationTokenSource _stopping;
    private readonly ILoggerFactory _loggerFactory;
    private readonly PipeDuplex? _callerHop;
    private readonly PipeDuplex? _childHop;
    private readonly FakePlaywrightChild? _directChild;
    private readonly BrowserProxy? _proxy;
    private readonly McpServer? _server;
    private readonly DirectStdioServerTransport? _serverTransport;
    private readonly Task _serverTask;
    private readonly RigSessionEnvironment? _sessions;

    private int _disposed;
    private bool _serverTaskDoneBeforeDispose;

    private McpTestHarness(Parts parts)
    {
        _stopping = parts.Stopping;
        _loggerFactory = parts.LoggerFactory;
        _childHop = parts.ChildHop;
        _directChild = parts.Child;
        _callerHop = parts.CallerHop;
        _proxy = parts.Proxy;
        _server = parts.Server;
        _serverTransport = parts.ServerTransport;
        _serverTask = parts.ServerTask;
        _sessions = parts.Sessions;

        Logs = parts.Logs;
        Session = parts.Session;
        Client = parts.Client;

        if (parts.CallerHop is not null)
        {
            _hops.Add(parts.CallerHop);
        }

        if (parts.ChildHop is not null)
        {
            _hops.Add(parts.ChildHop);
        }
    }

    public RawPipeClient Client { get; }

    /// <summary>
    /// The tool list this server answers, for a test of a refusal that names every tool. Asking for
    /// it marks the connection as one that has listed, so a test of the refusal of a stale list
    /// asks after the refusal.
    /// </summary>
    public async Task<BrowserAI.Sessions.ToolSignatures> ListedToolsAsync() =>
        BrowserAI.Sessions.ToolSignatures.From(await Client.RoundTripAsync("tools/list", new System.Text.Json.Nodes.JsonObject()));

    /// <summary>
    /// The double that a <c>tools/call</c> reaches: the first session's child, or the one double of
    /// a rig without a BrowserAI. It throws when there is neither.
    /// </summary>
    public FakePlaywrightChild Child =>
        _sessions?.SessionChildren is [var first, ..] ? first
        : _directChild ?? throw new InvalidOperationException("This rig has opened no session, so there is no child double to read.");

    /// <summary>
    /// The list this rig's BrowserAI answers <c>tools/list</c> with, before its own changes to it.
    /// The product has that list in its binary. It throws in a rig without a BrowserAI.
    /// </summary>
    public string ToolsList =>
        _sessions?.ToolsList ?? throw new InvalidOperationException("This rig speaks straight to the double; there is no BrowserAI in it.");

    /// <summary>
    /// The session this rig opened for its tests, or <see langword="null"/> when it opened none.
    /// </summary>
    public string? Session { get; }

    /// <summary>Everything the product logged during this test.</summary>
    public CapturingLoggerProvider Logs { get; }

    /// <summary>
    /// The product object, for a test of the options it gives the server. It throws in a rig
    /// without a BrowserAI.
    /// </summary>
    public BrowserProxy Proxy =>
        _proxy ?? throw new InvalidOperationException("This rig speaks straight to the double; there is no proxy in it.");

    /// <summary>
    /// What the proxy's sessions say of themselves, as <c>SessionManager.Held</c> answers the page.
    /// </summary>
    /// <remarks>
    /// A test of the idle close reads <c>IdleCloseAt</c> here, which is empty while a call holds
    /// the countdown, to know when it may move the clock. The session manager is read by
    /// reflection, so that the product needs no member for a test.
    /// </remarks>
    public IReadOnlyList<BrowserAI.Coordination.HeldSession> HeldSessions()
    {
        var field = typeof(BrowserProxy).GetField("_sessions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("BrowserProxy keeps no _sessions field any more, so the rig cannot read what its sessions say of themselves.");

        return ((BrowserAI.Sessions.SessionManager)field.GetValue(Proxy)!).Held();
    }

    /// <summary>
    /// The whole chain: a test client, BrowserAI, and a fake child for each session.
    /// </summary>
    /// <param name="configure">
    /// Sets up each session's double before it starts. Only for a rig that makes its own sessions.
    /// </param>
    /// <param name="sessions">
    /// The environment to open sessions in, or <see langword="null"/> for one of the rig's own.
    /// </param>
    /// <param name="listsBeforeCalling">
    /// Whether the client asks for the tool list before its first call, as a real client does.
    /// <see langword="false"/> gives a connection whose list came from an earlier server. It then
    /// opens no session either, because that is a call and would use up the one refusal.
    /// </param>
    /// <param name="clientName">
    /// What the client calls itself in <c>clientInfo.name</c>, or <see langword="null"/> for the
    /// rig's own name.
    /// </param>
    /// <param name="toolsList">
    /// The list BrowserAI and each double answer with, or <see langword="null"/> for the double's
    /// own two tools. Only for a rig that makes its own sessions.
    /// </param>
    /// <param name="minimumLevel">
    /// The level the rig's server logs at. At <see cref="LogLevel.Trace"/>, which the product never
    /// uses, the SDK writes out each message for its log before it sends it, so an answer that .NET
    /// cannot write out fails there.
    /// </param>
    public static async Task<McpTestHarness> ThroughTheProxyAsync(
        Action<FakePlaywrightChild>? configure = null,
        RigSessionEnvironment? sessions = null,
        bool listsBeforeCalling = true,
        string? clientName = null,
        string? toolsList = null,
        LogLevel minimumLevel = LogLevel.Trace)
    {
        if (sessions is not null && (configure is not null || toolsList is not null))
        {
            throw new ArgumentException(
                "A rig handed its sessions programs their doubles and their list where they were built: pass configure and toolsList to RigSessionEnvironment.Create.",
                nameof(sessions));
        }

        var logs = new CapturingLoggerProvider();
        var loggerFactory = NewLoggerFactory(logs, minimumLevel);
        var stopping = new CancellationTokenSource();

        BrowserProxy? proxy = null;
        DirectStdioServerTransport? serverTransport = null;
        McpServer? server = null;
        var sessionEnvironment = sessions ?? await RigSessionEnvironment.CreateAsync(configure, toolsList: toolsList);

        // Before the first session opens. A session's records go to a log of their own, and the
        // tests read them in Logs with the rest.
        sessionEnvironment.CaptureSessionRecordsInto(logs);

        try
        {
            proxy = BrowserProxy.Create(loggerFactory, sessionEnvironment.Environment);

            var callerHop = new PipeDuplex("caller hop (test client ↔ BrowserAI)");

            serverTransport = new DirectStdioServerTransport(
                StdioChannel.Over(callerHop.ServerReads, callerHop.ServerWrites),
                loggerFactory);

            server = McpServer.Create(serverTransport, proxy.ServerOptions(), loggerFactory);

            var serverTask = server.RunAsync(stopping.Token);
            var client = new RawPipeClient(callerHop);

            _ = await client.InitializeAsync(TestDefaults.CallerProtocolVersion, clientName);

            // A tools/call before any tools/list is refused once, so a rig that did not list would
            // get that refusal on its own browserai_init. StaleToolListTests passes false to test
            // the refusal.
            if (listsBeforeCalling)
            {
                _ = await client.RoundTripAsync("tools/list", new System.Text.Json.Nodes.JsonObject());
            }

            // One session for the tests to use, because every tool call needs one. It makes a
            // folder, a lock and a log in the suite's scratch folder.
            var session = listsBeforeCalling && sessionEnvironment.CanOpenSessions && sessionEnvironment.OpensDefaultSession
                ? await OpenDefaultSessionAsync(client, sessionEnvironment)
                : null;

            return new McpTestHarness(new Parts
            {
                Stopping = stopping,
                LoggerFactory = loggerFactory,
                Logs = logs,
                CallerHop = callerHop,
                Client = client,
                Proxy = proxy,
                Server = server,
                ServerTransport = serverTransport,
                ServerTask = serverTask,
                Sessions = sessionEnvironment,
                Session = session,
            });
        }
        catch
        {
            if (server is not null)
            {
                await server.DisposeAsync();
            }

            if (serverTransport is not null)
            {
                await serverTransport.DisposeAsync();
            }

            if (proxy is not null)
            {
                await proxy.DisposeAsync();
            }

            await sessionEnvironment.DisposeAsync();
            stopping.Dispose();
            loggerFactory.Dispose();
            throw;
        }
    }

    /// <summary>
    /// A test client that speaks straight to a fake child, without BrowserAI. It shows what the
    /// double itself does, so that a difference in the whole chain is known to be BrowserAI's.
    /// </summary>
    public static async Task<McpTestHarness> DirectToTheChildAsync(Action<FakePlaywrightChild>? configure = null)
    {
        var logs = new CapturingLoggerProvider();
        var loggerFactory = NewLoggerFactory(logs);
        var stopping = new CancellationTokenSource();

        var childHop = new PipeDuplex("child hop (test client ↔ fake child)");
        var child = new FakePlaywrightChild(childHop);
        configure?.Invoke(child);
        child.Start();

        var client = new RawPipeClient(childHop);

        try
        {
            _ = await client.InitializeAsync(TestDefaults.CallerProtocolVersion);
        }
        catch
        {
            await child.DisposeAsync();
            await client.DisposeAsync();
            stopping.Dispose();
            loggerFactory.Dispose();
            throw;
        }

        return new McpTestHarness(new Parts
        {
            Stopping = stopping,
            LoggerFactory = loggerFactory,
            Logs = logs,
            ChildHop = childHop,
            Child = child,
            Client = client,
            ServerTask = Task.CompletedTask,
        });
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // 1. Cancel the server's token. That ends the server task and closes nothing.
        await _stopping.CancelAsync();

        // 2. Close both ends of the caller's hop. The end of its input also ends the server task.
        if (_callerHop is not null)
        {
            await _callerHop.CompleteWritersAsync();
        }

        // 3. Wait for the server task.
        try
        {
            await _serverTask.WaitAsync(TestDefaults.InProcessHang);
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // A server task that failed is reported by the check at the end.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        // Read before anything is disposed, because disposing the server ends its task too.
        _serverTaskDoneBeforeDispose = _serverTask.IsCompleted;

        // 4. The server, its transport and then the proxy, which ends each session's child.
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        if (_serverTransport is not null)
        {
            await _serverTransport.DisposeAsync();
        }

        if (_proxy is not null)
        {
            await _proxy.DisposeAsync();
        }

        // After the proxy, whose disposal ends every session. This closes the pipes that their
        // children were on.
        if (_sessions is not null)
        {
            await _sessions.DisposeAsync();
        }

        if (_childHop is not null)
        {
            await _childHop.CompleteWritersAsync();
        }

        if (_directChild is not null)
        {
            await _directChild.DisposeAsync();
        }

        await Client.DisposeAsync();

        // 5. The log providers last, so that what is logged on the way down is still kept.
        _loggerFactory.Dispose();
        Logs.Dispose();
        _stopping.Dispose();

        var faults = WhatIsStillLive();

        if (faults.Count is not 0)
        {
            throw new InvalidOperationException(
                $"The rig left something live after teardown:{Environment.NewLine}{string.Join(Environment.NewLine, faults)}");
        }
    }

    private List<string> WhatIsStillLive()
    {
        var faults = new List<string>();

        faults.AddRange(_hops.Select(hop => hop.WhatIsStillLive()).OfType<string>());

        if (_sessions is not null)
        {
            faults.AddRange(_sessions.WhatIsStillLive());
        }

        // Both conditions. On a busy machine the task may only not have been scheduled yet before
        // the disposal, and that is no leak. A task that is still running after everything was
        // disposed is one.
        if (!_serverTaskDoneBeforeDispose && !_serverTask.IsCompleted)
        {
            faults.Add(
                "the MCP server task was still running when dispose began AND is still running after it: cancelling the token and completing the caller hop's writers did not end it, and neither did disposing everything below it");
        }

        if (_directChild is { HasStopped: false })
        {
            faults.Add("the fake child's read loop is still running");
        }

        return faults;
    }

    private static ILoggerFactory NewLoggerFactory(CapturingLoggerProvider logs, LogLevel minimumLevel = LogLevel.Trace) =>
        LoggerFactory.Create(builder =>
        {
            _ = builder.SetMinimumLevel(minimumLevel);
            _ = builder.AddProvider(new TUnitLoggerProvider());
            _ = builder.AddProvider(logs);
        });

    /// <summary>What a rig is made of.</summary>
    private sealed class Parts
    {
        public required CancellationTokenSource Stopping { get; init; }

        public required ILoggerFactory LoggerFactory { get; init; }

        public required CapturingLoggerProvider Logs { get; init; }

        public PipeDuplex? ChildHop { get; init; }

        public FakePlaywrightChild? Child { get; init; }

        public required RawPipeClient Client { get; init; }

        public required Task ServerTask { get; init; }

        public PipeDuplex? CallerHop { get; init; }

        public BrowserProxy? Proxy { get; init; }

        public McpServer? Server { get; init; }

        public DirectStdioServerTransport? ServerTransport { get; init; }

        public RigSessionEnvironment? Sessions { get; init; }

        public string? Session { get; init; }
    }

    /// <summary>Opens the session that the tests of this rig use.</summary>
    private static async Task<string> OpenDefaultSessionAsync(RawPipeClient client, RigSessionEnvironment sessions)
    {
        var directory = Path.Combine(sessions.Root, "rig-session");

        var answer = await client.RoundTripAsync("tools/call", new System.Text.Json.Nodes.JsonObject
        {
            ["name"] = "browserai_init",
            ["arguments"] = new System.Text.Json.Nodes.JsonObject
            {
                ["directory"] = directory,

                // The rig says whether it is visible. With a real child, a visible session is a
                // browser window that takes the developer's focus.
                ["headed"] = sessions.DefaultSessionHeaded,
                ["purpose"] = "the in-process rig's own session",
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = sessions.DefaultSessionHeaded ? 60 : 10,
            },
        });

        if ((bool?)answer["isError"] is true)
        {
            throw new InvalidOperationException(
                "The rig could not open its default session, so no tools/call in this layer can reach a child: "
                + string.Concat((answer["content"]?.AsArray() ?? [])
                    .Select(block => (string?)block?["text"] ?? string.Empty)));
        }

        return directory;
    }
}
