// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The licence texts and notices BrowserAI has to ship, checked against what ships.</summary>
/// <remarks>
/// <para>
/// A NuGet package's licence stays in the package cache of the machine that builds, and never reaches
/// the publish output. So a package can be compiled into <c>BrowserAI.exe</c> while its notice does not
/// ship.
/// </para>
/// <para>
/// Three things are checked, because each can be right while the next is wrong: the repository's
/// <c>THIRD-PARTY-NOTICES.txt</c>, the publish output, and the packed <c>.nupkg</c> that a user's
/// machine unpacks.
/// </para>
/// </remarks>
internal sealed class ThirdPartyNoticeTests
{
    /// <summary>
    /// Every notice that must be in the installed program, by its path beside <c>BrowserAI.exe</c>.
    /// </summary>
    /// <remarks>
    /// A typed list notices a file that is missing and never a package that is missing from the list. For that,
    /// <see cref="TheNoticesNameEveryPackageThatShipsAndEveryFamilyThatIsProvisioned"/> reads npm's lock file,
    /// and <see cref="EveryPackageInTheProductsLockFilesHasItsLicenceInTheNoticesOrIsABuildTool"/> NuGet's.
    /// </remarks>
    private static readonly (string Obligation, string Path)[] Obligations =
    [
        ("Node.js, whose LICENSE aggregates OpenSSL, ICU, V8, zlib and c-ares", @"payload\node\LICENSE"),
        ("@playwright/mcp, Apache-2.0", @"payload\mcp\node_modules\@playwright\mcp\LICENSE"),
        ("playwright-core, Apache-2.0", @"payload\mcp\node_modules\playwright-core\LICENSE"),
        ("playwright-core, the NOTICE section 4(d) propagates", @"payload\mcp\node_modules\playwright-core\NOTICE"),
        ("playwright-core, its own third-party notices", @"payload\mcp\node_modules\playwright-core\ThirdPartyNotices.txt"),
        ("playwright, Apache-2.0", @"payload\mcp\node_modules\playwright\LICENSE"),
        ("playwright, the NOTICE section 4(d) propagates", @"payload\mcp\node_modules\playwright\NOTICE"),
        ("playwright, its own third-party notices", @"payload\mcp\node_modules\playwright\ThirdPartyNotices.txt"),
        ("RegisterAI, whose licence is compiled into it and printed by its license verb", @"payload\registerai\RegisterAI.exe"),
        ("Velopack, ModelContextProtocol and Microsoft.Extensions.*, plus the trademark disclaimer", "THIRD-PARTY-NOTICES.txt"),
        ("the .NET runtime, MIT, compiled into BrowserAI.exe", @"notices\Microsoft.NETCore.App\LICENSE.txt"),
        ("the .NET runtime, what it holds of others", @"notices\Microsoft.NETCore.App\THIRD-PARTY-NOTICES.txt"),
        ("ASP.NET Core, MIT, compiled into BrowserAI.exe", @"notices\Microsoft.AspNetCore.App\LICENSE.txt"),
        ("ASP.NET Core, what it holds of others", @"notices\Microsoft.AspNetCore.App\THIRD-PARTY-NOTICES.txt"),
    ];

    /// <summary>
    /// The packages compiled into <c>BrowserAI.exe</c> whose licence text is in the notices file, and the
    /// sentences that must name the version the build resolved.
    /// </summary>
    /// <remarks>
    /// A new version can change the licence, the years or the holder. The stamp turns every version change
    /// red until somebody has fetched the text again from the new package's own commit.
    /// </remarks>
    private static readonly (string Package, string[] Needles)[] StampedPackages =
    [
        // Fetch the licence at the new commit before writing the new version. A version written without that
        // looks the same.
        ("Velopack", ["Velopack {0} - MIT", "the commit that Velopack {0} was built from"]),
        ("ModelContextProtocol", ["ModelContextProtocol {0} and", "the commit that ModelContextProtocol {0} was built from"]),
        ("ModelContextProtocol.Core", ["ModelContextProtocol.Core {0} - Apache-2.0"]),
    ];

    /// <summary>
    /// The packages in the product's lock files that only work in the build, each with what it does there.
    /// </summary>
    /// <remarks>
    /// A lock file does not say what a package is for, so this list does. A generator whose output is compiled
    /// into the program does not belong here, although it brings no assembly.
    /// </remarks>
    private static readonly (string Package, string Does)[] BuildTools =
    [
        ("Microsoft.CodeAnalysis.BannedApiAnalyzers", "an analyzer, which only the compiler loads"),
        ("Microsoft.DotNet.ILCompiler", "the settings of the NativeAOT compiler"),
        ("Microsoft.NET.ILLink.Tasks", "the trimmer and its analyzers"),
        ("MinVer", "reads the version from the git tag"),
        ("runtime.win-x64.Microsoft.DotNet.ILCompiler", "the NativeAOT compiler itself"),
    ];

    /// <summary>The beginning of the name of the libraries that share one heading in the notices.</summary>
    private const string MicrosoftExtensions = "Microsoft.Extensions.";

    private static string NoticesFile { get; } =
        Path.Combine(RepositoryLayout.Root.FullName, "THIRD-PARTY-NOTICES.txt");

    /// <summary>
    /// The notices file has Velopack's licence and the trademark disclaimer, for which no upstream file
    /// ships.
    /// </summary>
    [Test]
    public async Task TheNoticesFileCarriesVelopacksLicenceAndTheTrademarkDisclaimer()
    {
        var notices = await File.ReadAllTextAsync(NoticesFile);

        // MIT's own sentence, which has to travel with the program, and the copyright line with it.
        await Assert.That(notices).Contains("Permission is hereby granted");
        await Assert.That(notices).Contains("The above copyright notice and this permission notice shall be included in");
        await Assert.That(notices).Contains("Caelan Sayler");
        await Assert.That(notices).Contains("Velopack Ltd.");

        // Apache-2.0 section 6 grants no trademark rights, and the browser_* names put upstream's names in
        // BrowserAI's own tools. The pieces are short because the file is wrapped at a fixed width, and a
        // longer one would fail on a new line break.
        await Assert.That(notices).Contains("Playwright is a trademark of Microsoft Corporation");
        await Assert.That(notices).Contains("Chrome and Chromium are");
        await Assert.That(notices).Contains("trademarks of Google LLC");
        await Assert.That(notices).Contains("not affiliated");
        await Assert.That(notices).Contains("endorsed by, or sponsored by");
        await Assert.That(notices).Contains("Apache-2.0 section 6 grants no trademark rights");
    }

    [Test]
    public async Task EveryReproducedLicenceIsStampedWithTheVersionTheBuildResolved()
    {
        var notices = await File.ReadAllTextAsync(NoticesFile);

        foreach (var (package, needles) in StampedPackages)
        {
            var resolved = await ResolvedVersions.FromNuGetLocksAsync(package);
            await Assert.That(resolved).IsNotNull();

            foreach (var needle in needles)
            {
                await Assert.That(notices).Contains(string.Format(null, needle, resolved));
            }
        }
    }

    /// <summary>The notices file has the MCP SDK's licence file, whole.</summary>
    /// <remarks>
    /// Section 4(a) of Apache-2.0 requires a copy of the licence for every recipient. The SDK's file grants
    /// three licences, and each covers a part: Apache-2.0, MIT for contributions whose authors did not agree
    /// to the change, and CC-BY-4.0 for documentation. One piece of each is checked.
    /// </remarks>
    [Test]
    public async Task TheNoticesFileCarriesTheMcpSdksApacheLicenceWhole()
    {
        var notices = await File.ReadAllTextAsync(NoticesFile);

        // The title, the grant of section 4(a), and the last line. Upstream's copy stops at END OF TERMS AND
        // CONDITIONS and leaves out the appendix, so the appendix is not asked for.
        await Assert.That(notices).Contains("Apache License");
        await Assert.That(notices).Contains("Version 2.0, January 2004");
        await Assert.That(notices).Contains("You must give any other recipients of the Work or");
        await Assert.That(notices).Contains("END OF TERMS AND CONDITIONS");

        // The MIT part.
        await Assert.That(notices).Contains("who have not yet granted explicit permission to relicense remain licensed under the MIT License");

        // The CC-BY-4.0 part.
        await Assert.That(notices).Contains("Creative Commons Attribution 4.0 International (CC-BY-4.0)");

        await Assert.That(notices).Contains("Model Context Protocol a Series of LF Projects, LLC.");
    }

    /// <summary>
    /// Every package in the lock files of the product's projects is a library whose licence is in the notices,
    /// or a build tool.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A library has a row in <see cref="StampedPackages"/>, so that its heading in the notices names the
    /// version. The <c>Microsoft.Extensions</c> libraries share a heading, and
    /// <see cref="EveryMicrosoftExtensionsPackageLinkedIntoTheProductIsNamedInTheNotices"/> asks for each of
    /// them. A build tool has a row in <see cref="BuildTools"/>. A package with neither is red, so that
    /// whoever adds one says which of the two it is.
    /// </para>
    /// <para>
    /// A library that was put among the build tools is red too: restore records for each package which files the
    /// program gets from it, and from a build tool it gets none.
    /// </para>
    /// </remarks>
    [Test]
    public async Task EveryPackageInTheProductsLockFilesHasItsLicenceInTheNoticesOrIsABuildTool()
    {
        var locked = new SortedSet<string>(StringComparer.Ordinal);
        var filesOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var project in RepositoryLayout.ProjectFiles.Where(static file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).StartsWith(@"src\", StringComparison.OrdinalIgnoreCase)))
        {
            locked.UnionWith(await LockedPackagesAsync(project.DirectoryName!));

            foreach (var (package, file) in await FilesTheProgramGetsAsync(project.DirectoryName!))
            {
                filesOf[package] = file;
            }
        }

        var offences = Unplaced(locked);

        offences.AddRange(BuildTools
            .Where(tool => !locked.Contains(tool.Package))
            .Select(static tool => $"'{tool.Package}' stands in {nameof(BuildTools)} and no project of the product has it any more, so its row can go"));
        offences.AddRange(BuildTools
            .Where(tool => filesOf.ContainsKey(tool.Package))
            .Select(tool => $"'{tool.Package}' stands in {nameof(BuildTools)} as {tool.Does}, and the program gets '{filesOf[tool.Package]}' from it, so its licence has to ship"));

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();

        // Both readings found something: a library of each lock file, and a file that the program gets.
        await Assert.That(locked.Contains("ModelContextProtocol")).IsTrue();
        await Assert.That(locked.Contains("Microsoft.Extensions.Logging.Console")).IsTrue();
        await Assert.That(filesOf.ContainsKey("Velopack")).IsTrue();

        // The controls: a package that nothing here knows, and one of each kind that is known.
        await Assert.That(Unplaced(["Contoso.Widgets"]).Count).IsEqualTo(1);
        await Assert.That(Unplaced(["Velopack", "Microsoft.Extensions.Logging", "MinVer"])).IsEmpty();
    }

    /// <summary>The packages that are neither a library with its licence in the notices nor a build tool.</summary>
    private static List<string> Unplaced(IEnumerable<string> packages) =>
    [
        .. packages
            .Where(static package => !package.StartsWith(MicrosoftExtensions, StringComparison.Ordinal)
                && !StampedPackages.Any(library => library.Package == package)
                && !BuildTools.Any(tool => tool.Package == package))
            .Select(static package =>
                $"'{package}' is in a lock file of the product and nothing here says that its licence ships."
                + $" When anything of it ends up in the program, put its licence into THIRD-PARTY-NOTICES.txt and a row into {nameof(StampedPackages)}."
                + $" When it only works in the build, put a row into {nameof(BuildTools)}"),
    ];

    /// <summary>
    /// Every <c>Microsoft.Extensions.*</c> package linked into the product is named in the notices, and the
    /// MIT copyright lines are there.
    /// </summary>
    /// <remarks>
    /// Read from <c>src/BrowserAI/packages.lock.json</c>, because these packages come in through other ones
    /// and the set changes when anything above them does. Most of the libraries come from the ASP.NET Core
    /// shared framework, which the project files name.
    /// </remarks>
    [Test]
    public async Task EveryMicrosoftExtensionsPackageLinkedIntoTheProductIsNamedInTheNotices()
    {
        var notices = await File.ReadAllTextAsync(NoticesFile);
        var packages = await ProductPackagesStartingWithAsync(MicrosoftExtensions);

        // The reading finds something: an empty set would make the loop below pass.
        await Assert.That(await ProductPackagesStartingWithAsync("ModelContextProtocol")).IsNotEmpty();
        await Assert.That(packages).IsNotEmpty();

        var unnamed = packages.Where(package => !notices.Contains(package, StringComparison.Ordinal)).ToList();
        await Assert.That(string.Join(Environment.NewLine, unnamed)).IsEmpty();

        // The number the text states.
        await Assert.That(notices).Contains($"{packages.Count} Microsoft.Extensions package");

        // Every shared framework a product project references is named too, because most of the
        // Microsoft.Extensions code comes from there.
        var frameworks = await ProductFrameworkReferencesAsync();

        await Assert.That(frameworks).Contains("Microsoft.AspNetCore.App");

        var unnamedFrameworks = frameworks.Where(framework => !notices.Contains(framework, StringComparison.Ordinal)).ToList();
        await Assert.That(string.Join(Environment.NewLine, unnamedFrameworks)).IsEmpty();

        // The copyright lines. The source repositories have the same MIT text under different holders.
        await Assert.That(notices).Contains("Copyright (c) .NET Foundation and Contributors");
        await Assert.That(notices).Contains("Copyright (c) .NET Foundation. All rights reserved.");
        await Assert.That(notices).Contains("Copyright (c) Microsoft Corporation. All rights reserved.");
    }

    /// <summary>
    /// A publish takes the licence of each framework that is compiled into the program, and its list of what
    /// others made, from the package whose assemblies it compiles.
    /// </summary>
    /// <remarks>
    /// MSBuild is asked which files a publish would copy and which assemblies it would compile, and compiles nothing.
    /// It is told for which PC, as a publish is, because without that the .NET SDK takes no package of the runtime.
    /// The SDK chooses the packages, and no lock file of this repository names them, so the texts cannot be compared
    /// with a version here.
    /// </remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task APublishTakesTheNoticesOfEachFrameworkFromThePackageItCompiles()
    {
        var asked = await ChildRunner.RunAsync(
            "dotnet",
            [
                "msbuild",
                Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "BrowserAI.csproj"),
                "-nologo",
                "-p:Configuration=Release",
                "-p:RuntimeIdentifier=win-x64",
                "-p:SelfContained=true",
                "-t:ResolveFrameworkReferences;SetupProperties;ResolveRuntimePackAssets;AddNoticesToPublish",
                "-getItem:DefaultFrameworkAssemblies",
                "-getItem:RuntimePackAsset",
                "-getItem:ResolvedFileToPublish",
            ],
            RepositoryLayout.Root.FullName,
            TestDefaults.ProcessHang);

        await Assert.That(asked.ExitCode).IsEqualTo(0).Because(asked.StandardOutput + asked.StandardError);

        using var said = JsonDocument.Parse(asked.StandardOutput);
        var items = said.RootElement.GetProperty("Items");

        // The .NET SDK names the assemblies of every framework, and those of the runtime once more for a program that is
        // not compiled ahead of time. A publish puts the compiler's own in their place, by name.
        var ofTheCompiler = items.GetProperty("DefaultFrameworkAssemblies").EnumerateArray().Select(static item => item.GetProperty("FullPath").GetString()!).ToList();
        var replaced = ofTheCompiler.Select(static file => Path.GetFileName(file)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> compiled =
        [
            .. ofTheCompiler,
            .. items.GetProperty("RuntimePackAsset").EnumerateArray()
                .Where(static item => item.GetProperty("AssetType").GetString() is "runtime")
                .Select(static item => item.GetProperty("FullPath").GetString()!)
                .Where(file => !replaced.Contains(Path.GetFileName(file))),
        ];

        var copied = items.GetProperty("ResolvedFileToPublish").EnumerateArray()
            .ToDictionary(static item => item.GetProperty("RelativePath").GetString()!, static item => item.GetProperty("FullPath").GetString()!, StringComparer.OrdinalIgnoreCase);

        string[] frameworks = ["Microsoft.NETCore.App", .. await ProductFrameworkReferencesAsync()];

        foreach (var framework in frameworks)
        {
            var licence = copied.GetValueOrDefault($@"notices\{framework}\LICENSE.txt");
            var others = copied.GetValueOrDefault($@"notices\{framework}\THIRD-PARTY-NOTICES.txt");

            await Assert.That(licence).IsNotNull().Because($"{framework} is compiled in, and a publish copies {string.Join(", ", copied.Keys)}");
            await Assert.That(others).IsNotNull().Because($"{framework} is compiled in, and a publish copies {string.Join(", ", copied.Keys)}");

            var package = Path.GetDirectoryName(licence!)! + Path.DirectorySeparatorChar;

            await Assert.That(others!).StartsWith(package, StringComparison.OrdinalIgnoreCase);
            await Assert.That(compiled.Count(file => file.StartsWith(package, StringComparison.OrdinalIgnoreCase))).IsGreaterThan(0)
                .Because($"nothing that is compiled comes from {package}, but from {string.Join(", ", compiled.Select(static file => Path.GetDirectoryName(file)).Distinct())}");

            // They are what they are called.
            await Assert.That(await File.ReadAllTextAsync(licence!)).Contains("The MIT License (MIT)");
            await Assert.That(await File.ReadAllTextAsync(others!)).Contains("License notice for ");
        }

        // Every assembly that is compiled in belongs to a package whose notices ship.
        var packages = copied.Where(static file => file.Key.StartsWith(@"notices\", StringComparison.OrdinalIgnoreCase)).Select(static file => Path.GetDirectoryName(file.Value)! + Path.DirectorySeparatorChar).ToList();

        await Assert.That(string.Join(Environment.NewLine, compiled.Where(file => !packages.Any(package => file.StartsWith(package, StringComparison.OrdinalIgnoreCase))))).IsEmpty();
    }

    /// <summary>
    /// The notices name every package the payload ships and every browser family the product provisions.
    /// </summary>
    /// <remarks>
    /// The packages come from the committed lock file and the families from
    /// <c>ProvisionedBrowsers.Families</c>, so a new one turns this red. The part about paths needs an
    /// assembled payload. Without one the rest is still checked.
    /// </remarks>
    [Test]
    public async Task TheNoticesNameEveryPackageThatShipsAndEveryFamilyThatIsProvisioned()
    {
        var notices = await File.ReadAllTextAsync(NoticesFile);
        var packages = await PayloadLockPackagesAsync();
        var offences = new List<string>();

        // White space is flattened, because the file is wrapped and a new line break may fall inside a
        // phrase.
        var flattened = Regex.Replace(notices, @"\s+", " ");

        // The lock did parse to something.
        await Assert.That(packages.Count).IsGreaterThan(2);

        // Whoever reads the file finds every other one from it.
        offences.AddRange(Obligations
            .Where(static obligation => obligation.Path is not "THIRD-PARTY-NOTICES.txt")
            .Where(obligation => !notices.Contains(obligation.Path, StringComparison.Ordinal))
            .Select(static obligation => $"'{obligation.Path}' ships ({obligation.Obligation}) and THIRD-PARTY-NOTICES.txt does not say where it is"));

        // As a whole word: `playwright` is a part of both `@playwright/mcp` and `playwright-core`.
        offences.AddRange(packages
            .Where(package => !NamedInItsOwnRight(notices, package))
            .Select(package => $"the payload ships '{package}' and THIRD-PARTY-NOTICES.txt does not name it"));

        // The number the text states.
        if (!flattened.Contains($"{packages.Count} Playwright packages", StringComparison.Ordinal))
        {
            offences.Add($"the payload ships {packages.Count} Playwright packages and the notices do not say so");
        }

        // Every version the file states about a payload package is the one the lock resolved. A number that
        // nothing checks goes stale.
        foreach (var package in StampedPayloadPackages)
        {
            var resolved = await ResolvedVersions.FromPayloadLockAsync(package);

            await Assert.That(resolved).IsNotNull();

            if (!flattened.Contains($"{package} {resolved}", StringComparison.Ordinal))
            {
                offences.Add($"the payload resolved {package} {resolved} and the notices do not say so");
            }
        }

        // Every family needs an entry of its own that says what is downloaded and where its terms are. The
        // name alone also stands in other sentences.
        var provisioned = ProvisionedBrowsers.Families
            .Where(family => !EntryFor(notices, family))
            .Select(family => $"'{family}' is a provisioned family and THIRD-PARTY-NOTICES.txt has no entry for it under '{ProvisionedHeading}'");

        offences.AddRange(provisioned);

        if (!await SuiteEnvironment.HasRepositoryPayloadAsync())
        {
            await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();
            return;
        }

        // The whole folder ships, so a package that is in it and not in the lock would ship unasked.
        var modules = Path.Combine(RepositoryPayload.Layout.Root, "mcp", "node_modules");
        var installed = InstalledPackages(modules, string.Empty).ToList();

        await Assert.That(installed).Contains("@playwright/mcp");

        offences.AddRange(installed
            .Except(packages, StringComparer.Ordinal)
            .Select(package => $"'{package}' is in the payload and upstream/payload/package-lock.json does not name it"));

        // Every package brings a licence file, and every licence file has its path in the notices.
        foreach (var package in packages)
        {
            var files = Directory.EnumerateFiles(Path.Combine(modules, package.Replace('/', Path.DirectorySeparatorChar)))
                .Select(static file => Path.GetFileName(file))
                .Where(static file => Regex.IsMatch(file, "^(LICEN[CS]E|COPYING|NOTICE|ThirdPartyNotices)", RegexOptions.IgnoreCase))
                .ToList();

            if (files.Count is 0)
            {
                offences.Add($"'{package}' is in the payload without a licence file of its own, so its licence has to be in THIRD-PARTY-NOTICES.txt");
            }

            foreach (var file in files)
            {
                var shipped = $@"payload\mcp\node_modules\{package.Replace('/', '\\')}\{file}";

                if (!notices.Contains(shipped, StringComparison.Ordinal))
                {
                    offences.Add($"'{shipped}' is in the payload and the notices do not point at it");
                }
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();
    }

    /// <summary>
    /// The third-party tables of <c>internals/third-party.md</c> name every package the payload ships and
    /// every family the product provisions, and every browser revision in them is the one in the committed
    /// <c>browsers.json</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// All three sources are committed, so this runs whole on a clean clone. The build regenerates
    /// <c>upstream/snapshots/browsers.json</c> from the resolved payload and compares it, so the snapshot
    /// cannot drift from the payload.
    /// </para>
    /// <para>
    /// Every provisioned family must state a revision, which goes red when the pattern stops matching. A
    /// shared component is checked only when it states one.
    /// </para>
    /// </remarks>
    [Test]
    public async Task TheThirdPartyPageNamesEveryPackageThatShipsAndEveryFamilyThatIsProvisioned()
    {
        var section = await ThirdPartySectionAsync();
        var rows = DownloadsTableRows(section);
        var packages = await PayloadLockPackagesAsync();
        var offences = new List<string>();

        // An empty set would make every loop below pass.
        await Assert.That(packages.Count).IsGreaterThan(2);
        await Assert.That(rows.Count).IsGreaterThan(2);

        // As a whole word, because `playwright` is a part of the two other package names.
        offences.AddRange(packages
            .Where(package => !NamedInItsOwnRight(section, package))
            .Select(package => $"the payload ships '{package}' and the third-party components section of {ThirdPartyPage} does not name it"));

        // A row of its own, because the names also stand in the text around the table.
        offences.AddRange(ProvisionedBrowsers.Families
            .Where(family => !rows.Any(row => NamedInItsOwnRight(FirstCell(row), family)))
            .Select(family => $"'{family}' is a provisioned family and the '{DownloadsHeading}' table of {ThirdPartyPage} has no row of its own naming it"));

        foreach (var component in (string[])[.. ProvisionedBrowsers.Families, .. ProvisionedBrowsers.SharedComponents])
        {
            var expected = BrowserAiPaths.RevisionOf(component);
            var stated = RevisionsStatedFor(rows, component);

            offences.AddRange(stated
                .Where(revision => !string.Equals(revision, expected, StringComparison.Ordinal))
                .Select(revision => $"the '{DownloadsHeading}' table of {ThirdPartyPage} says '{component} {revision}' and the committed browsers.json snapshot says {expected}"));

            if (stated.Count is 0 && ProvisionedBrowsers.Families.Contains(component))
            {
                offences.Add(
                    $"the '{DownloadsHeading}' table of {ThirdPartyPage} states no revision beside the provisioned family '{component}', so nothing here can tell whether that row moved with the payload");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, offences)).IsEmpty();
    }

    /// <summary>The heading above the entries for the provisioned browsers.</summary>
    private const string ProvisionedHeading = "Browsers provisioned on first run";

    /// <summary>The page with the third-party tables, from the root of the repository.</summary>
    private const string ThirdPartyPage = "internals/third-party.md";

    private const string ThirdPartyHeading = "## Third-party components";

    /// <summary>The beginning of the sentence above the downloads table.</summary>
    private const string DownloadsHeading = "What the user's machine downloads";

    /// <summary>The third-party components section of <see cref="ThirdPartyPage"/>, up to the next heading.</summary>
    /// <remarks>
    /// Only this section, because the numbers elsewhere on the page are about something else. When the
    /// heading is gone this throws.
    /// </remarks>
    private static async Task<string> ThirdPartySectionAsync()
    {
        var page = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, ThirdPartyPage.Replace('/', Path.DirectorySeparatorChar)));
        var at = page.IndexOf(ThirdPartyHeading, StringComparison.Ordinal);

        if (at < 0)
        {
            throw new InvalidOperationException(
                $"{ThirdPartyPage} carries no '{ThirdPartyHeading}' heading, which is this check's anchor: the section was renamed or moved and nothing here can say what its tables claim. Re-anchor this test on the new heading rather than deleting it.");
        }

        var body = page[(at + ThirdPartyHeading.Length)..];
        var next = Regex.Match(body, "(?m)^#{1,2} ");

        return next.Success ? body[..next.Index] : body;
    }

    /// <summary>The rows of the table under <see cref="DownloadsHeading"/>.</summary>
    /// <remarks>
    /// Only the table lines right under the sentence: the section has another table, whose rows are about what
    /// BrowserAI does ship.
    /// </remarks>
    private static IReadOnlyList<string> DownloadsTableRows(string section)
    {
        var at = section.IndexOf(DownloadsHeading, StringComparison.Ordinal);

        if (at < 0)
        {
            throw new InvalidOperationException(
                $"the third-party section of {ThirdPartyPage} carries no '{DownloadsHeading}' sentence, which is the anchor its table is found by. Re-anchor this test on the new wording rather than deleting it.");
        }

        return
        [
            .. section[at..]
                .Split('\n')
                .SkipWhile(line => !line.StartsWith('|', StringComparison.Ordinal))
                .TakeWhile(line => line.StartsWith('|', StringComparison.Ordinal))
                .Where(line => !Regex.IsMatch(line, @"^\|[\s|:-]*$")),
        ];
    }

    /// <summary>A row's first cell, which names the component, or the row when it has none.</summary>
    private static string FirstCell(string row) =>
        row.Split('|', StringSplitOptions.RemoveEmptyEntries) is [var first, ..] ? first : row;

    /// <summary>Every revision the downloads table states beside a component's name.</summary>
    /// <remarks>
    /// Only a number right after the name counts. Other numbers in a cell are sizes, line counts or years.
    /// </remarks>
    private static IReadOnlyList<string> RevisionsStatedFor(IEnumerable<string> rows, string component) =>
    [
        .. rows
            .SelectMany(row => Regex.Matches(
                row,
                $@"(?<![\w@./\\-]){Regex.Escape(component)}(?![\w./\\-])[^\w\n]{{0,6}}(\d{{3,5}})"))
            .Select(match => match.Groups[1].Value),
    ];

    /// <summary>The payload packages whose resolved version the notices state.</summary>
    private static readonly string[] StampedPayloadPackages = ["playwright", "playwright-core"];

    /// <summary>Whether the notices name a package itself, and not only as a part of a longer name.</summary>
    private static bool NamedInItsOwnRight(string notices, string package) =>
        Regex.IsMatch(
            notices,
            $@"(?<![\w@./\\-]){Regex.Escape(package)}(?![\w./\\-])");

    /// <summary>Whether the block about provisioned browsers has an entry for a family.</summary>
    /// <remarks>
    /// Only that block, because every family is also named in other sentences of the file.
    /// </remarks>
    private static bool EntryFor(string notices, string family)
    {
        var at = notices.IndexOf(ProvisionedHeading, StringComparison.Ordinal);

        if (at < 0)
        {
            return false;
        }

        var block = notices[at..];
        var end = block.IndexOf("\nTrademarks", StringComparison.Ordinal);

        return Regex.IsMatch(
            end < 0 ? block : block[..end],
            $@"(?m)^\s\s{Regex.Escape(family)}\s");
    }

    /// <summary>Every npm package the payload ships.</summary>
    /// <remarks>
    /// From the committed lock file and not from the assembled payload, which a clean clone does not have.
    /// </remarks>
    private static async Task<IReadOnlyList<string>> PayloadLockPackagesAsync()
    {
        var path = Path.Combine(RepositoryLayout.Root.FullName, "upstream", "payload", "package-lock.json");

        using var lockFile = JsonDocument.Parse(await File.ReadAllTextAsync(path));

        return
        [
            .. lockFile.RootElement.GetProperty("packages").EnumerateObject()
                .Select(entry => entry.Name)
                .Where(name => name.StartsWith("node_modules/", StringComparison.Ordinal))
                .Select(name => name["node_modules/".Length..])
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// Every package in a folder that npm laid out, named as its lock file names it: with the scope, and with the
    /// package around it for one that is inside another.
    /// </summary>
    private static IEnumerable<string> InstalledPackages(string modules, string prefix)
    {
        foreach (var folder in Directory.EnumerateDirectories(modules))
        {
            var name = Path.GetFileName(folder);

            // npm's own folder of command files.
            if (name is ".bin")
            {
                continue;
            }

            if (name.StartsWith('@', StringComparison.Ordinal))
            {
                foreach (var scoped in InstalledPackages(folder, $"{prefix}{name}/"))
                {
                    yield return scoped;
                }

                continue;
            }

            yield return prefix + name;

            var inside = Path.Combine(folder, "node_modules");

            if (Directory.Exists(inside))
            {
                foreach (var nested in InstalledPackages(inside, $"{prefix}{name}/node_modules/"))
                {
                    yield return nested;
                }
            }
        }
    }

    /// <summary>Every package in the lock file of a project. Its other entries are projects of this repository.</summary>
    private static async Task<IReadOnlyList<string>> LockedPackagesAsync(string project)
    {
        using var lockFile = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(project, "packages.lock.json")));

        return
        [
            .. lockFile.RootElement.GetProperty("dependencies").EnumerateObject()
                .SelectMany(static framework => framework.Value.EnumerateObject())
                .Where(static dependency => dependency.Value.GetProperty("type").GetString() is not "Project")
                .Select(static dependency => dependency.Name)
                .Distinct(StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// The packages from which a project's program gets a file, each with one such file, as the last restore
    /// recorded it. The build of this suite has restored every project of the product.
    /// </summary>
    private static async Task<IReadOnlyList<(string Package, string File)>> FilesTheProgramGetsAsync(string project)
    {
        using var restored = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(project, "obj", "project.assets.json")));
        var found = new List<(string Package, string File)>();

        foreach (var package in restored.RootElement.GetProperty("targets").EnumerateObject().SelectMany(static target => target.Value.EnumerateObject()))
        {
            foreach (var kind in (string[])["compile", "runtime", "native", "resource", "runtimeTargets", "contentFiles"])
            {
                // A file named _._ says that the package has nothing for this framework.
                if (package.Value.TryGetProperty(kind, out var files)
                    && files.EnumerateObject().Select(static file => file.Name).FirstOrDefault(static file => !file.EndsWith("_._", StringComparison.Ordinal)) is { } first)
                {
                    // The name is followed by a slash and the version.
                    found.Add((package.Name.Split('/')[0], first));
                }
            }
        }

        return found;
    }

    /// <summary>Every shared framework the product's three projects reference.</summary>
    private static async Task<IReadOnlyList<string>> ProductFrameworkReferencesAsync()
    {
        string[] projects =
        [
            Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "BrowserAI.csproj"),
            Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI.Page", "BrowserAI.Page.csproj"),
            Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI.Core", "BrowserAI.Core.csproj"),
        ];

        var documents = new List<System.Xml.Linq.XDocument>();

        foreach (var project in projects)
        {
            documents.Add(await TestFiles.LoadXmlAsync(project));
        }

        return
        [
            .. documents
                .SelectMany(document => document.Descendants("FrameworkReference"))
                .Select(reference => (string?)reference.Attribute("Include"))
                .OfType<string>()
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// Every package in the product's own lock file whose name starts with the prefix. The suite's own
    /// packages ship to nobody.
    /// </summary>
    private static async Task<IReadOnlyList<string>> ProductPackagesStartingWithAsync(string prefix)
    {
        var path = Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "packages.lock.json");

        using var lockFile = JsonDocument.Parse(await File.ReadAllTextAsync(path));

        return
        [
            .. lockFile.RootElement.GetProperty("dependencies").EnumerateObject()
                .SelectMany(framework => framework.Value.EnumerateObject())
                .Select(dependency => dependency.Name)
                .Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>Every notice is in the publish output, which is what <c>vpk pack</c> is handed.</summary>
    [Test]
    [Property("Ring", "Program")]
    public async Task EveryNoticeIsInThePublishOutput()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        RefuseAnArtifactOlderThanTheNotices(PublishedSlice.Executable, PublishedSlice.PublishCommand);

        var missing = Obligations
            .Where(obligation => !File.Exists(Path.Combine(PublishedSlice.Directory, obligation.Path)))
            .Select(obligation => $"{obligation.Path} ({obligation.Obligation})")
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();

        // The shipped copy is the repository's, byte for byte.
        var shipped = await File.ReadAllBytesAsync(Path.Combine(PublishedSlice.Directory, "THIRD-PARTY-NOTICES.txt"));
        var source = await File.ReadAllBytesAsync(NoticesFile);

        await Assert.That(shipped.SequenceEqual(source)).IsTrue();
    }

    /// <summary>Every notice is inside the packed <c>.nupkg</c>, which a user's machine unpacks.</summary>
    /// <remarks><c>vpk</c> puts the publish output under <c>lib/app/</c>.</remarks>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task EveryNoticeIsInsideThePackedRelease()
    {
        var package = await SuiteEnvironment.RequirePackagedReleaseAsync();
        RefuseAnArtifactOlderThanTheNotices(package, "pwsh -File build/release/New-Release.ps1");

        using var archive = await ZipFile.OpenReadAsync(package);

        var entries = archive.Entries
            .Select(entry => entry.FullName.Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // First the prefix, so that a new layout of vpk's shows as what it is.
        await Assert.That(entries).Contains("lib/app/BrowserAI.exe");

        var missing = Obligations
            .Where(obligation => !entries.Contains("lib/app/" + obligation.Path.Replace('\\', '/')))
            .Select(obligation => $"lib/app/{obligation.Path.Replace('\\', '/')} ({obligation.Obligation})")
            .ToList();

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();

        // The notices file inside the package.
        var notices = archive.GetEntry("lib/app/THIRD-PARTY-NOTICES.txt");
        await Assert.That(notices).IsNotNull();

        using var reader = new StreamReader(await notices!.OpenAsync());
        var text = await reader.ReadToEndAsync();

        await Assert.That(text).Contains("Permission is hereby granted");
        await Assert.That(text).Contains("Playwright is a trademark of Microsoft Corporation");

        // The MCP SDK's licence and the Microsoft.Extensions part.
        await Assert.That(text).Contains("Version 2.0, January 2004");
        await Assert.That(text).Contains("Microsoft.Extensions package");
    }

    /// <summary>Refuses an artifact that is older than the notices file.</summary>
    /// <remarks>
    /// Without this, an edit of the notices without a new build would fail as a notice that is missing from
    /// the package.
    /// </remarks>
    private static void RefuseAnArtifactOlderThanTheNotices(string artifact, string remedy)
    {
        var built = File.GetLastWriteTimeUtc(artifact);
        var notices = File.GetLastWriteTimeUtc(NoticesFile);

        if (notices > built)
        {
            throw new InvalidOperationException(
                $"'{artifact}' is older than '{NoticesFile}', so what it carries is a previous version of the notices and this test would report a defect in the tree that is really a stale build. Run: {remedy}");
        }
    }
}
