// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Relay;

/// <summary>The moment a relay's activity countdown runs out, on the PC's clock.</summary>
/// <remarks>
/// It is a moment, because a relay and its background are two processes and the PC's clock is what they share. That clock
/// can be set back meanwhile, and the moment would then lie further away than the countdown is long, with every update
/// waiting for it. So the time that passed is counted as well, and the earlier of the two is the answer.
/// </remarks>
internal sealed class IdleMoment
{
    private readonly TimeProvider _clock;
    private readonly long _from;
    private readonly TimeSpan _left;

    /// <summary>Starts counting.</summary>
    /// <param name="clock">The clock it is read by.</param>
    /// <param name="planned">When the countdown runs out if nothing moves the clock. At most a whole countdown from now is believed.</param>
    public IdleMoment(TimeProvider clock, DateTimeOffset planned)
    {
        ArgumentNullException.ThrowIfNull(clock);

        _clock = clock;
        _from = clock.GetTimestamp();

        var left = planned - clock.GetUtcNow();
        _left = left < RelayConstants.IdleCountdown ? left : RelayConstants.IdleCountdown;
        Planned = planned;
    }

    /// <summary>The moment as it was planned, whatever the clock was set to since.</summary>
    public DateTimeOffset Planned { get; }

    /// <summary>The moment, as the clock reads now.</summary>
    public DateTimeOffset At
    {
        get
        {
            var counted = _clock.GetUtcNow() + _left - _clock.GetElapsedTime(_from);
            return counted < Planned ? counted : Planned;
        }
    }
}
