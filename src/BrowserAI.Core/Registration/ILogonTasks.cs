// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>What one call to the Task Scheduler did.</summary>
internal enum TaskChange
{
    /// <summary>The task was registered, or replaced by the definition given.</summary>
    Registered,

    /// <summary>The task was there and was removed.</summary>
    Removed,

    /// <summary>There was no task of that name to remove.</summary>
    Absent,

    /// <summary>The task was started on demand.</summary>
    Started,

    /// <summary>There is no task of that name to start or to replace.</summary>
    NotRegistered,

    /// <summary>The scheduler refused, or did not answer in time.</summary>
    Failed,
}

/// <summary>
/// What one call to the Task Scheduler did, and one sentence for the log, which names the task.
/// </summary>
/// <param name="Change">What it did.</param>
/// <param name="Detail">The sentence.</param>
/// <param name="CanStillCome">
/// Whether the call failed only because no answer came in time. The scheduler can still do what it was asked.
/// </param>
internal sealed record TaskReport(TaskChange Change, string Detail, bool CanStillCome = false)
{
    /// <summary>
    /// The call itself, when no answer came in time, or <see langword="null"/>. It goes with this process: what it has not
    /// asked of the scheduler by then is never asked.
    /// </summary>
    public Task<TaskReport>? UnderWay { get; init; }
}

/// <summary>
/// What BrowserAI asks of the Task Scheduler. An interface, so that no test registers a real task
/// by accident.
/// </summary>
internal interface ILogonTasks
{
    /// <summary>
    /// Registers a task in the scheduler's root folder from its Task Scheduler 1.2 XML, replacing one
    /// of the same name.
    /// </summary>
    Task<TaskReport> RegisterAsync(string name, string definition);

    /// <summary>
    /// Registers a task that was missing a moment ago, and leaves one that has come since as it is. That is
    /// <see cref="TaskChange.Registered"/> too.
    /// </summary>
    /// <remarks>
    /// A call that nobody waits for any more can still be made, and by then a person can have disabled the task that a
    /// second call registered.
    /// </remarks>
    Task<TaskReport> RegisterMissingAsync(string name, string definition) => RegisterAsync(name, definition);

    /// <summary>
    /// Replaces a task that is there, and leaves it as a person left it: a disabled one gets the
    /// second definition, and one that is gone is <see cref="TaskChange.NotRegistered"/> and is not
    /// made, unless <paramref name="orCreate"/> asks for that.
    /// </summary>
    Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false);

    /// <summary>
    /// Removes a task from the root folder. A task that was not there is
    /// <see cref="TaskChange.Absent"/>.
    /// </summary>
    Task<TaskReport> RemoveAsync(string name);

    /// <summary>Starts a task now, with one argument that fills <c>$(Arg0)</c> in its action.</summary>
    Task<TaskReport> RunAsync(string name, string argument);
}
