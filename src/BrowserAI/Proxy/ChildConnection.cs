// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Protocol;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Proxy;

/// <summary>One <c>@playwright/mcp</c> child: the SDK client, the transport its raw bytes are read from, and the request ids BrowserAI gives.</summary>
/// <remarks>
/// Each session has one. The ids are BrowserAI's own, because an answer's bytes are kept under the id. When the caller
/// cancels, the SDK (from 2.4.0) sends the child <c>notifications/cancelled</c> with that id; sending it here too would
/// make it two.
/// </remarks>
internal sealed class ChildConnection : IAsyncDisposable
{
    private readonly McpClient _client;
    private readonly ChildLink _link;
    private readonly ILogger _logger;
    private readonly IAsyncDisposable _progressRelay;
    private readonly string _idPrefix;

    /// <summary>How many processes the job held right after the handshake, before any browser: node and the console host Windows puts beside it.</summary>
    private readonly int _ownProcesses;

    /// <summary>Set once the child has ended, for a second caller of <see cref="DisposeAsync"/>.</summary>
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private long _requests;
    private int _disposed;

    private ChildConnection(
        McpClient client,
        ChildLink link,
        ILogger logger,
        string idPrefix,
        Func<JsonRpcNotification, CancellationToken, ValueTask> relay)
    {
        _client = client;
        _link = link;
        _logger = logger;
        _idPrefix = idPrefix;
        NegotiatedProtocolVersion = client.NegotiatedProtocolVersion;
        _ownProcesses = JobProcessIds().Count;

        // Through the transport, which is the last place that knows the order the child sent its messages in:
        // the SDK handles each one without waiting for the one before.
        //
        // The SDK ends the open calls to a dead child only after every running handler has returned. This one
        // only waits for the write to the caller's relay, and that cannot hang on a slow or a gone client.
        _progressRelay = client.RegisterNotificationHandler(
            NotificationMethods.ProgressNotification,
            (notification, token) => link.Session.RelayInArrivalOrderAsync(notification, relay, token));
    }

    /// <summary>The protocol revision BrowserAI speaks to a child.</summary>
    /// <remarks>
    /// It has to be set. Without it the SDK client first asks the child with <c>server/discover</c>, and a child that does not
    /// answer that costs five seconds at every start. <c>@playwright/mcp</c> goes no higher than this revision (0.0.82) and
    /// never refuses another one, so <see cref="ConnectAsync"/> checks what was agreed.
    /// </remarks>
    public const string ChildProtocolVersion = "2025-11-25";

    /// <summary>How long a child gets to answer <c>initialize</c> before it counts as hung.</summary>
    /// <remarks>
    /// The SDK's default is 60 s (2.2.0), which a busy PC can need to start node, although a warm start takes about half a
    /// second. This limit is for a child that will never answer, and a slow PC must not reach it.
    /// </remarks>
    public static TimeSpan ChildInitializationHang { get; } = SessionTimes.ChildInitializationHang;

    /// <summary>The revision that was agreed with the child.</summary>
    public string? NegotiatedProtocolVersion { get; }

    /// <summary>The child's process id, or <see langword="null"/> when the child is not a process, as in the in-process tests.</summary>
    public int? ProcessId => (_link.Session as ChildProcessSession)?.ProcessId;

    /// <summary>Whether the child has gone, so that nothing sent to it can be answered.</summary>
    /// <remarks>
    /// Both are needed. The transport is all there is for a child without a process, and it still reads as connected when a
    /// grandchild holds the pipe open after the child's end, which the process handle does see. The handle is asked and not
    /// the pid, because Windows gives a pid out again.
    /// </remarks>
    public bool ChildHasGone =>
        !_link.Session.IsConnected
        || (_link.Session is ChildProcessSession process && process.HasExited);

    /// <summary>Every process in this child's job, as Windows lists them: node, its console host, the browser and its helpers.</summary>
    /// <remarks>This is the only way to tell one session's browser processes from another's: they all run the same file.</remarks>
    /// <returns>The pids, or none when the child is not a process.</returns>
    public IReadOnlyList<int> JobProcessIds() =>
        (_link.Session as ChildProcessSession)?.Job.ProcessIds() ?? [];

    /// <summary>The child's job, for the CPU and memory of the session, or <see langword="null"/> when the child is not a process.</summary>
    internal Interop.JobObject? Job => (_link.Session as ChildProcessSession)?.Job;

    /// <summary>Whether the job holds more than the child's own processes: a browser, or what is left of one.</summary>
    /// <remarks>
    /// Compared with the count at the handshake and not with one, because Windows puts a console host in the job beside node
    /// (see internals/facts/windows-processes.md). Compared with one, every child would seem to have a browser, and the
    /// <c>browser_close</c> sent for it would start one.
    /// </remarks>
    public bool HoldsMoreThanItsOwnProcesses() => JobProcessIds().Count > _ownProcesses;

    /// <summary>Connects to a child over a transport and completes the handshake.</summary>
    /// <param name="transport">The transport. The SDK client owns it once this returns.</param>
    /// <param name="loggerFactory">Where this connection and its transport log.</param>
    /// <param name="idPrefix">What the request ids of this connection start with.</param>
    /// <param name="relay">Where the child's progress notifications go.</param>
    /// <param name="cancellationToken">Cancels the connect.</param>
    /// <returns>The connected child.</returns>
    /// <exception cref="InvalidOperationException">The child agreed on another revision than the one asked for.</exception>
    public static async Task<ChildConnection> ConnectAsync(
        IClientTransport transport,
        ILoggerFactory loggerFactory,
        string idPrefix,
        Func<JsonRpcNotification, CancellationToken, ValueTask> relay,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        var logger = loggerFactory.CreateLogger<ChildConnection>();
        var link = new ChildLink(transport);

        var client = await McpClient.CreateAsync(
            link,
            new McpClientOptions
            {
                ClientInfo = new Implementation { Name = "BrowserAI", Version = BuildVersion.Current },
                ProtocolVersion = ChildProtocolVersion,

                InitializationTimeout = ChildInitializationHang,
            },
            loggerFactory,
            cancellationToken).ConfigureAwait(false);

        try
        {
            var negotiated = client.NegotiatedProtocolVersion;

            ProxyLog.ChildProtocolNegotiated(logger, ChildProtocolVersion, negotiated ?? "<none>");

            // The SDK (2.2.0) already refuses every other value, but its documentation only promises that for a lower
            // one. Nothing else would show that the child speaks another revision.
            if (!string.Equals(negotiated, ChildProtocolVersion, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The child negotiated protocol '{negotiated ?? "<none>"}', not the requested '{ChildProtocolVersion}'. The child caps or echoes silently and never rejects, so this is the only place a mis-negotiation is visible.");
            }

            return new ChildConnection(client, link, logger, idPrefix, relay);
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Sends one request to the child and returns what came back.</summary>
    /// <param name="method">The JSON-RPC method.</param>
    /// <param name="parameters">Its parameters, sent as they are.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>A result, the child's own error, or a failure to answer at all.</returns>
    /// <exception cref="OperationCanceledException">The caller cancelled. The SDK has told the child.</exception>
    public Task<ChildAnswer> AskAsync(string method, JsonNode? parameters, CancellationToken cancellationToken) =>
        AskInTurnAsync(method, parameters, placed: null, cancellationToken);

    /// <summary>Sends one request to the child, says when nothing can go out before it any more, and returns what came back.</summary>
    /// <param name="method">The JSON-RPC method.</param>
    /// <param name="parameters">Its parameters, sent as they are.</param>
    /// <param name="placed">Told once the request has its place on the wire, or <see langword="null"/>. Not told of a request that is never sent.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>A result, the child's own error, or a failure to answer at all.</returns>
    /// <exception cref="OperationCanceledException">The caller cancelled. The SDK has told the child.</exception>
    public async Task<ChildAnswer> AskInTurnAsync(string method, JsonNode? parameters, Action? placed, CancellationToken cancellationToken)
    {
        // A request whose caller has already gone is not sent at all.
        cancellationToken.ThrowIfCancellationRequested();

        var name = _idPrefix + Interlocked.Increment(ref _requests).ToString(CultureInfo.InvariantCulture);
        var childId = new RequestId(name);

        var request = new JsonRpcRequest
        {
            Id = childId,
            Method = method,
            Params = parameters,
        };

        _link.Session.Watch(childId);

        if (placed is not null)
        {
            _link.Session.TellWhenPlaced(childId, placed);
        }

        ProxyLog.Forwarding(_logger, method, name, cancellationToken.CanBeCanceled);

        try
        {
            var response = await _client.SendRequestAsync(request, cancellationToken).ConfigureAwait(false);

            return new ChildAnswer
            {
                Response = response,
                Payload = TakePayload(childId, wantError: false),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller's own cancellation. The catches below must not report it as the child's failure.
            throw;
        }
        catch (OperationCanceledException failure)
        {
            // Not the caller's: the SDK ends an open request this way when its client is disposed, as when a resume
            // ends the child under a running call. Thrown on, it would look like the caller's own cancellation, and
            // the caller would get no answer.
            return new ChildAnswer { TransportFailure = failure };
        }
        catch (McpProtocolException failure)
        {
            return new ChildAnswer
            {
                ProtocolFailure = failure,
                Payload = TakePayload(childId, wantError: true),
            };
        }
#pragma warning disable CA1031 // Anything else is the child failing to answer, and the caller must be told.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return new ChildAnswer { TransportFailure = failure };
        }
        finally
        {
            _link.Session.Forget(childId);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Every caller returns only once the child has ended, because a delete or a resume that comes meanwhile needs the files
    /// the child still holds. Only the first caller gets a failure.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            await _ended.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            await _progressRelay.DisposeAsync().ConfigureAwait(false);

            // Closes the child's stdin, on which upstream ends by itself, and then the job, which ends every
            // browser that is left.
            await _client.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _ = _ended.TrySetResult();
        }
    }

    private VerbatimPayload? TakePayload(RequestId childId, bool wantError) =>
        _link.Session.TryTakePayload(childId, out var payload) && payload.IsError == wantError
            ? payload
            : null;
}

/// <summary>What one request to a child produced: its result, its own JSON-RPC error, or no answer at all.</summary>
internal sealed record ChildAnswer
{
    public JsonRpcResponse? Response { get; init; }

    public McpProtocolException? ProtocolFailure { get; init; }

    /// <summary>Why the child did not answer at all.</summary>
    public Exception? TransportFailure { get; init; }

    /// <summary>Whether the child had gone before the request, so that nothing of it can have happened.</summary>
    public bool WasNotSent => TransportFailure is PeerHasGoneException;

    /// <summary>The exact bytes of the child's <c>result</c> or <c>error</c>, when the transport kept them.</summary>
    public VerbatimPayload? Payload { get; init; }
}
