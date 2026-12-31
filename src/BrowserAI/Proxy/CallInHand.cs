// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Sessions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BrowserAI.Proxy;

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
    private readonly RelayArrival? _relayed;
    private readonly CancellationTokenSource _work;
    private readonly TaskCompletionSource _nothingIsOwed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _workIsDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<CallAnswer?> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private CallTurn? _turn;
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

    public CallInHand(SlowCalls calls, CallerConnection connection, McpServer caller, JsonRpcRequest request, long arrived, long came, RelayArrival? relayed, CallTurn? turn)
    {
        _calls = calls;
        _caller = caller;
        _id = request.Id;
        _asks = WhatItAsks(request);
        _arrived = arrived;
        _relayed = relayed;
        _turn = turn;
        _work = CancellationTokenSource.CreateLinkedTokenSource(calls.Ending);
        Work = _work.Token;
        Connection = connection;
        Tool = BrowserProxy.ToolNameOf(request);
        Came = came;
    }

    public CallerConnection Connection { get; }

    public string Tool { get; }

    /// <summary>What ends the work: the client's cancel while the request is open, or the background's end.</summary>
    public CancellationToken Work { get; }

    /// <summary>When it came, in the order of its connection (<see cref="CallerConnection.NextMoment"/>).</summary>
    public long Came { get; }

    /// <summary>Its place among what its caller sent: the relay's number for it, or <see cref="Came"/> when no relay said one.</summary>
    /// <remarks>
    /// Only the relay sees a call come while an answer is still being written to its client. Here such a call comes after
    /// the word that the client has that answer.
    /// </remarks>
    public long Place => _relayed?.Number ?? Came;

    /// <summary>Whether it repeats a call that answered <c>still_running</c>, and waits for that one's result.</summary>
    public bool JoinsAnother
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    }

    /// <summary>Whether the session it names was made by it, so that a delete of that session takes its result along although it still runs.</summary>
    public bool MadeItsSession
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    }

    /// <summary>Whether the session it is about was deleted while it ran, which takes its result along.</summary>
    public bool ItsSessionWasDeleted
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    }

    /// <summary>Whether <c>still_running</c> may be said of the call itself. A wait and a repeat say it of the call they wait for.</summary>
    public bool MayTurnLate => !JoinsAnother && !string.Equals(Tool, SessionToolSurface.WaitForResult, StringComparison.Ordinal);

    /// <summary>The value its result is fetched under, once it has turned late.</summary>
    public string? Value { get; private set; }

    /// <summary>The session the call named, or <see langword="null"/> before its work has read that.</summary>
    public SessionPath? Session
    {
        get => Volatile.Read(ref field);
        private set => Volatile.Write(ref field, value);
    }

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

    /// <summary>Whether a call of the same tool that came at a moment can be this one sent again after <c>still_running</c>, as far as the order of the calls goes.</summary>
    /// <remarks>
    /// Any call that came after this one counts as one in between, also one that came before <c>still_running</c> went out: an
    /// app can send several calls at once, and what the later ones did is not in this one's result. Called under the
    /// connection's lock, so it does not take this call's.
    /// </remarks>
    /// <param name="tool">The other call's tool.</param>
    /// <param name="came">When that call came.</param>
    /// <param name="lastCall">When the connection's newest call came that was made for itself.</param>
    public bool CanBeRepeated(string tool, long came, long lastCall) =>
        string.Equals(tool, Tool, StringComparison.Ordinal)
        && Volatile.Read(ref _told) < came
        && (!_ready.Task.IsCompleted || lastCall <= Came);

    /// <summary>Whether it asks for the same as another call (<see cref="WhatItAsks"/>). Not when either cannot be read.</summary>
    /// <remarks>
    /// As elements, because the comparison of nodes throws at a name that comes twice further down. Half a character beside such
    /// a name passes the look and throws here. Either would end the connection.
    /// </remarks>
    public bool Asks(JsonObject? asks)
    {
        try
        {
            return _asks is not null && asks is not null && JsonElement.DeepEquals(JsonElement.Parse(_asks.ToJsonString()), JsonElement.Parse(asks.ToJsonString()));
        }
        catch (Exception failure) when (WireJson.IsUnreadable(failure))
        {
            return false;
        }
    }

    /// <summary>A copy of a call's arguments without <c>why</c>, or <see langword="null"/> for a call that cannot be read.</summary>
    public static JsonObject? WhatItAsks(JsonRpcRequest request)
    {
        // The look that the call itself gets: one that is refused must not have another call's result.
        if (request.Params is not JsonObject parameters || BrowserProxy.WhatCannotBeRead(request) is not null)
        {
            return null;
        }

        var given = parameters["arguments"];

        if (given is not (null or JsonObject))
        {
            return null;
        }

        var asks = given?.DeepClone().AsObject() ?? [];

        _ = asks.Remove(SessionToolSurface.WhyParameter);
        return asks;
    }

    /// <summary>Records which session the call is about. A call that waited in the relay can have turned late before its work comes to this.</summary>
    /// <param name="session">The session's path, as the call wrote it.</param>
    public void Names(string? session) => Session = SessionManager.Located(session);

    /// <summary>Records what the call waits for before it can begin, such as a download, for the <c>still_running</c> answers.</summary>
    /// <param name="sentence">One or two sentences, or <see langword="null"/> once it waits for nothing.</param>
    public void WaitsFor(string? sentence) => Volatile.Write(ref _waitingFor, sentence);

    /// <summary>Waits until every call to the same session that came before this one has gone to the browser, or will not go.</summary>
    /// <remarks>It waits for the others to be sent and not for their answers. The turn passes on by itself when the call's work ends.</remarks>
    public Task ItsTurnAsync(CancellationToken cancellationToken) =>
        _turn?.Comes.WaitAsync(cancellationToken) ?? Task.CompletedTask;

    /// <summary>Lets the session's next call go to the browser.</summary>
    public void PassesItsTurn() => _turn?.Pass();

    /// <summary>Whether an earlier call to the same session stepped aside and has not gone to the browser yet. Asked in this call's turn.</summary>
    public bool OneStoodAsideBefore => _turn is { OneStoodAsideBefore: true };

    /// <summary>
    /// Goes behind the earlier calls that stepped aside, for a call that needs what those waited for. Called in its turn,
    /// and it returns in its turn.
    /// </summary>
    /// <remarks>It steps aside too and does not wait in the line, because the ones it lets go first come back behind it there.</remarks>
    public async Task LetsThoseAsideGoFirstAsync(CancellationToken cancellationToken)
    {
        if (OneStoodAsideBefore)
        {
            await StepsAsideAsync(cancellationToken).ConfigureAwait(false);
            await StepsBackAsync(cancellationToken).ConfigureAwait(false);
            await ItsTurnAsync(cancellationToken).ConfigureAwait(false);
        }
    }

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

    /// <summary>How long ago the call reached the relay, or this process when no relay said when.</summary>
    /// <remarks>
    /// One subtraction, because this process can stand still between any two readings: of an age made up of two parts,
    /// what went by between them would be missing.
    /// </remarks>
    public TimeSpan SinceItCame() => _relayed is { At: var at } ? _calls.AwakeSince(at) : _calls.Time.GetElapsedTime(_arrived);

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
    /// <remarks>
    /// What an answer sets off, such as that a warning was given, counts once the client has it. The relay can have
    /// answered the request itself by the time this answer comes to it, as in <see cref="HandOverAsync"/>.
    /// </remarks>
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

        // An answer to a cancelled call is not sent, so nothing is announced for it.
        if (answer.GoesOut is not { } goesOut || Work.IsCancellationRequested)
        {
            await _caller.SendMessageAsync(answer.For(_id, Connection), Work).ConfigureAwait(false);
            return;
        }

        // What is announced is sent as well: the relay goes by the next answer to this request.
        await Connection.AnnounceAsync(_id, lastRead => goesOut(Connection, lastRead)).ConfigureAwait(false);
        await _caller.SendMessageAsync(answer.For(_id, Connection), CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Hands another call's result to this request, when it is still open.</summary>
    /// <remarks>
    /// Written is not received: the relay may have answered the request itself, and the transport drops a message for a closed
    /// pipe without an error. So the relay is asked what became of it. The send cannot be cancelled, because a message that was
    /// begun is written to its end.
    /// </remarks>
    /// <param name="answer">The result.</param>
    /// <param name="received">What to do once the client has it.</param>
    public async Task HandOverAsync(CallAnswer answer, Action received)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(received);

        lock (_gate)
        {
            if (_answered || _cancelled || !Connection.IsOpen)
            {
                return;
            }

            _answered = true;
        }

        try
        {
            await Connection.AnnounceAsync(_id, theClientHasIt).ConfigureAwait(false);
            await _caller.SendMessageAsync(answer.For(_id, Connection), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception broken) when (broken is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The pipe broke, so nobody says that the client has it.
        }

        void theClientHasIt(long lastRead)
        {
            answer.GoesOut?.Invoke(Connection, lastRead);
            received();
        }
    }

    public Task SendAsync(CallAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);

        return _caller.SendMessageAsync(answer.For(_id, Connection), CancellationToken.None);
    }

    /// <summary>Turns the call late when it has no answer yet, and gives it its value.</summary>
    /// <returns>Whether it is late, so that its caller is owed <c>still_running</c>.</returns>
    public bool TurnsLate()
    {
        lock (_gate)
        {
            if (_answered || _cancelled || _done || !MayTurnLate || !Connection.IsOpen || Work.IsCancellationRequested)
            {
                return false;
            }

            _late = true;

            // Before the value is given: from then on a call that comes is compared with this one. The same call that
            // comes before the client has read still_running joins too, and its answer says so. Counted from later on, a
            // repeat could run the work twice, and that is worse than one click where two were meant.
            Volatile.Write(ref _told, Connection.NextMoment());
            Value = _calls.Register(this);

            // Before still_running goes out, so that an update sees a call in flight without a gap.
            Connection.TurnedLate(this);

            if (_forgotten)
            {
                // Its session was deleted while it ran, so nothing may stand under the value.
                _ = _calls.TakesBack(this, Value);
            }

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

    /// <summary>Forgets the call's result, or that there will be one. A call that is not late yet still answers its own request.</summary>
    /// <returns>The value it stands under, or <see langword="null"/> when it has none or was forgotten already.</returns>
    public string? Forget()
    {
        string? value;

        lock (_gate)
        {
            if (_forgotten)
            {
                return null;
            }

            _forgotten = true;
            _hour?.Dispose();
            _hour = null;
            value = Value;
        }

        _ = _ready.TrySetResult(null);
        return value;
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
