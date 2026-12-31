// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>The calls held back on one connection. Each of them, sent again unchanged, goes through.</summary>
/// <remarks>
/// <para>
/// The memory ends with the connection and has no time limit, and another call in between resets nothing.
/// </para>
/// <para>
/// A repeat counts only when it came in after the caller had the answer. Of two equal calls sent side by side both
/// are held back, because neither caller had read anything yet. The relay sees that order, and numbers what it reads. A hold-back is used up when the call has gone
/// through and not when it was repeated, so a repeat that fails for another reason is not held back again.
/// </para>
/// </remarks>
internal sealed class HeldBackCalls
{
    private readonly Lock _gate = new();
    private readonly Dictionary<HeldBackCall, long> _told = [];

    /// <summary>Whether this connection was told that a call is held back before the call came, so that it is a repeat and goes through.</summary>
    /// <param name="call">The call.</param>
    /// <param name="came">Its place among what its caller sent (<see cref="Proxy.CallInHand.Place"/>).</param>
    public bool WasTold(HeldBackCall call, long came)
    {
        lock (_gate)
        {
            return _told.TryGetValue(call, out var told) && told < came;
        }
    }

    /// <summary>Records that the caller now has the answer that holds a call back.</summary>
    /// <param name="call">The call.</param>
    /// <param name="moment">The place of the last message that came before the caller had it.</param>
    public void Tell(HeldBackCall call, long moment)
    {
        lock (_gate)
        {
            // The first answer counts: one to an equal call sent beside it says nothing new.
            _ = _told.TryAdd(call, moment);
        }
    }

    /// <summary>A call that was held back has gone through, so the same call later is a new choice.</summary>
    public void WentThrough(HeldBackCall? call)
    {
        if (call is null)
        {
            return;
        }

        lock (_gate)
        {
            _ = _told.Remove(call);
        }
    }
}
