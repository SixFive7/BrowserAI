// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Registration;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Relay;

/// <summary>Connects a relay to its background, and finds out why there is none.</summary>
/// <remarks>
/// <para>
/// It only looks: at the pipe, the background's record, the running processes and the scheduled task. It never starts or
/// repairs anything. The one thing it writes is how a background ended, into that background's record.
/// </para>
/// <para>
/// <see cref="ExplainAsync"/> asks in order of what outranks what: this copy was never set up, an update is running, the
/// pipe is not this user's, the pipe is busy, what the background's record says, this build is not installed, and last the
/// task.
/// </para>
/// <para>
/// It keeps a handle to the background it connected to, so that it can read the exit code after a crash that logged
/// nothing.
/// </para>
/// </remarks>
internal sealed partial class BackgroundFinder : IBackgroundFinder, IDisposable
{
    /// <summary>How long one look waits while every instance of the pipe is busy.</summary>
    public static TimeSpan BusyBound { get; } = ProcessBounds.BackgroundBusyBound;

    /// <summary>How long to wait for a background whose pipe has closed to finish exiting, so that its exit code can be read.</summary>
    public static TimeSpan ExitBound { get; } = ProcessBounds.BackgroundExitBound;

    private readonly BackgroundFinderSettings _settings;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();

    private HeldProcess? _background;

    /// <summary>Who had the pipe at the last look, when that was not this user.</summary>
    private OtherAccount? _other;

    /// <summary>Whether every place on the pipe was taken at the last look.</summary>
    private bool _busy;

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

        // First, because nothing that happens later changes where this copy is.
        if (_settings.NotSetUp is { } notSetUp)
        {
            return new BackgroundAbsence.RootRefused(notSetUp, _settings.LogAt(_settings.Clock.GetUtcNow()));
        }

        if (_settings.InstallRoot is { } installRoot && UpdaterRuns(installRoot))
        {
            return new BackgroundAbsence.UpdateInstalling();
        }

        if (WhoHasThePipe() is { } other)
        {
            // Before the record: whatever became of the last background, none can start while the name is taken.
            return new BackgroundAbsence.PipeNotOurs(other);
        }

        // Opened once more, because a background can have crashed since that look, and its record says so. A place that is
        // free by now belongs to the same slow background, and the next look takes one.
        if (Volatile.Read(ref _busy) && PipeIsThere() is true)
        {
            return new BackgroundAbsence.PipeIsOpen();
        }

        var record = await BackgroundRecord.ReadAsync(_settings.RecordPath).ConfigureAwait(false);

        if (record is { Ended: BackgroundEnd.Refused })
        {
            // Said at once and not as a crash: every start is refused again until the person changes the setting.
            return new BackgroundAbsence.RootRefused(record.Refusal, _settings.LogAt(record.EndedAt ?? _settings.Clock.GetUtcNow()));
        }

        if (record is { Ended: BackgroundEnd.Unrecognised })
        {
            // An end this build cannot read. Written by this same version it is a bug; by another version it is an
            // update or a downgrade.
            var endedAt = record.EndedAt ?? _settings.Clock.GetUtcNow();

            return new BackgroundAbsence.UnreadableEnd(
                record.Build,
                string.Equals(record.Build, _settings.Build, StringComparison.Ordinal),
                endedAt,
                _settings.LogAt(endedAt));
        }

        if (record is { Ended: null })
        {
            if (ProcessLiveness.IsAlive(record.ProcessId, record.CreatedFileTime))
            {
                // The age of the process decides whether the person is asked to end it, so it is said only when this look
                // found no pipe. The relay's own look for the pipe says nothing here: on a busy PC it can be still under
                // way, or not have begun, while the background has had its pipe open all along.
                return PipeIsThere() switch
                {
                    true => new BackgroundAbsence.PipeIsOpen(),
                    false => new BackgroundAbsence.Starting(record.ProcessId, DateTimeOffset.FromFileTime(record.CreatedFileTime)),
                    null => new BackgroundAbsence.Starting(record.ProcessId),
                };
            }

            // A background of an earlier sign-in ended with it, and the sign-in task starts the next one. That is no
            // crash, so it goes on to the task below.
            if (!FromAnEarlierSignIn(record))
            {
                // Gone without a clean end: a crash. When no relay has written the time yet, this one writes when it
                // found out, so that every relay names the same time.
                var at = record.ExitedAt ?? await FoundGoneAsync(record).ConfigureAwait(false);
                return new BackgroundAbsence.Crashed(at, record.ExitCode, _settings.LogAt(at));
            }
        }

        if (_settings.InstallRoot is null)
        {
            return new BackgroundAbsence.NotInstalled(_settings.Executable, _settings.DataRoot);
        }

        // Without a name there is no task to look up. Only a new install registers it.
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
                ScheduledTaskState.NotOurs => TaskState.NotOurs,
                _ => TaskState.Unknown,
            },
            taskName,
            reading.Detail)
        {
            AfterAnUpdate = EndedForAnUpdateLately(record),
        };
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

    /// <summary>Opens the pipe, trying again while it is busy, for as long as <see cref="BusyBound"/>.</summary>
    /// <remarks>
    /// With a delay and not with Windows' own <c>WaitNamedPipe</c>, which has no asynchronous form. A busy pipe is soon free: the
    /// background makes the next instance before it hands a connection over. One that stays busy is a slow background's, and
    /// <see cref="ExplainAsync"/> says so.
    /// </remarks>
    /// <returns>
    /// The connected stream, or <see langword="null"/> when no background of this user serves the pipe, or every place on it
    /// stayed taken.
    /// </returns>
    private async Task<FileStream?> ConnectAsync(CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + (long)BusyBound.TotalMilliseconds;

        while (!cancellationToken.IsCancellationRequested)
        {
            var handle = NamedPipes.OpenClient(_settings.PipeName, out var error, out var other);

            Volatile.Write(ref _busy, error is NamedPipes.ErrorPipeBusy);

            if (error is not NamedPipes.ErrorPipeBusy)
            {
                // A busy pipe does not say whose it is, so what is known about it stays.
                NoteWhoHasThePipe(other);
            }

            try
            {
                if (!handle.IsInvalid)
                {
                    Hold(NamedPipes.ServerProcessIdOf(handle));

                    var stream = new FileStream(handle, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);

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
                // No background serves the pipe, or it has no place. That is ordinary and not logged: this runs at every
                // look.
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

    /// <summary>Whether the pipe is there now, or <see langword="null"/> when Windows says neither.</summary>
    private bool? PipeIsThere()
    {
        using var handle = NamedPipes.OpenClient(_settings.PipeName, out var error, out _);

        return !handle.IsInvalid || error is NamedPipes.ErrorPipeBusy ? true
            : error is NamedPipes.ErrorFileNotFound ? false
            : null;
    }

    /// <summary>Whether the last background ended for an update so recently that BrowserAI can still be asking the Task Scheduler for the next one.</summary>
    /// <remarks>
    /// The start after an update asks for <see cref="ProcessBounds.AfterUpdateAskBound"/>, and begins only when the update is
    /// installed, which can take minutes on a full PC. So the same time is counted once more for the installing. Either side
    /// of now, because the PC's clock can have been set back since.
    /// </remarks>
    private bool EndedForAnUpdateLately(BackgroundRecordState? record) =>
        record is { Ended: BackgroundEnd.Update, EndedAt: { } at }
        && (_settings.Clock.GetUtcNow() - at).Duration() < 2 * ProcessBounds.AfterUpdateAskBound;

    private OtherAccount? WhoHasThePipe()
    {
        lock (_gate)
        {
            return _other;
        }
    }

    /// <summary>Keeps what the last look at the pipe said about its owner, and logs it once for each other account.</summary>
    private void NoteWhoHasThePipe(OtherAccount? other)
    {
        lock (_gate)
        {
            if (_other == other)
            {
                return;
            }

            _other = other;
        }

        if (other is not null)
        {
            FinderLog.PipeNotOurs(_logger, _settings.PipeName, BackgroundPipe.TakenBy(other));
        }
    }

    /// <summary>Holds the process that serves the pipe. Call it while connected: only then is the pid surely still its own.</summary>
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
            // Not the time of this look: an idle relay asks only at its client's next call.
            _ = await BackgroundRecord.ExitedAsync(_settings.RecordPath, held.ProcessId, held.CreatedFileTime, code, held.EndedAt(), _settings.Clock.GetUtcNow()).ConfigureAwait(false);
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

    /// <summary>Whether a background that is gone ran in an earlier sign-in than this relay does.</summary>
    /// <remarks>
    /// Read from the sign-ins themselves where both are known, because they stay the same through a sleep and differ after
    /// a restart, with Fast Startup too. Otherwise from when Windows started, which Fast Startup does not move.
    /// </remarks>
    private bool FromAnEarlierSignIn(BackgroundRecordState record) =>
        record.SignedInAt is { } its && _settings.SignedInAt() is { } ours
            ? its != ours
            : record.CreatedFileTime < _settings.WindowsStartedAt().ToFileTime();

    /// <summary>Writes into its record that a crashed background was found gone now, and returns the moment that the record names, which another relay can have written first.</summary>
    private async Task<DateTimeOffset> FoundGoneAsync(BackgroundRecordState record)
    {
        var now = _settings.Clock.GetUtcNow();

        try
        {
            if (await BackgroundRecord.ExitedAsync(_settings.RecordPath, record.ProcessId, record.CreatedFileTime, exitCode: null, endedAt: null, now).ConfigureAwait(false)
                && await BackgroundRecord.ReadAsync(_settings.RecordPath).ConfigureAwait(false) is { ExitedAt: { } named } told
                && told.ProcessId == record.ProcessId
                && told.CreatedFileTime == record.CreatedFileTime)
            {
                return named;
            }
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

    public required string RecordPath { get; init; }

    /// <summary>The install root, or <see langword="null"/> for a build that is not installed.</summary>
    public required string? InstallRoot { get; init; }

    /// <summary>The data root the relay was registered for.</summary>
    public required string DataRoot { get; init; }

    /// <summary>The task the background runs as, or <see langword="null"/> when its name cannot be told.</summary>
    public required string? TaskName { get; init; }

    public required string Executable { get; init; }

    /// <summary>This build's version, to compare with the version that wrote a record.</summary>
    public required string Build { get; init; }

    /// <summary>The log a person reads to find out what happened at a moment.</summary>
    public required Func<DateTimeOffset, string> LogAt { get; init; }

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The sign-in this relay runs in, or <see langword="null"/> when Windows names none. Settable for the tests.</summary>
    public Func<long?> SignedInAt { get; init; } = WindowsSession.SignedInAt;

    /// <summary>When Windows last started. Settable for the tests.</summary>
    /// <remarks>
    /// From the PC's own clock and not from <see cref="Clock"/>, because it is compared with a process's creation time. When the
    /// clock was set far forward after the background started, a crash can read as a background that is not running.
    /// </remarks>
    public Func<DateTimeOffset> WindowsStartedAt { get; init; } = WindowsSession.StartedAt;

    /// <summary>Why this copy was not set up, or <see langword="null"/>: a shipping copy outside the standard folder.</summary>
    /// <remarks>Such a copy has no task and no background that could write the reason into a record.</remarks>
    public Hosting.RootRefusal? NotSetUp { get; init; }

    /// <summary>Reads the task without changing it. Settable for the tests.</summary>
    public Func<string, Task<ScheduledTaskReading>> ReadTask { get; init; } = ScheduledTasks.StateOfAsync;

    /// <summary>Finds this install's updater by its full image path. Settable for the tests.</summary>
    public Func<string, IDisposable?> FindUpdater { get; init; } = BrowserProcesses.RunningUpdaterOf;
}

/// <summary>Log messages for <see cref="BackgroundFinder"/>.</summary>
/// <remarks>It writes under the relay's logger, so its event ids go on after those of <c>RelayLog</c>.</remarks>
internal static partial class FinderLog
{
    [LoggerMessage(EventId = 23, Level = LogLevel.Warning, Message = "The relay could not check whether this install's updater is running, so it goes on as if it is not.")]
    public static partial void UpdaterNotChecked(ILogger logger, Exception failure);

    [LoggerMessage(EventId = 24, Level = LogLevel.Warning, Message = "The background's record at {Path} could not be written, so another relay may report the same crash at a different time.")]
    public static partial void RecordNotWritten(ILogger logger, string path, Exception failure);

    [LoggerMessage(EventId = 37, Level = LogLevel.Warning, Message = "The relay sent nothing to {Pipe}. {Why}")]
    public static partial void PipeNotOurs(ILogger logger, string pipe, string why);
}
