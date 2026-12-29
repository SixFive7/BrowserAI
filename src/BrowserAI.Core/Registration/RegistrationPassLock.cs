// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>
/// One registration pass at a time for one install and one data root, across processes. The hooks
/// and the background each hold it around a pass.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="SettingsFollower"/>'s gate only keeps the passes of one background apart. A hook is
/// another process, and it can run beside a background: a sign-in can start one while Setup's hook
/// registers, and an uninstall goes on when the background did not end in time. Without the lock,
/// both read the settings and the entries before the other writes, and an app that a person
/// switched off gets its entry back, or an uninstall leaves one behind.
/// </para>
/// <para>
/// The update hook takes it although it registers nothing, because Velopack ends every process of
/// the install after a hook, and would end a pass that runs beside it inside an app's start.
/// <see cref="HookEnd"/> covers a pass that begins after the hook.
/// </para>
/// <para>
/// The name holds the install root and the data root, as the background's pipe does, so that
/// installs do not wait for each other. It does not keep two backgrounds of one install with two
/// data roots apart.
/// </para>
/// <para>
/// The lock is never waited for without a bound. Without it a hook does its work all the same, a
/// start waits again, and a change on the page is refused before it is written.
/// </para>
/// <para>
/// A holder that died can leave its RegisterAI running, because that runs outside every job. So
/// whoever takes the lock first looks for a RegisterAI of this install and waits for it, within its
/// own bound and for what is left of <see cref="ProcessBounds.RegisterAiBudget"/>. It looks every
/// time, because Windows reports an abandoned mutex only to a process that had it open at that
/// moment. Nothing else has to be repaired: RegisterAI reads each entry before it writes.
/// </para>
/// </remarks>
internal sealed class RegistrationPassLock : IAsyncDisposable
{
    /// <summary>What every name of this lock starts with.</summary>
    public const string MutexPrefix = $@"{LockScopes.GlobalPrefix}BrowserAI-Registration-";

    private const string StoppingSentence = "BrowserAI is stopping";

    private readonly RegistrationIntent _intent;
    private readonly TimeSpan _bound;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly CancellationToken _stopping;
    private readonly long _began = Stopwatch.GetTimestamp();
    private MachineMutex? _mutex;
    private MutexHold? _hold;

    private RegistrationPassLock(RegistrationIntent intent, TimeSpan bound, ILogger logger, TimeProvider clock, CancellationToken stopping)
    {
        _intent = intent;
        _bound = bound;
        _logger = logger;
        _clock = clock;
        _stopping = stopping;
    }

    /// <summary>
    /// The longest the background waits: as long as the longest hook can live, so that it outlasts any
    /// hook.
    /// </summary>
    public static TimeSpan BackgroundWait => ProcessBounds.VelopackUninstallHookLimit;

    /// <summary>Whether the lock is held.</summary>
    public bool Held => _hold is not null;

    /// <summary>Why the lock is not held, or <see langword="null"/> when it is.</summary>
    public string? NotHeld { get; private set; }

    /// <summary>
    /// Whether waiting again can take it: another pass held it, and nothing refused the lock itself.
    /// </summary>
    public bool MayComeFree { get; private set; }

    /// <summary>
    /// How long the caller waited for another pass or for the run one left behind. Zero when it met
    /// neither.
    /// </summary>
    public TimeSpan Waited { get; private set; }

    /// <summary>Whether there was another pass, which this one waited for or took over from.</summary>
    /// <remarks>
    /// It may have been a hook's, after which Velopack ends every process of the install, so the
    /// background lets that moment pass before it begins.
    /// </remarks>
    public bool MetAnother { get; private set; }

    /// <summary>The kernel object's name for one install and one data root.</summary>
    public static string NameFor(string installRoot, string dataRoot) =>
        $"{MutexPrefix}{RootKey.For(installRoot)}-{RootKey.For(dataRoot)}";

    /// <summary>
    /// Takes the lock, waiting for another pass for at most <paramref name="bound"/>. It never throws:
    /// the result says whether the lock is held.
    /// </summary>
    /// <param name="intent">What the pass is for, for the log.</param>
    /// <param name="installRoot">The install root.</param>
    /// <param name="dataRoot">The data root.</param>
    /// <param name="bound">
    /// How long another pass and a RegisterAI one left behind are waited for together. Zero or less
    /// waits for none.
    /// </param>
    /// <param name="logger">Where a wait is logged, before it begins.</param>
    /// <param name="clock">
    /// What says how long a RegisterAI left behind has run and bounds the wait for it, or
    /// <see langword="null"/> for the system's clock. The wait for another pass is a real one.
    /// </param>
    /// <param name="runsOfOthers">
    /// What lists the RegisterAI processes that others started, or <see langword="null"/> for Windows'
    /// own list. Only a test hands one in, because Windows' own cannot be made to fail.
    /// </param>
    /// <param name="stopping">Ends the wait, for a background that stops.</param>
    /// <remarks>
    /// The first try waits for nothing, so a pass that meets no other spends none of its budget and
    /// logs no line.
    /// </remarks>
    public static async Task<RegistrationPassLock> TakeAsync(
        RegistrationIntent intent,
        string installRoot,
        string dataRoot,
        TimeSpan bound,
        ILogger logger,
        TimeProvider? clock = null,
        Func<string, CancellationToken, Task<IReadOnlyList<HeldProcess>>>? runsOfOthers = null,
        CancellationToken stopping = default)
    {
        ArgumentNullException.ThrowIfNull(logger);

        var taking = new RegistrationPassLock(intent, bound, logger, clock ?? TimeProvider.System, stopping);

        try
        {
            if (await taking.OpenAsync(NameFor(installRoot, dataRoot)).ConfigureAwait(false)
                && await taking.TakeOrSayWhyAsync().ConfigureAwait(false))
            {
                await taking.LetTheRunsLeftBehindEndAsync(installRoot, runsOfOthers ?? RegisterAiTool.HoldRunsOfOthersAsync).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // A lock that cannot be made or waited for is an answer: neither a hook nor a start may fail for it.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            await taking.NotHeldForAsync($"the lock that keeps two set-ups of the AI apps apart could not be opened: {failure.Message}").ConfigureAwait(false);
        }

        return taking;
    }

    /// <summary>Lets the lock go, and returns once it is released.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_hold is not null)
        {
            await _hold.DisposeAsync().ConfigureAwait(false);
        }

        _mutex?.Dispose();
    }

    /// <summary>Opens the kernel object, and says whether it is open.</summary>
    /// <remarks>
    /// A refusal of access means that another sign-in of this user holds the lock, such as a Setup that
    /// runs as administrator there. It cannot be waited on, so it is asked for again until it is gone.
    /// Any other failure is thrown, because no wait ends it: a lock that is known to be another account's too.
    /// </remarks>
    private async Task<bool> OpenAsync(string name)
    {
        while (true)
        {
            try
            {
                _mutex = MachineMutex.Create(name);
                return true;
            }
            catch (UnauthorizedAccessException refused) when (MayEnd(refused))
            {
                if (!await WaitsAsync().ConfigureAwait(false))
                {
                    return false;
                }
            }

            try
            {
                var left = Left();
                await Task.Delay(left < ProcessBounds.RegistrationLockReopen ? left : ProcessBounds.RegistrationLockReopen, _stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
                // The next turn says so.
            }
        }
    }

    /// <summary>Whether a refused lock may be a pass of this user that ends: one that is known to be another account's is not.</summary>
    internal static bool MayEnd(UnauthorizedAccessException refused) => refused is not LockNotOursException { Account: not null };

    /// <summary>The first try, and the wait after it when another pass holds the lock.</summary>
    private async Task<bool> TakeOrSayWhyAsync()
    {
        var hold = await _mutex!.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);

        // Again when it comes back a moment before the bound, which a wait may do.
        while (!hold.Held)
        {
            if (!await WaitsAsync().ConfigureAwait(false))
            {
                return false;
            }

            var waiting = _mutex.HoldAsync(Left());

            try
            {
                hold = await waiting.WaitAsync(_stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
                // The owner thread cannot be told to stop waiting, so what it takes after this is let go at once.
                // It is a background thread, and does not keep a process that is stopping alive.
                _ = LetGoOnceTakenAsync(waiting, _mutex);
                _mutex = null;

                await NotHeldForAsync(StoppingSentence).ConfigureAwait(false);
                return false;
            }
        }

        _hold = hold;

        if (MetAnother)
        {
            Waited = Elapsed;
        }

        if (hold.Acquisition is MutexAcquisition.AcquiredAbandoned)
        {
            MetAnother = true;
            RegistrationLog.OtherPassDied(_logger, _intent);
        }

        return true;
    }

    /// <summary>
    /// Waits, with the lock held, for each RegisterAI of this install that another process started and
    /// that still runs.
    /// </summary>
    /// <remarks>
    /// This process's own runs are left out: beside a pass, those only read. One that has run for
    /// longer than a run may take hangs, as one does whose starter was ended inside its start: it stays
    /// suspended for good, and waiting for it would hold up every pass.
    /// </remarks>
    private async Task LetTheRunsLeftBehindEndAsync(string installRoot, Func<string, CancellationToken, Task<IReadOnlyList<HeldProcess>>> runsOfOthers)
    {
        var left = new List<HeldProcess>();

        // What the wait for another pass left of the bound. From here on the time runs on the clock of the
        // waits below, or a slow look for the runs would leave them none.
        var bound = _bound - Waited;
        var held = _clock.GetTimestamp();

        try
        {
            left.AddRange(await runsOfOthers(installRoot, _stopping).ConfigureAwait(false));

            foreach (var run in left)
            {
                var started = DateTimeOffset.FromFileTime(run.CreatedFileTime);
                var itsOwn = LeftOfARunSince(started);

                if (itsOwn == TimeSpan.Zero)
                {
                    RegistrationLog.RunHangs(_logger, run.ProcessId, started, _intent);
                    continue;
                }

                var ofTheBound = bound - _clock.GetElapsedTime(held);
                var wait = ofTheBound <= TimeSpan.Zero ? TimeSpan.Zero : ofTheBound < itsOwn ? ofTheBound : itsOwn;

                MetAnother = true;
                RegistrationLog.RunLeftBehind(_logger, run.ProcessId, started, _intent, wait.TotalSeconds);

                if (!await HandleWaits.WhenSignaledAsync(run, wait, _clock, _stopping).ConfigureAwait(false))
                {
                    RegistrationLog.RunOutlastsTheWait(_logger, run.ProcessId, _intent);
                }

                Waited = Elapsed;
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            await NotHeldForAsync(StoppingSentence).ConfigureAwait(false);
        }
        catch (Win32Exception failure)
        {
            // The lock is held, so the pass goes on. Whether another run is at the entries is not known, which
            // the log says.
            RegistrationLog.RunsNotRead(_logger, _intent, failure);
        }
        finally
        {
            foreach (var run in left)
            {
                run.Dispose();
            }
        }
    }

    /// <summary>
    /// What a run that began then has left of the longest one may take, or the whole when the clock was
    /// set back.
    /// </summary>
    private TimeSpan LeftOfARunSince(DateTimeOffset started)
    {
        var ran = _clock.GetUtcNow() - started;

        return ran <= TimeSpan.Zero ? ProcessBounds.RegisterAiBudget
            : ran < ProcessBounds.RegisterAiBudget ? ProcessBounds.RegisterAiBudget - ran
            : TimeSpan.Zero;
    }

    /// <summary>How long this call has run.</summary>
    private TimeSpan Elapsed => Stopwatch.GetElapsedTime(_began);

    /// <summary>What is left of the bound.</summary>
    private TimeSpan Left() => _bound - Elapsed is var left && left > TimeSpan.Zero ? left : TimeSpan.Zero;

    /// <summary>
    /// Whether another pass is waited for any longer. It logs the first wait, and records why the lock
    /// is not held when the wait is over.
    /// </summary>
    private async Task<bool> WaitsAsync()
    {
        Waited = MetAnother ? Elapsed : TimeSpan.Zero;

        if (_stopping.IsCancellationRequested)
        {
            await NotHeldForAsync(StoppingSentence).ConfigureAwait(false);
            return false;
        }

        if (Left() == TimeSpan.Zero)
        {
            await NotHeldForAsync(string.Create(CultureInfo.InvariantCulture, $"another set-up of the AI apps was still under way in this install after {Math.Max(0, _bound.TotalSeconds):0} s")).ConfigureAwait(false);
            MayComeFree = true;
            return false;
        }

        if (!MetAnother)
        {
            MetAnother = true;
            RegistrationLog.WaitingForAnotherPass(_logger, _intent, _bound.TotalSeconds);
        }

        return true;
    }

    /// <summary>Lets go of everything, and records why the lock is not held.</summary>
    private async Task NotHeldForAsync(string why)
    {
        NotHeld = why;

        if (_hold is { } hold)
        {
            _hold = null;
            await hold.DisposeAsync().ConfigureAwait(false);
        }

        _mutex?.Dispose();
        _mutex = null;
    }

    /// <summary>Lets go of a hold nobody waits for any more, once its owner thread's wait has ended.</summary>
    private static async Task LetGoOnceTakenAsync(Task<MutexHold> waiting, MachineMutex mutex)
    {
        try
        {
            var late = await waiting.ConfigureAwait(false);
            await late.DisposeAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Nobody waits for this hold any more, so its failure has no reader.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
        finally
        {
            mutex.Dispose();
        }
    }
}
