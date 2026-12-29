// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using BrowserAI.Hosting;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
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
internal sealed class BackgroundUpdates : IUpdateHolds, IDisposable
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

    /// <summary>The last try to install an update, of this run or of one before it, as far as it is known.</summary>
    private UpdateTry? _lastTry;

    /// <summary>When a hand-over of this run last threw, and what it said, for the page.</summary>
    private (DateTimeOffset At, string Why)? _handOverFailure;

    private IBackgroundUpdateClient? _client;
    private Phase _phase;
    private UpdateCandidate? _held;
    private string? _downloading;
    private Attempt? _attempt;
    private DateTimeOffset? _tickAt;
    private bool _silent;

    /// <summary>
    /// How long nobody is asked again after a relay said no, measured from its answer. It is no moment, because
    /// the PC's clock can be set back meanwhile.
    /// </summary>
    private (long Since, TimeSpan Wait)? _retry;

    /// <summary>Whether a look for a program in the way is under way that the next tick waits for.</summary>
    private bool _looking;

    /// <summary>Whether that look found nobody. Good for the one tick that follows it.</summary>
    private bool _clear;

    /// <summary>What the last look found in the way, or an unfinished look, and when that was.</summary>
    private (InstallFolderReading Reading, DateTimeOffset At)? _inTheWay;

    /// <summary>How many looks in a row did not get to their end.</summary>
    private int _unfinishedLooks;

    private bool _passRunning;
    private bool _started;
    private bool _disposed;

    /// <summary>When the last check began, as this run recorded it or found it recorded.</summary>
    private DateTimeOffset? _lastCheck;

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

    /// <summary>Which way an install began.</summary>
    private enum InstallRoute
    {
        /// <summary>Every relay said yes.</summary>
        Agreed,

        /// <summary>Nothing held it and no relay was connected to ask.</summary>
        Unasked,

        /// <summary>The person chose <i>Install now</i>.</summary>
        Person,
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

    /// <summary>
    /// A relay that said yes heard from its client before every relay had agreed: the update is called
    /// off for everyone. After the commit this is ignored, and the relay answers that message with the
    /// update sentence itself.
    /// </summary>
    /// <param name="relay">The relay's <see cref="RelayState.Id"/>.</param>
    public void RelayWithdrew(string relay)
    {
        ArgumentNullException.ThrowIfNull(relay);

        bool settle;

        lock (_gate)
        {
            settle = _phase is Phase.Asking
                && _attempt is { CalledOff: null } attempt
                && attempt.Asked.Contains(relay);

            if (settle)
            {
                _attempt!.CalledOff = $"relay {relay} withdrew its yes, because its client sent a message before every relay had agreed";
            }
        }

        if (settle)
        {
            ScheduleTick();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// The page and the toast draw this one, so it reads the conversations' names from the clients' own
    /// files. The core's passes and the toast's countdown read no file. Every connected relay is
    /// listed, holding or not, with what its client needs once the update ends it.
    /// </remarks>
    public async Task<UpdateHoldSnapshot> ReadAsync() => Snapshot(await _relays.ConnectedWithNamesAsync().ConfigureAwait(false));

    /// <inheritdoc />
    /// <remarks>From memory. The order of the reasons is <see cref="MayCheck"/>'s.</remarks>
    public UpdateWatch Watch()
    {
        var source = _source.Source;
        var (kind, location) = source switch
        {
            null => (UpdateSourceKind.None, (string?)null),
            { IsNamed: false } => (UpdateSourceKind.GitHubReleases, null),
            { IsFolder: true } => (UpdateSourceKind.Folder, source.Feed.BaseUrl),
            _ => (UpdateSourceKind.Url, source.Feed.BaseUrl),
        };
        var checks = !_install.IsInstalled ? UpdateChecks.NotInstalled
            : source is null ? UpdateChecks.SourceRefused
            : BuildVersion.HasPreReleaseSuffix(_install.Version) && !source.IsFolder ? UpdateChecks.PreReleaseUrl
            : UpdateChecks.Checking;

        DateTimeOffset? last;

        lock (_gate)
        {
            last = _lastCheck;
        }

        return new UpdateWatch(checks, kind, location, source is null ? _source.Refusal : null, checks is UpdateChecks.Checking ? last : null);
    }

    /// <inheritdoc />
    public UpdateHoldSnapshot ReadCountdown() => Snapshot(_relays.Connected());

    /// <summary>What holds the update now, with the relays as they were read, named or not.</summary>
    private UpdateHoldSnapshot Snapshot(IReadOnlyList<RelayState> connected)
    {
        var now = _clock.GetUtcNow();
        Phase phase;
        string? version;
        DateTimeOffset? notBefore;
        UpdateObstacle? inTheWay;
        FailedUpdateTry? failed;

        lock (_gate)
        {
            phase = _phase;
            notBefore = phase is Phase.Installing ? null : WaitAfterTheLastTry(now);
            inTheWay = phase is Phase.Installing ? null : ObstacleAt(now);
            failed = LastFailure(now);
            version = _held?.Version;
        }

        if (version is null || phase is Phase.Idle)
        {
            return UpdateHoldSnapshot.Nothing(now) with { LastFailure = failed };
        }

        var hidden = new List<HoldingSession>();
        var visible = new List<HoldingSession>();
        var withNoBrowser = new List<HoldingSession>();

        foreach (var session in _sessions.Countdowns())
        {
            // With no browser up nothing closes once the countdown has run out, and the session holds nothing
            // from then on (Holding.Of), so it is not listed.
            if (session.BrowserIsOpen || session.ClosesAt is not { } closes || closes > now)
            {
                (!session.BrowserIsOpen ? withNoBrowser : session.Visible ? visible : hidden).Add(new HoldingSession(session.Directory, session.Purpose, session.ClosesAt));
            }
        }

        var relays = new List<HoldingRelay>();

        foreach (var relay in connected)
        {
            relays.Add(new HoldingRelay(ClientOf(relay), relay.ProjectFolder, relay.IdleAt, relay.CallInFlight, relay.Reconnect is RelayReconnect.Unknown ? ReconnectOf(relay.ClientName) : relay.Reconnect, relay.Conversation, relay.Label, relay.Window)
            {
                Id = relay.Id,
                ClientName = relay.ClientName,
                ClientVersion = relay.ClientVersion,
            });
        }

        return new UpdateHoldSnapshot(
            now,
            phase is Phase.Installing ? UpdateHoldState.Installing : UpdateHoldState.Held,
            version,
            hidden,
            visible,
            relays)
        {
            SessionsWithNoBrowser = withNoBrowser,
            NotBefore = notBefore,
            InTheWay = inTheWay,
            LastFailure = failed,
        };
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// With another program in the way nothing ends, and the answer names the program and what it has
    /// open. The same goes for a session in the program folder, and for a look that did not get to its
    /// end.
    /// </para>
    /// <para>
    /// Every relay ends first and then every session closes, so that no client can open a session while
    /// the others close.
    /// </para>
    /// <para>
    /// Once begun it runs to the end, and <paramref name="cancellationToken"/> ends only the caller's
    /// wait: an install stopped half way would leave the relays ended and the update not installed.
    /// </para>
    /// </remarks>
    public async Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);

        UpdateCandidate? candidate = null;
        IBackgroundUpdateClient? client = null;
        Attempt? superseded = null;
        string? refusal;

        lock (_gate)
        {
            refusal = WhyNotNow(version);
        }

        if (refusal is null && await LookForAProgramInTheWayAsync(version).WaitAsync(cancellationToken).ConfigureAwait(false) is { } blocking)
        {
            refusal = WhyInTheWay(blocking, version);
        }

        lock (_gate)
        {
            // Asked again, because anything may have changed while the look was made.
            refusal ??= WhyNotNow(version);

            if (refusal is null)
            {
                candidate = _held;
                client = _client;
                superseded = _attempt;
                _attempt = null;
                _phase = Phase.Installing;
            }
        }

        if (refusal is not null || candidate is null || client is null)
        {
            refusal ??= "No update is downloaded and waiting, so there is nothing to install.";
            BackgroundUpdateLog.InstallNowRefused(_logger, version, refusal);
            return refusal;
        }

        superseded?.Dispose();
        Arm(_checkTimer, Timeout.InfiniteTimeSpan);
        BackgroundUpdateLog.InstallingNow(_logger, candidate.Version);

        return await InstallAsync(candidate, client, InstallRoute.Person).WaitAsync(cancellationToken).ConfigureAwait(false);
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

    /// <summary>What the page shows for a relay's client, in the wording every page uses.</summary>
    internal static string ClientOf(RelayState relay) => ClientNames.Of(relay.ClientName, relay.ClientVersion);

    /// <summary>What a client needs once an update has ended its relay, as far as its name tells.</summary>
    internal static RelayReconnect ReconnectOf(string? clientName) =>
        KnownClients.Matches(clientName, KnownClients.Codex) ? RelayReconnect.NewConversation : RelayReconnect.Unknown;

    /// <summary>
    /// Whether this build checks at all, said once in the log when it does not: not installed, an
    /// update source that was refused, or a pre-release build whose source is a URL and no folder.
    /// </summary>
    private bool MayCheck([NotNullWhen(true)] out UpdateSource? source)
    {
        source = _source.Source;

        if (!_install.IsInstalled)
        {
            BackgroundUpdateLog.NotInstalled(_logger);
            return false;
        }

        if (source is null)
        {
            BackgroundUpdateLog.SourceRefused(_logger, _source.Refusal ?? "the background was given no reading of its arguments");
            return false;
        }

        if (BuildVersion.HasPreReleaseSuffix(_install.Version) && !source.IsFolder)
        {
            BackgroundUpdateLog.PreReleaseNeverChecksAUrl(_logger, _install.Version, source.Feed.ManifestUrl);
            return false;
        }

        return true;
    }

    /// <summary>When the first check of this run is due, said in the log with the reason.</summary>
    private async Task<DateTimeOffset> FirstCheckDueAsync()
    {
        var reading = await _stamp.ReadAsync().ConfigureAwait(false);
        var now = _clock.GetUtcNow();

        if (reading.Unreadable is { } why)
        {
            BackgroundUpdateLog.FirstCheckUnreadable(_logger, _stamp.Where, why);
            return now;
        }

        if (reading.At is not { } last)
        {
            BackgroundUpdateLog.FirstCheckNoRecord(_logger, _stamp.Where);
            return now;
        }

        if (last > now)
        {
            BackgroundUpdateLog.FirstCheckRecordAhead(_logger, _stamp.Where, last);
            return now;
        }

        // An earlier run's check is the last check until this run makes one.
        lock (_gate)
        {
            _lastCheck ??= last;
        }

        var due = last + CheckInterval;

        if (due <= now)
        {
            BackgroundUpdateLog.FirstCheckRecordOld(_logger, last, CheckInterval.TotalMinutes);
            return now;
        }

        BackgroundUpdateLog.FirstCheckLater(_logger, last, due);
        return due;
    }

    /// <summary>Arms the check timer for a moment, or not at all once the update installs.</summary>
    private void ArmCheck(DateTimeOffset due)
    {
        lock (_gate)
        {
            if (_disposed || _phase is Phase.Installing)
            {
                return;
            }

            // Never longer than the interval, because the clock may have been set back since the moment was
            // worked out.
            var wait = due - _clock.GetUtcNow();
            Arm(_checkTimer, wait <= TimeSpan.Zero ? TimeSpan.Zero : wait < CheckInterval ? wait : CheckInterval);
        }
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

    /// <summary>The check timer's callback.</summary>
    private void OnCheckDue() => _ = RunPassAsync();

    /// <summary>One check, and the download it may lead to. Never two at once, and none once the update installs. Never faults.</summary>
    private async Task RunPassAsync()
    {
        IBackgroundUpdateClient? client;

        lock (_gate)
        {
            if (_disposed || _passRunning || _phase is Phase.Installing || _client is null)
            {
                return;
            }

            _passRunning = true;
            client = _client;
        }

        var started = _clock.GetUtcNow();

        try
        {
            await RecordCheckAsync(started).ConfigureAwait(false);
            await PassAsync(client).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_ending.IsCancellationRequested)
        {
            // The background is going down, and the pass was abandoned on purpose.
        }
#pragma warning disable CA1031 // The pass is a callback of the core's clock: a failure is a log line and the next check, never a crash of the background.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.PassFailed(_logger, CheckInterval.TotalMinutes, failure);
        }
        finally
        {
            lock (_gate)
            {
                _passRunning = false;
                _downloading = null;
                _silent = false;
            }

            ArmCheck(started + CheckInterval);
            ScheduleTick();
        }
    }

    /// <summary>
    /// Records that a check starts now, before it asks anything, so that a check the process dies in
    /// counts too and a restart does not check again at once. A record that cannot be written is a
    /// warning.
    /// </summary>
    private async Task RecordCheckAsync(DateTimeOffset at)
    {
        // Kept for the page whether or not the record below can be written.
        lock (_gate)
        {
            _lastCheck = at;
        }

        try
        {
            await _stamp.WriteAsync(at).ConfigureAwait(false);
        }
        catch (IOException failure)
        {
            BackgroundUpdateLog.StampUnwritable(_logger, _stamp.Where, CheckInterval.TotalMinutes, failure.Message);
        }
        catch (UnauthorizedAccessException failure)
        {
            BackgroundUpdateLog.StampUnwritable(_logger, _stamp.Where, CheckInterval.TotalMinutes, failure.Message);
        }
    }

    /// <summary>Asks the source, and downloads what it offers when the core may hold it.</summary>
    private async Task PassAsync(IBackgroundUpdateClient client)
    {
        BackgroundUpdateLog.Checking(_logger, client.ManifestUrl);

        UpdateCandidate? candidate;

        try
        {
            // Bounded by waiting and not by the token: Velopack's own check takes none. An abandoned check
            // writes nothing but the staging id.
            candidate = await client.CheckAsync(_ending).WaitAsync(_budgets.Check, _clock, _ending).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            BackgroundUpdateLog.CheckTimedOut(_logger, _budgets.Check.TotalMinutes);
            return;
        }

        if (candidate is null)
        {
            BackgroundUpdateLog.NothingAvailable(_logger, client.ManifestUrl);
            return;
        }

        BackgroundUpdateLog.Found(_logger, candidate.Version, candidate.PackId ?? "none", candidate.DeltaCount, candidate.FullPackageSize);

        if (!Admit(candidate))
        {
            return;
        }

        bool busy;

        lock (_gate)
        {
            if (_held is { } held && string.Equals(held.Version, candidate.Version, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            busy = _phase is Phase.Asking or Phase.Installing;

            if (!busy)
            {
                _downloading = candidate.Version;
            }
        }

        if (busy)
        {
            BackgroundUpdateLog.FoundWhileBusy(_logger, candidate.Version);
            return;
        }

        var downloaded = false;

        try
        {
            downloaded = await DownloadAsync(client, candidate).ConfigureAwait(false);
        }
        finally
        {
            // Still marked as downloading until what is on disk is held, because the package held before may be
            // gone from it: the end of the pass takes the mark away.
            if (downloaded)
            {
                // The install is changed already: Velopack 1.2.161 rewrites Update.exe at the end of a download
                // and deletes every other package, the installed version's own included.
                BackgroundUpdateLog.Staged(_logger, candidate.Version);
                Hold(candidate);
            }
            else
            {
                HoldWhatIsOnDisk(client, atStart: false);
            }
        }
    }

    /// <summary>Downloads a candidate within the absolute and the stall bound. Answers whether the package is on disk.</summary>
    private async Task<bool> DownloadAsync(IBackgroundUpdateClient client, UpdateCandidate candidate)
    {
        using var deadlines = new DownloadDeadlines(_clock, _budgets.Absolute, _budgets.Stall, _ending);
        var reported = -1;

        void onProgress(int percent)
        {
            // Without this reset the stall bound is a second absolute one.
            deadlines.Progressed();

            var decile = percent / 10;

            if (decile > reported)
            {
                reported = decile;
                BackgroundUpdateLog.DownloadProgress(_logger, candidate.Version, percent);
            }
        }

        try
        {
            await client.DownloadAsync(candidate, onProgress, deadlines.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (deadlines.Expired is { } why && !_ending.IsCancellationRequested)
        {
            BackgroundUpdateLog.DownloadAbandoned(_logger, candidate.Version, why);
            return false;
        }
    }

    /// <summary>Whether a candidate may be downloaded, held or applied: only the installed pack. A refusal is a log line.</summary>
    private bool Admit(UpdateCandidate candidate)
    {
        if (candidate.PackId is null
            || _install.PackId is null
            || !string.Equals(candidate.PackId, _install.PackId, StringComparison.OrdinalIgnoreCase))
        {
            BackgroundUpdateLog.ForeignPackage(_logger, candidate.Version, candidate.PackId ?? "none", _install.PackId ?? "none");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Until when the held version is not installed unasked, because its last try installed nothing, or
    /// <see langword="null"/>. Under <see cref="_gate"/>.
    /// </summary>
    private DateTimeOffset? WaitAfterTheLastTry(DateTimeOffset now) =>
        _held is { } held && _lastTry is { } last && last.IsOf(held.Version) ? last.WaitsUntil(now) : null;

    /// <summary>
    /// The last try of the held version, or, with nothing held, the last hand-over of this run that
    /// failed: what the page says of it. Under <see cref="_gate"/>.
    /// </summary>
    /// <remarks>
    /// That a try is still recorded says that it failed: the start after one that installed removes the
    /// record. A try later than now is a clock that was set back, and says nothing.
    /// </remarks>
    private FailedUpdateTry? LastFailure(DateTimeOffset now)
    {
        if (_phase is Phase.Installing || _lastTry is not { } last || last.At > now)
        {
            return null;
        }

        var why = _handOverFailure is { } failure && failure.At == last.At ? failure.Why : null;

        return (_held is { } held ? last.IsOf(held.Version) : why is not null)
            ? new FailedUpdateTry(last.Version, last.At, why, UpdateToasts.VelopackLogFor(_install.PackId!))
            : null;
    }

    /// <summary>
    /// Reads the last try an earlier run recorded, and removes the record when it is about the version
    /// that runs now: that one installed.
    /// </summary>
    /// <remarks>
    /// A record that cannot be read makes nothing wait, so it can never keep an update away for good. It
    /// costs one try too soon.
    /// </remarks>
    private async Task ReadTheLastTryAsync()
    {
        var reading = await _tries.ReadAsync().ConfigureAwait(false);

        if (reading.Unreadable is { } why)
        {
            BackgroundUpdateLog.LastTryUnreadable(_logger, _tries.Where, why);
            return;
        }

        if (reading.Last is not { } last)
        {
            return;
        }

        if (AfterUpdate.Judge(last.Version, _install.Version) is not AfterUpdateOutcome.Installed)
        {
            lock (_gate)
            {
                _lastTry = last;
            }

            return;
        }

        try
        {
            await _tries.ForgetAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A record that stays is about the version that runs now, which nothing holds; it is a log line.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.LastTryNotRemoved(_logger, _tries.Where, failure.Message);
        }
    }

    /// <summary>Counts a try of a version now, in memory.</summary>
    private UpdateTry CountATry(string version)
    {
        var now = _clock.GetUtcNow();

        lock (_gate)
        {
            _lastTry = UpdateTry.After(_lastTry, version, now);
            return _lastTry;
        }
    }

    /// <summary>
    /// Records a try before the package is handed over, because the hand-over ends this process. A
    /// record that cannot be written stops nothing.
    /// </summary>
    private async Task RecordATryAsync(string version)
    {
        var made = CountATry(version);

        try
        {
            await _tries.WriteAsync(made).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The relays have ended by now, so whatever keeps the record from being written must not keep the update from its hand-over.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.LastTryUnwritable(_logger, _tries.Where, failure.Message);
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
    /// Hands the toasts what each connected relay's client needs once the update ends it, for the
    /// installed toast the start after the update raises. Relays that cannot be read cost that toast
    /// its line.
    /// </summary>
    private async Task KeepWhatTheRelaysNeedAsync(string version)
    {
        IReadOnlyList<RelayReconnect> needs;

        try
        {
            needs = [.. _relays.Connected().Select(relay => relay.Reconnect is RelayReconnect.Unknown ? ReconnectOf(relay.ClientName) : relay.Reconnect)];
        }
#pragma warning disable CA1031 // Relays that cannot be read cost the installed toast its line, never the update.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, "Reading what the relays need for the installed toast", failure);
            needs = [];
        }

        await RaiseAsync((toasts, installing) => toasts.EndingAsync(installing, needs), version, "installed").ConfigureAwait(false);
    }

    /// <summary>Raises the installing toast for an update whose ready toast this run raised, and nothing for one that installs at once.</summary>
    private async Task RaiseInstallingIfItWaitedAsync(string version)
    {
        bool waited;

        lock (_gate)
        {
            waited = _toasted.Contains(version);
        }

        if (waited)
        {
            await RaiseAsync(static (toasts, version) => toasts.InstallingAsync(version), version, "installing").ConfigureAwait(false);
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

    /// <summary>Whether the last try that is known makes a version wait now.</summary>
    private bool WaitsAlready(string version)
    {
        var now = _clock.GetUtcNow();

        lock (_gate)
        {
            return _lastTry is { } last && last.IsOf(version) && last.WaitsUntil(now) is not null;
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

    /// <summary>Acts on a question that has been answered or called off.</summary>
    private void Settle()
    {
        var (attempt, agreed) = TakeSettled();

        if (attempt is null)
        {
            return;
        }

        if (agreed)
        {
            Commit(attempt);
        }
        else
        {
            CallOff(attempt);
        }
    }

    /// <summary>
    /// Takes the question once it is over, for <see cref="Settle"/> to act on outside the lock. No
    /// question comes back while none is over or the asking is still being sent.
    /// </summary>
    private (Attempt? Attempt, bool Agreed) TakeSettled()
    {
        lock (_gate)
        {
            if (_attempt is not { Settled: false, Dispatched: true } attempt)
            {
                return (null, false);
            }

            if (attempt.CalledOff is not null)
            {
                attempt.Settled = true;
                EndAttempt(attempt);
                return (attempt, false);
            }

            if (attempt.AllYes)
            {
                attempt.Settled = true;
                return (attempt, true);
            }

            return (null, false);
        }
    }

    /// <summary>Returns from a question to holding. Under <see cref="_gate"/>.</summary>
    private void EndAttempt(Attempt attempt)
    {
        _attempt = null;
        _phase = Phase.Held;
        _retry = attempt.Retry;
        _silent = attempt.Silent;
    }

    /// <summary>Tells every relay the update is off. Nothing ends.</summary>
    private void CallOff(Attempt attempt)
    {
        BackgroundUpdateLog.CalledOff(_logger, attempt.Version, attempt.CalledOff ?? "it was called off");

        try
        {
            _relays.CallOff(attempt.Version);
        }
#pragma warning disable CA1031 // A relay seam that fails to call off is a log line; the update stays held and nothing ends.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, "Calling the update off", failure);
        }

        // After the call off, so that the relays hear that it is over even if ending the asks still waiting
        // fails.
        attempt.Dispose();
    }

    /// <summary>Every relay said yes: one last look at what holds, then the commit, after which nothing calls the update off.</summary>
    private void Commit(Attempt attempt)
    {
        var began = WhatBeganToHold(attempt)
            ?? (_relays.TryCloseToNewcomers(attempt.Asked) ? null : "an app connected while the question was out");
        IBackgroundUpdateClient? client = null;
        var installs = false;
        var takenOver = false;

        lock (_gate)
        {
            if (!ReferenceEquals(_attempt, attempt))
            {
                // The person's install-now took the question over, and closes to new relays itself.
                takenOver = true;
                installs = _phase is Phase.Installing;
            }
            else if ((attempt.CalledOff ??= began) is null)
            {
                _attempt = null;
                _phase = Phase.Installing;
                client = _client;
                installs = true;
            }
            else
            {
                EndAttempt(attempt);
            }
        }

        if (!installs)
        {
            _relays.OpenToNewcomers();
        }

        if (takenOver)
        {
            return;
        }

        if (!installs || client is null)
        {
            CallOff(attempt);
            return;
        }

        Arm(_checkTimer, Timeout.InfiniteTimeSpan);
        BackgroundUpdateLog.InstallingAgreed(_logger, attempt.Version);
        _ = InstallAsync(attempt.Candidate, client, InstallRoute.Agreed);
        attempt.Dispose();
    }

    /// <summary>What began to hold while the question was out, as one clause for the log, or <see langword="null"/>.</summary>
    private string? WhatBeganToHold(Attempt attempt)
    {
        if (!TryRead(out var sessions, out var relays))
        {
            return "the sessions or the relays could not be read";
        }

        foreach (var relay in relays)
        {
            if (!attempt.Asked.Contains(relay.Id))
            {
                return $"relay {relay.Id} connected while the question was out";
            }
        }

        var holding = Holding.Of(_clock.GetUtcNow(), sessions, relays);

        return holding.Any ? $"{holding.Summary} began to hold while the question was out" : null;
    }

    /// <summary>
    /// The program in the way, for as long as BrowserAI does not look for it again. Under
    /// <see cref="_gate"/>. A moment before the look is a clock that was set back, and keeps nothing
    /// waiting.
    /// </summary>
    private UpdateObstacle? ObstacleAt(DateTimeOffset now) =>
        _inTheWay is { } found && found.At <= now && now - found.At < UpdateBudgets.InstallFolderLookAgain
            ? new UpdateObstacle(found.Reading.Program, found.At + UpdateBudgets.InstallFolderLookAgain, found.Reading.Session)
            : null;

    /// <summary>What the person who chose <i>Install now</i> is told about what is in the way.</summary>
    private static string WhyInTheWay(UpdateObstacle obstacle, string version)
    {
        var again = $"BrowserAI looks again by itself after {UpdateBudgets.InstallFolderLookAgain.TotalMinutes:0} minutes, once nothing uses it.";

        return obstacle switch
        {
            { By: { } by } => $"{by.Program} has {by.Held} open, so BrowserAI {version} cannot be installed now. Nothing was closed. Close it there and install again, or leave it: {again}",
            { Session: { } session } => $"The session in {session} is inside BrowserAI's own program folder, and installing BrowserAI {version} would delete it. So nothing was installed, and nothing was closed. Move that folder to another place or have an agent destroy the session, and install again.",
            _ => $"BrowserAI could not find out whether another program is in the way, so BrowserAI {version} was not installed. Nothing was closed. Try again, or leave it: {again}",
        };
    }

    /// <summary>Looks for a program in the way, for the tick that follows this look and nothing else. Never faults.</summary>
    private async Task LookThenGoOnAsync(string version)
    {
        try
        {
            var found = await LookForAProgramInTheWayAsync(version).ConfigureAwait(false);

            lock (_gate)
            {
                _clear = found is null;
            }
        }
        catch (OperationCanceledException) when (_ending.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            lock (_gate)
            {
                _looking = false;
            }
        }

        ScheduleTick();
    }

    /// <summary>
    /// Asks once whether another program would keep the update from installing, and keeps the answer for
    /// the page. A question that is out to the relays is called off for it.
    /// </summary>
    /// <remarks>
    /// A look that did not get to its end is no clear folder, so the update waits for the next look too.
    /// After <see cref="UpdateBudgets.UnfinishedLooks"/> in a row it goes on: the try itself then meets
    /// what was not seen.
    /// </remarks>
    private async Task<UpdateObstacle?> LookForAProgramInTheWayAsync(string version)
    {
        var began = _clock.GetUtcNow();
        var reading = InstallFolderReading.Unfinished;

        using (var abandoned = CancellationTokenSource.CreateLinkedTokenSource(_ending))
        {
            try
            {
                reading = await _folder.LookAsync(abandoned.Token).WaitAsync(UpdateBudgets.InstallFolderLookBound, _clock, _ending).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                await abandoned.CancelAsync().ConfigureAwait(false);
                BackgroundUpdateLog.InstallFolderLookTooLong(_logger, UpdateBudgets.InstallFolderLookBound.TotalSeconds);
            }
#pragma warning disable CA1031 // A look that fails is one that did not get to its end, and a log line.
            catch (Exception failure) when (failure is not OperationCanceledException || !_ending.IsCancellationRequested)
#pragma warning restore CA1031
            {
                BackgroundUpdateLog.SeamFailed(_logger, "Looking for a program that has a file of BrowserAI's open", failure);
            }
        }

        var now = _clock.GetUtcNow();
        var found = reading.Program is not null || reading.Session is not null;
        int unfinished;
        UpdateObstacle? obstacle;

        lock (_gate)
        {
            _unfinishedLooks = reading.Finished || found ? 0 : _unfinishedLooks + 1;
            unfinished = _unfinishedLooks;

            if (found || unfinished is > 0 and < UpdateBudgets.UnfinishedLooks)
            {
                _inTheWay = (reading, now);

                if (_phase is Phase.Asking && _attempt is { CalledOff: null } attempt)
                {
                    attempt.CalledOff = "something is in the way of the update in BrowserAI's own folder";
                }
            }
            else if (_inTheWay is { } earlier && earlier.At <= began)
            {
                // What a look found that began after this one stands.
                _inTheWay = null;
            }

            obstacle = ObstacleAt(now);
        }

        if (obstacle is null)
        {
            if (unfinished > 0)
            {
                BackgroundUpdateLog.InstallFolderLookGivenUp(_logger, unfinished, version);
            }

            return null;
        }

        switch (obstacle)
        {
            case { By: { } by }:
                BackgroundUpdateLog.ProgramInTheWay(_logger, version, by.Program, by.Held, obstacle.LooksAgainAt);
                break;

            case { Session: { } session }:
                BackgroundUpdateLog.SessionInTheProgramFolder(_logger, version, session, obstacle.LooksAgainAt);
                break;

            default:
                BackgroundUpdateLog.InstallFolderLookUnfinished(_logger, version, obstacle.LooksAgainAt);
                break;
        }

        ScheduleTick();
        return obstacle;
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

    /// <summary>
    /// Begins an install that asks nobody, unless an app connected or is connecting since the relays were
    /// read. Its relay's arrival brings the next look.
    /// </summary>
    private bool TakesTheInstall(UpdateCandidate candidate)
    {
        if (!_relays.TryCloseToNewcomers([]))
        {
            BackgroundUpdateLog.AnAppConnects(_logger, candidate.Version);
            return false;
        }

        bool begins;
        bool installing;

        lock (_gate)
        {
            begins = !_disposed && _phase is Phase.Held && ReferenceEquals(_held, candidate);

            if (begins)
            {
                _phase = Phase.Installing;
            }

            installing = _phase is Phase.Installing;
        }

        if (!installing)
        {
            _relays.OpenToNewcomers();
        }

        return begins;
    }

    /// <summary>While the question is out, a holder or a relay that was not asked calls it off. Answers whether this call did. Under <see cref="_gate"/>.</summary>
    private bool CallOffForNewcomers(Holding holding, IReadOnlyList<RelayState> relays)
    {
        if (_attempt is not { CalledOff: null } attempt)
        {
            return false;
        }

        if (holding.Any)
        {
            attempt.CalledOff = $"{holding.Summary} began to hold while the question was out";
            return true;
        }

        foreach (var relay in relays)
        {
            if (!attempt.Asked.Contains(relay.Id))
            {
                attempt.CalledOff = $"relay {relay.Id} connected while the question was out";
                return true;
            }
        }

        return false;
    }

    /// <summary>Asks every relay at once, under one deadline.</summary>
    private void Ask(Attempt attempt, IReadOnlyList<RelayState> relays)
    {
        BackgroundUpdateLog.Asking(_logger, attempt.Version, relays.Count);
        attempt.StartDeadline(_clock, state => OnAskDeadline((Attempt)state!), ReadyToEndBound);

        foreach (var relay in relays)
        {
            _ = AskOneAsync(attempt, relay.Id);
        }

        // Only now may the question settle. A call off sent from here reaches each relay after its question,
        // so none is left holding its client's messages for a question that was already over.
        lock (_gate)
        {
            attempt.Dispatched = true;
        }

        ScheduleTick();
    }

    /// <summary>Asks one relay and records its answer. Never faults.</summary>
    private async Task AskOneAsync(Attempt attempt, string relay)
    {
        RelayReadiness? answer;

        try
        {
            answer = await _relays.AskReadyToEndAsync(relay, attempt.Version, attempt.Token).WaitAsync(attempt.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (attempt.Token.IsCancellationRequested)
        {
            return;
        }
#pragma warning disable CA1031 // A relay that fails to answer has not answered: the update is called off for it, as for silence.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, "Asking a relay whether it may end", failure);
            answer = null;
        }

        Answered(attempt, relay, answer);
    }

    /// <summary>Records one relay's answer. <see langword="null"/> is an ask that failed.</summary>
    private void Answered(Attempt attempt, string relay, RelayReadiness? answer)
    {
        var now = _clock.GetUtcNow();
        bool settle;

        lock (_gate)
        {
            if (!ReferenceEquals(_attempt, attempt) || attempt.CalledOff is not null || attempt.AllYes)
            {
                return;
            }

            if (answer is null)
            {
                attempt.CalledOff = $"asking relay {relay} failed";
                attempt.Silent = true;
            }
            else if (!answer.Ready || answer.CallInFlight || answer.IdleAt > now)
            {
                // A yes that contradicts itself, a call in flight or a countdown still running, is read as the no
                // it describes.
                attempt.CalledOff = $"relay {relay} said no";
                attempt.Retry = answer.IdleAt > now ? (_clock.GetTimestamp(), answer.IdleAt - now) : null;
            }
            else
            {
                _ = attempt.Yes.Add(relay);
                attempt.AllYes = attempt.Yes.Count == attempt.Asked.Count;
            }

            settle = attempt.CalledOff is not null || attempt.AllYes;
        }

        if (settle)
        {
            ScheduleTick();
        }
    }

    /// <summary>The question's deadline: whoever has not answered by now has not answered.</summary>
    private void OnAskDeadline(Attempt attempt)
    {
        try
        {
            bool settle;

            lock (_gate)
            {
                settle = ReferenceEquals(_attempt, attempt) && attempt.CalledOff is null && !attempt.AllYes;

                if (settle)
                {
                    var silent = string.Join(", ", attempt.Asked.Where(relay => !attempt.Yes.Contains(relay)));

                    attempt.CalledOff = string.Create(
                        CultureInfo.InvariantCulture,
                        $"relay {silent} did not answer within {ReadyToEndBound.TotalSeconds} s");
                    attempt.Silent = true;
                }
            }

            if (settle)
            {
                ScheduleTick();
            }
        }
#pragma warning disable CA1031 // An exception out of a timer callback ends the process; this one is a log line.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.TickFailed(_logger, failure);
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

    /// <summary>Why the person's install-now cannot start, as one sentence, or <see langword="null"/>. Under <see cref="_gate"/>.</summary>
    private string? WhyNotNow(string version)
    {
        // No tab hears this one, because the background disposes its page first. It keeps a click that raced
        // the stop from reaching a disposed client, and it is in the log.
        if (_disposed)
        {
            return "BrowserAI is shutting down, so it installs nothing now.";
        }

        // The phase is Installing only while a package is held.
        if (_phase is Phase.Installing)
        {
            return $"BrowserAI is already installing update {_held!.Version}.";
        }

        if (_held is not { } held || _client is null)
        {
            return "No update is downloaded and waiting, so there is nothing to install.";
        }

        // No word on reloading: every open tab is sent the new version by itself.
        if (!string.Equals(held.Version, version, StringComparison.OrdinalIgnoreCase))
        {
            // Nor on what the page shows: this note stays until the next Install now, so that would go false.
            return $"The update waiting is {held.Version}, not {version}, so nothing was installed.";
        }

        return _downloading is { } newer
            ? $"BrowserAI is downloading update {newer}, so try again once the download has finished."
            : null;
    }

    /// <summary>Ends the relays, closes the sessions when the person asked, and hands over. Answers why the package was not handed over, or <see langword="null"/>.</summary>
    private async Task<string?> InstallAsync(UpdateCandidate candidate, IBackgroundUpdateClient client, InstallRoute route)
    {
        var version = candidate.Version;

        // Before any relay is told to end: the relays that end below are the ones connected now, so one that
        // connected after them would meet the exit untold.
        _installing(true);

        try
        {
            // What the relays need is kept before they end, for the installed toast.
            if (route is InstallRoute.Person)
            {
                _ = _relays.TryCloseToNewcomers(agreed: null);
                await KeepWhatTheRelaysNeedAsync(version).ConfigureAwait(false);
                await EndRelaysAsync(version, now: true).ConfigureAwait(false);
                await CloseSessionsAsync().ConfigureAwait(false);
                await RaiseInstallingIfItWaitedAsync(version).ConfigureAwait(false);
            }
            else
            {
                await RaiseInstallingIfItWaitedAsync(version).ConfigureAwait(false);
                await KeepWhatTheRelaysNeedAsync(version).ConfigureAwait(false);
                await EndRelaysAsync(version, now: false).ConfigureAwait(false);
            }

            return await HandOverAsync(candidate, client).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_ending.IsCancellationRequested)
        {
            // No tab hears this one either, because the page has gone by then. It answers the caller.
            BackgroundUpdateLog.InstallAbandoned(_logger, version);
            return "BrowserAI stopped before the update could be handed to the installer, so nothing was installed.";
        }
    }

    /// <summary>Ends every relay, waiting for them at most <see cref="ReadyToEndBound"/>.</summary>
    private async Task EndRelaysAsync(string version, bool now)
    {
        try
        {
            await _relays.EndAllAsync(version, now, _ending).WaitAsync(ReadyToEndBound, _clock, _ending).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            BackgroundUpdateLog.RelaysDidNotEnd(_logger, ReadyToEndBound.TotalSeconds);
        }
#pragma warning disable CA1031 // A relay seam that fails to end the relays is a log line: Update.exe ends whatever is left under the install root.
        catch (Exception failure) when (failure is not OperationCanceledException || !_ending.IsCancellationRequested)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, "Ending the relays", failure);
        }
    }

    /// <summary>Closes every session, waiting at most <see cref="SessionTimes.BrowserCloseCap"/>.</summary>
    private async Task CloseSessionsAsync()
    {
        try
        {
            await _sessions.CloseAllAsync(_ending).WaitAsync(SessionTimes.BrowserCloseCap, _clock, _ending).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            BackgroundUpdateLog.SessionsDidNotClose(_logger, SessionTimes.BrowserCloseCap.TotalSeconds);
        }
#pragma warning disable CA1031 // A session seam that fails to close is a log line: what is left ends when the background exits.
        catch (Exception failure) when (failure is not OperationCanceledException || !_ending.IsCancellationRequested)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.SeamFailed(_logger, "Closing the sessions", failure);
        }
    }

    /// <summary>
    /// Hands the package to <c>Update.exe</c> and asks the background to exit. Answers why it was not
    /// handed over, or <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// A hand-over that throws deletes the package, so that the next check downloads it again and
    /// Velopack writes <c>Update.exe</c> anew. An <c>Update.exe</c> that was cut off half way would
    /// otherwise stop every update. The package goes while the core still counts as installing, so no
    /// download meets the deletion.
    /// </remarks>
    private async Task<string?> HandOverAsync(UpdateCandidate candidate, IBackgroundUpdateClient client)
    {
        var version = candidate.Version;
        var arguments = AfterUpdate.RestartArguments(version);

        await RecordATryAsync(version).ConfigureAwait(false);

        try
        {
            client.ApplyAndRestartAfterThisProcessExits(candidate, arguments);
        }
#pragma warning disable CA1031 // A hand-over that throws installs nothing; the failed toast and a log line say so, and the background keeps running.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.HandOverFailed(_logger, version, failure);
            await DropAsync(candidate, client).ConfigureAwait(false);

            lock (_gate)
            {
                _held = null;
                _phase = Phase.Idle;
                _handOverFailure = (_lastTry!.At, failure.Message);
            }

            _relays.OpenToNewcomers();
            _installing(false);

            await RaiseAsync(static (toasts, version) => toasts.FailedAsync(version), version, "failed").ConfigureAwait(false);
            ArmCheck(_clock.GetUtcNow() + CheckInterval);

            return $"The update to {version} could not be handed to the installer, so nothing was installed: {failure.Message}";
        }

        if (_logger.IsEnabled(LogLevel.Information))
        {
            var restartedWith = string.Join(' ', arguments);
            BackgroundUpdateLog.HandedOver(_logger, version, Environment.ProcessId, restartedWith);
        }

        try
        {
            await _requestExit().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The package is handed over either way: Update.exe ends this process after its 60 s wait.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.ExitRequestFailed(_logger, failure);
        }

        return null;
    }

    /// <summary>Deletes a package that could not be handed over. One that cannot be deleted is a log line.</summary>
    private async Task DropAsync(UpdateCandidate candidate, IBackgroundUpdateClient client)
    {
        try
        {
            await client.DropAsync(candidate).ConfigureAwait(false);
            BackgroundUpdateLog.PackageDropped(_logger, candidate.Version);
        }
#pragma warning disable CA1031 // A package that cannot be deleted is tried as it is, once the wait has passed; a log line says why.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            BackgroundUpdateLog.PackageNotDropped(_logger, candidate.Version, failure);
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

    /// <summary>Two bounds on one download, on the core's clock.</summary>
    private sealed class DownloadDeadlines : IDisposable
    {
        private readonly CancellationTokenSource _source;
        private readonly ITimer _absolute;
        private readonly ITimer _stall;
        private readonly TimeSpan _stallAfter;
        private string? _expired;

        /// <summary>Arms both bounds.</summary>
        /// <param name="clock">The core's clock.</param>
        /// <param name="absolute">The whole download, however fast it goes.</param>
        /// <param name="stall">How long it may make no progress.</param>
        /// <param name="ending">Cancelled when the background goes down.</param>
        public DownloadDeadlines(TimeProvider clock, TimeSpan absolute, TimeSpan stall, CancellationToken ending)
        {
            _source = CancellationTokenSource.CreateLinkedTokenSource(ending);
            Token = _source.Token;
            _stallAfter = stall;
            _absolute = clock.CreateTimer(static state => ((DownloadDeadlines)state!).Expire("its absolute budget ran out"), this, absolute, Timeout.InfiniteTimeSpan);
            _stall = clock.CreateTimer(static state => ((DownloadDeadlines)state!).Expire("it made no progress for the length of its stall budget"), this, stall, Timeout.InfiniteTimeSpan);
        }

        /// <summary>What the download is handed.</summary>
        public CancellationToken Token { get; }

        /// <summary>Which bound ran out, or <see langword="null"/>.</summary>
        public string? Expired => Volatile.Read(ref _expired);

        /// <summary>The download moved: the stall bound starts again.</summary>
        public void Progressed() => Arm(_stall, _stallAfter);

        /// <inheritdoc />
        public void Dispose()
        {
            _absolute.Dispose();
            _stall.Dispose();
            _source.Dispose();
        }

        /// <summary>One bound ran out: the download is cancelled once.</summary>
        private void Expire(string why)
        {
            if (Interlocked.CompareExchange(ref _expired, why, null) is not null)
            {
                return;
            }

            try
            {
                _source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The download had finished and the bounds were disposed under it.
            }
        }
    }

    /// <summary>One question to the relays, from the ask to its settling.</summary>
    private sealed class Attempt : IDisposable
    {
        private readonly CancellationTokenSource _asks = new();
        private ITimer? _deadline;
        private int _disposed;

        /// <summary>Opens a question about one package to a set of relays.</summary>
        public Attempt(UpdateCandidate candidate, IReadOnlyList<RelayState> relays)
        {
            Candidate = candidate;
            Asked = [.. relays.Select(relay => relay.Id)];
            Token = _asks.Token;
        }

        /// <summary>The package the question is about.</summary>
        public UpdateCandidate Candidate { get; }

        /// <summary>Its version.</summary>
        public string Version => Candidate.Version;

        /// <summary>The relays asked.</summary>
        public HashSet<string> Asked { get; }

        /// <summary>The relays that said yes.</summary>
        public HashSet<string> Yes { get; } = [with(StringComparer.Ordinal)];

        /// <summary>Cancelled once the question is settled either way.</summary>
        public CancellationToken Token { get; }

        /// <summary>Why it was called off, once something did.</summary>
        public string? CalledOff { get; set; }

        /// <summary>Whether every relay asked said yes.</summary>
        public bool AllYes { get; set; }

        /// <summary>Whether every relay has been asked.</summary>
        public bool Dispatched { get; set; }

        /// <summary>Whether the core has acted on how it ended.</summary>
        public bool Settled { get; set; }

        /// <summary>What is left of the countdown that a no carried, from its answer on. Nobody is asked again before it ends.</summary>
        public (long Since, TimeSpan Wait)? Retry { get; set; }

        /// <summary>Whether a relay did not answer.</summary>
        public bool Silent { get; set; }

        /// <summary>Arms the deadline every answer must beat.</summary>
        public void StartDeadline(TimeProvider clock, TimerCallback expired, TimeSpan after) =>
            _deadline = clock.CreateTimer(expired, this, after, Timeout.InfiniteTimeSpan);

        /// <summary>Ends the asks still waiting and the deadline. Once.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) is not 0)
            {
                return;
            }

            _deadline?.Dispose();

            try
            {
                _asks.Cancel();
            }
            finally
            {
                _asks.Dispose();
            }
        }
    }
}
