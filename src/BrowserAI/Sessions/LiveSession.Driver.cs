// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Proxy;

namespace BrowserAI.Sessions;

/// <summary>Which connection drives the session, and whether it is being let go.</summary>
internal sealed partial class LiveSession
{
    /// <summary>
    /// How often a visible session whose client went is asked whether its browser is still up, so
    /// that it is let go once the person has closed the window.
    /// </summary>
    public static TimeSpan DetachedWindowLook { get; } = SessionTimes.DetachedWindowLook;

    /// <summary>
    /// Guards which connection drives this session, and whether it is being let go.
    /// </summary>
    /// <remarks>
    /// Not <see cref="SessionLock"/>'s own lock, because every forwarded call asks this.
    /// </remarks>
    private readonly Lock _attachment = new();

    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CallerConnection? _attachedTo;
    private bool _releasing;
    private ITimer? _windowWatch;

    /// <summary>
    /// Completes once this session has been let go, after <see cref="TryBeginRelease"/> answered
    /// <c>true</c>.
    /// </summary>
    /// <remarks>
    /// A resume that meets <see cref="SessionClaim.Releasing"/> waits for it, because this process
    /// holds the folder's lock until then.
    /// </remarks>
    public Task Released => _released.Task;

    public void ReleaseFinished() => _ = _released.TrySetResult();

    /// <summary>
    /// The connection this session is attached to, or <c>null</c> once its client has gone.
    /// </summary>
    public CallerConnection? AttachedTo
    {
        get
        {
            lock (_attachment)
            {
                return _attachedTo;
            }
        }
    }

    /// <summary>The last connection that drove this session and went, which its release names.</summary>
    public CallerConnection? LeftBy { get; private set; }

    /// <summary>Whether this session's client has gone and nothing has taken it over yet.</summary>
    public bool IsDetached
    {
        get
        {
            lock (_attachment)
            {
                return _attachedTo is null && !_releasing;
            }
        }
    }

    /// <summary>Attaches this session to the connection that opened it.</summary>
    public void AttachTo(CallerConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        lock (_attachment)
        {
            _attachedTo = connection;
        }
    }

    /// <summary>
    /// Asks whether a connection may drive this session, and takes it over for that connection when
    /// its own client has gone. The browser never closed, so nothing has to be restored.
    /// </summary>
    /// <param name="connection">The connection naming it.</param>
    /// <param name="holder">
    /// The connection driving it, when the answer is <see cref="SessionClaim.HeldElsewhere"/>.
    /// </param>
    public SessionClaim Claim(CallerConnection connection, out CallerConnection? holder)
    {
        ArgumentNullException.ThrowIfNull(connection);

        ITimer? watch;

        lock (_attachment)
        {
            holder = null;

            if (_releasing)
            {
                return SessionClaim.Releasing;
            }

            if (ReferenceEquals(_attachedTo, connection))
            {
                return SessionClaim.Attached;
            }

            if (_attachedTo is { IsOpen: true } other)
            {
                holder = other;
                return SessionClaim.HeldElsewhere;
            }

            // A call goes on after its client has gone, and must not attach the session to that
            // connection: its detach may be over already, and then nothing would ever let the
            // session go. A connection ends before its detach asks for this lock, so one of the two
            // always sees the other.
            if (!connection.IsOpen)
            {
                return SessionClaim.Attached;
            }

            _attachedTo = connection;
            NoticeGiven = false;
            watch = _windowWatch;
            _windowWatch = null;
        }

        watch?.Dispose();

        return SessionClaim.TakenOver;
    }

    /// <summary>Whether this connection drives the session. Takes nothing over.</summary>
    public bool IsDrivenBy(CallerConnection connection)
    {
        lock (_attachment)
        {
            return ReferenceEquals(_attachedTo, connection);
        }
    }

    /// <summary>
    /// Detaches this session from a connection that has ended, and says whether it was attached to
    /// it.
    /// </summary>
    public bool DetachFrom(CallerConnection connection)
    {
        lock (_attachment)
        {
            if (!ReferenceEquals(_attachedTo, connection))
            {
                return false;
            }

            _attachedTo = null;
            LeftBy = connection;
            return true;
        }
    }

    /// <summary>
    /// Marks a detached session as being let go, so that no connection can take it over any more.
    /// Answers whether the release is now the caller's to do.
    /// </summary>
    /// <param name="still">
    /// Whether the reason for the release still holds, asked in the same step, or <c>null</c> for a
    /// reason that cannot change.
    /// </param>
    public bool TryBeginRelease(Func<bool>? still = null)
    {
        ITimer? watch;

        lock (_attachment)
        {
            if (_attachedTo is not null || _releasing || still?.Invoke() is false)
            {
                return false;
            }

            _releasing = true;
            watch = _windowWatch;
            _windowWatch = null;
        }

        watch?.Dispose();

        return true;
    }

    /// <summary>
    /// Looks every <see cref="DetachedWindowLook"/> whether a detached visible session's browser is
    /// still up, and hands the session to <c>whenGone</c> once it is not. A claim and a release
    /// stop it.
    /// </summary>
    public void WatchTheWindowWhileDetached(Func<LiveSession, Task> whenGone)
    {
        ArgumentNullException.ThrowIfNull(whenGone);

        var timer = _clock.CreateTimer(
            _ =>
            {
                // A call that is still starting the browser has no window yet that anybody could
                // have closed.
                if (!IsDetached || BrowserIsOpen || (HasACallRunning && !BrowserWasSeenUp))
                {
                    return;
                }

                StopWatching();
                _ = Task.Run(() => whenGone(this));
            },
            null,
            DetachedWindowLook,
            DetachedWindowLook);

        ITimer? previous;

        lock (_attachment)
        {
            if (!(_attachedTo is null && !_releasing))
            {
                previous = timer;
            }
            else
            {
                previous = _windowWatch;
                _windowWatch = timer;
            }
        }

        previous?.Dispose();
    }

    private void StopWatching()
    {
        ITimer? watch;

        lock (_attachment)
        {
            watch = _windowWatch;
            _windowWatch = null;
        }

        watch?.Dispose();
    }
}
