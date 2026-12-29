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
    private readonly Dictionary<string, CallTurn> _newest = [with(StringComparer.Ordinal)];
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

            var turn = new CallTurn(_newest.GetValueOrDefault(session));

            _newest[session] = turn;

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

/// <summary>One call's place among the calls of its session.</summary>
/// <param name="before">The call that came before it, or <see langword="null"/>.</param>
internal sealed class CallTurn(CallTurn? before)
{
    private readonly TaskCompletionSource _passed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once every earlier call has passed its turn on.</summary>
    public Task Comes { get; } = before is null ? Task.CompletedTask : Task.WhenAll(before.Comes, before._passed.Task);

    /// <summary>Lets the next call go. A second time does nothing.</summary>
    public void Pass() => _ = _passed.TrySetResult();
}
