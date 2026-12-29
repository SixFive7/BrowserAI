// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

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
    /// It was asked, and its record named no process to wait for, so nothing says whether it ended.
    /// </summary>
    NotWaitedFor,

    /// <summary>It was asked, and it had not ended when the bound ran out.</summary>
    StillRunning,

    /// <summary>It refused or did not answer, which includes a pipe whose places all stayed taken.</summary>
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
/// One bound covers the whole stop: a free place on the pipe, the answer and the background's end.
/// With a bound for each, a slow background could hold the hook past the 60 s after which Velopack
/// ends it.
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
    /// <param name="bound">How long to wait, for the answer and the end together.</param>
    /// <param name="clock">The clock the bound runs on, or <see langword="null"/> for the PC's own.</param>
    /// <returns>How it came out, and a sentence for the log.</returns>
    public static async Task<(BackgroundStopOutcome Outcome, string Detail)> AskAndWaitAsync(string pipeName, string recordPath, TimeSpan bound, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(recordPath);

        var time = clock ?? TimeProvider.System;
        var started = time.GetTimestamp();

        // Held before it is asked, so that the process waited for is the one that was asked, and never a
        // later one that took its pid.
        using var before = await HoldTheRecordedAsync(recordPath).ConfigureAwait(false);

        var answer = await BackgroundClient.AskAsync(pipeName, BackgroundPipe.Stop, null, bound, clock: time).ConfigureAwait(false);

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
        using var next = before is not null && before.ProcessId == answer.ServerProcessId ? null : await HoldTheRecordedAsync(recordPath).ConfigureAwait(false);

        if ((next ?? before) is not { } held || held.ProcessId != answer.ServerProcessId)
        {
            return (BackgroundStopOutcome.NotWaitedFor, "BrowserAI's background was asked to stop; its record named no process to wait for.");
        }

        var left = bound - time.GetElapsedTime(started);

        return await HandleWaits.WhenSignaledAsync(held, left, time, CancellationToken.None).ConfigureAwait(false)
            ? (BackgroundStopOutcome.Ended, $"BrowserAI's background, pid {held.ProcessId}, closed its sessions and ended.")

            : (BackgroundStopOutcome.StillRunning, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"BrowserAI's background, pid {held.ProcessId}, was asked to stop and was still closing its sessions after {bound.TotalSeconds:0} s, when the hook moved on."));
    }

    /// <summary>The background that a record names, held to be waited on, or <see langword="null"/> when it names none that runs.</summary>
    private static async Task<HeldProcess?> HoldTheRecordedAsync(string recordPath) =>
        await BackgroundRecord.ReadAsync(recordPath).ConfigureAwait(false) is { Ended: null } record
            ? BrowserProcesses.Hold(record.ProcessId, record.CreatedFileTime)
            : null;
}
