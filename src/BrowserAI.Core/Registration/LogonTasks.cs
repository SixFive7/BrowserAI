// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;
using BrowserAI.Interop;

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

    /// <summary>There is no task of that name to start.</summary>
    NotRegistered,

    /// <summary>The scheduler refused, or did not answer in time.</summary>
    Failed,
}

/// <summary>
/// What one call to the Task Scheduler did, and one sentence for the log, which names the task.
/// </summary>
internal sealed record TaskReport(TaskChange Change, string Detail);

/// <summary>Where a task stands, read without changing it.</summary>
internal enum ScheduledTaskState
{
    /// <summary>Registered and enabled.</summary>
    Ready,

    /// <summary>Registered and disabled. BrowserAI leaves it so.</summary>
    Disabled,

    /// <summary>Not registered.</summary>
    Missing,

    /// <summary>The scheduler could not be asked, or did not say.</summary>
    Unknown,
}

/// <summary>What a look at a task found.</summary>
/// <param name="State">Where it stands.</param>
/// <param name="Detail">
/// The scheduler's own failure when it could not be asked; otherwise <see langword="null"/>.
/// </param>
internal sealed record ScheduledTaskReading(ScheduledTaskState State, string? Detail);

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
    /// Removes a task from the root folder. A task that was not there is
    /// <see cref="TaskChange.Absent"/>.
    /// </summary>
    Task<TaskReport> RemoveAsync(string name);

    /// <summary>Starts a task now, with one argument that fills <c>$(Arg0)</c> in its action.</summary>
    Task<TaskReport> RunAsync(string name, string argument);
}

/// <summary>The real Task Scheduler, through its COM interface.</summary>
/// <remarks>
/// The calls of <see cref="ILogonTasks"/> never throw, because that would break an installer's
/// hook. Every failure is a <see cref="TaskChange.Failed"/> with the scheduler's own <c>HRESULT</c>
/// in its sentence.
/// </remarks>
internal sealed class ScheduledTasks : ILogonTasks
{
    /// <summary>
    /// The folder every BrowserAI task is registered in: the root, which an ordinary user may write to.
    /// </summary>
    public const string Folder = @"\";

    /// <summary>The one instance.</summary>
    public static ScheduledTasks Instance { get; } = new();

    /// <summary>
    /// How long one call may take before it is abandoned. A call takes milliseconds, so this only ends
    /// one that hangs, and it fits well inside the 15 s Velopack gives the update hook.
    /// </summary>
    public static TimeSpan CallBound { get; } = ProcessBounds.ScheduledTasksCallBound;

    /// <inheritdoc />
    public Task<TaskReport> RegisterAsync(string name, string definition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition);

        return Call($"register '{name}'", folder =>
        {
            _ = folder.RegisterTask(
                name,
                definition,
                TaskSchedulerInterop.CreateOrUpdate,
                default,
                default,
                TaskSchedulerInterop.InteractiveToken,
                default);

            return new TaskReport(TaskChange.Registered, $"The task '{name}' is registered.");
        });
    }

    /// <inheritdoc />
    public Task<TaskReport> RemoveAsync(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return Call($"remove '{name}'", folder =>
        {
            try
            {
                folder.DeleteTask(name, 0);
                return new TaskReport(TaskChange.Removed, $"The task '{name}' is removed.");
            }
            catch (Exception failure) when (failure.HResult == TaskSchedulerInterop.NotFound)
            {
                return new TaskReport(TaskChange.Absent, $"There was no task '{name}' to remove.");
            }
        });
    }

    /// <inheritdoc />
    public Task<TaskReport> RunAsync(string name, string argument)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument);

        return Call($"start '{name}'", folder =>
        {
            IRegisteredTask task;

            try
            {
                task = folder.GetTask(name);
            }
            catch (Exception failure) when (failure.HResult == TaskSchedulerInterop.NotFound)
            {
                return new TaskReport(TaskChange.NotRegistered, $"There is no task '{name}' to start.");
            }

            var text = Marshal.StringToBSTR(argument);

            try
            {
                var instance = task.Run(new TaskSchedulerInterop.Variant { Type = TaskSchedulerInterop.VariantString, Value = text });

                return new TaskReport(TaskChange.Started, $"The task '{name}' was started with '{argument}', instance {instance.GetInstanceGuid()}.");
            }
            finally
            {
                Marshal.FreeBSTR(text);
            }
        });
    }

    /// <summary>
    /// The definition the scheduler stored for a task, or <see langword="null"/> when there is none.
    /// For the test suite.
    /// </summary>
    public static async Task<string?> DefinitionOfAsync(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        string? xml = null;

        var report = await Call($"read '{name}'", folder =>
        {
            try
            {
                xml = folder.GetTask(name).GetXml();
                return new TaskReport(TaskChange.Registered, name);
            }
            catch (Exception failure) when (failure.HResult == TaskSchedulerInterop.NotFound)
            {
                return new TaskReport(TaskChange.Absent, name);
            }
        }).ConfigureAwait(false);

        return report.Change is TaskChange.Failed ? throw new InvalidOperationException(report.Detail) : xml;
    }

    /// <summary>
    /// The result of a task's last run and its time in UTC, or <see langword="null"/> when there is no
    /// such task. For the test suite.
    /// </summary>
    public static async Task<(int Result, DateTime RanAt)?> LastRunOfAsync(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        (int, DateTime)? last = null;

        var report = await Call($"read '{name}'", folder =>
        {
            try
            {
                var task = folder.GetTask(name);
                last = (task.GetLastTaskResult(), DateTime.FromOADate(task.GetLastRunTime()).ToUniversalTime());
                return new TaskReport(TaskChange.Registered, name);
            }
            catch (Exception failure) when (failure.HResult == TaskSchedulerInterop.NotFound)
            {
                return new TaskReport(TaskChange.Absent, name);
            }
        }).ConfigureAwait(false);

        return report.Change is TaskChange.Failed ? throw new InvalidOperationException(report.Detail) : last;
    }

    /// <summary>
    /// Where a task stands, read without changing it: a relay asks this when no background answers.
    /// </summary>
    /// <remarks>
    /// The state and the enabled flag are both read, and either one makes a task disabled. A scheduler
    /// that could not be asked is <see cref="ScheduledTaskState.Unknown"/>.
    /// </remarks>
    public static async Task<ScheduledTaskReading> StateOfAsync(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        ScheduledTaskReading? reading = null;

        var report = await Call($"read '{name}'", folder =>
        {
            try
            {
                var task = folder.GetTask(name);

                reading = task.GetEnabled() is 0 || task.GetState() is TaskSchedulerInterop.StateDisabled
                    ? new ScheduledTaskReading(ScheduledTaskState.Disabled, null)
                    : new ScheduledTaskReading(ScheduledTaskState.Ready, null);

                return new TaskReport(TaskChange.Registered, name);
            }
            catch (Exception failure) when (failure.HResult == TaskSchedulerInterop.NotFound)
            {
                reading = new ScheduledTaskReading(ScheduledTaskState.Missing, null);
                return new TaskReport(TaskChange.Absent, name);
            }
        }).ConfigureAwait(false);

        return reading ?? new ScheduledTaskReading(ScheduledTaskState.Unknown, report.Detail);
    }

    /// <summary>Runs one call against the root folder on a thread of its own, and awaits it.</summary>
    /// <remarks>
    /// The scheduler's calls are synchronous, so one that hangs must not hold a thread of the pool. The
    /// thread joins the multi-threaded apartment, which the caller's own thread may not be in. A call
    /// that takes longer than <see cref="CallBound"/> is left to finish by itself.
    /// </remarks>
    private static async Task<TaskReport> Call(string what, Func<ITaskFolder, TaskReport> work)
    {
        var report = new TaskCompletionSource<TaskReport>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            var joined = TaskSchedulerInterop.CoInitializeEx(0, TaskSchedulerInterop.MultiThreaded);

            try
            {
                var created = TaskSchedulerInterop.CreateService(out var service);

                if (created < 0)
                {
                    _ = report.TrySetResult(Failed(what, $"the scheduler could not be created (0x{created:X8})"));
                    return;
                }

                service.Connect(default, default, default, default);
                _ = report.TrySetResult(work(service.GetFolder(Folder)));
            }
#pragma warning disable CA1031 // The boundary of every scheduler call: a failure is a sentence in a report and never the end of a hook or a background.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                _ = report.TrySetResult(Failed(what, string.Create(CultureInfo.InvariantCulture, $"0x{failure.HResult:X8}, {failure.Message}")));
            }
            finally
            {
                // S_OK and S_FALSE both count a join that has to be undone. The changed-mode answer joined nothing.
                if (joined >= 0)
                {
                    TaskSchedulerInterop.CoUninitialize();
                }

                _ = report.TrySetResult(Failed(what, "the call ended without saying what it did"));
            }
        })
        {
            IsBackground = true,
            Name = "BrowserAI task scheduler call",
        };

        thread.Start();

        try
        {
            return await report.Task.WaitAsync(CallBound).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return Failed(what, string.Create(CultureInfo.InvariantCulture, $"the scheduler did not answer within {CallBound.TotalSeconds:F0} s"));
        }
    }

    /// <summary>
    /// A call's failure as one sentence with one full stop, because an exception's message usually ends
    /// in one of its own.
    /// </summary>
    internal static TaskReport Failed(string what, string why) =>
        new(TaskChange.Failed, $"The Task Scheduler could not {what}: {why.TrimEnd().TrimEnd('.')}.");
}
