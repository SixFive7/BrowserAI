// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using BrowserAI.Hosting;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>
/// One registration pass at a time for one install and one data root, across processes: the
/// lock the install hook, the uninstall hook and the background each hold around a pass that
/// changes the clients' entries.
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
/// [the kb](../../../kb/packaging/velopack.md) has the run on a real install.
/// </para>
/// <para>
/// <b>Named for the install root and the data root</b>, the pair the background's pipe is
/// named for, so that a test pack never waits for the shipping install, nor one test pack for
/// another. It does not hold apart two backgrounds of one install with two data roots, which
/// follow two files of settings whatever their order.
/// </para>
/// <para>
/// <b>Never taken without a bound, and what a caller does without it is the caller's</b>: an
/// install registers nothing and leaves it to the pass it waited for and to every later
/// start, an uninstall removes the entries all the same, a start waits again, and a change on
/// the page is refused before it is written.
/// </para>
/// <para>
/// <b>A holder that died hands the lock on</b> (<see cref="MutexAcquisition.AcquiredAbandoned"/>),
/// and nothing has to be repaired first: the entries are the clients' files, RegisterAI reads
/// each one before it writes, and the next pass writes what the settings say.
/// </para>
/// </remarks>
internal sealed class RegistrationPassLock : IAsyncDisposable
{
    /// <summary>What every name of this lock starts with, beside <see cref="LockScopes"/>' own.</summary>
    public const string MutexPrefix = $@"{LockScopes.GlobalPrefix}BrowserAI-Registration-";

    private readonly MachineMutex? _mutex;
    private MutexHold? _hold;

    /// <summary>One whose kernel object could not be opened, which holds nothing.</summary>
    private RegistrationPassLock(Exception failure) => NotHeld = CannotBeOpened(failure);

    /// <summary>One whose kernel object is open and not taken yet.</summary>
    private RegistrationPassLock(string name) => _mutex = MachineMutex.Create(name);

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

    /// <summary>How long the caller waited for another pass; zero when the lock was free.</summary>
    public TimeSpan Waited { get; private set; }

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
    /// <param name="bound">How long another pass is waited for; zero or less waits for none.</param>
    /// <param name="logger">Where a wait is said, before it begins.</param>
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
        CancellationToken stopping = default)
    {
        ArgumentNullException.ThrowIfNull(logger);

        var taking = For(installRoot, dataRoot);

        if (taking.NotHeld is not null)
        {
            return taking;
        }

        try
        {
            await taking.TakeOrSayWhyAsync(intent, bound, logger, stopping).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The same boundary, for a wait that failed.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            taking.NotHeld = CannotBeOpened(failure);
            taking._mutex?.Dispose();
        }

        return taking;
    }

    /// <summary>Lets the lock go, and returns once it is released.</summary>
    /// <returns>The release.</returns>
    public async ValueTask DisposeAsync()
    {
        // One that is not held let its mutex go when it said why.
        if (_hold is not null)
        {
            await _hold.DisposeAsync().ConfigureAwait(false);
            _mutex?.Dispose();
        }
    }

    /// <summary>The lock of one install and one data root, its kernel object open or refused.</summary>
    private static RegistrationPassLock For(string installRoot, string dataRoot)
    {
        try
        {
            return new(NameFor(installRoot, dataRoot));
        }
#pragma warning disable CA1031 // The pass's boundary: a lock that cannot be made is an answer, and neither a hook nor a start may fail for it.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return new(failure);
        }
    }

    private static string CannotBeOpened(Exception failure) =>
        $"the lock that keeps two set-ups of BrowserAI's clients apart could not be opened: {failure.Message}";

    /// <summary>The first try, and the wait after it when another pass holds the lock.</summary>
    private async Task TakeOrSayWhyAsync(RegistrationIntent intent, TimeSpan bound, ILogger logger, CancellationToken stopping)
    {
        var hold = await _mutex!.HoldAsync(LockScopes.NeverWaits).ConfigureAwait(false);

        if (hold.Held)
        {
            _hold = hold;
            return;
        }

        var began = Stopwatch.GetTimestamp();

        if (bound > TimeSpan.Zero && !stopping.IsCancellationRequested)
        {
            RegistrationLog.WaitingForAnotherPass(logger, intent, bound.TotalSeconds);

            var waiting = _mutex.HoldAsync(bound);

            try
            {
                hold = await waiting.WaitAsync(stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                // The owner thread waits on until its bound and cannot be told to stop, so what
                // it takes after this is let go at once. It is a background thread, and the
                // process that is stopping does not wait for it.
                _ = LetGoOnceTakenAsync(waiting);

                NotHeld = "BrowserAI is stopping";
                Waited = Stopwatch.GetElapsedTime(began);
                return;
            }
        }

        Waited = Stopwatch.GetElapsedTime(began);

        if (hold.Held)
        {
            _hold = hold;
            return;
        }

        _mutex.Dispose();

        NotHeld = string.Create(CultureInfo.InvariantCulture, $"another set-up of BrowserAI's clients was still under way in this install after {Math.Max(0, bound.TotalSeconds):0} s");
        MayComeFree = true;
    }

    /// <summary>Lets go of a hold nobody waits for any more, once its owner thread's wait has ended.</summary>
    private async Task LetGoOnceTakenAsync(Task<MutexHold> waiting)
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
            _mutex?.Dispose();
        }
    }
}
