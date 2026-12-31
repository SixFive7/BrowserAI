// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.InteropServices;
using BrowserAI.Interop;

namespace BrowserAI.Registration;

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

    /// <summary>
    /// A task of that name is another Windows account's, or closed to this user, who can read every task
    /// that runs as him.
    /// </summary>
    NotOurs,
}

/// <summary>What a look at a task found.</summary>
/// <param name="State">Where it stands.</param>
/// <param name="Detail">
/// The scheduler's own failure when it could not be asked, or whose the task is when it is not this
/// user's; otherwise <see langword="null"/>.
/// </param>
internal sealed record ScheduledTaskReading(ScheduledTaskState State, string? Detail);

/// <summary>The real Task Scheduler, through its COM interface.</summary>
/// <remarks>
/// <para>
/// The calls of <see cref="ILogonTasks"/> never throw, because that would break an installer's
/// hook. Every failure is a <see cref="TaskChange.Failed"/> with the scheduler's own <c>HRESULT</c>
/// in its sentence.
/// </para>
/// <para>
/// All accounts share the scheduler's root folder, and each can work out the name of BrowserAI's task. So
/// a task is looked at before it is started, replaced or removed, and one that another account made is
/// left as it is: it would start that account's program, as that account.
/// </para>
/// </remarks>
/// <param name="user">The SID to take for this user's, for the tests, which have one account.</param>
internal sealed class ScheduledTasks(string? user = null) : ILogonTasks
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

        return CallAsync($"register '{name}'", folder =>
        {
            if (Look(folder, name, user).Other is { } other)
            {
                return NotOurs($"register '{name}'", other);
            }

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
    public Task<TaskReport> RegisterMissingAsync(string name, string definition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition);

        return CallAsync($"register '{name}'", folder =>
        {
            if (Look(folder, name, user).Other is { } other)
            {
                return NotOurs($"register '{name}'", other);
            }

            try
            {
                _ = folder.RegisterTask(
                    name,
                    definition,
                    TaskSchedulerInterop.Create,
                    default,
                    default,
                    TaskSchedulerInterop.InteractiveToken,
                    default);

                return new TaskReport(TaskChange.Registered, $"The task '{name}' is registered.");
            }
            catch (Exception failure) when (failure.HResult == TaskSchedulerInterop.AlreadyExists)
            {
                return new TaskReport(TaskChange.Registered, $"The task '{name}' is there already, and is left as it is.");
            }
        });
    }

    /// <inheritdoc />
    /// <remarks>
    /// The look and the change are one call with one <see cref="CallBound"/>, which is all the time
    /// the update hook counts on.
    /// </remarks>
    public Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(disabledDefinition);

        return CallAsync($"replace '{name}'", folder =>
        {
            var (task, other) = Look(folder, name, user);

            if (other is not null)
            {
                return NotOurs($"replace '{name}'", other);
            }

            if (task is null && !orCreate)
            {
                return new TaskReport(TaskChange.NotRegistered, $"There is no task '{name}' to replace.");
            }

            var disabled = task is not null && IsDisabled(task);

            _ = folder.RegisterTask(
                name,
                disabled ? disabledDefinition : definition,
                task is null ? TaskSchedulerInterop.CreateOrUpdate : TaskSchedulerInterop.Update,
                default,
                default,
                TaskSchedulerInterop.InteractiveToken,
                default);

            return new TaskReport(TaskChange.Registered, disabled ? $"The task '{name}' is registered, and stays disabled." : $"The task '{name}' is registered.");
        });
    }

    /// <inheritdoc />
    public Task<TaskReport> RemoveAsync(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return CallAsync($"remove '{name}'", folder =>
        {
            if (Look(folder, name, user).Other is { } other)
            {
                return NotOurs($"remove '{name}'", other);
            }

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

        return CallAsync($"start '{name}'", folder =>
        {
            var (found, other) = Look(folder, name, user);

            if (other is not null)
            {
                return NotOurs($"start '{name}'", other);
            }

            if (found is not { } task)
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
    /// Where a task stands, read without changing it: a relay asks this when no background answers.
    /// </summary>
    /// <remarks>
    /// A scheduler that could not be asked is <see cref="ScheduledTaskState.Unknown"/>.
    /// </remarks>
    public static Task<ScheduledTaskReading> StateOfAsync(string name) => StateOfAsync(name, user: null);

    /// <summary>The same, with the SID to take for this user's.</summary>
    internal static async Task<ScheduledTaskReading> StateOfAsync(string name, string? user)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        ScheduledTaskReading? reading = null;

        var report = await CallAsync($"read '{name}'", folder =>
        {
            var (task, other) = Look(folder, name, user);

            reading =
                other is not null ? new ScheduledTaskReading(ScheduledTaskState.NotOurs, other.Name is { } account ? $"That account is '{account}'." : null)
                : task is null ? new ScheduledTaskReading(ScheduledTaskState.Missing, null)
                : IsDisabled(task)
                    ? new ScheduledTaskReading(ScheduledTaskState.Disabled, null)
                    : new ScheduledTaskReading(ScheduledTaskState.Ready, null);

            return new TaskReport(task is null ? TaskChange.Absent : TaskChange.Registered, name);
        }).ConfigureAwait(false);

        return reading ?? new ScheduledTaskReading(ScheduledTaskState.Unknown, report.Detail);
    }

    /// <summary>
    /// The task of a name when it is this user's, whose it is when it is not, or neither when there is none.
    /// </summary>
    /// <remarks>
    /// Windows lets a user read every task that runs as him, so a task that refuses to be read is not his.
    /// </remarks>
    private static (IRegisteredTask? Task, OtherAccount? Other) Look(ITaskFolder folder, string name, string? user)
    {
        IRegisteredTask task;

        try
        {
            task = folder.GetTask(name);
        }
        catch (Exception failure) when (failure.HResult == TaskSchedulerInterop.NotFound)
        {
            return (null, null);
        }
        catch (Exception failure) when (failure.HResult == TaskSchedulerInterop.AccessDenied)
        {
            return (null, new OtherAccount(null));
        }

        return ObjectOwner.OtherThanThisUser(task.GetSecurityDescriptor(TaskSchedulerInterop.OwnerInformation), user) is { } other
            ? (null, other)
            : (task, null);
    }

    /// <summary>What was not done to a task because it is another account's.</summary>
    private static TaskReport NotOurs(string what, OtherAccount other) => Failed(what, other.Name is { } account
        ? $"the task of that name belongs to another Windows account, '{account}'"
        : "the task of that name belongs to another Windows account, which does not let this one read it");

    /// <summary>The state and the enabled flag are both read, and either one makes a task disabled.</summary>
    private static bool IsDisabled(IRegisteredTask task) =>
        task.GetEnabled() is 0 || task.GetState() is TaskSchedulerInterop.StateDisabled;

    /// <summary>Runs one call against the root folder on a thread of its own, and awaits it.</summary>
    /// <remarks>
    /// The scheduler's calls are synchronous, so one that hangs must not hold a thread of the pool. The
    /// thread joins the multi-threaded apartment, which the caller's own thread may not be in. A call
    /// that takes longer than <see cref="CallBound"/> is left to finish by itself.
    /// </remarks>
    internal static Task<TaskReport> CallAsync(string what, Func<ITaskFolder, TaskReport> work) =>
        AnsweredAsync(what, WindowsCallThread.RunAsync(ApartmentState.MTA, "BrowserAI task scheduler call", () => Call(what, work)), TimeProvider.System);

    /// <summary>Awaits a call for as long as one may take, and says of a longer one that it can still do its work.</summary>
    internal static async Task<TaskReport> AnsweredAsync(string what, Task<TaskReport> call, TimeProvider clock)
    {
        try
        {
            return await call.WaitAsync(CallBound, clock).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return Failed(what, string.Create(CultureInfo.InvariantCulture, $"the scheduler did not answer within {CallBound.TotalSeconds:F0} s")) with { CanStillCome = true, UnderWay = call };
        }
    }

    private static TaskReport Call(string what, Func<ITaskFolder, TaskReport> work)
    {
        try
        {
            var created = TaskSchedulerInterop.CreateService(out var service);

            if (created < 0)
            {
                return Failed(what, $"the scheduler could not be created (0x{created:X8})");
            }

            service.Connect(default, default, default, default);
            return work(service.GetFolder(Folder));
        }
#pragma warning disable CA1031 // The boundary of every scheduler call: a failure is a sentence in a report and never the end of a hook or a background.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return Failed(what, string.Create(CultureInfo.InvariantCulture, $"0x{failure.HResult:X8}, {failure.Message}"));
        }
    }

    /// <summary>
    /// A call's failure as one sentence with one full stop, because an exception's message usually ends
    /// in one of its own.
    /// </summary>
    internal static TaskReport Failed(string what, string why) =>
        new(TaskChange.Failed, $"The Task Scheduler could not {what}: {why.TrimEnd().TrimEnd('.')}.");
}
