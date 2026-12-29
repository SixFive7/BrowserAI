// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Updates;

/// <summary>
/// The update core of the background: when to check, what to hold, when to ask the relays, and how
/// to hand over to the installer.
/// </summary>
/// <remarks>
/// <para>
/// A downloaded update is held while anything uses BrowserAI: a listed session whose countdown has
/// not run out, or a connected relay whose own countdown runs or whose client has a call in flight.
/// Nothing ends for an update that is held.
/// </para>
/// <para>
/// When nothing holds it, all relays are asked at once whether they may end. A no, a missing
/// answer, a relay that withdraws its yes, or a newcomer calls the update off for every relay. Only
/// when all said yes do they end, does the package go to <c>Update.exe</c>, and does the background
/// exit.
/// </para>
/// <para>
/// The ready toast goes up only once the update has to wait. One that installs at once shows the
/// person a single message, the installed toast of the start after it.
/// </para>
/// <para>
/// A version that did not install is not installed unasked again until a wait has passed, which
/// doubles with every try. The start after a failed apply finds the same package on disk, so
/// without the wait an update that some program blocks would be tried again every few seconds. The
/// try is recorded before the hand-over (<see cref="IUpdateTries"/>), because that ends this
/// process. <i>Install now</i> does not wait.
/// </para>
/// <para>
/// Before anything is ended, <see cref="IInstallFolderLook"/> looks whether another program has a
/// file of the program folder open, which would make the install fail.
/// </para>
/// <para>
/// No seam is called while the core holds its lock, and <see cref="Changed"/> and
/// <see cref="RelayWithdrew"/> only record what they were told. The work they cause runs on the
/// core's own clock, so the background may call them from inside its own bookkeeping.
/// </para>
/// </remarks>
internal sealed partial class BackgroundUpdates : IUpdateHolds, IDisposable
{
    private readonly UpdateInstall _install;
    private readonly UpdateSourceReading _source;
    private readonly Func<UpdateFeed, IBackgroundUpdateClient> _clientFor;
    private readonly IUpdateTries _tries;
    private readonly IUpdateRelays _relays;
    private readonly IUpdateSessions _sessions;
    private readonly IInstallFolderLook _folder;
    private readonly IUpdateToasts _toasts;
    private readonly IUpdateCheckStamp _stamp;
    private readonly Action<bool> _installing;
    private readonly Func<Task> _requestExit;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly UpdateBudgets _budgets;

    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _ending;
    private readonly ITimer _checkTimer;
    private readonly ITimer _holdTimer;
    private readonly HashSet<string> _toasted = [with(StringComparer.OrdinalIgnoreCase)];

    private IBackgroundUpdateClient? _client;
    private Phase _phase;
    private UpdateCandidate? _held;
    private string? _downloading;
    private Attempt? _attempt;
    private DateTimeOffset? _tickAt;
    private bool _silent;

    private bool _passRunning;
    private bool _started;
    private bool _disposed;

    /// <summary>Builds the core. Nothing runs until <see cref="StartAsync"/>.</summary>
    /// <param name="install">What this build is and where it was installed from.</param>
    /// <param name="source">What the background's arguments said about the update source.</param>
    /// <param name="clientFor">Builds the Velopack client for a feed; called once, and only when this build may check.</param>
    /// <param name="tries">The record of the last try to install an update.</param>
    /// <param name="relays">The relays the background serves.</param>
    /// <param name="sessions">The background's sessions.</param>
    /// <param name="folder">Looks whether another program would keep an update from installing.</param>
    /// <param name="toasts">The update toasts.</param>
    /// <param name="stamp">The record of the last check.</param>
    /// <param name="installing">
    /// Told <see langword="true"/> as an install begins, before any relay is told to end, and
    /// <see langword="false"/> when it came to nothing. In between the background takes no new relay.
    /// </param>
    /// <param name="requestExit">
    /// Asks the background to exit once the package is handed over. It must be gone within 60 s, the
    /// longest <c>Update.exe</c> waits for it.
    /// </param>
    /// <param name="clock">Every timer and every reading of the time.</param>
    /// <param name="logger">Where the core reports.</param>
    /// <param name="budgets">The check's and the download's bounds, or <see langword="null"/> for the product's own.</param>
    public BackgroundUpdates(
        UpdateInstall install,
        UpdateSourceReading source,
        Func<UpdateFeed, IBackgroundUpdateClient> clientFor,
        IUpdateTries tries,
        IUpdateRelays relays,
        IUpdateSessions sessions,
        IInstallFolderLook folder,
        IUpdateToasts toasts,
        IUpdateCheckStamp stamp,
        Action<bool> installing,
        Func<Task> requestExit,
        TimeProvider clock,
        ILogger logger,
        UpdateBudgets? budgets = null)
    {
        ArgumentNullException.ThrowIfNull(install);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(clientFor);
        ArgumentNullException.ThrowIfNull(tries);
        ArgumentNullException.ThrowIfNull(relays);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(stamp);
        ArgumentNullException.ThrowIfNull(installing);
        ArgumentNullException.ThrowIfNull(requestExit);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        _install = install;
        _source = source;
        _clientFor = clientFor;
        _tries = tries;
        _relays = relays;
        _sessions = sessions;
        _folder = folder;
        _toasts = toasts;
        _stamp = stamp;
        _installing = installing;
        _requestExit = requestExit;
        _clock = clock;
        _logger = logger;
        _budgets = budgets ?? UpdateBudgets.Default;
        _ending = _lifetime.Token;

        _checkTimer = clock.CreateTimer(static state => ((BackgroundUpdates)state!).OnCheckDue(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _holdTimer = clock.CreateTimer(static state => ((BackgroundUpdates)state!).OnTick(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Where the update stands inside the core.</summary>
    private enum Phase
    {
        /// <summary>Nothing is held. A check may be running.</summary>
        Idle,

        /// <summary>A package is staged and something holds it, or the core is about to ask.</summary>
        Held,

        /// <summary>The relays have been asked whether they may end.</summary>
        Asking,

        /// <summary>Committed: from here the update installs and the background exits.</summary>
        Installing,
    }

    /// <summary>
    /// How often the background asks its update source at most, across crashes and restarts. Velopack
    /// keeps no time of its own, so this and <see cref="IUpdateCheckStamp"/> are the whole rate limit.
    /// It is also the longest the core waits before it looks at a held update again.
    /// </summary>
    public static TimeSpan CheckInterval { get; } = UpdateBudgets.CheckInterval;

    /// <summary>
    /// How long each relay's answer to <i>ready to end?</i> is waited for, and how long the relays are
    /// given to end. A relay answers from memory, so one that has not answered by then will not. It
    /// calls the update off, which costs a later install and never a relay ended by mistake.
    /// </summary>
    public static TimeSpan ReadyToEndBound { get; } = UpdateBudgets.ReadyToEndBound;

    /// <summary>
    /// Decides whether this build checks at all, holds a package an earlier run left staged, and arms
    /// the first check.
    /// </summary>
    /// <param name="afterAnUpdate">
    /// Whether the start Velopack makes after an apply asked for this background. A package that is
    /// still there then did not install a moment ago, whatever the record of the last try says.
    /// </param>
    /// <returns>The start, once the first check is armed.</returns>
    public async Task StartAsync(bool afterAnUpdate = false)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_started)
            {
                return;
            }

            _started = true;
        }

        if (!MayCheck(out var source))
        {
            return;
        }

        var client = _clientFor(source.Feed);

        lock (_gate)
        {
            _client = client;
        }

        BackgroundUpdateLog.Watching(_logger, client.ManifestUrl, CheckInterval.TotalMinutes);
        await ReadTheLastTryAsync().ConfigureAwait(false);
        HoldWhatIsOnDisk(client, atStart: true, afterAnUpdate);
        ArmCheck(await FirstCheckDueAsync().ConfigureAwait(false));
    }

    /// <summary>
    /// The background says something the hold depends on changed: a relay connected, disconnected,
    /// started or ended a call, or a session opened, closed or moved its countdown. Returns at once.
    /// </summary>
    public void Changed()
    {
        lock (_gate)
        {
            _silent = false;
        }

        ScheduleTick();
    }

    /// <summary>Stops every timer and abandons a check or a download in flight.</summary>
    public void Dispose()
    {
        Attempt? attempt;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            attempt = _attempt;
            _attempt = null;
        }

        _checkTimer.Dispose();
        _holdTimer.Dispose();
        attempt?.Dispose();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    /// <summary>Asks the core to look again now, on its own clock.</summary>
    private void ScheduleTick() => WakeAt(_clock.GetUtcNow());

    /// <summary>Asks the core to look again at a moment, unless it is already due to look sooner.</summary>
    /// <remarks>
    /// Armed under the lock: two threads arming one timer outside it could leave the later moment
    /// standing over the sooner one.
    /// </remarks>
    private void WakeAt(DateTimeOffset at)
    {
        lock (_gate)
        {
            if (_disposed || (_tickAt is { } pending && pending <= at))
            {
                return;
            }

            _tickAt = at;
            var due = at - _clock.GetUtcNow();
            Arm(_holdTimer, due > TimeSpan.Zero ? due : TimeSpan.Zero);
        }
    }

    /// <summary>Re-arms a timer once, quietly when the core has already stopped.</summary>
    private static void Arm(ITimer timer, TimeSpan due)
    {
        try
        {
            _ = timer.Change(due, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // The core was disposed while this was being armed: nothing is to run.
        }
    }

    /// <summary>Holds a staged package, and looks at once at whether it has to wait. That look raises the ready toast, not this.</summary>
    private void Hold(UpdateCandidate candidate)
    {
        var now = _clock.GetUtcNow();
        DateTimeOffset? notBefore;
        int tries;

        lock (_gate)
        {
            if (_disposed || _phase is Phase.Asking or Phase.Installing)
            {
                return;
            }

            _held = candidate;
            _phase = Phase.Held;
            _retry = null;
            _silent = false;
            notBefore = WaitAfterTheLastTry(now);
            tries = _lastTry?.Count ?? 0;
        }

        BackgroundUpdateLog.Held(_logger, candidate.Version);

        if (notBefore is { } until)
        {
            BackgroundUpdateLog.TriedBefore(_logger, candidate.Version, tries, until);
        }

        ScheduleTick();
    }

    /// <summary>Raises the ready toast for a version that has to wait, once per version in this run.</summary>
    private void RaiseReadyOnce(string version)
    {
        bool raise;

        lock (_gate)
        {
            raise = !_disposed && _toasted.Add(version);
        }

        if (raise)
        {
            // Not awaited: the look goes on while Windows shows it, and the raise records its own failure.
            _ = RaiseAsync(static (toasts, version) => toasts.HeldAsync(version), version, "ready");
        }
    }

    /// <summary>
    /// Holds what is staged on disk, or lets go of what was held when nothing is.
    /// </summary>
    /// <remarks>
    /// Also after a download that did not finish: Velopack 1.2.161 deletes every other package once a
    /// download ends, finished or not, so a package held before it may be gone.
    /// </remarks>
    /// <param name="client">The Velopack client.</param>
    /// <param name="atStart">Whether this is the first look of the run.</param>
    /// <param name="afterAnUpdate">
    /// Whether an apply has just run. What is staged then is the package it did not install, so the try
    /// is counted now when no record of it makes the version wait.
    /// </param>
    private void HoldWhatIsOnDisk(IBackgroundUpdateClient client, bool atStart, bool afterAnUpdate = false)
    {
        UpdateCandidate? staged;

        try
        {
            staged = client.Staged();
        }
#pragma warning disable CA1031 // A packages directory that cannot be read holds nothing the core may apply; it is a log line.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, "Reading the staged package", failure);
            staged = null;
        }

        if (staged is not null && Admit(staged))
        {
            if (atStart)
            {
                BackgroundUpdateLog.StagedAtStart(_logger, staged.Version);
            }

            if (afterAnUpdate && !WaitsAlready(staged.Version))
            {
                _ = CountATry(staged.Version);
            }

            Hold(staged);
            return;
        }

        UpdateCandidate? dropped = null;

        lock (_gate)
        {
            if (_phase is Phase.Held)
            {
                dropped = _held;
                _held = null;
                _phase = Phase.Idle;
            }
        }

        if (dropped is not null)
        {
            BackgroundUpdateLog.HeldPackageGone(_logger, dropped.Version);
        }
    }

    /// <summary>Raises one toast. A toast that fails is a log line and stops nothing.</summary>
    private async Task RaiseAsync(Func<IUpdateToasts, string, Task> raise, string version, string which)
    {
        try
        {
            await raise(_toasts, version).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A toast is information for the person: one that cannot be shown must not stop an update.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.ToastFailed(_logger, which, failure);
        }
    }

    /// <summary>The hold timer's callback: settle a question, then look again.</summary>
    private void OnTick()
    {
        try
        {
            lock (_gate)
            {
                _tickAt = null;
            }

            Settle();
            Evaluate();
        }
#pragma warning disable CA1031 // An exception out of a timer callback ends the process; a failed look is a log line, and the next change or check looks again.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.TickFailed(_logger, failure);
        }
    }

    /// <summary>Looks at what holds the update, and asks or installs when nothing does.</summary>
    /// <remarks>
    /// Only a look that finds the update held, or a relay that did not agree, raises the ready toast.
    /// During the wait after a failed try it would take the failed toast's place, and a program in the
    /// way is said on the page.
    /// </remarks>
    private void Evaluate()
    {
        lock (_gate)
        {
            if (_disposed || _phase is Phase.Idle or Phase.Installing)
            {
                return;
            }
        }

        if (!TryRead(out var sessions, out var relays))
        {
            return;
        }

        var now = _clock.GetUtcNow();
        var holding = Holding.Of(now, sessions, relays);
        var lookAgain = Timeout.InfiniteTimeSpan;
        var calledOff = false;
        string? waiting = null;
        UpdateCandidate? unasked = null;
        IBackgroundUpdateClient? client = null;
        Attempt? asking = null;
        string? toLookFor = null;

        lock (_gate)
        {
            // The answer of a look is good for the tick it asked for, and no other.
            var clear = _clear;
            _clear = false;

            if (_phase is Phase.Asking)
            {
                calledOff = CallOffForNewcomers(holding, relays);
            }
            else if (_phase is Phase.Held && _held is not null && _downloading is null)
            {
                if (WaitAfterTheLastTry(now) is { } notBefore)
                {
                    lookAgain = notBefore - now;
                }
                else if (holding.Any)
                {
                    lookAgain = holding.Deadline is { } deadline ? deadline - now : CheckInterval;
                    waiting = _held.Version;
                }
                else if (ObstacleAt(now) is { } obstacle)
                {
                    lookAgain = obstacle.LooksAgainAt - now;
                }
                else if (_retry is { } retry && retry.Wait - _clock.GetElapsedTime(retry.Since) is var left && left > TimeSpan.Zero)
                {
                    lookAgain = left;
                    waiting = _held.Version;
                }
                else if (_silent)
                {
                    // A relay did not answer: the next change the background reports, or the next check, asks again.
                    // Asking again at once would keep every other relay holding its client's messages for nothing.
                    waiting = _held.Version;
                }
                else if (!clear)
                {
                    // One look at a time: the one under way brings the next tick itself.
                    toLookFor = _looking ? null : _held.Version;
                    _looking = true;
                }
                else if (relays.Count is 0)
                {
                    unasked = _held;
                    client = _client;
                }
                else
                {
                    asking = new Attempt(_held, relays);
                    _attempt = asking;
                    _phase = Phase.Asking;
                }
            }
        }

        if (calledOff)
        {
            ScheduleTick();
            return;
        }

        if (lookAgain != Timeout.InfiniteTimeSpan)
        {
            WakeAt(now + (lookAgain < CheckInterval ? lookAgain : CheckInterval));
        }

        if (waiting is not null)
        {
            RaiseReadyOnce(waiting);
        }

        if (toLookFor is not null)
        {
            _ = LookThenGoOnAsync(toLookFor);
        }

        if (unasked is not null && client is not null && TakesTheInstall(unasked))
        {
            Arm(_checkTimer, Timeout.InfiniteTimeSpan);
            BackgroundUpdateLog.InstallingUnasked(_logger, unasked.Version);
            _ = InstallAsync(unasked, client, InstallRoute.Unasked);
        }

        if (asking is not null)
        {
            Ask(asking, relays);
        }
    }

    /// <summary>Reads both seams. When one cannot be read, nothing is asked and nothing installs.</summary>
    private bool TryRead(out IReadOnlyList<ListedSession> sessions, out IReadOnlyList<RelayState> relays)
    {
        try
        {
            sessions = _sessions.Countdowns();
            relays = _relays.Connected();
            return true;
        }
#pragma warning disable CA1031 // What cannot be read cannot be shown to hold nothing, so the update stays held; a log line says why.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, "Reading the sessions and the relays", failure);
            sessions = [];
            relays = [];
            return false;
        }
    }

    /// <summary>What holds the update at one moment.</summary>
    /// <param name="Sessions">How many sessions hold it.</param>
    /// <param name="Relays">How many relays hold it.</param>
    /// <param name="Deadline">The earliest countdown among them, or <see langword="null"/> when none of them has one.</param>
    private readonly record struct Holding(int Sessions, int Relays, DateTimeOffset? Deadline)
    {
        /// <summary>Whether anything holds it.</summary>
        public bool Any => Sessions + Relays > 0;

        /// <summary>One clause for the log.</summary>
        public string Summary => string.Create(CultureInfo.InvariantCulture, $"{Sessions} session(s) and {Relays} relay(s)");

        /// <summary>Reads the holders out of every listed session and every connected relay.</summary>
        public static Holding Of(DateTimeOffset now, IReadOnlyList<ListedSession> sessions, IReadOnlyList<RelayState> relays)
        {
            var bySessions = 0;
            var byRelays = 0;
            DateTimeOffset? earliest = null;

            foreach (var session in sessions)
            {
                if (session.ClosesAt is not { } closes)
                {
                    bySessions++;
                }
                else if (closes > now)
                {
                    bySessions++;
                    earliest = earliest is { } known && known <= closes ? known : closes;
                }
            }

            foreach (var relay in relays)
            {
                if (relay.IdleAt > now)
                {
                    byRelays++;
                    earliest = earliest is { } known && known <= relay.IdleAt ? known : relay.IdleAt;
                }
                else if (relay.CallInFlight)
                {
                    byRelays++;
                }
            }

            return new Holding(bySessions, byRelays, earliest);
        }
    }
}
