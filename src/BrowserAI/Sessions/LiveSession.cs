// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Logging;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Storage;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Sessions;

/// <summary>
/// One session this process is driving: its folder, the lock that proves it, its own child and its
/// own log.
/// </summary>
/// <remarks>
/// Every session has a job object of its own. In a shared one the end of one session would end the
/// browsers of all. Disposal gives the folder up and leaves the record, so the session can be
/// resumed at any later time.
/// </remarks>
internal sealed class LiveSession : IAsyncDisposable, IVisibleWindowOwner
{
    /// <param name="location">The canonical session directory.</param>
    /// <param name="sessionLock">The held lock. This object owns it.</param>
    /// <param name="browsersClaim">
    /// The shared claim on the machine's browsers, held until this session's browser is closed:
    /// <c>browserai_reinstall_browser</c> is refused while it lives. This object owns it.
    /// </param>
    /// <param name="child">The child driving this session. This object owns it.</param>
    /// <param name="settings">The per-run arguments that child was launched with.</param>
    /// <param name="logging">This session's own logging stack. This object owns it.</param>
    /// <param name="config">The config the child was started with.</param>
    /// <param name="configFile">Where that config was written.</param>
    /// <param name="createdHere">Whether this connection created the session.</param>
    /// <param name="environment">
    /// Where the idle period, the clock and the question whether a browser is up come from.
    /// </param>
    /// <param name="browserExecutable">
    /// The browser's absolute path, by which its main process is found, or <c>null</c> when this
    /// build does not provision the family.
    /// </param>
    public LiveSession(
        SessionPath location,
        SessionLock sessionLock,
        MaintenanceLock browsersClaim,
        ChildConnection child,
        SessionRunSettings settings,
        SessionLogging logging,
        GeneratedConfig config,
        string configFile,
        bool createdHere,
        SessionEnvironment environment,
        string? browserExecutable = null)
    {
        ArgumentNullException.ThrowIfNull(logging);
        ArgumentNullException.ThrowIfNull(environment);

        Location = location;
        Lock = sessionLock;
        BrowsersClaim = browsersClaim;
        Child = child;
        Settings = settings;
        Logging = logging;
        Config = config;
        ConfigFile = configFile;
        CreatedHere = createdHere;
        _browserIsOpen = environment.BrowserIsOpen;
        _watchTheBrowser = environment.WatchTheBrowser;
        BrowserExecutable = browserExecutable;
        _clock = environment.Clock;
        _cutShortToken = _cutShort.Token;
        Logger = logging.Factory.CreateLogger<LiveSession>();

        // A session set to "never" gets no timer at all, so no call can start one by mistake.
        _inputWatch = settings.Headed ? environment.InputWatch : null;

        Idle = environment.IdlePeriodFor(settings.Idle) is { } period
            ? new BrowserIdleTimer(
                location.FullPath,
                period,
                FireIdleAsync,
                logging.Factory.CreateLogger<BrowserIdleTimer>(),
                environment.Clock,

                // A visible window's input is read once more before its countdown decides.
                _inputWatch is { } inputs ? inputs.Tick : null)
            : null;

        _lastActivity = _clock.GetUtcNow().UtcTicks;
    }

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
    private Func<LiveSession, Task>? _afterIdle;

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
    /// Sets what runs once the idle timer has fired, whatever it found: the release of a session
    /// whose client went. Set once.
    /// </summary>
    public void WhenIdleFires(Func<LiveSession, Task> afterIdle) => Volatile.Write(ref _afterIdle, afterIdle);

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

    /// <summary>
    /// The idle timer's close, and then the release of a session whose client went.
    /// </summary>
    /// <remarks>
    /// The release is started and not awaited: it tears this session down, and that teardown waits
    /// for the very close this runs in.
    /// </remarks>
    private async Task<BrowserCloseResult?> FireIdleAsync()
    {
        try
        {
            return await CloseForIdleAsync().ConfigureAwait(false);
        }
        finally
        {
            if (Volatile.Read(ref _afterIdle) is { } after)
            {
                _ = Task.Run(() => after(this), CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// Playwright's own tool, spelled as upstream spells it. The suite checks it against the
    /// committed tool list, because a rename would otherwise turn the idle close into nothing.
    /// </summary>
    public const string BrowserCloseTool = "browser_close";

    /// <summary>The reason the idle close records.</summary>
    /// <remarks>
    /// It has to name BrowserAI itself, because every other row of the log was written for a
    /// caller. The period is left out: tests set it to milliseconds.
    /// </remarks>
    public const string IdleCloseWhy =
        "BrowserAI closed this session's browser itself: no call had named the session for its idle period and, in a visible window, nobody had typed or clicked in it, "
        + "so it ended the browser server, node child included. Every browser call is refused until browserai_resume starts a new one, "
        + "and the browser's own session restore then reopens the tabs that were open.";

    private readonly Func<ChildConnection, bool> _browserIsOpen;
    private readonly Func<ChildConnection, string?, Action<int?>, IDisposable?> _watchTheBrowser;
    private readonly TimeProvider _clock;

    /// <summary>The wait on the browser's main process, once it is found.</summary>
    private IDisposable? _browserWatch;

    /// <summary>1 once a forwarded call has left a browser up in this session.</summary>
    private int _browserSeenUp;

    /// <summary>
    /// 1 once this session's Chromium was seen on the session's own profile folder.
    /// </summary>
    private int _profileIsOurs;

    /// <summary>
    /// The folder this session's Chromium keeps its profile in, once it is known to be another one.
    /// </summary>
    private string? _profileElsewhere;

    /// <summary>
    /// 1 while the last forwarded call was a <c>browser_tabs</c> close whose answer listed no open
    /// tab.
    /// </summary>
    private int _lastCallLeftNoTab;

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
    /// 1 once the line about a browser that ended during a call has been written, or decided
    /// against.
    /// </summary>
    private int _endDuringACallSaid;

    /// <summary>
    /// How many <c>browser_tabs</c> closes have begun on this session. A call's scope reads it at
    /// both its ends.
    /// </summary>
    private long _tabClosesBegun;

    /// <summary>How many <c>browser_tabs</c> closes are running now.</summary>
    private int _tabClosesRunning;

    /// <summary>1 once a browser server that ended on its own has been recorded.</summary>
    private int _serverEndRecorded;

    /// <summary>
    /// What runs once the browser ended without BrowserAI closing it: the release of a session
    /// nobody drives.
    /// </summary>
    private Func<LiveSession, Task>? _afterTheBrowserEnded;

    /// <summary>Guards <see cref="_closesInFlight"/>.</summary>
    private readonly Lock _closing = new();

    /// <summary>
    /// Every clean close in flight, each until the browser has answered or the cap has run out.
    /// </summary>
    private readonly List<Task> _closesInFlight = [];

    /// <summary>Cancelled by a destroy, the one thing that may cut a close short.</summary>
    private readonly CancellationTokenSource _cutShort = new();

    /// <summary>
    /// The token of <see cref="_cutShort"/>, read once while the source is alive, because reading
    /// it after a teardown has disposed the source throws.
    /// </summary>
    private readonly CancellationToken _cutShortToken;

    private SessionClosure? _closed;

    private readonly TaskCompletionSource _over = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _lastActivity;

    /// <summary>
    /// The start of this session's browser by its resume. Completed when there is none.
    /// </summary>
    private Task _browserStart = Task.CompletedTask;

    /// <summary>
    /// The check of the person's input, for a visible session; otherwise <c>null</c>.
    /// </summary>
    private readonly VisibleInputWatch? _inputWatch;

    /// <summary>
    /// This session's registration with <see cref="_inputWatch"/>, once its browser is watched.
    /// </summary>
    private IDisposable? _inputRegistration;
    private int _disposed;

    /// <summary>Set once the teardown is over, for a second caller of <see cref="TearDownAsync"/>.</summary>
    private readonly TaskCompletionSource _tornDown = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The canonical session directory. It is the identity.</summary>
    public SessionPath Location { get; }

    /// <summary>The held lock, and the record inside it.</summary>
    public SessionLock Lock { get; }

    /// <summary>
    /// The shared claim on the machine's browsers, held for as long as a browser of this session
    /// can run.
    /// </summary>
    /// <remarks>
    /// The open handle is the mechanism: Windows refuses a reinstall's exclusive open while it
    /// lives, and lets go of it however this process ends.
    /// </remarks>
    public MaintenanceLock BrowsersClaim { get; }

    /// <summary>
    /// The <c>@playwright/mcp</c> child, for this object's whole life. A resume that needs a new
    /// child replaces this whole object.
    /// </summary>
    public ChildConnection Child { get; }

    /// <summary>The browser's absolute path, or <c>null</c>.</summary>
    public string? BrowserExecutable { get; }

    /// <summary>
    /// The settings this session's child was launched with, against which a resume compares what it
    /// is asked for.
    /// </summary>
    public SessionRunSettings Settings { get; }

    /// <summary>
    /// How this session's browser was closed, or <c>null</c> while it has not been. From then on
    /// every call is refused until a resume, which replaces this object.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set before anything is closed. A <c>browser_close</c> that meets an armed debugger pause
    /// never answers, and the next call must still be told to resume.
    /// </para>
    /// <para>
    /// A resume waits for the close first. A child that is ended through its stdin while its
    /// browser is closing kills that browser about a millisecond later.
    /// </para>
    /// </remarks>
    public SessionClosure? Closed => Volatile.Read(ref _closed);

    /// <summary>
    /// Completes once this object can serve no call any more. A call that waits for its browser's
    /// download ends by this, because it has nothing with the child.
    /// </summary>
    public Task Over => _over.Task;

    /// <summary>Whether it is a <c>browserai_destroy</c> that ends this session.</summary>
    public bool IsBeingDestroyed => _cutShortToken.IsCancellationRequested;

    /// <summary>
    /// Marks the session closed, and answers whether this call is what closed it.
    /// </summary>
    private bool ClosesNow(SessionClosure closure)
    {
        if (Interlocked.CompareExchange(ref _closed, closure, null) is not null)
        {
            return false;
        }

        _ = _over.TrySetResult();
        return true;
    }

    /// <summary>
    /// Whether a clean close has been sent that is neither answered nor out of its cap.
    /// </summary>
    public bool CloseIsInFlight
    {
        get
        {
            lock (_closing)
            {
                return _closesInFlight.Exists(close => !close.IsCompleted);
            }
        }
    }

    /// <summary>
    /// Waits until every clean close in flight has finished, so that nothing cuts one short.
    /// Returns at once when there is none.
    /// </summary>
    /// <remarks>
    /// Everything that ends the child calls this first, except a destroy, which deletes the profile
    /// the close would save. Every close bounds itself, so this waits at most the cap and the end
    /// of a child.
    /// </remarks>
    public async Task WaitForTheCloseInFlightAsync()
    {
        Task[] closes;

        lock (_closing)
        {
            closes = [.. _closesInFlight];
        }

        if (closes.Length is 0)
        {
            return;
        }

        try
        {
            await Task.WhenAll(closes).WaitAsync(_cutShortToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_cutShortToken.IsCancellationRequested)
        {
            // The destroy ends the child itself.
        }
    }

    /// <summary>
    /// Lets a destroy end whatever clean close is in flight without waiting for it.
    /// </summary>
    /// <remarks>
    /// The one exception to waiting for a close: a destroy deletes the profile that the close would
    /// save.
    /// </remarks>
    public void CutTheCloseShort()
    {
        if (CloseIsInFlight && !_cutShortToken.IsCancellationRequested)
        {
            IdleLog.CloseCutShortByDestroy(Logger, Location.FullPath);
        }

        try
        {
            _cutShort.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The teardown has finished, and every close with it.
        }
    }

    /// <summary>
    /// Marks the session closed and its clean close as in flight, and answers <c>null</c> when
    /// something else has closed it. The caller completes what it returns once the close is over,
    /// on every path.
    /// </summary>
    /// <remarks>
    /// Both in one step, because the close's reason is written to disk before its request goes out.
    /// Whoever reads <see cref="Closed"/> in between and sees no close in flight ends the child
    /// before the browser was asked to save.
    /// </remarks>
    private TaskCompletionSource? BeginACleanClose(SessionClosure closure)
    {
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_closing)
        {
            if (!ClosesNow(closure))
            {
                return null;
            }

            _ = _closesInFlight.RemoveAll(finished => finished.IsCompleted);
            _closesInFlight.Add(close.Task);
        }

        return close;
    }

    /// <summary>
    /// Completes once no start of this session's browser by its resume is running.
    /// </summary>
    /// <remarks>
    /// A forwarded call and the agent's own close wait for it. A call that reached the child first
    /// would act on Playwright's blank page or on a tab that is being closed, and a tab list sent
    /// after a close would start the browser again. The start bounds itself and never waits on a
    /// call, so the two cannot block each other.
    /// </remarks>
    public Task BrowserStartSettled => Volatile.Read(ref _browserStart);

    /// <summary>
    /// Marks the start of this session's browser as running. Called before the session is
    /// published, so that no call can reach the child ahead of it; the resume completes what it
    /// returns on every path.
    /// </summary>
    public TaskCompletionSource BeginTheBrowserStart()
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Volatile.Write(ref _browserStart, start.Task);

        return start;
    }

    /// <summary>
    /// A logger that writes into this session's own log. Built once, because every call uses it.
    /// </summary>
    public ILogger Logger { get; }

    public SessionLogging Logging { get; }

    /// <summary>The config the child was started with.</summary>
    public GeneratedConfig Config { get; }

    /// <summary>Where that config was written.</summary>
    public string ConfigFile { get; }

    /// <summary>
    /// Whether this connection created the session and did not resume somebody else's.
    /// </summary>
    /// <remarks>
    /// A caller that drives a session it did not create is told so at its first use.
    /// <see cref="Proxy.CallerConnection.HasCreated"/> keeps it too, because a resume tears this
    /// object down before it opens the session again.
    /// </remarks>
    public bool CreatedHere { get; }

    /// <summary>Whether the notice about driving somebody else's session has been given.</summary>
    public bool NoticeGiven { get; set; }

    /// <summary>
    /// The countdown that ends this session's browser server once nothing uses it, or <c>null</c>
    /// when the idle setting is never.
    /// </summary>
    public BrowserIdleTimer? Idle { get; }

    /// <summary>When a call last named this session, or the person last used its window.</summary>
    public DateTimeOffset LastActivity => new(Volatile.Read(ref _lastActivity), TimeSpan.Zero);

    /// <summary>
    /// A call named this session, or the person used its window: notes the moment and restarts the
    /// countdown, whatever the call is answered with.
    /// </summary>
    public void NoteActivity()
    {
        Volatile.Write(ref _lastActivity, _clock.GetUtcNow().UtcTicks);
        Idle?.Touch();
    }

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
            await ended.WaitAsync(SessionTimes.ChildShutdown).ConfigureAwait(false);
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

    /// <summary>Whether the session's browser is watched and up, asked without waiting.</summary>
    private bool TheWatchedBrowserIsUp() =>
        Volatile.Read(ref _browserWatch) is IWatchedBrowser watched && !watched.HasEnded(out _);

    /// <summary>
    /// Logs once that this session's browser ended while calls were running, when nothing asked it
    /// to end.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asked when a call ends and not when the wait on the browser fires, because the browser
    /// server's answer can come first and no call would be left by then.
    /// </para>
    /// <para>
    /// A tab close beside the call accounts for a clean exit, because Firefox exits with 0 when its
    /// last tab closes. Calls of one session do run at the same time.
    /// </para>
    /// </remarks>
    private void SayIfTheBrowserEndedDuringACall(bool besideATabClose)
    {
        if (Volatile.Read(ref _disposed) is not 0
            || CloseIsInFlight
            || (Closed is { } closed && !EndedWithNobodyAsking(closed.Cause))
            || Volatile.Read(ref _browserWatch) is not IWatchedBrowser watched
            || !watched.HasEnded(out var exitCode)
            || Interlocked.Exchange(ref _endDuringACallSaid, 1) is not 0
            || (besideATabClose && exitCode is 0))
        {
            return;
        }

        SessionLog.BrowserEndedDuringACall(Logger, Location.FullPath, CloseReasons.ExitCodeText(exitCode), WhatWasRunning([.. _callsOverTheBrowser.Values]));
    }

    /// <summary>Whether a close's cause is a browser that ended with nobody asking.</summary>
    private static bool EndedWithNobodyAsking(SessionCloseCause cause) =>
        cause is SessionCloseCause.BrowserCrashed or SessionCloseCause.BrowserEnded or SessionCloseCause.WindowClosed or SessionCloseCause.ServerEnded;

    /// <summary>
    /// The running calls in words, for example <c>'browser_take_screenshot' was running</c>.
    /// </summary>
    private static string WhatWasRunning(IReadOnlyList<string> tools)
    {
        string[] quoted = [.. tools.Order(StringComparer.Ordinal).Select(static tool => $"'{tool}'")];

        return quoted.Length switch
        {
            0 => "a call was running",
            1 => $"{quoted[0]} was running",
            _ => $"{string.Join(", ", quoted[..^1])} and {quoted[^1]} were running",
        };
    }

    /// <inheritdoc />
    /// <remarks>
    /// <see cref="BrowserExitWatch"/> answers it, and no window is a closed session's, or one of a session
    /// whose browser is not watched.
    /// </remarks>
    bool IVisibleWindowOwner.HasAWindowOf(int processId) =>
        Closed is null && Volatile.Read(ref _browserWatch) is IWatchedBrowser watched && watched.HasAWindowOf(processId);

    /// <inheritdoc />
    void IVisibleWindowOwner.PersonWasActive() => NoteActivity();

    private void StopWatchingInput() => Interlocked.Exchange(ref _inputRegistration, null)?.Dispose();

    /// <summary>
    /// This session's idle countdown for the updater and the dashboard, or <c>null</c> once it is
    /// closed. Read from memory only, because it is asked every second.
    /// </summary>
    public SessionCountdown? Countdown()
    {
        if (Closed is not null)
        {
            return null;
        }

        return new SessionCountdown(
            Location.FullPath,
            Lock.Record.Purpose is { Length: > 0 } purpose ? purpose : null,
            Settings.Headed,
            Idle?.CountdownEndsAt,
            LastActivity,
            BrowserIsOpen);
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

    /// <summary>Whether this session has a window on the person's screen.</summary>
    public bool WindowIsVisible => Settings.Headed && Closed is null && BrowserIsOpen;

    /// <summary>
    /// Whether this session's browser server has a browser up: anything in the child's job beyond
    /// the child's own processes.
    /// </summary>
    /// <remarks>
    /// The one question everything that ends a browser asks. A job that cannot be read says no: a
    /// child torn down meanwhile has no browser.
    /// </remarks>
    public bool BrowserIsOpen
    {
        get
        {
            try
            {
                return _browserIsOpen(Child);
            }
            catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or ObjectDisposedException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// <c>browserai_close</c>: marks the session closed by the agent, records why, asks the browser
    /// to close itself, and ends the child once the browser has answered or the cap has run out.
    /// </summary>
    /// <remarks>
    /// The order matters: with the session closed first, a browser that never answers still leaves
    /// a session that a resume recovers. With no browser up no close is sent, because
    /// <c>browser_close</c> would start a browser in order to close it.
    /// </remarks>
    /// <param name="by">The connection the close arrived on, which the reason names.</param>
    /// <param name="why">What the call gave as its reason.</param>
    /// <param name="cancellationToken">Ends the caller's wait and never the close.</param>
    /// <param name="cause">
    /// The reason to record: <see cref="SessionCloseCause.Caller"/>, or
    /// <see cref="SessionCloseCause.SettingsChanged"/> for a resume that opens the browser again
    /// with other settings.
    /// </param>
    public async Task<AgentClose> CloseForTheAgentAsync(CallerConnection by, string why, CancellationToken cancellationToken, SessionCloseCause cause = SessionCloseCause.Caller)
    {
        ArgumentNullException.ThrowIfNull(by);

        // First, or the resume's tab list could go out after the close and start the browser again.
        if (!BrowserStartSettled.IsCompleted)
        {
            ProxyLog.WaitsForTheBrowserStart(Logger, cause is SessionCloseCause.SettingsChanged ? SessionToolSurface.Resume : SessionToolSurface.Close, Location.FullPath);
        }

        await BrowserStartSettled.WaitAsync(cancellationToken).ConfigureAwait(false);

        var closure = new SessionClosure(cause, _clock.GetUtcNow(), Idle?.Period)
        {
            ClosedBy = by,

            // The client and its folder and not a pid, because a model reads this back.
            By = by.Conversation(),
            Why = why,
        };

        if (BeginACleanClose(closure) is not { } finished)
        {
            return AgentClose.AlreadyClosed;
        }

        Task<ChildAnswer>? asked = null;

        try
        {
            // No row here: the call has a row of its own.
            await RecordAsync(closure, writeRow: false).ConfigureAwait(false);

            if (!BrowserIsOpen)
            {
                await EndTheChildAndLetTheBrowsersGoAsync().ConfigureAwait(false);
                return AgentClose.NothingWasOpen;
            }

            asked = AskUnlessGoneAsync(
                RequestMethods.ToolsCall,
                new JsonObject
                {
                    ["name"] = BrowserCloseTool,
                    ["arguments"] = new JsonObject(),
                },
                CancellationToken.None);
        }
        finally
        {
            // From here on the wait below marks it over.
            if (asked is null)
            {
                _ = finished.TrySetResult();
            }
        }

        // Observed, because this task faults when the child is ended before it answers.
        _ = asked.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        // The answer is how the wait ended, not how the close stands when this reads it. A resume
        // behind the same close can end the child the moment the cap runs out, and that would read
        // as a browser server that ended on its own.
        var letGo = LetTheAgentsCloseGoAtTheCapAsync(asked, closure, finished);

        AgentClose ended;

        try
        {
            ended = await letGo.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The close goes on without its caller, and the child is ended once it is over.
            IdleLog.CallerLeftItsClose(Logger, Location.FullPath, SessionTimes.BrowserCloseCap);
            _ = EndTheChildOnceTheCloseIsOverAsync();
            throw;
        }

        await EndTheChildAndLetTheBrowsersGoAsync().ConfigureAwait(false);

        return ended;
    }

    /// <summary>
    /// What a log line about an unanswered close adds when this run captures the network, or
    /// nothing.
    /// </summary>
    private string TheCaptureThatIsLost =>
        Settings.Run.CaptureNetwork ? $" {SessionAnswers.TheCaptureIsLost}" : string.Empty;

    /// <summary>
    /// Ends the child, and the browser with it, and then gives up the claim on the installed
    /// browsers.
    /// </summary>
    /// <remarks>
    /// In this order, because a reinstall that gets the claim deletes the browser's files. A child
    /// whose end failed keeps the claim until the teardown.
    /// </remarks>
    public async Task EndTheChildAndLetTheBrowsersGoAsync()
    {
        await Child.DisposeAsync().ConfigureAwait(false);

        BrowsersClaim.Dispose();
    }

    /// <summary>
    /// Ends the child once every close in flight is over, for a caller that did not wait.
    /// </summary>
    private async Task EndTheChildOnceTheCloseIsOverAsync()
    {
        try
        {
            await WaitForTheCloseInFlightAsync().ConfigureAwait(false);
            await EndTheChildAndLetTheBrowsersGoAsync().ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is ObjectDisposedException or InvalidOperationException or IOException)
        {
            // A teardown got there first. It waits for the same close and ends the same child.
        }
    }

    /// <summary>
    /// At a shutdown: marks the session closed, records why, and lets the browser save and close
    /// itself, for at most <see cref="SessionTimes.BrowserCloseCap"/>. Does nothing for a session
    /// that is closed or closing.
    /// </summary>
    /// <param name="cause">
    /// Why this process is shutting down, as <see cref="SessionManager.ShuttingDownBecause"/> was
    /// told.
    /// </param>
    public async Task CloseTheBrowserForShutdownAsync(SessionCloseCause cause = SessionCloseCause.ServerShutDown)
    {
        var closure = new SessionClosure(cause, _clock.GetUtcNow(), Idle?.Period)
        {
            By = AttachedTo?.Conversation(),
        };

        if (BeginACleanClose(closure) is not { } finished)
        {
            return;
        }

        try
        {
            // Recorded first, and also with no browser up, so that whoever opens the session next
            // can say why it was closed.
            await RecordAsync(closure, writeRow: true).ConfigureAwait(false);

            if (!BrowserIsOpen)
            {
                return;
            }

            using var cap = new CancellationTokenSource(SessionTimes.BrowserCloseCap, _clock);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(cap.Token, _cutShortToken);

            var answer = await AskUnlessGoneAsync(
                RequestMethods.ToolsCall,
                new JsonObject
                {
                    ["name"] = BrowserCloseTool,
                    ["arguments"] = new JsonObject(),
                },
                either.Token).ConfigureAwait(false);

            if (!Confirms(answer))
            {
                await TheCloseWasNotConfirmedAsync(closure).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_cutShortToken.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException)
        {
            IdleLog.ShutdownCloseUnanswered(Logger, Location.FullPath, SessionTimes.BrowserCloseCap, TheCaptureThatIsLost);
            await TheCloseWasNotConfirmedAsync(closure).ConfigureAwait(false);
        }
        finally
        {
            _ = finished.TrySetResult();
        }
    }

    /// <summary>
    /// Marks the agent's close as over once it is answered or the cap has run out, and says which.
    /// </summary>
    /// <remarks>
    /// It ends nothing itself. A dead child comes back from <see cref="ChildConnection.AskAsync"/>
    /// as an answer with a transport failure and never as an exception.
    /// </remarks>
    private async Task<AgentClose> LetTheAgentsCloseGoAtTheCapAsync(Task<ChildAnswer> close, SessionClosure closure, TaskCompletionSource finished)
    {
        try
        {
            var answer = await close.WaitAsync(SessionTimes.BrowserCloseCap, _clock).ConfigureAwait(false);

            if (Confirms(answer))
            {
                return AgentClose.Closed;
            }

            await TheCloseWasNotConfirmedAsync(closure).ConfigureAwait(false);

            return answer.TransportFailure is null ? AgentClose.Failed : AgentClose.ServerEnded;
        }
        catch (TimeoutException)
        {
            IdleLog.CallersCloseUnanswered(Logger, Location.FullPath, SessionTimes.BrowserCloseCap, TheCaptureThatIsLost);
            await TheCloseWasNotConfirmedAsync(closure).ConfigureAwait(false);

            return AgentClose.CapRanOut;
        }
#pragma warning disable CA1031 // // The answer says that the close failed; this only marks it over.
        catch (Exception)
#pragma warning restore CA1031
        {
            return AgentClose.ServerEnded;
        }
        finally
        {
            _ = finished.TrySetResult();
        }
    }

    /// <summary>Whether a browser server's answer to a close says that the browser closed.</summary>
    /// <remarks>
    /// An answer can be an error and the close have gone well: <c>@playwright/mcp</c> 0.0.88 puts the
    /// errors of a page into the next answer. Then the line of code that closed the browser stands in
    /// it. Without that line the tool failed before it came to the close.
    /// </remarks>
    private bool Confirms(ChildAnswer answer)
    {
        if (answer.TransportFailure is not null)
        {
            return false;
        }

        var said = answer.ProtocolFailure?.Message ?? WireJson.TextOf(answer.Response?.Result);
        var failed = answer.ProtocolFailure is not null || (answer.Response?.Result is JsonObject result && result["isError"] is JsonValue error && error.TryGetValue<bool>(out var isError) && isError);

        if (!failed || said.Contains(TheClosingLine, StringComparison.Ordinal))
        {
            return true;
        }

        IdleLog.CloseAnsweredWithAnError(Logger, Location.FullPath, said, TheCaptureThatIsLost);
        return false;
    }

    /// <summary>
    /// Records that the browser was asked to close and did not say that it had, so that whoever opens
    /// the session next is told to read a stored value back.
    /// </summary>
    /// <remarks>
    /// The close itself was recorded before it was asked for, so this is a second statement, and the
    /// newest one holds. Called before the close is marked over: a resume that waits for it reads
    /// <see cref="Closed"/> next. After a destroy cut the close short there is nobody to tell.
    /// </remarks>
    private async Task TheCloseWasNotConfirmedAsync(SessionClosure closure)
    {
        if (_cutShortToken.IsCancellationRequested)
        {
            return;
        }

        var unconfirmed = closure with { Unconfirmed = true };

        _ = Interlocked.CompareExchange(ref _closed, unconfirmed, closure);

        await RecordAsync(unconfirmed, writeRow: false).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The teardown a client going away or a process shutting down asks for. A
    /// <c>destroy</c> calls <see cref="TearDownAsync"/> itself, to cut a close in
    /// flight short.
    /// </remarks>
    public ValueTask DisposeAsync() => TearDownAsync();

    /// <summary>
    /// Tears this session down, for a destroy, a client that went away, a shutdown, and a resume
    /// that opens the session again.
    /// </summary>
    /// <param name="cutTheCloseShort">
    /// Whether a clean close in flight may be ended without waiting for it, which only a destroy
    /// asks for.
    /// </param>
    /// <remarks>
    /// Every caller returns only once the session has been torn down, as with
    /// <see cref="ChildConnection.DisposeAsync"/>: the process ends after a shutdown, and a release
    /// that still waited for the browser to save would end with it. Only the first caller gets a
    /// failure.
    /// </remarks>
    public async ValueTask TearDownAsync(bool cutTheCloseShort = false)
    {
        // Before the guard below, so that a destroy also frees a teardown that is already waiting
        // on a close.
        if (cutTheCloseShort)
        {
            CutTheCloseShort();
        }

        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            await _tornDown.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            await TearDownOnceAsync().ConfigureAwait(false);
        }
        finally
        {
            _ = _tornDown.TrySetResult();
        }
    }

    private async Task TearDownOnceAsync()
    {
        // A call that waits for the browser's download has nothing with the child, so the child's
        // end would not end it.
        _ = _over.TrySetResult();

        // A close in flight is waited for before the child is ended. When its stdin closes,
        // @playwright/mcp kills a browser that is still closing. Logged, because the wait can be
        // long.
        if (CloseIsInFlight && !_cutShortToken.IsCancellationRequested)
        {
            IdleLog.TeardownWaitsForTheClose(Logger, Location.FullPath, SessionTimes.BrowserCloseCap);
        }

        // The timer first, so that it cannot start a close of a child that is being torn down.
        if (Idle is not null)
        {
            await Idle.DisposeAsync().ConfigureAwait(false);
        }

        StopWatching();

        // Before the watch below, whose pid it compares with.
        StopWatchingInput();

        // So that a browser this teardown ends is not taken for one that ended on its own.
        Interlocked.Exchange(ref _browserWatch, null)?.Dispose();

        // The agent's own close or the shutdown's, which the timer does not know about.
        await WaitForTheCloseInFlightAsync().ConfigureAwait(false);

        // Closes the child's stdin, which is Playwright's own clean way out, and then the job,
        // which takes any browser that is left.
        await Child.DisposeAsync().ConfigureAwait(false);

        // The child's end ends every call it had, and each still writes how it ended.
        await WaitForTheCallsToEndAsync().ConfigureAwait(false);

        await Lock.DisposeAsync().ConfigureAwait(false);

        // After the child: a reinstall may delete the browsers as soon as this claim is gone.
        BrowsersClaim.Dispose();

        // Last, so that everything logged on the way down is kept, and before a destroy deletes the
        // folder that holds the file.
        Logging.Dispose();

        await TryDeleteConfigAsync().ConfigureAwait(false);

        _cutShort.Dispose();
    }

    /// <summary>
    /// Sets what runs once the browser ended without BrowserAI closing it: the release of a session
    /// whose client went. Set once.
    /// </summary>
    public void WhenTheBrowserEndsOnItsOwn(Func<LiveSession, Task> afterTheBrowserEnded) =>
        Volatile.Write(ref _afterTheBrowserEnded, afterTheBrowserEnded);

    /// <summary>Whether a forwarded call has left a browser up in this session.</summary>
    public bool BrowserWasSeenUp => Volatile.Read(ref _browserSeenUp) is 1;

    /// <summary>
    /// A forwarded call is about to go out, so an earlier close of the last tab no longer explains
    /// a browser that ends.
    /// </summary>
    public void NoteTheCall() => Volatile.Write(ref _lastCallLeftNoTab, 0);

    /// <summary>
    /// Notes whether a <c>browser_tabs</c> close left no tab. Firefox exits when its last tab
    /// closes, and the reason then has to say that the agent did it and not a person.
    /// </summary>
    public void NoteWhatATabCloseLeft(string tool, JsonObject? arguments, JsonNode? result)
    {
        if (ClosesATab(tool, arguments) && result is JsonObject answered && UpstreamTab.ParseList(WireJson.TextOf(answered)).Count is 0)
        {
            Volatile.Write(ref _lastCallLeftNoTab, 1);
        }
    }

    private static bool ClosesATab(string tool, JsonObject? arguments) =>
        string.Equals(tool, TabsTool, StringComparison.Ordinal)
            && arguments?["action"] is JsonValue action
            && action.GetValueKind() is System.Text.Json.JsonValueKind.String
            && string.Equals(action.GetValue<string>(), "close", StringComparison.Ordinal);

    /// <summary>
    /// Starts watching the browser's main process once a call has left a browser up. Asked after
    /// every forwarded call, so a browser that could not be told from its helpers is looked for again
    /// at the next one.
    /// </summary>
    /// <remarks>
    /// Without it a person who closes the window goes unnoticed: <c>@playwright/mcp</c> starts a
    /// new browser at the next call, and in Firefox the tabs are gone.
    /// </remarks>
    public void WatchTheBrowser()
    {
        if (Closed is not null || Volatile.Read(ref _disposed) is not 0 || Volatile.Read(ref _browserWatch) is not null || !BrowserIsOpen)
        {
            return;
        }

        Volatile.Write(ref _browserSeenUp, 1);

        var watch = _watchTheBrowser(Child, BrowserExecutable, TheBrowserEnded);

        if (watch is not null && Interlocked.CompareExchange(ref _browserWatch, watch, null) is not null)
        {
            watch.Dispose();
            return;
        }

        // A visible session joins the input check only now, because the watched pid is what the
        // window in front is compared with.
        if (watch is not null && _inputWatch is { } inputs)
        {
            var registration = inputs.Watch(this);

            if (Interlocked.CompareExchange(ref _inputRegistration, registration, null) is not null)
            {
                registration.Dispose();
            }
        }
    }

    /// <summary>
    /// The folder this session's Chromium keeps its profile in when that is not the session's own,
    /// or <c>null</c>.
    /// </summary>
    /// <remarks>
    /// A Windows policy named <c>UserDataDir</c> moves the profile, whatever the command line says.
    /// A Chromium on the session's folder holds its lock file there. When that file is missing,
    /// only the browser's own word for another folder counts; without one the next call asks again.
    /// </remarks>
    public string? ProfileElsewhere()
    {
        if (Volatile.Read(ref _profileElsewhere) is { } known)
        {
            return known;
        }

        if (Volatile.Read(ref _profileIsOurs) is 1
            || BrowserConfiguration.IsFirefox(Config.Browser)
            || Volatile.Read(ref _browserWatch) is not IWatchedBrowser watched)
        {
            return null;
        }

        if (ProfileFolder.HoldsAChromium(Config.ProfileDirectory))
        {
            Volatile.Write(ref _profileIsOurs, 1);
            return null;
        }

        if (ProfileFolder.OfTheChromium(watched.ProcessId) is not { } folder
            || string.Equals(folder, Config.ProfileDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        Volatile.Write(ref _profileElsewhere, folder);
        return folder;
    }

    /// <summary>
    /// The browser ended and BrowserAI had not asked it to: closes the session, records the reason
    /// and ends its browser server.
    /// </summary>
    /// <remarks>
    /// 0 is a clean exit, as when a person closes the window or Firefox closes its last tab; any
    /// other code is a crash or a kill. Every close of BrowserAI's own marks the session first, so
    /// its exits are passed over here.
    /// </remarks>
    public void TheBrowserEnded(int? exitCode)
    {
        if (Volatile.Read(ref _disposed) is not 0 || Closed is not null || CloseIsInFlight)
        {
            return;
        }

        if (Child.ChildHasGone)
        {
            _ = RecordTheServerEndedAsync();
            return;
        }

        var cause = exitCode is { } code && code is not 0 ? SessionCloseCause.BrowserCrashed
            : Volatile.Read(ref _lastCallLeftNoTab) is 1 || Volatile.Read(ref _tabClosesRunning) is not 0 ? SessionCloseCause.LastTabClosed
            : Settings.Headed ? SessionCloseCause.WindowClosed
            : SessionCloseCause.BrowserEnded;

        var closure = new SessionClosure(cause, _clock.GetUtcNow(), Idle?.Period) { ExitCode = exitCode };

        if (!ClosesNow(closure))
        {
            return;
        }

        // Not awaited, because this is the callback of the wait on the browser. The record is
        // queued before the call returns, so it is written ahead of the release below, and it logs
        // its own failure.
        _ = RecordAsync(closure, writeRow: true);

        _ = EndTheChildOnceTheCloseIsOverAsync();

        if (Volatile.Read(ref _afterTheBrowserEnded) is { } after)
        {
            _ = Task.Run(() => after(this), CancellationToken.None);
        }
    }

    /// <summary>Records once that this session's browser server ended on its own.</summary>
    /// <remarks>
    /// It does not mark the session closed: a call that meets it is answered with
    /// <see cref="SessionErrors.BrowserServerHasGone"/>.
    /// </remarks>
    public Task RecordTheServerEndedAsync()
    {
        if (Closed is not null || Interlocked.Exchange(ref _serverEndRecorded, 1) is not 0)
        {
            return Task.CompletedTask;
        }

        return RecordAsync(new SessionClosure(SessionCloseCause.ServerEnded, _clock.GetUtcNow(), Idle?.Period), writeRow: true);
    }

    /// <summary>
    /// Records why the background ended, for a session it lets go with nothing to keep, unless a
    /// close is already recorded.
    /// </summary>
    public Task RecordTheBackgroundsEndAsync(SessionCloseCause cause, string? by)
    {
        if (Closed is not null || Volatile.Read(ref _serverEndRecorded) is not 0)
        {
            return Task.CompletedTask;
        }

        var closure = new SessionClosure(cause, _clock.GetUtcNow(), Idle?.Period) { By = by };

        return ClosesNow(closure)
            ? RecordAsync(closure, writeRow: true)
            : Task.CompletedTask;
    }

    /// <summary>
    /// Records that this session was let go with nothing to keep, unless a close is already
    /// recorded.
    /// </summary>
    /// <param name="by">The client that drove it and went away.</param>
    /// <param name="detail">Why there was nothing to keep, in one clause.</param>
    public Task RecordTheReleaseAsync(string? by, string detail)
    {
        if (Closed is not null || Volatile.Read(ref _serverEndRecorded) is not 0)
        {
            return Task.CompletedTask;
        }

        var closure = new SessionClosure(SessionCloseCause.Released, _clock.GetUtcNow(), Idle?.Period) { By = by, Detail = detail };

        return ClosesNow(closure)
            ? RecordAsync(closure, writeRow: true)
            : Task.CompletedTask;
    }

    /// <summary>
    /// Writes a close's reason into the session's record. A record that cannot be written stops
    /// nothing, because the close has happened.
    /// </summary>
    /// <remarks>
    /// <see cref="SessionLock.RecordCloseAsync"/> queues it before this returns, so a caller that
    /// cannot await it still has it written ahead of the release.
    /// </remarks>
    /// <param name="closure">The close.</param>
    /// <param name="writeRow">
    /// Whether to write a log row, for a close that has no call of its own.
    /// </param>
    private async Task RecordAsync(SessionClosure closure, bool writeRow)
    {
        // Nobody can use a closed session's window.
        StopWatchingInput();

        try
        {
            await Lock.RecordCloseAsync(closure.Recorded.Write(), writeRow ? CloseReasons.Of(closure, asking: null) : null).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SqliteException or ObjectDisposedException)
        {
            SessionLog.CloseNotRecorded(Lock.Logger, Lock.Location.FullPath, closure.Cause.ToString(), failure);
        }
    }

    /// <summary>Playwright's tab tool.</summary>
    private const string TabsTool = "browser_tabs";

    /// <summary>
    /// What <c>browser_close</c> of <c>@playwright/mcp</c> 0.0.88 writes into its answer, as the code it
    /// ran, once it has come to closing the browser.
    /// </summary>
    private const string TheClosingLine = "browser.close()";

    /// <summary>
    /// The idle close: ends the whole browser server when a browser is up, and does nothing when
    /// none is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The browser is asked to close itself first, so that it saves everything. That wait has a
    /// cap, because a browser stopped at an armed debugger pause never answers; its child still
    /// ends when its stdin closes.
    /// </para>
    /// <para>
    /// A record that cannot be written does not stop this close: nobody could be refused, and the
    /// browser would stay up to protect a log line.
    /// </para>
    /// </remarks>
    private async Task<BrowserCloseResult?> CloseForIdleAsync()
    {
        if (Volatile.Read(ref _disposed) is not 0 || Closed is not null || CloseIsInFlight || !BrowserIsOpen)
        {
            return null;
        }

        var before = ProcessesInTheJob();

        var idle = new SessionClosure(SessionCloseCause.Idle, _clock.GetUtcNow(), Idle?.Period)
        {
            Detail = Settings.Headed ? CloseReasons.NobodyUsedTheWindow : null,
        };

        if (BeginACleanClose(idle) is not { } finished)
        {
            // The agent's own close got there first.
            return null;
        }

        try
        {
            // The row is written below, before the close, so that a teardown that hangs shows as a
            // call without an answer.
            await RecordAsync(idle, writeRow: false).ConfigureAwait(false);

            long? row = null;

            try
            {
                row = await Lock.AppendAsync(CloseReasons.LogRowTool, IdleCloseWhy).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is SqliteException or ObjectDisposedException)
            {
                SessionLog.IdleCloseNotRecorded(Lock.Logger, Lock.Location.FullPath, failure);
            }

            var confirmed = await AskTheBrowserToCloseAsync().ConfigureAwait(false);

            if (!confirmed)
            {
                await TheCloseWasNotConfirmedAsync(idle).ConfigureAwait(false);
            }

            await EndTheChildAndLetTheBrowsersGoAsync().ConfigureAwait(false);

            await SettleAsync(
                Lock,
                row,
                confirmed ? SessionStore.Successful : SessionStore.Failed,
                confirmed ? null : Encoding.UTF8.GetBytes(CloseReasons.NotConfirmed)).ConfigureAwait(false);

            return new BrowserCloseResult(before, ProcessesInTheJob());
        }
        finally
        {
            // Only now, with the child ended, so that a resume waiting on this opens a folder
            // nothing writes into any more.
            _ = finished.TrySetResult();
        }
    }

    /// <summary>
    /// The idle close's own <c>browser_close</c>, waited on until the browser answers, the cap runs
    /// out or a destroy cuts it short. The child is ended next either way.
    /// </summary>
    /// <returns>Whether the browser said that it closed.</returns>
    private async Task<bool> AskTheBrowserToCloseAsync()
    {
        using var cap = new CancellationTokenSource(SessionTimes.BrowserCloseCap, _clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cap.Token, _cutShortToken);

        try
        {
            return Confirms(await AskUnlessGoneAsync(
                RequestMethods.ToolsCall,
                new JsonObject
                {
                    ["name"] = BrowserCloseTool,
                    ["arguments"] = new JsonObject(),
                },
                either.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (_cutShortToken.IsCancellationRequested)
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            IdleLog.IdleCloseUnanswered(Logger, Location.FullPath, SessionTimes.BrowserCloseCap, TheCaptureThatIsLost);
            return false;
        }
    }

    /// <summary>
    /// Asks the browser server for a close, and answers for one that has gone.
    /// </summary>
    /// <remarks>
    /// A browser can outlive its server. A request that is sent after the server's end is never
    /// answered, so each close would wait for its whole cap.
    /// </remarks>
    private Task<ChildAnswer> AskUnlessGoneAsync(string method, JsonNode? parameters, CancellationToken cancellationToken) =>
        Child.ChildHasGone
            ? Task.FromResult(new ChildAnswer { TransportFailure = new IOException("The browser server had ended before it was asked to close the browser.") })
            : Child.AskAsync(method, parameters, cancellationToken);

    /// <summary>
    /// How many processes the child's job holds, for the log, or zero once the job cannot be read.
    /// </summary>
    private int ProcessesInTheJob()
    {
        try
        {
            return Child.JobProcessIds().Count;
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or ObjectDisposedException)
        {
            return 0;
        }
    }

    /// <summary>Settles the idle close's row, when one was written.</summary>
    private static Task SettleAsync(SessionLock sessionLock, long? row, string outcome, byte[]? failure) =>
        row is { } id ? sessionLock.SettleAsync(id, outcome, failure) : Task.CompletedTask;

    private async Task TryDeleteConfigAsync()
    {
        try
        {
            await FileSystemThread.DeleteFileAsync(ConfigFile).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // // A leftover config is litter in a per-run folder that the next run sweeps.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}

/// <summary>The per-run settings one child of a session was launched with.</summary>
/// <remarks>
/// A record, so that a resume can compare two of them by value. They are stored with the session so
/// that a resume can say what it would change; a call is never filled in from them.
/// </remarks>
/// <param name="Headed">Whether the browser has a window.</param>
/// <param name="Transcript">
/// Whether upstream writes <c>session.md</c>, its <c>saveSession</c>.
/// </param>
/// <param name="Debug">
/// Whether every line of this session's log is written to the shared log, and not only its
/// warnings.
/// </param>
/// <param name="Run">Everything else a caller can set per run.</param>
/// <param name="Idle">How long the browser may sit unused before BrowserAI closes it.</param>
internal sealed record SessionRunSettings(bool Headed, bool Transcript, bool Debug, RunOptions Run, IdleSetting Idle)
{
    /// <summary>
    /// The settings that are on or off, as a call names them. A verdict's
    /// <see cref="ArgumentRefusal"/> may name only these.
    /// </summary>
    public static IReadOnlyList<string> Switches { get; } =
        [RunSettingNames.Headed, RunSettingNames.Transcript, RunSettingNames.CaptureNetwork, RunSettingNames.IgnoreHttpsErrors, RunSettingNames.Debug];

    /// <summary>Whether one of the <see cref="Switches"/> is on in this run.</summary>
    public bool IsOn(string setting) =>
        setting switch
        {
            RunSettingNames.Headed => Headed,
            RunSettingNames.Transcript => Transcript,
            RunSettingNames.CaptureNetwork => Run.CaptureNetwork,
            RunSettingNames.IgnoreHttpsErrors => Run.IgnoreHttpsErrors,
            RunSettingNames.Debug => Debug,
            _ => throw new ArgumentOutOfRangeException(nameof(setting), setting, "Not a per-run setting that is on or off."),
        };

    /// <summary>The settings as the record stores them, each named as a call names it.</summary>
    public string Write()
    {
        var settings = new JsonObject
        {
            [RunSettingNames.Headed] = Headed,
            [RunSettingNames.Transcript] = Transcript,
            [RunSettingNames.CaptureNetwork] = Run.CaptureNetwork,
            [IdleSetting.ParameterName] = Idle.Minutes is { } minutes ? JsonValue.Create(minutes) : JsonValue.Create(IdleSetting.NeverWord),
            [RunSettingNames.Viewport] = Run.Viewport.ToString(),
            [RunSettingNames.Locale] = Run.Locale,
            [RunSettingNames.TimeZone] = Run.TimeZone,
            [RunSettingNames.IgnoreHttpsErrors] = Run.IgnoreHttpsErrors,
            [RunSettingNames.Debug] = Debug,
        };

        // Only where there is one, as in every record written before the setting existed.
        if (Run.Device is { } device)
        {
            settings[RunSettingNames.Device] = device;
        }

        return settings.ToJsonString();
    }

    /// <summary>
    /// The settings back out of the record, or <c>null</c> when one is missing or cannot be read.
    /// </summary>
    /// <remarks>
    /// All or nothing: a comparison with half a run would hold a call back for a difference nobody
    /// asked for.
    /// </remarks>
    public static SessionRunSettings? Read(string value)
    {
        try
        {
            if (JsonNode.Parse(value) is not JsonObject read
                || flag(read, RunSettingNames.Headed) is not { } headed
                || flag(read, RunSettingNames.Transcript) is not { } transcript
                || flag(read, RunSettingNames.CaptureNetwork) is not { } capture
                || flag(read, RunSettingNames.IgnoreHttpsErrors) is not { } ignore
                || flag(read, RunSettingNames.Debug) is not { } debug
                || text(read, RunSettingNames.Locale) is not { } locale
                || text(read, RunSettingNames.Viewport) is not { } viewport
                || !ViewportSize.TryParse(viewport, out var size)
                || idle(read) is not { } setting
                || read[RunSettingNames.TimeZone] is not (null or JsonValue)
                || (read[RunSettingNames.Device] is not null && text(read, RunSettingNames.Device) is null))
            {
                return null;
            }

            var zone = read[RunSettingNames.TimeZone] is JsonValue named && named.TryGetValue<string>(out var spelled) ? spelled : null;

            if (read[RunSettingNames.TimeZone] is not null && zone is null)
            {
                return null;
            }

            return new SessionRunSettings(
                headed,
                transcript,
                debug,
                new RunOptions
                {
                    Viewport = size,

                    // Older records have no device, and those runs had none.
                    Device = text(read, RunSettingNames.Device),
                    Locale = locale,
                    TimeZone = zone,
                    IgnoreHttpsErrors = ignore,
                    CaptureNetwork = capture,
                },
                setting);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }

        static bool? flag(JsonObject node, string name) =>
            node[name] is JsonValue value && value.TryGetValue<bool>(out var read) ? read : null;

        static string? text(JsonObject node, string name) =>
            node[name] is JsonValue value && value.TryGetValue<string>(out var read) ? read : null;

        static IdleSetting? idle(JsonObject node) => node[IdleSetting.ParameterName] switch
        {
            JsonValue value when value.TryGetValue<int>(out var minutes) && minutes >= 1 => IdleSetting.Of(minutes),
            JsonValue value when value.TryGetValue<string>(out var word) && string.Equals(word, IdleSetting.NeverWord, StringComparison.Ordinal) => IdleSetting.Never,
            _ => null,
        };
    }
}

/// <summary>How <c>browserai_close</c> ended.</summary>
internal enum AgentClose
{
    /// <summary>The browser answered its close within the cap.</summary>
    Closed,

    /// <summary>No browser was up, so no close was sent.</summary>
    NothingWasOpen,

    /// <summary>The browser did not answer within the cap, and the child was ended.</summary>
    CapRanOut,

    /// <summary>The browser server ended before it had answered the close.</summary>
    ServerEnded,

    /// <summary>
    /// The browser server answered with an error before it came to the close, and the child was ended.
    /// </summary>
    Failed,

    /// <summary>Another close got there first, and this one did nothing.</summary>
    AlreadyClosed,
}

/// <summary>Whether a connection may drive a session.</summary>
internal enum SessionClaim
{
    /// <summary>
    /// The session is attached to this connection. Or this connection's client has gone and nobody
    /// drives the session: then the call goes on and the session stays nobody's.
    /// </summary>
    Attached,

    /// <summary>Its client had gone, and this connection has taken it over.</summary>
    TakenOver,

    /// <summary>Another connection that is still open drives it.</summary>
    HeldElsewhere,

    /// <summary>It is being let go. To a caller it is a session nobody holds.</summary>
    Releasing,
}

/// <summary>Who or what closed a session's browser.</summary>
/// <remarks>
/// The names are stored in every session's record, so renaming one breaks the records already
/// written. A name this build does not know reads back as <see cref="Unknown"/>.
/// </remarks>
internal enum SessionCloseCause
{
    /// <summary>BrowserAI's own idle countdown.</summary>
    Idle,

    /// <summary>A close call, from this client or another.</summary>
    Caller,

    /// <summary>
    /// A person closed the window: the browser exited cleanly with nobody asking.
    /// </summary>
    WindowClosed,

    /// <summary>
    /// The browser exited after <c>browser_tabs</c> closed its last tab, as Firefox does.
    /// </summary>
    LastTabClosed,

    /// <summary>A browser without a window exited cleanly with nobody asking.</summary>
    BrowserEnded,

    /// <summary>The browser ended with a non-zero exit code: a crash or a kill.</summary>
    BrowserCrashed,

    /// <summary>The browser server, the node child, ended with nobody ending it.</summary>
    ServerEnded,

    /// <summary>
    /// BrowserAI was asked to stop through its pipe, as the uninstaller does. Older records also
    /// hold it for an update and for a stop by a person.
    /// </summary>
    Stopped,

    /// <summary>
    /// The BrowserAI a client started shut down because that client went away. Only the in-process
    /// tests record it.
    /// </summary>
    ServerShutDown,

    /// <summary>The session was let go after its client went away, with nothing to keep.</summary>
    Released,

    /// <summary>A resume closed the browser to open it with other settings.</summary>
    SettingsChanged,

    /// <summary>The background closed every session to install an update.</summary>
    Updating,

    /// <summary>The background ended on a failure and closed its sessions on the way out.</summary>
    Failed,

    /// <summary>Windows was signing the person out or shutting down.</summary>
    SignOut,

    /// <summary>Never recorded, only read back: an opening that no close followed.</summary>
    Unrecorded,

    /// <summary>Read back: a cause this build does not know.</summary>
    Unknown,
}

/// <summary>How and when a session's browser was closed.</summary>
/// <param name="Cause">Who or what closed it.</param>
/// <param name="At">When.</param>
/// <param name="IdlePeriod">
/// The session's idle period, which the refusal names after an idle close.
/// </param>
internal sealed record SessionClosure(SessionCloseCause Cause, DateTimeOffset At, TimeSpan? IdlePeriod)
{
    /// <summary>The connection whose call closed it. Known in this process only.</summary>
    public Proxy.CallerConnection? ClosedBy { get; init; }

    /// <summary>That client in words, which the record keeps.</summary>
    public string? By { get; init; }

    /// <summary>What the closing call gave as its reason.</summary>
    public string? Why { get; init; }

    /// <summary>The browser's exit code, when it ended with nobody asking.</summary>
    public int? ExitCode { get; init; }

    /// <summary>A clause of BrowserAI's own, for a cause that has one.</summary>
    public string? Detail { get; init; }

    /// <summary>
    /// Whether the browser was asked to close and did not say that it had.
    /// </summary>
    public bool Unconfirmed { get; init; }

    /// <summary>The close as the record keeps it.</summary>
    public RecordedClose Recorded => new(Cause, By, Why, ExitCode, OpenedAt: null, Detail, Unconfirmed);
}
