// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Proxy;
using BrowserAI.Tests.Harness;
using ModelContextProtocol.Protocol;

namespace BrowserAI.Tests;

/// <summary>
/// The order of a session's calls when some of them step out of it for a while. That they reach the browser in order is
/// tested over a connection, in <see cref="SlowCallTests"/> and <see cref="DownloadWaitTests"/>.
/// </summary>
internal sealed class CallTurnsTests
{
    private const string Session = @"X:\SESSION";

    /// <summary>
    /// The calls behind the two that step aside go first. The two come back behind them and in the order they came, also
    /// when the later one was the first to step aside and the first to be ready.
    /// </summary>
    [Test]
    public async Task CallsThatStepAsideLetTheOthersGoAndComeBackInTheirOrder()
    {
        var (first, second, third) = ThreeCalls();

        var secondSteps = second.StepAsideAsync(CancellationToken.None);

        await Assert.That(secondSteps.IsCompleted).IsFalse().Because("the second call stepped out before the first one, which came earlier");

        var firstAside = await first.StepAsideAsync(CancellationToken.None).WaitAsync(TestDefaults.InProcessHang);
        var secondAside = await secondSteps.WaitAsync(TestDefaults.InProcessHang);

        await third.Comes.WaitAsync(TestDefaults.InProcessHang);

        var secondReturns = secondAside.StepBackAsync(CancellationToken.None);

        await Assert.That(secondReturns.IsCompleted).IsFalse().Because("the second call came back before the first one");

        var firstBack = await firstAside.StepBackAsync(CancellationToken.None).WaitAsync(TestDefaults.InProcessHang);
        var secondBack = await secondReturns.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(firstBack.Comes.IsCompleted).IsFalse().Because("a call came back before one that was in the line");
        third.Pass();
        await firstBack.Comes.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(secondBack.Comes.IsCompleted).IsFalse();
        firstBack.Pass();
        await secondBack.Comes.WaitAsync(TestDefaults.InProcessHang);
    }

    /// <summary>A call that is cancelled before its turn keeps its place until it is passed on, and one that ends while it stands aside holds up nobody.</summary>
    [Test]
    public async Task ACallThatEndsOnItsWayHoldsUpNobody()
    {
        var (first, second, third) = ThreeCalls();

        using var cancelled = new CancellationTokenSource();

        var secondSteps = second.StepAsideAsync(cancelled.Token);

        await cancelled.CancelAsync();
        await Assert.That(async () => await secondSteps).Throws<OperationCanceledException>();

        var firstAside = await first.StepAsideAsync(CancellationToken.None).WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(third.Comes.IsCompleted).IsFalse().Because("the second call still has its place");
        second.Pass();

        var thirdAside = await third.StepAsideAsync(CancellationToken.None).WaitAsync(TestDefaults.InProcessHang);

        firstAside.Pass();

        var thirdBack = await thirdAside.StepBackAsync(CancellationToken.None).WaitAsync(TestDefaults.InProcessHang);

        await thirdBack.Comes.WaitAsync(TestDefaults.InProcessHang);
    }

    /// <summary>
    /// A call that finds in its turn what an earlier one still waits for sees that one until it has gone, also when it is
    /// back in the line, and goes behind it by stepping aside as well.
    /// </summary>
    [Test]
    public async Task ACallSeesAnEarlierOneThatSteppedAsideUntilThatOneHasGone()
    {
        var (first, second, third) = ThreeCalls();

        await Assert.That(first.OneStoodAsideBefore).IsFalse();

        var firstAside = await first.StepAsideAsync(CancellationToken.None).WaitAsync(TestDefaults.InProcessHang);

        await second.Comes.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(second.OneStoodAsideBefore).IsTrue();

        // Behind the second call, which would go first if it did not ask.
        var firstBack = await firstAside.StepBackAsync(CancellationToken.None).WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(second.OneStoodAsideBefore).IsTrue();

        var secondAside = await second.StepAsideAsync(CancellationToken.None).WaitAsync(TestDefaults.InProcessHang);
        var secondBack = await secondAside.StepBackAsync(CancellationToken.None).WaitAsync(TestDefaults.InProcessHang);

        third.Pass();
        await firstBack.Comes.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(secondBack.Comes.IsCompleted).IsFalse().Because("the second call came before the first one, which stepped aside earlier");

        firstBack.Pass();
        firstBack.Pass();
        await secondBack.Comes.WaitAsync(TestDefaults.InProcessHang);
        secondBack.Pass();

        await Assert.That(third.OneStoodAsideBefore).IsFalse().Because("both calls that stepped aside have gone");
    }

    private static (CallTurn First, CallTurn Second, CallTurn Third) ThreeCalls()
    {
        var turns = new CallTurns();

        return (at(1), at(2), at(3));

        CallTurn at(long id)
        {
            var call = new RequestId(id);

            turns.Arrived(call, Session);
            return turns.Take(call) ?? throw new InvalidOperationException($"Call {id.ToString(CultureInfo.InvariantCulture)} got no turn.");
        }
    }
}
