// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Interop;

/// <summary>
/// Waits on a kernel object without blocking a thread: the thread pool's wait thread watches the
/// handle.
/// </summary>
/// <remarks>
/// <para>
/// Never for a mutex. A satisfied wait takes the mutex for the thread that waited, here the pool's
/// wait thread, which cannot release it. <c>Sessions.MachineMutex</c> holds its mutex on a thread
/// of its own for that reason.
/// </para>
/// <para>
/// Disposing the handle during a wait is safe, because the registration holds a reference on it.
/// </para>
/// </remarks>
internal static class HandleWaits
{
    /// <summary>Whether a handle is signalled within a bound.</summary>
    /// <param name="handle">A process, an event or a waitable timer. Never a mutex.</param>
    /// <param name="timeout">How long to wait, or <see cref="Timeout.InfiniteTimeSpan"/> for no bound.</param>
    /// <param name="cancellationToken">
    /// Ends the wait early, with <see cref="OperationCanceledException"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when it was signalled, <see langword="false"/> when the bound ran out
    /// first.
    /// </returns>
    public static async Task<bool> WhenSignaledAsync(WaitHandle handle, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handle);
        cancellationToken.ThrowIfCancellationRequested();

        var signaled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ThreadPool.RegisterWaitForSingleObject(
            handle,
            static (state, timedOut) => ((TaskCompletionSource<bool>)state!).TrySetResult(!timedOut),
            signaled,
            timeout,
            executeOnlyOnce: true);

        try
        {
            await using (cancellationToken.Register(static (state, token) => ((TaskCompletionSource<bool>)state!).TrySetCanceled(token), signaled).ConfigureAwait(false))
            {
                return await signaled.Task.ConfigureAwait(false);
            }
        }
        finally
        {
            _ = registration.Unregister(null);
        }
    }

    /// <summary>Whether a handle is signalled within a bound that runs on <paramref name="clock"/>.</summary>
    /// <param name="handle">A process, an event or a waitable timer. Never a mutex.</param>
    /// <param name="timeout">How long to wait on that clock. Zero or less looks once.</param>
    /// <param name="clock">The clock of the caller, which a test can move.</param>
    /// <param name="cancellationToken">
    /// Ends the wait early, with <see cref="OperationCanceledException"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when it was signalled, <see langword="false"/> when the bound ran out
    /// first.
    /// </returns>
    public static async Task<bool> WhenSignaledAsync(WaitHandle handle, TimeSpan timeout, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await WhenSignaledAsync(handle, TimeSpan.Zero, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        if (timeout <= TimeSpan.Zero)
        {
            return false;
        }

        using var over = new CancellationTokenSource(timeout, clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(over.Token, cancellationToken);

        try
        {
            return await WhenSignaledAsync(handle, Timeout.InfiniteTimeSpan, either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
