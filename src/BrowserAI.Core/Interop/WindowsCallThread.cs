// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Interop;

/// <summary>
/// Makes one call of Windows that has no asynchronous form and may hang, on a thread of its own. A call that
/// hangs then holds that thread and none of the pool's, and it does not keep the process from ending.
/// </summary>
internal static class WindowsCallThread
{
    /// <summary>
    /// Makes the call and answers what it answered, or passes on its failure. The answer is there before the
    /// thread leaves its apartment.
    /// </summary>
    /// <param name="apartment">The apartment that the call needs: single-threaded for the shell and a message box, multithreaded for the rest.</param>
    /// <param name="name">The thread's name.</param>
    /// <param name="call">The call.</param>
    public static Task<T> RunAsync<T>(ApartmentState apartment, string name, Func<T> call)
    {
        ArgumentNullException.ThrowIfNull(call);

        var answered = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var single = apartment is ApartmentState.STA;

        var thread = new Thread(() =>
        {
            // S_OK and S_FALSE both count a join that has to be undone. The changed-mode answer joined nothing.
            var joined = !single && TaskSchedulerInterop.CoInitializeEx(0, TaskSchedulerInterop.MultiThreaded) >= 0;

            try
            {
                _ = answered.TrySetResult(call());
            }
#pragma warning disable CA1031 // The thread's boundary: the failure goes to the caller, who awaits it.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                _ = answered.TrySetException(failure);
            }
            finally
            {
                if (joined)
                {
                    TaskSchedulerInterop.CoUninitialize();
                }
            }
        })
        {
            IsBackground = true,
            Name = name,
        };

        if (single)
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();
        return answered.Task;
    }
}
