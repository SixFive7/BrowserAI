// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>The sign-in task of an install that a test made, for tests that are not about the Task Scheduler's speed.</summary>
internal static class InstalledTask
{
    /// <summary>
    /// The reason in the hook's sentence when the scheduler took longer than <see cref="ScheduledTasks.CallBound"/>. A hook
    /// with less time than that says <see cref="SignInTask.InTheTimeLeft"/>.
    /// </summary>
    private const string TooLate = "the scheduler did not answer within ";

    /// <summary>What the hook's sentence says when the task was made or replaced.</summary>
    private const string Registered = "' is registered";

    /// <summary>
    /// Whether a sentence of <see cref="ScheduledTasks"/> says that the scheduler took too long, and not that it refused.
    /// An answer that came later is the one that counts.
    /// </summary>
    /// <param name="said">The sentence.</param>
    public static bool SaysTooLate(string said)
    {
        var last = LastWord(said);

        return last.Contains(TooLate, StringComparison.Ordinal) || last.Contains(SignInTask.InTheTimeLeft, StringComparison.Ordinal);
    }

    private static string LastWord(string said) => said[Math.Max(0, said.LastIndexOf(SignInTask.AnsweredLater, StringComparison.Ordinal))..];

    /// <summary>
    /// Makes sure that an install has its task. One that the hook could not register because the scheduler answered
    /// too late is registered from the definition that the hook saved, as a person's start does it.
    /// </summary>
    /// <remarks>
    /// An installer ends with 0 whatever its hook could do. A task that is missing for any other reason fails here,
    /// with what the hook said, because the install's folders are gone once the test has ended. So does an install whose
    /// hook said nothing, or was refused: a task that is there can be the one of the install before it.
    /// </remarks>
    /// <param name="name">The task's name.</param>
    /// <param name="found">Where the task stands after the install.</param>
    /// <param name="hookSaid">The hook's own line about the task, or <see langword="null"/> when it wrote none.</param>
    /// <param name="saved">The definition that the hook saved, or <see langword="null"/> when there is none.</param>
    /// <param name="setupSaid">What the installer wrote into its log.</param>
    /// <param name="tasks">The scheduler.</param>
    public static async Task EnsureAsync(string name, ScheduledTaskReading found, string? hookSaid, string? saved, string setupSaid, ILogonTasks tasks)
    {
        if (found.State is ScheduledTaskState.Ready && hookSaid is not null && (LastWord(hookSaid).Contains(Registered, StringComparison.Ordinal) || SaysTooLate(hookSaid)))
        {
            return;
        }

        var registered = "It was not registered here.";

        if (found.State is ScheduledTaskState.Missing && saved is not null && hookSaid is not null && SaysTooLate(hookSaid))
        {
            var report = await tasks.RegisterAsync(name, saved);

            if (report.Change is TaskChange.Registered)
            {
                return;
            }

            registered = report.Detail;
        }

        throw new InvalidOperationException(string.Join(
            Environment.NewLine,
            $"After the install the task '{name}' is {found.State}. {found.Detail}",
            $"The hook's own line: {hookSaid ?? "<none, so the hook ended before it could write one>"}",
            $"The definition that the hook saved: {(saved is null ? "<none>" : "there")}. {registered}",
            "The end of the installer's log:",
            string.Join(Environment.NewLine, setupSaid.Split('\n').TakeLast(30).Select(line => line.TrimEnd('\r')))));
    }
}
