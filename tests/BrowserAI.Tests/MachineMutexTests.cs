// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>What the thread that owns a machine-wide mutex does when it cannot release it.</summary>
internal sealed class MachineMutexTests
{
    /// <summary>
    /// A mutex disposed while its hold still stands is an error for whoever ends the hold, and
    /// the next waiter is told the mutex was abandoned.
    /// </summary>
    /// <remarks>
    /// <b>Without the catch on the owner thread this arm does not go red, it ends the test
    /// program</b>: the release throws <c>ObjectDisposedException</c> on a thread nothing else
    /// runs on, and an exception nothing catches there ends a .NET process. A planted defect
    /// showed that on 2026-10-12. No path in the product disposes a held mutex, so the misuse is
    /// made here by hand.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AMutexDisposedUnderItsHoldIsAnErrorOfTheHoldAndNotTheEndOfTheProcess()
    {
        var name = $"{LockScopes.GlobalPrefix}BrowserAI-Tests-{Guid.NewGuid():N}";

        // The second handle keeps the kernel object, so what the first leaves behind can be read.
        using var other = MachineMutex.Create(name);
        var mutex = MachineMutex.Create(name);

        try
        {
            var hold = await mutex.HoldAsync(LockScopes.NeverWaits);

            await Assert.That(hold.Held).IsTrue();

            mutex.Dispose();

            _ = await Assert.ThrowsAsync<ObjectDisposedException>(async () => await hold.DisposeAsync());

            // A hold ends once: a second disposal is the no-op it always was.
            await hold.DisposeAsync();
        }
        finally
        {
            mutex.Dispose();
        }

        await using var next = await other.HoldAsync(TestDefaults.InProcessHang);

        await Assert.That(next.Acquisition).IsEqualTo(MutexAcquisition.AcquiredAbandoned);
    }
}
