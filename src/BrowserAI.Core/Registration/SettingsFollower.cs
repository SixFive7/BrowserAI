// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>What asking for BrowserAI's settings to go back to their defaults came to; with nothing set, the settings could be read and stayed.</summary>
internal sealed record SettingsReset
{
    /// <summary>Where the file that could not be read is now, or <see langword="null"/> when it was not moved.</summary>
    public string? KeptAs { get; init; }

    /// <summary>Why the file could not be moved, or <see langword="null"/>.</summary>
    public string? NotMoved { get; init; }

    /// <summary>Why nothing was tried, or <see langword="null"/>: BrowserAI is stopping, or a hook's pass did not end in time.</summary>
    public string? Refused { get; init; }

    /// <summary>What the pass that followed the defaults concluded, or <see langword="null"/> when nothing was reset.</summary>
    public FollowOutcome? Followed { get; init; }
}

/// <summary>
/// The background's one place that makes the clients' entries follow BrowserAI's settings: once
/// after every start, and each time a person changes a setting on the page.
/// </summary>
/// <remarks>
/// <para>
/// <b>One pass at a time</b>, through one gate, so that a start's pass and a change on the page,
/// or two changes, never run RegisterAI at once; a pass reads every client afresh, so the last
/// one follows the last setting. Two backgrounds never both follow: the second start of one
/// install and data root is refused at the pipe before it serves anything.
/// </para>
/// <para>
/// <b>And one pass at a time across processes, since 2026-12-25</b>: inside the gate a pass
/// takes <see cref="RegistrationPassLock"/>, which every hook takes around its own work,
/// before it reads the settings or an entry, and begins no sooner than Velopack has ended the
/// install's processes after a hook. A build that is not installed takes none,
/// because it registers nothing. A start's pass that did not get it waits again until it has,
/// so no start ends with an entry against the settings; a change on the page that did not get
/// it is refused before anything is written, and says so.
/// </para>
/// <para>
/// <b>A start is never held up</b>: the background asks for the start's pass after it serves,
/// and it runs on the thread pool while the background goes on.
/// </para>
/// <para>
/// <b>A stop ends no run of RegisterAI.</b> It keeps the next pass and the next run from
/// starting and waits for the run under way, which RegisterAI's own budget bounds
/// (<see cref="RegistrationBudget.Unbounded"/>): RegisterAI ended in the middle of a change ends
/// the app's own program with it, which can leave the change half made and a lock of the app's
/// behind. <i>Corrected 2026-12-27 for RegisterAI 1.0.0 (previously "RegisterAI ended inside a
/// client's start leaves that client suspended", which an older one does).</i>
/// </para>
/// </remarks>
internal sealed class SettingsFollower : IAsyncDisposable
{
    /// <summary>What a pass or a change concludes when the background is stopping.</summary>
    private const string StoppingSentence = "BrowserAI is stopping, so nothing was set up or removed.";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _lock = new();
    private readonly string? _imagePath;
    private readonly IRegisterAi _tool;
    private readonly string _dataRoot;
    private readonly string? _packId;
    private readonly string _version;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _passWait;
    private int _disposed;
    private int _waiting;

    /// <summary>The follower for one background.</summary>
    /// <param name="imagePath">The running image.</param>
    /// <param name="tool">RegisterAI.</param>
    /// <param name="dataRoot">The data root, where the settings and the record are.</param>
    /// <param name="packId">The pack id.</param>
    /// <param name="version">This BrowserAI's version.</param>
    /// <param name="logger">Where each pass reports.</param>
    /// <param name="clock">The clock, or <see langword="null"/> for the system's.</param>
    /// <param name="passWait">How long a pass of another process is waited for, or <see langword="null"/> for <see cref="RegistrationPassLock.BackgroundWait"/>: the suite's seam, for the arms in which it never comes free.</param>
    public SettingsFollower(string? imagePath, IRegisterAi tool, string dataRoot, string? packId, string version, ILogger logger, TimeProvider? clock = null, TimeSpan? passWait = null)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(logger);

        _imagePath = imagePath;
        _tool = tool;
        _dataRoot = dataRoot;
        _packId = packId;
        _version = version;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _passWait = passWait ?? RegistrationPassLock.BackgroundWait;
    }

    /// <summary>Raised after each pass, from the thread that ran it.</summary>
    public event Action? Changed;

    /// <summary>What the last pass concluded, or <see langword="null"/> before the first.</summary>
    public FollowOutcome? Last
    {
        get
        {
            lock (_lock)
            {
                return field;
            }
        }

        private set
        {
            lock (_lock)
            {
                field = value;
            }
        }
    }

    /// <summary>How many passes and changes wait now for the one under way.</summary>
    /// <remarks>Read by the suite, which holds that a change made while a pass runs waits for it.</remarks>
    internal int Waiting => Volatile.Read(ref _waiting);

    /// <summary>The settings file this follower reads.</summary>
    public RegistrationSettingsFile Settings => RegistrationSettingsFile.In(_dataRoot);

    /// <summary>Asks for a start's pass and returns at once.</summary>
    /// <returns>The pass, for a caller that wants to wait for it; it never throws.</returns>
    /// <remarks>
    /// <b>It waits for a hook's pass as often as it has to</b>, one bounded wait after another,
    /// because nothing else follows the settings until the next start or the next change.
    /// </remarks>
    public Task<FollowOutcome> FollowAfterStartingAsync() => Task.Run(async () =>
    {
        while (true)
        {
            var (outcome, mayComeFree) = await FollowOnceAsync(RegistrationIntent.Start).ConfigureAwait(false);

            if (!mayComeFree)
            {
                return outcome;
            }
        }
    });

    /// <summary>Runs one pass, after any under way.</summary>
    /// <param name="intent">What asks for it.</param>
    /// <returns>What it concluded. Never throws.</returns>
    public async Task<FollowOutcome> FollowAsync(RegistrationIntent intent) =>
        (await FollowOnceAsync(intent).ConfigureAwait(false)).Outcome;

    /// <summary>One pass, and whether it was kept from running by one of another process that may end.</summary>
    private async Task<(FollowOutcome Outcome, bool MayComeFree)> FollowOnceAsync(RegistrationIntent intent)
    {
        var entry = await EnterAsync(intent).ConfigureAwait(false);

        if (entry.Refused is { } why)
        {
            return (Refused(intent, why), entry.MayComeFree);
        }

        try
        {
            return (Publish(await SettingsRegistration.FollowAsync(intent, _imagePath, _tool, _dataRoot, _packId, _version, _logger, _clock, _stopping.Token).ConfigureAwait(false)), false);
        }
        finally
        {
            await LeaveAsync(entry).ConfigureAwait(false);
        }
    }

    /// <summary>Changes the settings, writes them when they changed, and makes the entries follow.</summary>
    /// <param name="change">What the person changed.</param>
    /// <returns>What the pass concluded. Never throws.</returns>
    /// <remarks>
    /// <b>Through the same gate and lock</b>, so that the settings a pass reads are the last a person set.
    /// Settings that cannot be read are not written over: the person is told, and nothing changes.
    /// </remarks>
    public async Task<FollowOutcome> ChangeAsync(Func<RegistrationSettings, RegistrationSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        var entry = await EnterAsync(RegistrationIntent.Settings).ConfigureAwait(false);

        if (entry.Refused is { } refused)
        {
            return Refused(RegistrationIntent.Settings, refused);
        }

        try
        {
            var file = Settings;
            var reading = await file.ReadAsync().ConfigureAwait(false);

            if (reading.Settings is not { } current)
            {
                var why = reading.Unreadable ?? "BrowserAI's settings could not be read.";

                RegistrationLog.SettingsUnreadable(_logger, RegistrationIntent.Settings, why);
                return Publish(new FollowOutcome(RegistrationIntent.Settings, _clock.GetLocalNow(), why, [], Wrote: false));
            }

            var next = change(current);

            if (!next.Equals(current))
            {
                await file.WriteAsync(next).ConfigureAwait(false);
            }

            return Publish(await SettingsRegistration.FollowAsync(RegistrationIntent.Settings, _imagePath, _tool, _dataRoot, _packId, _version, _logger, _clock, _stopping.Token).ConfigureAwait(false));
        }
#pragma warning disable CA1031 // A change on the page is a sentence on the page, never an exception into the handler.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.PassFailed(_logger, failure);
            return Publish(new FollowOutcome(RegistrationIntent.Settings, _clock.GetLocalNow(), $"The settings could not be changed: {failure.Message}", [], Wrote: false));
        }
        finally
        {
            await LeaveAsync(entry).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Puts settings that cannot be read back to their defaults and makes the entries follow them
    /// at once: the file is kept under another name, and then no file says anything else.
    /// </summary>
    /// <returns>What it came to. A file that could not be moved is one of the answers.</returns>
    /// <remarks>
    /// <b>Added 2026-12-28</b>, the maintainer's words verbatim: <i>"260.5 would it not be better to
    /// offer the user to reset to defaults?"</i> Through the same gate and lock as a switch, and with
    /// the same pass after it: without one the apps stayed as they were until the next start of
    /// BrowserAI, which can be days. Settings that can be read by then are left alone
    /// (<see cref="RegistrationSettingsFile.SetAsideAsync"/>).
    /// </remarks>
    public async Task<SettingsReset> ResetAsync()
    {
        var entry = await EnterAsync(RegistrationIntent.Settings).ConfigureAwait(false);

        if (entry.Refused is { } refused)
        {
            return new SettingsReset { Refused = refused };
        }

        try
        {
            var file = Settings;
            string? kept;

            try
            {
                kept = await file.SetAsideAsync(_clock.GetLocalNow(), ProcessBounds.SettingsResetPatience).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                RegistrationLog.SettingsNotReset(_logger, file.Where, failure);
                return new SettingsReset { NotMoved = $"'{file.Where}' could not be moved: {failure.Message}" };
            }

            if (kept is null)
            {
                return new SettingsReset();
            }

            RegistrationLog.SettingsReset(_logger, file.Where, kept);

            return new SettingsReset
            {
                KeptAs = kept,
                Followed = Publish(await SettingsRegistration.FollowAsync(RegistrationIntent.Settings, _imagePath, _tool, _dataRoot, _packId, _version, _logger, _clock, _stopping.Token).ConfigureAwait(false)),
            };
        }
        finally
        {
            await LeaveAsync(entry).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Runs one change a person asked for on the page, through the gate every pass takes: the
    /// settings change first, when they do, and the change is handed them as they are after it.
    /// </summary>
    /// <typeparam name="T">What the change concludes.</typeparam>
    /// <param name="change">How the settings change first, or <see langword="null"/> to leave them as they are.</param>
    /// <param name="run">The change itself, handed the settings it follows.</param>
    /// <param name="refused">What the change concludes when it cannot run, handed why: BrowserAI is stopping or being uninstalled, a hook's pass did not end in time, or the settings cannot be read.</param>
    /// <returns>What the change concluded. Never throws.</returns>
    /// <remarks>
    /// <b>A set-up on the page turns its app's switch on</b>, so that no start takes away what a
    /// person just set up, and every register on the page carries the approval the settings say.
    /// </remarks>
    public async Task<T> RunAsync<T>(Func<RegistrationSettings, RegistrationSettings>? change, Func<RegistrationSettings, Task<T>> run, Func<string, T> refused)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(refused);

        var entry = await EnterAsync(RegistrationIntent.Settings).ConfigureAwait(false);

        if (entry.Refused is { } kept)
        {
            return refused(kept);
        }

        var wrote = false;

        try
        {
            // A set-up runs RegisterAI itself and not through a pass, so the marker a pass
            // reads is read here: an entry added now would outlive the uninstall.
            if (entry.InstallRoot is { } root && SettingsRegistration.UninstallUnderWayIn(root))
            {
                var uninstalling = SettingsRegistration.UninstallingSentence(root);

                RegistrationLog.NotFollowed(_logger, RegistrationIntent.Settings, uninstalling);
                return refused(uninstalling);
            }

            var file = Settings;
            var reading = await file.ReadAsync().ConfigureAwait(false);

            if (reading.Settings is not { } current)
            {
                var why = reading.Unreadable ?? "BrowserAI's settings could not be read.";

                RegistrationLog.SettingsUnreadable(_logger, RegistrationIntent.Settings, why);
                return refused(why);
            }

            var next = change?.Invoke(current) ?? current;

            if (!next.Equals(current))
            {
                await file.WriteAsync(next).ConfigureAwait(false);
                wrote = true;
            }

            return await run(next).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A change on the page is a sentence on the page, never an exception into the handler.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            RegistrationLog.PassFailed(_logger, failure);
            return refused($"The change could not be made: {failure.Message}");
        }
        finally
        {
            await LeaveAsync(entry).ConfigureAwait(false);

            if (wrote)
            {
                Changed?.Invoke();
            }
        }
    }

    /// <summary>Keeps every pass and run from starting, and waits for the run under way.</summary>
    /// <returns>When nothing of this follower runs.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        await _stopping.CancelAsync().ConfigureAwait(false);

        // The pass under way, if any, finishes the run it is in and starts no other.
        await _gate.WaitAsync().ConfigureAwait(false);

        _gate.Dispose();
        _stopping.Dispose();
    }

    /// <summary>
    /// Takes the gate and then the lock of <see cref="RegistrationPassLock"/>, unless the
    /// follower is stopping or a pass of another process did not end in time.
    /// </summary>
    /// <remarks>
    /// <b>In that order</b>, so that at most one pass of this process waits for another
    /// process, and <see cref="LeaveAsync"/> lets them go in the other one.
    /// </remarks>
    private async Task<Entry> EnterAsync(RegistrationIntent intent)
    {
        if (Volatile.Read(ref _disposed) is not 0)
        {
            return Entry.Stopping;
        }

        try
        {
            var entering = _gate.WaitAsync(_stopping.Token);

            if (entering.IsCompleted)
            {
                await entering.ConfigureAwait(false);
            }
            else
            {
                _ = Interlocked.Increment(ref _waiting);

                try
                {
                    await entering.ConfigureAwait(false);
                }
                finally
                {
                    _ = Interlocked.Decrement(ref _waiting);
                }
            }
        }
        catch (Exception failure) when (failure is OperationCanceledException or ObjectDisposedException)
        {
            return Entry.Stopping;
        }

        RegistrationPassLock? held = null;
        var kept = false;

        try
        {
            if (_stopping.IsCancellationRequested)
            {
                return Entry.Stopping;
            }

            if ((await RegistrationTarget.ResolveAsync(_imagePath).ConfigureAwait(false)).Target?.InstallRoot is not { } root)
            {
                kept = true;
                return new Entry(null, null, null, MayComeFree: false);
            }

#pragma warning disable CA2000 // The entry this answers with disposes it, and the finally below when there is none, by an await the rule's dataflow does not follow.
            held = await RegistrationPassLock.TakeAsync(intent, root, _dataRoot, _passWait, _logger, _clock, _stopping.Token).ConfigureAwait(false);
#pragma warning restore CA2000

            if (held.Held)
            {
                await LetVelopackEndThisProcessAsync(intent, held.MetAnother ? ProcessBounds.AfterAnotherPass : HookEnd.LeftAfterOneIn(root, _clock)).ConfigureAwait(false);
            }

            if (_stopping.IsCancellationRequested)
            {
                return Entry.Stopping;
            }

            if (held.NotHeld is { } why)
            {
                RegistrationLog.NotFollowed(_logger, intent, why);
                return new Entry(null, null, $"Nothing was set up or removed: {why}.", held.MayComeFree);
            }

            kept = true;
            return new Entry(held, root, null, MayComeFree: false);
        }
        finally
        {
            if (!kept)
            {
                if (held is not null)
                {
                    await held.DisposeAsync().ConfigureAwait(false);
                }

                _ = _gate.Release();
            }
        }
    }

    /// <summary>Waits out what follows a hook, before the first run of RegisterAI and with the lock held.</summary>
    /// <remarks>
    /// <para>
    /// <b>Velopack ends every process of the install once a hook has returned</b>, this one
    /// and a RegisterAI it started included, and with a RegisterAI ends the app's own program it
    /// has at work, in the middle of a change. A pass that began the moment the hook let the
    /// lock go would be in exactly that place, so it begins only when that moment is over.
    /// </para>
    /// <para>
    /// <b>Whether it waited for the hook or began after it.</b> A pass that waited for another
    /// one, or took over from one that died, waits the whole
    /// <see cref="ProcessBounds.AfterAnotherPass"/>, because the other may have been a hook and
    /// Velopack may have ended it at its limit; any other waits what is left of it since the
    /// last hook ended (<see cref="HookEnd"/>), which is nothing at almost every pass.
    /// <i>Corrected 2026-12-26 (previously only a pass that had waited)</i>.
    /// </para>
    /// </remarks>
    /// <param name="intent">What the pass is for.</param>
    /// <param name="wait">How long; zero for not at all.</param>
    private async Task LetVelopackEndThisProcessAsync(RegistrationIntent intent, TimeSpan wait)
    {
        if (wait <= TimeSpan.Zero)
        {
            return;
        }

        RegistrationLog.BeginsLater(_logger, intent, wait.TotalSeconds);

        try
        {
            await Task.Delay(wait, _clock, _stopping.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The background is stopping, which the caller reads next.
        }
    }

    /// <summary>Lets go of what <see cref="EnterAsync"/> took: the lock, then the gate.</summary>
    private async Task LeaveAsync(Entry entry)
    {
        if (entry.Lock is { } held)
        {
            await held.DisposeAsync().ConfigureAwait(false);
        }

        _ = _gate.Release();
    }

    /// <summary>What a pass that did not run concludes: published when it says something of the clients, and not when the background stops.</summary>
    private FollowOutcome Refused(RegistrationIntent intent, string why)
    {
        var outcome = new FollowOutcome(intent, _clock.GetLocalNow(), why, [], Wrote: false);

        return string.Equals(why, StoppingSentence, StringComparison.Ordinal) ? outcome : Publish(outcome);
    }

    private FollowOutcome Publish(FollowOutcome outcome)
    {
        Last = outcome;
        Changed?.Invoke();
        return outcome;
    }

    /// <summary>What a pass went in with, or why it did not.</summary>
    /// <param name="Lock">The lock across processes, or <see langword="null"/> for a build that is not installed.</param>
    /// <param name="InstallRoot">The install root, or <see langword="null"/> for a build that is not installed.</param>
    /// <param name="Refused">Why nothing may run, or <see langword="null"/> when it may.</param>
    /// <param name="MayComeFree">Whether another process's pass is why, which may have ended by the next try.</param>
    private readonly record struct Entry(RegistrationPassLock? Lock, string? InstallRoot, string? Refused, bool MayComeFree)
    {
        /// <summary>The background is stopping.</summary>
        public static Entry Stopping => new(null, null, StoppingSentence, MayComeFree: false);
    }
}
