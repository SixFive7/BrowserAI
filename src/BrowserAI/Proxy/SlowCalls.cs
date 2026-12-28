// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.Cryptography;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BrowserAI.Proxy;

/// <summary>
/// Every <c>tools/call</c> that is running, and the results of those that took longer than
/// their caller could wait.
/// </summary>
/// <remarks>
/// <para>
/// <b>Decided 2026-12-28 by the maintainer, 250 and 269</b>, for BrowserAI and his OutlookAI
/// alike. In his words verbatim, on 250: <i>"And I would like both programs to work the
/// same."</i> And on 269: <i>"269 the result stay in mem for max 1 hour. And can only be
/// fetched once. Once fetched the mem is released. I see no reason why it should be able to
/// fetch twice. Make sure the number is long random and long enough to not be guessable by
/// other chats to prevent stealing data. Though that treat model is not very important."</i>
/// </para>
/// <para>
/// <b>Every call has an answer <see cref="RelayConstants.AnswerWithin"/> after it reached the
/// relay</b>: its own, or <c>still_running</c> with a value under which
/// <c>browserai_wait_for_result</c> gets its own later. DeepSeek Harness gives a call up after
/// 60 seconds, the shortest limit of the apps BrowserAI knows.
/// </para>
/// <para>
/// <b>The value is a secret</b>: 128 bits from the system's generator, written in the answer to
/// the caller and nowhere else. It is in no line this class logs and in nothing it passes on.
/// </para>
/// <para>
/// <b>One for the whole background</b>, owned by <see cref="SessionHost"/>, so a result is
/// fetched on whatever connection asks for it and a call goes on when the one that made it has
/// ended.
/// </para>
/// <para>
/// ⚠️ <b>And the same call sent again joins the first, since the maintainer's 267 of
/// 2026-12-28</b>, point 3 of the contract with OutlookAI. A caller that was told
/// <c>still_running</c> and sends its call again, instead of asking for its result, gets the
/// first one's result, and nothing runs twice (<see cref="TheFirstOf"/>). <i>Previously a repeat
/// ran, so a slow click or an evaluation was made a second time.</i>
/// </para>
/// </remarks>
internal sealed class SlowCalls : IAsyncDisposable
{
    /// <summary>How many random bytes a value has: 128 bits.</summary>
    private const int ValueBytes = 16;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, CallInHand> _late = [with(StringComparer.Ordinal)];
    private readonly HashSet<CallInHand> _running = [];
    private readonly CancellationTokenSource _ending = new();
    private readonly SessionManager _sessions;
    private readonly ILogger _logger;
    private int _waiting;
    private int _disposed;

    /// <summary>A store with nothing in it.</summary>
    /// <param name="sessions">The sessions the calls are about.</param>
    /// <param name="clock">The clock the bound, the hour and the hold read.</param>
    /// <param name="logger">Where a call that names no session is logged.</param>
    public SlowCalls(SessionManager sessions, TimeProvider clock, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        _sessions = sessions;
        _logger = logger;
        Time = clock;
        Ending = _ending.Token;

        // A session that is deleted takes its results with it.
        sessions.WhenDestroyed(ForgetTheResultsOf);
    }

    /// <summary>The clock every bound here reads.</summary>
    public TimeProvider Time { get; }

    /// <summary>Cancelled once the background ends.</summary>
    public CancellationToken Ending { get; }

    /// <summary>How many values stand for a call that runs or a result that is kept.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _late.Count;
            }
        }
    }

    /// <summary>How many requests wait for a call's result now.</summary>
    public int Waiting => Volatile.Read(ref _waiting);

    /// <summary>Whether the result under a value is there to be fetched.</summary>
    /// <param name="value">The value.</param>
    /// <returns>Whether its work is done and nobody has fetched it.</returns>
    public bool IsReady(string value)
    {
        lock (_gate)
        {
            return _late.TryGetValue(value, out var call) && call.Ready.IsCompleted;
        }
    }

    /// <summary>
    /// Serves one <c>tools/call</c>: does its work, and answers its caller with what the work
    /// answers or, when that takes too long, with <c>still_running</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The work belongs to the background and not to the request</b>, so this returns once
    /// the request has its answer or its client has gone, and the work goes on.
    /// </para>
    /// <para>
    /// <b>A client's cancel is the work's until <c>still_running</c> has gone out</b>, as it
    /// always was. After that the request has its answer and there is nothing left to cancel.
    /// </para>
    /// </remarks>
    /// <param name="connection">The connection the call came on.</param>
    /// <param name="caller">The server to answer through.</param>
    /// <param name="request">The call.</param>
    /// <param name="work">What the call does, handing its one answer to <see cref="CallInHand.AnswerAsync"/>.</param>
    /// <param name="cancelled">The request's own token.</param>
    /// <returns>A task that completes once nothing is owed to this request any more.</returns>
    public async Task ServeAsync(
        CallerConnection connection,
        McpServer caller,
        JsonRpcRequest request,
        Func<CallInHand, CancellationToken, Task> work,
        CancellationToken cancelled)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(work);

        // ⚠️ IN THE ORDER THE CALLS CAME, with nothing awaited before it: the connection's messages
        // are read one by one and each is handled up to its first wait before the next is read.
        var arrived = Time.GetTimestamp();
        var call = new CallInHand(this, connection, caller, request, arrived, connection.TakeWaited(request.Id));
        var first = TheFirstOf(call);

        if (first is not null)
        {
            call.JoinsAnother = true;
        }
        else if (call.MayTurnLate)
        {
            connection.MadeACall(call.Came);
        }

        lock (_gate)
        {
            _ = _running.Add(call);
        }

        connection.Began(call);

        using var answered = new CancellationTokenSource();

        // ⚠️ THE BOUND BEFORE THE WORK, so whoever sees the work begin knows that the bound runs.
        var bound = call.MayTurnLate ? BoundAsync(call, answered.Token) : Task.Delay(Timeout.InfiniteTimeSpan, answered.Token);

        _ = Task.Run(() => DoAsync(call, first is null ? work : (repeat, token) => JoinAsync(repeat, first, work, token)), CancellationToken.None);

        var cancel = cancelled.UnsafeRegister(static state => ((CallInHand)state!).TheClientCancelled(), call);

        await using (cancel.ConfigureAwait(false))
        {
            try
            {
                if (await Task.WhenAny(call.NothingIsOwed, bound).ConfigureAwait(false) == bound && call.TurnsLate())
                {
                    await SayStillRunningAsync(call).ConfigureAwait(false);
                    return;
                }

                // What the work threw goes on to the SDK from here, as it always did.
                await call.NothingIsOwed.ConfigureAwait(false);
            }
            finally
            {
                await answered.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Answers a request for the result under a value: with that result once it is there, or
    /// with <c>still_running</c> when the request has waited as long as it may.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Handed over means that the result was written to a request that was still open.</b>
    /// One its client cancelled before that, or whose client went, has fetched nothing and the
    /// result stays. Every request that waits when the result comes gets it, because each
    /// holds the call from before the first of them released it.
    /// </para>
    /// <para>
    /// <b>Asking is what keeps a call wanted</b> whose own client has gone; see
    /// <see cref="CallInHand.AskedFor"/>.
    /// </para>
    /// </remarks>
    /// <param name="wait">The request that asks.</param>
    /// <param name="value">The value it gave.</param>
    /// <param name="cancellationToken">Ends the wait: the client cancelled it, or has gone, or the background ends.</param>
    /// <returns>The wait.</returns>
    public async Task WaitAsync(CallInHand wait, string value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wait);
        ArgumentNullException.ThrowIfNull(value);

        CallInHand? call;

        lock (_gate)
        {
            _ = _late.TryGetValue(value, out call);
        }

        if (call is null)
        {
            await wait.AnswerAsync(CallAnswer.Text(SessionErrors.NoResultUnderThatCall(), isError: true)).ConfigureAwait(false);
            return;
        }

        // Released while this waited: its session was destroyed.
        if (!await AnswerWithTheResultOfAsync(wait, call, value, cancellationToken).ConfigureAwait(false))
        {
            await wait.AnswerAsync(CallAnswer.Text(SessionErrors.NoResultUnderThatCall(), isError: true)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The call that a new one repeats, whose result the new one is to have; or nothing when the
    /// new one is a call of its own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Point 3 of the contract with OutlookAI</b>, the maintainer's 267 of 2026-12-28. The same
    /// tool with the same arguments, compared as what they say and not as they are written, and
    /// without <c>why</c>, which says why the call is made and not what it does; on the same
    /// connection; and sent after the first one's <c>still_running</c> had gone out. Two equal
    /// calls sent side by side both run, because both can be meant: two clicks are two clicks.
    /// </para>
    /// <para>
    /// <b>Once the first has ended, only while its caller has made no other call since</b>: a call
    /// in between can have changed what the same call would do now. A wait for a result and
    /// another repeat change nothing and do not count.
    /// </para>
    /// </remarks>
    /// <param name="call">The call that has just come.</param>
    /// <returns>The newest call it repeats, or <see langword="null"/>.</returns>
    private CallInHand? TheFirstOf(CallInHand call)
    {
        if (!call.MayTurnLate)
        {
            return null;
        }

        lock (_gate)
        {
            return _late.Values.Where(first => first.IsRepeatedBy(call)).MaxBy(static first => first.Came);
        }
    }

    /// <summary>Answers a repeat with the result of the call it repeats, and runs nothing for it.</summary>
    /// <remarks>
    /// A first call that was forgotten meanwhile, because its session was destroyed, leaves the
    /// repeat a call like any other: it is made, and answered with what is true then.
    /// </remarks>
    /// <param name="repeat">The repeat.</param>
    /// <param name="first">The call it repeats.</param>
    /// <param name="work">What the repeat does when there is no first any more.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>The answer task.</returns>
    private async Task JoinAsync(CallInHand repeat, CallInHand first, Func<CallInHand, CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        // Every call that names an open session starts its countdown again, and this one names it.
        _sessions.NoteActivity(first.Session?.FullPath);

        if (await AnswerWithTheResultOfAsync(repeat, first, first.Value!, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        repeat.JoinsAnother = false;
        repeat.Connection.MadeACall(repeat.Came);

        await work(repeat, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Answers one request with another call's result once it is there, and releases it when it
    /// was handed over; or with <c>still_running</c> when the request has waited as long as it may.
    /// </summary>
    /// <param name="asking">The request: a wait for a result, or a repeat of the call.</param>
    /// <param name="call">The call whose result it is to have.</param>
    /// <param name="value">The value that result stands under.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>Whether it was answered; not when the result was released before it came.</returns>
    private async Task<bool> AnswerWithTheResultOfAsync(CallInHand asking, CallInHand call, string value, CancellationToken cancellationToken)
    {
        call.AskedFor();

        var ready = call.Ready;

        if (!await IsReadyInTimeAsync(asking, ready, cancellationToken).ConfigureAwait(false))
        {
            await asking.AnswerAsync(call.StillRunning(value)).ConfigureAwait(false);
            return true;
        }

        if (await ready.ConfigureAwait(false) is not { } answer)
        {
            return false;
        }

        // ⚠️ BEFORE IT GOES OUT: its caller may send the same call once more, to run it anew, the
        // moment it has read this, and that call joins nothing any more.
        call.IsHandedOver = true;

        if (await asking.HandOverAsync(asking.JoinsAnother ? answer with { ForARepeat = true } : answer).ConfigureAwait(false))
        {
            _ = Release(call);
        }
        else
        {
            call.IsHandedOver = false;
        }

        return true;
    }

    /// <summary>Ends every call that still runs and forgets every result.</summary>
    /// <remarks>
    /// <b>Before the sessions are closed</b>, so a call that was opening one does not open it
    /// behind their close, and each call's row is settled while its session's record is still
    /// open. Bounded by <see cref="SessionTimes.BrowserCloseCap"/>, the longest a call that
    /// takes no cancel closes a browser for.
    /// </remarks>
    /// <returns>A task that completes once no call runs, or the bound has run out.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        CallInHand[] running;

        lock (_gate)
        {
            running = [.. _running];
        }

        await _ending.CancelAsync().ConfigureAwait(false);

        try
        {
            await Task.WhenAll(running.Select(static call => call.WorkIsDone)).WaitAsync(SessionTimes.BrowserCloseCap).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            var still = running.Count(static call => !call.WorkIsDone.IsCompleted);

            SlowCallLog.StillRunAtTheEnd(_logger, still, SessionTimes.BrowserCloseCap);
        }

        CallInHand[] late;

        lock (_gate)
        {
            late = [.. _late.Values];
        }

        foreach (var call in late)
        {
            _ = Release(call);
        }

        _ending.Dispose();
    }

    /// <summary>Gives a call that has turned late the value its result will be fetched under.</summary>
    /// <param name="call">The call.</param>
    /// <returns>The value.</returns>
    internal string Register(CallInHand call)
    {
        lock (_gate)
        {
            string value;

            do
            {
                value = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(ValueBytes));
            }
            while (!_late.TryAdd(value, call));

            return value;
        }
    }

    /// <summary>Forgets a call's value and what is kept under it.</summary>
    /// <param name="call">The call.</param>
    /// <returns>Whether it was this that forgot it.</returns>
    internal bool Release(CallInHand call)
    {
        if (call.Forget() is not { } value)
        {
            return false;
        }

        lock (_gate)
        {
            return _late.Remove(value);
        }
    }

    /// <summary>The hour is over and nobody fetched the result.</summary>
    /// <param name="call">The call.</param>
    internal void NobodyFetched(CallInHand call)
    {
        // Somebody may have fetched it in the moment the timer fired.
        if (!Release(call))
        {
            return;
        }

        var log = LoggerFor(call);

        SlowCallLog.NeverFetched(log, call.Tool, SessionTimes.ResultKeptFor);
    }

    /// <summary>
    /// Forgets the results of every call about a session that was destroyed, ready or still
    /// running, but for the destroy's own.
    /// </summary>
    /// <remarks>
    /// Each call by itself and not the folder: a session made later at the same path is
    /// another session, and its calls keep their results.
    /// </remarks>
    /// <param name="session">The session that was destroyed.</param>
    private void ForgetTheResultsOf(SessionPath session)
    {
        CallInHand[] late;

        lock (_gate)
        {
            late = [.. _late.Values];
        }

        foreach (var call in late)
        {
            if (call.Session is { } about
                && string.Equals(about.Key, session.Key, StringComparison.Ordinal)
                && !string.Equals(call.Tool, SessionToolSurface.Destroy, StringComparison.Ordinal))
            {
                _ = Release(call);
            }
        }
    }

    /// <summary>Waits for a result for as long as the request that asks may take.</summary>
    /// <param name="wait">The request.</param>
    /// <param name="ready">Completes once the result is there, or never will be.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>Whether it completed in time.</returns>
    private async Task<bool> IsReadyInTimeAsync(CallInHand wait, Task ready, CancellationToken cancellationToken)
    {
        using var over = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var bound = BoundAsync(wait, over.Token);

        // Counted from here, so whoever reads the count knows that the bound runs, and no longer
        // than the wait itself, so an answer that went out is no wait.
        _ = Interlocked.Increment(ref _waiting);

        try
        {
            _ = await Task.WhenAny(ready, bound).ConfigureAwait(false);
        }
        finally
        {
            _ = Interlocked.Decrement(ref _waiting);
        }

        await over.CancelAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        return ready.IsCompleted;
    }

    private Task BoundAsync(CallInHand call, CancellationToken cancellationToken)
    {
        var left = RelayConstants.AnswerWithin - call.SinceItCame();

        return left > TimeSpan.Zero ? Task.Delay(left, Time, cancellationToken) : Task.CompletedTask;
    }

    /// <summary>Tells a call's caller that it is still running.</summary>
    /// <param name="call">The call, turned late.</param>
    /// <returns>The send.</returns>
    private async Task SayStillRunningAsync(CallInHand call)
    {
        var log = LoggerFor(call);

        SlowCallLog.TurnedLate(log, call.Tool, RelayConstants.AnswerWithin.TotalSeconds);

        await call.SendAsync(call.StillRunning(call.Value!)).ConfigureAwait(false);
    }

    private async Task DoAsync(CallInHand call, Func<CallInHand, CancellationToken, Task> work)
    {
        Exception? failure = null;

        try
        {
            await work(call, call.Work).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Handed on below: to the SDK while the request is open, and into the kept result after that.
        catch (Exception thrown)
#pragma warning restore CA1031
        {
            failure = thrown;
        }

        if (failure is not null && call.IsLate && !call.Work.IsCancellationRequested)
        {
            var log = LoggerFor(call);

            SlowCallLog.FailedLate(log, call.Tool, failure);
        }

        lock (_gate)
        {
            _ = _running.Remove(call);
        }

        call.WorkEnded(failure);
    }

    /// <summary>A session's own log for a call about one that is open here, and the background's for any other.</summary>
    private ILogger LoggerFor(CallInHand call) =>
        call.Session is { } about && _sessions.Find(about.FullPath) is { } live ? live.Logger : _logger;
}

/// <summary>
/// One <c>tools/call</c> from the moment it came until its work is done and its answer has
/// gone: the one place that decides whether an answer goes out now or is kept.
/// </summary>
/// <remarks>
/// <para>
/// <b>Decided under one lock</b>: the work's answer, the bound, the client's cancel and the
/// client's leaving all meet here, so a call gets its own answer or <c>still_running</c>, and
/// never both.
/// </para>
/// <para>
/// ⚠️ <b>And whether anybody can still want it</b>, finding 1 of the reading of 2.1.0 on
/// 2026-12-28: a running call holds its session's countdown while the client that made it is
/// there, and after that for <see cref="SessionTimes.ResultKeptFor"/> since somebody last
/// asked for it. With nobody there and nobody asking the countdown runs as for any session
/// whose client went, his Q366 b, and the browser's close ends the call. An update reads the
/// same: the client's own relay while it is there, and the session's countdown.
/// </para>
/// </remarks>
internal sealed class CallInHand
{
    private readonly Lock _gate = new();
    private readonly SlowCalls _calls;
    private readonly McpServer _caller;
    private readonly RequestId _id;
    private readonly JsonObject? _asks;
    private readonly long _arrived;
    private readonly TimeSpan _waited;
    private readonly CancellationTokenSource _work;
    private readonly TaskCompletionSource _nothingIsOwed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _workIsDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<CallAnswer?> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private string? _named;
    private string? _waitingFor;
    private LiveSession.DrivingScope? _driving;
    private bool _answered;
    private bool _late;
    private bool _cancelled;
    private bool _done;
    private bool _forgotten;
    private long _told;
    private long? _asked;
    private ITimer? _askedTimer;
    private ITimer? _hour;

    /// <summary>A call that has just come.</summary>
    /// <param name="calls">The store it belongs to.</param>
    /// <param name="connection">The connection it came on.</param>
    /// <param name="caller">The server to answer through.</param>
    /// <param name="request">The request.</param>
    /// <param name="arrived">When it came, on the store's clock.</param>
    /// <param name="waited">How long the relay had held it before that.</param>
    public CallInHand(SlowCalls calls, CallerConnection connection, McpServer caller, JsonRpcRequest request, long arrived, TimeSpan waited)
    {
        _calls = calls;
        _caller = caller;
        _id = request.Id;
        _asks = WhatItAsks(request);
        _arrived = arrived;
        _waited = waited;
        _work = CancellationTokenSource.CreateLinkedTokenSource(calls.Ending);
        Work = _work.Token;
        Connection = connection;
        Tool = BrowserProxy.ToolNameOf(request);
        Came = connection.NextMoment();
    }

    /// <summary>The connection the call came on.</summary>
    public CallerConnection Connection { get; }

    /// <summary>The tool the call names.</summary>
    public string Tool { get; }

    /// <summary>What ends the work: the client's cancel while the request is open, or the background's end.</summary>
    public CancellationToken Work { get; }

    /// <summary>When it came, in the order of its connection (<see cref="CallerConnection.NextMoment"/>).</summary>
    public long Came { get; }

    /// <summary>Whether it repeats a call that had answered <c>still_running</c>, and waits for that one's result.</summary>
    public bool JoinsAnother
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    }

    /// <summary>Whether its result is on its way to a request that asked for it, so that no repeat joins it any more.</summary>
    public bool IsHandedOver
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    }

    /// <summary>
    /// Whether the call may turn late. The wait for a result may not, and neither may a repeat
    /// that joined another call: each has a bound of its own and answers what the call it waits
    /// for would.
    /// </summary>
    public bool MayTurnLate => !JoinsAnother && !string.Equals(Tool, SessionToolSurface.WaitForResult, StringComparison.Ordinal);

    /// <summary>The value its result is fetched under, once it has turned late.</summary>
    public string? Value { get; private set; }

    /// <summary>The session the call named, read once it has turned late.</summary>
    public SessionPath? Session { get; private set; }

    /// <summary>Whether its caller has been told that it is still running.</summary>
    public bool IsLate
    {
        get
        {
            lock (_gate)
            {
                return _late;
            }
        }
    }

    /// <summary>Completes once this request is owed nothing: its work is done, or its client has gone. It fails with what the work threw.</summary>
    public Task NothingIsOwed => _nothingIsOwed.Task;

    /// <summary>Completes once the work is done, however it ended.</summary>
    public Task WorkIsDone => _workIsDone.Task;

    /// <summary>The result of a call that turned late, or <see langword="null"/> when it was released before it came.</summary>
    public Task<CallAnswer?> Ready => _ready.Task;

    /// <summary>Whether a call that has just come is this one sent again, after its caller was told that it is still running.</summary>
    /// <remarks>
    /// Asked under the store's lock, which is the one place the arguments of two calls are read
    /// side by side, so it takes no lock of this call's.
    /// </remarks>
    /// <param name="call">The call that has just come.</param>
    /// <returns>Whether it is to have this one's result.</returns>
    public bool IsRepeatedBy(CallInHand call)
    {
        ArgumentNullException.ThrowIfNull(call);

        var told = Volatile.Read(ref _told);

        return ReferenceEquals(call.Connection, Connection)
            && string.Equals(call.Tool, Tool, StringComparison.Ordinal)
            && told < call.Came
            && !IsHandedOver
            && (!_ready.Task.IsCompleted || Connection.LastCall < told)
            && _asks is not null
            && call._asks is not null
            && JsonNode.DeepEquals(_asks, call._asks);
    }

    /// <summary>
    /// What a call asks for: its arguments but for <c>why</c>, a copy of them as they came, or
    /// nothing for a call that cannot be read and is refused for that.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The arguments, or <see langword="null"/>.</returns>
    private static JsonObject? WhatItAsks(JsonRpcRequest request)
    {
        if (request.Params is not JsonObject parameters || WireJson.Fault(parameters) is not null)
        {
            return null;
        }

        var given = parameters["arguments"];

        if (given is not (null or JsonObject) || WireJson.Fault(given) is not null)
        {
            return null;
        }

        var asks = given?.DeepClone().AsObject() ?? [];

        _ = asks.Remove(SessionToolSurface.WhyParameter);
        return asks;
    }

    /// <summary>Records the session the call names, as it named it.</summary>
    /// <param name="session">The path in the call, or <see langword="null"/>.</param>
    public void Names(string? session) => Volatile.Write(ref _named, session);

    /// <summary>Records what the call waits for before it can begin, for the <c>still_running</c> answers.</summary>
    /// <remarks>
    /// <b>Added 2026-12-28</b>, the maintainer's 260.15 and 260.16: a call whose browser is
    /// still being downloaded says how far that is.
    /// </remarks>
    /// <param name="sentence">One or two sentences, or <see langword="null"/> once it waits for nothing.</param>
    public void WaitsFor(string? sentence) => Volatile.Write(ref _waitingFor, sentence);

    /// <summary>How long ago the call reached the relay.</summary>
    /// <returns>The time.</returns>
    public TimeSpan SinceItCame() => _waited + _calls.Time.GetElapsedTime(_arrived);

    /// <summary>Ties the call to the session it drives, whose countdown it holds while somebody can still want it.</summary>
    /// <param name="driving">The call's scope in the session.</param>
    public void Drives(LiveSession.DrivingScope driving)
    {
        lock (_gate)
        {
            _driving = driving;
            JudgeTheHold();
        }
    }

    /// <summary>
    /// Takes the call's one answer: sends it while the request is open, keeps it when the
    /// caller was told that the call is still running, and drops it when nobody is there who
    /// could ever ask for it.
    /// </summary>
    /// <param name="answer">The answer.</param>
    /// <returns>The send, or nothing.</returns>
    public async Task AnswerAsync(CallAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        lock (_gate)
        {
            if (_answered)
            {
                return;
            }

            _answered = true;

            if (_late)
            {
                Keep(answer);
                return;
            }

            if (!Connection.IsOpen)
            {
                return;
            }
        }

        // One the client cancelled is not sent, and nobody was told anything.
        if (!Work.IsCancellationRequested)
        {
            answer.GoesOut?.Invoke();
        }

        await _caller.SendMessageAsync(answer.For(_id, Connection), Work).ConfigureAwait(false);
    }

    /// <summary>Hands another call's result to this request, when it is still open.</summary>
    /// <remarks>
    /// <b>Never cancelled half way</b>: the send takes no token of the caller's, because a frame
    /// that has begun is written to its end whatever a token says, and the result would then be
    /// kept although it went out. A client that goes while it is written is read off the
    /// connection afterwards: the transport drops a frame for a pipe that has closed without
    /// a word, so what counts is whether the connection still stands.
    /// </remarks>
    /// <param name="answer">The result.</param>
    /// <returns>Whether it was handed over.</returns>
    public async Task<bool> HandOverAsync(CallAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        lock (_gate)
        {
            if (_answered || _cancelled || !Connection.IsOpen)
            {
                return false;
            }

            _answered = true;
        }

        try
        {
            await SendAsync(answer).ConfigureAwait(false);
        }
        catch (Exception broken) when (broken is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }

        return Connection.IsOpen;
    }

    /// <summary>Sends an answer to this request.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>The send.</returns>
    public Task SendAsync(CallAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        answer.GoesOut?.Invoke();
        return _caller.SendMessageAsync(answer.For(_id, Connection), CancellationToken.None);
    }

    /// <summary>Turns the call late when its bound has run out with no answer, and gives it its value.</summary>
    /// <returns>Whether it is late, so its caller is owed <c>still_running</c>.</returns>
    public bool TurnsLate()
    {
        var session = SessionManager.Located(Volatile.Read(ref _named));

        lock (_gate)
        {
            if (_answered || _cancelled || _done || !MayTurnLate || !Connection.IsOpen || Work.IsCancellationRequested)
            {
                return false;
            }

            _late = true;
            Session = session;

            // Before the value is given: from then on a call that comes is compared with this one.
            Volatile.Write(ref _told, Connection.NextMoment());
            Value = _calls.Register(this);

            // Before still_running goes out, so the client's relay has a call in flight without a break.
            Connection.TurnedLate();
            return true;
        }
    }

    /// <summary>The answer that says the call is still running.</summary>
    /// <param name="value">The value its result is fetched under.</param>
    /// <returns>The answer.</returns>
    public CallAnswer StillRunning(string value) =>
        CallAnswer.Text(StillRunningText.Of(value, Tool, SinceItCame(), Session?.FullPath, Volatile.Read(ref _waitingFor)), isError: false);

    /// <summary>Records that somebody asked for the result, which keeps the call wanted for another hour.</summary>
    public void AskedFor()
    {
        lock (_gate)
        {
            if (_done)
            {
                return;
            }

            _asked = _calls.Time.GetTimestamp();

            if (_askedTimer is null)
            {
                _askedTimer = _calls.Time.CreateTimer(static state => ((CallInHand)state!).TheHourAfterAskingIsOver(), this, SessionTimes.ResultKeptFor, Timeout.InfiniteTimeSpan);
            }
            else
            {
                _ = _askedTimer.Change(SessionTimes.ResultKeptFor, Timeout.InfiniteTimeSpan);
            }

            JudgeTheHold();
        }
    }

    /// <summary>The client cancelled this request: its work ends, unless the request has its answer.</summary>
    public void TheClientCancelled()
    {
        lock (_gate)
        {
            if (_late || _done)
            {
                return;
            }

            _cancelled = true;
        }

        EndTheWork();
    }

    /// <summary>
    /// The client that made the call has gone. The call goes on, held from here only while
    /// somebody asks for it; a wait ends, because nobody is left to answer.
    /// </summary>
    public void TheClientWent()
    {
        lock (_gate)
        {
            JudgeTheHold();
        }

        _ = _nothingIsOwed.TrySetResult();

        if (!MayTurnLate)
        {
            EndTheWork();
        }
    }

    /// <summary>The work is done. A late call that gave no answer keeps the error its caller would have had.</summary>
    /// <param name="failure">What it threw, or <see langword="null"/>.</param>
    public void WorkEnded(Exception? failure)
    {
        bool wasLate;

        lock (_gate)
        {
            _done = true;
            wasLate = _late;
            _driving = null;
            _askedTimer?.Dispose();
            _askedTimer = null;

            if (_late && !_answered)
            {
                _answered = true;
                Keep(CallAnswer.InternalError);
            }
        }

        if (wasLate)
        {
            Connection.LateCallEnded();
        }

        Connection.Ended(this);

        _ = failure is null ? _nothingIsOwed.TrySetResult() : _nothingIsOwed.TrySetException(failure);

        // Read by nobody when the client went first, and a failure nobody reads is raised at
        // the finaliser's convenience.
        _ = _nothingIsOwed.Task.Exception;
        _ = _workIsDone.TrySetResult();
        _work.Dispose();
    }

    /// <summary>Forgets the call's result, or that there will be one.</summary>
    /// <returns>The value it stood under, or <see langword="null"/> when it was forgotten already.</returns>
    public string? Forget()
    {
        lock (_gate)
        {
            if (_forgotten || !_late)
            {
                return null;
            }

            _forgotten = true;
            _hour?.Dispose();
            _hour = null;
        }

        _ = _ready.TrySetResult(null);
        return Value;
    }

    /// <summary>Keeps the answer for whoever asks for it, for an hour from now.</summary>
    private void Keep(CallAnswer answer)
    {
        if (_forgotten)
        {
            return;
        }

        _hour = _calls.Time.CreateTimer(static state => ((CallInHand)state!)._calls.NobodyFetched((CallInHand)state), this, SessionTimes.ResultKeptFor, Timeout.InfiniteTimeSpan);
        _ = _ready.TrySetResult(answer);
    }

    /// <summary>Holds the session's countdown while somebody can still want the call, and lets it go otherwise. Under the lock.</summary>
    private void JudgeTheHold() =>
        _driving?.HoldsTheCountdown(Connection.IsOpen
            || (_asked is { } at && _calls.Time.GetElapsedTime(at) < SessionTimes.ResultKeptFor));

    private void TheHourAfterAskingIsOver()
    {
        lock (_gate)
        {
            if (_done || _asked is not { } at)
            {
                return;
            }

            // A timer may fire a moment early, and one that fired for an earlier asking has nothing to say.
            var left = SessionTimes.ResultKeptFor - _calls.Time.GetElapsedTime(at);

            if (left > TimeSpan.Zero)
            {
                _ = _askedTimer?.Change(left, Timeout.InfiniteTimeSpan);
                return;
            }

            JudgeTheHold();
        }
    }

    private void EndTheWork()
    {
        try
        {
            _ = _work.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // The work ended in this moment.
        }
    }
}

/// <summary>Source-generated log messages for the calls that take long. No line carries a value.</summary>
internal static partial class SlowCallLog
{
    /// <summary>A call's caller was told that it is still running.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="seconds">After how long.</param>
    [LoggerMessage(
        EventId = 90,
        Level = LogLevel.Information,
        Message = "'{Tool}' was not done after {Seconds} s. Its caller was told that it is still running, and its result is kept for whoever asks for it.")]
    public static partial void TurnedLate(ILogger logger, string tool, double seconds);

    /// <summary>A result was released with nobody having fetched it.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="keptFor">For how long it was kept.</param>
    [LoggerMessage(
        EventId = 91,
        Level = LogLevel.Information,
        Message = "Nobody fetched the result of '{Tool}' in the {KeptFor} after it was ready, so it is released.")]
    public static partial void NeverFetched(ILogger logger, string tool, TimeSpan keptFor);

    /// <summary>A call failed inside BrowserAI after its caller was told that it is still running.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="failure">What it threw.</param>
    [LoggerMessage(
        EventId = 92,
        Level = LogLevel.Error,
        Message = "'{Tool}' failed inside BrowserAI after its caller was told that it is still running. Whoever asks for its result gets an internal error.")]
    public static partial void FailedLate(ILogger logger, string tool, Exception failure);

    /// <summary>Calls outlasted the background's end.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="calls">How many.</param>
    /// <param name="bound">How long was waited.</param>
    [LoggerMessage(
        EventId = 93,
        Level = LogLevel.Warning,
        Message = "{Calls} call(s) still ran {Bound} after the background began to end. The sessions are closed all the same.")]
    public static partial void StillRunAtTheEnd(ILogger logger, int calls, TimeSpan bound);
}
