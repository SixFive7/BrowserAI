// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Whether this run could have seen a browser take the foreground, and the line of the coverage
/// block that says so.
/// </summary>
/// <remarks>
/// Nothing here launches a browser or changes the foreground, and nothing writes the lock timeout,
/// which is a setting of the user's desktop. A machine is in one state only, so the classification
/// is tested on made-up readings as well.
/// </remarks>
internal sealed class ForegroundLockTests
{
    [Test]
    public async Task TheVerdictComesFromTheTimeoutAndTheBudgetRatherThanFromThisMachine()
    {
        var budget = ForegroundLock.Budget;

        // Windows gave no answer. That is not a lock that is off, which a default of zero would
        // make of it.
        await Assert.That(ForegroundLock.Classify(null, budget)).IsEqualTo(ForegroundLockVerdict.Unreadable);

        // The lock is off: Windows never refuses a change of foreground, so a steal is visible at
        // once.
        await Assert.That(ForegroundLock.Classify(TimeSpan.Zero, budget)).IsEqualTo(ForegroundLockVerdict.Unlocked);

        // Anything that expires inside the budget an experiment here may take.
        await Assert.That(ForegroundLock.Classify(TimeSpan.FromTicks(1), budget)).IsEqualTo(ForegroundLockVerdict.Waitable);
        await Assert.That(ForegroundLock.Classify(budget, budget)).IsEqualTo(ForegroundLockVerdict.Waitable);

        // The boundary, one tick past it.
        await Assert.That(ForegroundLock.Classify(budget + TimeSpan.FromTicks(1), budget)).IsEqualTo(ForegroundLockVerdict.Blind);

        // The largest value, which no experiment can wait out.
        await Assert.That(ForegroundLock.Classify(TimeSpan.FromMilliseconds(int.MaxValue), budget)).IsEqualTo(ForegroundLockVerdict.Blind);

        // The budget comes from the suite's defaults and is not a number of its own.
        await Assert.That(ForegroundLock.Budget).IsEqualTo(TestDefaults.BrowserHang);
    }

    /// <summary>
    /// A run that could not have seen a focus steal must say so, or it reads like a run that saw
    /// none.
    /// </summary>
    [Test]
    public async Task TheRunSaysWhetherItCouldHaveSeenAFocusSteal()
    {
        SuiteEnvironment.InsteadOfTheMachine = MadeUpReadings.WholeMachine;

        var reading = ForegroundLock.Reading;
        var verdict = ForegroundLock.Classify(reading.Timeout, ForegroundLock.Budget);
        var summary = await SuiteEnvironment.SummaryAsync();

        // Either Windows answered, or its error is reported and not turned into a zero.
        if (reading.Timeout is { } timeout)
        {
            await Assert.That(verdict).IsNotEqualTo(ForegroundLockVerdict.Unreadable);
            await Assert.That(summary).Contains(timeout.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms");
        }
        else
        {
            await Assert.That(verdict).IsEqualTo(ForegroundLockVerdict.Unreadable);
            await Assert.That(reading.Error).IsNotEqualTo(0);
            await Assert.That(summary).Contains(reading.Error.ToString(CultureInfo.InvariantCulture));
        }

        // The row is in the block that every run prints, names the setting, and says what this run
        // may claim.
        await Assert.That(summary).Contains(ForegroundLock.Title);
        await Assert.That(summary).Contains("SPI_GETFOREGROUNDLOCKTIMEOUT");
        await Assert.That(summary).Contains(ForegroundLock.StateWord(verdict).Trim());
        await Assert.That(summary).Contains(ForegroundLock.RowFor(reading));
    }

    /// <summary>
    /// On made-up readings, because a machine is in one state only. The other direction counts as
    /// well: a run that can see a steal must not say that it did not answer.
    /// </summary>
    [Test]
    public async Task TheBlindRowSaysWhatTheRunDidNotAnswerAndWhyANullTrialLooksLikeAPass()
    {
        // A value no experiment can wait out.
        var blind = ForegroundLock.RowFor(new ForegroundLockReading(TimeSpan.FromMilliseconds(int.MaxValue), 0));

        await Assert.That(blind).Contains(ForegroundLock.BlindState);
        await Assert.That(blind).Contains("2147483647 ms");

        // 24.9 and not 24.8: 2,147,483,647 ms is 24.855 days, and the row rounds to one decimal.
        await Assert.That(blind).Contains("24.9 days");
        await Assert.That(blind).Contains("DID NOT ANSWER");

        // The row names the exception to the lock, because without it a trial that proved nothing
        // looks like a clean one.
        await Assert.That(blind).Contains("ancestor of the launching process");

        await Assert.That(blind).Contains("internals/hazards.md");

        // A machine whose lock is off does not get the warning.
        var seeing = ForegroundLock.RowFor(new ForegroundLockReading(TimeSpan.Zero, 0));

        await Assert.That(seeing).DoesNotContain("DID NOT ANSWER");
        await Assert.That(seeing).DoesNotContain(ForegroundLock.BlindState);
        await Assert.That(seeing).Contains("0 ms");

        // A reading that Windows refused is neither of the two above.
        var unread = ForegroundLock.RowFor(new ForegroundLockReading(null, 5));

        await Assert.That(unread).Contains("failed with Win32 error 5");
        await Assert.That(unread).DoesNotContain(ForegroundLock.BlindState);
    }
}
