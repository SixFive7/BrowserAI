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

/// <summary>The wait between two looks at the browsers root, released by the clock the caps read, so that a test drives both.</summary>
/// <remarks>
/// <para>
/// A tick may come while the loop is not waiting yet. The semaphore keeps it, so the next wait returns at
/// once instead of missing it.
/// </para>
/// <para>
/// A tick that comes after <see cref="Dispose"/> does nothing. A system timer's <c>Dispose</c> does not
/// wait for a tick that the thread pool already has, and an <see cref="ObjectDisposedException"/> there
/// would end the process.
/// </para>
/// </remarks>
internal sealed class PollTicker : IDisposable
{
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _tick = new(0, 1);
    private readonly ITimer _timer;
    private bool _disposed;

    /// <summary>Starts the ticker.</summary>
    public PollTicker(TimeProvider clock, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(clock);

        _timer = clock.CreateTimer(static state => ((PollTicker)state!).Tick(), this, period, period);
    }

    /// <summary>Waits for the next look, or for shutdown, which does not fault the wait.</summary>
    public async Task WaitForNextPollAsync(CancellationToken stopping)
    {
        try
        {
            await _tick.WaitAsync(stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Shutdown, which the loop looks at next.
        }
    }

    /// <inheritdoc />
    /// <remarks>The flag is set first, under the lock that a tick takes, so a later tick finds it.</remarks>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _timer.Dispose();
        _tick.Dispose();
    }

    /// <summary>One tick of the timer: it releases the next look, unless this ticker is disposed.</summary>
    private void Tick()
    {
        lock (_gate)
        {
            if (!_disposed && _tick.CurrentCount is 0)
            {
                _ = _tick.Release();
            }
        }
    }
}
