// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The Task Scheduler for tests that are not about its speed: it asks again as long as the
/// scheduler does not answer within <see cref="ScheduledTasks.CallBound"/>. Any other answer
/// is returned on the first ask, also one that came late.
/// </summary>
/// <remarks>
/// A call that ran past the bound can still do its work. So the next ask waits until that call has ended, or a
/// first registration could land on top of what the test did after it.
/// </remarks>
/// <param name="inner">The scheduler that is asked.</param>
/// <param name="clock">The clock that says when to give up.</param>
/// <param name="lateCallEnded">
/// Waits for the end of a call that ran past the bound, and says whether it came. Without one the threads of this
/// process say it.
/// </param>
internal sealed class PatientScheduler(ILogonTasks inner, TimeProvider clock, Func<Task<bool>>? lateCallEnded = null) : ILogonTasks
{
    /// <summary>The name of the thread that <see cref="ScheduledTasks"/> makes a call on. It lives as long as its call.</summary>
    public const string CallThread = "BrowserAI task scheduler call";

    public static PatientScheduler Real { get; } = new(ScheduledTasks.Instance, TimeProvider.System);

    /// <inheritdoc />
    public async Task<TaskReport> RegisterAsync(string name, string definition) =>
        (await AskAsync(() => inner.RegisterAsync(name, definition))).Report;

    /// <inheritdoc />
    public async Task<TaskReport> RegisterMissingAsync(string name, string definition) =>
        (await AskAsync(() => inner.RegisterMissingAsync(name, definition))).Report;

    /// <inheritdoc />
    public async Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false) =>
        (await AskAsync(() => inner.ReplaceAsync(name, definition, disabledDefinition, orCreate))).Report;

    /// <inheritdoc />
    /// <remarks>
    /// For a task that is there. A call that ran past the bound can still be made, so a removal that finds no task
    /// on a second ask removed it on the first. A test that expects no task calls
    /// <see cref="RemoveWhatIsNotThereAsync"/>.
    /// </remarks>
    public async Task<TaskReport> RemoveAsync(string name)
    {
        var (report, asked) = await AskAsync(() => inner.RemoveAsync(name));

        return report.Change is TaskChange.Absent && asked > 1 ? report with { Change = TaskChange.Removed } : report;
    }

    /// <summary>What a removal says of a task that is not there. The answer is the scheduler's own, also on a second ask.</summary>
    public async Task<TaskReport> RemoveWhatIsNotThereAsync(string name) =>
        (await AskAsync(() => inner.RemoveAsync(name))).Report;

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

            Patience.AskedAgain("the Task Scheduler", ScheduledTasks.CallBound);

            if (!await (lateCallEnded ?? NoCallIsLeftAsync)())
            {
                return (report, asked);
            }
        }
    }

    /// <summary>
    /// Waits until no call to the scheduler runs in this process. It can wait for a call of another test too, which ends
    /// by itself.
    /// </summary>
    private static async Task<bool> NoCallIsLeftAsync()
    {
        var waited = Stopwatch.StartNew();

        while (ThreadDescriptions.Of(Environment.ProcessId).Contains(CallThread))
        {
            if (waited.Elapsed > TestDefaults.ProcessHang)
            {
                _ = Patience.RanOut("the end of a late call to the Task Scheduler", waited.Elapsed, TestDefaults.ProcessHang);
                return false;
            }

            await Task.Delay(50);
        }

        Patience.WaitedFor("the end of a late call to the Task Scheduler", waited.Elapsed);
        return true;
    }

    /// <summary>By the sentence and not by the clock: a refusal can take longer than the bound on a busy PC, and is one all the same.</summary>
    private static bool IsLate(TaskReport report) => report.Change is TaskChange.Failed && InstalledTask.SaysTooLate(report.Detail);
}
