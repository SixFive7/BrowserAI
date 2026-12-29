// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using ModelContextProtocol.Protocol;

namespace BrowserAI.Proxy;

/// <summary>The order in which the browser calls of one connection came, session by session.</summary>
/// <remarks>
/// The SDK (2.5.0) handles every message on a thread of its own, so behind it nobody knows the order of the wire. The pump
/// of the connection does, and gives each call its turn there. Calls of two sessions never wait for each other.
/// </remarks>
internal sealed class CallTurns
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, CallLine> _lines = [with(StringComparer.Ordinal)];
    private readonly Dictionary<RequestId, CallTurn> _notTaken = [];
    private bool _ended;

    /// <summary>Gives a call its turn, behind every call of its session that came before it.</summary>
    /// <param name="call">The request's id.</param>
    /// <param name="session">The key of the session it names.</param>
    public void Arrived(RequestId call, string session)
    {
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            if (!_lines.TryGetValue(session, out var line))
            {
                line = new CallLine();
                _lines[session] = line;
            }

            var turn = line.Join();

            // A client that gives two requests one id: the first turn would never be taken.
            if (_notTaken.Remove(call, out var first))
            {
                first.Pass();
            }

            _notTaken[call] = turn;
        }
    }

    /// <summary>Hands a call its turn. Whoever takes it passes it on.</summary>
    /// <returns>The turn, or <see langword="null"/> for a call that waits for no other.</returns>
    public CallTurn? Take(RequestId call)
    {
        lock (_gate)
        {
            return _notTaken.Remove(call, out var turn) ? turn : null;
        }
    }

    /// <summary>The connection has ended. A call that never reached its handler holds nobody up.</summary>
    public void End()
    {
        lock (_gate)
        {
            _ended = true;

            foreach (var turn in _notTaken.Values)
            {
                turn.Pass();
            }

            _notTaken.Clear();
        }
    }
}

/// <summary>The calls of one session in the order they go to its browser, and beside that line the calls that stepped out of it.</summary>
/// <remarks>
/// A call steps aside while it waits for something that the calls behind it do not need. The calls that stand aside keep
/// their order as well, so two recordings that wait for the same program are made in the order they came.
/// </remarks>
internal sealed class CallLine
{
    private readonly Lock _gate = new();
    private CallTurn? _last;
    private CallTurn? _lastAside;

    /// <summary>Gives a place at the end of the line.</summary>
    public CallTurn Join()
    {
        lock (_gate)
        {
            return _last = new CallTurn(this, _last);
        }
    }

    /// <summary>Gives a place at the end of the calls that stand aside.</summary>
    public CallTurn JoinAside()
    {
        lock (_gate)
        {
            return _lastAside = new CallTurn(this, _lastAside);
        }
    }
}

/// <summary>One call's place among the calls of its session, in the line or beside it.</summary>
/// <param name="line">The line it belongs to.</param>
/// <param name="before">The call that came before it, or <see langword="null"/>.</param>
internal sealed class CallTurn(CallLine line, CallTurn? before)
{
    private readonly TaskCompletionSource _passed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once every earlier call has passed its turn on.</summary>
    public Task Comes { get; } = before is null ? Task.CompletedTask : Task.WhenAll(before.Comes, before._passed.Task);

    /// <summary>Lets the next call go. A second time does nothing.</summary>
    public void Pass() => _ = _passed.TrySetResult();

    /// <summary>Steps out of the line, so that the calls behind this one go first. Waits for its turn, which keeps the order among those that step aside.</summary>
    /// <returns>The call's place among the calls that stand aside. This one is passed on.</returns>
    /// <exception cref="OperationCanceledException">The call was cancelled first, and still has this place.</exception>
    public Task<CallTurn> StepAsideAsync(CancellationToken cancellationToken) => MoveAsync(line.JoinAside, cancellationToken);

    /// <summary>Steps back into the line, at its end and behind the calls that stepped aside earlier.</summary>
    /// <returns>The call's place in the line. The one aside is passed on.</returns>
    /// <exception cref="OperationCanceledException">The call was cancelled first, and still has this place.</exception>
    public Task<CallTurn> StepBackAsync(CancellationToken cancellationToken) => MoveAsync(line.Join, cancellationToken);

    private async Task<CallTurn> MoveAsync(Func<CallTurn> join, CancellationToken cancellationToken)
    {
        await Comes.WaitAsync(cancellationToken).ConfigureAwait(false);

        // Before this place is passed on, so that nobody behind it gets in between.
        var place = join();

        Pass();
        return place;
    }
}
