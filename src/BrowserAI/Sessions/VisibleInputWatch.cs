// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using BrowserAI.Interop;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Sessions;

/// <summary>A visible session as the input watch sees it.</summary>
internal interface IVisibleWindowOwner
{
    /// <summary>The process id of the session's browser, or <see langword="null"/> while none is known, which matches no window.</summary>
    /// <remarks>
    /// A bare process id is safe here only because the session holds that process open
    /// (<see cref="BrowserExitWatch.Browser"/>), so Windows cannot reuse the number. It is read outside the
    /// watch's lock and must not take a lock of its own.
    /// </remarks>
    int? WindowProcessId { get; }

    /// <summary>A person used this session's window since the previous check.</summary>
    /// <remarks>Called outside the watch's lock, on the thread that ran the check. An exception is logged and goes no further.</remarks>
    void PersonWasActive();
}

/// <summary>The four Windows reads one check makes, behind an interface so that a test can count them.</summary>
internal interface IInputProbe
{
    /// <summary><c>GetForegroundWindow</c>: the window in front, or zero.</summary>
    nint ForegroundWindow();

    /// <summary><c>GetWindowThreadProcessId</c>: the thread that created the window, or zero when Windows did not answer.</summary>
    uint WindowThread(nint window, out int processId);

    /// <summary>The tick count of the last input, from <c>GetLastInputInfo</c>. False when Windows did not answer.</summary>
    bool LastInput(out uint tick);

    /// <summary><c>GetTickCount</c>.</summary>
    uint TickCount();
}

/// <summary>Counts a person's keyboard or mouse input in a session's browser window as activity of that session.</summary>
/// <remarks>
/// <para>
/// One timer serves the whole process and runs only while a visible session is registered. A check costs four
/// Windows reads, however many windows are open. There are no input hooks, because those can slow the whole
/// system down.
/// </para>
/// <para>
/// Every check reads the last input, also when the window in front is unknown or somebody else's. Otherwise
/// input made elsewhere would count later for a browser window a person only switched to.
/// </para>
/// <para>
/// The current tick is read before the last input. Input that lands between the two reads is then counted by
/// this check or the next; read the other way round it would be lost. The unsigned 32-bit comparison stays
/// right when <c>GetTickCount</c> wraps after 49.7 days, and it passes over a <c>SendInput</c> with a made-up
/// time.
/// </para>
/// <para>
/// Not seen: input in a session's window when the person switches to another window before the next check, and
/// input within the same timer step as the previous check.
/// </para>
/// <para>
/// The sessions are told after the lock is released, so a session that calls <see cref="Tick"/> while it
/// holds a lock of its own cannot deadlock with the timer.
/// </para>
/// </remarks>
internal sealed class VisibleInputWatch : IDisposable
{
    private readonly Lock _gate = new();
    private readonly IInputProbe _probe;
    private readonly Func<Action, IDisposable> _startPeriodic;
    private readonly ILogger _logger;
    private readonly List<Registration> _registrations = [];

    private IDisposable? _periodic;
    private uint _previousCheck;
    private bool _disposed;

    /// <summary>Creates a watch with nothing registered and no timer.</summary>
    /// <param name="probe">The four reads.</param>
    /// <param name="startPeriodic">Starts a timer that calls the given action, and answers what stops it.</param>
    /// <param name="logger">Where the watch reports.</param>
    public VisibleInputWatch(IInputProbe probe, Func<Action, IDisposable> startPeriodic, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(startPeriodic);
        ArgumentNullException.ThrowIfNull(logger);

        _probe = probe;
        _startPeriodic = startPeriodic;
        _logger = logger;
    }

    /// <summary>Whether the timer is running.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _periodic is not null;
            }
        }
    }

    /// <summary>The product's watch: it reads this desktop, on a timer that Windows may run a little late to save power.</summary>
    public static VisibleInputWatch ForThisDesktop(ILogger logger) =>
        new(
            new DesktopInput(),
            static tick => CoalescableTimer.Start(SessionTimes.VisibleInputCheckInterval, SessionTimes.VisibleInputCheckTolerance, tick),
            logger);

    /// <summary>Registers a visible session until the answer is disposed. The first registration starts the timer and the last one to go stops it.</summary>
    public IDisposable Watch(IVisibleWindowOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var registration = new Registration(this, owner);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _registrations.Add(registration);

            if (_registrations.Count is 1)
            {
                // The baseline: input from before the first visible session is nobody's.
                _previousCheck = _probe.TickCount();
            }

            if (_periodic is null)
            {
                try
                {
                    _periodic = _startPeriodic(OnTimer);
                    VisibleInputLog.Started(_logger);
                }
                catch (Win32Exception failure)
                {
                    // The session runs without this. The next registration tries again.
                    VisibleInputLog.CouldNotStart(_logger, failure);
                }
            }
        }

        return registration;
    }

    /// <summary>One check, now. The timer calls it, and so can a session that is about to close a visible window, to catch the input of the last seconds.</summary>
    public void Tick()
    {
        IVisibleWindowOwner[] owners;
        int front;

        lock (_gate)
        {
            if (_disposed || _registrations.Count is 0)
            {
                return;
            }

            var window = _probe.ForegroundWindow();

            front = window == nint.Zero || _probe.WindowThread(window, out var process) is 0 ? 0 : process;

            var now = _probe.TickCount();
            var answered = _probe.LastInput(out var lastInput);
            var sincePrevious = unchecked(now - _previousCheck);

            _previousCheck = now;

            if (front is 0 || !answered || unchecked(now - lastInput) >= sincePrevious)
            {
                return;
            }

            owners = [.. _registrations.Select(registration => registration.Owner)];
        }

        foreach (var owner in owners)
        {
            try
            {
                if (owner.WindowProcessId == front)
                {
                    owner.PersonWasActive();
                }
            }
#pragma warning disable CA1031 // One session's failure must not stop the others being told, or the timer that comes next.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                VisibleInputLog.SessionFailed(_logger, failure);
            }
        }
    }

    /// <summary>Stops the timer and forgets every registration.</summary>
    public void Dispose()
    {
        IDisposable? periodic;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _registrations.Clear();
            periodic = _periodic;
            _periodic = null;
        }

        periodic?.Dispose();
    }

    private void OnTimer()
    {
        try
        {
            Tick();
        }
#pragma warning disable CA1031 // On a thread-pool callback an exception ends the process; a failed check costs one check.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            VisibleInputLog.CheckFailed(_logger, failure);
        }
    }

    private void Release(Registration registration)
    {
        IDisposable? periodic;

        lock (_gate)
        {
            if (!_registrations.Remove(registration) || _registrations.Count is not 0 || _periodic is null)
            {
                return;
            }

            periodic = _periodic;
            _periodic = null;
        }

        periodic.Dispose();
        VisibleInputLog.Stopped(_logger);
    }

    /// <summary>The reads of the desktop BrowserAI runs on.</summary>
    internal sealed class DesktopInput : IInputProbe
    {
        /// <inheritdoc />
        public nint ForegroundWindow() => InputActivity.ForegroundWindow();

        /// <inheritdoc />
        public uint WindowThread(nint window, out int processId) => InputActivity.WindowThread(window, out processId);

        /// <inheritdoc />
        public bool LastInput(out uint tick) => InputActivity.LastInput(out tick);

        /// <inheritdoc />
        public uint TickCount() => InputActivity.TickCount();
    }

    private sealed class Registration(VisibleInputWatch watch, IVisibleWindowOwner owner) : IDisposable
    {
        private int _disposed;

        public IVisibleWindowOwner Owner { get; } = owner;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) is 0)
            {
                watch.Release(this);
            }
        }
    }
}

/// <summary>The input watch's log messages. Their event ids start at 100, because every message of the product shares one log file.</summary>
internal static partial class VisibleInputLog
{
    [LoggerMessage(
        EventId = 100,
        Level = LogLevel.Information,
        Message = "A visible session is open, so the check for a person's keyboard or mouse input in visible windows has started; one timer serves every visible session in this process.")]
    public static partial void Started(ILogger logger);

    [LoggerMessage(
        EventId = 101,
        Level = LogLevel.Information,
        Message = "No visible session is left, so the check for a person's input has stopped and its timer is gone.")]
    public static partial void Stopped(ILogger logger);

    [LoggerMessage(
        EventId = 102,
        Level = LogLevel.Warning,
        Message = "The check for a person's input in visible sessions could not start its timer, so that input does not count as activity until the next visible session opens and the timer is tried again. The sessions themselves run as before.")]
    public static partial void CouldNotStart(ILogger logger, Exception failure);

    [LoggerMessage(
        EventId = 103,
        Level = LogLevel.Warning,
        Message = "A visible session threw when it was told a person had used its window. The other sessions were still told, and the next check runs at its interval.")]
    public static partial void SessionFailed(ILogger logger, Exception failure);

    [LoggerMessage(
        EventId = 104,
        Level = LogLevel.Warning,
        Message = "One check for a person's input in visible sessions failed. The next runs at its interval.")]
    public static partial void CheckFailed(ILogger logger, Exception failure);
}
