// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.Cryptography;
using BrowserAI.Relay;
using BrowserAI.Runtime;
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
/// A result stays under its value until its caller has it, and not only until it was written: the relay may have answered
/// that caller itself by then.
/// </para>
/// <para>
/// A caller that sends its call again instead of asking for the result gets the first call's result, so that a click is
/// not made twice (<see cref="CallArrival"/>).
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
    private readonly AwakeClock _awake;
    private readonly ILogger _logger;
    private int _waiting;
    private int _disposed;

    /// <param name="sessions">The sessions the calls are about.</param>
    /// <param name="clock">The clock every limit here runs on.</param>
    /// <param name="awake">The clock on which a relay says when a call reached it.</param>
    /// <param name="logger">The background's log.</param>
    public SlowCalls(SessionManager sessions, TimeProvider clock, AwakeClock awake, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(awake);
        ArgumentNullException.ThrowIfNull(logger);

        _sessions = sessions;
        _awake = awake;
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

    /// <summary>How many calls run now, with those whose client has gone.</summary>
    public int Running
    {
        get
        {
            lock (_gate)
            {
                return _running.Count;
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

        var arrived = Time.GetTimestamp();
        var (came, first) = connection.TakeArrival(request);
        var call = new CallInHand(this, connection, caller, request, arrived, came, connection.TakeReachedTheRelay(request.Id), connection.TakeTurn(request.Id));

        if (first is not null)
        {
            call.JoinsAnother = true;

            // It waits for a result and sends nothing.
            call.PassesItsTurn();
        }

        lock (_gate)
        {
            _ = _running.Add(call);
        }

        connection.Began(call);

        using var answered = new CancellationTokenSource();

        // The limit starts before the work, so that whoever sees the work begin knows that the limit runs.
        var bound = call.MayTurnLate ? BoundAsync(call, answered.Token) : Task.Delay(Timeout.InfiniteTimeSpan, answered.Token);

        _ = Task.Run(() => DoAsync(call, first is null ? work : (repeat, token) => JoinAsync(repeat, first, token)), CancellationToken.None);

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
    /// The result only counts as fetched once a client has it. When several requests wait for it, each of them gets it.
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

    /// <summary>Answers a repeat with the result of the call it repeats, or says that its session was deleted meanwhile.</summary>
    /// <remarks>It never runs by itself: an <c>init</c> would make the session anew that somebody had just deleted.</remarks>
    private async Task JoinAsync(CallInHand repeat, CallInHand first, CancellationToken cancellationToken)
    {
        // Every call that names an open session starts its countdown again, and this one names it.
        _sessions.NoteActivity(first.Session?.FullPath);

        if (!await AnswerWithTheResultOfAsync(repeat, first, first.Value!, cancellationToken).ConfigureAwait(false))
        {
            // Only the deletion of its session releases a call before its result is there.
            await repeat.AnswerAsync(CallAnswer.Text(SessionErrors.SessionWasDeletedWhileTheCallWaited(first.Session!.FullPath, another: false), isError: true)).ConfigureAwait(false);
        }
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

        await asking.HandOverAsync(asking.JoinsAnother ? answer with { ForARepeat = true } : answer, () => _ = Release(call)).ConfigureAwait(false);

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

    internal bool Release(CallInHand call) => call.Forget() is { } value && TakesBack(call, value);

    /// <summary>Takes a value back, so that nothing stands under it any more.</summary>
    internal bool TakesBack(CallInHand call, string value)
    {
        call.Connection.Forgets(call);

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
    /// <remarks>
    /// It goes by the calls there are now and not by the folder: a session made later at the same path keeps its results. A
    /// call that still runs is among them, because it can have read the session and turn late after this. An <c>init</c> that
    /// has not made its session yet is not: it waits for the folder, which the delete has, and makes one of its own.
    /// </remarks>
    private void ForgetTheResultsOf(SessionPath session)
    {
        CallInHand[] calls;

        lock (_gate)
        {
            calls = [.. _late.Values.Union(_running)];
        }

        foreach (var call in calls)
        {
            if (call.Session is { } about
                && string.Equals(about.Key, session.Key, StringComparison.Ordinal)
                && !string.Equals(call.Tool, SessionToolSurface.Destroy, StringComparison.Ordinal)
                && (call.Ready.IsCompleted || call.MadeItsSession || !string.Equals(call.Tool, SessionToolSurface.Init, StringComparison.Ordinal)))
            {
                call.ItsSessionWasDeleted = true;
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

    /// <summary>
    /// How long ago a moment was that a relay named. A busy PC can hold a call up for seconds in the relay, in the pipe and
    /// in this process, and its caller has been waiting all that time.
    /// </summary>
    /// <param name="at">The moment, in milliseconds on the <see cref="AwakeClock"/>.</param>
    public TimeSpan AwakeSince(long at) =>
        TimeSpan.FromMilliseconds(Math.Clamp((_awake.GetTimestamp() / TimeSpan.TicksPerMillisecond) - at, 0, int.MaxValue));

    private Task BoundAsync(CallInHand call, CancellationToken cancellationToken)
    {
        var left = RelayConstants.AnswerWithin - call.SinceItCame();

        return left > TimeSpan.Zero ? Task.Delay(left, Time, cancellationToken) : Task.CompletedTask;
    }

    /// <summary>Tells the caller of a call that turned late how to get its result, or that there will be none.</summary>
    private async Task SayStillRunningAsync(CallInHand call)
    {
        var log = LoggerFor(call);

        // No value is said that nothing stands under any more: the caller would ask for it in vain.
        if (call is { ItsSessionWasDeleted: true, Session: { } deleted })
        {
            SlowCallLog.TurnedLateWithoutItsSession(log, call.Tool, RelayConstants.AnswerWithin.TotalSeconds);

            await call.SendAsync(CallAnswer.Text(StillRunningText.OfADeletedSession(call.Tool, deleted.FullPath), isError: true)).ConfigureAwait(false);
            return;
        }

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

            if (call.ItsSessionWasDeleted)
            {
                SlowCallLog.FailedWithoutItsSession(log, call.Tool, failure);
            }
            else
            {
                SlowCallLog.FailedLate(log, call.Tool, failure);
            }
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
