// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The row of the coverage block that names the cut a run gated.</summary>
internal sealed partial class SuiteCoverageTests
{
    /// <summary>
    /// Every run's block says which tag, version and commit it read, and calls that the cut
    /// exactly when the test that fails a release run finds nothing wrong with it.
    /// </summary>
    /// <remarks>
    /// Over the cut and over every fault <see cref="ReleaseCutTests.Faults"/> plants, the row reads
    /// <c>THE CUT</c> when <see cref="ReleaseCut.Problems"/> is empty and <c>NOT A CUT</c> when it
    /// is not, so the row cannot judge by the tag alone. No ordinary run is a cut, so the row is
    /// driven from a stand-in and never by a tag in this repository.
    /// </remarks>
    [Test]
    public async Task TheRunStatesTheCutItGated()
    {
        var cut = ReleaseCutTests.TheCut;
        var row = ReleaseCut.RowFor(cut);

        await Assert.That(row).StartsWith("  " + ReleaseCut.Title.PadRight(20) + ReleaseCut.CutState + "  ");
        await Assert.That(row).Contains(cut.TagAtHead!).And.Contains($"{cut.Commit} with nothing uncommitted, ").And.Contains($"built as {cut.TestHostVersion}");
        await Assert.That(ReleaseCut.RowFor(cut with { Uncommitted = ["one"] })).Contains($"{cut.Commit} with 1 uncommitted change, ");
        await Assert.That(ReleaseCut.RowFor(cut with { Uncommitted = ["one", "two"] })).Contains($"{cut.Commit} with 2 uncommitted changes, ");
        await Assert.That(ReleaseCut.RowFor(cut with { Uncommitted = null })).Contains($"{cut.Commit} with a working tree git did not describe, ");

        foreach (var (what, reading, _) in ReleaseCutTests.Faults(cut))
        {
            var missed = ReleaseCut.RowFor(reading);

            await Assert.That(missed).Contains(ReleaseCut.NotACutState).Because(what);
            await Assert.That(missed).DoesNotContain(ReleaseCut.CutState).Because(what);
            await Assert.That(missed).Contains(reading.TagAtHead ?? "no tag").And.Contains(reading.Commit).And.Contains($"built as {reading.TestHostVersion}").Because(what);
            await Assert.That(missed).Contains("; 1 of the things a cut has to be is not so").Because(what);
        }

        // A run without git says that nothing was read, and a release run fails on it.
        var unread = CutReading.NotRead("git did not say which commit this run is at");

        await Assert.That(ReleaseCut.RowFor(unread)).Contains(ReleaseCut.NotEstablishedState).And.Contains("git did not say");
        await Assert.That(ReleaseCut.Problems(unread).Count).IsEqualTo(1);

        // This run's own reading, as the block prints it.
        var live = await ReleaseCut.ReadingAsync();
        var hasGit = await SuiteEnvironment.IsPresentAsync(SuiteCapability.Git);

        SuiteEnvironment.InsteadOfTheMachine = MadeUpReadings.WholeMachine;

        var printed = (await SuiteEnvironment.SummaryAsync()).Split('\n').Single(line => line.StartsWith("  " + ReleaseCut.Title.PadRight(20), StringComparison.Ordinal));

        await Assert.That(printed).IsEqualTo(ReleaseCut.RowFor(live));
        await Assert.That(ReleaseCut.Judge(live) is CutVerdict.Cut).IsEqualTo(ReleaseCut.Problems(live).Count is 0);

        if (hasGit)
        {
            await Assert.That(live.Unread).IsNull();
            await Assert.That(live.Uncommitted).IsNotNull();
            await Assert.That(printed).Contains((await GitOracle.HeadAsync())!).And.Contains(BrowserAI.Hosting.BuildVersion.Current);
        }
    }

    /// <summary>
    /// The cut's reading calls these uncommitted: a changed file, a staged file, a renamed file and
    /// a new file. It names no ignored file, and nothing in a clean tree.
    /// </summary>
    /// <remarks>
    /// In a repository of its own under the scratch folder, because every scan of this tree that
    /// runs at the same time would read a change planted here. A new file counts, because a source
    /// file that git does not track is compiled in all the same.
    /// </remarks>
    [Test]
    public async Task TheCutsReadingNamesWhatTheWorkingTreeHoldsBesideTheCommit()
    {
        await SuiteEnvironment.RequireGitAsync();

        using var scratch = await ScratchDirectory.CreateAsync("cut-working-tree");

        var tree = Directory.CreateDirectory(Path.Combine(scratch.Path, "repo")).FullName;

        async Task gitAsync(params string[] arguments)
        {
            var run = await ChildRunner.RunAsync("git", ["-C", tree, "-c", "user.email=suite@invalid", "-c", "user.name=suite", "-c", "core.autocrlf=false", .. arguments], tree, TestDefaults.ProcessHang);

            await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.StandardError);
        }

        foreach (var name in new[] { "changed.cs", "old name.cs", "staged.cs" })
        {
            await File.WriteAllTextAsync(Path.Combine(tree, name), $"// {name}, long enough for git to see a rename\n");
        }

        await File.WriteAllTextAsync(Path.Combine(tree, ".gitignore"), "ignored.txt\n");
        await gitAsync("init", "-q", ".");
        await gitAsync("add", ".");
        await gitAsync("commit", "-q", "-m", "the commit");
        await File.WriteAllTextAsync(Path.Combine(tree, "ignored.txt"), "a build's");

        await Assert.That(await GitOracle.UncommittedAsync(tree)).IsNotNull().And.IsEmpty();

        await File.AppendAllTextAsync(Path.Combine(tree, "changed.cs"), "// changed\n");
        await File.AppendAllTextAsync(Path.Combine(tree, "staged.cs"), "// staged\n");
        await File.WriteAllTextAsync(Path.Combine(tree, "new.cs"), "// new\n");
        await gitAsync("add", "staged.cs");
        await gitAsync("mv", "old name.cs", "new name.cs");

        await Assert.That(await GitOracle.UncommittedAsync(tree)).IsEquivalentTo(["changed.cs", "new name.cs", "new.cs", "staged.cs"]);

        // A folder that holds no repository is no clean tree. Git looks for one upwards, so the
        // folder asked is outside every repository.
        using var outside = await ScratchDirectory.CreateUnderProfileAsync("cut-no-repository");

        await Assert.That(await GitOracle.UncommittedAsync(outside.Path)).IsNull();
    }
}
