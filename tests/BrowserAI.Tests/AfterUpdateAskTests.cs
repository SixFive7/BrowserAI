// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Page.Start;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The start after an update asks the Task Scheduler for the background until it is there, for ten minutes, and
/// registers a first task that is missing. Every scheduler here is a double.
/// </summary>
/// <remarks>
/// The person was just told that the update is installed. When the task does not start, BrowserAI stays away
/// until the next sign-in.
/// </remarks>
internal sealed class AfterUpdateAskTests
{
    private const string Name = "BrowserAI.app.scratch";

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
    /// On a PC that is so busy that the scheduler answers nothing for two minutes, BrowserAI comes back all the same.
    /// The minutes are written out on purpose.
    /// </summary>
    [Test]
    public async Task ASchedulerThatAnswersNothingForTwoMinutesStillStartsTheBackground()
    {
        using var log = new CapturingLoggerProvider();
        var clock = new ManualClock();
        var tasks = new FailingScheduler(clock, failures: (int)(TimeSpan.FromMinutes(2) / ScheduledTasks.CallBound));

        await Assert.That(await AskAsync(tasks, clock, log)).IsTrue()
            .Because("BrowserAI stayed away until the next sign-in, although the scheduler could start it after two minutes");
        await Assert.That(log.Records.Any(record => record.EventId.Id is 6008)).IsFalse();
    }

    /// <summary>
    /// A person disabled the task, and asking on starts nothing. So the asking ends at the first refusal, and the log
    /// says what the person can do. A scheduler that did not answer in time is not asked about the task.
    /// </summary>
    [Test]
    public async Task ADisabledTaskEndsTheAskingAtOnce()
    {
        using var log = new CapturingLoggerProvider();
        var clock = new ManualClock();
        var looks = 0;
        var refusing = new FailingScheduler(clock, failures: int.MaxValue) { CanStillCome = false };

        await Assert.That(await AskAsync(refusing, clock, log, readTask: disabledAsync)).IsFalse();
        await Assert.That(refusing.Asked).IsEqualTo(1);
        await Assert.That(looks).IsEqualTo(1);
        await Assert.That(log.Records.Any(record => record.EventId.Id is 6008)).IsFalse();
        await Assert.That(log.Records.Single(record => record.EventId.Id is 6010).Message).Contains($"'{Name}'").And.Contains("Enable the task in Task Scheduler");

        // One that gives no answer is asked again, and nobody looks at the task.
        await Assert.That(await AskAsync(new FailingScheduler(clock, failures: 2), clock, log, readTask: disabledAsync)).IsTrue();
        await Assert.That(looks).IsEqualTo(1);

        Task<ScheduledTaskReading> disabledAsync(string name)
        {
            looks++;
            return Task.FromResult(new ScheduledTaskReading(ScheduledTaskState.Disabled, null));
        }
    }

    /// <summary>
    /// It is asked for as long as the bound says, and then an error line carries what it last said. The line promises no
    /// start: a task that is disabled starts nothing, also not at the next sign-in.
    /// </summary>
    [Test]
    public async Task ASchedulerThatNeverStartsTheTaskIsGivenUpOnAtTheBound()
    {
        using var log = new CapturingLoggerProvider();
        var clock = new ManualClock();
        var tasks = new FailingScheduler(clock, failures: int.MaxValue);

        await Assert.That(await AskAsync(tasks, clock, log)).IsFalse();

        // Every ask takes the whole bound of one call here, and there is no pause between two.
        await Assert.That(tasks.Asked).IsEqualTo((int)(ProcessBounds.AfterUpdateAskBound / ScheduledTasks.CallBound));
        await Assert.That(log.Records.Single(record => record.EventId.Id is 6008).Message)
            .Contains($"in 10 minutes of asking. {FailingScheduler.Answer} Open BrowserAI from the Start Menu").And.DoesNotContain("sign-in");
    }

    /// <summary>
    /// The minutes count while the PC is awake. A laptop that is closed during the first ask gets the rest of them when it
    /// is opened again.
    /// </summary>
    [Test]
    public async Task ThePcsSleepDoesNotCountAsAsking()
    {
        using var log = new CapturingLoggerProvider();
        var clock = new ManualClock();
        var tasks = new FailingScheduler(clock, failures: 1) { SleepsFirst = ProcessBounds.AfterUpdateAskBound };

        await Assert.That(await AskAsync(tasks, new AwakeClock(clock, clock.AwakeTimestamp), log)).IsTrue();
        await Assert.That(tasks.Asked).IsEqualTo(2);
        await Assert.That(log.Records.Any(record => record.EventId.Id is 6008)).IsFalse();
    }

    /// <summary>A scheduler that refuses at once is not asked again at once, for ten minutes on end.</summary>
    [Test]
    public async Task ThereIsAPauseBetweenTwoAsks()
    {
        var clock = new ManualClock();
        var tasks = new FailingScheduler(clock, failures: 1) { Takes = TimeSpan.Zero };
        var asking = AskAsync(tasks, clock, log: null, pause: ProcessBounds.AfterUpdateAskPause);

        clock.Advance(ProcessBounds.AfterUpdateAskPause - TimeSpan.FromTicks(ManualClock.OneTick));

        await Assert.That(asking.IsCompleted).IsFalse();
        await Assert.That(tasks.Asked).IsEqualTo(1);

        clock.Advance(TimeSpan.FromTicks(ManualClock.OneTick));

        await Assert.That(await asking.WaitAsync(TestDefaults.InProcessHang)).IsTrue();
        await Assert.That(tasks.Asked).IsEqualTo(2);
    }

    /// <summary>With no saved copy the start says so and ends.</summary>
    [Test]
    public async Task ATaskThatTheHookCouldNotRegisterIsRegisteredFromItsSavedCopyAndStarted()
    {
        using var log = new CapturingLoggerProvider();
        var clock = new ManualClock();
        var tasks = new ScratchLogonTasks();

        await Assert.That(await AskAsync(tasks, clock, log)).IsTrue();
        await Assert.That(string.Join('|', tasks.Calls)).IsEqualTo($"run {Name} after-update|register {Name}|run {Name} after-update");
        await Assert.That(tasks.Registered[Name]).IsEqualTo("<Task />");
        await Assert.That(log.Records.Single(record => record.EventId.Id is 6104).Message).IsEqualTo($"The task '{Name}' was missing when it was to be started. registered {Name}");

        var bare = new ScratchLogonTasks();

        await Assert.That(await AskAsync(bare, clock, log, definition: null)).IsFalse();
        await Assert.That(string.Join('|', bare.Calls)).IsEqualTo($"run {Name} after-update");
        await Assert.That(log.Records.Any(record => record.EventId.Id is 6103)).IsTrue();
    }

    /// <summary>
    /// A saved copy that a program has open is there, and is not one that is missing. So it is read again for as long as
    /// the scheduler is asked, and the log says no word of installing again.
    /// </summary>
    [Test]
    public async Task ASavedCopyThatCannotBeReadAtFirstIsReadAgain()
    {
        using var log = new CapturingLoggerProvider();
        var tasks = new ScratchLogonTasks();
        var clock = new ManualClock();
        var reads = 0;

        var asked = await Page.Start.Program.AskTheTaskForTheBackgroundAsync(
            tasks,
            Name,
            readAsync,
            static () => true,
            static _ => Task.FromResult(new ScheduledTaskReading(ScheduledTaskState.Missing, null)),
            PersonStart.StartedAfterAnUpdate,
            TimeSpan.Zero,
            clock,
            log.CreateLogger("BrowserAI.App"));

        await Assert.That(asked).IsTrue().Because(string.Join(" | ", log.Records.Select(static record => record.Message)));
        await Assert.That(reads).IsEqualTo(3);
        await Assert.That(tasks.Registered[Name]).IsEqualTo("<Task />");
        await Assert.That(log.Records.Any(record => record.EventId.Id is 6103 or 6010)).IsFalse();

        // Each read takes time, and one more than there should be fails, so that this ends also when nothing starts.
        Task<string?> readAsync()
        {
            clock.Advance(TimeSpan.FromSeconds(1));

            return ++reads switch
            {
                < 3 => Task.FromException<string?>(new IOException("a program has it open")),
                3 => Task.FromResult<string?>("<Task />"),
                _ => throw new InvalidOperationException("The copy was read again after the task was registered from it."),
            };
        }
    }

    /// <summary>
    /// A call that an earlier ask gave up on can still register the task, and the person can disable it. The ask after that
    /// leaves it so.
    /// </summary>
    [Test]
    public async Task ATaskThatCameWhileItWasAskedForIsLeftAsItIs()
    {
        using var log = new CapturingLoggerProvider();
        var tasks = new ScratchLogonTasks();

        _ = await Page.Start.Program.AskTheTaskForTheBackgroundAsync(
            tasks,
            Name,
            () =>
            {
                tasks.Registered[Name] = "what the person left";
                return Task.FromResult<string?>("<Task />");
            },
            static () => true,
            static _ => Task.FromResult(new ScheduledTaskReading(ScheduledTaskState.Ready, null)),
            PersonStart.StartedAfterAnUpdate,
            TimeSpan.Zero,
            new ManualClock(),
            log.CreateLogger("BrowserAI.App"));

        await Assert.That(tasks.Registered[Name]).IsEqualTo("what the person left");
    }

    /// <summary>
    /// A task that is missing in an install that had one was deleted by a person. It is not put back, although its
    /// saved copy is there.
    /// </summary>
    [Test]
    public async Task ATaskThatAPersonDeletedIsNotPutBack()
    {
        using var log = new CapturingLoggerProvider();
        var tasks = new ScratchLogonTasks();

        await Assert.That(await AskAsync(tasks, new ManualClock(), log, neverHadOne: false)).IsFalse();
        await Assert.That(string.Join('|', tasks.Calls)).IsEqualTo($"run {Name} after-update");
        await Assert.That(log.Records.Any(record => record.EventId.Id is 6009)).IsTrue();

        // A task that is there again, from a person's own start, is started like any other.
        _ = await tasks.RegisterAsync(Name, "<Task />");

        await Assert.That(await AskAsync(tasks, new ManualClock(), log, neverHadOne: false)).IsTrue();
    }

    /// <summary>
    /// The start Velopack makes asks the real Task Scheduler with the real times and says that it is that start,
    /// and the background it starts tells its update core so.
    /// </summary>
    /// <remarks>
    /// It reads the source, because a run through both connections needs an installed BrowserAI that was just
    /// updated, and every other test hands these values over itself. It shows that the lines are there, not that
    /// they work; whoever rewrites one has to change it here too.
    /// </remarks>
    [Test]
    public async Task TheStartAfterAnUpdateIsConnectedToTheTaskAndToTheUpdateCore()
    {
        var start = await CodeOfAsync("BrowserAI.Page", Path.Combine("Start", "Program.cs"));

        await Assert.That(start).Contains("() => AskTheTaskForTheBackgroundAsync(StartedByAfterAnApply(target, BuildVersion.Current), paths.RootAppDir, logger), logger).ConfigureAwait(false); return 0;");
        await Assert.That(start).Contains(
            "_ = await AskTheTaskForTheBackgroundAsync( ScheduledTasks.Instance, name, () => SignInTask.DefinitionToRegisterAsync(installRoot), () => SignInTask.NeverHadOne(dataRoot), ScheduledTasks.StateOfAsync, startedBy, ProcessBounds.AfterUpdateAskPause, AwakeClock.OfThisPc, logger).ConfigureAwait(false);");

        await Assert.That(await CodeOfAsync("BrowserAI", "Program.Background.cs"))
            .Contains("await updates.StartAsync(afterAnUpdate: startedBy is PersonStart.StartedAfterAnUpdate or PersonStart.StartedAfterAFailedUpdate).ConfigureAwait(false);");
    }

    /// <summary>A product file's lines without the ones that are comments, joined by one space.</summary>
    private static async Task<string> CodeOfAsync(string project, string file) =>
        string.Join(' ', (await File.ReadAllLinesAsync(Path.Combine(RepositoryLayout.Root.FullName, "src", project, file)))
            .Select(line => line.Trim())
            .Where(line => line.Length is not 0 && !line.StartsWith("//", StringComparison.Ordinal)));

    /// <summary>Asks as the start after an update does, with no pause between two asks unless a test gives one.</summary>
    private static Task<bool> AskAsync(ILogonTasks tasks, TimeProvider clock, CapturingLoggerProvider? log, string? definition = "<Task />", bool neverHadOne = true, Func<string, Task<ScheduledTaskReading>>? readTask = null, TimeSpan pause = default)
    {
        var reads = 0;

        return Page.Start.Program.AskTheTaskForTheBackgroundAsync(
            tasks,
            Name,

            // One read is enough here. On a clock that stands still, asking again and again would have no end.
            () => ++reads is 1 ? Task.FromResult(definition) : throw new InvalidOperationException("The copy was read again, and the first read gave it."),
            () => neverHadOne,
            readTask ?? (static _ => Task.FromResult(new ScheduledTaskReading(ScheduledTaskState.Ready, null))),
            PersonStart.StartedAfterAnUpdate,
            pause,
            clock,
            log?.CreateLogger("BrowserAI.App") ?? NullLogger.Instance);
    }

    /// <summary>
    /// A scheduler that leaves the first calls unanswered for the whole bound of one call, or refuses them when
    /// <see cref="CanStillCome"/> is false, and then starts the task.
    /// </summary>
    private sealed class FailingScheduler(ManualClock clock, int failures) : ILogonTasks
    {
        public const string Answer = "The scheduler did not answer.";

        public int Asked { get; private set; }

        public bool CanStillCome { get; init; } = true;

        /// <summary>How long a call takes that fails.</summary>
        public TimeSpan Takes { get; init; } = ScheduledTasks.CallBound;

        /// <summary>How long the PC sleeps during the first call.</summary>
        public TimeSpan SleepsFirst { get; init; }

        public Task<TaskReport> RegisterAsync(string name, string definition) => throw new InvalidOperationException("A task that is there is not registered again.");

        public Task<TaskReport> ReplaceAsync(string name, string definition, string disabledDefinition, bool orCreate = false) => throw new InvalidOperationException("The start after an update replaces no task.");

        public Task<TaskReport> RemoveAsync(string name) => throw new InvalidOperationException("The start after an update removes no task.");

        public Task<TaskReport> RunAsync(string name, string argument)
        {
            Asked++;

            if (Asked > failures)
            {
                return Task.FromResult(new TaskReport(TaskChange.Started, "started"));
            }

            clock.Sleep(Asked is 1 ? SleepsFirst : TimeSpan.Zero);
            clock.Advance(Takes);
            return Task.FromResult(new TaskReport(TaskChange.Failed, Answer, CanStillCome));
        }
    }
}
