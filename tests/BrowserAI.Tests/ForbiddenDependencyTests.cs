// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The packages this repository may not take, and the tools of Playwright's that it may not call of its
/// own.
/// </summary>
/// <remarks>
/// A banned symbol cannot hold this: without the reference the forbidden type does not resolve, so
/// the analyzer matches nothing until somebody has added the package and written code against it.
/// Versions stand only in <c>Directory.Packages.props</c>, but the project files are read as well,
/// because a <c>PackageReference</c> without a version is still a reference.
/// </remarks>
internal sealed partial class ForbiddenDependencyTests
{
    [Test]
    public async Task NoProjectDrivesPlaywrightDirectly()
    {
        // BrowserAI is a proxy: it starts @playwright/mcp and forwards JSON-RPC. The .NET binding
        // would be a second way to reach the browser.
        await Assert.That(string.Join(Environment.NewLine, await MentioningAsync("Microsoft.Playwright"))).IsEmpty();
    }

    /// <summary>
    /// The files that call a tool of Playwright's without an AI having asked for that tool, with the tools
    /// they call: to bring tabs back, to close the browser, and to read which page is open.
    /// </summary>
    private static readonly string[] CallsOfTheirOwn =
    [
        @"src\BrowserAI\Sessions\DeviceTabs.cs: BrowserCloseTool, RunCodeTool",
        @"src\BrowserAI\Sessions\FirefoxRestore.cs: TabsTool",
        @"src\BrowserAI\Sessions\FirefoxRestore.ErrorPages.cs: RunCodeTool",
        @"src\BrowserAI\Sessions\LiveSession.Closing.cs: BrowserCloseTool",
        @"src\BrowserAI\Sessions\PageTools.cs: TabsTool",
    ];

    /// <summary>
    /// No other place in the product calls a tool of Playwright's of its own. A tool that is put together from
    /// several of Playwright's would be such a place, and <c>internals/scope.md</c> says why BrowserAI has
    /// none.
    /// </summary>
    /// <remarks>
    /// A call that is passed on has its method in a variable and is not counted. A new tool put together from
    /// calls these files make already is not seen.
    /// </remarks>
    [Test]
    public async Task OnlyTheNamedPlacesCallAToolOfPlaywrightsOfTheirOwn()
    {
        var found = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var tools = ToolsCalledIn(await RepositoryLayout.ReadCodeAsync(file));

            if (tools.Count > 0)
            {
                found.Add($"{Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName)}: {string.Join(", ", tools)}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, found.Order(StringComparer.OrdinalIgnoreCase)))
            .IsEqualTo(string.Join(Environment.NewLine, CallsOfTheirOwn))
            .Because("BrowserAI passes an AI's calls on. A new call of its own is a decision about its scope, and gets a line in internals/scope.md and here");

        // The controls: both ways of writing the call, a tool under its own name, and a call that cannot be read.
        await Assert.That(string.Join(", ", ToolsCalledIn(
            "await child.AskAsync(\n    RequestMethods.ToolsCall,\n    new JsonObject\n    {\n        [\"name\"] = LiveSession.TabsTool,\n    },\n    token);"
            + "\nawait child.AskAsync(RequestMethods.ToolsCall, Call(\"browser_click\", []), token);"
            + "\nawait child.AskAsync(\"tools/call\", composed, token);"))).IsEqualTo("\"browser_click\", TabsTool, a tool this test cannot read");

        // Not a call of its own: the method compared, and a call that is passed on.
        await Assert.That(ToolsCalledIn("case RequestMethods.ToolsCall:\nawait child.AskAsync(request.Method, forwarded, token);")).IsEmpty();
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
            .Because("generated output from third-party metadata ships with that metadata's notice, as internals/DECISIONS.md says");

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

    /// <summary>The tools that code calls by a method it names itself, each once.</summary>
    private static List<string> ToolsCalledIn(string code) =>
    [
        .. OwnCall().Matches(code)
            .Select(static call => call.Groups["tool"] is { Success: true, Value: var tool } ? tool : "a tool this test cannot read")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>A call of <c>tools/call</c>, with the tool it names where that stands in the call.</summary>
    [GeneratedRegex(
        @"(?:\bRequestMethods\.ToolsCall|""tools/call"")\s*,(?:\s*(?:new\s+JsonObject\s*\{\s*\[""name""\]\s*=\s*|Call\()(?:\w+\.)*(?<tool>\w+|""[^""]*"")\s*[,}])?",
        RegexOptions.CultureInvariant)]
    private static partial Regex OwnCall();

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
