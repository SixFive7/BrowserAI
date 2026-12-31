// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The rig inside the test process: a test client, BrowserAI, and a fake child for each session,
/// connected by pipes. No other process is started. A relay answers the client's <c>tools/list</c>
/// in the product, and <see cref="RelayToolList"/> does it here.
/// </summary>
/// <remarks>
/// <para>
/// The disposal cancels the server's token, closes both ends of the caller's hop, waits for the
/// server task, and then disposes from the top down.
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
    private readonly SessionHost? _host;
    private readonly BrowserProxy? _proxy;
    private readonly McpServer? _server;
    private readonly PipeServerTransport? _serverTransport;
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
        _host = parts.Host;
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
    /// The tool list this server answers, for a test of a refusal that names every tool.
    /// </summary>
    public async Task<ToolSignatures> ListedToolsAsync() =>
        ToolSignatures.From(await Client.RoundTripAsync("tools/list", new System.Text.Json.Nodes.JsonObject()));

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
    /// What holds the sessions. A test that ends BrowserAI disposes it. It throws in a rig without
    /// a BrowserAI.
    /// </summary>
    public SessionHost Host =>
        _host ?? throw new InvalidOperationException("This rig speaks straight to the double; there is no BrowserAI in it.");

    /// <summary>
    /// The product object that answers the client, for a test of the options it gives the server.
    /// It throws in a rig without a BrowserAI.
    /// </summary>
    public BrowserProxy Proxy =>
        _proxy ?? throw new InvalidOperationException("This rig speaks straight to the double; there is no proxy in it.");

    /// <summary>
    /// The server the client is answered through, for a test that hands over a call itself. It throws in a
    /// rig without a BrowserAI.
    /// </summary>
    public McpServer Server =>
        _server ?? throw new InvalidOperationException("This rig speaks straight to the double; there is no server in it.");

    /// <summary>
    /// The whole chain: a test client, BrowserAI, and a fake child for each session.
    /// </summary>
    /// <param name="configure">
    /// Sets up each session's double before it starts. Only for a rig that makes its own sessions.
    /// </param>
    /// <param name="sessions">
    /// The environment to open sessions in, or <see langword="null"/> for one of the rig's own.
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

        SessionHost? host = null;
        BrowserProxy? proxy = null;
        PipeServerTransport? serverTransport = null;
        McpServer? server = null;
        var sessionEnvironment = sessions ?? await RigSessionEnvironment.CreateAsync(configure, toolsList: toolsList);

        // Before the first session opens. A session's records go to a log of their own, and the
        // tests read them in Logs with the rest.
        sessionEnvironment.CaptureSessionRecordsInto(logs);

        try
        {
            host = SessionHost.Create(loggerFactory, sessionEnvironment.Environment);
            proxy = host.Accept(new CallerConnection());

            var callerHop = new PipeDuplex("caller hop (test client ↔ BrowserAI)");

            serverTransport = new PipeServerTransport(DuplexStream.ServerEndOf(callerHop), callerHop.Name, loggerFactory);

            server = McpServer.Create(serverTransport, proxy.ServerOptions().WithTheListOfARelay(sessionEnvironment.Environment), loggerFactory);

            var serverTask = server.RunAsync(stopping.Token);
            var client = new RawPipeClient(callerHop);

            _ = await client.InitializeAsync(TestDefaults.CallerProtocolVersion, clientName);

            // As a real client does before its first call.
            _ = await client.RoundTripAsync("tools/list", new System.Text.Json.Nodes.JsonObject());

            // One session for the tests to use, because every tool call needs one. It makes a
            // folder, a lock and a log in the suite's scratch folder.
            var session = sessionEnvironment.CanOpenSessions && sessionEnvironment.OpensDefaultSession
                ? await OpenDefaultSessionAsync(client, sessionEnvironment)
                : null;

            return new McpTestHarness(new Parts
            {
                Stopping = stopping,
                LoggerFactory = loggerFactory,
                Logs = logs,
                CallerHop = callerHop,
                Client = client,
                Host = host,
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

            if (host is not null)
            {
                await host.DisposeAsync();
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

        var ended = await RigEnd.RunAsync(
            "The rig of a client, BrowserAI and its children",
            _sessions?.Clock,

            // 1. Cancel the server's token. That ends the server task and closes nothing.
            ("the cancelled token of the server", _stopping.CancelAsync),

            // 2. Close both ends of the caller's hop. The end of its input also ends the server task.
            ("the end of the caller's pipe", async () => await (_callerHop?.CompleteWritersAsync() ?? Task.CompletedTask)),

            // 3. The server task. Whether it ended is read before anything is disposed, because disposing the server
            // ends its task too.
            ("the end of the server's task, which waits for each call that runs", theServerTaskEndsAsync),

            // 4. The server, its transport, and then the host, which ends each session's child as when
            // BrowserAI ends. The proxy comes after it: before it, it would let its sessions go as when
            // a client leaves.
            ("the disposal of the server", () => EndAsync(_server)),
            ("the disposal of the server's transport", () => EndAsync(_serverTransport)),
            ("the disposal of the session host", () => EndAsync(_host)),
            ("the disposal of the proxy", () => EndAsync(_proxy)));

        // After the host, whose disposal ends every session. This closes the pipes that their
        // children were on. It is outside the steps because it has steps and a limit of its own.
        if (ended)
        {
            await EndAsync(_sessions);
        }

        ended = ended && await RigEnd.RunAsync(
            "The rig of a client, BrowserAI and its children",
            _sessions?.Clock,
            ("the end of the child's pipe", async () => await (_childHop?.CompleteWritersAsync() ?? Task.CompletedTask)),
            ("the disposal of the fake child", () => EndAsync(_directChild)),
            ("the disposal of the client", () => EndAsync(Client)));

        // 5. The log providers last, so that what is logged on the way down is still kept.
        _loggerFactory.Dispose();
        Logs.Dispose();
        _stopping.Dispose();

        // A rig that did not come apart has said so, and everything in it is live.
        if (ended && WhatIsStillLive() is { Count: > 0 } faults)
        {
            RigEnd.Report($"The rig left something live after teardown:{Environment.NewLine}{string.Join(Environment.NewLine, faults)}");
        }

        async Task theServerTaskEndsAsync()
        {
            await _serverTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _serverTaskDoneBeforeDispose = true;
        }
    }

    private static async Task EndAsync(IAsyncDisposable? part)
    {
        if (part is not null)
        {
            await part.DisposeAsync();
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

        public SessionHost? Host { get; init; }

        public BrowserProxy? Proxy { get; init; }

        public McpServer? Server { get; init; }

        public PipeServerTransport? ServerTransport { get; init; }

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
                + TextOf(answer));
        }

        return directory;
    }
}
