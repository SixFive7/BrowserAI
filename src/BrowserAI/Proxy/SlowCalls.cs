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

/// <summary>Every <c>tools/call</c> that is running, and the results of those that took longer than their caller could wait.</summary>
/// <remarks>
/// <para>
/// An app gives a call up after a while; the shortest limit known is DeepSeek Harness's 60 s. So every call is answered
/// within <see cref="RelayConstants.AnswerWithin"/>: with its own answer, or with <c>still_running</c> and a value under
/// which <c>browserai_wait_for_result</c> gets the answer later. A result can be fetched once and is kept for
/// <see cref="SessionTimes.ResultKeptFor"/>.
/// </para>
/// <para>
/// The value is a secret, so that no other chat can take the result. It is in the answer to the caller and in no log.
/// </para>
/// <para>
/// There is one store for the whole background, so a result can be fetched on another connection than the call came on.
/// </para>
/// <para>
/// A caller that sends its call again instead of asking for the result gets the first call's result, so that a click is
/// not made twice (<see cref="TheFirstOf"/>).
/// </para>
/// </remarks>
internal sealed class SlowCalls : IAsyncDisposable
{
    private const int ValueBytes = 16;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, CallInHand> _late = [with(StringComparer.Ordinal)];
    private readonly HashSet<CallInHand> _running = [];
    private readonly CancellationTokenSource _ending = new();
    private readonly SessionManager _sessions;
    private readonly ILogger _logger;
    private int _waiting;
    private int _disposed;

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

    /// <summary>Whether the call under a value is done and its result not fetched yet.</summary>
    public bool IsReady(string value)
    {
        lock (_gate)
        {
            return _late.TryGetValue(value, out var call) && call.Ready.IsCompleted;
        }
    }

    /// <summary>Does the work of one call, and answers its caller with the result or, when that takes too long, with <c>still_running</c>.</summary>
    /// <remarks>
    /// The work belongs to the background and not to the request: it goes on after <c>still_running</c>, and after the client
    /// has gone. The client's cancel only reaches it before <c>still_running</c> has gone out.
    /// </remarks>
    /// <param name="connection">The connection the call came on.</param>
    /// <param name="caller">The server to answer through.</param>
    /// <param name="request">The call.</param>
    /// <param name="work">What the call does. It hands its one answer to <see cref="CallInHand.AnswerAsync"/>.</param>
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

        // The SDK handles the calls of a connection side by side, so nothing here knows which came first. For what
        // goes on to a browser, the call's turn does.
        var arrived = Time.GetTimestamp();
        var call = new CallInHand(this, connection, caller, request, arrived, connection.TakeWaited(request.Id), connection.TakeTurn(request.Id));
        var first = TheFirstOf(call);

        if (first is not null)
        {
            call.JoinsAnother = true;

            // It waits for a result and sends nothing.
            call.PassesItsTurn();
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

        // The limit starts before the work, so that whoever sees the work begin knows that the limit runs.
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

                // Throws what the work threw, for the SDK to answer.
                await call.NothingIsOwed.ConfigureAwait(false);
            }
            finally
            {
                await answered.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Answers a request for the result under a value: with the result, or with <c>still_running</c> when it has waited as long as it may.</summary>
    /// <remarks>
    /// The result only counts as fetched when it was written to a request that was still open. When several requests wait for
    /// it, each of them gets it.
    /// </remarks>
    /// <param name="wait">The request that asks.</param>
    /// <param name="value">The value it gave.</param>
    /// <param name="cancellationToken">Ends the wait: the client cancelled or has gone, or the background ends.</param>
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

        // Not answered: the result was released during the wait, because its session was deleted.
        if (!await AnswerWithTheResultOfAsync(wait, call, value, cancellationToken).ConfigureAwait(false))
        {
            await wait.AnswerAsync(CallAnswer.Text(SessionErrors.NoResultUnderThatCall(), isError: true)).ConfigureAwait(false);
        }
    }

    /// <summary>The call that a new one repeats, or <see langword="null"/> when the new one is a call of its own.</summary>
    /// <remarks>
    /// A repeat has the same tool and the same arguments apart from <c>why</c>, comes on the same connection, and comes after
    /// the first one's <c>still_running</c> went out. Two equal calls sent side by side both run, because two clicks can both
    /// be meant. Once the first call is done, a repeat only joins it when its caller made no other call in between, because
    /// that call can have changed what the same call would do now.
    /// </remarks>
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

    /// <summary>Answers a repeat with the result of the call it repeats. When that was released meanwhile, the repeat runs like any other call.</summary>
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

    /// <summary>Answers one request with another call's result, or with <c>still_running</c> when it has waited as long as it may.</summary>
    /// <param name="asking">The request: a wait for a result, or a repeat of the call.</param>
    /// <param name="call">The call whose result it gets.</param>
    /// <param name="value">The value the result stands under.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>Whether it was answered. Not when the result was released before it came.</returns>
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

        // Before it goes out: once its caller has read this, it may send the same call again to run it anew,
        // and that one must not join.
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
    /// Call this before the sessions are closed. It waits no longer than <see cref="SessionTimes.BrowserCloseCap"/>, the longest
    /// time a call that cannot be cancelled closes a browser for.
    /// </remarks>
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
            await Task.WhenAll(running.Select(static call => call.WorkIsDone)).WaitAsync(SessionTimes.BrowserCloseCap, Time).ConfigureAwait(false);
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

    /// <summary>The time a result is kept is over.</summary>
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

    /// <summary>Forgets the results of every call about a session that was deleted, apart from the delete's own.</summary>
    /// <remarks>It goes by the calls there are now and not by the folder: a session made later at the same path keeps its results.</remarks>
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
    /// <returns>Whether it came in time.</returns>
    private async Task<bool> IsReadyInTimeAsync(CallInHand wait, Task ready, CancellationToken cancellationToken)
    {
        using var over = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var bound = BoundAsync(wait, over.Token);

        // Counted here, so that whoever reads the count knows that the limit runs.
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

    /// <summary>The session's own log for a call about one that is open here, and the background's for any other.</summary>
    private ILogger LoggerFor(CallInHand call) =>
        call.Session is { } about && _sessions.Find(about.FullPath) is { } live ? live.Logger : _logger;
}

/// <summary>One <c>tools/call</c>, from the moment it came until its work is done and its answer has gone.</summary>
/// <remarks>
/// <para>
/// The answer, the time limit, the client's cancel and the client's leaving all meet under one lock, so that a call gets
/// its own answer or <c>still_running</c>, and never both.
/// </para>
/// <para>
/// A running call holds its session's countdown while somebody can still want it: while its client is there, and after
/// that for <see cref="SessionTimes.ResultKeptFor"/> since somebody last asked for the result. Then the countdown runs,
/// and the close of the browser ends the call.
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

    private CallTurn? _turn;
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

    public CallInHand(SlowCalls calls, CallerConnection connection, McpServer caller, JsonRpcRequest request, long arrived, TimeSpan waited, CallTurn? turn)
    {
        _calls = calls;
        _caller = caller;
        _id = request.Id;
        _asks = WhatItAsks(request);
        _arrived = arrived;
        _waited = waited;
        _turn = turn;
        _work = CancellationTokenSource.CreateLinkedTokenSource(calls.Ending);
        Work = _work.Token;
        Connection = connection;
        Tool = BrowserProxy.ToolNameOf(request);
        Came = connection.NextMoment();
    }

    public CallerConnection Connection { get; }

    public string Tool { get; }

    /// <summary>What ends the work: the client's cancel while the request is open, or the background's end.</summary>
    public CancellationToken Work { get; }

    /// <summary>When it came, in the order of its connection (<see cref="CallerConnection.NextMoment"/>).</summary>
    public long Came { get; }

    /// <summary>Whether it repeats a call that answered <c>still_running</c>, and waits for that one's result.</summary>
    public bool JoinsAnother
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    }

    /// <summary>Whether its result is on its way to a request, so that no repeat joins it any more.</summary>
    public bool IsHandedOver
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    }

    /// <summary>Whether <c>still_running</c> may be said of the call itself. A wait and a repeat say it of the call they wait for.</summary>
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

    /// <summary>Completes once this request is owed nothing: its work is done, or its client has gone. Fails with what the work threw.</summary>
    public Task NothingIsOwed => _nothingIsOwed.Task;

    public Task WorkIsDone => _workIsDone.Task;

    /// <summary>The result of a call that turned late, or <see langword="null"/> when it was released before it came.</summary>
    public Task<CallAnswer?> Ready => _ready.Task;

    /// <summary>Whether a call that has just come is this one sent again after <c>still_running</c>.</summary>
    /// <remarks>Called under the store's lock, so it does not take this call's.</remarks>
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

    /// <summary>A copy of a call's arguments without <c>why</c>, or <see langword="null"/> for a call that cannot be read.</summary>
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

    /// <summary>Records the session path the call names, as it was written.</summary>
    public void Names(string? session) => Volatile.Write(ref _named, session);

    /// <summary>Records what the call waits for before it can begin, such as a download, for the <c>still_running</c> answers.</summary>
    /// <param name="sentence">One or two sentences, or <see langword="null"/> once it waits for nothing.</param>
    public void WaitsFor(string? sentence) => Volatile.Write(ref _waitingFor, sentence);

    /// <summary>Waits until every call to the same session that came before this one has gone to the browser, or will not go.</summary>
    /// <remarks>It waits for the others to be sent and not for their answers. The turn passes on by itself when the call's work ends.</remarks>
    public Task ItsTurnAsync(CancellationToken cancellationToken) =>
        _turn?.Comes.WaitAsync(cancellationToken) ?? Task.CompletedTask;

    /// <summary>Lets the session's next call go to the browser.</summary>
    public void PassesItsTurn() => _turn?.Pass();

    /// <summary>Lets the calls behind this one go first, while it waits for something that they do not need.</summary>
    public async Task StepsAsideAsync(CancellationToken cancellationToken)
    {
        if (_turn is { } turn)
        {
            _turn = await turn.StepAsideAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Takes a new turn, behind the calls that came while it stood aside.</summary>
    public async Task StepsBackAsync(CancellationToken cancellationToken)
    {
        if (_turn is { } aside)
        {
            _turn = await aside.StepBackAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>How long ago the call reached the relay.</summary>
    public TimeSpan SinceItCame() => _waited + _calls.Time.GetElapsedTime(_arrived);

    /// <summary>Ties the call to the session it drives, whose countdown it holds while somebody can still want it.</summary>
    public void Drives(LiveSession.DrivingScope driving)
    {
        lock (_gate)
        {
            _driving = driving;
            JudgeTheHold();
        }
    }

    /// <summary>Takes the call's one answer: sends it while the request is open, keeps it after <c>still_running</c>, and drops it when the client has gone.</summary>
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

        // An answer to a cancelled call is not sent, so it does not count as gone out.
        if (!Work.IsCancellationRequested)
        {
            answer.GoesOut?.Invoke(Connection);
        }

        await _caller.SendMessageAsync(answer.For(_id, Connection), Work).ConfigureAwait(false);
    }

    /// <summary>Hands another call's result to this request, when it is still open.</summary>
    /// <remarks>
    /// The send cannot be cancelled: a message that was begun is written to its end, and the result would be kept although it
    /// went out. The transport also drops a message for a closed pipe without an error, so the connection is asked afterwards.
    /// </remarks>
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

    public Task SendAsync(CallAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        answer.GoesOut?.Invoke(Connection);
        return _caller.SendMessageAsync(answer.For(_id, Connection), CancellationToken.None);
    }

    /// <summary>Turns the call late when it has no answer yet, and gives it its value.</summary>
    /// <returns>Whether it is late, so that its caller is owed <c>still_running</c>.</returns>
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

            // Before still_running goes out, so that an update sees a call in flight without a gap.
            Connection.TurnedLate();
            return true;
        }
    }

    public CallAnswer StillRunning(string value) =>
        CallAnswer.Text(StillRunningText.Of(value, Tool, SinceItCame(), Session?.FullPath, Volatile.Read(ref _waitingFor)), isError: false);

    /// <summary>Records that somebody asked for the result, which keeps the call wanted.</summary>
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

    /// <summary>The client cancelled this request: its work ends, unless the request already has its answer.</summary>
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

    /// <summary>The client has gone. The call goes on; a wait or a repeat ends, because nobody is left to answer.</summary>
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

    /// <summary>The work is done. A late call without an answer keeps the error its caller would have got.</summary>
    /// <param name="failure">What it threw, or <see langword="null"/>.</param>
    public void WorkEnded(Exception? failure)
    {
        // For a call that was refused, cancelled or failed before it was sent.
        PassesItsTurn();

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

        // Reads the failure, because nobody else does when the client went first, and an exception that is
        // never read is reported later as unobserved.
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

    /// <summary>Keeps the answer for whoever asks for it.</summary>
    private void Keep(CallAnswer answer)
    {
        if (_forgotten)
        {
            return;
        }

        _hour = _calls.Time.CreateTimer(static state => ((CallInHand)state!)._calls.NobodyFetched((CallInHand)state), this, SessionTimes.ResultKeptFor, Timeout.InfiniteTimeSpan);
        _ = _ready.TrySetResult(answer);
    }

    /// <summary>Holds the session's countdown while somebody can still want the call. Under the lock.</summary>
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

            // A timer may fire a moment early, or for an earlier asking.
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

/// <summary>Log messages for the calls that take long. None of them holds a value.</summary>
internal static partial class SlowCallLog
{
    [LoggerMessage(
        EventId = 90,
        Level = LogLevel.Information,
        Message = "'{Tool}' was not done after {Seconds} s. Its caller was told that it is still running, and its result is kept for whoever asks for it.")]
    public static partial void TurnedLate(ILogger logger, string tool, double seconds);

    [LoggerMessage(
        EventId = 91,
        Level = LogLevel.Information,
        Message = "Nobody fetched the result of '{Tool}' in the {KeptFor} after it was ready, so it is released.")]
    public static partial void NeverFetched(ILogger logger, string tool, TimeSpan keptFor);

    [LoggerMessage(
        EventId = 92,
        Level = LogLevel.Error,
        Message = "'{Tool}' failed inside BrowserAI after its caller was told that it is still running. Whoever asks for its result gets an internal error.")]
    public static partial void FailedLate(ILogger logger, string tool, Exception failure);

    [LoggerMessage(
        EventId = 93,
        Level = LogLevel.Warning,
        Message = "{Calls} call(s) still ran {Bound} after the background began to end. The sessions are closed all the same.")]
    public static partial void StillRunAtTheEnd(ILogger logger, int calls, TimeSpan bound);
}
