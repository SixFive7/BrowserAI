// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.Cryptography;
using System.Text;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// Every file a product project compiles into the binary counts for the freshness of the published binary.
/// Without that, the tests that drive the published binary would run one that lacks an edit to such a file and
/// call it fresh.
/// </summary>
internal sealed class CompiledInFilesTests
{
    /// <summary>
    /// Asked of the project files and not of the freshness check, because that check says nothing about a file it
    /// never looked at. The projects are read here from the working tree, and the inputs come from the copies the
    /// suite carries, so these are two readings.
    /// </summary>
    [Test]
    public async Task TheFreshnessCheckWatchesEveryFileAProductProjectCompilesIn()
    {
        var projects = RepositoryLayout.ProjectFiles
            .Select(static file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/'))
            .Where(static path => path.StartsWith(RepositoryCopy.ProductProjectPrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(projects.Count).IsGreaterThanOrEqualTo(3).Because("the positive control: the tree holds the product's three projects");
        await Assert.That(string.Join(", ", RepositoryCopy.ProductProjects().Select(static project => project.Path)))
            .IsEqualTo(string.Join(", ", projects))
            .Because("the freshness inputs are read from the copies of the product projects the suite carries, so it must carry every one");

        var named = new List<string>();

        foreach (var project in projects)
        {
            var (paths, problems) = PublishedSlice.CompiledInBy(project, await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, project)));

            await Assert.That(string.Join(Environment.NewLine, problems)).IsEmpty();
            named.AddRange(paths);
        }

        // The control: files the binary compiles in, from the root and from a project's own folder.
        await Assert.That(named).Contains("CHANGELOG.md");
        await Assert.That(named).Contains("src/BrowserAI.App/Page/page.css");
        await Assert.That(named).Contains("src/BrowserAI.App/Page/page.js");
        await Assert.That(named).Contains("upstream-snapshots/tools-list.json");
        await Assert.That(named).Contains("tool-verdicts.json");

        var watched = PublishedSlice.FreshnessInputs
            .Select(static file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        await Assert.That(string.Join(", ", named.Where(path => !watched.Contains(path))))
            .IsEmpty()
            .Because("a file the binary compiles in and the freshness check does not watch leaves a publish older than it reading as fresh");
        await Assert.That(string.Join(Environment.NewLine, PublishedSlice.CompiledInProblems)).IsEmpty();

        foreach (var path in named)
        {
            await Assert.That(File.Exists(Path.Combine(RepositoryLayout.Root.FullName, path)))
                .IsTrue()
                .Because($"{path}: an input that is not there never reads as newer than the binary");
        }

        // The reading over a project text made here: each shape it resolves, and each it refuses.
        var (resolved, refused) = PublishedSlice.CompiledInBy(
            "src/Example/Example.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <EmbeddedResource Include="..\..\CHANGELOG.md" LogicalName="A" />
                <EmbeddedResource Include="$(MSBuildThisFileDirectory)..\..\tool-verdicts.json" LogicalName="B" />
                <EmbeddedResource Include="Assets\page.css;Assets\page.js" />
                <EmbeddedResource Update="Strings.resx" />
                <EmbeddedResource Include="..\..\docs\*.md" />
                <EmbeddedResource Include="$(SolutionDir)x.json" />
                <EmbeddedResource Include="..\..\..\outside.txt" />
              </ItemGroup>
            </Project>
            """);

        await Assert.That(string.Join("|", resolved)).IsEqualTo("CHANGELOG.md|tool-verdicts.json|src/Example/Assets/page.css|src/Example/Assets/page.js");
        await Assert.That(refused.Count).IsEqualTo(3).Because(string.Join(Environment.NewLine, refused));
        await Assert.That(refused[0]).Contains("docs\\*.md");
        await Assert.That(refused[1]).Contains("$(SolutionDir)");
        await Assert.That(refused[2]).Contains("outside the repository");
    }

    /// <summary>
    /// An input counts as changed when its bytes did. A file that is only stamped anew, as a checkout does, asks
    /// for no new publish.
    /// </summary>
    [Test]
    public async Task AnInputCountsAsChangedWhenItsBytesDidAndNotWhenItsTimeDid()
    {
        using var tree = await ScratchDirectory.CreateAsync("publish-inputs");

        var code = new FileInfo(Path.Combine(tree.Path, "src", "Program.cs"));
        var notes = new FileInfo(Path.Combine(tree.Path, "CHANGELOG.md"));

        _ = Directory.CreateDirectory(code.DirectoryName!);
        await File.WriteAllTextAsync(code.FullName, "code");
        await File.WriteAllTextAsync(notes.FullName, "notes");

        // One path as a publish writes it, and one from the root.
        string[] record =
        [
            $"{Hash("code")} {code.FullName}",
            $"{Hash("notes")} CHANGELOG.md",
        ];

        await Assert.That(await PublishedSlice.ChangedSinceAsync(record, tree.Path, [code, notes])).IsEmpty();

        File.SetLastWriteTimeUtc(code.FullName, DateTime.UtcNow.AddDays(1));

        await Assert.That(await PublishedSlice.ChangedSinceAsync(record, tree.Path, [code, notes])).IsEmpty();

        // Other bytes, a file the publish did not know, and one that is gone.
        await File.WriteAllTextAsync(notes.FullName, "Notes");

        await Assert.That(string.Join("|", await PublishedSlice.ChangedSinceAsync(record, tree.Path, [code, notes]))).IsEqualTo("CHANGELOG.md");
        await Assert.That(string.Join("|", await PublishedSlice.ChangedSinceAsync(record[..1], tree.Path, [code, notes]))).IsEqualTo("CHANGELOG.md (new)");

        File.Delete(code.FullName);

        await Assert.That(string.Join("|", await PublishedSlice.ChangedSinceAsync(record[..1], tree.Path, []))).IsEqualTo(@"src\Program.cs (gone)");
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
