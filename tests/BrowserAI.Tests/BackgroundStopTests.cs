// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Coordination;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The uninstall hook's stop when nothing serves the pipe, when the background answers and does not end in
/// time, and when something takes the connection and refuses or never answers.
/// </summary>
/// <remarks>
/// The hook goes on to remove the task and the registrations whichever it is, so the outcome is only a
/// sentence in its log. A stop that returns with its answer asks here with
/// <see cref="TestDefaults.InProcessHang"/>, because a shorter bound would only say that the PC is busy.
/// </remarks>
internal sealed class BackgroundStopTests
{
    /// <summary>How long a stop waits here when no answer is coming, so the wait is meant to run out.</summary>
    private static TimeSpan Bound => CoordinatorProtocol.HandOutBound;

    /// <summary>
    /// Two thirds of the stop's own bound: how far into it the background answers or the pipe has a place, and
    /// how long the wait lasts that the stop is held against.
    /// </summary>
    private static TimeSpan TwoThirds => BackgroundStop.Bound * 2 / 3;

    /// <summary>
    /// The record names this test host, which stays alive, and the in-process background answers the stop and
    /// ends nothing, so the bound runs out.
    /// </summary>
    [Test]
    public async Task AnAnsweredStopWhoseBackgroundRunsOnIsStillRunningAndNoPipeIsNoneRunning()
    {
        using var data = await ScratchDirectory.CreateAsync("background-stop-still-running");

        var pipe = PublishedBackground.NewPipeName();
        var record = BackgroundRecord.PathFor(data.Path, pipe);

        var (none, noneSaid) = await BackgroundStop.AskAndWaitAsync(pipe, record, Bound);

        await Assert.That(none).IsEqualTo(BackgroundStopOutcome.NoneRunning).Because(noneSaid);
        await Assert.That(noneSaid).IsEqualTo("No BrowserAI background was running, so none was stopped.");

        await using var background = await BackgroundServerRig.StartAsync(pipe);

        // Answered, with no record to name the process: asked, and waited for by nobody.
        var (unwaited, unwaitedSaid) = await BackgroundStop.AskAndWaitAsync(pipe, record, TestDefaults.InProcessHang);

        await Assert.That(unwaited).IsEqualTo(BackgroundStopOutcome.NotWaitedFor).Because(unwaitedSaid);
        await Assert.That(unwaitedSaid).IsEqualTo("BrowserAI's background was asked to stop; its record named no process to wait for.");

        _ = await BackgroundRecord.StartedAsync(record, BackgroundServerRig.Build, "image", HandWrittenRecord.StartedAt);

        var (outcome, detail) = await BackgroundStop.AskAndWaitAsync(pipe, record, BackgroundStop.Bound);

        await Assert.That(outcome).IsEqualTo(BackgroundStopOutcome.StillRunning).Because(detail);
        await Assert.That(detail).IsEqualTo(string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"BrowserAI's background, pid {Environment.ProcessId}, was asked to stop and was still closing its sessions after {BackgroundStop.Bound.TotalSeconds:0} s, when the hook moved on."));
        await Assert.That(background.Verbs.Stops).IsEqualTo(2).Because("the background was not asked both times");
    }

    /// <summary>The hook goes on without the background, and its log says whose the pipe is.</summary>
    [Test]
    public async Task AStopThatMeetsAnotherAccountsPipeAsksNothingAndSaysWhoseItIs()
    {
        using var data = await ScratchDirectory.CreateAsync("background-stop-not-ours");

        var (outcome, detail) = await BackgroundStop.AskAndWaitAsync(AnotherAccountsPipe.Name, BackgroundRecord.PathFor(data.Path, AnotherAccountsPipe.Name), TestDefaults.InProcessHang);

        await Assert.That(outcome).IsEqualTo(BackgroundStopOutcome.NotAsked).Because(detail);
        await Assert.That(detail).IsEqualTo($"BrowserAI's background could not be asked to stop: {BackgroundPipe.TakenBy(AnotherAccountsPipe.Owner())}");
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
            var (outcome, detail) = await BackgroundStop.AskAndWaitAsync(silentPipe, BackgroundRecord.PathFor(data.Path, silentPipe), Bound);

            await Assert.That(outcome).IsEqualTo(BackgroundStopOutcome.NotAsked).Because(detail);
            await Assert.That(detail).StartsWith("BrowserAI's background could not be asked to stop: No answer came within ");
        }

        // Answers with a refusal.
        const string Refused = "The suite's stand-in refuses to stop.";
        var refusingPipe = PublishedBackground.NewPipeName();

        using var refusing = NamedPipes.CreateStreamServer(refusingPipe);

        var answering = Task.Run(async () =>
        {
            using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

            if (!await NamedPipes.WaitForClientAsync(refusing, hang.Token))
            {
                return;
            }

            await using var stream = new FileStream(refusing, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);

            var one = new byte[1];

            while (await stream.ReadAsync(one, hang.Token) is 1 && one[0] is not (byte)'\n')
            {
            }

            var refusal = """{"jsonrpc":"2.0","id":"browserai/start-1","error":{"code":-32601,"message":"The suite's stand-in refuses to stop."}}""" + "\n";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(refusal), hang.Token);
            await stream.FlushAsync(hang.Token);
        });

        // It returns when the refusal arrives, so its bound is a hang detector.
        var (refusedOutcome, refusedDetail) = await BackgroundStop.AskAndWaitAsync(refusingPipe, BackgroundRecord.PathFor(data.Path, refusingPipe), TestDefaults.InProcessHang);

        await answering.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(refusedOutcome).IsEqualTo(BackgroundStopOutcome.NotAsked).Because(refusedDetail);
        await Assert.That(refusedDetail).IsEqualTo($"BrowserAI's background could not be asked to stop: {Refused}");
    }

    /// <summary>
    /// Velopack gives the uninstall hook 60 seconds. A bound that began again at the answer would hold the hook
    /// past that, and what the hook does after the stop would be skipped.
    /// </summary>
    /// <remarks>
    /// It asserts an order and no time. The stand-in answers two thirds into the bound, and a wait of two thirds
    /// of the bound starts then. A stop with one bound ends a third of it before that wait, and one that began
    /// again ends a third after it, so a busy PC may run either one that much late.
    /// </remarks>
    [Test]
    public async Task AStopAnsweredLateWaitsForTheEndWithWhatIsLeftOfItsOneBound()
    {
        using var data = await ScratchDirectory.CreateAsync("background-stop-answered-late");

        var pipe = PublishedBackground.NewPipeName();
        var record = BackgroundRecord.PathFor(data.Path, pipe);

        _ = await BackgroundRecord.StartedAsync(record, BackgroundServerRig.Build, "image", HandWrittenRecord.StartedAt);

        using var late = NamedPipes.CreateStreamServer(pipe);
        using var over = new CancellationTokenSource();

        var answering = Task.Run(async () =>
        {
            using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

            if (!await NamedPipes.WaitForClientAsync(late, hang.Token))
            {
                return;
            }

            await using var stream = new FileStream(late, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);

            var one = new byte[1];

            while (await stream.ReadAsync(one, hang.Token) is 1 && one[0] is not (byte)'\n')
            {
            }

            await Task.Delay(TwoThirds, over.Token);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":"browserai/start-1","result":{}}""" + "\n"), over.Token);
            await stream.FlushAsync(over.Token);
        });

        var stopping = BackgroundStop.AskAndWaitAsync(pipe, record, BackgroundStop.Bound);

        await answering.WaitAsync(BackgroundStop.Bound + TestDefaults.InProcessHang);

        var first = await Task.WhenAny(stopping, Task.Delay(TwoThirds, over.Token));

        await Assert.That(ReferenceEquals(first, stopping)).IsTrue()
            .Because("the stop waited for the background's end with more than its one bound had left after the answer");

        await over.CancelAsync();

        var (outcome, detail) = await stopping;

        await Assert.That(outcome).IsEqualTo(BackgroundStopOutcome.StillRunning).Because(detail);
        await Assert.That(detail).IsEqualTo(string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"BrowserAI's background, pid {Environment.ProcessId}, was asked to stop and was still closing its sessions after {BackgroundStop.Bound.TotalSeconds:0} s, when the hook moved on."));
    }

    /// <summary>
    /// The same order as in the test above. The first place on the pipe is taken, and nobody answers on the
    /// second, which is made two thirds into the bound.
    /// </summary>
    [Test]
    public async Task AStopThatWaitedForAPlaceOnThePipeAsksWithWhatIsLeftOfItsOneBound()
    {
        using var data = await ScratchDirectory.CreateAsync("background-stop-busy-pipe");

        var pipe = PublishedBackground.NewPipeName();

        using var over = new CancellationTokenSource();
        using var taken = NamedPipes.CreateStreamServer(pipe);
        using var taker = NamedPipes.OpenClient(pipe, out var error, out _);

        await Assert.That(taker.IsInvalid).IsFalse().Because(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"the arm could not take the pipe's one place: Windows error {error}"));

        var stopping = BackgroundStop.AskAndWaitAsync(pipe, BackgroundRecord.PathFor(data.Path, pipe), BackgroundStop.Bound);

        await Task.Delay(TwoThirds, over.Token);

        await Assert.That(stopping.IsCompleted).IsFalse().Because("a stop that met a busy pipe did not wait for a free place");

        using var silent = NamedPipes.CreateStreamInstance(pipe);

        var first = await Task.WhenAny(stopping, Task.Delay(TwoThirds, over.Token));

        await Assert.That(ReferenceEquals(first, stopping)).IsTrue()
            .Because("the stop waited for its answer with more than its one bound had left once the pipe had a free place");

        await over.CancelAsync();

        var (outcome, detail) = await stopping;

        // Without the words about a busy pipe, so the free place was taken and asked.
        await Assert.That(outcome).IsEqualTo(BackgroundStopOutcome.NotAsked).Because(detail);
        await Assert.That(detail).IsEqualTo(string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"BrowserAI's background could not be asked to stop: No answer came within {BackgroundStop.Bound.TotalSeconds:0} s."));
    }
}
