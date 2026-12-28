// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The start after an update asks the Task Scheduler for the background until it is there, for a
/// minute, and registers a task that is missing.
/// </summary>
/// <remarks>
/// <b>Added 2026-12-28.</b> It asked once, with five seconds for the answer, and a missing task was
/// a log line. The person had been told that the update was installed, and BrowserAI stayed away
/// until the next sign-in. No task is made here: every scheduler is a double.
/// </remarks>
internal sealed class AfterUpdateAskTests
{
    private const string Name = "BrowserAI.app.scratch";

    /// <summary>A scheduler that fails twice and then answers is asked three times.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASchedulerThatFailsTwiceIsAskedAgainUntilItAnswers()
    {
        using var log = new CapturingLoggerProvider();
        var clock = new ManualClock();
        var tasks = new FailingScheduler(clock, failures: 2);

        await Assert.That(await AskAsync(tasks, clock, log)).IsTrue();
        await Assert.That(tasks.Asked).IsEqualTo(3);
        await Assert.That(log.Records.Any(record => record.EventId.Id is 6008)).IsFalse();
    }

    /// <summary>
    /// One that never starts the task is asked for as long as the bound says, and then an error
    /// line carries what it last said.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASchedulerThatNeverStartsTheTaskIsGivenUpOnAtTheBound()
    {
        using var log = new CapturingLoggerProvider();
        var clock = new ManualClock();
        var tasks = new FailingScheduler(clock, failures: int.MaxValue);

        await Assert.That(await AskAsync(tasks, clock, log)).IsFalse();

        // Every ask takes the whole bound of one call here, and there is no pause between two.
        await Assert.That(tasks.Asked).IsEqualTo((int)(ProcessBounds.AfterUpdateAskBound / ScheduledTasks.CallBound));
        await Assert.That(log.Records.Single(record => record.EventId.Id is 6008).Message).Contains(FailingScheduler.Answer);
    }

    /// <summary>A missing task is registered from its saved copy and started; with no saved copy the start says so and ends.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AMissingTaskIsRegisteredFromItsSavedCopyAndStarted()
    {
        using var log = new CapturingLoggerProvider();
        var clock = new ManualClock();
        var tasks = new ScratchLogonTasks();

        await Assert.That(await AskAsync(tasks, clock, log)).IsTrue();
        await Assert.That(string.Join('|', tasks.Calls)).IsEqualTo($"run {Name} after-update|register {Name}|run {Name} after-update");
        await Assert.That(tasks.Registered[Name]).IsEqualTo("<Task />");

        var bare = new ScratchLogonTasks();

        await Assert.That(await AskAsync(bare, clock, log, definition: null)).IsFalse();
        await Assert.That(string.Join('|', bare.Calls)).IsEqualTo($"run {Name} after-update");
        await Assert.That(log.Records.Any(record => record.EventId.Id is 6103)).IsTrue();
    }

    /// <summary>Asks as the start after an update does, with no pause between two asks.</summary>
    private static Task<bool> AskAsync(ILogonTasks tasks, ManualClock clock, CapturingLoggerProvider log, string? definition = "<Task />") =>
        App.Program.AskTheTaskForTheBackgroundAsync(
            tasks,
            Name,
            () => Task.FromResult(definition),
            PersonStart.StartedAfterAnUpdate,
            TimeSpan.Zero,
            clock,
            log.CreateLogger("BrowserAI.App"));

    /// <summary>A scheduler that does not answer within the bound of one call, a number of times, and then starts the task.</summary>
    /// <param name="clock">The clock each unanswered call moves by that bound.</param>
    /// <param name="failures">How many calls it leaves unanswered.</param>
    private sealed class FailingScheduler(ManualClock clock, int failures) : ILogonTasks
    {
        /// <summary>What an unanswered call says.</summary>
        public const string Answer = "The scheduler did not answer.";

        /// <summary>How often it was asked to run the task.</summary>
        public int Asked { get; private set; }

        /// <inheritdoc />
        public Task<TaskReport> RegisterAsync(string name, string definition) => throw new InvalidOperationException("A task that is there is not registered again.");

        /// <inheritdoc />
        public Task<TaskReport> RemoveAsync(string name) => throw new InvalidOperationException("The start after an update removes no task.");

        /// <inheritdoc />
        public Task<TaskReport> RunAsync(string name, string argument)
        {
            Asked++;

            if (Asked > failures)
            {
                return Task.FromResult(new TaskReport(TaskChange.Started, "started"));
            }

            clock.Advance(ScheduledTasks.CallBound);
            return Task.FromResult(new TaskReport(TaskChange.Failed, Answer));
        }
    }
}
