// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// What the Task Scheduler keeps of a task, read with the product's own call. The product asks the scheduler for
/// neither.
/// </summary>
internal static class StoredTasks
{
    /// <summary>The definition the scheduler stored for a task, or <see langword="null"/> when there is none.</summary>
    public static Task<string?> DefinitionOfAsync(string name) =>
        ReadAsync(name, static task => task.GetXml());

    /// <summary>The result of a task's last run and its time in UTC, or <see langword="null"/> when there is no such task.</summary>
    public static Task<(int Result, DateTime RanAt)?> LastRunOfAsync(string name) =>
        ReadAsync<(int, DateTime)?>(name, static task => (task.GetLastTaskResult(), DateTime.FromOADate(task.GetLastRunTime()).ToUniversalTime()));

    /// <summary>
    /// Reads one task, and nothing when there is none. A scheduler that was late is asked again, and any other failure
    /// of it is the test's.
    /// </summary>
    private static async Task<T?> ReadAsync<T>(string name, Func<IRegisteredTask, T> read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        T? value = default;

        var report = await PatientScheduler.ReadAsync(async () =>
        {
            // One for each ask, because a call that was late can still come and fill in what it read.
            T? found = default;

            var answer = await ScheduledTasks.CallAsync($"read '{name}'", folder =>
            {
                try
                {
                    found = read(folder.GetTask(name));
                    return new TaskReport(TaskChange.Registered, name);
                }
                catch (Exception failure) when (failure.HResult == TaskSchedulerInterop.NotFound)
                {
                    return new TaskReport(TaskChange.Absent, name);
                }
            });

            value = found;
            return answer;
        });

        return report.Change is TaskChange.Failed ? throw new InvalidOperationException(report.Detail) : value;
    }
}
