// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Interop;

namespace BrowserAI.Updates;

/// <summary>
/// The calls to Windows' notification platform: one at a time, each on a thread of its own in the
/// multithreaded apartment, and each awaited for a bound.
/// </summary>
/// <remarks>
/// The platform has no asynchronous form, and a call can hang. It then holds its thread and no pool
/// worker, and it keeps its turn until it has come back. So there is never more than one such thread,
/// and no call overtakes one that was made before it.
/// </remarks>
/// <param name="bound">How long a caller waits for its turn, and then for its answer.</param>
/// <param name="start">
/// Starts a call where it may hang, or <see langword="null"/> for a thread of its own. A test hands
/// one that starts the call later.
/// </param>
internal sealed class ToastCalls(TimeSpan bound, Action<Action>? start = null) : IDisposable
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Action<Action> _start = start ?? OnAThreadOfItsOwn;

    /// <summary>Runs one call in its turn, and awaits it.</summary>
    /// <param name="call">The call.</param>
    /// <param name="undo">
    /// Takes back what the call did, when it came back only after its caller had been told that it had
    /// failed; or <see langword="null"/>.
    /// </param>
    /// <exception cref="TimeoutException">Windows did not answer in time, this call or the one before it.</exception>
    public async Task<T> RunAsync<T>(Func<T> call, Action? undo = null)
    {
        ArgumentNullException.ThrowIfNull(call);

        if (!await _turn.WaitAsync(bound).ConfigureAwait(false))
        {
            throw TooLate("has still not answered an earlier toast call");
        }

        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        _start(() =>
        {
            try
            {
                if (!answer.TrySetResult(call()))
                {
                    undo?.Invoke();
                }
            }
#pragma warning disable CA1031 // Handed to the caller, who records it. One that no longer waits has recorded that already.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                _ = answer.TrySetException(failure);
            }
            finally
            {
                Leave();
            }
        });

        using var limit = new CancellationTokenSource(bound);
        using var expired = limit.Token.Register(() => answer.TrySetException(TooLate("did not answer a toast call")));

        return await answer.Task.ConfigureAwait(false);
    }

    /// <summary>Takes no further call. One that is still in Windows finishes on its own.</summary>
    public void Dispose() => _turn.Dispose();

    private static void OnAThreadOfItsOwn(Action call)
    {
        var thread = new Thread(() =>
        {
            var joined = TaskSchedulerInterop.CoInitializeEx(0, TaskSchedulerInterop.MultiThreaded);

            call();

            // Only a join that took leaves; a changed-mode answer joined nothing.
            if (joined >= 0)
            {
                TaskSchedulerInterop.CoUninitialize();
            }
        })
        {
            IsBackground = true,
            Name = "BrowserAI toasts",
        };

        thread.Start();
    }

    private TimeoutException TooLate(string what) =>
        new(string.Create(CultureInfo.InvariantCulture, $"Windows {what} within {bound.TotalSeconds:0.###} s."));

    private void Leave()
    {
        try
        {
            _ = _turn.Release();
        }
        catch (ObjectDisposedException)
        {
            // Disposed while this call was in Windows: no call is left to take a turn.
        }
    }
}
