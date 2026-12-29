// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Protocol;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Sessions;

/// <summary>
/// A session's countdown: its browser server is ended once nothing has used the session for the
/// idle period.
/// </summary>
/// <remarks>
/// <para>
/// Only the process ends, never the session. A resume brings back the profile, so there is no
/// expiry of handles or sessions: that would delete work and gain nothing.
/// </para>
/// <para>
/// A call in flight counts as use for as long as it runs. A call that arrives between the decision
/// to close and the close itself is caught by a second look; the few microseconds that leaves end
/// in the transport's own failure, and the next call is refused with the sentence that names
/// <c>browserai_resume</c>.
/// </para>
/// <para>
/// The clock is a constructor parameter, so that tests step it by hand. On a loaded machine a test
/// on real time measures the scheduler and not this timer.
/// </para>
/// </remarks>
internal sealed class BrowserIdleTimer : IAsyncDisposable
{
    /// <summary>The shipped period, ten minutes.</summary>
    /// <remarks>
    /// Tests drive the timer through <see cref="SessionEnvironment.BrowserIdlePeriod"/>, and assert
    /// on this value directly so that a short test period cannot end up in the product.
    /// </remarks>
    public static TimeSpan DefaultIdlePeriod => SessionTimes.BrowserIdlePeriod;

    /// <summary>
    /// How long a teardown waits for an idle close in flight: the close's own cap, then the child's
    /// end through its stdin, then the end of its process tree.
    /// </summary>
    /// <remarks>
    /// Only against a hang. The close bounds itself on the session's clock; this bound is on the
    /// real clock.
    /// </remarks>
    internal static TimeSpan CloseBudget { get; } = SessionTimes.BrowserCloseCap + ChildProcessOptions.DefaultShutdownTimeout + ChildProcessOptions.DefaultTreeEndTimeout;

    /// <summary>
    /// The longest due time the platform timer takes, about 49.7 days: the documented limit of
    /// <see cref="Timer.Change(TimeSpan, TimeSpan)"/>.
    /// </summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly Lock _gate = new();
    private readonly string _session;
    private readonly Func<Task<BrowserCloseResult?>> _closeBrowser;

    /// <summary>One extra read before the countdown decides, or <c>null</c>.</summary>
    private readonly Action? _beforeDeciding;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly ITimer _timer;

    private int _inFlight;
    private bool _closing;
    private Task? _close;
    private int _closes;
    private int _disposed;

    /// <summary>
    /// When this session becomes idle, as a <see cref="TimeProvider.GetTimestamp"/> reading.
    /// Guarded by <see cref="_gate"/>.
    /// </summary>
    private long Deadline { get; set; }

    /// <summary>
    /// Creates a session's timer. The first call that names the session starts it.
    /// </summary>
    /// <param name="session">The session directory, for the log.</param>
    /// <param name="period">How long idle is.</param>
    /// <param name="closeBrowser">
    /// Ends the browser server and reports what went away, or answers <c>null</c> when there was no
    /// browser to close.
    /// </param>
    /// <param name="logger">This session's own logger.</param>
    /// <param name="time">The clock this timer reads and schedules against.</param>
    /// <param name="beforeDeciding">
    /// Runs once just before the countdown decides that it has run out, outside its lock, so it may
    /// call <see cref="Touch"/>; or <c>null</c>.
    /// </param>
    public BrowserIdleTimer(
        string session,
        TimeSpan period,
        Func<Task<BrowserCloseResult?>> closeBrowser,
        ILogger logger,
        TimeProvider time,
        Action? beforeDeciding = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(closeBrowser);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(period, TimeSpan.Zero);

        _session = session;
        Period = period;
        _closeBrowser = closeBrowser;
        _beforeDeciding = beforeDeciding;
        _logger = logger;
        _time = time;

        _timer = time.CreateTimer(static state => ((BrowserIdleTimer)state!).OnIdle(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        // Without this a countdown that nothing has started would have its deadline at the
        // machine's boot.
        Deadline = time.GetTimestamp();
    }

    public TimeSpan Period { get; }

    /// <summary>
    /// How many idle closes have completed on this session. It is the only way to tell a browser
    /// that was closed from one that never started.
    /// </summary>
    public int Closes => Volatile.Read(ref _closes);

    /// <summary>
    /// When the idle close fires if no call comes first, or <c>null</c> while a call or a close
    /// runs and when no deadline lies ahead.
    /// </summary>
    public DateTimeOffset? ClosesAt
    {
        get
        {
            lock (_gate)
            {
                if (Volatile.Read(ref _disposed) is not 0 || _closing || _inFlight > 0)
                {
                    return null;
                }

                var remaining = _time.GetElapsedTime(_time.GetTimestamp(), Deadline);

                return remaining > TimeSpan.Zero ? _time.GetUtcNow() + remaining : null;
            }
        }
    }

    /// <summary>When the countdown runs out if nothing restarts it, for the updater.</summary>
    /// <remarks>
    /// Always an answer, unlike <see cref="ClosesAt"/>: a whole period from now while a call runs,
    /// now while a close runs, and a moment in the past once the countdown has run out with nothing
    /// to close.
    /// </remarks>
    public DateTimeOffset CountdownEndsAt
    {
        get
        {
            lock (_gate)
            {
                var now = _time.GetUtcNow();

                if (_closing || Volatile.Read(ref _disposed) is not 0)
                {
                    return now;
                }

                return _inFlight > 0
                    ? now + Period
                    : now + _time.GetElapsedTime(_time.GetTimestamp(), Deadline);
            }
        }
    }

    /// <summary>
    /// Starts the countdown again, because a call named this session or the person used its window.
    /// </summary>
    /// <remarks>
    /// Every call that names the session does this, a refused one too. A close already under way is
    /// not called off.
    /// </remarks>
    public void Touch()
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) is not 0 || _closing)
            {
                return;
            }

            Arm();
        }
    }

    /// <summary>
    /// Marks one tool call as driving this session until the returned scope is disposed. The
    /// countdown restarts at both ends.
    /// </summary>
    public IDisposable Call()
    {
        lock (_gate)
        {
            _inFlight++;
            Arm();
        }

        return new CallScope(this);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // The timer stops and a close in flight is left to finish, so that the browser can save
        // what it holds. Only a destroy cuts it short, and it tells the session so itself.
        await _timer.DisposeAsync().ConfigureAwait(false);

        Task? close;

        lock (_gate)
        {
            close = _close;
        }

        if (close is not null)
        {
            try
            {
                // Bounded, so that a close that never finishes cannot hang a teardown. The job
                // object takes the browser either way.
                await close.WaitAsync(CloseBudget).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // // A failed close is already logged, and the teardown goes on either way.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }

    /// <summary>Restarts the period. The caller holds <see cref="_gate"/>.</summary>
    private void Arm() => ArmFor(Period);

    /// <summary>
    /// Sets the deadline and the timer together. The caller holds <see cref="_gate"/>.
    /// </summary>
    /// <remarks>
    /// The deadline decides and the timer only wakes.
    /// <see cref="Timer.Change(TimeSpan, TimeSpan)"/> cannot recall a callback that the pool has
    /// already dispatched; such a callback sees time left and arms again for the remainder.
    /// </remarks>
    private void ArmFor(TimeSpan delay)
    {
        if (Volatile.Read(ref _disposed) is not 0)
        {
            return;
        }

        // From `delay` and not from the period: a stale callback that arms again for what is left
        // must keep the deadline where it is.
        Deadline = _time.GetTimestamp() + (long)(delay.TotalSeconds * _time.TimestampFrequency);

        try
        {
            // One-shot, because a periodic timer would close a closed browser again and again.
            // Never longer than the platform timer takes, because an agent may set a far longer
            // period and Timer.Change throws on it; a wake-up before the deadline arms for what is
            // left.
            _ = _timer.Change(delay > LongestWait ? LongestWait : delay, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // A teardown has already stopped everything.
        }
    }

    private void OnIdle()
    {
        // Outside the lock: this read can call Touch, which takes the lock itself. It is needed
        // because the regular check of the person's input runs every two seconds, and a person who
        // typed in those seconds must not lose the window.
        try
        {
            _beforeDeciding?.Invoke();
        }
#pragma warning disable CA1031 // // Without this read the countdown decides on its own.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            IdleLog.InputCheckFailed(_logger, _session, failure);
        }

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) is not 0 || _closing)
            {
                return;
            }

            if (_inFlight > 0)
            {
                Arm();
                return;
            }

            // A callback from an earlier arming, dispatched just before a call moved the deadline.
            // Without this check the browser would close far too early, and only now and then.
            var remaining = _time.GetElapsedTime(_time.GetTimestamp(), Deadline);

            if (remaining > TimeSpan.Zero)
            {
                ArmFor(remaining);
                return;
            }

            _closing = true;
            _close = Task.Run(CloseAsync, CancellationToken.None);
        }
    }

    private async Task CloseAsync()
    {
        try
        {
            lock (_gate)
            {
                // The second look: a call that arrived since the decision is still driving the
                // session.
                if (_inFlight > 0)
                {
                    Arm();
                    return;
                }

                // A teardown ends the child itself.
                if (Volatile.Read(ref _disposed) is not 0)
                {
                    return;
                }
            }

            // Null: only the node child was left, so nothing was closed and nothing is counted.
            if (await _closeBrowser().ConfigureAwait(false) is not { } result)
            {
                IdleLog.NothingToClose(_logger, _session, Period);
                return;
            }

            _ = Interlocked.Increment(ref _closes);
            IdleLog.BrowserClosed(_logger, _session, Period, result.ProcessesBefore, result.ProcessesAfter);
        }
#pragma warning disable CA1031 // // A failed close is logged; the teardown that follows ends the job either way.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            IdleLog.CloseFailed(_logger, _session, failure);
        }
        finally
        {
            lock (_gate)
            {
                _closing = false;
                _close = null;
            }
        }
    }

    private void Finished()
    {
        lock (_gate)
        {
            _inFlight--;
            Arm();
        }
    }

    private sealed class CallScope(BrowserIdleTimer owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) is 0)
            {
                owner.Finished();
            }
        }
    }
}

/// <summary>What one idle close did, as the number of processes in the child's job.</summary>
/// <param name="ProcessesBefore">Before the close.</param>
/// <param name="ProcessesAfter">After it, which should be none.</param>
internal readonly record struct BrowserCloseResult(int ProcessesBefore, int ProcessesAfter);

/// <summary>Log messages for the idle timer. Event ids start at 60.</summary>
internal static partial class IdleLog
{
    [LoggerMessage(
        EventId = 60,
        Level = LogLevel.Information,
        Message = "Browser server ended after {Period} idle on the session at {Session}, node child included. Processes in that child's job: {Before} → {After}. Browser calls are refused until browserai_resume starts a new one.")]
    public static partial void BrowserClosed(ILogger logger, string session, TimeSpan period, int before, int after);

    [LoggerMessage(
        EventId = 62,
        Level = LogLevel.Warning,
        Message = "The idle close on the session at {Session} failed. Its child is ended by the session's own teardown and its job object either way.")]
    public static partial void CloseFailed(ILogger logger, string session, Exception failure);

    [LoggerMessage(
        EventId = 63,
        Level = LogLevel.Debug,
        Message = "The session at {Session} was idle for {Period} with no browser up, so nothing was closed and no row was written.")]
    public static partial void NothingToClose(ILogger logger, string session, TimeSpan period);

    [LoggerMessage(
        EventId = 64,
        Level = LogLevel.Warning,
        Message = "The browser on the session at {Session} did not answer its close within {Budget} at shutdown; its child is ended through its stdin and its job anyway.{Capture}")]
    public static partial void ShutdownCloseUnanswered(ILogger logger, string session, TimeSpan budget, string capture);

    /// <summary>The idle close's own <c>browser_close</c> did not answer within its cap.</summary>
    /// <remarks>
    /// A warning, because the browser was ended without saving, and whoever looks for a lost cookie
    /// has to find this.
    /// </remarks>
    [LoggerMessage(
        EventId = 65,
        Level = LogLevel.Warning,
        Message = "The browser on the session at {Session} did not answer its idle close within {Budget}; its child is ended through its stdin and its job anyway.{Capture}")]
    public static partial void IdleCloseUnanswered(ILogger logger, string session, TimeSpan budget, string capture);

    [LoggerMessage(
        EventId = 66,
        Level = LogLevel.Information,
        Message = "A resume of the session at {Session} waits up to {Cap} for its browser to finish the close in flight, and opens the session again once it has.")]
    public static partial void ReopenWaitsForTheClose(ILogger logger, string session, TimeSpan cap);

    [LoggerMessage(
        EventId = 67,
        Level = LogLevel.Information,
        Message = "The session at {Session} is being torn down and waits up to {Cap} for its browser to finish the close in flight before its child is ended.")]
    public static partial void TeardownWaitsForTheClose(ILogger logger, string session, TimeSpan cap);

    [LoggerMessage(
        EventId = 68,
        Level = LogLevel.Information,
        Message = "The caller of browserai_close on the session at {Session} stopped waiting for its answer; the close goes on, up to {Cap}, and the child is ended once it is over.")]
    public static partial void CallerLeftItsClose(ILogger logger, string session, TimeSpan cap);

    /// <summary>
    /// The agent's own close did not answer within the cap. A warning, because the child is ended
    /// without saving.
    /// </summary>
    [LoggerMessage(
        EventId = 69,
        Level = LogLevel.Warning,
        Message = "The browser on the session at {Session} did not answer the agent's close within {Cap}; whatever waits for that close goes ahead, and the child is ended through its stdin.{Capture}")]
    public static partial void CallersCloseUnanswered(ILogger logger, string session, TimeSpan cap, string capture);

    [LoggerMessage(
        EventId = 71,
        Level = LogLevel.Warning,
        Message = "The session at {Session} could not read the person's input before its countdown decided, so the countdown decided without it.")]
    public static partial void InputCheckFailed(ILogger logger, string session, Exception failure);

    [LoggerMessage(
        EventId = 70,
        Level = LogLevel.Information,
        Message = "browserai_destroy cut the close in flight on the session at {Session} short: the session's data is deleted, so nothing the close would have saved is kept.")]
    public static partial void CloseCutShortByDestroy(ILogger logger, string session);

    /// <summary>The browser server answered a close of BrowserAI's with an error and did not close the browser.</summary>
    [LoggerMessage(
        EventId = 72,
        Level = LogLevel.Warning,
        Message = "The browser server of the session at {Session} answered the close with an error, so its child is ended with the browser still open: {Answer}{Capture}")]
    public static partial void CloseAnsweredWithAnError(ILogger logger, string session, string answer, string capture);

    // Id 61 meant something else in older logs and is not used again.
    // RETIRED-EVENT-IDS: 61
}
