// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A <see cref="TimeProvider"/> that moves only when a test moves it. A test that waited on real
/// time would measure how busy the machine is.
/// </summary>
/// <remarks>
/// <para>
/// Callbacks run on the thread that moves the clock, in the order they are due. A callback may arm
/// its timer again, and that is honoured within the same step, because
/// <c>BrowserIdleTimer.OnIdle</c> does so.
/// </para>
/// <para>
/// Code under test can arm a timer on a thread of its own while a test moves the clock. A timer's
/// <c>Change</c> adds its delay to what the clock reads at that moment. If the code took that delay
/// from an earlier reading, the timer is late by the move. So a rig moves the clock only when the
/// code under test is settled, as <c>RelayRig.StepAsync</c> does.
/// </para>
/// <para>
/// What such a thread can do in the middle of a step is defined, and <c>ManualClockTests</c> holds
/// it: a timer that is disarmed after the clock chose it still fires once, a due time the clock has
/// already passed fires at the clock's own reading, and a timer that is armed again after the
/// choice keeps its new due time.
/// </para>
/// </remarks>
internal sealed class ManualClock : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<ManualTimer> _timers = [];

    private long _now;
    private long _asleep;
    private long _wallClockOffset;
    private int _created;
    private ManualTimer? _newest;
    private Action? _atTheNextReading;
    private Action<ITimer>? _atTheNextChoice;

    /// <summary>
    /// A clock that has been running for a while, as on a PC that was started before the program. Its time of day is the
    /// Unix epoch all the same.
    /// </summary>
    /// <remarks>On a clock that begins at zero a moment and the time since the program's start are the same number.</remarks>
    public static ManualClock RunningFor(TimeSpan since)
    {
        var clock = new ManualClock();

        clock.Advance(since);
        clock.SetTheWallClock(-since);
        return clock;
    }

    /// <summary>One tick of this clock, for a test that stops just short of a moment.</summary>
    public const long OneTick = 1;

    /// <inheritdoc />
    /// <remarks>
    /// In ticks of 100 ns, so that a <see cref="TimeSpan"/> converts without rounding.
    /// </remarks>
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>
    /// What the clock reads, for itself and its timers. It does not count as a reading for
    /// <see cref="AtTheNextReading"/>.
    /// </summary>
    private long Ticks
    {
        get
        {
            lock (_gate)
            {
                return _now;
            }
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// An action handed to <see cref="AtTheNextReading"/> runs here once, after the reading
    /// and before it is returned, as it does at <see cref="GetUtcNow"/>.
    /// </remarks>
    public override long GetTimestamp() => AwakeTimestamp() + Volatile.Read(ref _asleep);

    /// <summary>The timestamp without what <see cref="Sleep"/> added, which is what the timers go by.</summary>
    public long AwakeTimestamp()
    {
        var now = Ticks;
        Interlocked.Exchange(ref _atTheNextReading, null)?.Invoke();
        return now;
    }

    /// <summary>
    /// Lets the PC sleep, as <see cref="TimeProvider.System"/> shows it on Windows: the timestamp and the time of day
    /// have gone on at the wake, and no timer has.
    /// </summary>
    public void Sleep(TimeSpan asleep) => _ = Interlocked.Add(ref _asleep, asleep.Ticks);

    /// <summary>
    /// The Unix epoch plus the clock's ticks, and what <see cref="Sleep"/> and <see cref="SetTheWallClock"/> added.
    /// </summary>
    public override DateTimeOffset GetUtcNow()
    {
        var now = DateTimeOffset.UnixEpoch + TimeSpan.FromTicks(Ticks + Volatile.Read(ref _asleep) + Volatile.Read(ref _wallClockOffset));
        Interlocked.Exchange(ref _atTheNextReading, null)?.Invoke();
        return now;
    }

    /// <summary>
    /// Moves the time of day, as Windows does when it corrects the PC's clock. Only
    /// <see cref="GetUtcNow"/> changes: <see cref="GetTimestamp"/> and every timer go on as they
    /// were.
    /// </summary>
    /// <param name="by">How far, and negative for back. It adds to what was set before.</param>
    public void SetTheWallClock(TimeSpan by) => _ = Interlocked.Add(ref _wallClockOffset, by.Ticks);

    /// <summary>
    /// Runs an action once, on the thread that next reads <see cref="GetUtcNow"/> or
    /// <see cref="GetTimestamp"/>, after the reading is taken and before it is returned.
    /// </summary>
    /// <remarks>
    /// This forces an order that timing cannot: code under test reads the clock for the delay of a
    /// timer, and the timer reads the clock again when it is armed. An action that moves the clock
    /// here moves it between those two.
    /// </remarks>
    public void AtTheNextReading(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (Interlocked.CompareExchange(ref _atTheNextReading, action, null) is not null)
        {
            throw new InvalidOperationException("An action is already waiting for the next reading of this clock.");
        }
    }

    /// <summary>
    /// Runs an action once, on the thread that steps the clock, with the timer that was chosen to
    /// fire next, before the clock moves to that timer's due time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This forces the order in which another thread arms or disarms the timer in the middle of a
    /// step.
    /// </para>
    /// <para>
    /// It runs with the clock's lock held. The action may arm, disarm or dispose a timer, and must
    /// not wait for another thread.
    /// </para>
    /// </remarks>
    public void AtTheNextChoice(Action<ITimer> action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (Interlocked.CompareExchange(ref _atTheNextChoice, action, null) is not null)
        {
            throw new InvalidOperationException("An action is already waiting for the next timer this clock chooses.");
        }
    }

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var timer = new ManualTimer(this, callback, state);

        // Under the clock's lock, which this thread may take again: whoever sees that a timer was made may
        // move the clock at once, and a timer without its due time would take that step for nothing.
        lock (_gate)
        {
            _ = timer.Change(dueTime, period);
            _timers.Add(timer);
            _created++;
            _newest = timer;
        }

        return timer;
    }

    /// <summary>
    /// How many timers were made on this clock, disposed ones included. A count that grows tells a
    /// test that the code under test has armed its timer, so that it must not move the clock
    /// further.
    /// </summary>
    public int TimersCreated
    {
        get
        {
            lock (_gate)
            {
                return _created;
            }
        }
    }

    /// <summary>
    /// How far the clock has to move before the timer that was made last fires, or
    /// <see langword="null"/> when that one is not armed. With this a test can stop one tick before
    /// a deadline the product set.
    /// </summary>
    public TimeSpan? UntilTheNewestTimerFires()
    {
        lock (_gate)
        {
            return _newest?.DueAt is { } due ? TimeSpan.FromTicks(due - _now) : null;
        }
    }

    /// <summary>
    /// Fires every timer that is due within <paramref name="window"/> of now, once each, without
    /// moving the clock.
    /// </summary>
    /// <remarks>
    /// A real timer can run its callback a little before its moment by
    /// <see cref="TimeProvider.GetUtcNow"/>, so a callback that finds its moment not yet come has
    /// to arm itself again.
    /// </remarks>
    public void FireEarly(TimeSpan window)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.Zero);

        var horizon = Ticks + window.Ticks;
        List<(ManualTimer Timer, long Arming)> due = [];

        lock (_gate)
        {
            foreach (var timer in _timers)
            {
                if (timer.Next is { } next && next.At <= horizon)
                {
                    due.Add((timer, next.Arming));
                }
            }
        }

        foreach (var (timer, arming) in due)
        {
            timer.Fire(arming);
        }
    }

    /// <summary>
    /// Moves the clock one step for each timer that the code under test arms on it, until a task has ended.
    /// </summary>
    /// <remarks>
    /// A step for each timer and none in between, so the clock never runs ahead of the code: when the task has
    /// ended, the clock has moved by what the code waited, and by less than one step more.
    /// </remarks>
    /// <param name="waiting">The task that waits on this clock.</param>
    /// <param name="step">The longest wait of one timer.</param>
    /// <param name="atMost">How far the clock may move, for code that has a limit of its own.</param>
    /// <exception cref="TimeoutException">The task had not ended when the suite's hang detector ran out, or when the clock had moved that far.</exception>
    public async Task AdvanceUntilAsync(Task waiting, TimeSpan step, TimeSpan? atMost = null)
    {
        ArgumentNullException.ThrowIfNull(waiting);

        var began = Stopwatch.StartNew();
        var answered = 0;
        var from = Ticks;

        while (!waiting.IsCompleted)
        {
            var armed = TimersCreated;
            var moved = TimeSpan.FromTicks(Ticks - from);

            // Looked at in every turn: code without an end can arm its next timer before the clock has stopped moving.
            if (began.Elapsed > TestDefaults.InProcessHang || moved > atMost)
            {
                throw new TimeoutException($"What waited on this clock had not ended after {armed} timers and {moved} on it.");
            }

            if (armed != answered)
            {
                answered = armed;
                Advance(step);
            }
            else
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1));
            }
        }
    }

    /// <summary>Moves the clock forward and fires everything that becomes due, in order.</summary>
    public void Advance(TimeSpan by) => AdvanceTicks(by.Ticks);

    public void AdvanceTicks(long ticks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);

        var target = Ticks + ticks;

        // One timer at a time, because a callback can arm another within this window.
        while (FireTheNextDueBy(target))
        {
        }
    }

    /// <summary>
    /// Fires the one timer that is due first, at or before <paramref name="target"/>, and moves the
    /// clock to its due time. When none is due by then, it moves the clock to
    /// <paramref name="target"/>. It returns whether a timer fired.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is one step of <see cref="AdvanceTicks"/>, for a caller that has to let the callback's
    /// work finish before the clock moves on.
    /// </para>
    /// <para>
    /// The chosen timer's due time is read once, because another thread can disarm the timer right
    /// after. That timer still fires, as a real one does whose tick the thread pool already has. A
    /// timer that is disposed there does not.
    /// </para>
    /// <para>
    /// The clock never moves back. A due time it has already passed fires at its own reading, as a
    /// real timer fires at once when its moment has passed.
    /// </para>
    /// </remarks>
    public bool FireTheNextDueBy(long target)
    {
        ManualTimer? next = null;
        long due = 0;
        long arming = 0;

        lock (_gate)
        {
            foreach (var timer in _timers)
            {
                if (timer.Next is { } armed && armed.At <= target && (next is null || armed.At < due))
                {
                    next = timer;
                    due = armed.At;
                    arming = armed.Arming;
                }
            }

            if (next is null)
            {
                _now = Math.Max(_now, target);
                return false;
            }

            Interlocked.Exchange(ref _atTheNextChoice, null)?.Invoke(next);

            _now = Math.Max(_now, due);
        }

        next.Fire(arming);
        return true;
    }

    /// <summary>
    /// Moves the clock to the first timer that is due within a window and fires it. When there is none, the clock stays
    /// where it is, so that it runs out no limit of code that waits for something real meanwhile.
    /// </summary>
    /// <param name="window">The longest delay of the timers that are meant.</param>
    /// <returns>Whether a timer fired.</returns>
    public bool FireTheNextWithin(TimeSpan window)
    {
        long target;

        lock (_gate)
        {
            target = _now + window.Ticks;

            if (!_timers.Any(timer => timer.DueAt <= target))
            {
                return false;
            }
        }

        return FireTheNextDueBy(target);
    }

    private void Forget(ManualTimer timer)
    {
        lock (_gate)
        {
            _ = _timers.Remove(timer);
        }
    }

    private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
    {
        private readonly Lock _gate = new();
        private TimeSpan _period = Timeout.InfiniteTimeSpan;
        private bool _disposed;

        /// <summary>
        /// How many times <see cref="Change(TimeSpan, TimeSpan)"/> was called on this timer.
        /// </summary>
        private long _armings;

        public long? DueAt => Next?.At;

        /// <summary>
        /// When this timer next fires and how often it had been armed by then, or
        /// <see langword="null"/> when it is not armed. The count tells <see cref="Fire(long)"/>
        /// whether a <c>Change</c> came after the clock chose the tick.
        /// </summary>
        public (long At, long Arming)? Next
        {
            get
            {
                lock (_gate)
                {
                    return !_disposed && Due is { } at ? (at, _armings) : null;
                }
            }
        }

        private long? Due { get; set; }

        /// <inheritdoc />
        /// <remarks>
        /// The clock is read before this timer's lock is taken. <see cref="FireTheNextDueBy"/>
        /// holds the clock's lock while it asks every timer for its due time, so taking the two
        /// locks the other way round here would be a deadlock.
        /// </remarks>
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            var now = clock.Ticks;

            lock (_gate)
            {
                if (_disposed)
                {
                    // False and no exception, because the product must not be tested on an
                    // exception that a real timer does not throw here.
                    return false;
                }

                _period = period;
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : now + dueTime.Ticks;
                _armings++;
                return true;
            }
        }

        /// <summary>
        /// Runs the callback for the tick the clock chose. A periodic timer is armed again, unless
        /// something armed it after the choice.
        /// </summary>
        /// <param name="arming">
        /// How often the timer had been armed when the clock chose the tick.
        /// </param>
        public void Fire(long arming)
        {
            // Before the lock, for the reason given at Change.
            var now = clock.Ticks;

            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                // A Change after the choice has set the due time this timer has now, and that one
                // stays.
                if (_armings == arming)
                {
                    Due = _period == Timeout.InfiniteTimeSpan || _period == TimeSpan.Zero
                        ? null
                        : now + _period.Ticks;
                }
            }

            callback(state);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                Due = null;
            }

            clock.Forget(this);
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
