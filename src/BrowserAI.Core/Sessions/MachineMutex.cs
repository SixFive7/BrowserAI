// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>How a wait on a <see cref="MachineMutex"/> ended.</summary>
internal enum MutexAcquisition
{
    /// <summary>The timeout passed and somebody else still holds it.</summary>
    NotAcquired,

    /// <summary>Held, by the hold's own thread. Dispose the hold to release it.</summary>
    Acquired,

    /// <summary>
    /// Held, and the previous holder died without releasing it, so what that holder was writing may
    /// be torn. A value of its own, because Windows gives no other warning of that.
    /// </summary>
    AcquiredAbandoned,
}

/// <summary>A machine-wide named mutex, <c>Global\</c> only, with no fallback.</summary>
/// <remarks>
/// <para>
/// When the object cannot be created there is no lock, and so no session: <see cref="Create"/>
/// throws and never tries <c>Local\</c>, which would give two logon sessions two locks for one
/// directory.
/// </para>
/// <para>
/// Windows lets only the thread that took a mutex release it, and code after an <c>await</c> can
/// run on another one. So <see cref="HoldAsync"/> gives each hold a thread of its own, and the
/// code inside the hold may await what it likes.
/// </para>
/// </remarks>
internal sealed class MachineMutex : IDisposable
{
    private readonly Mutex _mutex;

    private MachineMutex(Mutex mutex, string name)
    {
        _mutex = mutex;
        Name = name;
    }

    /// <summary>The kernel object's name.</summary>
    public string Name { get; }

    /// <summary>
    /// The timeout the last <see cref="HoldAsync"/> was handed, or <see langword="null"/>. A test
    /// reads it to see that a call was not allowed to wait, which elapsed time cannot show on a busy
    /// machine.
    /// </summary>
    public TimeSpan? LastAcquireTimeout { get; private set; }

    /// <summary>Creates or opens the named mutex.</summary>
    /// <param name="name">A <c>Global\</c>-prefixed name.</param>
    /// <returns>The mutex.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not <c>Global\</c> prefixed.</exception>
    /// <exception cref="UnauthorizedAccessException">An object of that name exists and this token cannot open it.</exception>
    /// <exception cref="WaitHandleCannotBeOpenedException">The name is taken by a different kind of object.</exception>
    /// <exception cref="IOException">The object manager refused the name.</exception>
    /// <exception cref="NotSupportedException">The name cannot be created on this platform.</exception>
    public static MachineMutex Create(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (!name.StartsWith(LockScopes.GlobalPrefix, StringComparison.Ordinal))
        {
            // A programming error, so another type than the failures a caller reports as a blocker.
            throw new ArgumentException(
                $"'{name}' is not a Global\\ name. Every named object BrowserAI creates is machine-wide; there is no Local\\ fallback and adding one would silently give two logon sessions two different locks for one directory.",
                nameof(name));
        }

        var mutex = new Mutex(initiallyOwned: false, name, out _);

        try
        {
            return new MachineMutex(mutex, name);
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Takes the mutex on a thread of its own, for at most <paramref name="timeout"/>, and holds it
    /// there until the hold is disposed.
    /// </summary>
    /// <param name="timeout">
    /// <see cref="LockScopes.NeverWaits"/> for anything a caller can reason about, or a bounded wait
    /// such as <see cref="LockScopes.PerDirectoryGate"/>.
    /// </param>
    /// <returns>The hold, which says whether it was acquired and whether it was abandoned.</returns>
    public Task<MutexHold> HoldAsync(TimeSpan timeout)
    {
        // Before the wait, so it is set on every path out of this method.
        LastAcquireTimeout = timeout;

        return MutexHold.TakeAsync(_mutex, timeout, Name);
    }

    /// <inheritdoc />
    public void Dispose() => _mutex.Dispose();
}

/// <summary>A machine-wide mutex held by a thread of its own until this is disposed.</summary>
/// <remarks>
/// <see cref="DisposeAsync"/> returns once the mutex is released, so what follows the hold runs
/// after that. A hold that was not acquired holds nothing.
/// </remarks>
internal sealed class MutexHold : IAsyncDisposable
{
    private readonly ManualResetEvent? _release;
    private readonly Task _released;
    private int _disposed;

    private MutexHold(MutexAcquisition acquisition, ManualResetEvent? release, Task released)
    {
        Acquisition = acquisition;
        _release = release;
        _released = released;
    }

    /// <summary>How the wait for the mutex ended.</summary>
    public MutexAcquisition Acquisition { get; }

    /// <summary>Whether the mutex is held, abandoned by its last holder or not.</summary>
    public bool Held => Acquisition is not MutexAcquisition.NotAcquired;

    /// <summary>Starts the owner thread and returns once its wait for the mutex has ended.</summary>
    internal static async Task<MutexHold> TakeAsync(Mutex mutex, TimeSpan timeout, string name)
    {
        var acquired = new TaskCompletionSource<MutexAcquisition>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEvent(initialState: false);

        var owner = new Thread(() =>
        {
            MutexAcquisition acquisition;

            try
            {
#pragma warning disable RS0030 // Only the thread that took a Win32 mutex can release it, so its own thread waits for it.
                acquisition = mutex.WaitOne(timeout) ? MutexAcquisition.Acquired : MutexAcquisition.NotAcquired;
#pragma warning restore RS0030
            }
            catch (AbandonedMutexException)
            {
                // The wait succeeded: this thread owns the mutex and has to release it like any other.
                acquisition = MutexAcquisition.AcquiredAbandoned;
            }
#pragma warning disable CA1031 // The owner thread's boundary: the failure goes to the caller, who awaits it.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                _ = acquired.TrySetException(failure);
                _ = released.TrySetResult();
                return;
            }

            _ = acquired.TrySetResult(acquisition);

            if (acquisition is MutexAcquisition.NotAcquired)
            {
                _ = released.TrySetResult();
                return;
            }

            try
            {
#pragma warning disable RS0030 // Only the thread that took the mutex can release it, so it waits for the hold to end.
                _ = release.WaitOne();
#pragma warning restore RS0030

                mutex.ReleaseMutex();
                _ = released.TrySetResult();
            }
#pragma warning disable CA1031 // The owner thread's boundary: the failure goes to whoever ends the hold, who awaits it.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                // A mutex disposed under its hold refuses the release. Not caught, that would end the process.
                // The thread ends here, and Windows hands the mutex to the next waiter as abandoned.
                _ = released.TrySetException(failure);
            }
        })
        {
            IsBackground = true,
            Name = $"BrowserAI mutex owner {name}",
        };

        owner.Start();

        try
        {
            var acquisition = await acquired.Task.ConfigureAwait(false);

            if (acquisition is MutexAcquisition.NotAcquired)
            {
                release.Dispose();
                return new MutexHold(acquisition, null, Task.CompletedTask);
            }

            return new MutexHold(acquisition, release, released.Task);
        }
        catch
        {
            release.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Asks the owner thread to release the mutex, and returns once it has. Throws when the
    /// <see cref="MachineMutex"/> was disposed before its hold, which is the caller's mistake.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0 || _release is null)
        {
            return;
        }

        _ = _release.Set();

        try
        {
            await _released.ConfigureAwait(false);
        }
        finally
        {
            _release.Dispose();
        }
    }
}
