// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The Task Scheduler for tests that are not about its speed: it asks again as long as the
/// scheduler does not answer within <see cref="ScheduledTasks.CallBound"/>. Any other answer
/// is returned on the first ask, also one that came late.
/// </summary>
internal sealed class PatientScheduler(ILogonTasks inner, TimeProvider clock) : ILogonTasks
{
    public static PatientScheduler Real { get; } = new(ScheduledTasks.Instance, TimeProvider.System);

    /// <inheritdoc />
    public async Task<TaskReport> RegisterAsync(string name, string definition) =>
        (await AskAsync(() => inner.RegisterAsync(name, definition))).Report;

    /// <inheritdoc />
    public async Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false) =>
        (await AskAsync(() => inner.ReplaceAsync(name, definition, disabledDefinition, orCreate))).Report;

    /// <inheritdoc />
    /// <remarks>
    /// A call that ran past the bound can still be made, so a removal that finds no task on a
    /// second ask removed it on the first.
    /// </remarks>
    public async Task<TaskReport> RemoveAsync(string name)
    {
        var (report, asked) = await AskAsync(() => inner.RemoveAsync(name));

        return report.Change is TaskChange.Absent && asked > 1 ? report with { Change = TaskChange.Removed } : report;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Asked once, because a second ask would be a second start. One that ran past the bound can still come, so it counts
    /// as started, with the scheduler's own sentence: what the test waits for next says whether it came.
    /// </remarks>
    public async Task<TaskReport> RunAsync(string name, string argument)
    {
        var report = await inner.RunAsync(name, argument);

        return IsLate(report) ? report with { Change = TaskChange.Started } : report;
    }

    /// <summary>
    /// What a start says that has nothing to start: of a task that is not there, or that is another account's. Asked again,
    /// because a second ask has nothing to start either.
    /// </summary>
    public async Task<TaskReport> RunThatStartsNothingAsync(string name, string argument) =>
        (await AskAsync(() => inner.RunAsync(name, argument))).Report;

    /// <summary>What the real scheduler answers to a read. A read changes nothing, so a second ask is the same question.</summary>
    public static async Task<TaskReport> ReadAsync(Func<Task<TaskReport>> read) =>
        (await Real.AskAsync(read)).Report;

    /// <summary>Where a task of the real scheduler stands, read without changing it.</summary>
    /// <param name="name">The task's name.</param>
    /// <param name="user">The SID to take for this user's, or <see langword="null"/> for the real one.</param>
    public static async Task<ScheduledTaskReading> StateOfAsync(string name, string? user = null)
    {
        var reading = new ScheduledTaskReading(ScheduledTaskState.Unknown, null);

        _ = await Real.AskAsync(async () =>
        {
            reading = await ScheduledTasks.StateOfAsync(name, user);

            return new TaskReport(reading.State is ScheduledTaskState.Unknown ? TaskChange.Failed : TaskChange.Registered, reading.Detail ?? name);
        });

        return reading;
    }

    /// <summary>Asks until the scheduler answers or <see cref="TestDefaults.ProcessHang"/> has passed.</summary>
    private async Task<(TaskReport Report, int Asked)> AskAsync(Func<Task<TaskReport>> ask)
    {
        var began = clock.GetTimestamp();

        for (var asked = 1; ; asked++)
        {
            var report = await ask();

            if (!IsLate(report) || clock.GetElapsedTime(began) > TestDefaults.ProcessHang)
            {
                return (report, asked);
            }
        }
    }

    /// <summary>By the sentence and not by the clock: a refusal can take longer than the bound on a busy PC, and is one all the same.</summary>
    private static bool IsLate(TaskReport report) => report.Change is TaskChange.Failed && InstalledTask.SaysTooLate(report.Detail);
}
