// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.Cryptography;
using System.Text;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// <c>build/release/Test-ReleaseRuns.ps1</c> lets a release go only when its commit and its package have three green
/// runs from each shell. <see cref="GateDriverTests"/> holds that the two release gates write the lines it counts.
/// </summary>
internal sealed class ReleaseRunsTests
{
    private const string Released = "1111111111111111111111111111111111111111";
    private const string Another = "2222222222222222222222222222222222222222";
    private const string Tested = "the package that was tested";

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
        await Assert.That(six.StandardOutput.ReplaceLineEndings("\n").Trim()).IsEqualTo(string.Join('\n', powerShell.Concat(gitBash)));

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
        await Assert.That(none.StandardError).Contains("no full package").Because(none.Said);
    }

    /// <summary>What a package with this content is called in a line of the record.</summary>
    internal static string Digest(string package) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(package)));

    /// <summary>Runs the script over a record with these lines, beside a package with this content.</summary>
    private static async Task<ScriptRun> CountAsync(ScratchDirectory scratch, string name, string[] lines, string? package = Tested)
    {
        var record = Path.Combine(scratch.Path, $"{name}.txt");
        await File.WriteAllLinesAsync(record, lines);

        return await ScriptShell.RunAsync(Script, "-Commit", Released, "-Record", record, "-Releases", await ReleasesAsync(scratch, package));
    }

    /// <summary>A folder with one full package in it, or none.</summary>
    private static async Task<string> ReleasesAsync(ScratchDirectory scratch, string? package)
    {
        var releases = Directory.CreateDirectory(Path.Combine(scratch.Path, Guid.NewGuid().ToString("N"))).FullName;

        if (package is not null)
        {
            await File.WriteAllTextAsync(Path.Combine(releases, "BrowserAI.app-9.9.9-full.nupkg"), package);
        }

        return releases;
    }

    /// <summary>One green run, as a release gate writes it down.</summary>
    private static string Line(string commit, string shell, int number) =>
        $"{commit} {shell} run-{number} 2026-12-29T03:04:05Z total 2090 failed 0 skipped 0 package {Digest(Tested)}";
}
