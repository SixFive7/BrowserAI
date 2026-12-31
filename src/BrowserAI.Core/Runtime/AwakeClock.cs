// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Runtime;

/// <summary>A clock whose timestamp stands still while the PC sleeps, as its timers do.</summary>
/// <remarks>
/// <para>
/// With <see cref="TimeProvider.System"/> the timers stand still and the timestamp goes on (.NET 11.0.1). A deadline that
/// is set by the one and compared with the other has passed by hours at the wake, and its grace with it: the relay then
/// answers a call itself that the background was about to answer, and a person's start ends a background that had none of
/// its time.
/// </para>
/// <para>
/// The time of day is the PC's own, and counts the sleep.
/// </para>
/// </remarks>
/// <param name="inner">The clock of the timers and the time of day.</param>
/// <param name="awake">The time awake, in ticks of 100 ns from any start.</param>
internal sealed class AwakeClock(TimeProvider inner, Func<long> awake) : TimeProvider
{
    /// <summary>This PC's.</summary>
    public static AwakeClock OfThisPc { get; } = new(System, static () => Environment.TickCount64 * TimeSpan.TicksPerMillisecond);

    /// <inheritdoc />
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <inheritdoc />
    public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

    /// <inheritdoc />
    public override long GetTimestamp() => awake();

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        inner.CreateTimer(callback, state, dueTime, period);
}
