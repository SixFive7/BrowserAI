// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <content>
/// The row of the coverage block that names the cut a run gated.
/// </content>
internal sealed partial class SuiteCoverageTests
{
    /// <summary>
    /// Every run's block says which tag, version and commit it read, and calls that the cut
    /// exactly when the arm that fails a release run finds nothing wrong with it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's 146, in his words of 2026-10-13 verbatim: <i>"146 your
    /// recommendation"</i></b>, whose second half this is. Until 2026-12-25 a green release run
    /// said nothing of the cut it had gated.
    /// </para>
    /// <para>
    /// <b>The tie is the assertion</b>: over the cut and over every fault
    /// <see cref="ReleaseCutTests.Faults"/> plants, the row reads <c>THE CUT</c> when
    /// <see cref="ReleaseCut.Problems"/> is empty and <c>NOT A CUT</c> when it is not, and the
    /// block's own row is this run's reading rendered by the same method. No ordinary run is a
    /// cut, so the row that matters is driven here from a stand-in and never by a tag in this
    /// repository.
    /// </para>
    /// <para>
    /// <b>Watched red 2026-12-25</b> twice: against a block without the row, and against a row
    /// that judged for itself by the tag alone, which called a run tagged at another release the cut.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheRunStatesTheCutItGated()
    {
        var cut = ReleaseCutTests.TheCut;
        var row = ReleaseCut.RowFor(cut);

        await Assert.That(row).StartsWith("  " + ReleaseCut.Title.PadRight(20) + ReleaseCut.CutState + "  ");
        await Assert.That(row).Contains(cut.TagAtHead!).And.Contains(cut.Commit).And.Contains($"built as {cut.TestHostVersion}");

        foreach (var (what, reading, _) in ReleaseCutTests.Faults(cut))
        {
            var missed = ReleaseCut.RowFor(reading);

            await Assert.That(missed).Contains(ReleaseCut.NotACutState).Because(what);
            await Assert.That(missed).DoesNotContain(ReleaseCut.CutState).Because(what);
            await Assert.That(missed).Contains(reading.TagAtHead ?? "no tag").And.Contains(reading.Commit).And.Contains($"built as {reading.TestHostVersion}").Because(what);
            await Assert.That(missed).Contains("; 1 of the things a cut has to be is not so").Because(what);
        }

        // Nothing read is neither: a run without git says so, and a release run fails on it.
        var unread = CutReading.NotRead("git did not say which commit this run is at");

        await Assert.That(ReleaseCut.RowFor(unread)).Contains(ReleaseCut.NotEstablishedState).And.Contains("git did not say");
        await Assert.That(ReleaseCut.Problems(unread).Count).IsEqualTo(1);

        // This run's own: the reading the arm would fail a release run by, rendered in the block.
        var live = await ReleaseCut.ReadingAsync();
        var printed = (await SuiteEnvironment.SummaryAsync()).Split('\n').Single(line => line.StartsWith("  " + ReleaseCut.Title.PadRight(20), StringComparison.Ordinal));

        await Assert.That(printed).IsEqualTo(ReleaseCut.RowFor(live));
        await Assert.That(ReleaseCut.Judge(live) is CutVerdict.Cut).IsEqualTo(ReleaseCut.Problems(live).Count is 0);

        if (await SuiteEnvironment.IsPresentAsync(SuiteCapability.Git))
        {
            await Assert.That(live.Unread).IsNull();
            await Assert.That(printed).Contains((await GitOracle.HeadAsync())!).And.Contains(BrowserAI.Hosting.BuildVersion.Current);
        }
    }
}
