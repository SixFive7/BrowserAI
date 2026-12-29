// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The calls to Windows' notifications, with a call that does not come back. No call here reaches Windows'
/// notifications.
/// </summary>
internal sealed class ToastCallsTests
{
    /// <summary>
    /// While a call hangs, the ones after it are refused in time and start no thread. Once it comes back, what it did
    /// is taken back, because its caller was told that it had failed, and the next call runs.
    /// </summary>
    [Test]
    public async Task ACallThatHangsKeepsItsTurnAndIsTakenBackWhenItComesBackTooLate()
    {
        var started = new List<Action>();
        var done = new List<string>();

        // Each call is started here only when the test runs it, so until then it hangs.
        using var calls = new ToastCalls(TimeSpan.FromMilliseconds(50), started.Add);

        Task<int> callAsync(string name) => calls.RunAsync(() => Say(done, name), undo: () => _ = Say(done, $"{name} taken back"));

        await Assert.That(async () => await callAsync("show")).Throws<TimeoutException>();
        await Assert.That(async () => await callAsync("remove")).Throws<TimeoutException>();
        await Assert.That(async () => await callAsync("show again")).Throws<TimeoutException>();
        await Assert.That(started.Count).IsEqualTo(1).Because("a call was started beside one that had not come back");

        started[0]();

        await Assert.That(string.Join('|', done)).IsEqualTo("show|show taken back");

        // The turn is free again.
        await Assert.That(async () => await callAsync("late")).Throws<TimeoutException>();
        await Assert.That(started.Count).IsEqualTo(2);
    }

    /// <summary>On its own thread a call gives its answer or its failure to the caller, and one in time is not taken back.</summary>
    [Test]
    public async Task ACallOnItsOwnThreadAnswersItsCaller()
    {
        using var calls = new ToastCalls(TestDefaults.InProcessHang);
        var undone = 0;

        await Assert.That(await calls.RunAsync(() => Environment.CurrentManagedThreadId, undo: () => undone++)).IsNotEqualTo(Environment.CurrentManagedThreadId);
        await Assert.That(async () => await calls.RunAsync<int>(() => throw new InvalidOperationException("Windows said no."))).Throws<InvalidOperationException>();
        await Assert.That(await calls.RunAsync(() => 7, undo: () => undone++)).IsEqualTo(7);
        await Assert.That(undone).IsEqualTo(0);
    }

    /// <summary>A call whose thread Windows does not start fails for its caller, and gives its turn to the next one.</summary>
    [Test]
    public async Task ACallThatCannotBeStartedGivesItsTurnBack()
    {
        var starts = 0;

        using var calls = new ToastCalls(TestDefaults.InProcessHang, call =>
        {
            if (++starts is 1)
            {
                throw new InvalidOperationException("no thread");
            }

            call();
        });

        await Assert.That(async () => await calls.RunAsync(() => 1)).Throws<InvalidOperationException>();
        await Assert.That(await calls.RunAsync(() => 2)).IsEqualTo(2);
        await Assert.That(starts).IsEqualTo(2);
    }

    private static int Say(List<string> done, string what)
    {
        done.Add(what);
        return done.Count;
    }
}
