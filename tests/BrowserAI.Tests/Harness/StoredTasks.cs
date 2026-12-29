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
    public static async Task<string?> DefinitionOfAsync(string name)
    {
        string? xml = null;

        await ReadAsync(name, task => xml = task.GetXml());
        return xml;
    }

    /// <summary>The result of a task's last run and its time in UTC, or <see langword="null"/> when there is no such task.</summary>
    public static async Task<(int Result, DateTime RanAt)?> LastRunOfAsync(string name)
    {
        (int, DateTime)? last = null;

        await ReadAsync(name, task => last = (task.GetLastTaskResult(), DateTime.FromOADate(task.GetLastRunTime()).ToUniversalTime()));
        return last;
    }

    /// <summary>Reads one task, and nothing when there is none. Any other failure of the scheduler is the test's.</summary>
    private static async Task ReadAsync(string name, Action<IRegisteredTask> read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var report = await ScheduledTasks.CallAsync($"read '{name}'", folder =>
        {
            try
            {
                read(folder.GetTask(name));
                return new TaskReport(TaskChange.Registered, name);
            }
            catch (Exception failure) when (failure.HResult == TaskSchedulerInterop.NotFound)
            {
                return new TaskReport(TaskChange.Absent, name);
            }
        });

        if (report.Change is TaskChange.Failed)
        {
            throw new InvalidOperationException(report.Detail);
        }
    }
}
