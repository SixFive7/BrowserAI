// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A wait that took long and a question that was asked again are written down, so that a slow program does
/// not pass unseen in a suite whose helpers are patient.
/// </summary>
internal sealed class PatienceTests
{
    /// <summary>
    /// What was asked again is counted, the most first. The waits are the five longest places, and each of
    /// them has its longest wait alone. Every line has its label, by which a gate script finds it.
    /// </summary>
    [Test]
    public async Task TheRowsCountWhatWasAskedAgainAndNameTheLongestWaitOfEachPlace()
    {
        var ledger = Patience.KeepApart();

        await Assert.That(ledger.Rows()).IsEqualTo("  asked again         nothing\n  longest waits       none");

        Patience.AskedAgain("a screenshot", "30 s");
        Patience.AskedAgain("the scheduler", TimeSpan.FromSeconds(5));
        Patience.AskedAgain("the scheduler", TimeSpan.FromSeconds(5));

        Patience.WaitedFor("a short one of the first place", TimeSpan.FromSeconds(1), @"C:\made\up\First.cs", 10);
        Patience.WaitedFor("the longest\n    of the first place", TimeSpan.FromSeconds(618.04), @"C:\made\up\First.cs", 10);
        Patience.WaitedFor("another short one of the first place", TimeSpan.FromSeconds(2), @"C:\made\up\First.cs", 10);

        foreach (var second in Enumerable.Range(1, 5))
        {
            Patience.WaitedFor($"wait {second.ToString(CultureInfo.InvariantCulture)}", TimeSpan.FromSeconds(second), @"C:\made\up\Second.cs", second);
        }

        const string Here = $", in {nameof(PatienceTests)}.{nameof(TheRowsCountWhatWasAskedAgainAndNameTheLongestWaitOfEachPlace)}";

        await Assert.That(ledger.Rows()).IsEqualTo(string.Join(
            '\n',
            "  asked again         2x the scheduler, past 5 s",
            "  asked again         1x a screenshot, past 30 s",
            $"  longest waits       618 s  `the longest of the first place` at First.cs:10{Here}",
            $"  longest waits       5 s  `wait 5` at Second.cs:5{Here}",
            $"  longest waits       4 s  `wait 4` at Second.cs:4{Here}",
            $"  longest waits       3 s  `wait 3` at Second.cs:3{Here}",
            $"  longest waits       2 s  `wait 2` at Second.cs:2{Here}"));
    }

    /// <summary>What a test makes up in a ledger of its own stays out of the rows of the run.</summary>
    [Test]
    public async Task ALedgerOfATestStaysOutOfTheRowsOfTheRun()
    {
        var ledger = Patience.KeepApart();
        var what = $"made up {Guid.NewGuid():N}";

        Patience.AskedAgain(what, "1 s");
        Patience.WaitedFor(what, TimeSpan.FromDays(1));

        await Assert.That(ledger.Rows()).Contains(what);
        await Assert.That(Patience.CoverageRows).DoesNotContain(what);
    }

    /// <summary>
    /// A wait that runs out says what it waited for as the code has it, where, how long and what the limit
    /// was: in the failure when it throws, and in the test's output when the test asserts on the answer.
    /// </summary>
    [Test]
    public async Task AWaitThatRunsOutSaysWhatItWaitedForWhereAndHowLong()
    {
        var ledger = Patience.KeepApart();
        var never = false;

        var thrown = await Assert.That(async () => await WaitUntilAsync(() => never, "it never came", TimeSpan.Zero)).Throws<TimeoutException>();

        await Assert.That(thrown!.Message).StartsWith($"it never came -- `() => never` at {nameof(PatienceTests)}.cs:");
        await Assert.That(thrown.Message).EndsWith(" and the limit is 0 s.");

        await Assert.That(await WaitForAsync(() => Task.FromResult(never), TimeSpan.Zero)).IsFalse();
        await Assert.That(TestContext.Current!.GetStandardOutput()).Contains($"`() => Task.FromResult(never)` at {nameof(PatienceTests)}.cs:");

        // Of another condition than the two that ran out, whose rows are in the ledger already.
        var there = true;

        await Assert.That(await WaitForAsync(() => there)).IsTrue();
        await Assert.That(ledger.Rows()).Contains($"`() => there` at {nameof(PatienceTests)}.cs:").Because("a wait that ended well is written down too");
    }
}
