// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The uninstall hook's stop when nothing serves the pipe, when the background answers and does not end in
/// time, and when something takes the connection and refuses or never answers.
/// </summary>
/// <remarks>
/// <para>
/// The hook goes on to remove the task and the registrations whichever it is, so the outcome is only a
/// sentence in its log.
/// </para>
/// <para>
/// The pipe and the process that is waited for are real, and the stop's bound runs on a clock that the test
/// moves. What the stop still gives itself is read off the timer it has just armed there. A stop that returns
/// with its answer asks with <see cref="TestDefaults.InProcessHang"/>, because a shorter bound would only say
/// that the PC is busy.
/// </para>
/// </remarks>
internal sealed class BackgroundStopTests
{
    /// <summary>How far into the stop's bound the background answers, or the pipe has a place.</summary>
    private static readonly TimeSpan IntoTheBound = TimeSpan.FromSeconds(30);

    /// <summary>What the stop has left of its bound then.</summary>
    private static readonly TimeSpan Rest = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The record names this test host, which stays alive, and the in-process background answers the stop and
    /// ends nothing, so the bound runs out.
    /// </summary>
    [Test]
    public async Task AnAnsweredStopWhoseBackgroundRunsOnIsStillRunningAndNoPipeIsNoneRunning()
    {
        // Velopack gives the uninstall hook 60 s, and the rest of the hook needs some of them.
        await Assert.That(BackgroundStop.Bound).IsEqualTo(TimeSpan.FromSeconds(45));

        using var data = await ScratchDirectory.CreateAsync("background-stop-still-running");

        var pipe = PublishedBackground.NewPipeName();
        var record = BackgroundRecord.PathFor(data.Path, pipe);

        var (none, noneSaid) = await BackgroundStop.AskAndWaitAsync(pipe, record, TestDefaults.InProcessHang);

        await Assert.That(none).IsEqualTo(BackgroundStopOutcome.NoneRunning).Because(noneSaid);
        await Assert.That(noneSaid).IsEqualTo("No BrowserAI background was running, so none was stopped.");

        await using var background = await BackgroundServerRig.StartAsync(pipe);

        // Answered, with no record to name the process: asked, and waited for by nobody.
        var (unwaited, unwaitedSaid) = await BackgroundStop.AskAndWaitAsync(pipe, record, TestDefaults.InProcessHang);

        await Assert.That(unwaited).IsEqualTo(BackgroundStopOutcome.NotWaitedFor).Because(unwaitedSaid);
        await Assert.That(unwaitedSaid).IsEqualTo("BrowserAI's background was asked to stop; its record named no process to wait for.");

        _ = await BackgroundRecord.StartedAsync(record, BackgroundServerRig.Build, "image", HandWrittenRecord.StartedAt);

        var clock = new ManualClock();
        var stopping = BackgroundStop.AskAndWaitAsync(pipe, record, BackgroundStop.Bound, clock);

        // The bound of the whole stop is the first timer, the question the second, and the wait for the process the third.
        await Assert.That(await ArmedAsync(clock, stopping, timers: 3)).IsEqualTo(BackgroundStop.Bound);

        clock.Advance(BackgroundStop.Bound);

        var (outcome, detail) = await stopping.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome).IsEqualTo(BackgroundStopOutcome.StillRunning).Because(detail);
        await Assert.That(detail).IsEqualTo(StillClosing);
        await Assert.That(background.Verbs.Stops).IsEqualTo(2).Because("the background was not asked both times");
    }

    /// <summary>The hook goes on without the background, and its log says whose the pipe is.</summary>
    [Test]
    [NotInParallel(AnotherAccountsPipe.OneAtATime)]
    public async Task AStopThatMeetsAnotherAccountsPipeAsksNothingAndSaysWhoseItIs()
    {
        using var data = await ScratchDirectory.CreateAsync("background-stop-not-ours");

        var (outcome, detail) = await BackgroundStop.AskAndWaitAsync(AnotherAccountsPipe.Name, BackgroundRecord.PathFor(data.Path, AnotherAccountsPipe.Name), TestDefaults.InProcessHang);

        await Assert.That(outcome).IsEqualTo(BackgroundStopOutcome.NotAsked).Because(detail);
        await Assert.That(detail).IsEqualTo($"BrowserAI's background could not be asked to stop: {BackgroundPipe.TakenBy(await AnotherAccountsPipe.OwnerAsync())}");
    }

    /// <summary>
    /// Both are the server end of a pipe that this test holds: one never reads, and one reads the question and
    /// writes a refusal.
    /// </summary>
    [Test]
    public async Task AStopNobodyAnswersAndOneThatIsRefusedAreNotAsked()
    {
        using var data = await ScratchDirectory.CreateAsync("background-stop-not-asked");

        // Takes the connection, and never reads or answers.
        var silentPipe = PublishedBackground.NewPipeName();

        using (var silent = NamedPipes.CreateStreamServer(silentPipe))
        {
            var clock = new ManualClock();
            var stopping = BackgroundStop.AskAndWaitAsync(silentPipe, BackgroundRecord.PathFor(data.Path, silentPipe), BackgroundStop.Bound, clock);

            await Assert.That(await ArmedAsync(clock, stopping, timers: 2)).IsEqualTo(BackgroundStop.Bound);

            clock.Advance(BackgroundStop.Bound);

            var (outcome, detail) = await stopping.WaitAsync(TestDefaults.InProcessHang);

            await Assert.That(outcome).IsEqualTo(BackgroundStopOutcome.NotAsked).Because(detail);
            await Assert.That(detail).IsEqualTo(Unanswered);
        }

        // Answers with a refusal.
        const string Refused = "The suite's stand-in refuses to stop.";
        var refusingPipe = PublishedBackground.NewPipeName();

        var answering = AnswerAsync(
            refusingPipe,
            """{"jsonrpc":"2.0","id":"browserai/start-1","error":{"code":-32601,"message":"The suite's stand-in refuses to stop."}}""",
            read: null,
            goOn: Task.CompletedTask);

        // It returns when the refusal arrives, so its bound is a hang detector.
        var (refusedOutcome, refusedDetail) = await BackgroundStop.AskAndWaitAsync(refusingPipe, BackgroundRecord.PathFor(data.Path, refusingPipe), TestDefaults.InProcessHang);

        await answering.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(refusedOutcome).IsEqualTo(BackgroundStopOutcome.NotAsked).Because(refusedDetail);
        await Assert.That(refusedDetail).IsEqualTo($"BrowserAI's background could not be asked to stop: {Refused}");
    }

    /// <summary>
    /// Velopack gives the uninstall hook 60 seconds. A bound that began again at the answer would hold the hook
    /// past that, and what the hook does after the stop would be skipped. A wait that only looked once would say
    /// that a background still runs that needed its seconds to close the sessions.
    /// </summary>
    [Test]
    public async Task AStopAnsweredLateWaitsForTheEndWithWhatIsLeftOfItsOneBound()
    {
        using var data = await ScratchDirectory.CreateAsync("background-stop-answered-late");

        var pipe = PublishedBackground.NewPipeName();
        var record = BackgroundRecord.PathFor(data.Path, pipe);

        _ = await BackgroundRecord.StartedAsync(record, BackgroundServerRig.Build, "image", HandWrittenRecord.StartedAt);

        var clock = new ManualClock();
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answering = AnswerAsync(pipe, """{"jsonrpc":"2.0","id":"browserai/start-1","result":{}}""", read, goOn.Task);
        var stopping = BackgroundStop.AskAndWaitAsync(pipe, record, BackgroundStop.Bound, clock);

        await read.Task.WaitAsync(TestDefaults.InProcessHang);

        clock.Advance(IntoTheBound);
        goOn.SetResult();

        await Assert.That(await ArmedAsync(clock, stopping, timers: 3)).IsEqualTo(Rest)
            .Because("the wait for the background's end has what the question left of the one bound");
        await answering.WaitAsync(TestDefaults.InProcessHang);

        clock.Advance(Rest);

        var (outcome, detail) = await stopping.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome).IsEqualTo(BackgroundStopOutcome.StillRunning).Because(detail);
        await Assert.That(detail).IsEqualTo(StillClosing);
    }

    /// <summary>
    /// One background ends and the next one takes its pipe between the stop's look at the record and its question. The
    /// stop waits for the one that answered, and says that it waited for nobody when the record does not name that one.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AStopWaitsForTheBackgroundThatAnsweredAndNotForTheOneBeforeIt(bool recorded)
    {
        using var data = await ScratchDirectory.CreateAsync("background-stop-next-one");

        var pipe = PublishedBackground.NewPipeName();
        var record = BackgroundRecord.PathFor(data.Path, pipe);
        var ready = Path.Combine(data.Path, "ready.json");
        var clock = new ManualClock();
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<(BackgroundStopOutcome Outcome, string Detail)> stopping;
        Task answering;

        using (var scope = new JobObjectScope())
        {
            var before = await scope.LaunchAsync(Path.Combine(AppContext.BaseDirectory, "BrowserAI.TestProbe.exe"), data.Path, "hold-file", Path.Combine(data.Path, "held.bin"), ready);

            _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

            using var identity = BrowserProcesses.HoldConnected(before.Id)!;

            await HandWrittenRecord.WriteAsync(record, identity.ProcessId, identity.CreatedFileTime);

            answering = AnswerAsync(pipe, """{"jsonrpc":"2.0","id":"browserai/start-1","result":{}}""", read, goOn.Task);
            stopping = BackgroundStop.AskAndWaitAsync(pipe, record, BackgroundStop.Bound, clock);

            await read.Task.WaitAsync(TestDefaults.InProcessHang);
        }

        // The one before has ended with its job, and the one that answers is this test host.
        if (recorded)
        {
            await KeptOnRed.WaitUntilOthersLetGoAsync(Path.GetDirectoryName(record)!);
            _ = await BackgroundRecord.StartedAsync(record, BackgroundServerRig.Build, "image", HandWrittenRecord.StartedAt);
        }

        goOn.SetResult();
        await answering.WaitAsync(TestDefaults.InProcessHang);

        if (recorded)
        {
            await Assert.That(await ArmedAsync(clock, stopping, timers: 3)).IsEqualTo(BackgroundStop.Bound);
            clock.Advance(BackgroundStop.Bound);
        }

        var (outcome, detail) = await stopping.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome).IsEqualTo(recorded ? BackgroundStopOutcome.StillRunning : BackgroundStopOutcome.NotWaitedFor).Because(detail);
        await Assert.That(detail).IsEqualTo(recorded ? StillClosing : "BrowserAI's background was asked to stop; its record named no process to wait for.");
    }

    /// <summary>
    /// A disk that is slow to give the background's record takes its time off the one bound, like everything else. A pipe
    /// stands in for the file, because it gives what is in it when the test says so.
    /// </summary>
    [Test]
    public async Task AStopThatWaitedForTheRecordAsksWithWhatIsLeftOfItsOneBound()
    {
        var pipe = PublishedBackground.NewPipeName();
        var recordPipe = PublishedBackground.NewPipeName();
        var clock = new ManualClock();
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        Task<(BackgroundStopOutcome Outcome, string Detail)> stopping;
        Task answering;

        using (var record = NamedPipes.CreateStreamServer(recordPipe))
        {
            answering = AnswerAsync(pipe, """{"jsonrpc":"2.0","id":"browserai/start-1","result":{}}""", read, goOn.Task);
            stopping = BackgroundStop.AskAndWaitAsync(pipe, recordPipe, BackgroundStop.Bound, clock);

            await Assert.That(await NamedPipes.WaitForClientAsync(record, hang.Token)).IsTrue();
            clock.Advance(IntoTheBound);
        }

        // It is read once the question has gone out, and the question's own time runs by then.
        await read.Task.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(clock.UntilTheNewestTimerFires()).IsEqualTo(Rest).Because("the question has what the record left of the one bound");

        goOn.SetResult();
        await answering.WaitAsync(TestDefaults.InProcessHang);

        var (outcome, detail) = await stopping.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome).IsEqualTo(BackgroundStopOutcome.NotWaitedFor).Because(detail);
    }

    /// <summary>
    /// A disk that never gives the record holds nobody past the bound. The stop says which of its two looks at the
    /// record it was: before the background was asked, or after it answered.
    /// </summary>
    /// <param name="asked">Whether the background was asked before the disk stopped.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AStopWhoseRecordIsNeverReadEndsWithItsBoundAndSaysSo(bool asked)
    {
        var pipe = PublishedBackground.NewPipeName();
        var recordPipe = PublishedBackground.NewPipeName();
        var clock = new ManualClock();
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        // Without the pipe the first look finds no record, and the background is asked.
        using var fromTheStart = asked ? null : NamedPipes.CreateStreamServer(recordPipe);
        var answering = asked ? AnswerAsync(pipe, """{"jsonrpc":"2.0","id":"browserai/start-1","result":{}}""", read, goOn.Task) : Task.CompletedTask;
        var stopping = BackgroundStop.AskAndWaitAsync(pipe, recordPipe, BackgroundStop.Bound, clock);

        if (asked)
        {
            await read.Task.WaitAsync(TestDefaults.InProcessHang);
        }

        using var fromTheQuestion = asked ? NamedPipes.CreateStreamServer(recordPipe) : null;

        goOn.SetResult();

        await Assert.That(await NamedPipes.WaitForClientAsync((fromTheStart ?? fromTheQuestion)!, hang.Token)).IsTrue();
        await Assert.That(stopping.IsCompleted).IsFalse();

        clock.Advance(BackgroundStop.Bound);

        var (outcome, detail) = await stopping.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(outcome).IsEqualTo(asked ? BackgroundStopOutcome.NotWaitedFor : BackgroundStopOutcome.NotAsked).Because(detail);
        await Assert.That(detail).IsEqualTo(asked
            ? "BrowserAI's background was asked to stop; its record could not be read within 45 s, so nothing waited for it to end."
            : "BrowserAI's background was not asked to stop, because its record could not be read within 45 s.");
        await answering.WaitAsync(TestDefaults.InProcessHang);
    }

    /// <summary>
    /// The first place on the pipe is taken, so the stop looks again and again. Nobody answers on the second, which
    /// is made two thirds into the bound.
    /// </summary>
    [Test]
    public async Task AStopThatWaitedForAPlaceOnThePipeAsksWithWhatIsLeftOfItsOneBound()
    {
        using var data = await ScratchDirectory.CreateAsync("background-stop-busy-pipe");

        var pipe = PublishedBackground.NewPipeName();

        using var taken = NamedPipes.CreateStreamServer(pipe);
        using var taker = NamedPipes.OpenClient(pipe, out var error, out _);

        await Assert.That(taker.IsInvalid).IsFalse().Because(string.Create(CultureInfo.InvariantCulture, $"the arm could not take the pipe's one place: Windows error {error}"));

        var clock = new ManualClock();
        var stopping = BackgroundStop.AskAndWaitAsync(pipe, BackgroundRecord.PathFor(data.Path, pipe), BackgroundStop.Bound, clock);

        await Assert.That(await ArmedAsync(clock, stopping, timers: 2)).IsEqualTo(ProcessBounds.PipeBusyRetry)
            .Because("a stop that meets a busy pipe waits for a free place");

        // Up to the last look before the place is there.
        clock.Advance(IntoTheBound - ProcessBounds.PipeBusyRetry);
        _ = await ArmedAsync(clock, stopping, timers: 3);

        using var silent = NamedPipes.CreateStreamInstance(pipe);

        var looks = clock.TimersCreated;

        clock.Advance(ProcessBounds.PipeBusyRetry);

        var left = await ArmedAsync(clock, stopping, timers: looks + 1);

        // The last look can come a moment early on this clock, and never more than one pause.
        await Assert.That(left).IsGreaterThanOrEqualTo(Rest).Because("the question has less than was left of the one bound");
        await Assert.That(left).IsLessThanOrEqualTo(Rest + ProcessBounds.PipeBusyRetry).Because("the question has more than was left of the one bound");

        clock.Advance(left);

        var (outcome, detail) = await stopping.WaitAsync(TestDefaults.InProcessHang);

        // Without the words about a busy pipe, so the free place was taken and asked.
        await Assert.That(outcome).IsEqualTo(BackgroundStopOutcome.NotAsked).Because(detail);
        await Assert.That(detail).IsEqualTo(Unanswered);
    }

    /// <summary>What the stop says of this test host, which outlives every bound.</summary>
    private static string StillClosing { get; } = string.Create(
        CultureInfo.InvariantCulture,
        $"BrowserAI's background, pid {Environment.ProcessId}, was asked to stop and was still closing its sessions after 45 s, when the hook moved on.");

    /// <summary>What the stop says of a background that took the question and never answered.</summary>
    private const string Unanswered = "BrowserAI's background could not be asked to stop: No answer came within 45 s.";

    /// <summary>
    /// How long the stop's newest wait has on its clock, once it has armed that many timers in all. It fails when
    /// the stop returns before.
    /// </summary>
    private static async Task<TimeSpan> ArmedAsync(ManualClock clock, Task<(BackgroundStopOutcome Outcome, string Detail)> stopping, int timers)
    {
        await WaitUntilAsync(
            () => stopping.IsCompleted || (clock.TimersCreated >= timers && clock.UntilTheNewestTimerFires() is not null),
            "the stop neither returned nor armed its next wait");

        if (stopping.IsCompleted)
        {
            var (outcome, detail) = await stopping;

            Assert.Fail($"The stop returned without waiting: {outcome}, {detail}");
        }

        return clock.UntilTheNewestTimerFires() ?? throw new InvalidOperationException("The stop's newest wait ended although the clock stood still.");
    }

    /// <summary>
    /// The background's end of one connection: reads the question, says so, and answers once it is told to.
    /// </summary>
    private static async Task AnswerAsync(string pipe, string answer, TaskCompletionSource? read, Task goOn)
    {
        // Before the first wait, so that the pipe is there when this call returns its task.
        using var server = NamedPipes.CreateStreamServer(pipe);
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        if (!await NamedPipes.WaitForClientAsync(server, hang.Token))
        {
            return;
        }

        await using var stream = new FileStream(server, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);

        var one = new byte[1];

        while (await stream.ReadAsync(one, hang.Token) is 1 && one[0] is not (byte)'\n')
        {
        }

        _ = read?.TrySetResult();
        await goOn.WaitAsync(hang.Token);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(answer + "\n"), hang.Token);
        await stream.FlushAsync(hang.Token);
    }
}
