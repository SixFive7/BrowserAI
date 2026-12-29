// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Coordination;
using BrowserAI.Interop;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Background;

/// <summary>The end of a background: what asks for it, what Windows is made to wait for, and which end its record names.</summary>
/// <remarks>
/// <para>
/// A background that Windows tells to end does end, whoever sent the message. The Task Scheduler and a
/// sign-out terminate the process themselves; <c>taskkill</c> without <c>/F</c> and an installer that
/// needs a file ask and wait. One that ran on after it had recorded its end would leave a later crash
/// unnamed.
/// </para>
/// <para>
/// The hidden window stays until every session is closed, so that a sign-out during a stop still waits for
/// the browsers that the stop is closing.
/// </para>
/// </remarks>
/// <param name="recordPath">The background's record.</param>
/// <param name="closeForTheSignOut">Closes every session it still holds, because the person signs out.</param>
/// <param name="state">What the background is doing.</param>
/// <param name="clock">The clock the record's times come from.</param>
/// <param name="logger">Where it reports.</param>
internal sealed class BackgroundEnding(string recordPath, Func<Task> closeForTheSignOut, Func<BackgroundState> state, TimeProvider clock, ILogger logger) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private SessionEndWindow? _window;
    private int _toldByWindows;

    /// <summary>Fires once the background is to stop, for whatever reason.</summary>
    public CancellationToken Stopping => _stopping.Token;

    /// <summary>Asks for the end.</summary>
    public void Stop() => _stopping.Cancel();

    /// <summary>Asks for the end, and runs nothing that waits for it inside this call.</summary>
    public Task StopAsync() => _stopping.CancelAsync();

    /// <summary>Creates the hidden window through which Windows tells of an end. The record has to be written before.</summary>
    /// <returns>Completes once the window exists.</returns>
    public async Task ListenAsync() => _window = await SessionEndWindow.CreateAsync(ToldAsync).ConfigureAwait(false);

    /// <summary>Records the end Windows told of, closes the browsers at a sign-out, and asks for the background's end.</summary>
    /// <remarks>
    /// Windows waits for this and ends the process after it: about five seconds at a sign-out, about one after
    /// the Task Scheduler's End, which is too short to close anything first.
    /// </remarks>
    /// <param name="notice">What Windows told.</param>
    /// <returns>Completes once the process may end.</returns>
    internal async Task ToldAsync(SessionEndNotice notice)
    {
        var signsOut = notice is SessionEndNotice.SessionEnding;

        var othersClose = false;

        _ = Interlocked.Exchange(ref _toldByWindows, 1);

        try
        {
            // Started before the record is written, because that write can wait for a large folder that is being
            // deleted. A browser that is still open when the process ends is killed, which can lose up to 30 s
            // of cookies.
            var closing = signsOut ? closeForTheSignOut() : Task.CompletedTask;

            // A stop or an update has taken the sessions it closes, so the close above does not wait for them.
            othersClose = _stopping.IsCancellationRequested || state() is not BackgroundState.Serving;

            _ = await BackgroundRecord.EndedCleanlyAsync(recordPath, signsOut ? BackgroundEnd.SessionEnding : BackgroundEnd.EndCommand, clock.GetUtcNow()).ConfigureAwait(false);

            BackgroundLog.EndingBecause(
                logger,
                signsOut
                    ? "the session is ending, for a sign-out or a shutdown"
                    : "its window was asked to close, by the Task Scheduler's End, by schtasks /end or by another program");

            await closing.ConfigureAwait(false);
        }
        finally
        {
            await _stopping.CancelAsync().ConfigureAwait(false);
        }

        if (signsOut && othersClose)
        {
            await _closed.Task.ConfigureAwait(false);
        }
    }

    /// <summary>Every session is closed: whoever waited for that goes on, and a stop is recorded.</summary>
    /// <param name="stopped">Whether the background served and was stopped, so that its record is to say so.</param>
    /// <returns>Completes once the record is written.</returns>
    public async Task EverySessionIsClosedAsync(bool stopped)
    {
        _ = _closed.TrySetResult();

        // An end that Windows told of is in the record already.
        if (stopped && Volatile.Read(ref _toldByWindows) is 0)
        {
            _ = await BackgroundRecord.EndedCleanlyAsync(recordPath, BackgroundEnd.Stopped, clock.GetUtcNow()).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _ = _closed.TrySetResult();

        if (_window is { } window)
        {
            await window.DisposeAsync().ConfigureAwait(false);
        }

        _stopping.Dispose();
    }
}
