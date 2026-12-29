// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Runtime;

/// <summary>How long an attempt has been running, by the clock a test can replace.</summary>
/// <param name="Clock">The clock.</param>
/// <param name="Started">Its timestamp when the attempt began.</param>
internal readonly record struct AttemptClock(TimeProvider Clock, long Started)
{
    /// <summary>Starts one.</summary>
    public static AttemptClock Start(TimeProvider clock) => new(clock, clock.GetTimestamp());

    /// <summary>How long it has been running.</summary>
    public TimeSpan Elapsed => Clock.GetElapsedTime(Started);
}

/// <summary>The time an install has had while somebody was looking: the attempt's clock, with no more than the longest look counted between two reads.</summary>
/// <remarks>
/// See <see cref="ProvisioningTimers.LongestLook"/>. A gap looks the same whether the computer
/// slept, hibernated or had its virtual machine paused.
/// </remarks>
/// <param name="clock">The attempt's clock.</param>
/// <param name="longestLook">The most that is counted between two reads.</param>
internal sealed class WatchedTime(AttemptClock clock, TimeSpan longestLook)
{
    private TimeSpan _read = clock.Elapsed;
    private TimeSpan _counted = clock.Elapsed;

    /// <summary>Takes one look at the clock and answers the time counted so far.</summary>
    public TimeSpan Read()
    {
        var now = clock.Elapsed;
        var since = now - _read;

        _read = now;
        _counted += since < longestLook ? since : longestLook;

        return _counted;
    }
}
