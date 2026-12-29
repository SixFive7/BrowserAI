// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The packages this repository may not take.</summary>
/// <remarks>
/// A banned symbol cannot hold this: without the reference the forbidden type does not resolve, so
/// the analyzer matches nothing until somebody has added the package and written code against it.
/// Versions stand only in <c>Directory.Packages.props</c>, but the project files are read as well,
/// because a <c>PackageReference</c> without a version is still a reference.
/// </remarks>
internal sealed class ForbiddenDependencyTests
{
    [Test]
    public async Task NoProjectDrivesPlaywrightDirectly()
    {
        // BrowserAI is a proxy: it starts @playwright/mcp and forwards JSON-RPC. The .NET binding
        // would be a second way to reach the browser.
        await Assert.That(string.Join(Environment.NewLine, await MentioningAsync("Microsoft.Playwright"))).IsEmpty();
    }

    [Test]
    public async Task NeitherFluentAssertionsNorTheTestSdkIsReferenced()
    {
        // FluentAssertions is commercial from 8.0.0, and versions float to the latest here.
        // Microsoft.NET.Test.Sdk conflicts with TUnit, which runs on Microsoft.Testing.Platform
        // only, and it is easily added by habit.
        await Assert.That(string.Join(Environment.NewLine, await MentioningAsync("FluentAssertions"))).IsEmpty();
        await Assert.That(string.Join(Environment.NewLine, await MentioningAsync("Microsoft.NET.Test.Sdk"))).IsEmpty();

        // The scan reads the file that matters, so the checks above do not pass by reading nothing.
        await Assert.That(RepositoryLayout.BuildFiles.Any(file =>
            string.Equals(file.Name, "Directory.Packages.props", StringComparison.OrdinalIgnoreCase))).IsTrue();
        await Assert.That((await MentioningAsync("TUnit")).Count).IsGreaterThan(0);
    }

    /// <summary>
    /// The meta package brings <c>SQLitePCLRaw.bundle_e_sqlite3</c>, whose own native SQLite would
    /// replace the version in <c>third-party/sqlite</c> without anything failing.
    /// </summary>
    /// <remarks>
    /// <c>Microsoft.Data.Sqlite.Core</c> carries no native library and is not banned.
    /// <c>SourceGear.sqlite3</c> is the control: it puts an <c>e_sqlite3.dll</c> beside a test host
    /// that runs on CoreCLR.
    /// </remarks>
    [Test]
    public async Task TheSqliteMetaPackageIsNeverReferenced()
    {
        await Assert.That(string.Join(Environment.NewLine, await MentioningAsync("Microsoft.Data.Sqlite"))).IsEmpty();

        // The control: the scan can see a SQLite reference. This one must never reach the product,
        // which is a single file because no native package is in its graph.
        var native = (await MentioningAsync("SourceGear.sqlite3")).ToList();

        // Exactly three: the central version, the tests, and the test probe, which opens sessions
        // too and needs the DLL beside it.
        await Assert.That(native.Count).IsEqualTo(3);
        await Assert.That(native.Any(line => line.StartsWith("Directory.Packages.props", StringComparison.Ordinal))).IsTrue();
        await Assert.That(native.Any(line => line.Contains("BrowserAI.Tests.csproj", StringComparison.Ordinal))).IsTrue();
        await Assert.That(native.Any(line => line.Contains("BrowserAI.TestProbe.csproj", StringComparison.Ordinal))).IsTrue();
        await Assert.That(native.Any(line => line.Contains($"src{Path.DirectorySeparatorChar}BrowserAI", StringComparison.Ordinal))).IsFalse();
    }


    /// <summary>
    /// Generated declarations compile into the program that references the generator, so the notice
    /// of every metadata package the generator reads has to ship with it.
    /// </summary>
    /// <remarks>
    /// The packages are read from the test project's lock file, so a new one joins by itself.
    /// C#/WinRT projections are not covered: they come through the target framework or
    /// <c>Microsoft.Windows.CsWinRT</c>, and a person has to add their notice.
    /// </remarks>
    [Test]
    public async Task AProjectUnderSrcThatReferencesTheCodeGeneratorShipsTheMetadatasNotice()
    {
        var references = (await MentioningAsync(CodeGenerator)).ToList();
        var metadata = await MetadataTheGeneratorReadsAsync();
        var notices = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, NoticesFile));

        await Assert.That(string.Join(Environment.NewLine, MissingNotices(references, metadata, notices)))
            .IsEmpty()
            .Because("generated output from third-party metadata ships with that metadata's notice: internals/DECISIONS.md, Generated code, decided 2026-09-24");

        // An empty list would let every shipping reference pass.
        await Assert.That(metadata).Contains("Microsoft.Windows.SDK.Win32Metadata");

        // The tests use the generator to check the hand-written interop structs, and the scan sees
        // it: the central version and the reference.
        await Assert.That(references.Any(line => line.StartsWith("Directory.Packages.props", StringComparison.Ordinal))).IsTrue();
        await Assert.That(references.Any(line => line.Contains("BrowserAI.Tests.csproj", StringComparison.Ordinal))).IsTrue();

        // The control, both ways: a shipping reference without a notice is named once per package,
        // one with every notice is not, and a test project's reference is not a shipping one.
        string[] shipping = [$"src{Path.DirectorySeparatorChar}BrowserAI{Path.DirectorySeparatorChar}BrowserAI.csproj:9: <PackageReference Include=\"{CodeGenerator}\" />"];
        string[] oracle = [$"tests{Path.DirectorySeparatorChar}BrowserAI.Tests{Path.DirectorySeparatorChar}BrowserAI.Tests.csproj:9: <PackageReference Include=\"{CodeGenerator}\" />"];

        await Assert.That(MissingNotices(shipping, metadata, "no notice here").Count).IsEqualTo(metadata.Count);
        await Assert.That(MissingNotices(shipping, metadata, string.Join(Environment.NewLine, metadata))).IsEmpty();
        await Assert.That(MissingNotices(oracle, metadata, "no notice here")).IsEmpty();
    }

    private const string CodeGenerator = "Microsoft.Windows.CsWin32";

    /// <summary>The file that travels beside the binary with every notice in it.</summary>
    private const string NoticesFile = "THIRD-PARTY-NOTICES.txt";

    /// <summary>The packages the generator depends on, from the test project's lock file.</summary>
    private static async Task<List<string>> MetadataTheGeneratorReadsAsync()
    {
        var lockFile = Path.Combine(RepositoryLayout.Root.FullName, "tests", "BrowserAI.Tests", "packages.lock.json");

        using var document = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(lockFile));

        var found = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var framework in document.RootElement.GetProperty("dependencies").EnumerateObject())
        {
            if (framework.Value.TryGetProperty(CodeGenerator, out var generator)
                && generator.TryGetProperty("dependencies", out var dependencies))
            {
                foreach (var dependency in dependencies.EnumerateObject())
                {
                    _ = found.Add(dependency.Name);
                }
            }
        }

        return [.. found];
    }

    /// <summary>
    /// One complaint for each shipping reference and each metadata notice it lacks.
    /// </summary>
    private static List<string> MissingNotices(IEnumerable<string> references, IReadOnlyList<string> metadata, string notices) =>
    [
        .. from reference in references
           where reference.StartsWith($"src{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
           from package in metadata
           where !notices.Contains(package, StringComparison.Ordinal)
           select $"{reference} ships generated output and {NoticesFile} does not name {package}, whose metadata that output is generated from",
    ];

    /// <summary>Every line of a build file that references a package.</summary>
    /// <remarks>
    /// It matches the <c>Include=</c> attribute and not the bare name, because
    /// <c>Directory.Packages.props</c> names forbidden packages in the comment that forbids them. A
    /// reference inside a comment matches, on purpose: it comes back by deleting a few characters.
    /// </remarks>
    private static async Task<List<string>> MentioningAsync(string package)
    {
        var texts = await TestFiles.ReadAllTextAsync(RepositoryLayout.BuildFiles);

        return
        [
            .. from file in RepositoryLayout.BuildFiles
               from line in texts[file.FullName].Split('\n').Select(static line => line.TrimEnd('\r')).Index()
               where line.Item.Contains($"Include=\"{package}\"", StringComparison.OrdinalIgnoreCase)
               select $"{Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName)}:{line.Index + 1}: {line.Item.Trim()}",
        ];
    }
}
