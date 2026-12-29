// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Interop;

namespace BrowserAI.Background;

/// <summary>How asking the background to stop came out.</summary>
internal enum BackgroundStopOutcome
{
    /// <summary>No background serves the pipe: nothing to stop.</summary>
    NoneRunning,

    /// <summary>It was asked, and it ended within the bound.</summary>
    Ended,

    /// <summary>
    /// It was asked, and its record named no process to wait for or could not be read in time, so nothing says whether
    /// it ended.
    /// </summary>
    NotWaitedFor,

    /// <summary>It was asked, and it had not ended when the bound ran out.</summary>
    StillRunning,

    /// <summary>
    /// It refused or did not answer, which includes a pipe whose places all stayed taken. Or its record could not be
    /// read in time.
    /// </summary>
    NotAsked,
}

/// <summary>
/// The uninstall hook's stop: asks the background through its pipe to close every session and end,
/// and waits for it.
/// </summary>
/// <remarks>
/// <para>
/// Never use the logon task's End command for this: it terminates the process about a second after
/// closing its windows, with exit code <c>0x42B</c>, and every browser then dies with its job,
/// without a clean close.
/// </para>
/// <para>
/// One bound covers the whole stop: a look at the record, a free place on the pipe, the answer, a
/// second look and the background's end. With a bound for each, or with none for a disk that does not
/// answer, the hook could go past the 60 s after which Velopack ends it.
/// </para>
/// </remarks>
internal static class BackgroundStop
{
    /// <summary>
    /// How long the uninstall hook waits for the whole stop: within Velopack's 60 s for the hook, with
    /// room for the rest of the hook.
    /// </summary>
    public static TimeSpan Bound { get; } = ProcessBounds.BackgroundStopBound;

    /// <summary>Asks the background to stop and waits for it to end.</summary>
    /// <param name="pipeName">The background's pipe.</param>
    /// <param name="recordPath">Its record, which names the process to wait for.</param>
    /// <param name="bound">How long all of it may take together.</param>
    /// <param name="clock">The clock the bound runs on, or <see langword="null"/> for the PC's own.</param>
    /// <returns>How it came out, and a sentence for the log.</returns>
    public static async Task<(BackgroundStopOutcome Outcome, string Detail)> AskAndWaitAsync(string pipeName, string recordPath, TimeSpan bound, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(recordPath);

        var time = clock ?? TimeProvider.System;
        var started = time.GetTimestamp();
        using var over = new CancellationTokenSource(bound, time);

        var (inTime, record) = await ReadInTimeAsync(recordPath, over.Token).ConfigureAwait(false);

        if (!inTime)
        {
            return (BackgroundStopOutcome.NotAsked, string.Create(CultureInfo.InvariantCulture, $"BrowserAI's background was not asked to stop, because its record could not be read within {bound.TotalSeconds:0} s."));
        }

        // Held before it is asked, so that the process waited for is the one that was asked, and never a
        // later one that took its pid.
        using var before = Hold(record);

        var answer = await BackgroundClient.AskAsync(pipeName, BackgroundPipe.Stop, null, bound, rest: left(), clock: time).ConfigureAwait(false);

        if (answer.Outcome is BackgroundAnswerOutcome.NoBackground)
        {
            return (BackgroundStopOutcome.NoneRunning, "No BrowserAI background was running, so none was stopped.");
        }

        if (answer.Outcome is not BackgroundAnswerOutcome.Answered)
        {
            return (BackgroundStopOutcome.NotAsked, $"BrowserAI's background could not be asked to stop: {answer.Sentence}");
        }

        // Another background can have taken the pipe since the record was read. It is the one that was asked, and it
        // has written itself into the record before it answered.
        var isTheOneBefore = before is not null && before.ProcessId == answer.ServerProcessId;

        (inTime, record) = isTheOneBefore ? (true, null) : await ReadInTimeAsync(recordPath, over.Token).ConfigureAwait(false);

        if (!inTime)
        {
            return (BackgroundStopOutcome.NotWaitedFor, string.Create(CultureInfo.InvariantCulture, $"BrowserAI's background was asked to stop; its record could not be read within {bound.TotalSeconds:0} s, so nothing waited for it to end."));
        }

        using var next = isTheOneBefore ? null : Hold(record);

        if ((next ?? before) is not { } held || held.ProcessId != answer.ServerProcessId)
        {
            return (BackgroundStopOutcome.NotWaitedFor, "BrowserAI's background was asked to stop; its record named no process to wait for.");
        }

        return await HandleWaits.WhenSignaledAsync(held, left(), time, CancellationToken.None).ConfigureAwait(false)
            ? (BackgroundStopOutcome.Ended, $"BrowserAI's background, pid {held.ProcessId}, closed its sessions and ended.")
            : (BackgroundStopOutcome.StillRunning, string.Create(CultureInfo.InvariantCulture, $"BrowserAI's background, pid {held.ProcessId}, was asked to stop and was still closing its sessions after {bound.TotalSeconds:0} s, when the hook moved on."));

        TimeSpan left() => bound - time.GetElapsedTime(started);
    }

    /// <summary>What the record says, when the disk gives it before the bound is over.</summary>
    /// <remarks>Read on the pool, because opening a file waits for the disk as well. A read that is given up holds nothing.</remarks>
    private static async Task<(bool InTime, BackgroundRecordState? Record)> ReadInTimeAsync(string recordPath, CancellationToken over)
    {
        try
        {
            return (true, await Task.Run(() => BackgroundRecord.ReadAsync(recordPath), CancellationToken.None).WaitAsync(over).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (over.IsCancellationRequested)
        {
            return (false, null);
        }
    }

    /// <summary>The background that a record names, held to be waited on, or <see langword="null"/> when it names none that runs.</summary>
    private static HeldProcess? Hold(BackgroundRecordState? record) =>
        record is { Ended: null } ? BrowserProcesses.Hold(record.ProcessId, record.CreatedFileTime) : null;
}
