// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace BrowserAI.Sessions;

/// <summary>The calls that run on the session, which a teardown waits for and the countdown does not run out under.</summary>
internal sealed partial class LiveSession
{
    /// <summary>
    /// Every running call that started with this session's browser up and watched, with the tool it
    /// named.
    /// </summary>
    private readonly ConcurrentDictionary<DrivingScope, string> _callsOverTheBrowser = new();

    /// <summary>Guards the call counts and <see cref="_noCallRuns"/>.</summary>
    private readonly Lock _runningGate = new();

    /// <summary>How many calls run on this session now.</summary>
    private int _callsRunning;

    /// <summary>How many of those only wait for the browser to be downloaded.</summary>
    private int _callsWaiting;

    /// <summary>Completes once none runs. Set only while a teardown waits for it.</summary>
    private TaskCompletionSource? _noCallRuns;

    /// <summary>
    /// How many <c>browser_tabs</c> closes have begun on this session. A call's scope reads it at
    /// both its ends.
    /// </summary>
    private long _tabClosesBegun;

    /// <summary>How many <c>browser_tabs</c> closes are running now.</summary>
    private int _tabClosesRunning;

    /// <summary>
    /// Marks one forwarded call as driving this session until the returned scope is disposed, so
    /// that the countdown cannot run out under it.
    /// </summary>
    public DrivingScope Driving(string tool, JsonObject? arguments)
    {
        Volatile.Write(ref _lastActivity, _clock.GetUtcNow().UtcTicks);

        return new DrivingScope(this, tool, ClosesATab(tool, arguments));
    }

    /// <summary>Counts one call as running, until its row says how it ended.</summary>
    /// <remarks>
    /// A call goes on when its client has gone. A session with a call running is not let go for
    /// having no browser yet, and a teardown waits until the calls it ended have written so,
    /// because the record is closed next.
    /// </remarks>
    /// <param name="onlyWaits">
    /// Whether it waits for the browser's download first; see <see cref="HasACallRunning"/>.
    /// </param>
    public RunningScope Running(bool onlyWaits)
    {
        lock (_runningGate)
        {
            _callsRunning++;
            _callsWaiting += onlyWaits ? 1 : 0;
        }

        return new RunningScope(this, onlyWaits);
    }

    /// <summary>
    /// Whether a call runs on this session, apart from one that only waits for the browser's
    /// download.
    /// </summary>
    /// <remarks>
    /// Such a call has started nothing, so it must not keep a session whose client has gone.
    /// Letting the session go is what ends its wait.
    /// </remarks>
    public bool HasACallRunning
    {
        get
        {
            lock (_runningGate)
            {
                return _callsRunning > _callsWaiting;
            }
        }
    }

    /// <summary>
    /// Waits until no call runs on this session any more, for as long as its child was given to
    /// end.
    /// </summary>
    private async Task WaitForTheCallsToEndAsync()
    {
        Task ended;

        lock (_runningGate)
        {
            if (_callsRunning is 0)
            {
                return;
            }

            ended = (_noCallRuns ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }

        try
        {
            await ended.WaitAsync(SessionTimes.ChildShutdown, _clock).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Its row stays open, which browserai_catch_up reads as a call with no answer.
        }
    }

    private void OneCallEnded(bool onlyWaited)
    {
        lock (_runningGate)
        {
            _callsWaiting -= onlyWaited ? 1 : 0;

            if (--_callsRunning is 0)
            {
                _ = _noCallRuns?.TrySetResult();
                _noCallRuns = null;
            }
        }
    }

    /// <summary>
    /// A forwarded call's scope: holds the countdown, notes the activity at its end, and reports a
    /// browser that ended under the call.
    /// </summary>
    internal sealed class DrivingScope : IDisposable
    {
        private readonly LiveSession _session;

        private readonly Lock _hold = new();

        /// <summary>
        /// The countdown's own scope, or <c>null</c> while this call does not hold it and for a
        /// session set to never.
        /// </summary>
        private IDisposable? _call;

        /// <summary>
        /// Whether the call started with the browser up and watched. False for a call that closes a
        /// tab, because a browser that ends then ended on request.
        /// </summary>
        private readonly bool _overTheBrowser;

        private readonly bool _closesATab;

        /// <summary>How many tab closes had begun on the session when this call began.</summary>
        private readonly long _tabClosesBegunAtStart;

        /// <summary>Whether a tab close was running when this call began.</summary>
        private readonly bool _tabCloseRunningAtStart;

        private int _disposed;

        public DrivingScope(LiveSession session, string tool, bool closesATab)
        {
            _session = session;
            _call = session.Idle?.Call();
            _closesATab = closesATab;

            if (closesATab)
            {
                _ = Interlocked.Increment(ref session._tabClosesBegun);
                _ = Interlocked.Increment(ref session._tabClosesRunning);
            }

            _tabClosesBegunAtStart = Interlocked.Read(ref session._tabClosesBegun);
            _tabCloseRunningAtStart = Volatile.Read(ref session._tabClosesRunning) is not 0;
            _overTheBrowser = !closesATab && session.TheWatchedBrowserIsUp() && session._callsOverTheBrowser.TryAdd(this, tool);
        }

        /// <summary>
        /// Says whether this call holds the countdown from now on. A call whose client has gone
        /// holds it only while somebody can still want its result.
        /// </summary>
        public void HoldsTheCountdown(bool holds)
        {
            lock (_hold)
            {
                if (Volatile.Read(ref _disposed) is not 0 || holds == (_call is not null))
                {
                    return;
                }

                if (holds)
                {
                    _call = _session.Idle?.Call();
                    return;
                }

                _call?.Dispose();
                _call = null;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) is not 0)
            {
                return;
            }

            if (_overTheBrowser)
            {
                // One was running when this call began, is running now, or began in between.
                var besideATabClose = _tabCloseRunningAtStart
                    || Volatile.Read(ref _session._tabClosesRunning) is not 0
                    || Interlocked.Read(ref _session._tabClosesBegun) != _tabClosesBegunAtStart;

                _session.SayIfTheBrowserEndedDuringACall(besideATabClose);
                _ = _session._callsOverTheBrowser.TryRemove(this, out _);
            }

            if (_closesATab)
            {
                _ = Interlocked.Decrement(ref _session._tabClosesRunning);
            }

            Volatile.Write(ref _session._lastActivity, _session._clock.GetUtcNow().UtcTicks);

            lock (_hold)
            {
                _call?.Dispose();
                _call = null;
            }
        }
    }

    internal sealed class RunningScope(LiveSession session, bool onlyWaits) : IDisposable
    {
        private int _onlyWaits = onlyWaits ? 1 : 0;
        private int _disposed;

        /// <summary>
        /// The wait for the download is over and the call goes on to the browser.
        /// </summary>
        /// <remarks>
        /// A call whose wait ended in any other way never calls this, and counts as waiting until
        /// its row is settled.
        /// </remarks>
        public void GoesOn()
        {
            if (Interlocked.Exchange(ref _onlyWaits, 0) is 1)
            {
                lock (session._runningGate)
                {
                    session._callsWaiting--;
                }
            }
        }

        /// <summary>The call's row is settled.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) is 0)
            {
                session.OneCallEnded(Interlocked.Exchange(ref _onlyWaits, 0) is 1);
            }
        }
    }
}
