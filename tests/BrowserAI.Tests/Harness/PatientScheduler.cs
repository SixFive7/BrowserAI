// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The Task Scheduler as the suite's own arms ask it to register or remove a task: again, as long
/// as it does not answer within the product's bound.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-27.</b> <c>SuiteCoverageTests.TheClearanceNamesATestPackTaskLeftBehind</c> was red
/// in a full run on <i>"the scheduler did not answer within 5 s"</i>, while it put its own task
/// there. The bound is <see cref="ScheduledTasks.CallBound"/>, which keeps an installer's hook inside
/// Velopack's limit, and no arm that asks through here is about it. Why the scheduler took that long
/// is not known.
/// </para>
/// <para>
/// <b>Any other answer is the one the arm judges</b>, on the first ask. A call that ran past the
/// bound is not taken back and can still be made, so a removal that finds no task after one is that
/// call's.
/// </para>
/// </remarks>
/// <param name="inner">The scheduler that is asked.</param>
/// <param name="clock">What the time a call took is read from.</param>
internal sealed class PatientScheduler(ILogonTasks inner, TimeProvider clock) : ILogonTasks
{
    /// <summary>The real one.</summary>
    public static PatientScheduler Real { get; } = new(ScheduledTasks.Instance, TimeProvider.System);

    /// <inheritdoc />
    public async Task<TaskReport> RegisterAsync(string name, string definition) =>
        (await AskAsync(() => inner.RegisterAsync(name, definition))).Report;

    /// <inheritdoc />
    public async Task<TaskReport> RemoveAsync(string name)
    {
        var (report, asked) = await AskAsync(() => inner.RemoveAsync(name));

        return report.Change is TaskChange.Absent && asked > 1 ? report with { Change = TaskChange.Removed } : report;
    }

    /// <inheritdoc />
    /// <remarks>Once: a start that ran past the bound can still come, and a second would be another start.</remarks>
    public Task<TaskReport> RunAsync(string name, string argument) => inner.RunAsync(name, argument);

    /// <summary>Asks until the scheduler answers or the hang detector has run out.</summary>
    private async Task<(TaskReport Report, int Asked)> AskAsync(Func<Task<TaskReport>> ask)
    {
        var began = clock.GetTimestamp();

        for (var asked = 1; ; asked++)
        {
            var from = clock.GetTimestamp();
            var report = await ask();

            if (report.Change is not TaskChange.Failed
                || clock.GetElapsedTime(from) < ScheduledTasks.CallBound
                || clock.GetElapsedTime(began) > TestDefaults.ProcessHang)
            {
                return (report, asked);
            }
        }
    }
}
