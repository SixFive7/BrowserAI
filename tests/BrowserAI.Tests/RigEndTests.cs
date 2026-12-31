// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A rig comes apart also when its test left a call that waits on the test's own clock, as an assertion that fails
/// does. Without that the run waits for ever and says nothing.
/// </summary>
internal sealed class RigEndTests
{
    /// <summary>What waits on the test's clock is let go by moving that clock, timer by timer.</summary>
    [Test]
    public async Task AStepThatWaitsOnTheTestsClockIsEndedByMovingIt()
    {
        _ = Patience.KeepApart();
        RigEnd.QuietBeforeTheClockMoves = TimeSpan.Zero;

        var clock = new ManualClock();
        var order = new List<string>();

        var ended = await RigEnd.RunAsync(
            "The suite's rig",
            clock,
            ("the step that waits twice", waitsTwiceAsync),
            ("the step after it", afterItAsync));

        await Assert.That(ended).IsTrue();
        await Assert.That(string.Join(' ', order)).IsEqualTo("waits after");
        await Assert.That(RigEnd.TakeFaults()).IsEmpty();

        async Task waitsTwiceAsync()
        {
            await Task.Delay(TimeSpan.FromMinutes(20), clock);
            await Task.Delay(TimeSpan.FromHours(2), clock);
            order.Add("waits");
        }

        Task afterItAsync()
        {
            order.Add("after");
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// A step that ends by itself finds the clock as the test left it. The quiet before the clock moves is as long as the
    /// whole limit here, so a step that is late on a busy PC does not have the clock moved for it.
    /// </summary>
    [Test]
    public async Task AStepThatEndsByItselfDoesNotMoveTheClock()
    {
        _ = Patience.KeepApart();
        RigEnd.QuietBeforeTheClockMoves = TestDefaults.InProcessHang;

        var clock = new ManualClock();
        var fired = 0;

        using var timer = clock.CreateTimer(_ => fired++, state: null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);

        var step = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ending = RigEnd.RunAsync("The suite's rig", clock, ("a step", () => step.Task));

        await Assert.That(ending.IsCompleted).IsFalse();
        await Assert.That(fired).IsEqualTo(0);

        step.SetResult();

        await Assert.That(await ending).IsTrue();
        await Assert.That(fired).IsEqualTo(0);
    }

    /// <summary>
    /// A step that nothing can end is given up on, with a sentence that names it, and the steps after it are left. The
    /// fault waits for the end of the test, so that it does not take the place of an assertion that failed.
    /// </summary>
    [Test]
    public async Task AStepThatNeverEndsIsNamedAndTheRestIsLeft()
    {
        _ = Patience.KeepApart();
        RigEnd.QuietBeforeTheClockMoves = TimeSpan.Zero;

        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var later = false;

        var ended = await RigEnd.RunAsync(
            "The suite's rig",
            new ManualClock(),
            TimeSpan.FromMilliseconds(100),
            [
                ("the step that hangs", () => never.Task),
                ("the step after it", () =>
                {
                    later = true;
                    return Task.CompletedTask;
                }),
            ]);

        await Assert.That(ended).IsFalse();
        await Assert.That(later).IsFalse();

        var fault = await Assert.That(RigEnd.TakeFaults()).HasSingleItem();

        await Assert.That(fault).StartsWith("The suite's rig did not come apart. `the step that hangs` at ");
        await Assert.That(fault).Contains("and the limit is 0.1 s");

        never.SetResult();
    }

    /// <summary>What a step throws is the rig's failure, as it is without the steps.</summary>
    [Test]
    public async Task WhatAStepThrowsIsThrown()
    {
        _ = Patience.KeepApart();

        await Assert.That(async () => await RigEnd.RunAsync("The suite's rig", clock: null, ("a step", () => throw new IOException("the suite's own"))))
            .Throws<IOException>()
            .WithMessage("the suite's own", StringComparison.Ordinal);
    }

    /// <summary>
    /// The whole rig: a test leaves while an init waits on its clock for the browser's child, and that wait takes no
    /// cancellation. The server waits for the call, and nobody else moves the clock.
    /// </summary>
    [Test]
    public async Task ARigWhoseCallStillWaitsOnTheTestsClockComesApart()
    {
        _ = Patience.KeepApart();
        RigEnd.QuietBeforeTheClockMoves = TimeSpan.FromSeconds(1);

        var clock = new ManualClock();
        var waits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        {
            await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, clock: clock);
            await using var rig = await SessionHostRig.StartAsync(sessions, environment => environment with
            {
                ConnectChild = async (_, _, _, _, _) =>
                {
                    var delay = Task.Delay(TimeSpan.FromMinutes(20), clock, CancellationToken.None);

                    _ = waits.TrySetResult();
                    await delay;

                    throw new IOException("the suite's child came too late");
                },
            });

            var connection = await rig.ConnectAsync();

            _ = await connection.Client.BeginAsync("tools/call", new JsonObject
            {
                ["name"] = SessionToolSurface.Init,
                ["arguments"] = new JsonObject
                {
                    ["directory"] = Path.Combine(sessions.Root, "left-waiting"),
                    ["purpose"] = "the session whose browser waits on the test's clock",
                    ["headed"] = false,
                    ["transcript"] = false,
                    ["captureNetwork"] = false,
                    ["idleMinutes"] = 10,
                },
            });
            await waits.Task.WaitAsync(TestDefaults.InProcessHang);
        }

        await Assert.That(RigEnd.TakeFaults()).IsEmpty();

        // The test never moves it, so the disposal did. BrowserAI lets go of the call at limits of its own on that clock.
        await Assert.That(clock.GetUtcNow() - DateTimeOffset.UnixEpoch).IsGreaterThan(TimeSpan.Zero);
    }
}
