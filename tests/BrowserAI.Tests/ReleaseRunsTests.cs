// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.Cryptography;
using System.Text;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// <c>build/release/Test-ReleaseRuns.ps1</c> lets a release go only when its commit and its files have three green
/// runs from each shell. <see cref="GateDriverTests"/> holds that the two release gates write the lines it counts.
/// </summary>
internal sealed class ReleaseRunsTests
{
    private const string Released = "1111111111111111111111111111111111111111";
    private const string Another = "2222222222222222222222222222222222222222";
    private const string Tested = "the package that was tested";

    /// <summary>What the installer of a release holds in these tests.</summary>
    private const string OfTheRelease = "of the release";

    /// <summary>The package of a release in these tests.</summary>
    private const string Package = "BrowserAI.app-9.9.9-full.nupkg";

    /// <summary>The feed of that release, which names its package.</summary>
    private const string Feed = "{\"Assets\":[{\"Type\":\"Full\",\"FileName\":\"" + Package + "\"}]}";

    /// <summary>What a release publishes with its package.</summary>
    private static readonly string[] BesideThePackage = ["BrowserAI.exe", "releases.win.json"];

    private static string Script { get; } = RepositoryLayout.Script("Test-ReleaseRuns.ps1");

    /// <summary>
    /// Six runs let the release go. One too few of a shell, runs of another commit, one run that is written twice, a line
    /// that breaks off and no record at all are refused, with the shell and how many it has.
    /// </summary>
    [Test]
    public async Task AReleaseNeedsThreeGreenRunsOfItsOwnCommitFromEachShell()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-runs");

        string[] powerShell = [Line(Released, "PowerShell", 1), Line(Released, "PowerShell", 2), Line(Released, "PowerShell", 3)];
        string[] gitBash = [Line(Released, "GitBash", 1), Line(Released, "GitBash", 2), Line(Released, "GitBash", 3)];

        var six = await CountAsync(scratch, "six", [.. powerShell, .. gitBash]);

        await Assert.That(six.ExitCode).IsEqualTo(0).Because(six.Said);

        // Behind the runs stands how long the tests took, which SuiteTimesTests has.
        await Assert.That(six.StandardOutput.ReplaceLineEndings("\n")).StartsWith(string.Join('\n', powerShell.Concat(gitBash)) + "\nThe times of this release ");

        var five = await CountAsync(scratch, "five", [.. powerShell, .. gitBash[..2]]);

        await Assert.That(five.ExitCode).IsEqualTo(1).Because(five.Said);
        await Assert.That(five.StandardError).Contains($"Commit {Released} does not have its six green test runs: 2 of 3 from GitBash, by ");

        // Three of another commit beside two of this one.
        var elsewhere = await CountAsync(
            scratch,
            "elsewhere",
            [.. gitBash, .. powerShell[..2], Line(Another, "PowerShell", 1), Line(Another, "PowerShell", 2), Line(Another, "PowerShell", 3)]);

        await Assert.That(elsewhere.ExitCode).IsEqualTo(1).Because(elsewhere.Said);
        await Assert.That(elsewhere.StandardError).Contains("runs: 2 of 3 from PowerShell, by ");

        var twice = await CountAsync(scratch, "twice", [.. powerShell, .. gitBash[..2], gitBash[1]]);

        await Assert.That(twice.ExitCode).IsEqualTo(1).Because(twice.Said);
        await Assert.That(twice.StandardError).Contains("runs: 2 of 3 from GitBash, by ");

        var brokenOff = await CountAsync(scratch, "broken-off", [.. powerShell, .. gitBash[..2], $"{Released} GitBash run-3 "]);

        await Assert.That(brokenOff.ExitCode).IsEqualTo(1).Because(brokenOff.Said);
        await Assert.That(brokenOff.StandardError).Contains("runs: 2 of 3 from GitBash, by ");

        var absent = await ScriptShell.RunAsync(Script, "-Commit", Released, "-Record", Path.Combine(scratch.Path, "absent.txt"), "-Releases", await ReleasesAsync(scratch, Tested));

        await Assert.That(absent.ExitCode).IsEqualTo(1).Because(absent.Said);
        await Assert.That(absent.StandardError).Contains("runs: 0 of 3 from PowerShell, 0 of 3 from GitBash, by ");
    }

    /// <summary>
    /// A second pack of one commit is another program, because the compiler does not write the same bytes twice. Runs of the
    /// first say nothing about it, and neither do runs where there is no package at all.
    /// </summary>
    [Test]
    public async Task RunsOfAnotherPackageOfTheSameCommitDoNotCount()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-runs-package");

        string[] six = [.. from shell in (string[])["PowerShell", "GitBash"] from number in (int[])[1, 2, 3] select Line(Released, shell, number)];

        var tested = await CountAsync(scratch, "tested", six);

        await Assert.That(tested.ExitCode).IsEqualTo(0).Because(tested.Said);

        var replaced = await CountAsync(scratch, "replaced", six, "a second pack of the same commit");

        await Assert.That(replaced.ExitCode).IsEqualTo(1).Because(replaced.Said);
        await Assert.That(replaced.StandardError).Contains("runs: 0 of 3 from PowerShell, 0 of 3 from GitBash, by ").Because(replaced.Said);

        var none = await CountAsync(scratch, "none", six, package: null);

        await Assert.That(none.ExitCode).IsEqualTo(1).Because(none.Said);
        await Assert.That(none.StandardError).Contains($"{Package} is not in ").Because(none.Said);
    }

    /// <summary>
    /// A pushed tag stays, so nothing is pushed when a file that the release publishes beside the package has gone since the
    /// runs.
    /// </summary>
    [Test]
    [Arguments("BrowserAI.exe")]
    [Arguments("releases.win.json")]
    public async Task AReleaseThatHasLostAnotherOfItsFilesIsRefused(string gone)
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-runs-files");

        string[] six = [.. from shell in (string[])["PowerShell", "GitBash"] from number in (int[])[1, 2, 3] select Line(Released, shell, number)];
        var run = await CountAsync(scratch, "gone", six, gone: gone);

        await Assert.That(run.ExitCode).IsEqualTo(1).Because(run.Said);
        await Assert.That(run.StandardError).Contains($"{gone} is not in ").Because(run.Said);
    }

    /// <summary>Runs count only for the very files that the release publishes: one of another pack beside the others is refused.</summary>
    [Test]
    [Arguments(Package)]
    [Arguments("BrowserAI.exe")]
    [Arguments("releases.win.json")]
    public async Task RunsDoNotCountOnceAFileOfTheReleaseIsAnother(string replaced)
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-runs-replaced");

        var releases = await ReleasesAsync(scratch, Tested);
        var record = Path.Combine(scratch.Path, "runs.txt");
        var digest = await ScriptShell.RunAsync(RepositoryLayout.Script("Get-PackageDigest.ps1"), "-Releases", releases);

        await File.WriteAllLinesAsync(
            record,
            from shell in (string[])["PowerShell", "GitBash"] from number in (int[])[1, 2, 3] select Line(Released, shell, number, digest.StandardOutput.Trim()));

        var tested = await ScriptShell.RunAsync(Script, "-Commit", Released, "-Record", record, "-Releases", releases);

        await Assert.That(tested.ExitCode).IsEqualTo(0).Because(tested.Said);

        await File.AppendAllTextAsync(Path.Combine(releases, replaced), " ");

        var other = await ScriptShell.RunAsync(Script, "-Commit", Released, "-Record", record, "-Releases", releases);

        await Assert.That(other.ExitCode).IsEqualTo(1).Because(other.Said);
        await Assert.That(other.StandardError).Contains("runs: 0 of 3 from PowerShell, 0 of 3 from GitBash, by ").Because(other.Said);
    }

    /// <summary>
    /// The feed names the package and the upload takes it by that name, so one that has another name is missing, also when
    /// it still looks like a package's and has the bytes that the runs tested.
    /// </summary>
    [Test]
    public async Task APackageThatWasRenamedIsMissing()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-runs-renamed");

        var releases = await ReleasesAsync(scratch, Tested);
        var record = Path.Combine(scratch.Path, "runs.txt");

        await File.WriteAllLinesAsync(record, from shell in (string[])["PowerShell", "GitBash"] from number in (int[])[1, 2, 3] select Line(Released, shell, number));
        File.Move(Path.Combine(releases, Package), Path.Combine(releases, "BrowserAI.app-9.9.9-copy-full.nupkg"));

        var renamed = await ScriptShell.RunAsync(Script, "-Commit", Released, "-Record", record, "-Releases", releases);

        await Assert.That(renamed.ExitCode).IsEqualTo(1).Because(renamed.Said);
        await Assert.That(renamed.StandardError).Contains($"{Package} is not in ").Because(renamed.Said);
    }

    /// <summary>The feed names one package. Another that somebody keeps beside it to compare with is no file of the release.</summary>
    [Test]
    public async Task APackageThatIsKeptToCompareWithTakesNoRunAway()
    {
        using var scratch = await ScratchDirectory.CreateAsync("release-runs-kept");

        var releases = await ReleasesAsync(scratch, Tested);
        var record = Path.Combine(scratch.Path, "runs.txt");

        await File.WriteAllLinesAsync(record, from shell in (string[])["PowerShell", "GitBash"] from number in (int[])[1, 2, 3] select Line(Released, shell, number));
        await File.WriteAllTextAsync(Path.Combine(releases, "BrowserAI.app-1.0.0 (local)-full.nupkg"), "an older one");

        var counted = await ScriptShell.RunAsync(Script, "-Commit", Released, "-Record", record, "-Releases", releases);

        await Assert.That(counted.ExitCode).IsEqualTo(0).Because(counted.Said);
    }

    /// <summary>What a release of <see cref="WriteAReleaseAsync"/> with this package is called in a line of the record.</summary>
    internal static string Digest(string package) =>
        string.Join(',', new[] { package, OfTheRelease, Feed }.Select(content => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)))));

    /// <summary>Writes the three files that a release publishes, with this package or none, and without the file that is gone.</summary>
    internal static async Task WriteAReleaseAsync(string releases, string? package, string? gone = null)
    {
        _ = Directory.CreateDirectory(releases);

        foreach (var file in BesideThePackage.Where(file => file != gone))
        {
            await File.WriteAllTextAsync(Path.Combine(releases, file), file == "releases.win.json" ? Feed : OfTheRelease);
        }

        if (package is not null)
        {
            await File.WriteAllTextAsync(Path.Combine(releases, Package), package);
        }
    }

    /// <summary>Runs the script over a record with these lines, beside a package with this content and without one of the other files.</summary>
    private static async Task<ScriptRun> CountAsync(ScratchDirectory scratch, string name, string[] lines, string? package = Tested, string? gone = null)
    {
        var record = Path.Combine(scratch.Path, $"{name}.txt");
        await File.WriteAllLinesAsync(record, lines);

        return await ScriptShell.RunAsync(Script, "-Commit", Released, "-Record", record, "-Releases", await ReleasesAsync(scratch, package, gone));
    }

    /// <summary>A folder of its own with what <see cref="WriteAReleaseAsync"/> writes.</summary>
    private static async Task<string> ReleasesAsync(ScratchDirectory scratch, string? package, string? gone = null)
    {
        var releases = Path.Combine(scratch.Path, Guid.NewGuid().ToString("N"));

        await WriteAReleaseAsync(releases, package, gone);

        return releases;
    }

    /// <summary>One green run, as a release gate writes it down.</summary>
    private static string Line(string commit, string shell, int number, string? digest = null) =>
        $"{commit} {shell} run-{number} 2026-12-29T03:04:05Z total 2090 failed 0 skipped 0 package {digest ?? Digest(Tested)}";
}
