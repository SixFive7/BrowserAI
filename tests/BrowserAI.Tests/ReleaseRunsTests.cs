// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// <c>build/Test-ReleaseRuns.ps1</c> lets a release go only when its commit has three green runs from each
/// shell. <see cref="GateDriverTests"/> holds that the two release gates write the lines it counts.
/// </summary>
internal sealed class ReleaseRunsTests
{
    private const string Released = "1111111111111111111111111111111111111111";
    private const string Another = "2222222222222222222222222222222222222222";

    private static string Script { get; } = Path.Combine(RepositoryLayout.Root.FullName, "build", "Test-ReleaseRuns.ps1");

    /// <summary>
    /// Six runs let the release go. One too few of a shell, runs of another commit and no record at all are
    /// refused, with the shell and how many it has.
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

        var absent = await ScriptShell.RunAsync(Script, "-Commit", Released, "-Record", Path.Combine(scratch.Path, "absent.txt"));

        await Assert.That(absent.ExitCode).IsEqualTo(1).Because(absent.Said);
        await Assert.That(absent.StandardError).Contains("runs: 0 of 3 from PowerShell, 0 of 3 from GitBash, by ");
    }

    /// <summary>Runs the script over a record with these lines.</summary>
    private static async Task<ScriptRun> CountAsync(ScratchDirectory scratch, string name, string[] lines)
    {
        var record = Path.Combine(scratch.Path, $"{name}.txt");
        await File.WriteAllLinesAsync(record, lines);

        return await ScriptShell.RunAsync(Script, "-Commit", Released, "-Record", record);
    }

    /// <summary>One green run, as a release gate writes it down.</summary>
    private static string Line(string commit, string shell, int number) =>
        $"{commit} {shell} run-{number} 2026-12-29T03:04:05Z total 2090 failed 0 skipped 0";
}
