// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Hosting;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The version is derived from the git tag, is typed nowhere, and is read from the one attribute that carries
/// it.
/// </summary>
/// <remarks>
/// The suite cannot run a build of itself, so it does not test the version of an untagged tree. It holds that
/// the mechanism is still wired up.
/// </remarks>
internal sealed partial class BuildVersionTests
{
    [Test]
    public async Task TheVersionIsDerivedAndCarriesNoBuildMetadata()
    {
        // The shape `vpk` accepts and MinVer produces from a `v` tag. A `+` is the commit id the SDK can append,
        // and an update path that compares the served version with the reported one never matches such a build,
        // so it updates again and again.
        await Assert.That(BuildVersion.Current).Matches(DerivedVersion());

        // Not the fallback of a binary that could not read its own attribute.
        await Assert.That(BuildVersion.Current).IsNotEqualTo(BuildVersion.Unknown);
    }

    [Test]
    public async Task TheAssemblyVersionIsMajorOnlyWhichIsWhyNothingReadsIt()
    {
        // MinVer sets AssemblyVersion to {Major}.0.0.0 by design, so the number a caller would naturally reach
        // for is not the version.
        var assemblyVersion = typeof(BuildVersion).Assembly.GetName().Version;

        await Assert.That(assemblyVersion).IsNotNull();

        var major = BuildVersion.Current.Split('.', 2)[0];
        await Assert.That(assemblyVersion!.ToString()).IsEqualTo($"{major}.0.0.0");
    }

    [Test]
    public async Task NothingInTheProductReadsTheAssemblyVersion()
    {
        // What the test above means for the product. Whole-line comments are stripped first, so that a file may
        // explain why the property is forbidden.
        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            if (AssemblyVersionRead().IsMatch(code))
            {
                offenders.Add(Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName));
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offenders)).IsEmpty();
    }

    [Test]
    public async Task ThePreReleaseSuffixIsWhatSaysABuildIsNotARelease()
    {
        // A build that is not a release never updates itself from a URL. The suffix says which one is, so no
        // other mark is needed.
        await Assert.That(BuildVersion.HasPreReleaseSuffix("0.1.0")).IsFalse();
        await Assert.That(BuildVersion.HasPreReleaseSuffix("0.1.1-alpha.0.5")).IsTrue();
        await Assert.That(BuildVersion.HasPreReleaseSuffix(BuildVersion.Unknown)).IsTrue();
    }

    [Test]
    public async Task EverySessionRecordsTheVersionTheBuildWasDerivedAs()
    {
        // The build stamp is the first thing a support question reads.
        using var scratch = await ScratchDirectory.CreateAsync("version-stamp");
        var path = SessionPath.For(Path.Combine(scratch.Path, "stamped"));
        SessionFolders.Create(path);

        var acquired = await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = "chromium", Purpose = "record the build stamp" },
            NullLogger.Instance);

        try
        {
            await Assert.That(acquired.Taken).IsTrue();

            var record = await SessionLock.ReadRecordAsync(path);

            await Assert.That(record).IsNotNull();
            await Assert.That(record!.BrowserAiVersion).IsEqualTo(BuildVersion.Current);
        }
        finally
        {
            await acquired.Acquired.DisposeIfTakenAsync();
        }
    }

    [Test]
    public async Task TheBuildRefusesAVersionDerivedFromNoTag()
    {
        // The refusal is an MSBuild error that needs a tree with no tag to provoke, so this holds that it is still
        // in its file.
        var version = Path.Combine(RepositoryLayout.Root.FullName, "build", "Version.targets");
        var targets = await TestFiles.LoadXmlAsync(version);

        var target = targets.Descendants()
            .FirstOrDefault(element => element.Name.LocalName is "Target"
                && element.Attribute("Name")?.Value is "RefuseAVersionDerivedFromNoTag");

        await Assert.That(target).IsNotNull();
        await Assert.That(target!.Attribute("AfterTargets")?.Value).IsEqualTo("MinVer");

        var refusals = target.Descendants()
            .Where(element => element.Name.LocalName is "Error")
            .ToList();

        // Two: a version of 0.0.0-something, and no version from MinVer at all. An empty property would pass a
        // StartsWith check.
        await Assert.That(refusals.Count).IsEqualTo(2);
        await Assert.That(refusals.Exists(error => error.Attribute("Condition")?.Value.Contains("0.0.0", StringComparison.Ordinal) is true)).IsTrue();
        await Assert.That(refusals.Exists(error => error.Attribute("Condition")?.Value.Contains("'$(MinVerVersion)' == ''", StringComparison.Ordinal) is true)).IsTrue();

        // The remedy is in the message, because nobody who reads 0.0.0 can guess `fetch-depth`.
        var messages = string.Join(" ", refusals.Select(error => error.Attribute("Text")?.Value));
        await Assert.That(messages).Contains("fetch-depth");

        // Every project that takes its version from MinVer takes the file in, whatever its configuration.
        var versioned = 0;

        foreach (var file in RepositoryLayout.ProjectFiles)
        {
            var project = await TestFiles.LoadXmlAsync(file.FullName);

            if (!project.Descendants().Any(element => element.Name.LocalName is "PackageReference" && element.Attribute("Include")?.Value is "MinVer"))
            {
                continue;
            }

            versioned++;

            var imports = project.Descendants()
                .Where(element => element.Name.LocalName is "Import" && element.Attribute("Condition") is null && element.Parent?.Attribute("Condition") is null)
                .Select(element => Path.GetFullPath(Path.Combine(file.DirectoryName!, element.Attribute("Project")?.Value ?? string.Empty)));

            await Assert.That(imports).Contains(version).Because($"{file.Name} would be built with a version that says nothing");
        }

        await Assert.That(versioned).IsEqualTo(3);
    }

    [Test]
    public async Task TheSdkIsForbiddenFromDecoratingTheVersion()
    {
        // Repository-wide and not on the product project: every project that is linked into the AOT binary has to
        // have it. With it on, SDK 10.0.302 produces `0.1.0+<40-character sha>`.
        var props = await TestFiles.LoadXmlAsync(Path.Combine(RepositoryLayout.Root.FullName, "Directory.Build.props"));

        var setting = props.Descendants()
            .Where(element => element.Name.LocalName is "IncludeSourceRevisionInInformationalVersion")
            .Select(element => element.Value)
            .ToList();

        await Assert.That(setting).IsEquivalentTo(["false"]);
    }

    [Test]
    public async Task TheVersionMechanismIsOnTheProductProjectAndNowhereElse()
    {
        var references = new Dictionary<string, string?>(StringComparer.Ordinal);
        var prefixes = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in RepositoryLayout.ProjectFiles)
        {
            var name = Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/');
            var project = await TestFiles.LoadXmlAsync(file.FullName);

            foreach (var reference in project.Descendants()
                .Where(element => element.Name.LocalName is "PackageReference" && element.Attribute("Include")?.Value is "MinVer"))
            {
                references[name] = reference.Attribute("PrivateAssets")?.Value;
            }

            foreach (var prefix in project.Descendants().Where(element => element.Name.LocalName is "MinVerTagPrefix"))
            {
                prefixes[name] = prefix.Value;
            }
        }

        // All three read the same tag through the same prefix, so they cannot disagree. A shipped library without
        // MinVer would be stamped 1.0.0 by the SDK's default, and BuildVersion reads the library's version. The
        // test project derives none, because nothing ever sees its version.
        var shipped = new[]
        {
            "src/BrowserAI.App/BrowserAI.App.csproj",
            "src/BrowserAI.Core/BrowserAI.Core.csproj",
            "src/BrowserAI/BrowserAI.csproj",
        };

        await Assert.That(references.Keys.Order(StringComparer.Ordinal)).IsEquivalentTo(shipped);

        // Build-time only, or it would be a runtime dependency of the AOT binary.
        foreach (var project in shipped)
        {
            await Assert.That(references[project]).IsEqualTo("all");
        }

        // The prefix is what makes the three agree.
        await Assert.That(prefixes.Keys.Order(StringComparer.Ordinal)).IsEquivalentTo(shipped);
        await Assert.That(prefixes.Values.Distinct(StringComparer.Ordinal)).IsEquivalentTo(["v"]);
    }

    [Test]
    [Property("Ring", "Program")]
    public async Task ThePublishedBinaryReportsADerivedVersionOverTheWire()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();
        var reported = (string?)run.InitializeResult["serverInfo"]?["version"];

        // Under NativeAOT the version is read by reflection, and an attribute that was trimmed away would show as
        // the fallback and not as a failure.
        await Assert.That(reported).IsNotNull();
        await Assert.That(reported!).Matches(DerivedVersion());
        await Assert.That(reported).IsNotEqualTo(BuildVersion.Unknown);

        // The shape, and not equality with this assembly's version: a commit that changes no source leaves the
        // publish fresh and one commit behind.
    }

    /// <summary>Three parts, an optional pre-release suffix, and no build metadata.</summary>
    [GeneratedRegex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z][0-9A-Za-z.\-]*)?$")]
    private static partial Regex DerivedVersion();

    /// <summary>Reading the version off the assembly name, in either spelling.</summary>
    [GeneratedRegex(@"GetName\(\)\s*[.?]\s*Version|AssemblyVersionAttribute")]
    private static partial Regex AssemblyVersionRead();
}
