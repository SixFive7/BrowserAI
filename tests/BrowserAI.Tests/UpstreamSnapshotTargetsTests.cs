// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Xml.Linq;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// <c>build/UpstreamSnapshots.targets</c> compares the snapshots again when one of them is gone, and leaves an
/// unchanged set alone.
/// </summary>
internal sealed class UpstreamSnapshotTargetsTests
{
    /// <summary>What the step compares besides the snapshots, from the root of the repository.</summary>
    private static readonly string[] OtherInputs =
    [
        @"build\payload\upstream-snapshots.mjs",
        @"payload\node\node.exe",
        @"payload\mcp\package-lock.json",
        @"payload\mcp\node_modules\@playwright\mcp\cli.js",
        @"payload\mcp\node_modules\@playwright\mcp\config.d.ts",
        @"payload\mcp\node_modules\playwright-core\browsers.json",
        @"payload\mcp\node_modules\playwright-core\lib\coreBundle.js",
    ];

    /// <summary>
    /// The build after a snapshot was deleted fails and names it, for each of the four. A build with nothing
    /// changed does not make the comparison.
    /// </summary>
    /// <remarks>
    /// One start of MSBuild does all the builds, in a copy of the real file with empty files around it. The script
    /// that compares is a stand-in, which writes down each time it runs what it found. A snapshot is put back with
    /// the time it had, so that the next build sees no change from it.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task ADeletedSnapshotIsComparedInTheNextBuildAndAnUnchangedSetIsNot()
    {
        using var scratch = await ScratchDirectory.CreateAsync("snapshot-o'targets");

        string at(params string[] names) => Path.Combine([scratch.Path, .. names]);

        foreach (var file in OtherInputs.Concat(UpstreamSnapshotTests.TheFour.Select(name => Path.Combine("upstream", "snapshots", name))))
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(at(file))!);
            await File.WriteAllTextAsync(at(file), string.Empty);
        }

        var runs = at("runs.txt");

        await TestFiles.CopyAsync(
            RepositoryLayout.Script("UpstreamSnapshots.targets"),
            at("build", "UpstreamSnapshots.targets"));
        await File.WriteAllTextAsync(RepositoryLayout.ScriptIn(scratch.Path, "Update-UpstreamSnapshots.ps1"), $$"""
            $gone = @('{{string.Join("', '", UpstreamSnapshotTests.TheFour)}}') |
                Where-Object { -not (Test-Path -LiteralPath (Join-Path {{Shells.Quoted(at("upstream", "snapshots"))}} $_)) }
            $found = $gone ? "without $gone" : 'all four'
            Add-Content -LiteralPath {{Shells.Quoted(runs)}} -Value $found
            $found
            exit ($gone ? 1 : 0)
            """);

        // The stamp goes into this folder, which a real build has from its restore.
        _ = Directory.CreateDirectory(at("tests", "obj"));

        var project = at("tests", "snapshots.proj");

        await File.WriteAllTextAsync(project, ProjectOf(at("upstream", "snapshots"), at("away")).ToString());

        var build = await ChildRunner.RunAsync(
            "dotnet",
            ["msbuild", project, "-nologo", "-m:1", "-nodeReuse:false", "-tl:off", "-v:minimal"],
            scratch.Path,
            TestDefaults.ProcessHang);

        var said = build.StandardOutput + build.StandardError;

        // The first build has no stamp and compares. The last one finds everything as it was, and does not.
        await Assert.That(File.Exists(runs)).IsTrue().Because(said);
        await Assert.That(string.Join(", ", await File.ReadAllLinesAsync(runs)))
            .IsEqualTo(string.Join(", ", UpstreamSnapshotTests.TheFour.Select(name => $"without {name}").Prepend("all four")))
            .Because($"each line is one time that the comparison ran. MSBuild said:{Environment.NewLine}{said}");

        // What the comparison says becomes the build's error.
        await Assert.That(string.Join(", ", UpstreamSnapshotTests.TheFour.Where(name => !said.Contains($"error : without {name}", StringComparison.Ordinal))))
            .IsEmpty().Because(said);
    }

    /// <summary>
    /// A publish of the program compares the snapshots with the payload too, and a build of it leaves that to the
    /// test project.
    /// </summary>
    /// <remarks>
    /// MSBuild is asked what the project says and builds nothing. The step is known by a property that only its file
    /// sets.
    /// </remarks>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    [Property("Ring", "Scripts")]
    public async Task APublishOfTheProgramComparesAndABuildOfItDoesNot(bool publishes)
    {
        var asked = await ChildRunner.RunAsync(
            "dotnet",
            [
                "msbuild",
                Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "BrowserAI.csproj"),
                "-nologo",
                "-getProperty:UpstreamSnapshotScript",
                $"-p:_IsPublishing={(publishes ? "true" : string.Empty)}",
            ],
            RepositoryLayout.Root.FullName,
            TestDefaults.ProcessHang);

        var said = asked.StandardOutput + asked.StandardError;

        await Assert.That(asked.ExitCode).IsEqualTo(0).Because(said);
        await Assert.That(asked.StandardOutput.Contains("Update-UpstreamSnapshots.ps1", StringComparison.Ordinal)).IsEqualTo(publishes).Because(said);
    }

    /// <summary>
    /// A project that builds once with everything there, once without each snapshot, and once more with everything
    /// there. A failed build does not stop the rest.
    /// </summary>
    private static XElement ProjectOf(string snapshots, string away) =>
        new(
            "Project",
            new XAttribute("DefaultTargets", "Every"),
            new XElement("PropertyGroup", new XElement("BaseIntermediateOutputPath", @"obj\")),
            new XElement("Import", new XAttribute("Project", @"..\build\UpstreamSnapshots.targets")),
            new XElement("Target", new XAttribute("Name", "Build")),
            new XElement(
                "Target",
                new XAttribute("Name", "Every"),
                BuildCalled("first"),
                UpstreamSnapshotTests.TheFour.Select(name => new[]
                {
                    Move(Path.Combine(snapshots, name), Path.Combine(away, name)),
                    BuildCalled(name),
                    Move(Path.Combine(away, name), Path.Combine(snapshots, name)),
                }),
                BuildCalled("last")));

    /// <summary>One build of the project. The name makes MSBuild read the project again.</summary>
    private static XElement BuildCalled(string name) =>
        new(
            "MSBuild",
            new XAttribute("Projects", "$(MSBuildProjectFullPath)"),
            new XAttribute("Targets", "Build"),
            new XAttribute("Properties", $"Called={name}"),
            new XAttribute("ContinueOnError", "true"));

    /// <summary>Moves a file, with its times.</summary>
    private static XElement Move(string from, string to) =>
        new("Move", new XAttribute("SourceFiles", from), new XAttribute("DestinationFiles", to));
}
