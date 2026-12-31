// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using BrowserAI.Interop;
using BrowserAI.Sessions;

namespace BrowserAI.Tests;

/// <summary>
/// What <see cref="CoalescableTimer"/> gives Windows. That a timer fires, and stops when it is disposed, is in
/// <c>VisibleInputWatchTests</c>.
/// </summary>
internal sealed class CoalescableTimerTests
{
    /// <summary>
    /// The first firing is one period away, and every next one a period later. A busy PC runs firings late, so the moments
    /// at which a real timer fires cannot tell a wrong period from a late firing.
    /// </summary>
    [Test]
    public async Task WindowsIsGivenOnePeriodForTheFirstFiringAndForEveryNextOne()
    {
        var given = new ConcurrentQueue<(long Due, int Period, uint Tolerance)>();

        using var timer = CoalescableTimer.Start(
            SessionTimes.VisibleInputCheckInterval,
            SessionTimes.VisibleInputCheckTolerance,
            static () => { },
            new CoalescableTimer.CallOfWindows((_, in due, period, _, _, _, tolerance) =>
            {
                given.Enqueue((due, period, tolerance));
                return true;
            }));

        // A time from now is negative for Windows, in units of 100 ns. The other two are in milliseconds.
        await Assert.That(given.ToList()).IsEquivalentTo([(
            -SessionTimes.VisibleInputCheckInterval.Ticks,
            (int)SessionTimes.VisibleInputCheckInterval.TotalMilliseconds,
            (uint)SessionTimes.VisibleInputCheckTolerance.TotalMilliseconds)]);
    }
}
