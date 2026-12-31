// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Background;

/// <summary>
/// The background's end of one relay's connection. The client's frames pass through to the MCP
/// server; the messages BrowserAI's own processes exchange are taken out on the way.
/// </summary>
/// <remarks>
/// Methods that begin with <see cref="BackgroundPipe.MethodPrefix"/> are BrowserAI's own and never reach
/// the MCP server. The link also counts the calls in flight, because a relay with one holds an update
/// back: a <c>tools/call</c> counts from its arrival until its answer goes out or the client cancels it
/// (MCP leaves a cancelled request unanswered), and a call answered with <c>still_running</c> goes on
/// counting until its work is done.
/// </remarks>
internal sealed class RelayLink : TransportBase, IRelayLink
{
    /// <summary>The prefix of the id of every request the background itself puts on the pipe.</summary>
    public const string OwnIdPrefix = BackgroundPipe.IdPrefix + "background-";

    private readonly PipeServerTransport _inner;
    private readonly ConcurrentDictionary<RequestId, byte> _calls = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonRpcMessage>> _asked = new(StringComparer.Ordinal);
    private readonly Action<RelayLink, RelayNotice> _notice;
    private readonly CallerConnection _connection;
    private readonly Action _left;
    private long _nextId;
    private int _disposed;

    /// <summary>Whether a call has named its thread. Only the pump's thread touches it.</summary>
    private bool _threadTold;

    /// <summary>Starts passing the relay's frames on.</summary>
    /// <param name="inner">The pipe's transport. Owned from here.</param>
    /// <param name="name">The connection's name, for the log.</param>
    /// <param name="notice">Told of what the relay reports and of each call that starts or ends; called on the pump's thread.</param>
    /// <param name="connection">The conversation this link carries.</param>
    /// <param name="left">
    /// Told that the client has gone, whatever of its calls still runs. The pump calls it before
    /// <see cref="Closed"/> completes.
    /// </param>
    /// <param name="loggerFactory">Where the transport logs.</param>
    public RelayLink(PipeServerTransport inner, string name, Action<RelayLink, RelayNotice> notice, CallerConnection connection, Action left, ILoggerFactory loggerFactory)
        : base(name, loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(left);

        _inner = inner;
        _notice = notice;
        _connection = connection;
        _connection.CallsChanged = () => _notice(this, RelayNotice.CallsChanged);
        _connection.Announces = request => TellAsync(RelayProtocol.KeptResult, new JsonObject { ["requestId"] = RelayWire.IdOf(request) }, CancellationToken.None);
        _left = left;
        SetConnected();
        Closed = Task.Run(PumpAsync, CancellationToken.None);
    }

    /// <summary>Whether a call of the client's is in flight, or was answered with <c>still_running</c> and still runs.</summary>
    public bool CallInFlight => !_calls.IsEmpty || (_connection.IsOpen && _connection.HasACallStillRunning);

    /// <summary>Completes when the relay's connection has closed.</summary>
    public Task Closed { get; }

    /// <inheritdoc />
    public override async Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message is JsonRpcMessageWithId { Id: var id } and (JsonRpcResponse or JsonRpcError)
            && _calls.TryRemove(id, out _))
        {
            _notice(this, RelayNotice.CallsChanged);
        }

        await _inner.SendMessageAsync(message, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asks the relay something of BrowserAI's own and waits for its answer, a response or an error.</summary>
    public async Task<JsonRpcMessage> AskAsync(string method, JsonNode? parameters, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var id = OwnIdPrefix + Interlocked.Increment(ref _nextId).ToString(CultureInfo.InvariantCulture);
        var answer = new TaskCompletionSource<JsonRpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        _asked[id] = answer;

        try
        {
            await _inner.SendMessageAsync(
                new JsonRpcRequest { Id = new RequestId(id), Method = method, Params = parameters },
                cancellationToken).ConfigureAwait(false);

            return await answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = _asked.TryRemove(id, out _);
        }
    }

    /// <summary>Tells the relay something of BrowserAI's own; completes once the frame is written.</summary>
    public Task TellAsync(string method, JsonNode? parameters, CancellationToken cancellationToken) =>
        _inner.SendMessageAsync(new JsonRpcNotification { Method = method, Params = parameters }, cancellationToken);

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        await _inner.DisposeAsync().ConfigureAwait(false);

        try
        {
            await Closed.ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The pump reports its own end; disposal only waits for it.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        foreach (var waiting in _asked.Values)
        {
            _ = waiting.TrySetCanceled();
        }

        SetDisconnected();
    }

    private async Task PumpAsync()
    {
        try
        {
            await foreach (var message in _inner.MessageReader.ReadAllAsync().ConfigureAwait(false))
            {
                if (Take(message))
                {
                    continue;
                }

                await WriteMessageAsync(message).ConfigureAwait(false);
            }
        }
        finally
        {
            foreach (var waiting in _asked.Values)
            {
                _ = waiting.TrySetCanceled();
            }

            _calls.Clear();
            _left();
            _notice(this, RelayNotice.CallsChanged);

            // Ends the MCP server's read loop.
            SetDisconnected();
        }
    }

    /// <summary>Counts a client's calls, and returns whether the message is BrowserAI's own and goes no further.</summary>
    private bool Take(JsonRpcMessage message)
    {
        switch (message)
        {
            case JsonRpcResponse or JsonRpcError when message is JsonRpcMessageWithId { Id.Id: string id }
                && id.StartsWith(OwnIdPrefix, StringComparison.Ordinal):
                if (_asked.TryRemove(id, out var waiting))
                {
                    _ = waiting.TrySetResult(message);
                }

                return true;

            case JsonRpcNotification { Method: RelayProtocol.Activity } activity:
                Report(RelayNotice.Activity(IdleAtIn(activity.Params)));
                return true;

            case JsonRpcNotification { Method: RelayProtocol.Withdraw } withdraw:
                Report(RelayNotice.Withdrew(IdleAtIn(withdraw.Params)));
                return true;

            case JsonRpcNotification { Method: RelayProtocol.Arrived } arrived:
                // When the call that comes next reached the relay, and as which message: its caller has been waiting since then.
                if (RequestIdIn(arrived.Params) is { } next
                    && WireJson.Value<long>(WireJson.Member(arrived.Params, "at")) is >= 0 and var at)
                {
                    _connection.ReachedTheRelay(next, new RelayArrival(at, WireJson.Value<long>(WireJson.Member(arrived.Params, "number"))));
                }

                return true;

            case JsonRpcNotification { Method: RelayProtocol.ResultReceived } answered:
                if (RequestIdIn(answered.Params) is { } announced)
                {
                    _connection.ResultReceived(
                        announced,
                        WireJson.Value<bool>(WireJson.Member(answered.Params, "received")) is true,
                        WireJson.Value<long>(WireJson.Member(answered.Params, "read")));
                }

                return true;

            case JsonRpcNotification { Method: var method } when BackgroundPipe.IsOurs(method):
                return true;

            // No relay of this build sends a request here. One of another build still gets an answer.
            case JsonRpcRequest { Method: var method } request when BackgroundPipe.IsOurs(method):
                _ = _inner.SendMessageAsync(
                    new JsonRpcError
                    {
                        Id = request.Id,
                        Error = new JsonRpcErrorDetail { Code = (int)McpErrorCode.MethodNotFound, Message = $"The background does not serve '{method}' on a relay's connection." },
                    });
                return true;

            case JsonRpcRequest { Method: RequestMethods.ToolsCall } call:
                // Here, because nothing behind this pump knows the order the calls came in.
                _connection.Arrived(call);

                if (_calls.TryAdd(call.Id, 0))
                {
                    _notice(this, RelayNotice.CallsChanged);
                }

                // Codex names its thread in the _meta of every call. The first one is enough: one Codex
                // server serves one thread.
                if (!_threadTold && ThreadIn(call.Params) is { } thread)
                {
                    _threadTold = true;
                    _notice(this, RelayNotice.Conversation(thread));
                }

                return false;

            case JsonRpcNotification { Method: NotificationMethods.CancelledNotification } cancelled
                when RequestIdIn(cancelled.Params) is { } cancelledId && _calls.TryRemove(cancelledId, out _):
                _notice(this, RelayNotice.CallsChanged);
                return false;

            default:
                return false;
        }
    }

    private void Report(RelayNotice notice) => _notice(this, notice);

    private static DateTimeOffset? IdleAtIn(JsonNode? parameters) =>
        RelayWire.Instant(WireJson.Text(WireJson.Member(parameters, "idleAt")));

    /// <summary>The thread a call's <c>_meta</c> names, Codex's <c>threadId</c>, or <see langword="null"/>.</summary>
    private static string? ThreadIn(JsonNode? parameters) =>
        WireJson.Text(WireJson.Member(WireJson.Member(parameters, "_meta"), "threadId")) is { Length: > 0 } thread
            ? thread
            : null;

    private static RequestId? RequestIdIn(JsonNode? parameters) =>
        WireJson.Member(parameters, "requestId") is JsonValue value
            ? WireJson.Text(value) is { } text ? new RequestId(text)
            : value.GetValueKind() is JsonValueKind.Number && value.TryGetValue<long>(out var number) ? new RequestId(number)
            : null
            : null;
}

/// <summary>What a relay's connection told the background, for its roster.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="IdleAt">The relay's countdown, when the notice carries one.</param>
/// <param name="Thread">The thread a call named, for <see cref="RelayNoticeKind.Conversation"/>.</param>
internal readonly record struct RelayNotice(RelayNoticeKind Kind, DateTimeOffset? IdleAt, string? Thread = null)
{
    public static RelayNotice Conversation(string thread) => new(RelayNoticeKind.Conversation, null, thread);

    public static RelayNotice CallsChanged { get; } = new(RelayNoticeKind.CallsChanged, null);

    public static RelayNotice Activity(DateTimeOffset? idleAt) => new(RelayNoticeKind.Activity, idleAt);

    /// <summary>The relay heard from its client after it said it may end, so it takes that back.</summary>
    public static RelayNotice Withdrew(DateTimeOffset? idleAt) => new(RelayNoticeKind.Withdrew, idleAt);
}

internal enum RelayNoticeKind
{
    CallsChanged,

    Activity,

    /// <summary>The relay took back its yes to an update.</summary>
    Withdrew,

    /// <summary>A call named the thread it was made in.</summary>
    Conversation,
}
