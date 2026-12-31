// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Background;

/// <summary>
/// The end of a background: what asks for it, what Windows is made to wait for, and which end its record names. It
/// writes the start into that record too, because a start that is written late must not undo an end.
/// </summary>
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
    private RecordedEnd? _end;
    private int _toldByWindows;

    /// <summary>Fires once the background is to stop, for whatever reason.</summary>
    public CancellationToken Stopping => _stopping.Token;

    /// <summary>Asks for the end.</summary>
    public void Stop() => _stopping.Cancel();

    /// <summary>Asks for the end, and runs nothing that waits for it inside this call.</summary>
    public Task StopAsync() => _stopping.CancelAsync();

    /// <summary>What still sees to it that the record tells of this start, or a task that has ended. It never throws.</summary>
    internal Task LateStart { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Writes the start into the record. While another program holds that file the background serves without a record
    /// and goes on trying, because an end that no record names is a crash that nobody can explain. It looks once more as
    /// well when it wrote without the record's lock, because a relay that had it can have put the record before this one back.
    /// </summary>
    /// <param name="build">The version that runs.</param>
    /// <param name="image">Its executable.</param>
    /// <param name="startedAt">When it started.</param>
    /// <param name="patience">How long the first try waits. Only a test gives another time than <see cref="BackgroundRecord.WriteBound"/>.</param>
    /// <returns>Completes once the record is written or has failed once.</returns>
    public async Task RecordTheStartAsync(string build, string image, DateTimeOffset startedAt, TimeSpan? patience = null)
    {
        try
        {
            if (await BackgroundRecord.StartedAsync(recordPath, build, image, startedAt, patience).ConfigureAwait(false) is { Locked: true })
            {
                return;
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            BackgroundLog.RecordNotWritten(logger, recordPath, failure.Message);
        }

        LateStart = RecordTheStartLateAsync(build, image, startedAt);
    }

    /// <summary>Looks at the record, and writes the start into it where it is not there, until that is done or the background stops.</summary>
    private async Task RecordTheStartLateAsync(string build, string image, DateTimeOffset startedAt)
    {
        bool? written;

        try
        {
            do
            {
                await Task.Delay(ProcessBounds.BackgroundRecordLateRetry, clock, _stopping.Token).ConfigureAwait(false);
                written = await BackgroundRecord.StartedLateAsync(recordPath, build, image, startedAt, () => Volatile.Read(ref _end) is not null).ConfigureAwait(false);
            }
            while (written is null);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (written is false)
        {
            return;
        }

        BackgroundLog.RecordWrittenLate(logger, recordPath);

        // An end that waited its whole time for this write went on without the lock and found no record of this process.
        if (Volatile.Read(ref _end) is { } end)
        {
            _ = await BackgroundRecord.EndedCleanlyAsync(recordPath, end.How, end.At).ConfigureAwait(false);
        }
    }

    /// <summary>Writes a clean end into the record. No start is written over it afterwards.</summary>
    /// <param name="how">How the background ends.</param>
    /// <returns>Whether the record names that end now.</returns>
    public async Task<bool> RecordTheEndAsync(BackgroundEnd how)
    {
        var end = new RecordedEnd(how, clock.GetUtcNow());

        // Before the record is asked for: a late start looks at this under the record's lock.
        Volatile.Write(ref _end, end);

        return await BackgroundRecord.EndedCleanlyAsync(recordPath, end.How, end.At).ConfigureAwait(false);
    }

    /// <summary>Creates the hidden window through which Windows tells of an end. The start has to be recorded before, or to have failed once.</summary>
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

            var recorded = await RecordTheEndAsync(signsOut ? BackgroundEnd.SessionEnding : BackgroundEnd.EndCommand).ConfigureAwait(false);
            var why = signsOut
                ? "the session is ending, for a sign-out or a shutdown"
                : "its window was asked to close, by the Task Scheduler's End, by schtasks /end or by another program";

            if (recorded)
            {
                BackgroundLog.EndingBecause(logger, why);
            }
            else
            {
                BackgroundLog.EndNotRecorded(logger, why, recordPath);
            }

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
            _ = await RecordTheEndAsync(BackgroundEnd.Stopped).ConfigureAwait(false);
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

        // A background that failed was never asked to stop, and a start that is still to be written waits for that.
        await _stopping.CancelAsync().ConfigureAwait(false);
        await LateStart.ConfigureAwait(false);

        _stopping.Dispose();
    }

    /// <summary>A clean end that the record is to name.</summary>
    /// <param name="How">How the background ends.</param>
    /// <param name="At">When.</param>
    private sealed record RecordedEnd(BackgroundEnd How, DateTimeOffset At);
}
