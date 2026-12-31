// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A clock on which no time passes, with timers that run as those of the PC. What BrowserAI goes on trying for some time it
/// then goes on trying for as long as the test needs, so a busy PC decides nothing.
/// </summary>
/// <remarks>
/// A program that something else on the PC holds for a moment is waited out by itself, which <see cref="ManualClock"/> leaves
/// to the test.
/// </remarks>
internal sealed class StandingClock : TimeProvider
{
    private int _waits;

    /// <summary>How many times something has waited on this clock.</summary>
    public int Waits => Volatile.Read(ref _waits);

    /// <inheritdoc/>
    public override long GetTimestamp() => 0;

    /// <inheritdoc/>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        _ = Interlocked.Increment(ref _waits);
        return base.CreateTimer(callback, state, dueTime, period);
    }
}
