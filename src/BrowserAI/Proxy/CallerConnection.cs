// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using BrowserAI.Protocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BrowserAI.Proxy;

/// <summary>One MCP conversation with one client: the server it is answered through, who the client is, and whether it is still open.</summary>
/// <remarks>
/// The background has one per pipe connection. A session belongs to the connection that drives it and outlives it: when
/// the connection ends, the browser stays open until its idle time is over.
/// </remarks>
/// <param name="clientProcessId">The pid on the other end of the pipe, which is the relay the client started, or <see langword="null"/>.</param>
internal sealed class CallerConnection(int? clientProcessId = null)
{
    private static long _numbers;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _created = [with(StringComparer.Ordinal)];
    private readonly ConcurrentDictionary<CallInHand, byte> _calls = new();
    private readonly ConcurrentDictionary<RequestId, RelayArrival> _reachedTheRelay = new();
    private readonly ConcurrentDictionary<RequestId, CallArrival> _arrivals = new();
    private readonly ConcurrentDictionary<RequestId, Action<long>> _announced = new();
    private readonly List<CallInHand> _unfetched = [];
    private readonly CallTurns _turns = new();
    private readonly TaskCompletionSource _gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private McpServer? _server;
    private int _ended;
    private int _late;
    private long _moments;
    private long _lastCall;

    /// <summary>This process's own number for the connection, which names it in the log.</summary>
    public long Number { get; } = Interlocked.Increment(ref _numbers);

    /// <summary>The pid of the relay on the other end, when Windows says.</summary>
    public int? ClientProcessId { get; } = clientProcessId;

    /// <summary>What the client called itself at <c>initialize</c>, or <see langword="null"/> before then.</summary>
    public string? ClientName { get; private set; }

    /// <summary>The folder the client runs in, as the relay said, or <see langword="null"/>.</summary>
    public string? Folder { get; init; }

    public bool IsOpen => Volatile.Read(ref _ended) is 0;

    /// <summary>Completes once the conversation has ended.</summary>
    public Task Gone => _gone.Task;

    /// <summary>The <c>init</c> and <c>resume</c> calls held back on this connection, which go through when sent again unchanged.</summary>
    public Sessions.HeldBackCalls HeldBack { get; } = new();

    /// <summary>The next number in the order of what happens on this connection: a call that came, or an answer that begins to go out.</summary>
    /// <remarks>A count and not a clock: two calls sent side by side can have the same time.</remarks>
    public long NextMoment() => Interlocked.Increment(ref _moments);

    /// <summary>When a request came and which call it repeats, as its arrival settled it. Read once.</summary>
    public CallArrival TakeArrival(JsonRpcRequest call)
    {
        ArgumentNullException.ThrowIfNull(call);

        // One that no pump saw, or the second of two requests with one id, is settled now.
        return _arrivals.TryRemove(call.Id, out var arrival) ? arrival : Settle(call, BrowserProxy.ToolNameOf(call));
    }

    /// <summary>Settles when a call came, and whether it is one that answered <c>still_running</c> sent again.</summary>
    /// <remarks>
    /// A repeat has the same tool and the same arguments apart from <c>why</c>, and comes after the first one's
    /// <c>still_running</c> went out. Two equal calls sent side by side both run, because two clicks can both be meant. Once
    /// the first call is done, a repeat only joins it when its caller made no other call since that one, because such a call
    /// can have changed what the same call would do now.
    /// </remarks>
    private CallArrival Settle(JsonRpcRequest call, string tool)
    {
        var came = NextMoment();

        if (string.Equals(tool, Sessions.SessionToolSurface.WaitForResult, StringComparison.Ordinal))
        {
            return new CallArrival(came, Repeats: null);
        }

        lock (_gate)
        {
            var asks = _unfetched.Exists(first => first.CanBeRepeated(tool, came, _lastCall)) ? CallInHand.WhatItAsks(call) : null;
            var first = _unfetched.Where(first => first.CanBeRepeated(tool, came, _lastCall) && first.Asks(asks)).MaxBy(static first => first.Came);

            if (first is null)
            {
                _lastCall = Math.Max(_lastCall, came);
            }

            return new CallArrival(came, first);
        }
    }

    /// <summary>
    /// Tells the relay that the next answer to a request counts only once the client has it. Set once,
    /// by the link this connection came on; <see langword="null"/> when nobody stands between this process and the client.
    /// </summary>
    public Func<RequestId, Task>? Announces { get; set; }

    /// <summary>Announces that the next answer to a request counts only once the client has it: a result that is kept, or a warning that holds the call back.</summary>
    /// <param name="request">The request.</param>
    /// <param name="received">
    /// What to do once the client has it, with the place of the last message that came before that (<see cref="CallInHand.Place"/>).
    /// It is done before anything the client sends after that is handled.
    /// </param>
    public async Task AnnounceAsync(RequestId request, Action<long> received)
    {
        ArgumentNullException.ThrowIfNull(received);

        if (Announces is not { } announce)
        {
            // Without a relay, what is written is received.
            received(NextMoment());
            return;
        }

        _announced[request] = received;
        await announce(request).ConfigureAwait(false);
    }

    /// <summary>The relay said whether its client got an answer that was announced. The pump calls this in the order of the wire.</summary>
    /// <param name="request">The request that was answered.</param>
    /// <param name="received">Whether the client got it.</param>
    /// <param name="lastRead">The number of the last message that the relay had read from its client by then.</param>
    public void ResultReceived(RequestId request, bool received, long? lastRead)
    {
        if (_announced.TryRemove(request, out var then) && received)
        {
            then(lastRead ?? NextMoment());
        }
    }

    /// <summary>Records that this connection created a session.</summary>
    /// <remarks>
    /// Kept here because a resume tears the session object down, and when the open after it is refused nothing else knows who
    /// made the session. The moment is part of it: a session deleted and made again at the same path is another session.
    /// </remarks>
    /// <param name="session">The session's key.</param>
    /// <param name="created">When the session's record says it was created.</param>
    public void Created(string session, DateTimeOffset created)
    {
        lock (_gate)
        {
            _created[session] = created;
        }
    }

    public bool HasCreated(string session, DateTimeOffset created)
    {
        lock (_gate)
        {
            return _created.TryGetValue(session, out var recorded) && recorded == created;
        }
    }

    /// <summary>The server this connection is answered through, once a message has arrived on it.</summary>
    public McpServer? Server => Volatile.Read(ref _server);

    public void AnsweredThrough(McpServer server) => Volatile.Write(ref _server, server);

    public void Introduced(string? name) => ClientName = name;

    /// <summary>Records that the conversation has ended, and tells its running calls, which go on without a client.</summary>
    /// <returns>Whether this call ended it.</returns>
    public bool End()
    {
        if (Interlocked.Exchange(ref _ended, 1) is not 0)
        {
            return false;
        }

        _ = _gone.TrySetResult();

        _turns.End();

        // Nobody will say what became of these, so their results stay where they are, and their warnings were not given.
        _announced.Clear();

        foreach (var call in _calls.Keys)
        {
            call.TheClientWent();
        }

        return true;
    }

    /// <summary>Whether a call is still running whose request was already answered with <c>still_running</c>.</summary>
    /// <remarks>The relay no longer holds such a call, so this is what tells an update that it would cut one off.</remarks>
    public bool HasACallStillRunning => Volatile.Read(ref _late) > 0;

    /// <summary>What to do when the work of a call is done. Set once, by the link this connection came on.</summary>
    /// <remarks>Also when the client has gone by then, because an update waits for such a call too.</remarks>
    public Action? CallsChanged { get; set; }

    public void Began(CallInHand call)
    {
        ArgumentNullException.ThrowIfNull(call);

        _ = _calls.TryAdd(call, 0);

        // The conversation may have ended while the call was on its way here.
        if (!IsOpen)
        {
            call.TheClientWent();
        }
    }

    /// <summary>The work of a call is done.</summary>
    public void Ended(CallInHand call)
    {
        _ = _calls.TryRemove(call, out _);
        CallsChanged?.Invoke();
    }

    /// <summary>A call's request is about to be answered with <c>still_running</c>.</summary>
    public void TurnedLate(CallInHand call)
    {
        lock (_gate)
        {
            _unfetched.Add(call);
        }

        _ = Interlocked.Increment(ref _late);
    }

    /// <summary>A call's result was fetched or forgotten, so no call that comes repeats it any more.</summary>
    public void Forgets(CallInHand call)
    {
        lock (_gate)
        {
            _ = _unfetched.Remove(call);
        }
    }

    /// <summary>The work of a call that had answered <c>still_running</c> is done. <see cref="Ended"/> comes right after it, and tells.</summary>
    public void LateCallEnded() => _ = Interlocked.Decrement(ref _late);

    /// <summary>The relay said when the call that comes next reached it (<see cref="Relay.RelayProtocol.Arrived"/>).</summary>
    public void ReachedTheRelay(RequestId request, RelayArrival arrival) => _reachedTheRelay[request] = arrival;

    /// <summary>When a request reached the relay, or <see langword="null"/> when no relay said so. Read once.</summary>
    public RelayArrival? TakeReachedTheRelay(RequestId request) => _reachedTheRelay.TryRemove(request, out var arrival) ? arrival : null;

    /// <summary>Settles what depends on the order of the calls: which call this one repeats, and its turn at its session's browser. The pump calls this in the order of the wire.</summary>
    /// <remarks>
    /// The SDK handles the calls of a connection side by side, so nothing behind the pump knows which came first. BrowserAI's
    /// own tools get no turn: closing a session has to get past a call that waits for the session's browser to be installed.
    /// </remarks>
    public void Arrived(JsonRpcRequest call)
    {
        ArgumentNullException.ThrowIfNull(call);

        var tool = BrowserProxy.ToolNameOf(call);

        _arrivals[call.Id] = Settle(call, tool);

        if (Sessions.SessionToolSurface.IsAuthored(tool) && !string.Equals(tool, Sessions.SessionToolSurface.PageTool, StringComparison.Ordinal))
        {
            return;
        }

        var session = WireJson.Text(WireJson.Member(WireJson.Member(call.Params, "arguments"), Sessions.SessionToolSurface.SessionParameter));

        if (Sessions.SessionManager.Located(session) is { } location)
        {
            _turns.Arrived(call.Id, location.Key);
        }
    }

    /// <summary>The turn of a call among its session's, or <see langword="null"/> for one that waits for no other. Read once.</summary>
    public CallTurn? TakeTurn(RequestId request) => _turns.Take(request);

    /// <summary>Why the background ended this connection itself, or <see langword="null"/> when its client went.</summary>
    public Sessions.SessionCloseCause? EndedFor { get; private set; }

    /// <summary>Says that the background ends this connection itself. Call it before the connection's sessions are let go, because they record the reason.</summary>
    public void EndsFor(Sessions.SessionCloseCause cause) => EndedFor = cause;

    /// <summary>The conversation as a model reads it about another holder or a close: its client and its folder.</summary>
    /// <remarks>
    /// Never the title, which would bring another conversation's words into this model's context, and never a pid, which a
    /// model cannot use.
    /// </remarks>
    /// <returns>For example <c>Claude Code in BrowserAI</c>.</returns>
    public string Conversation()
    {
        var client = KnownClients.AppOf(ClientName) ?? (ClientName is { Length: > 0 } named ? named : Updates.ClientNames.Unnamed);

        // One connection for the whole app runs in a folder of the app's own, which names no conversation.
        return Updates.ClientFolder.Unnamed(client, KnownClients.ServesTheWholeApp(ClientName) ? null : Folder).Text;
    }

    /// <summary>The connection as a person reads it in a log.</summary>
    /// <returns>For example <c>client 'claude-code' (its BrowserAI server is pid 1234)</c>.</returns>
    public string Describe()
    {
        var name = ClientName is { Length: > 0 } named ? $"'{named}'" : "with no name yet";
        var pid = ClientProcessId is { } id ? $" (its BrowserAI server is pid {id.ToString(CultureInfo.InvariantCulture)})" : string.Empty;

        return $"client {name}{pid}";
    }

    /// <summary>Sends a child's notification to this connection's client, while there is one.</summary>
    /// <remarks>In a new envelope: the SDK would send the child's own message back to the child.</remarks>
    public async ValueTask RelayAsync(JsonRpcNotification notification, CancellationToken cancellationToken)
    {
        if (!IsOpen || Server is not { } server)
        {
            return;
        }

        await server.SendMessageAsync(
            new JsonRpcNotification { Method = notification.Method, Params = notification.Params },
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>What the arrival of a <c>tools/call</c> settled.</summary>
/// <param name="Came">When it came, in the order of its connection (<see cref="CallerConnection.NextMoment"/>).</param>
/// <param name="Repeats">The call it repeats and whose result it gets, or <see langword="null"/> when it is a call of its own.</param>
internal readonly record struct CallArrival(long Came, CallInHand? Repeats);

/// <summary>What the relay said of a call before it passed it on.</summary>
/// <param name="At">When it reached the relay, in milliseconds on the <see cref="Runtime.AwakeClock"/>.</param>
/// <param name="Number">Its number among the messages that the relay read from its client.</param>
internal readonly record struct RelayArrival(long At, long? Number);
