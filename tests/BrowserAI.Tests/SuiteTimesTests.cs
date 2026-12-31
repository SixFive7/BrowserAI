// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A full run keeps the time of each test and names those that grew most, and a release is compared with the one
/// before. Neither turns anything red.
/// </summary>
internal sealed class SuiteTimesTests
{
    private const string Released = "1111111111111111111111111111111111111111";

    /// <summary>
    /// The rows leave out how busy the PC was: in a run that took twice as long as the best of the earlier ones, only a
    /// test that took more than twice its best time has grown.
    /// </summary>
    [Test]
    public async Task TheTestsThatGrewAreRankedWithoutWhatABusyPcAdds()
    {
        // The best of the two is 1 s for each, but 10 s for the last.
        var rows = SuiteTimes.Render(
            Times(("A.Same", 2000), ("A.Grew", 5000), ("A.Faster", 1000), ("A.Long", 18000), ("A.New", 90000)),
            [
                Times(("A.Same", 1000), ("A.Grew", 1000), ("A.Faster", 3000), ("A.Long", 10000), ("A.Gone", 70000)),
                Times(("A.Same", 4000), ("A.Grew", 2000), ("A.Faster", 1000), ("A.Long", 30000)),
            ]);

        await Assert.That(rows).IsEqualTo(string.Join(
            '\n',
            "  grew most           this run took 2.00 times the best of 2 earlier, which the rows below leave out",
            "  grew most           +3 s  A.Grew, 5 s and at best 1 s"));
    }

    /// <summary>Ten tests are named, and the first of them is the one that grew most.</summary>
    [Test]
    public async Task TheTenThatGrewMostAreNamed()
    {
        var names = Enumerable.Range(1, 12).Select(static number => $"A.Grew{number:00}").ToList();

        var rows = SuiteTimes.Render(
                Times([("A.Steady", 1_000_000), .. names.Select(static (name, at) => (name, 1000.0 + (at * 1000)))]),
                [Times([("A.Steady", 1_000_000), .. names.Select(static name => (name, 100.0))])])
            .Split('\n');

        await Assert.That(rows.Length).IsEqualTo(11);
        await Assert.That(rows[1]).Contains("A.Grew12, 12 s and at best 0.1 s");
        await Assert.That(rows[10]).Contains("A.Grew03,");
    }

    /// <summary>A run that finds no earlier times, or none of its tests in them, says that it compared nothing.</summary>
    [Test]
    public async Task ARunWithNothingToCompareWithSaysSo()
    {
        const string Nothing = "  grew most           not compared: no earlier full run has left its times here";

        await Assert.That(SuiteTimes.Render(Times(("A.One", 5)), [])).IsEqualTo(Nothing);
        await Assert.That(SuiteTimes.Render(Times(("A.One", 5)), [Times(("A.Other", 5))])).IsEqualTo(Nothing);
    }

    /// <summary>
    /// A run writes its file after it has read the earlier ones, so it is never compared with itself, and the next run
    /// reads what it wrote.
    /// </summary>
    [Test]
    public async Task ARunIsComparedWithTheFilesOfEarlierRunsAndLeavesItsOwn()
    {
        using var scratch = await ScratchDirectory.CreateAsync("suite-times");

        var folder = Path.Combine(scratch.Path, "times");
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        // Two cases with one name, as two cases with the same arguments have.
        var first = await SuiteTimes.KeepAsync(folder, [new("A.One", start, 1000), new("A.One", start, 1500), new("A.Two", start.AddSeconds(1), 1000)], "abc", isReleaseRun: false);

        await Assert.That(first).Contains("not compared");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(folder, "20260102T030405Z-abc.tsv")))
            .IsEqualTo("test\tstart\tms\nA.One\t2026-01-02T03:04:05.0000000Z\t1000\nA.One\t2026-01-02T03:04:05.0000000Z\t1500\nA.Two\t2026-01-02T03:04:06.0000000Z\t1000\n");

        // A line that broke off, as in a file that a stopped PC left.
        await File.AppendAllTextAsync(Path.Combine(folder, "20260102T030405Z-abc.tsv"), "A.Thr");

        var second = await SuiteTimes.KeepAsync(folder, [new("A.One", start.AddHours(1), 1500), new("A.Two", start.AddHours(1), 3500)], "abc", isReleaseRun: true);

        await Assert.That(second).IsEqualTo(string.Join(
            '\n',
            "  grew most           this run took 2.00 times the best of 1 earlier, which the rows below leave out",
            "  grew most           +1.5 s  A.Two, 3.5 s and at best 1 s",
            "  times kept          20260102T040405Z-abc-release.tsv"));
        await Assert.That(File.Exists(Path.Combine(folder, "20260102T040405Z-abc-release.tsv"))).IsTrue();

        var nothing = await SuiteTimes.KeepAsync(folder, [], "abc", isReleaseRun: false);

        await Assert.That(nothing).Contains("no test of this run passed").And.DoesNotContain(SuiteTimes.KeptTitle);
    }

    /// <summary>A folder that cannot be made costs the run its rows and nothing else.</summary>
    [Test]
    public async Task TimesThatCannotBeKeptAreARowAndNoError()
    {
        using var scratch = await ScratchDirectory.CreateAsync("suite-times-refused");

        var file = Path.Combine(scratch.Path, "times");

        await File.WriteAllTextAsync(file, "a file where the folder belongs");

        await Assert.That(await SuiteTimes.KeepAsync(file, [new("A.One", DateTimeOffset.UnixEpoch, 1)], "abc", isReleaseRun: false))
            .StartsWith("  grew most           not compared: ").And.DoesNotContain(SuiteTimes.KeptTitle);
    }

    /// <summary>
    /// The first release keeps its best times beside its package, and the next one is compared with them by the same
    /// rules as one run with the runs before it.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AReleaseIsComparedWithTheReleaseBeforeIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-times");

        var times = Path.Combine(scratch.Path, "times");
        var archive = Path.Combine(scratch.Path, "archive");
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        // The best of two runs. A run that was no release run and one of another commit do not count, and neither do a run
        // of the same commit before them and one between them, which the record of the green runs does not have.
        _ = await SuiteTimes.KeepAsync(times, [new("A.One", start.AddHours(-1), 1), new("A.Two", start.AddHours(-1), 1)], Released, isReleaseRun: true);
        _ = await SuiteTimes.KeepAsync(times, [new("A.One", start.AddMinutes(30), 1), new("A.Two", start.AddMinutes(30), 1)], Released, isReleaseRun: true);
        _ = await SuiteTimes.KeepAsync(times, [new("A.One", start, 1000), new("A.Two", start, 9000)], Released, isReleaseRun: true);
        _ = await SuiteTimes.KeepAsync(times, [new("A.One", start.AddHours(1), 4000), new("A.Two", start.AddHours(1), 1000)], Released, isReleaseRun: true);
        _ = await SuiteTimes.KeepAsync(times, [new("A.One", start.AddHours(2), 1), new("A.Two", start.AddHours(2), 1)], Released, isReleaseRun: false);
        _ = await SuiteTimes.KeepAsync(times, [new("A.One", start.AddHours(3), 1), new("A.Two", start.AddHours(3), 1)], "2222222222222222222222222222222222222222", isReleaseRun: true);

        var first = await CompareAsync(times, archive, "2.9.0", Released);

        await Assert.That(first.ExitCode).IsEqualTo(0).Because(first.Said);
        await Assert.That(first.StandardOutput).Contains("no earlier release has left any there").Because(first.Said);
        await Assert.That((await File.ReadAllTextAsync(Path.Combine(archive, "BrowserAI-2.9.0-times.tsv"))).ReplaceLineEndings("\n"))
            .IsEqualTo("test\tstart\tms\nA.One\t\t1000\nA.Two\t\t1000\n");

        // The last release is the highest version below this one, and not the last by its name or by its date.
        await File.WriteAllTextAsync(Path.Combine(archive, "BrowserAI-2.10.0-times.tsv"), "test\tstart\tms\nA.One\t\t1000\nA.Two\t\t500\n");
        await File.WriteAllTextAsync(Path.Combine(archive, "BrowserAI-3.0.0-times.tsv"), "test\tstart\tms\nA.One\t\t7\nA.Two\t\t7\n");

        var next = await CompareAsync(times, archive, "2.11.0", Released);

        await Assert.That(next.ExitCode).IsEqualTo(0).Because(next.Said);
        await Assert.That(next.StandardOutput.ReplaceLineEndings("\n").Trim()).IsEqualTo(string.Join(
            '\n',
            "The best of 2 runs took 1.33 times what BrowserAI 2.10.0 took, which the rows below leave out:",
            "  +0.3 s  A.Two, 1 s and in 2.10.0 0.5 s"));

        var none = await CompareAsync(times, archive, "2.12.0", "3333333333333333333333333333333333333333");

        await Assert.That(none.ExitCode).IsEqualTo(0).Because(none.Said);
        await Assert.That(none.StandardOutput).Contains("no run of commit 3333333333333333333333333333333333333333 that counts has left any in ").Because(none.Said);
        await Assert.That(File.Exists(Path.Combine(archive, "BrowserAI-2.12.0-times.tsv"))).IsFalse();
    }

    /// <summary>
    /// The script that lets a release go compares it too, by the version in its package's name and by the runs that it
    /// counts. A comparison that fails is a line and holds no release up.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheReleaseThatMayGoIsComparedAndNeverHeldUpByIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-times-counted");

        var releases = Path.Combine(scratch.Path, "Releases");
        var suite = Path.Combine(scratch.Path, "suite");
        var record = Path.Combine(suite, "release-runs.txt");
        var times = Path.Combine(suite, "times");

        await ReleaseRunsTests.WriteAReleaseAsync(releases, "a package");

        // Six green runs of an hour each, and before them two that took a twentieth of the time: one of another package of
        // the same commit, and one that failed, which is in no line. The first green one could not keep its times, so the
        // last file from before its end is the one of the run that failed.
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        _ = await SuiteTimes.KeepAsync(times, [new("A.One", start.AddHours(-2), 1000)], Released, isReleaseRun: true);
        _ = await SuiteTimes.KeepAsync(times, [new("A.One", start.AddHours(-1), 1000)], Released, isReleaseRun: true);

        var lines = new List<string> { Line("PowerShell", "another-pack", start.AddHours(-1), "another package", FileOf(start.AddHours(-2))) };

        foreach (var (at, shell) in ((string[])["PowerShell", "PowerShell", "PowerShell", "GitBash", "GitBash", "GitBash"]).Index())
        {
            var began = start.AddHours(at);

            if (at > 0)
            {
                _ = await SuiteTimes.KeepAsync(times, [new("A.One", began, 20000)], Released, isReleaseRun: true);
            }

            lines.Add(Line(shell, $"run-{at.ToString(CultureInfo.InvariantCulture)}", began.AddHours(1).AddSeconds(-1), "a package", at > 0 ? FileOf(began) : null));
        }

        await File.WriteAllLinesAsync(record, lines);

        var counted = await countAsync();

        await Assert.That(counted.ExitCode).IsEqualTo(0).Because(counted.Said);
        await Assert.That(counted.StandardOutput).Contains("no earlier release has left any there").Because(counted.Said);
        await Assert.That((await File.ReadAllTextAsync(Path.Combine(releases, "archive", "BrowserAI-9.9.9-times.tsv"))).ReplaceLineEndings("\n"))
            .IsEqualTo("test\tstart\tms\nA.One\t\t20000\n");

        // Six runs that all say of no file that it is theirs are counted, and compared with nothing.
        await File.WriteAllLinesAsync(record, lines.Select(static line => line.Split(" times ")[0]));

        var unnamed = await countAsync();

        await Assert.That(unnamed.ExitCode).IsEqualTo(0).Because(unnamed.Said);
        await Assert.That(unnamed.StandardOutput).Contains($"no run of commit {Released} that counts has left any in ").Because(unnamed.Said);

        await File.WriteAllLinesAsync(record, lines);

        // A file that another program has open for itself.
        await using var held = new FileStream(Directory.EnumerateFiles(times).Order(StringComparer.Ordinal).Last(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.Asynchronous);

        var refused = await countAsync();

        await Assert.That(refused.ExitCode).IsEqualTo(0).Because(refused.Said);
        await Assert.That(refused.StandardOutput).Contains("The times of this release were not compared: ").Because(refused.Said);

        Task<ScriptRun> countAsync() =>
            ScriptShell.RunAsync(RepositoryLayout.Script("Test-ReleaseRuns.ps1"), "-Commit", Released, "-Record", record, "-Releases", releases);
    }

    /// <summary>The line of one green run, as a release gate writes it down.</summary>
    private static string Line(string shell, string run, DateTimeOffset ended, string package, string? times) =>
        $"{Released} {shell} {run} {ended.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)} total 3 failed 0 skipped 0 package {ReleaseRunsTests.Digest(package)}{(times is null ? string.Empty : $" times {times}")}";

    /// <summary>The file of a release run of <see cref="Released"/> whose first test began at a moment.</summary>
    private static string FileOf(DateTimeOffset began) => $"{began.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}-{Released}-release.tsv";

    /// <summary>Compares the runs that began at 03:04:05 and an hour later, and one whose file is not there any more.</summary>
    private static Task<ScriptRun> CompareAsync(string times, string archive, string version, string commit) =>
        ScriptShell.RunAsync(RepositoryLayout.Script("Compare-ReleaseTimes.ps1"), "-Commit", commit, "-Version", version, "-Files", $"20260102T030405Z-{Released}-release.tsv 20260102T040405Z-{Released}-release.tsv 20260102T090405Z-{Released}-release.tsv", "-Times", times, "-Archive", archive);

    private static Dictionary<string, double> Times(params (string Test, double Milliseconds)[] times) =>
        times.ToDictionary(static time => time.Test, static time => time.Milliseconds, StringComparer.Ordinal);
}
