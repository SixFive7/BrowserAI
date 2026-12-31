// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.Cryptography;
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

    /// <summary>
    /// Each kind of change asks for its groups. A test file asks for those of its own tests and of the tests that use
    /// something of it, a shared file that only tests use asks for those of these tests, and a path that no line of the
    /// table knows asks for all of them.
    /// </summary>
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
    [Arguments("tests/BrowserAI.Tests/Harness/RelayRig.cs", "Program, Browser, Scripts, Installed")]
    [Arguments("tests/BrowserAI.Tests/Harness/HigherPack.cs", "Installed")]
    [Arguments("tests/BrowserAI.Tests/Harness/ScriptedModel.cs", "Installed")]
    [Arguments("tests/BrowserAI.Tests/Harness/ProbeChild.cs", "")]
    [Arguments("tests/BrowserAI.Tests/Harness/HStringText.cs;docs/updates.md", "")]
    [Arguments("tests/BrowserAI.Tests/Harness/NoSuchFile.cs", "Program, Browser, Scripts, Installed")]
    [Arguments("src/BrowserAI/Relay/BackgroundFinder.cs", "Program, Browser, Installed")]
    [Arguments("tests/BrowserAI.Tests/QuickCheckTests.cs", "Scripts")]
    [Arguments("tests/BrowserAI.Tests/ConversationsMapTests.cs", "Browser")]
    [Arguments("tests/BrowserAI.Tests/UpstreamSnapshotTests.cs", "Scripts")]
    [Arguments("tests/BrowserAI.Tests/RepositoryLayout.cs", "Program, Browser, Scripts, Installed")]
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
    /// The program is published before the tests exactly when a test that runs would refuse the one that is there:
    /// when one of the files it is made from has changed or is new, or when the publish is not whole. The tests of
    /// the scripts use it too, where there is one. And a program is never published without its payload.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each case has a small tree of its own, and one PowerShell runs the script in all of them. A stand-in for
    /// <c>dotnet</c> and one for the test program write down that they were started. The patterns of what a publish
    /// is made from are the program's own.
    /// </para>
    /// <para>
    /// The build puts nothing of a commit into the programs: not the number of commits, which the version has, and
    /// not the commit's hash, which goes to the compiler for the debugger. With either, a commit alone would make the
    /// next quick check compile everything again. The publish has the version that every other publish has.
    /// </para>
    /// <para>
    /// That one PowerShell stays open, as a person's does. So the lock of a check that ended is free, however it
    /// ended, and the variable that the check hands to its tests is what it was.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task TheProgramIsPublishedWhenATestThatRunsWouldRefuseIt()
    {
        const string Published = "src/BrowserAI/bin/Release/net11.0-windows/win-x64/";
        const string Marker = Published + "publish/payload/payload.json";

        // A path with a plus is written anew, one with a minus is taken away, and one with an equals sign gets a line more.
        (string Name, string Arguments, string Change, string Does)[] cases =
        [
            ("nothing changed", "-Owed -Paths src/BrowserAI/Program.cs", "", "build, run Quick,Program,Browser"),
            ("a source file", "-Owed -Paths src/BrowserAI/Relay/One.cs", "+src/BrowserAI/Program.cs", "build, publish, run Quick,Program,Browser"),
            ("a record that was not finished", "-Owed -Paths src/BrowserAI/Relay/One.cs", $"={Published}publish-inputs.txt", "build, publish, run Quick,Program,Browser"),
            ("nothing owed is run", "-Paths src/BrowserAI/Relay/One.cs", "+src/BrowserAI/Program.cs", "build, run Quick"),
            ("the changelog", "-Owed -Paths CHANGELOG.md", "+CHANGELOG.md", "build, publish, run Quick,Scripts"),
            ("the changelog, and no publish", "-Owed -Paths CHANGELOG.md", $"+CHANGELOG.md -{Published}publish -{Published}publish-inputs.txt", "build, run Quick,Scripts"),
            ("a new header", "-Owed -Paths third-party/sqlite/new.h", "+third-party/sqlite/new.h", "build, publish, run Quick,Program,Browser,Scripts"),
            ("new build rules", "-Owed -Paths build/new.targets", "+build/new.targets", "build, publish, run Quick,Program,Browser,Scripts"),
            ("another RegisterAI", "-Owed -Paths upstream/payload/registerai.json", "+upstream/payload/registerai.json", "build, publish, run Quick,Program,Browser,Scripts"),
            ("a publish without its payload", "-Owed -Paths src/BrowserAI/Relay/One.cs", $"-{Marker}", "build, publish, run Quick,Program,Browser"),
            ("no payload to publish", "-Owed -Paths src/BrowserAI/Relay/One.cs", "+src/BrowserAI/Program.cs -payload/payload.json", "build"),
        ];

        // One file for each pattern, and every file that the project names itself.
        string[] madeFrom =
        [
            "src/BrowserAI/Program.cs", "src/BrowserAI/BrowserAI.csproj", "third-party/sqlite/old.h", "build/old.targets",
            "upstream/payload/package-lock.json", "upstream/payload/registerai.json", "assets/BrowserAI.ico", "THIRD-PARTY-NOTICES.txt",
            "CHANGELOG.md", "tool-verdicts.json", "upstream/snapshots/tools-list.json",
        ];

        using var scratch = await ScratchDirectory.CreateAsync("quick-check-o'publish");

        var script = await File.ReadAllTextAsync(Script);
        var project = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "BrowserAI.csproj"));
        var start = new List<string>();

        foreach (var (at, one) in cases.Index())
        {
            var tree = $"tree-{at}/";

            await writeAsync(tree + "payload/payload.json", "{}");
            await writeAsync(tree + "tests/BrowserAI.Tests/bin/Quick/net11.0-windows/BrowserAI.Tests.exe.cmd", "@>> did.txt echo run %BROWSERAI_QUICK_CHECK%\r\n");

            foreach (var file in madeFrom)
            {
                await writeAsync(tree + file, file.EndsWith(".csproj", StringComparison.Ordinal) ? project : "as it was");
            }

            await writeAsync(tree + Published + "publish/BrowserAI.exe", "a program");
            await writeAsync(tree + Marker, "{}");
            await writeAsync(tree + Published + "publish-inputs.txt", string.Concat(await Task.WhenAll(madeFrom.Select(async file =>
                $"{Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(pathOf(tree + file))))} {pathOf(tree + file)}\r\n"))) + "\r\n");

            foreach (var change in one.Change.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (change[0] is '+')
                {
                    await writeAsync(tree + change[1..], "as it is now");
                }
                else if (change[0] is '=')
                {
                    await File.AppendAllTextAsync(pathOf(tree + change[1..]), "unfinished\r\n");
                }
                else if (Directory.Exists(pathOf(tree + change[1..])))
                {
                    _ = ScratchDirectory.RemoveTree(pathOf(tree + change[1..]));
                }
                else
                {
                    File.Delete(pathOf(tree + change[1..]));
                }
            }

            await writeAsync(tree + "build/test/Invoke-QuickCheck.ps1", script);
            start.Add($"& {quoted(tree + "build/test/Invoke-QuickCheck.ps1")} {one.Arguments} *> {quoted(tree + "said.txt")}");
            // Shares everything: a virus scanner does not refuse that, and a lock that shares nothing does.
            start.Add($"try {{ [System.IO.File]::Open({quoted(tree + ".work/suite/quick-check.lock")}, 'Open', 'Read', 'ReadWrite, Delete').Dispose() }} catch {{ '{one.Name}: the lock is held' }}");
        }

        start.Insert(0, $"$env:{QuickCheck.Variable} = '1'");
        start.Add($"\"The variable is $env:{QuickCheck.Variable}.\"");

        // The script starts both with the tree as their folder. One tree has a tag.
        await writeAsync("tree-1/tag.txt", "v2.1.0");
        await writeAsync("bin/dotnet.cmd", "@>> did.txt echo %~1\r\n@>> asked.txt echo %*\r\n");
        await writeAsync("bin/git.cmd", "@if not \"%~3\"==\"describe\" exit /b 1\r\n@if not exist \"%~2\\tag.txt\" exit /b 1\r\n@type \"%~2\\tag.txt\"\r\n");
        await writeAsync("start.ps1", string.Join("\r\n", start));

        var run = await ChildRunner.RunAsync(
            "pwsh",
            ["-NoProfile", "-NonInteractive", "-File", pathOf("start.ps1")],
            scratch.Path,
            TestDefaults.ProcessHang,
            new Dictionary<string, string?>
            {
                ["PATH"] = pathOf("bin") + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
                [QuickCheck.Variable] = null,
                [SuiteEnvironment.ReleaseRunVariable] = null,
            });

        await Assert.That(run.Exited).IsTrue().Because(run.StandardOutput + run.StandardError);
        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.StandardOutput + run.StandardError);

        var did = new List<string>();
        var said = new StringBuilder();

        foreach (var (at, one) in cases.Index())
        {
            var file = pathOf($"tree-{at}/did.txt");

            did.Add($"{one.Name}: {(File.Exists(file) ? string.Join(", ", await File.ReadAllLinesAsync(file)) : "nothing")}");
            _ = said.AppendLine(CultureInfo.InvariantCulture, $"--- {one.Name}").AppendLine(await File.ReadAllTextAsync(pathOf($"tree-{at}/said.txt")));
        }

        await Assert.That(string.Join(Environment.NewLine, did))
            .IsEqualTo(string.Join(Environment.NewLine, cases.Select(static one => $"{one.Name}: {one.Does}")))
            .Because($"{said}{run.StandardError}");
        await Assert.That(await File.ReadAllTextAsync(pathOf($"tree-{cases.Length - 1}/said.txt"))).Contains("NOT PUBLISHED: there is no payload").And.Contains("Build-Payload.ps1");

        await Assert.That(run.StandardOutput.Trim()).IsEqualTo("The variable is 1.");

        var tagged = await File.ReadAllLinesAsync(pathOf("tree-1/asked.txt"));
        var untagged = await File.ReadAllLinesAsync(pathOf("tree-0/asked.txt"));

        await Assert.That(tagged.Length).IsEqualTo(2);
        await Assert.That(tagged[0]).Contains("-p:MinVerVersionOverride=2.1.0-alpha.0").And.Contains("-p:EnableSourceLink=false");
        await Assert.That(tagged[1]).DoesNotContain("MinVer").And.DoesNotContain("EnableSourceLink");
        await Assert.That(untagged.Single()).DoesNotContain("MinVer").And.Contains("-p:EnableSourceLink=false");

        string pathOf(string path) => Path.Combine(scratch.Path, path.Replace('/', Path.DirectorySeparatorChar));

        string quoted(string path) => Shells.Quoted(pathOf(path));

        async Task writeAsync(string path, string text)
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(pathOf(path))!);
            await File.WriteAllTextAsync(pathOf(path), text);
        }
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

    /// <summary>
    /// A quick check has exactly the tests of the groups it names. A test too few, a row of arguments too
    /// few and a test of another group are each named.
    /// </summary>
    [Test]
    public async Task AQuickCheckThatHasOtherTestsThanItsGroupsIsRefused()
    {
        (string Test, string? Mark, int Cases)[] assembly = [("ATests.One", null, 1), ("ATests.Rows", null, 3), ("BTests.Program", "Program", 1), ("CTests.Shell", "Scripts", 2)];
        var both = new Dictionary<string, int>(StringComparer.Ordinal) { ["ATests.One"] = 1, ["ATests.Rows"] = 3, ["BTests.Program"] = 1 };

        await Assert.That(QuickCheck.BrokenPromise(QuickCheck.PromiseIn("Quick,Program"), assembly, both)).IsNull();
        await Assert.That(QuickCheck.BrokenPromise(QuickCheck.PromiseIn(QuickCheck.WithoutAPromise), assembly, both)).IsNull().Because("a run that promises nothing");
        await Assert.That(QuickCheck.BrokenPromise(QuickCheck.PromiseIn(null), assembly, both)).IsNull().Because("a run that is no quick check");

        await Assert.That(await wrongIn("Quick,Program,Scripts", both)).IsEqualTo("CTests.Shell: 0 cases, and its groups have 2");
        await Assert.That(await wrongIn("Quick", both)).IsEqualTo("BTests.Program: 1 cases, and its groups have 0");
        await Assert.That(await wrongIn("Quick,Program", new Dictionary<string, int>(both) { ["ATests.Rows"] = 2 })).IsEqualTo("ATests.Rows: 2 cases, and its groups have 3");

        // The hook acts on it: this child names the tests without a mark, and has those of one class.
        var (run, _) = await RunAsync("/*/*/ManualClockTests/*", release: false, groups: QuickCheck.Unmarked);

        await Assert.That(run.ExitCode).IsNotEqualTo(0).Because(run.StandardOutput + run.StandardError);
        await Assert.That(run.StandardOutput + run.StandardError).Contains("This quick check says that it ran Quick, and ");

        async Task<string> wrongIn(string groups, IReadOnlyDictionary<string, int> selected)
        {
            var refusal = QuickCheck.BrokenPromise(QuickCheck.PromiseIn(groups), assembly, selected);

            await Assert.That(refusal).IsNotNull();

            return refusal![(refusal.IndexOf(Environment.NewLine, StringComparison.Ordinal) + Environment.NewLine.Length)..];
        }
    }

    /// <summary>Starts a test host as a quick check and returns its run and its coverage block.</summary>
    /// <param name="filter">What it runs.</param>
    /// <param name="release">Whether it says that it is a release run.</param>
    /// <param name="groups">The groups it promises, or the value of a quick check that promises none.</param>
    private static async Task<(ChildRunner.Result Run, string Block)> RunAsync(string filter, bool release, string groups = QuickCheck.WithoutAPromise)
    {
        using var scratch = await ScratchDirectory.CreateAsync("quick-check");

        var (run, _) = await ChildTestHost.RunAsync(
            scratch.Path,
            filter,
            (QuickCheck.Variable, groups),
            (SuiteEnvironment.ReleaseRunVariable, release ? "1" : null));

        return (run, await File.ReadAllTextAsync(ChildTestHost.BlockIn(scratch.Path)));
    }
}
