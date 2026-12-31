// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Takes a rig apart step by step, and always comes to an end.
/// </summary>
/// <remarks>
/// <para>
/// An assertion that fails leaves the test at once, also when a call still waits on the rig's
/// <see cref="ManualClock"/>. Nobody moves that clock any more, and the server waits for the call before it ends. So a
/// step that is not over after <see cref="QuietBeforeTheClockMoves"/> has the clock moved on for it, timer by timer.
/// </para>
/// <para>
/// A step that does not end then either is a fault of its own. It is thrown after the test and not from the disposal,
/// because an exception out of <c>await using</c> takes the place of the assertion that failed first.
/// </para>
/// </remarks>
internal static class RigEnd
{
    /// <summary>The faults of the tests that run now. A test's entry goes when the hook has read it.</summary>
    private static readonly ConditionalWeakTable<TestContext, ConcurrentQueue<string>> Faults = [];

    private static readonly AsyncLocal<TimeSpan?> QuietOfTheTest = new();

    /// <summary>
    /// How long a step has the clock as the test left it. A disposal can be slow on a busy PC, and a test can end a part
    /// of its rig itself and assert on what that did, so the clock stays where it is until only a stuck step is left.
    /// A test of this class sets it for itself.
    /// </summary>
    public static TimeSpan QuietBeforeTheClockMoves
    {
        get => QuietOfTheTest.Value ?? TimeSpan.FromSeconds(30);
        set => QuietOfTheTest.Value = value;
    }

    /// <summary>
    /// Runs the steps in their order. It stops at the first one that does not end, because the steps after it wait for
    /// that one too.
    /// </summary>
    /// <param name="rig">What is taken apart, for the sentence of a fault.</param>
    /// <param name="clock">The clock the rig's calls wait on, or <see langword="null"/>.</param>
    /// <param name="steps">What each step ends, and how.</param>
    /// <returns>Whether every step ended.</returns>
    public static Task<bool> RunAsync(string rig, ManualClock? clock, params IReadOnlyList<(string What, Func<Task> End)> steps) =>
        RunAsync(rig, clock, TestDefaults.InProcessHang, steps);

    /// <summary>The same, with a limit of the caller's, for a test of the limit.</summary>
    internal static async Task<bool> RunAsync(string rig, ManualClock? clock, TimeSpan limit, IReadOnlyList<(string What, Func<Task> End)> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        foreach (var (what, end) in steps)
        {
            var waited = Stopwatch.StartNew();
            var ending = end();
            var moved = 0;

            await QuietlyAsync(ending, QuietBeforeTheClockMoves < limit ? QuietBeforeTheClockMoves : limit);

            while (!ending.IsCompleted && waited.Elapsed < limit)
            {
                // A day holds every limit that a call of the product can wait for.
                if (clock?.FireTheNextWithin(TimeSpan.FromDays(1)) is true)
                {
                    moved++;
                }

                await QuietlyAsync(ending, TimeSpan.FromMilliseconds(5));
            }

            if (moved > 0)
            {
                Patience.Say($"{rig}: something still waited on the test's clock at {what}, so {moved} of its timers were fired to end it");
            }

            if (!ending.IsCompleted)
            {
                Report($"{rig} did not come apart. {Patience.RanOut(what, waited.Elapsed, limit)}. What it waited for is still open, and the steps after it were left.");
                return false;
            }

            Patience.WaitedFor(what, waited.Elapsed);
            await ending;
        }

        return true;
    }

    /// <summary>Waits for a step for a while. How it ended is asked later.</summary>
    private static async Task QuietlyAsync(Task ending, TimeSpan patience) =>
        await ending.WaitAsync(patience).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    /// <summary>
    /// Keeps a fault of a rig until its test is over. Without a test it is thrown at once.
    /// </summary>
    public static void Report(string fault)
    {
        if (TestContext.Current is not { } test)
        {
            throw new InvalidOperationException(fault);
        }

        Faults.GetOrCreateValue(test).Enqueue(fault);
    }

    /// <summary>What the running test's rigs reported, which is then no longer held against it.</summary>
    internal static IReadOnlyList<string> TakeFaults()
    {
        var taken = TestContext.Current is { } test && Faults.TryGetValue(test, out var faults) ? faults.ToList() : [];

        _ = TestContext.Current is { } over && Faults.Remove(over);

        return taken;
    }

    /// <summary>Fails a test whose rig did not come apart. The test's own failure stays beside it.</summary>
    [AfterEvery(Test)]
    public static void FailATestWhoseRigDidNotComeApart(TestContext context)
    {
        if (Faults.TryGetValue(context, out var faults) && !faults.IsEmpty)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, faults));
        }
    }
}
