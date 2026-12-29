// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Logging;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;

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
internal sealed partial class LiveSession : IAsyncDisposable, IVisibleWindowOwner
{
    private readonly TimeProvider _clock;
    private long _lastActivity;
    private int _disposed;

    /// <summary>Set once the teardown is over, for a second caller of <see cref="TearDownAsync"/>.</summary>
    private readonly TaskCompletionSource _tornDown = new(TaskCreationOptions.RunContinuationsAsynchronously);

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
