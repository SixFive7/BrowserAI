// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Diagnostics;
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
    [Test]
    public async Task ASignOutThatComesWhileARequestToCloseIsToldIsToldAtOnceAndWaitedFor()
    {
        var told = new ConcurrentQueue<SessionEndNotice>();
        var closeTold = new TaskCompletionSource();
        var signOutTold = new TaskCompletionSource();

        var window = await SessionEndWindow.CreateAsync(notice =>
        {
            told.Enqueue(notice);
            return notice is SessionEndNotice.SessionEnding ? signOutTold.Task : closeTold.Task;
        });

        await using var scope = window;

        // Each a second time as well: nothing is told twice while it is being told.
        await Assert.That(TopLevelWindows.Close(window.Handle)).IsTrue();
        await Assert.That(TopLevelWindows.Close(window.Handle)).IsTrue();
        await Assert.That(TopLevelWindows.SayTheSessionIsEnding(window.Handle)).IsTrue();

        await WaitUntilAsync(() => told.Count is 2, $"the window was told {string.Join(", ", told)}");

        await Assert.That(string.Join(", ", told)).IsEqualTo("CloseRequested, SessionEnding");

        // The first has its answer, and the window still waits for the second's.
        closeTold.SetResult();

        var asked = Stopwatch.GetTimestamp();
        var leaving = window.DisposeAsync().AsTask();
        await Task.Delay(TimeSpan.FromMilliseconds(200));

        // A look that comes late can find that the disposal gave up, and then it has waited its whole bound.
        await Assert.That(leaving.IsCompleted && Stopwatch.GetElapsedTime(asked) < SessionEndWindow.LeaveBound).IsFalse();

        signOutTold.SetResult();
        await leaving.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(told.Count).IsEqualTo(2);
    }
}
