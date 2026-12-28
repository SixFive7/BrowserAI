// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using BrowserAI.Coordination;
using BrowserAI.Interop;
using BrowserAI.Registration;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Relay;

/// <summary>
/// How a relay in production reaches its background, and how it reads why there is
/// none: the pipe, the background's record, this install's updater and the task.
/// </summary>
/// <remarks>
/// <para>
/// <b>It only looks</b> (S a and R, RESOLUTIONS 9): it opens the pipe's client end,
/// reads a file, reads the process table by full image path and asks the Task
/// Scheduler about one task without changing it. Nothing here starts, registers or
/// ends anything.
/// </para>
/// <para>
/// <b>The order of <see cref="ExplainAsync"/> is the order in which a reason outranks
/// another.</b> An updater running from this install comes first, because a relay
/// that started during an install is answered with the update sentence whatever else
/// is true (U2). Then the background's record: a root it refused is said as the
/// refusal (9 a, added 2026-10-10); a background that is still alive and has not
/// opened its pipe is starting; one that is gone with no clean end recorded crashed
/// (R), unless Windows has started since it did, which says that it ended with the PC and
/// is read as no background at all (2026-12-28). Then a build that is not installed, which
/// nothing will ever start a background for (D11 a). Last, the task, read and never
/// repaired (D12 b).
/// </para>
/// <para>
/// <b>It holds the background it connected to</b>, by a handle opened while the pipe
/// was connected and its pid therefore still the background's, so that when the pipe
/// closes it can read the exit code and write it into the record: the code a crash
/// that wrote nothing still leaves (the design's "Where the reason can be found").
/// </para>
/// </remarks>
internal sealed partial class BackgroundFinder : IBackgroundFinder, IDisposable
{
    /// <summary>
    /// How long one look waits while every instance of the pipe is busy: a hang
    /// detector on a look that the engine repeats anyway.
    /// </summary>
    public static TimeSpan BusyBound { get; } = ProcessBounds.BackgroundBusyBound;

    /// <summary>
    /// How long <see cref="ExplainAsync"/> waits for a background whose pipe has closed to
    /// finish exiting, so its exit code can be read: a hang detector, since a pipe
    /// closes as its process ends.
    /// </summary>
    public static TimeSpan ExitBound { get; } = ProcessBounds.BackgroundExitBound;

    private readonly BackgroundFinderSettings _settings;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();

    private HeldProcess? _background;

    /// <summary>Creates the finder.</summary>
    /// <param name="settings">What it looks for, and where.</param>
    /// <param name="logger">Where it reports what it could not read.</param>
    public BackgroundFinder(BackgroundFinderSettings settings, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        _settings = settings;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<Stream?> TryConnectAsync(CancellationToken cancellationToken) =>
        await ConnectAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<BackgroundAbsence> ExplainAsync(int? lastBackgroundPid)
    {
        await RecordWhatTheLastBackgroundLeftAsync(lastBackgroundPid).ConfigureAwait(false);

        // 21, 2026-10-10: a shipping copy outside the standard folder set nothing up, and
        // nothing that happens later changes where it is, so it is said before anything.
        if (_settings.NotSetUp is { } notSetUp)
        {
            return new BackgroundAbsence.RootRefused(notSetUp, _settings.LogPath);
        }

        if (_settings.InstallRoot is { } installRoot && UpdaterRuns(installRoot))
        {
            return new BackgroundAbsence.UpdateInstalling();
        }

        var record = await BackgroundRecord.ReadAsync(_settings.RecordPath).ConfigureAwait(false);

        if (record is { Ended: BackgroundEnd.Refused })
        {
            // 9 a, 2026-10-10: a refused root is a setting to change, never a crash, and
            // every start meets it again until it is changed, so it is said at once.
            return new BackgroundAbsence.RootRefused(record.Refusal, _settings.LogPath);
        }

        if (record is { Ended: BackgroundEnd.Unrecognised })
        {
            // 23.3 b, 2026-10-10: an end this build cannot read is judged by who wrote the
            // record. This same version writing it is a bug; another version is an update
            // or a downgrade. Corrected that day (previously such an end read as a clean
            // one and fell through to the task below).
            return new BackgroundAbsence.UnreadableEnd(
                record.Build,
                string.Equals(record.Build, _settings.Build, StringComparison.Ordinal),
                record.EndedAt ?? _settings.Clock.GetUtcNow(),
                _settings.LogPath);
        }

        if (record is { Ended: null })
        {
            if (ProcessLiveness.IsAlive(record.ProcessId, record.CreatedFileTime))
            {
                // Its age decides whether a person is asked to end it (250, 2026-12-28).
                return new BackgroundAbsence.Starting(record.ProcessId, DateTimeOffset.FromFileTime(record.CreatedFileTime));
            }

            // ⚠️ A background from before Windows last started ended with the PC at the latest,
            // and the sign-in task starts the next one, so the calls of this moment are held
            // for it as after any sign-in. Corrected 2026-12-28 (previously a crash as well):
            // after a power cut the first calls were told that BrowserAI had crashed, at the
            // moment of the look, and that only a person could start it again.
            if (record.CreatedFileTime >= _settings.WindowsStartedAt().ToFileTime())
            {
                // Gone, with no clean end recorded: a crash under R. A relay that held it
                // has written when it went and its exit code; with neither, the first
                // relay that finds it gone writes the moment it found that, so every relay
                // names the same time.
                var at = record.ExitedAt ?? await FoundGoneAsync(record).ConfigureAwait(false);
                return new BackgroundAbsence.Crashed(at, record.ExitCode, _settings.LogPath);
            }
        }

        if (_settings.InstallRoot is null)
        {
            return new BackgroundAbsence.NotInstalled(_settings.Executable, _settings.DataRoot);
        }

        // Installed, with no pack id to name its task by: a Start Menu start runs nothing
        // here (PersonStart's 6112), and a reinstall registers the task. Corrected
        // 2026-10-10, round 2 of the texts review, #140 (previously TaskState.Unknown,
        // whose answer sent the person to the Start Menu).
        if (_settings.TaskName is not { Length: > 0 } taskName)
        {
            return new BackgroundAbsence.NotRunning(TaskState.Unnamed, string.Empty, null);
        }

        var reading = await _settings.ReadTask(taskName).ConfigureAwait(false);

        return new BackgroundAbsence.NotRunning(
            reading.State switch
            {
                ScheduledTaskState.Ready => TaskState.Ready,
                ScheduledTaskState.Disabled => TaskState.Disabled,
                ScheduledTaskState.Missing => TaskState.Missing,
                _ => TaskState.Unknown,
            },
            taskName,
            reading.Detail);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _background?.Dispose();
            _background = null;
        }
    }

    /// <summary>Opens the pipe, waiting out a busy one within <see cref="BusyBound"/>.</summary>
    /// <remarks>
    /// <b>A busy pipe is looked at again after <see cref="ProcessBounds.PipeBusyRetry"/></b>,
    /// awaited, since 2026-10-11, the maintainer's decision 54, in his words verbatim:
    /// <i>"Never block a worker anywhere."</i> <i>Previously a thread of the pool waited in
    /// <c>WaitNamedPipe</c> for a free instance, inside a <c>Task.Run</c>.</i> Windows has no
    /// overlapped form of that wait, and a background makes its next instance before it
    /// hands a connection over, so a busy pipe frees in the time it takes to make one.
    /// </remarks>
    /// <param name="cancellationToken">Ends the attempt.</param>
    /// <returns>The connected stream, or <see langword="null"/> when no background serves the pipe.</returns>
    private async Task<FileStream?> ConnectAsync(CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + (long)BusyBound.TotalMilliseconds;

        while (!cancellationToken.IsCancellationRequested)
        {
            var handle = NamedPipes.OpenClient(_settings.PipeName, out var error);

            try
            {
                if (!handle.IsInvalid)
                {
                    Hold(NamedPipes.ServerProcessIdOf(handle));

                    var stream = new FileStream(handle, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);

                    // The stream owns the handle from here.
                    handle = null;

                    return stream;
                }
            }
            finally
            {
                handle?.Dispose();
            }

            var left = deadline - Environment.TickCount64;

            if (error is not NamedPipes.ErrorPipeBusy || left <= 0)
            {
                // No background serves the name, which is an ordinary state and the
                // engine's to judge, not a failure to log on every look.
                return null;
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(left, (long)ProcessBounds.PipeBusyRetry.TotalMilliseconds)), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Holds the process serving the pipe, while the connection guarantees its pid is still its own.</summary>
    /// <param name="processId">The server's pid, as Windows reads it off the pipe.</param>
    private void Hold(int? processId)
    {
        var held = processId is { } pid ? BrowserProcesses.HoldConnected(pid) : null;

        lock (_gate)
        {
            _background?.Dispose();
            _background = held;
        }
    }

    /// <summary>Writes the exit of the background this relay held into its record, once it has gone.</summary>
    /// <param name="lastBackgroundPid">The pid the background answered the greeting with.</param>
    /// <returns>The write, which never faults on a record that cannot be written.</returns>
    private async Task RecordWhatTheLastBackgroundLeftAsync(int? lastBackgroundPid)
    {
        HeldProcess? held;

        lock (_gate)
        {
            held = _background;
        }

        if (held is null || lastBackgroundPid != held.ProcessId)
        {
            return;
        }

        if (!await HandleWaits.WhenSignaledAsync(held, ExitBound).ConfigureAwait(false) || held.ExitCodeOnceEnded() is not { } code)
        {
            return;
        }

        try
        {
            _ = await BackgroundRecord.ExitedAsync(_settings.RecordPath, held.ProcessId, held.CreatedFileTime, code, _settings.Clock.GetUtcNow()).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            FinderLog.RecordNotWritten(_logger, _settings.RecordPath, failure);
        }

        lock (_gate)
        {
            if (ReferenceEquals(_background, held))
            {
                _background = null;
            }
        }

        held.Dispose();
    }

    /// <summary>The moment a crashed background was first found gone, written into its record.</summary>
    /// <param name="record">The record.</param>
    /// <returns>The moment.</returns>
    private async Task<DateTimeOffset> FoundGoneAsync(BackgroundRecordState record)
    {
        var now = _settings.Clock.GetUtcNow();

        try
        {
            _ = await BackgroundRecord.ExitedAsync(_settings.RecordPath, record.ProcessId, record.CreatedFileTime, exitCode: null, now).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            FinderLog.RecordNotWritten(_logger, _settings.RecordPath, failure);
        }

        return now;
    }

    private bool UpdaterRuns(string installRoot)
    {
        try
        {
            using var updater = _settings.FindUpdater(installRoot);
            return updater is not null;
        }
        catch (Win32Exception failure)
        {
            FinderLog.UpdaterNotChecked(_logger, failure);
            return false;
        }
    }
}

/// <summary>What a <see cref="BackgroundFinder"/> looks for, and where.</summary>
internal sealed record BackgroundFinderSettings
{
    /// <summary>The background's pipe.</summary>
    public required string PipeName { get; init; }

    /// <summary>The background's record (<see cref="BackgroundRecord.PathFor"/>).</summary>
    public required string RecordPath { get; init; }

    /// <summary>The install root, or <see langword="null"/> for a build that is not installed.</summary>
    public required string? InstallRoot { get; init; }

    /// <summary>The data root the relay was registered for.</summary>
    public required string DataRoot { get; init; }

    /// <summary>The task the background runs as, or <see langword="null"/> when its name cannot be told.</summary>
    public required string? TaskName { get; init; }

    /// <summary>This binary's own path, for the sentence a build that is not installed gets.</summary>
    public required string Executable { get; init; }

    /// <summary>This build's version, which a record's writer is compared with (23.3 b).</summary>
    public required string Build { get; init; }

    /// <summary>The process log a person reads.</summary>
    public required string LogPath { get; init; }

    /// <summary>The clock a record's times are read from.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// When Windows last started, read at every look that meets a background gone without a
    /// clean end: the suite's seam.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The machine's own clock less the time since Windows started,
    /// and never <see cref="Clock"/>, because it is compared with a process's creation time,
    /// which Windows reads off the same clock. A clock set forward after the background started,
    /// by more than Windows had been up by then, moves this moment past that start, and a crash
    /// then reads as a background that is not running.
    /// </remarks>
    public Func<DateTimeOffset> WindowsStartedAt { get; init; } =
        static () => DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>
    /// Why this copy was not set up, when it is a shipping copy outside the standard
    /// folder, or <see langword="null"/>: every call is then answered with it at once.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-10, the maintainer's 21 and the way to do it he took that day</b>,
    /// relayed in his words verbatim, <i>"that proposal sounds go"</i>: such a copy has no
    /// task, so no background ever writes a record a relay could read the refusal from,
    /// and without this every call would meet the sentence for a task that is missing.
    /// </remarks>
    public Hosting.RootRefusal? NotSetUp { get; init; }

    /// <summary>Reads the task without changing it: the suite's seam.</summary>
    public Func<string, Task<ScheduledTaskReading>> ReadTask { get; init; } = ScheduledTasks.StateOfAsync;

    /// <summary>Finds this install's updater by its full image path: the suite's seam.</summary>
    public Func<string, IDisposable?> FindUpdater { get; init; } = BrowserProcesses.RunningUpdaterOf;
}

/// <summary>Source-generated log messages for <see cref="BackgroundFinder"/>.</summary>
/// <remarks>
/// <b>From 23, after <c>RelayLog</c>'s 22, since 2026-10-10</b>, round 2 of the texts
/// review, #195 (previously 1 and 2): a finder writes under the relay's logger, so it
/// shares <c>RelayLog</c>'s category, and <c>Relay[1]</c> and <c>Relay[2]</c> each named
/// two lines. <c>ProcessLogTests.EveryLineOfTheBackgroundsAndTheRelaysCategoriesHasAnEventIdOfItsOwn</c>
/// holds the category to one line per id.
/// </remarks>
internal static partial class FinderLog
{
    // The texts polish, 2026-10-10, pages #205 and #206 (previously "Whether this
    // install's updater runs could not be read, ..." and "... may name another time for
    // the same crash.").
    [LoggerMessage(EventId = 23, Level = LogLevel.Warning, Message = "The relay could not check whether this install's updater is running, so it goes on as if it is not.")]
    public static partial void UpdaterNotChecked(ILogger logger, Exception failure);

    [LoggerMessage(EventId = 24, Level = LogLevel.Warning, Message = "The background's record at {Path} could not be written, so another relay may report the same crash at a different time.")]
    public static partial void RecordNotWritten(ILogger logger, string path, Exception failure);
}
