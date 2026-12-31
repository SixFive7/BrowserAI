// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The session host in this process: one <see cref="SessionHost"/> over a rig's session
/// doubles, and any number of client connections. Each connection has its own pipes, server
/// and proxy, as in the host's own accept loop, and ends as when a relay dies: its pipe
/// closes.
/// </summary>
internal sealed class SessionHostRig : IAsyncDisposable
{
    private readonly List<HostConnection> _connections = [];
    private readonly SessionEnvironment _environment;
    private readonly ILoggerFactory _loggerFactory;
    private int _clients;
    private int _disposed;

    private SessionHostRig(
        SessionHost host,
        SessionEnvironment environment,
        RigSessionEnvironment sessions,
        ILoggerFactory loggerFactory,
        CapturingLoggerProvider logs)
    {
        Host = host;
        _environment = environment;
        Sessions = sessions;
        _loggerFactory = loggerFactory;
        Logs = logs;
    }

    public SessionHost Host { get; }

    public RigSessionEnvironment Sessions { get; }

    /// <summary>Everything the product logged.</summary>
    public CapturingLoggerProvider Logs { get; }

    /// <summary>Starts a host over a rig's sessions, which the caller owns and disposes after this.</summary>
    /// <param name="sessions">The rig's sessions.</param>
    /// <param name="change">
    /// Changes the environment the host gets, for a test that needs a member the rig does not set, or
    /// <see langword="null"/> for the rig's own.
    /// </param>
    public static Task<SessionHostRig> StartAsync(RigSessionEnvironment sessions, Func<SessionEnvironment, SessionEnvironment>? change = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        var logs = new CapturingLoggerProvider();
        var loggerFactory = LoggerFactory.Create(builder =>
        {
            _ = builder.SetMinimumLevel(LogLevel.Trace);
            _ = builder.AddProvider(new TUnitLoggerProvider());
            _ = builder.AddProvider(logs);
        });

        sessions.CaptureSessionRecordsInto(logs);

        var environment = change?.Invoke(sessions.Environment) ?? sessions.Environment;

        return Task.FromResult(new SessionHostRig(SessionHost.Create(loggerFactory, environment), environment, sessions, loggerFactory, logs));
    }

    /// <summary>
    /// A new client connection that has done its handshake and asked for the tool list.
    /// <paramref name="folder"/> is where the client runs.
    /// </summary>
    public async Task<HostConnection> ConnectAsync(string? clientName = null, string? folder = null)
    {
        var number = Interlocked.Increment(ref _clients);
        var hop = new PipeDuplex($"caller hop {number} (test client ↔ session host)");

        // All three go into the HostConnection below, whose EndAsync disposes them.
#pragma warning disable CA2000
        var transport = new PipeServerTransport(DuplexStream.ServerEndOf(hop), hop.Name, _loggerFactory);

        // A pid of its own, so that a refusal that names the client shows which one it means.
        var connection = new CallerConnection(clientProcessId: 70000 + number) { Folder = folder };
        var proxy = Host.Accept(connection);
        var server = McpServer.Create(transport, proxy.ServerOptions().WithTheListOfARelay(_environment), _loggerFactory);
        var serving = server.RunAsync(CancellationToken.None);
        var client = new RawPipeClient(hop);
#pragma warning restore CA2000

        var opened = new HostConnection(hop, transport, proxy, server, serving, client, Sessions.Clock);

        lock (_connections)
        {
            _connections.Add(opened);
        }

        _ = await client.InitializeAsync(TestDefaults.CallerProtocolVersion, clientName ?? $"rig-client-{number}");
        _ = await client.RoundTripAsync("tools/list", new JsonObject());

        return opened;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        List<HostConnection> open;

        lock (_connections)
        {
            open = [.. _connections];
        }

        foreach (var connection in open)
        {
            await connection.EndAsync();
        }

        _ = await RigEnd.RunAsync("The rig of a session host", Sessions.Clock, ("the disposal of the session host", () => Host.DisposeAsync().AsTask()));

        _loggerFactory.Dispose();
        Logs.Dispose();
    }
}

/// <summary>One client connection to a <see cref="SessionHostRig"/>.</summary>
internal sealed class HostConnection(
    PipeDuplex hop,
    PipeServerTransport transport,
    BrowserProxy proxy,
    McpServer server,
    Task serving,
    RawPipeClient client,
    ManualClock? clock)
{
    private int _ended;

    /// <summary>The test's client on this connection.</summary>
    public RawPipeClient Client { get; } = client;

    /// <summary>The proxy that answers it.</summary>
    public BrowserProxy Proxy { get; } = proxy;

    /// <summary>Calls one tool and returns its result.</summary>
    public Task<JsonObject> CallAsync(string tool, JsonObject arguments) =>
        ToolCalls.CallAsync(Client, tool, arguments);

    /// <summary>Ends the connection as when a relay dies, and waits until the proxy has let go of its sessions.</summary>
    public async Task EndAsync()
    {
        if (Interlocked.Exchange(ref _ended, 1) is not 0)
        {
            return;
        }

        _ = await RigEnd.RunAsync(
            "A client's connection to a session host",
            clock,
            ("the end of the caller's pipe", hop.CompleteWritersAsync),

            // The server ends because its input closed. How it ended is not the subject.
            ("the end of the server's task, which waits for each call that runs", async () => await serving.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing)),
            ("the disposal of the server", () => server.DisposeAsync().AsTask()),
            ("the disposal of the server's transport", () => transport.DisposeAsync().AsTask()),
            ("the disposal of the proxy", () => Proxy.DisposeAsync().AsTask()),
            ("the disposal of the client", () => Client.DisposeAsync().AsTask()));
    }
}
