// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The suite's hand-moved clock, when a step meets code that arms its timers on another thread.
/// </summary>
/// <remarks>
/// Each test but the last forces one order on one thread through <see cref="ManualClock.AtTheNextChoice"/>, so
/// nothing in them depends on timing.
/// </remarks>
internal sealed class ManualClockTests
{
    private static readonly long Second = TimeSpan.FromSeconds(1).Ticks;

    /// <summary>
    /// A timer disarmed after the clock chose it, and before the clock moved to its due, ends the step
    /// without an error. It is fired once, as a real timer's tick that is already with the thread pool, and
    /// not at all when it was disposed.
    /// </summary>
    /// <remarks>
    /// A timer's <c>Change</c> and <c>Dispose</c> take the timer's own lock and not the clock's, so another
    /// thread can disarm a timer between the clock's choice and its move.
    /// </remarks>
    [Test]
    public async Task ATimerDisarmedAfterTheClockChoseItEndsTheStepWithoutAnError()
    {
        var clock = new ManualClock();
        var fired = new List<string>();

        using var disarmed = clock.CreateTimer(_ => fired.Add("disarmed"), null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        using var disposed = clock.CreateTimer(_ => fired.Add("disposed"), null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);

        clock.AtTheNextChoice(static chosen => _ = chosen.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan));
        clock.Advance(TimeSpan.FromMilliseconds(1500));

        await Assert.That(clock.GetTimestamp()).IsEqualTo(Second * 3 / 2);
        await Assert.That(string.Join(", ", fired)).IsEqualTo("disarmed");

        clock.AtTheNextChoice(static chosen => chosen.Dispose());
        clock.Advance(TimeSpan.FromSeconds(1));

        await Assert.That(clock.GetTimestamp()).IsEqualTo(Second * 5 / 2);
        await Assert.That(string.Join(", ", fired)).IsEqualTo("disarmed").Because("a disposed timer of this clock never fires");
    }

    /// <summary>
    /// A timer armed during a step from a reading the step has already left behind fires late, at the
    /// clock's own reading, and the clock never reads earlier than it already has.
    /// </summary>
    /// <remarks>
    /// A timer's <c>Change</c> reads the clock before it takes its own lock, so a thread that arms a timer
    /// during a step can write a due that the step has passed. A real timer whose moment has passed fires
    /// at once.
    /// </remarks>
    [Test]
    public async Task ATimerArmedFromAReadingAStepHadLeftFiresLateAndTheClockNeverMovesBack()
    {
        var clock = new ManualClock();
        var readings = new List<string>();

        using var late = clock.CreateTimer(_ => readings.Add("late at " + Ticks(clock.GetTimestamp())), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        using var first = clock.CreateTimer(_ => readings.Add("first at " + Ticks(clock.GetTimestamp())), null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);

        clock.AtTheNextChoice(chosen => _ = late.Change(TimeSpan.FromMilliseconds(500), Timeout.InfiniteTimeSpan));
        clock.Advance(TimeSpan.FromSeconds(5));

        await Assert.That(string.Join(", ", readings)).IsEqualTo($"first at {Ticks(Second)}, late at {Ticks(Second)}");
        await Assert.That(clock.GetTimestamp()).IsEqualTo(Second * 5);
    }

    /// <summary>
    /// A timer armed again after the clock chose it runs the tick that was chosen and fires again at its
    /// new due, as a real timer does.
    /// </summary>
    [Test]
    public async Task ATimerReArmedAfterTheClockChoseItRunsTheChosenTickAndFiresAgainAtItsNewDue()
    {
        var clock = new ManualClock();
        var fired = new List<string>();

        using var timer = clock.CreateTimer(_ => fired.Add(Ticks(clock.GetTimestamp())), null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);

        clock.AtTheNextChoice(static chosen => _ = chosen.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan));
        clock.Advance(TimeSpan.FromSeconds(5));

        await Assert.That(string.Join(", ", fired)).IsEqualTo($"{Ticks(Second)}, {Ticks(Second * 2)}");
        await Assert.That(clock.GetTimestamp()).IsEqualTo(Second * 5);
    }

    /// <summary>A timer that this clock knows of has its due time: nobody finds it made and not yet armed.</summary>
    /// <remarks>
    /// Code under test makes its timers on threads of its own, and a test moves the clock once it sees that one
    /// was made. That step would be lost on a timer without a due time, and nobody makes a second one. No order
    /// can be forced here, so timers are made until another thread has looked many times just after a new one was: a
    /// clock that breaks this is caught nearly always, and one that holds it always passes.
    /// </remarks>
    [Test]
    public async Task ATimerThatTheClockKnowsOfHasItsDueTime()
    {
        const int Looks = 2_000;

        var clock = new ManualClock();
        using var first = clock.CreateTimer(static _ => { }, null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);

        var looks = 0;
        var seen = clock.TimersCreated;
        var withoutADueTime = 0;
        var making = Task.Run(() => Enumerable.Range(0, int.MaxValue)
            .TakeWhile(_ => Volatile.Read(ref looks) < Looks)
            .Select(_ => clock.CreateTimer(static _ => { }, null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan))
            .ToArray());

        while (!making.IsCompleted)
        {
            withoutADueTime += clock.UntilTheNewestTimerFires() is null ? 1 : 0;

            if (clock.TimersCreated is var made && made != seen)
            {
                seen = made;
                _ = Interlocked.Increment(ref looks);
            }
        }

        await Assert.That((await making).Length).IsGreaterThanOrEqualTo(Looks);
        await Assert.That(withoutADueTime).IsEqualTo(0);
    }

    private static string Ticks(long ticks) => ticks.ToString(CultureInfo.InvariantCulture);
}
