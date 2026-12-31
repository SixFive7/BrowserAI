// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Relay;

/// <summary>How a relay reaches the one background process of its user, install and data root, and how it learns why there is none.</summary>
/// <remarks>
/// Both members only look. A relay never starts, restarts or registers anything: the sign-in trigger,
/// the update step and a person's Start Menu start do that, through the Task Scheduler. The engine
/// calls both on the thread pool, so a finder may take a moment without delaying the handshake.
/// </remarks>
internal interface IBackgroundFinder
{
    /// <summary>Opens the background's pipe.</summary>
    /// <param name="cancellationToken">Ends the attempt when the relay ends.</param>
    /// <returns>
    /// A connected duplex stream of newline-delimited JSON-RPC, which the caller owns and disposes; or
    /// <see langword="null"/> when no background of this user serves the pipe, or it had no free place.
    /// </returns>
    Task<Stream?> TryConnectAsync(CancellationToken cancellationToken);

    /// <summary>Says why there is no background, from the crash record, the processes and the task.</summary>
    /// <param name="lastBackgroundPid">The process id the last background gave in its answer to the greeting, or <see langword="null"/> when this relay never reached one.</param>
    /// <returns>The reason.</returns>
    Task<BackgroundAbsence> ExplainAsync(int? lastBackgroundPid);
}

/// <summary>Where the user's scheduled task for BrowserAI stands, read without changing it.</summary>
internal enum TaskState
{
    /// <summary>Registered and enabled.</summary>
    Ready,

    /// <summary>Somebody disabled the task. BrowserAI leaves it disabled and says how to enable it.</summary>
    Disabled,

    /// <summary>No task of that name is registered. A person's Start Menu start registers it again.</summary>
    Missing,

    /// <summary>The Task Scheduler could not be asked, or did not say.</summary>
    Unknown,

    /// <summary>
    /// This build is installed but its pack id is unknown, so its task has no name. A Start Menu start
    /// runs nothing then; only a reinstall registers the task.
    /// </summary>
    Unnamed,

    /// <summary>
    /// A task of that name is another Windows account's. BrowserAI neither starts nor replaces it.
    /// </summary>
    NotOurs,
}

/// <summary>Why a relay has no background to talk to.</summary>
/// <remarks>
/// The cases below are every case, and the engine decides from each whether waiting can help. A call
/// is answered at once when nothing that happens while it is held can change the reason: a crash, a
/// refused root, a build that is not installed, an update that is installing, a pipe that another
/// account has, and an end that the relay's own version wrote and cannot read. The other cases hold the
/// call.
/// </remarks>
internal abstract record BackgroundAbsence
{
    private BackgroundAbsence()
    {
    }

    /// <summary>The background ended without a clean exit, and a crash is recorded. Only the person's Start Menu start clears it.</summary>
    /// <param name="At">When it ended.</param>
    /// <param name="ExitCode">Its exit code, or <see langword="null"/> when nothing recorded one.</param>
    /// <param name="LogPath">The log the person reads to find out why.</param>
    internal sealed record Crashed(DateTimeOffset At, int? ExitCode, string LogPath) : BackgroundAbsence;

    /// <summary>The background would not serve out of its data root or its install root, and recorded what it refused and the remedy.</summary>
    /// <param name="Refusal">What was refused and how to put it right, or <see langword="null"/> when the record carries no parts.</param>
    /// <param name="LogPath">The log the person reads.</param>
    internal sealed record RootRefused(Hosting.RootRefusal? Refusal, string LogPath) : BackgroundAbsence;

    /// <summary>A background process exists but its pipe is not up yet.</summary>
    /// <param name="ProcessId">The process the record names, for the answer at a held call's deadline.</param>
    /// <param name="StartedAt">
    /// When the record says that process was created, which decides whether a person is asked to end it. Only when the
    /// finder looked for the pipe just now and there was none; <see langword="null"/> when it cannot say that.
    /// </param>
    internal sealed record Starting(int? ProcessId = null, DateTimeOffset? StartedAt = null) : BackgroundAbsence;

    /// <summary>No background process runs. If none appears, the answer says what the task says.</summary>
    /// <param name="Task">Where the task stands.</param>
    /// <param name="TaskName">The task's name in the Task Scheduler.</param>
    /// <param name="Detail">What the Task Scheduler said, when that adds anything.</param>
    internal sealed record NotRunning(TaskState Task, string TaskName, string? Detail) : BackgroundAbsence
    {
        /// <summary>Whether the last background ended for an update a short while ago, so that BrowserAI can still be starting the next one itself.</summary>
        public bool AfterAnUpdate { get; init; }
    }

    /// <summary>This build is not installed, so nothing will ever start a background for it.</summary>
    /// <param name="Executable">This binary's own path.</param>
    /// <param name="DataRoot">The data root the relay serves.</param>
    internal sealed record NotInstalled(string Executable, string DataRoot) : BackgroundAbsence;

    /// <summary>This install's updater runs.</summary>
    internal sealed record UpdateInstalling : BackgroundAbsence;

    /// <summary>
    /// The background's pipe is another Windows account's, or closed to this relay. The background cannot
    /// start while its name is taken, and the relay sends nothing to a pipe that is not its user's.
    /// </summary>
    /// <param name="Other">Who has it.</param>
    internal sealed record PipeNotOurs(Interop.OtherAccount Other) : BackgroundAbsence;

    /// <summary>
    /// A background serves the pipe, and this relay has no connection to it: every place is taken, because the background
    /// does not get round to making the next one, or the relay's own look has not come through yet. It has opened its pipe,
    /// so no person is asked to end it.
    /// </summary>
    internal sealed record PipeIsOpen : BackgroundAbsence;

    /// <summary>The background's record names an end this build cannot read.</summary>
    /// <remarks>
    /// Written by this same version it is a bug, and the call is answered at once, as after a crash.
    /// Written by another version, which happens only across an update or a downgrade, the call is held as
    /// after a clean end, and the answer at the deadline names that version.
    /// </remarks>
    /// <param name="Build">The version that wrote the record.</param>
    /// <param name="ThisBuild">Whether that is this relay's own version.</param>
    /// <param name="At">When the record says the background ended, or when the relay found it so.</param>
    /// <param name="LogPath">The log the person reads.</param>
    internal sealed record UnreadableEnd(string Build, bool ThisBuild, DateTimeOffset At, string LogPath) : BackgroundAbsence;

    /// <summary>The background ended cleanly, for example at a stop or a sign-out.</summary>
    internal sealed record CleanEnd : BackgroundAbsence;
}
