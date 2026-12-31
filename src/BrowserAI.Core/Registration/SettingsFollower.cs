// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>What asking for BrowserAI's settings to go back to their defaults came to. With nothing set, the settings could be read and stayed.</summary>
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
/// One pass at a time: a gate in this process, and inside it <see cref="RegistrationPassLock"/>,
/// which every hook takes around its own work. Both are held before the settings or an entry are
/// read, so the last pass follows the last setting. A build that is not installed takes no lock,
/// because it registers nothing.
/// </para>
/// <para>
/// A start's pass that did not get the lock waits again until it has, so no start ends with an
/// entry against the settings. A change on the page that did not get it is refused before
/// anything is written, and says so.
/// </para>
/// <para>
/// A pass that missed an app because the PC is overloaded is made again later, after a start and
/// after a change on the page alike, because the next start can be days away. It follows what is
/// saved by then, so a newer choice wins. One that an app refused is not made again: it would
/// refuse again.
/// </para>
/// <para>
/// A stop ends no run of RegisterAI. It keeps the next one from starting and waits for the run
/// under way: a RegisterAI that is ended in the middle of a change ends the app's own program
/// with it, which can leave the change half made and a lock of the app's behind.
/// </para>
/// </remarks>
internal sealed class SettingsFollower : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>The token of <see cref="_stopping"/>, which can still be asked once that is disposed.</summary>
    private readonly CancellationToken _stopped;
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

    /// <summary>How often a wait for a later look has begun. Only the newest one looks.</summary>
    private int _looks;

    /// <summary>
    /// The follower for one background. <paramref name="passWait"/> is a seam for tests in which
    /// another process's pass never ends; <see langword="null"/> is <see cref="RegistrationPassLock.BackgroundWait"/>.
    /// </summary>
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
        _stopped = _stopping.Token;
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

    /// <summary>How many passes and changes wait now for the one under way. For the tests.</summary>
    internal int Waiting => Volatile.Read(ref _waiting);

    /// <summary>The settings file this follower reads.</summary>
    public RegistrationSettingsFile Settings => RegistrationSettingsFile.In(_dataRoot);

    /// <summary>
    /// Asks for a start's pass and returns at once, so a start is never held up. The pass is made again
    /// while it can do better a little later (<see cref="FollowOutcome.TryAgain"/>). The returned task ends
    /// after the last pass, or when the background stops, and never throws.
    /// </summary>
    /// <remarks>
    /// It waits for a hook's pass as often as it has to, because nothing else follows the settings
    /// until the next start or the next change.
    /// </remarks>
    public Task<FollowOutcome> FollowAfterStartingAsync() => Task.Run(async () =>
        await LookAgainAsync(await FollowOnceItComesFreeAsync().ConfigureAwait(false)).ConfigureAwait(false));

    /// <summary>One pass, after every pass of another process that may end.</summary>
    private async Task<FollowOutcome> FollowOnceItComesFreeAsync()
    {
        while (true)
        {
            var (outcome, mayComeFree) = await FollowOnceAsync(RegistrationIntent.Start).ConfigureAwait(false);

            if (!mayComeFree)
            {
                return outcome;
            }
        }
    }

    /// <summary>
    /// Makes a pass again, after a pause, for as long as it can do better a little later. One that begins to wait
    /// takes the place of one that waits already, whose pause can be hours by then.
    /// </summary>
    /// <param name="outcome">What the pass before concluded.</param>
    /// <returns>What the last pass concluded.</returns>
    private async Task<FollowOutcome> LookAgainAsync(FollowOutcome outcome)
    {
        if (!outcome.TryAgain)
        {
            return outcome;
        }

        var mine = Interlocked.Increment(ref _looks);

        for (var tries = 1; outcome.TryAgain; tries++)
        {
            // The pauses of an update that failed: they get longer, so that what does not pass costs little.
            var pause = UpdateBudgets.FailedUpdateWait(tries);

            RegistrationLog.LooksAgain(_logger, pause.TotalMinutes);

            try
            {
                await Task.Delay(pause, _clock, _stopped).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return outcome;
            }

            if (Volatile.Read(ref _looks) != mine)
            {
                return outcome;
            }

            outcome = await FollowOnceItComesFreeAsync().ConfigureAwait(false);
        }

        return outcome;
    }

    /// <summary>Runs one pass, after any under way. Never throws.</summary>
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
            return (await PassAsync(intent).ConfigureAwait(false), false);
        }
        finally
        {
            await LeaveAsync(entry).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Changes the settings, writes them when they changed, and makes the entries follow. Never
    /// throws. Settings that cannot be read are not written over: the person is told, and nothing
    /// changes.
    /// </summary>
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
            var changed = await ChangeSettingsAsync(change).ConfigureAwait(false);

            return changed.Unreadable is { } why
                ? Publish(new FollowOutcome(RegistrationIntent.Settings, _clock.GetLocalNow(), why, [], Wrote: false))
                : await PassAfterAChangeAsync().ConfigureAwait(false);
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
    /// Puts settings that cannot be read back to their defaults and makes the entries follow them at
    /// once, because without that pass the apps stay as they are until the next start, which can be
    /// days away. Settings that can be read by then are left alone.
    /// </summary>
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
                Followed = await PassAfterAChangeAsync().ConfigureAwait(false),
            };
        }
        finally
        {
            await LeaveAsync(entry).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Why a run of RegisterAI may not start any more, or <see langword="null"/>. A change that <see cref="RunAsync{T}"/> runs
    /// asks this right before each start, because a stop waits for a run that has begun.
    /// </summary>
    public string? WhyStopped() => SettingsRegistration.Stopped(RegistrationTarget.NamedBy(_imagePath)?.InstallRoot, _stopped);

    /// <summary>
    /// Runs one change a person asked for on the page, through the gate every pass takes: the
    /// settings change first, when they do, and the change is handed them as they are after it.
    /// </summary>
    /// <typeparam name="T">What the change concludes.</typeparam>
    /// <param name="change">
    /// How the settings change first, or <see langword="null"/>. A set-up turns its app's switch on
    /// here, so that no start takes away what a person just set up.
    /// </param>
    /// <param name="run">The change itself, handed the settings it follows.</param>
    /// <param name="refused">What the change concludes when it cannot run, handed why.</param>
    /// <returns>What the change concluded. Never throws.</returns>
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
            // A set-up runs RegisterAI itself and not through a pass, so the marker a pass reads is read
            // here: an entry added now would outlive the uninstall.
            if (entry.InstallRoot is { } root && SettingsRegistration.UninstallUnderWayIn(root))
            {
                var uninstalling = SettingsRegistration.UninstallingSentence(root);

                RegistrationLog.NotFollowed(_logger, RegistrationIntent.Settings, uninstalling);
                return refused(uninstalling);
            }

            var changed = await ChangeSettingsAsync(change).ConfigureAwait(false);

            wrote = changed.Wrote;

            return changed.Unreadable is { } why ? refused(why) : await run(changed.Settings!).ConfigureAwait(false);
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

    /// <summary>
    /// Reads the settings, changes them, and writes them when that made them another. Settings that cannot be
    /// read are not written over: the answer then says why, and holds no settings.
    /// </summary>
    private async Task<(RegistrationSettings? Settings, bool Wrote, string? Unreadable)> ChangeSettingsAsync(Func<RegistrationSettings, RegistrationSettings>? change)
    {
        var file = Settings;
        var reading = await file.ReadAsync().ConfigureAwait(false);

        if (reading.Settings is not { } current)
        {
            var why = reading.Unreadable ?? "BrowserAI's settings could not be read.";

            RegistrationLog.SettingsUnreadable(_logger, RegistrationIntent.Settings, why);
            return (null, false, why);
        }

        var next = change?.Invoke(current) ?? current;

        if (next.Equals(current))
        {
            return (next, false, null);
        }

        await file.WriteAsync(next).ConfigureAwait(false);
        return (next, true, null);
    }

    /// <summary>Makes the entries follow the settings, with the gate and the lock held.</summary>
    private async Task<FollowOutcome> PassAsync(RegistrationIntent intent) =>
        Publish(await SettingsRegistration.FollowAsync(intent, _imagePath, _tool, _dataRoot, _packId, _version, _logger, _clock, _stopping.Token).ConfigureAwait(false));

    /// <summary>The pass after a change on the page, which is made again later like a start's. Nothing waits for that.</summary>
    private async Task<FollowOutcome> PassAfterAChangeAsync()
    {
        var outcome = await PassAsync(RegistrationIntent.Settings).ConfigureAwait(false);

        _ = LookAgainAsync(outcome);

        return outcome;
    }

    /// <summary>Keeps every pass and run from starting, and waits for the run under way.</summary>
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
    /// Takes the gate and then the lock, unless the follower is stopping or a pass of another process
    /// did not end in time. In that order, so that at most one pass of this process waits for another
    /// process.
    /// </summary>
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

            if (RegistrationTarget.NamedBy(_imagePath)?.InstallRoot is not { } root)
            {
                kept = true;
                return new Entry(null, null, null, MayComeFree: false);
            }

#pragma warning disable CA2000 // The entry this answers with disposes it, and otherwise the finally below, by an await the rule does not follow.
            held = await RegistrationPassLock.TakeAsync(intent, root, _dataRoot, _passWait, _logger, _clock, stopping: _stopping.Token).ConfigureAwait(false);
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
    /// Velopack ends every process of the install once a hook has returned, this one and a
    /// RegisterAI it started included, in the middle of a change. So a pass begins only when that
    /// moment is over.
    /// </para>
    /// <para>
    /// A pass that waited for another one, or took over from one that died, waits the whole
    /// <see cref="ProcessBounds.AfterAnotherPass"/>, because the other may have been a hook. Any
    /// other waits what is left of it since the last hook ended (<see cref="HookEnd"/>), which is
    /// nearly always nothing.
    /// </para>
    /// </remarks>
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

    /// <summary>What a pass that did not run concludes. Published, except when the background stops.</summary>
    private FollowOutcome Refused(RegistrationIntent intent, string why)
    {
        var outcome = new FollowOutcome(intent, _clock.GetLocalNow(), why, [], Wrote: false);

        return string.Equals(why, SettingsRegistration.StoppingSentence, StringComparison.Ordinal) ? outcome : Publish(outcome);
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
        public static Entry Stopping => new(null, null, SettingsRegistration.StoppingSentence, MayComeFree: false);
    }
}
