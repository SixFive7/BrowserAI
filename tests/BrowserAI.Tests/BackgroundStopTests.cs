// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Coordination;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The uninstall hook's stop: what it says when nothing serves the pipe, when the
/// background answers and has not ended by the bound, and when something takes the
/// connection and refuses or never answers.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-10-10</b> for the two outcomes a reading of the code left untested on
/// 2026-10-09, <see cref="BackgroundStopOutcome.StillRunning"/> and
/// <see cref="BackgroundStopOutcome.NotAsked"/>; the ended outcome is the real
/// installer's arms', through a background the Task Scheduler started. The hook goes on
/// to remove the task and the registrations whichever it is, so the outcome is its log's
/// sentence and nothing else, and these arms hold the sentences.
/// </para>
/// <para>
/// <b>The bound is a person's start's on the same pipe</b>,
/// <see cref="CoordinatorProtocol.HandOutBound"/>, which a start hands to the same
/// <see cref="BackgroundClient.AskAsync"/>: an in-process background answers a stop well
/// inside it, and two arms wait it out once each, for a process that never ends and for
/// a question nothing answers. <i>Corrected 2026-10-11, with 34 d (previously "The bound
/// is the background's own on a first message, BackgroundServer.FirstFrameBound")</i>:
/// that bound is the relay's hold since that day, 150 s, so each of the two arms would
/// wait that long.
/// </para>
/// <para>
/// <b>The stop a stand-in refuses asks with the stop's own bound</b>,
/// <see cref="BackgroundStop.Bound"/>, 45 s, which is what the uninstall hook passes, and
/// returns as soon as the refusal arrives. <i>Corrected 2026-10-11, the maintainer's 53 as he
/// corrected it (previously every stop here asked with
/// <see cref="CoordinatorProtocol.HandOutBound"/>)</i>: in two full runs the refusing
/// stand-in had not answered when 10 s ran out, and the hazard index's row for it says what
/// is known. The two waits that run out on purpose, a question nothing answers and a process
/// that never ends, keep the 10 s, so the suite waits no longer for them.
/// </para>
/// <para>
/// <b>A stop that is answered asks with a hang detector</b>,
/// <see cref="TestDefaults.InProcessHang"/>, because it returns when the answer arrives and
/// the bound is then only how long a busy machine may keep that answer. <i>Corrected
/// 2026-12-28 (previously "The stop a stand-in refuses asks with the stop's own bound" and,
/// for the answered stop with no record, the 10 s)</i>. The stop that is answered and then
/// waits out a process that never ends has one bound for both, so it takes the stop's own
/// 45 s, <i>previously the 10 s</i>: an answer that came later than the 10 s was reported as
/// a question nobody answered.
/// </para>
/// </remarks>
internal sealed class BackgroundStopTests
{
    /// <summary>How long a stop here waits when no answer is coming, so the wait is meant to run out.</summary>
    private static TimeSpan Bound => CoordinatorProtocol.HandOutBound;

    /// <summary>
    /// Two thirds of the stop's own bound: how far into it the two arms about its one bound
    /// let the background answer or the pipe have a place, and how long the wait lasts that
    /// the stop is held against.
    /// </summary>
    private static TimeSpan TwoThirds => BackgroundStop.Bound * 2 / 3;

    /// <summary>
    /// A background that answers the stop and is still running when the bound runs out
    /// is <see cref="BackgroundStopOutcome.StillRunning"/>, named by the pid its record
    /// gave; one whose record names no process is
    /// <see cref="BackgroundStopOutcome.NotWaitedFor"/>; with no pipe served at all it is
    /// <see cref="BackgroundStopOutcome.NoneRunning"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The record names this test host</b>, which is alive for the whole arm and is
    /// held by its pid and creation time exactly as a background's would be; the in-process
    /// background answers the stop and ends nothing, so the bound runs out.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against a stop that called every answered stop ended.
    /// </para>
    /// <para>
    /// ⚠️ <b>The answered stop with no record to wait on was added the same day</b>, for
    /// the texts review's #141: it was reported as <see cref="BackgroundStopOutcome.Ended"/>,
    /// so the hook's log said a background ended that nothing had waited for. Planted red
    /// against the stop as it was, which answered that outcome.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // Answered, with no record to name the process: asked, and waited for by nobody. It
        // returns with the answer, so its bound is a hang detector.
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

    /// <summary>
    /// Something that takes the connection and never answers, and something that answers
    /// with a refusal, are each <see cref="BackgroundStopOutcome.NotAsked"/>, with what
    /// went wrong in the sentence.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Neither is a background of ours</b>, so neither is the in-process server, which
    /// answers every stop: each is the server end of a pipe this arm holds, one that never
    /// reads and one that reads the question and writes a refusal.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against a stop that called any answer it could not
    /// read nobody running.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // It returns when the refusal arrives, so its bound is a hang detector (2026-12-28,
        // previously the stop's own 45 s, by the maintainer's 53 of 2026-10-11).
        var (refusedOutcome, refusedDetail) = await BackgroundStop.AskAndWaitAsync(refusingPipe, BackgroundRecord.PathFor(data.Path, refusingPipe), TestDefaults.InProcessHang);

        await answering.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(refusedOutcome).IsEqualTo(BackgroundStopOutcome.NotAsked).Because(refusedDetail);
        await Assert.That(refusedDetail).IsEqualTo($"BrowserAI's background could not be asked to stop: {Refused}");
    }

    /// <summary>
    /// A background that answers late and does not end has what is left of the stop's one
    /// bound to end in, and no whole bound of its own after the answer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28</b>: the uninstall hook's 45 s began again at the answer, so a
    /// background that answered late held the hook past the 60 s Velopack gives it, and
    /// everything the hook does after the stop was skipped.
    /// </para>
    /// <para>
    /// <b>It asserts an order and no time.</b> The stand-in answers two thirds into the bound,
    /// and a wait of two thirds of the bound starts as the answer goes out. One bound leaves the
    /// stop a third, so it ends a third before that wait does, and a bound begun at the answer
    /// ends a third after it. A third of <see cref="BackgroundStop.Bound"/> is 15 s, which is
    /// how much later than asked a busy machine may run either one.
    /// </para>
    /// <para>
    /// <b>The record names this test host</b>, which never ends during the arm.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
    /// A stop that found every place on the pipe taken has what is left of its one bound for
    /// the answer once a place is free.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28, beside the arm above and by the same order</b>: the question's own
    /// bound began again once the pipe had a free place. The first place is taken by a client
    /// of this arm's, and the second, made two thirds into the bound, is one nobody answers on.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AStopThatWaitedForAPlaceOnThePipeAsksWithWhatIsLeftOfItsOneBound()
    {
        using var data = await ScratchDirectory.CreateAsync("background-stop-busy-pipe");

        var pipe = PublishedBackground.NewPipeName();

        using var over = new CancellationTokenSource();
        using var taken = NamedPipes.CreateStreamServer(pipe);
        using var taker = NamedPipes.OpenClient(pipe, out var error);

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
