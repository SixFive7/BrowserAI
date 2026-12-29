// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// <c>build/test/Invoke-QuickCheck.ps1</c> names the groups of tests that a change asks for, and the run it starts
/// says what it left alone and never passes for more than it is.
/// </summary>
internal sealed class QuickCheckTests
{
    private static string Script { get; } = RepositoryLayout.Script("Invoke-QuickCheck.ps1");

    /// <summary>Each kind of change asks for its groups. A path that no line of the table knows asks for all of them.</summary>
    [Test]
    [Property("Ring", "Scripts")]
    [Arguments("docs/updates.md;README.md;src/BrowserAI/AGENTS.md", "")]
    [Arguments("CHANGELOG.md", "Scripts")]
    [Arguments("build/release/New-Release.ps1", "Scripts")]
    [Arguments("src/BrowserAI/Relay/RelayEngine.cs", "Program, Browser")]
    [Arguments("src\\BrowserAI\\Sessions\\LiveSession.cs", "Program, Browser")]
    [Arguments("src/BrowserAI.Page/PageService.cs", "Program, Browser")]
    [Arguments("src/BrowserAI.Page/Start/PersonStart.cs", "Program, Installed")]
    [Arguments("src/BrowserAI.Core/Updates/UpdateCore.cs", "Program, Installed")]
    [Arguments("src/BrowserAI.Core/Interop/JobObject.cs", "Program, Browser, Installed")]
    [Arguments("src/BrowserAI/Program.cs", "Program, Browser, Installed")]
    [Arguments("Directory.Packages.props", "Program, Browser, Scripts, Installed")]
    [Arguments("src/BrowserAI/packages.lock.json", "Program, Browser, Scripts, Installed")]
    [Arguments("upstream/payload/package.json", "Program, Browser, Scripts, Installed")]
    [Arguments("tests/BrowserAI.Tests/Harness/RelayRig.cs", "Program, Browser, Scripts")]
    [Arguments("tests/BrowserAI.Tests/QuickCheckTests.cs", "Scripts")]
    [Arguments("a-folder-nobody-knows/thing.bin", "Program, Browser, Scripts, Installed")]
    [Arguments("docs/updates.md;build/release/New-Release.ps1;src/BrowserAI/Proxy/BrowserProxy.cs", "Program, Browser, Scripts")]
    public async Task AChangeAsksForTheGroupsOfItsFolders(string paths, string groups)
    {
        var run = await ScriptShell.RunAsync(Script, "-Plan", "-Paths", paths);
        var lines = run.StandardOutput.ReplaceLineEndings("\n").TrimEnd().Split('\n');

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Said);
        await Assert.That(lines).Contains("Runs: Quick.");
        await Assert.That(lines[^1]).StartsWith("This proves only what it ran.");

        var owed = Array.Find(lines, static line => line.StartsWith("Still owed by this change: ", StringComparison.Ordinal));

        await Assert.That(owed is null ? string.Empty : owed["Still owed by this change: ".Length..owed.IndexOf('.', StringComparison.Ordinal)]).IsEqualTo(groups);
    }

    /// <summary>
    /// Its build puts nothing of a commit into the programs: not the number of commits, which the version has,
    /// and not the commit's hash, which goes to the compiler for the debugger. With either, a commit alone
    /// would make the next quick check compile everything again.
    /// </summary>
    [Test]
    public async Task ItsBuildPutsNothingOfACommitIntoThePrograms()
    {
        var script = await File.ReadAllTextAsync(Script);

        await Assert.That(script).Contains("-p:MinVerVersionOverride=").And.Contains("'-p:EnableSourceLink=false'");
    }

    /// <summary>
    /// The change is what git says: what is committed since the main branch, and what is not committed yet, new
    /// files among it. Without a main branch only the second counts, and the script says so.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheChangeIsReadFromGit()
    {
        using var scratch = await ScratchDirectory.CreateAsync("quick-check-git");

        var script = await writeAsync("build/test/Invoke-QuickCheck.ps1", await File.ReadAllTextAsync(Script));

        await gitAsync("init", "--quiet");
        await gitAsync("add", ".");
        await gitAsync("commit", "--quiet", "-m", "what everybody has");

        _ = await writeAsync("src/BrowserAI/Relay/Committed.cs", "// committed");
        await gitAsync("add", ".");
        await gitAsync("commit", "--quiet", "-m", "one commit of this branch");

        _ = await writeAsync("docs/new.md", "not committed");

        var alone = await ScriptShell.RunAsync(script, "-Plan");

        await Assert.That(alone.StandardOutput).Contains("There is no origin/master to compare with").Because(alone.Said);
        await Assert.That(alone.StandardOutput).Contains("Changed: 1 files.");
        await Assert.That(alone.StandardOutput).DoesNotContain("asks for");

        await gitAsync("update-ref", "refs/remotes/origin/master", "HEAD~1");

        var branch = await ScriptShell.RunAsync(script, "-Plan");

        await Assert.That(branch.StandardOutput).Contains("Changed: 2 files.").Because(branch.Said);
        await Assert.That(branch.StandardOutput).Contains("asks for Program: src/BrowserAI/Relay/Committed.cs");

        async Task<string> writeAsync(string path, string text)
        {
            var file = Path.Combine(scratch.Path, path.Replace('/', Path.DirectorySeparatorChar));

            _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, text);

            return file;
        }

        async Task gitAsync(params string[] arguments)
        {
            var git = await ChildRunner.RunAsync(
                "git",
                ["-C", scratch.Path, "-c", "user.email=suite@invalid", "-c", "user.name=suite", "-c", "core.autocrlf=false", "-c", "commit.gpgsign=false", .. arguments],
                scratch.Path,
                TestDefaults.ProcessHang);

            await Assert.That(git.ExitCode).IsEqualTo(0).Because(git.StandardOutput + git.StandardError);
        }
    }

    /// <summary>With <c>-Owed</c> the groups run too, except the one that needs the installer lock.</summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheOwedGroupsRunWhenAskedForAndTheInstallersNever()
    {
        var run = await ScriptShell.RunAsync(Script, "-Plan", "-Owed", "-Paths", "src/BrowserAI/Program.cs");

        await Assert.That(run.StandardOutput).Contains("Runs: Quick, Program, Browser.").Because(run.Said);
        await Assert.That(run.StandardOutput).Contains("Still owed by this change: Installed. The full run has them.");
    }

    /// <summary>
    /// The run itself: it leaves unread what its tests did not ask for, takes no installer lock, and says that
    /// it is a quick check.
    /// </summary>
    [Test]
    public async Task AQuickCheckAsksTheMachineOnlyForWhatItsTestsNeed()
    {
        var (run, block) = await RunAsync("/*/*/ManualClockTests/*", release: false);

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(block);

        foreach (var row in new[] { "client CLI", "Codex CLI", "git", "release installer", ReleaseCut.Title, InstallerLock.Title })
        {
            await Assert.That(block).Contains("\n  " + row.PadRight(20) + "UNREAD ");
        }

        await Assert.That(block).Contains("A QUICK CHECK. It proves only what it ran");
        await Assert.That(block).DoesNotContain("This run exercised every layer.");
    }

    /// <summary>A quick check that says it is a release run, or that was started without a filter, is refused.</summary>
    [Test]
    public async Task AQuickCheckIsRefusedAsAReleaseAndWithoutAFilter()
    {
        await Assert.That(QuickCheck.Refusal(isOn: true, isReleaseRun: false, SuiteFilterVerdict.Filtered)).IsNull();
        await Assert.That(QuickCheck.Refusal(isOn: true, isReleaseRun: false, SuiteFilterVerdict.NotFiltered)!).Contains("was not filtered");
        await Assert.That(QuickCheck.Refusal(isOn: true, isReleaseRun: false, SuiteFilterVerdict.Unread)!).Contains("was not filtered");
        await Assert.That(QuickCheck.Refusal(isOn: true, isReleaseRun: true, SuiteFilterVerdict.Filtered)!).Contains(SuiteEnvironment.ReleaseRunVariable);

        // A run that is none is never refused for it.
        await Assert.That(QuickCheck.Refusal(isOn: false, isReleaseRun: true, SuiteFilterVerdict.NotFiltered)).IsNull();

        // The hook acts on it.
        var (run, block) = await RunAsync("/*/*/ManualClockTests/*", release: true);

        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(block);
        await Assert.That(run.StandardOutput + run.StandardError).Contains("A quick check leaves out what a release has to prove");
    }

    /// <summary>Starts a test host as a quick check and returns its run and its coverage block.</summary>
    private static async Task<(ChildRunner.Result Run, string Block)> RunAsync(string filter, bool release)
    {
        using var scratch = await ScratchDirectory.CreateAsync("quick-check");

        var run = await ChildRunner.RunAsync(
            Path.Combine(AppContext.BaseDirectory, "BrowserAI.Tests.exe"),
            ["--disable-logo", "--results-directory", scratch.Path, "--treenode-filter", filter],
            AppContext.BaseDirectory,
            TestDefaults.ProcessHang,
            new Dictionary<string, string?>
            {
                [QuickCheck.Variable] = "1",
                [SuiteEnvironment.ReleaseRunVariable] = release ? "1" : null,
                [SuiteFilter.ProbeVariable] = Path.Combine(scratch.Path, "filter.txt"),
            },
            encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var said = run.StandardOutput + run.StandardError;
        var block = Path.Combine(scratch.Path, "suite-coverage.txt");

        await Assert.That(File.Exists(block)).IsTrue().Because(said);

        return (run, await File.ReadAllTextAsync(block));
    }
}
