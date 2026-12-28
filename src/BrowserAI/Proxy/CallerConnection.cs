// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BrowserAI.Proxy;

/// <summary>
/// One MCP conversation with one client: the server it is answered through, who the
/// client said it was, and whether the conversation is still open.
/// </summary>
/// <remarks>
/// <para>
/// <b>A server started by a client has exactly one of these for its whole life.</b>
/// The session host has one per pipe connection, and that is the reason the type
/// exists: Q366 b, the maintainer's words of 2026-10-03, verbatim: <i>"Q366 b - lets
/// go with a fully build option c. If the server crashes and the coordinator loses
/// the pipe, keep the browser around with the already running activity timeout timer
/// active."</i> A session is attached to the connection that drives it, and when that
/// connection ends the session outlives it.
/// </para>
/// <para>
/// <b>The number is the host's own count</b> and names a connection in the log. The
/// pid Windows reports is the process on the pipe's other end, which is the BrowserAI
/// server the client started and relays through, so a person reading it finds that
/// server and, as its parent, the client.
/// </para>
/// </remarks>
/// <param name="clientProcessId">The pid on the other end, when Windows says, or <see langword="null"/>.</param>
internal sealed class CallerConnection(int? clientProcessId = null)
{
    private static long _numbers;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _created = [with(StringComparer.Ordinal)];
    private readonly ConcurrentDictionary<CallInHand, byte> _calls = new();
    private readonly ConcurrentDictionary<RequestId, TimeSpan> _waited = new();
    private readonly TaskCompletionSource _gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private McpServer? _server;
    private int _ended;
    private int _late;
    private long _moments;
    private long _lastCall;

    /// <summary>This process's own number for the connection, in the order it was accepted.</summary>
    public long Number { get; } = Interlocked.Increment(ref _numbers);

    /// <summary>The pid on the other end, when Windows says: the server the client started.</summary>
    public int? ClientProcessId { get; } = clientProcessId;

    /// <summary>What the client called itself at <c>initialize</c>, or <see langword="null"/> before then.</summary>
    public string? ClientName { get; private set; }

    /// <summary>
    /// The folder the client runs in, from the relay's greeting, or <see langword="null"/>
    /// when nothing said.
    /// </summary>
    public string? Folder { get; init; }

    /// <summary>Whether the conversation is still open.</summary>
    public bool IsOpen => Volatile.Read(ref _ended) is 0;

    /// <summary>Completes once the conversation has ended, for a wait nobody is left to want.</summary>
    public Task Gone => _gone.Task;

    /// <summary>
    /// The <c>init</c> and <c>resume</c> calls held back on this connection, which go
    /// through when sent again unchanged.
    /// </summary>
    /// <remarks>
    /// <b>Per connection, RESOLUTIONS 5 of 2026-10-08</b>, and every one of them since
    /// 2026-12-28 (previously "the one held back just before on the same connection for the
    /// same session"): any other connection meets its own hold-back. See
    /// <see cref="Sessions.HeldBackCalls"/>.
    /// </remarks>
    public Sessions.HeldBackCalls HeldBack { get; } = new();

    /// <summary>
    /// The next number in the order of what happens on this connection: a call that came, and an
    /// answer that began to go out.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28 with the maintainer's 267</b>, whose rules turn on which of two came
    /// first. A clock says that of two moments only when they are far enough apart, and two calls
    /// sent side by side are not.
    /// </remarks>
    /// <returns>The number, higher than every one before it.</returns>
    public long NextMoment() => Interlocked.Increment(ref _moments);

    /// <summary>
    /// When the newest call came that was made for itself: not a wait for a result, and not a
    /// repeat that joined a call still running.
    /// </summary>
    public long LastCall => Volatile.Read(ref _lastCall);

    /// <summary>Records a call that was made for itself.</summary>
    /// <param name="came">When it came, from <see cref="NextMoment"/>.</param>
    public void MadeACall(long came)
    {
        lock (_gate)
        {
            if (came > _lastCall)
            {
                Volatile.Write(ref _lastCall, came);
            }
        }
    }

    /// <summary>
    /// Records that this connection created a session: its key, and the moment its record
    /// says it was created.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-10-14, the maintainer's 169 c</b>, for the hazard row of his 163. A
    /// resume of a session this process holds tears the session down before it opens it
    /// again, and until that day the session object it tore down was the only thing that
    /// held that this connection had made it. An open that was then refused left nothing
    /// behind, so the next resume told the connection that had made the session that it had
    /// not. The connection outlives every session object it drives, so the fact is kept here
    /// as well, and a resume asks <see cref="HasCreated"/>.
    /// </para>
    /// <para>
    /// <b>The moment is part of the fact</b>: a session destroyed and made again under the
    /// same path by another connection is another session, and its record says another
    /// moment.
    /// </para>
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

    /// <summary>Whether this connection created the session whose record says it was created at <paramref name="created"/>.</summary>
    /// <param name="session">The session's key.</param>
    /// <param name="created">When the session's record says it was created.</param>
    /// <returns>Whether <see cref="Created"/> recorded that session on this connection.</returns>
    public bool HasCreated(string session, DateTimeOffset created)
    {
        lock (_gate)
        {
            return _created.TryGetValue(session, out var recorded) && recorded == created;
        }
    }

    /// <summary>The server this connection is answered through, once a message has arrived on it.</summary>
    public McpServer? Server => Volatile.Read(ref _server);

    /// <summary>Records the server a message arrived through.</summary>
    /// <param name="server">The server.</param>
    public void AnsweredThrough(McpServer server) => Volatile.Write(ref _server, server);

    /// <summary>Records what the client called itself.</summary>
    /// <param name="name">Its <c>clientInfo.name</c>.</param>
    public void Introduced(string? name) => ClientName = name;

    /// <summary>Records that the conversation has ended, and tells every call of it that is running.</summary>
    /// <remarks>
    /// ⚠️ <b>The calls are told since 2026-12-28</b>: each goes on without the client, and what
    /// it holds is judged again, because a client that has gone wants nothing any more; see
    /// <see cref="CallInHand"/>.
    /// </remarks>
    /// <returns>Whether this call ended it.</returns>
    public bool End()
    {
        if (Interlocked.Exchange(ref _ended, 1) is not 0)
        {
            return false;
        }

        _ = _gone.TrySetResult();

        foreach (var call in _calls.Keys)
        {
            call.TheClientWent();
        }

        return true;
    }

    /// <summary>
    /// Whether a call of this client's is running whose request already has its answer,
    /// <c>still_running</c>.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28</b>: the relay reads the answer of every request it passed on and
    /// holds no call any more, so this is what says that an update would still cut one off
    /// (<see cref="Background.RelayLink.CallInFlight"/>).
    /// </remarks>
    public bool HasACallStillRunning => Volatile.Read(ref _late) > 0;

    /// <summary>What to do when <see cref="HasACallStillRunning"/> may have changed. Set once, by the link this connection came on.</summary>
    public Action? CallsChanged { get; set; }

    /// <summary>Counts a call in, so it hears when this conversation ends.</summary>
    /// <param name="call">The call.</param>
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

    /// <summary>Counts a call out: its work is done.</summary>
    /// <param name="call">The call.</param>
    public void Ended(CallInHand call) => _ = _calls.TryRemove(call, out _);

    /// <summary>A call's request is about to be answered with <c>still_running</c>.</summary>
    public void TurnedLate() => Interlocked.Increment(ref _late);

    /// <summary>The work of a call that had answered <c>still_running</c> is done.</summary>
    public void LateCallEnded()
    {
        _ = Interlocked.Decrement(ref _late);
        CallsChanged?.Invoke();
    }

    /// <summary>Records how long the relay had held a request before it passed it on, which it says just before that request.</summary>
    /// <param name="request">The request's id.</param>
    /// <param name="waited">How long.</param>
    public void WaitedInTheRelay(RequestId request, TimeSpan waited) => _waited[request] = waited;

    /// <summary>How long the relay had held a request, read once; nothing for one it passed on at once.</summary>
    /// <param name="request">The request's id.</param>
    /// <returns>The time.</returns>
    public TimeSpan TakeWaited(RequestId request) => _waited.TryRemove(request, out var waited) ? waited : TimeSpan.Zero;

    /// <summary>
    /// Why the background ended this connection itself, or <see langword="null"/> when its
    /// client went.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-10 for the texts review's #24</b>: a relay an update tells to end
    /// closes its connection, and what it drove was recorded as let go because its client
    /// went away, which it had not. Set before the connection's sessions are judged.
    /// </remarks>
    public Sessions.SessionCloseCause? EndedFor { get; private set; }

    /// <summary>Says that the background ended this connection itself, and why.</summary>
    /// <param name="cause">Why: <see cref="Sessions.SessionCloseCause.Updating"/> for an update's end.</param>
    public void EndsFor(Sessions.SessionCloseCause cause) => EndedFor = cause;

    /// <summary>The conversation as a model reads it about another holder or a close: its client and its folder.</summary>
    /// <remarks>
    /// <b>Added 2026-10-10, the texts polish, pages #19 and #27.</b> Never a title, which
    /// would copy another conversation's own words into this model's context, and never a
    /// process id, which no model can use; <see cref="Describe"/> keeps the pid for the
    /// log. The words are the ones the dashboard gives a conversation it has no name for.
    /// </remarks>
    /// <returns>For example <c>Claude Code in BrowserAI</c>, or <c>DeepSeek Harness</c> alone.</returns>
    public string Conversation()
    {
        var client = KnownClients.AppOf(ClientName) ?? (ClientName is { Length: > 0 } named ? named : Updates.ClientNames.Unnamed);

        // One connection for the whole app runs in a folder of the app's own, which names no conversation.
        return Updates.ClientFolder.Unnamed(client, KnownClients.ServesTheWholeApp(ClientName) ? null : Folder).Text;
    }

    /// <summary>The connection as a person reads it in a log or a refusal.</summary>
    /// <returns>For example <c>client 'claude-code' (its BrowserAI server is pid 1234)</c>.</returns>
    public string Describe()
    {
        var name = ClientName is { Length: > 0 } named ? $"'{named}'" : "with no name yet";
        var pid = ClientProcessId is { } id ? $" (its BrowserAI server is pid {id.ToString(CultureInfo.InvariantCulture)})" : string.Empty;

        return $"client {name}{pid}";
    }

    /// <summary>Sends a child's notification to this connection's client, when there is anybody to send it to.</summary>
    /// <remarks>
    /// <b>A fresh envelope</b>, for the reason a forwarded result gets one: the child's
    /// own message may carry a related transport that would send it straight back
    /// where it came from. The parameters, progress token included, pass through
    /// untouched.
    /// </remarks>
    /// <param name="notification">The child's notification.</param>
    /// <param name="cancellationToken">Cancels the send.</param>
    /// <returns>The send.</returns>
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
