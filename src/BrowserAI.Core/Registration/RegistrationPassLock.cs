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
/// One registration pass at a time for one install and one data root, across processes: the
/// lock each hook and the background hold around a pass that changes the clients' entries.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-25.</b> <see cref="SettingsFollower"/>'s gate holds the passes of one
/// background apart and sees no other process, and a hook is another process. Setup run over
/// an install that is there keeps that install's logon task, so a sign-in or a person's start
/// can start the background while Setup's hook registers; an uninstall goes on when the
/// background did not end within the stop's bound, or could not be asked. Two passes at once
/// each read the settings and the entries before the other wrote: an install that read
/// "Codex on" wrote Codex's entry after the page had switched Codex off, and a register that
/// finished after the uninstall's removal left its entry behind. Both are arms now
/// (<c>RegistrationPassLockTests</c>), and
/// [the kb](../../../internals/kb/packaging/velopack.md) has the run on a real install.
/// </para>
/// <para>
/// <b>The update hook takes it too, since 2026-12-26</b>, although it registers nothing:
/// Velopack ends every process of the install once a hook has returned, and a pass that ran
/// beside the hook would be ended inside a client's start. <see cref="HookEnd"/> is the other
/// half, for the pass that begins once the hook has let go.
/// </para>
/// <para>
/// <b>Named for the install root and the data root</b>, the pair the background's pipe is
/// named for, so that a test pack never waits for the shipping install, nor one test pack for
/// another. It does not hold apart two backgrounds of one install with two data roots, which
/// follow two files of settings whatever their order.
/// </para>
/// <para>
/// <b>Never taken without a bound, and what a caller does without it is the caller's</b>: a
/// hook does its work all the same, because Velopack ends the pass it waited for once the
/// hook has returned; a start waits again; and a change on the page is refused before it is
/// written. <i>Corrected 2026-12-26 (previously "an install registers nothing and leaves it to
/// the pass it waited for and to every later start")</i>: that pass is one Setup ends.
/// </para>
/// <para>
/// <b>A holder that died leaves the lock free and may leave its RegisterAI running</b>, which is
/// started outside every job so that a client's own updater outlives it. So whoever takes the
/// lock looks for a RegisterAI of this install that still runs, holds each by its handle, and
/// waits for it within its own bound, for what is left of the
/// <see cref="ProcessBounds.RegisterAiBudget"/> a run has from its start, before it begins. One
/// that has run for longer hangs, as one left suspended does, and is not waited for. It looks every time and not only when Windows says that the last holder
/// died: Windows says so to a process that had the mutex open at that moment and to no other,
/// because a mutex nobody has open is gone, and the next one of its name is new. After that
/// nothing has to be repaired: the entries are the clients' files, RegisterAI reads each one
/// before it writes, and this pass writes what the settings say. <i>Corrected 2026-12-26
/// (previously "A holder that died hands the lock on, and nothing has to be repaired
/// first").</i>
/// </para>
/// </remarks>
internal sealed class RegistrationPassLock : IAsyncDisposable
{
    /// <summary>What every name of this lock starts with, beside <see cref="LockScopes"/>' own.</summary>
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
    /// The longest the background waits: as long as the longest hook can live, so that a
    /// background waiting for a hook outlasts it.
    /// </summary>
    public static TimeSpan BackgroundWait => ProcessBounds.VelopackUninstallHookLimit;

    /// <summary>Whether the lock is held.</summary>
    public bool Held => _hold is not null;

    /// <summary>Why the lock is not held, or <see langword="null"/> when it is.</summary>
    public string? NotHeld { get; private set; }

    /// <summary>Whether waiting again can take it: another pass held it, and nothing refused the lock itself.</summary>
    public bool MayComeFree { get; private set; }

    /// <summary>How long the caller waited for another pass or for a run one left behind; zero when it met neither.</summary>
    public TimeSpan Waited { get; private set; }

    /// <summary>
    /// Whether there was another pass: this one waited for it, or took over from one that died,
    /// whose RegisterAI may have been running still.
    /// </summary>
    /// <remarks>
    /// Such a pass may have been a hook's, which Velopack follows by ending every process of the
    /// install, so the background lets that moment pass before it begins.
    /// </remarks>
    public bool MetAnother { get; private set; }

    /// <summary>The kernel object's name for one install and one data root.</summary>
    /// <param name="installRoot">The install root.</param>
    /// <param name="dataRoot">The data root.</param>
    /// <returns>The <c>Global\</c> name.</returns>
    public static string NameFor(string installRoot, string dataRoot) =>
        $"{MutexPrefix}{RootKey.For(installRoot)}-{RootKey.For(dataRoot)}";

    /// <summary>Takes the lock, waiting for another pass for at most <paramref name="bound"/>.</summary>
    /// <param name="intent">What the pass is for, for the log.</param>
    /// <param name="installRoot">The install root.</param>
    /// <param name="dataRoot">The data root.</param>
    /// <param name="bound">How long another pass, and a RegisterAI one left behind, are waited for together; zero or less waits for none.</param>
    /// <param name="logger">Where a wait is said, before it begins.</param>
    /// <param name="clock">What says how long a RegisterAI left behind has run, or <see langword="null"/> for the system's; every wait here is a real one.</param>
    /// <param name="stopping">Ends the wait: a background that stops waits for no other process.</param>
    /// <returns>The lock, which says whether it is held. Never throws.</returns>
    /// <remarks>
    /// <b>The first try waits for nothing</b>, so a pass that meets no other spends none of its
    /// budget and logs no line. The wait itself is the owner thread's
    /// (<see cref="MachineMutex.HoldAsync"/>), and no pool worker waits for it.
    /// </remarks>
    public static async Task<RegistrationPassLock> TakeAsync(
        RegistrationIntent intent,
        string installRoot,
        string dataRoot,
        TimeSpan bound,
        ILogger logger,
        TimeProvider? clock = null,
        CancellationToken stopping = default)
    {
        ArgumentNullException.ThrowIfNull(logger);

        var taking = new RegistrationPassLock(intent, bound, logger, clock ?? TimeProvider.System, stopping);

        try
        {
            if (await taking.OpenAsync(NameFor(installRoot, dataRoot)).ConfigureAwait(false)
                && await taking.TakeOrSayWhyAsync().ConfigureAwait(false))
            {
                await taking.LetTheRunsLeftBehindEndAsync(installRoot).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // The pass's boundary: a lock that cannot be made or waited for is an answer, and neither a hook nor a start may fail for it.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            await taking.NotHeldForAsync($"the lock that keeps two set-ups of the AI apps apart could not be opened: {failure.Message}").ConfigureAwait(false);
        }

        return taking;
    }

    /// <summary>Lets the lock go, and returns once it is released.</summary>
    /// <returns>The release.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_hold is not null)
        {
            await _hold.DisposeAsync().ConfigureAwait(false);
        }

        _mutex?.Dispose();
    }

    /// <summary>Opens the kernel object, waiting while this process may not.</summary>
    /// <returns>Whether it is open.</returns>
    /// <remarks>
    /// <b>A refusal of access is another pass's lock</b>: a mutex is there only while a process
    /// has it open, and the rights on it name the sign-in that made it, so one made from another
    /// sign-in of this user, by a Setup that runs as administrator there, may refuse this
    /// process. That one was read from the rights and not run; from the same sign-in such a lock
    /// opens. It cannot be waited on, so it is asked for again until it is gone. Every other refusal, a name another kind
    /// of object has taken for one, is one a wait does not end, and is thrown.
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
            catch (UnauthorizedAccessException)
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

    /// <summary>The first try, and the wait after it when another pass holds the lock.</summary>
    /// <returns>Whether the lock is held.</returns>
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
                // The owner thread waits on until its bound and cannot be told to stop, so what
                // it takes after this is let go at once. It is a background thread, and the
                // process that is stopping does not wait for it.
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
    /// Waits, with the lock held, for each RegisterAI of this install that still runs, within
    /// what is left of the bound.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The runs of this process are left out</b>: the page reads how each client stands while
    /// a pass runs, as it did before there was a lock, and such a read changes nothing. Any
    /// other one was started by a pass that has ended without it, by an uninstall that did not
    /// wait for the lock, or by another process's read; whichever it is, it ends within
    /// RegisterAI's own budget. Which is which is told by
    /// <see cref="RegisterAiTool.HoldRunsOfOthersAsync"/>, which waits out a run of this process
    /// that is just starting or leaving, since 2026-12-28.
    /// </para>
    /// <para>
    /// <b>One that has run for longer than that hangs</b>: a RegisterAI whose starter was ended
    /// inside its start stays suspended for good, and waiting for it at every pass would hold up
    /// each start and each change on the page for nothing.
    /// </para>
    /// </remarks>
    private async Task LetTheRunsLeftBehindEndAsync(string installRoot)
    {
        var left = new List<HeldProcess>();

        try
        {
            left.AddRange(await RegisterAiTool.HoldRunsOfOthersAsync(installRoot, _stopping).ConfigureAwait(false));

            foreach (var run in left)
            {
                var started = DateTimeOffset.FromFileTime(run.CreatedFileTime);
                var itsOwn = LeftOfARunSince(started);

                if (itsOwn == TimeSpan.Zero)
                {
                    RegistrationLog.RunHangs(_logger, run.ProcessId, started, _intent);
                    continue;
                }

                var wait = Left() < itsOwn ? Left() : itsOwn;

                MetAnother = true;
                RegistrationLog.RunLeftBehind(_logger, run.ProcessId, started, _intent, wait.TotalSeconds);

                if (!await HandleWaits.WhenSignaledAsync(run, wait, _stopping).ConfigureAwait(false))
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
            // The lock is held and the entries can be followed; what is not known is whether
            // another run is at them, which the log says.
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

    /// <summary>What a run that began then has left of the longest one may take: nothing when it has had all of it, and the whole when the clock was set back since.</summary>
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

    /// <summary>Whether another pass is waited for any longer: says so once when it is, and why the lock is not held when it is not.</summary>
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

    /// <summary>Lets go of everything, and says why the lock is not held.</summary>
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
