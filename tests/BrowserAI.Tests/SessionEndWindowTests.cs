// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The background's hidden window: what it is told, and that Windows waits for the answer. A process has one such
/// window, so these tests run one after the other.
/// </summary>
[NotInParallel(nameof(SessionEndWindow))]
internal sealed class SessionEndWindowTests
{
    /// <summary>
    /// Windows ends the process when the answer to a sign-out returns, and only the sign-out closes the browsers.
    /// </summary>
    /// <remarks>
    /// The clock of the disposal stands still in both tests, so that it cannot give up while the PC is late with a message.
    /// <see cref="EndAsync"/> moves it when the test is over.
    /// </remarks>
    [Test]
    public async Task ASignOutThatComesWhileARequestToCloseIsToldIsToldAtOnceAndWaitedFor()
    {
        var told = new ConcurrentQueue<SessionEndNotice>();
        var closeTold = new TaskCompletionSource();
        var signOutTold = new TaskCompletionSource();
        var clock = new ManualClock();

        await using var window = await SessionEndWindow.CreateAsync(
            notice =>
            {
                told.Enqueue(notice);
                return notice is SessionEndNotice.SessionEnding ? signOutTold.Task : closeTold.Task;
            },
            clock);

        try
        {
            // Each a second time as well: nothing is told twice while it is being told.
            await Assert.That(TopLevelWindows.Close(window.Handle)).IsTrue();
            await Assert.That(TopLevelWindows.Close(window.Handle)).IsTrue();
            await Assert.That(TopLevelWindows.SayTheSessionIsEnding(window.Handle)).IsTrue();

            await WaitUntilAsync(() => told.Count is 2, $"the window was told {string.Join(", ", told)}");

            await Assert.That(string.Join(", ", told)).IsEqualTo("CloseRequested, SessionEnding");

            // The first has its answer, and the window still waits for the second's.
            closeTold.SetResult();

            var leaving = window.DisposeAsync().AsTask();
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            await Assert.That(leaving.IsCompleted).IsFalse();

            signOutTold.SetResult();
            await leaving.WaitAsync(TestDefaults.InProcessHang);

            await Assert.That(told.Count).IsEqualTo(2);
        }
        finally
        {
            _ = closeTold.TrySetResult();
            _ = signOutTold.TrySetResult();
            await EndAsync(window, clock);
        }
    }

    /// <summary>
    /// A sign-out that comes behind the disposal is told, so the window has read that it may leave by then. While a
    /// sign-out is told nothing else is, so the test above has no such sign and goes by a time.
    /// </summary>
    [Test]
    public async Task ADisposalThatComesWhileSomethingIsToldWaitsForItAndStillHearsASignOut()
    {
        var told = new ConcurrentQueue<SessionEndNotice>();
        var closeTold = new TaskCompletionSource();
        var clock = new ManualClock();

        await using var window = await SessionEndWindow.CreateAsync(
            notice =>
            {
                told.Enqueue(notice);
                return notice is SessionEndNotice.SessionEnding ? Task.CompletedTask : closeTold.Task;
            },
            clock);

        try
        {
            await Assert.That(TopLevelWindows.Close(window.Handle)).IsTrue();
            await WaitUntilAsync(() => told.Count is 1, "the window was never told that it should close");

            var leaving = window.DisposeAsync().AsTask();

            await Assert.That(TopLevelWindows.SayTheSessionIsEnding(window.Handle)).IsTrue();
            await WaitUntilAsync(() => told.Count is 2 || leaving.IsCompleted, "the window neither left nor heard the sign-out");

            await Assert.That(leaving.IsCompleted).IsFalse().Because("the window left while a notice was still being told");
            await Assert.That(string.Join(", ", told)).IsEqualTo("CloseRequested, SessionEnding");

            closeTold.SetResult();
            await leaving.WaitAsync(TestDefaults.InProcessHang);

            await Assert.That(told.Count).IsEqualTo(2);
        }
        finally
        {
            _ = closeTold.TrySetResult();
            await EndAsync(window, clock);
        }
    }

    /// <summary>A notice that is never answered holds the end of the process up for the program's own bound, and no longer.</summary>
    [Test]
    public async Task ADisposalGivesUpOnANoticeThatIsNeverAnswered()
    {
        var clock = new ManualClock();
        var told = new TaskCompletionSource<SessionEndNotice>(TaskCreationOptions.RunContinuationsAsynchronously);
        var answered = new TaskCompletionSource();

        await using var window = await SessionEndWindow.CreateAsync(
            notice =>
            {
                told.SetResult(notice);
                return answered.Task;
            },
            clock);

        try
        {
            await Assert.That(TopLevelWindows.Close(window.Handle)).IsTrue();
            _ = await told.Task.WaitAsync(TestDefaults.InProcessHang);

            var leaving = window.DisposeAsync().AsTask();

            clock.Advance(ProcessBounds.SessionEndWindowLeaveBound - TimeSpan.FromTicks(ManualClock.OneTick));
            await Assert.That(leaving.IsCompleted).IsFalse();

            clock.AdvanceTicks(ManualClock.OneTick);
            await leaving.WaitAsync(TestDefaults.InProcessHang);
        }
        finally
        {
            _ = answered.TrySetResult();
            await EndAsync(window, clock);
        }
    }

    /// <summary>
    /// Ends the window of a test that is over, also of one that failed before its own disposal. A window whose thread hangs
    /// is given up at once, because nobody else moves the clock that the disposal waits on.
    /// </summary>
    private static async Task EndAsync(SessionEndWindow window, ManualClock clock)
    {
        var leaving = window.DisposeAsync().AsTask();

        clock.Advance(ProcessBounds.SessionEndWindowLeaveBound);
        await leaving.WaitAsync(TestDefaults.InProcessHang);
    }
}
