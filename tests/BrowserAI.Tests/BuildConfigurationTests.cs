// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The properties of the build configuration that the versioning policy depends on.</summary>
/// <remarks>
/// A version typed in a project file wins for that project, and <c>packages.lock.json</c> records it, so the
/// artifact holds a version nobody chose. A red test here is fixed in the project file and never in the test.
/// </remarks>
internal sealed partial class BuildConfigurationTests
{
    /// <summary>The AOT, trim and single-file settings that only the assembly they are about may set.</summary>
    private static readonly string[] PerAssemblyOnly =
    [
        "PublishAot",
        "EnableAotAnalyzer",
        "EnableTrimAnalyzer",
        "EnableSingleFileAnalyzer",
        "SuppressTrimAnalysisWarnings",
        "SuppressAotAnalysisWarnings",
        "TrimmerSingleWarn",
        "ILLinkTreatWarningsAsErrors",
        "IsTrimmable",
        "PublishTrimmed",
    ];

    private static readonly string[] TrimSuppressionOff = ["false"];

    private static readonly string[] LongPathAware = ["true"];

    private static readonly string[] AsInvoker = ["asInvoker"];

    [Test]
    public async Task NoProjectFileDeclaresAPackageVersion()
    {
        var documents = await TestFiles.LoadXmlAsync(RepositoryLayout.ProjectFiles);

        var offenders = RepositoryLayout.ProjectFiles
            .SelectMany(file => documents[file.FullName].Descendants()
                .Where(element =>
                    (element.Name.LocalName is "PackageReference" && element.Attribute("Version") is not null)
                    || element.Name.LocalName is "PackageVersion")
                .Select(element => $"{Relative(file)}: <{element.Name.LocalName} Include=\"{element.Attribute("Include")?.Value}\" Version=\"{element.Attribute("Version")?.Value}\" />"))
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    [Test]
    public async Task NoProjectFileContainsAVersionLiteral()
    {
        // Comments explain the policy, and Error, Warning and Message tasks only report a version, so both are
        // stripped first. A pin is always a value somewhere else in the file.
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.ProjectFiles)
        {
            var document = await TestFiles.LoadXmlAsync(file.FullName);
            document.DescendantNodes().OfType<XComment>().Remove();
            document.Descendants()
                .Where(element => element.Name.LocalName is "Error" or "Warning" or "Message")
                .Remove();

            offenders.AddRange(VersionLiteral()
                .Matches(document.ToString())
                .Select(match => $"{Relative(file)}: {match.Value}"));
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    [Test]
    public async Task EveryCentrallyManagedPackageVersionFloats()
    {
        var packages = (await CentralPackageManagementAsync()).Descendants()
            .Where(element => element.Name.LocalName is "PackageVersion")
            .ToList();

        // An empty file would pass the check below without proving anything.
        await Assert.That(packages).IsNotEmpty();

        var pinned = packages
            .Where(element => element.Attribute("Version")?.Value is not "*")
            .Select(element => $"{element.Attribute("Include")?.Value} = {element.Attribute("Version")?.Value}")
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, pinned)).IsEmpty();
    }

    [Test]
    public async Task CentralPackageManagementIsOnWithTransitivePinning()
    {
        var properties = (await CentralPackageManagementAsync()).Descendants()
            .Where(element => element.Name.LocalName is "ManagePackageVersionsCentrally" or "CentralPackageTransitivePinningEnabled")
            .ToDictionary(element => element.Name.LocalName, element => element.Value, StringComparer.Ordinal);

        await Assert.That(properties.GetValueOrDefault("ManagePackageVersionsCentrally")).IsEqualTo("true");
        await Assert.That(properties.GetValueOrDefault("CentralPackageTransitivePinningEnabled")).IsEqualTo("true");
    }

    [Test]
    public async Task NoBuildFileSuppressesWarnings()
    {
        // NoWarn beats both WarningsAsErrors and an .editorconfig severity for compiler diagnostics (SDK
        // 10.0.302), so only a test can defend a warning that is an error. A suppression at the line that needs
        // it, with its reason, stays allowed.
        var documents = await TestFiles.LoadXmlAsync(RepositoryLayout.BuildFiles);

        var offenders = RepositoryLayout.BuildFiles
            .SelectMany(file => documents[file.FullName].Descendants()
                .Where(element => element.Name.LocalName is "NoWarn" or "WarningsNotAsErrors")
                .Select(element => $"{Relative(file)}: <{element.Name.LocalName}>{element.Value}</{element.Name.LocalName}>"))
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    /// <summary>
    /// The setting strips the framework's exception messages and leaves bare resource keys, and a model reads
    /// BrowserAI's error text to decide what to do next (<see cref="Sessions.SessionErrors"/>). It has to be
    /// there as <c>false</c>, although that is the default, so that a change to <c>true</c> shows as a change.
    /// </summary>
    [Test]
    public async Task UseSystemResourceKeysIsExplicitlyFalseEverywhereItAppears()
    {
        var documents = await TestFiles.LoadXmlAsync(RepositoryLayout.BuildFiles);

        var declarations = RepositoryLayout.BuildFiles
            .SelectMany(file => documents[file.FullName].Descendants()
                .Where(element => element.Name.LocalName is "UseSystemResourceKeys")
                .Select(element => (File: Relative(file), element.Value)))
            .ToList();

        // Anything other than `false`, in whichever file it arrives.
        var enabled = declarations
            .Where(declaration => !string.Equals(declaration.Value, "false", StringComparison.OrdinalIgnoreCase))
            .Select(declaration => $"{declaration.File}: <UseSystemResourceKeys>{declaration.Value}</UseSystemResourceKeys>")
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, enabled)).IsEmpty();

        // Stated and not defaulted, in the file that applies to every project.
        await Assert.That(declarations.Select(declaration => declaration.File))
            .Contains("Directory.Build.props");
    }

    /// <summary>
    /// <see cref="NoBuildFileSuppressesWarnings"/> forbids the two ways to demote a warning; this holds the
    /// property that promotes them, in the file that reaches every project.
    /// </summary>
    [Test]
    public async Task WarningsAreErrorsForEveryProject()
    {
        var declarations = await DeclarationsAsync("TreatWarningsAsErrors");

        var demoted = declarations
            .Where(declaration => !string.Equals(declaration.Value, "true", StringComparison.OrdinalIgnoreCase))
            .Select(declaration => $"{declaration.File}: <TreatWarningsAsErrors>{declaration.Value}</TreatWarningsAsErrors>");

        await Assert.That(string.Join(Environment.NewLine, demoted)).IsEmpty();
        await Assert.That(declarations.Select(declaration => declaration.File)).Contains("Directory.Build.props");
    }

    /// <summary>
    /// The branch the compiler proves unreachable is usually a guard, a <c>catch</c> or a cleanup path. Named by
    /// itself, <c>CS0162</c> stays an error also without <c>TreatWarningsAsErrors</c>.
    /// </summary>
    [Test]
    public async Task UnreachableCodeIsPromotedToAnErrorByName()
    {
        var promotions = await DeclarationsAsync("WarningsAsErrors");

        await Assert.That(promotions.Select(declaration => declaration.File)).Contains("Directory.Build.props");

        await Assert.That(promotions
            .Where(declaration => string.Equals(declaration.File, "Directory.Build.props", StringComparison.Ordinal))
            .Any(declaration => declaration.Value.Contains("CS0162", StringComparison.Ordinal)))
            .IsTrue();
    }

    /// <summary>
    /// A repository-wide suppression would silence the warning for every assembly that is added later. The shipped
    /// assembly has to say <c>false</c> in its own file, or the check would rest on <c>PublishAot</c>'s defaults.
    /// </summary>
    [Test]
    public async Task AotAndTrimAnalysisIsScopedPerAssemblyAndNeverRepoWide()
    {
        var documents = await TestFiles.LoadXmlAsync(RepositoryLayout.RepositoryWideBuildFiles);

        var repoWide = RepositoryLayout.RepositoryWideBuildFiles
            .SelectMany(file => documents[file.FullName].Descendants()
                .Where(element => PerAssemblyOnly.Contains(element.Name.LocalName, StringComparer.Ordinal))
                .Select(element => $"{Relative(file)}: <{element.Name.LocalName}>{element.Value}</{element.Name.LocalName}> reaches every project, including the ones that do not exist yet"));

        await Assert.That(string.Join(Environment.NewLine, repoWide)).IsEmpty();

        // The assembly that ships still says it, in its own file.
        var product = (await TestFiles.LoadXmlAsync(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "BrowserAI.csproj")))
            .Descendants()
            .Where(element => element.Name.LocalName is "SuppressTrimAnalysisWarnings")
            .Select(element => element.Value)
            .ToList();

        await Assert.That(product).IsEquivalentTo(TrimSuppressionOff);
    }

    /// <summary>
    /// Without <c>rollForward</c> the build works on a PC that has the exact SDK and fails on the next one, and
    /// without the runner setting <c>dotnet test</c> takes the VSTest path, which TUnit cannot run on.
    /// </summary>
    [Test]
    public async Task TheSdkFloorRollsForwardAndTheRunnerIsTheOneTUnitNeeds()
    {
        using var global = JsonDocument.Parse(
            await File.ReadAllBytesAsync(Path.Combine(RepositoryLayout.Root.FullName, "global.json")));

        // Not through GetProperty: a deleted entry is what this looks for, and its exception would not name the
        // setting.
        await Assert.That(Entry(global, "sdk", "rollForward")).IsEqualTo("latestMajor");
        await Assert.That(Entry(global, "sdk", "version")).IsNotEqualTo("<absent>");
        await Assert.That(Entry(global, "test", "runner")).IsEqualTo("Microsoft.Testing.Platform");
    }

    /// <summary>
    /// A session folder is the caller's choice and can pass <c>MAX_PATH</c>, where Chromium fails with an error
    /// nobody can place. And a UAC prompt is one that a background server cannot answer.
    /// </summary>
    [Test]
    public async Task EveryApplicationManifestIsLongPathAwareAndNeverAsksForElevation()
    {
        var manifests = new List<string>();

        foreach (var file in RepositoryLayout.ProjectFiles)
        {
            var project = await TestFiles.LoadXmlAsync(file.FullName);

            foreach (var attached in project.Descendants().Where(element => element.Name.LocalName is "ApplicationManifest"))
            {
                await Assert.That(attached.Value).IsEqualTo("app.manifest");

                manifests.Add(Path.Combine(file.DirectoryName!, attached.Value));
            }
        }

        // The one executable. With none this test would check nothing.
        await Assert.That(manifests.Count).IsEqualTo(1);

        foreach (var path in manifests)
        {
            var manifest = await TestFiles.LoadXmlAsync(path);

            await Assert.That(manifest.Descendants()
                .Where(element => element.Name.LocalName is "longPathAware")
                .Select(element => element.Value))
                .IsEquivalentTo(LongPathAware);

            await Assert.That(manifest.Descendants()
                .Where(element => element.Name.LocalName is "requestedExecutionLevel")
                .Select(element => element.Attribute("level")?.Value ?? "<no level attribute>"))
                .IsEquivalentTo(AsInvoker);
        }
    }

    /// <summary>
    /// Without the dependency the loader binds version 5 of <c>comctl32</c>, and nothing at compile time says so.
    /// </summary>
    [Test]
    public async Task TheOneExecutableDeclaresTheVersionSixCommonControls()
    {
        var manifest = await TestFiles.LoadXmlAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "app.manifest"));

        var identities = manifest.Descendants()
            .Where(element => element.Name.LocalName is "assemblyIdentity"
                && element.Attribute("name")?.Value is "Microsoft.Windows.Common-Controls")
            .ToList();

        await Assert.That(identities.Count).IsEqualTo(1);
        await Assert.That(identities[0].Attribute("version")?.Value).IsEqualTo("6.0.0.0");
        await Assert.That(identities[0].Attribute("publicKeyToken")?.Value).IsEqualTo("6595b64144ccf1df");
        await Assert.That(identities[0].Attribute("type")?.Value).IsEqualTo("win32");

        // The configuration app is a library, which cannot carry a manifest.
        await Assert.That(File.Exists(
            Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI.Page", "app.manifest"))).IsFalse();
    }

    /// <summary>One <c>global.json</c> entry, or a readable stand-in for an absent one.</summary>
    private static string Entry(JsonDocument document, string section, string name) =>
        document.RootElement.TryGetProperty(section, out var parent) && parent.TryGetProperty(name, out var value)
            ? value.GetString() ?? "<null>"
            : "<absent>";

    /// <summary>Every declaration of a property across every build file.</summary>
    private static async Task<List<(string File, string Value)>> DeclarationsAsync(string property)
    {
        var documents = await TestFiles.LoadXmlAsync(RepositoryLayout.BuildFiles);

        return
        [
            .. RepositoryLayout.BuildFiles
                .SelectMany(file => documents[file.FullName].Descendants()
                    .Where(element => string.Equals(element.Name.LocalName, property, StringComparison.Ordinal))
                    .Select(element => (File: Relative(file), element.Value))),
        ];
    }

    private static async Task<XDocument> CentralPackageManagementAsync() =>
        await TestFiles.LoadXmlAsync(Path.Combine(RepositoryLayout.Root.FullName, "Directory.Packages.props"));

    private static string Relative(FileInfo file) =>
        Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName);

    // Three or more numbers with dots between them. Two parts are left out on purpose: `net11.0-windows` is a
    // target framework, not a dependency version.
    [GeneratedRegex(@"\d+\.\d+\.\d+[\w.\-+]*")]
    private static partial Regex VersionLiteral();
}
