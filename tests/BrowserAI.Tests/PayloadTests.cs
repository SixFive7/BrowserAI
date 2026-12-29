// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using System.Text.RegularExpressions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The payload follows upstream, and the assembled tree is what its records say.
/// </summary>
/// <remarks>
/// <c>Directory.Packages.props</c> is guarded by <see cref="BuildConfigurationTests"/>; this guards
/// the other place a version is declared, <c>build/payload/</c>. Tests that read the assembled tree
/// under <c>payload/</c> ask <see cref="SuiteEnvironment"/> for it first, because a scan of a
/// tree that is not there passes.
/// </remarks>
internal sealed partial class PayloadTests
{
    private static readonly string[] ExpectedDependencies = ["@playwright/mcp"];

    /// <summary>The sentence in <c>internals/DECISIONS.md</c> that introduces the chain as it ships today.</summary>
    private const string WorkedExampleAnchor = "What the payload ships today, read from";

    /// <summary>A Markdown code fence.</summary>
    private const string Fence = "```";

    /// <summary>The extensions of native binaries on any platform, because the tree has to be portable everywhere.</summary>
    private static readonly HashSet<string> NativeExtensions =
        new([".node", ".dll", ".exe", ".so", ".dylib", ".a", ".lib", ".pdb"], StringComparer.OrdinalIgnoreCase);

    private static readonly string[] TheOnePortableBinary =
        ["node_modules/playwright-core/lib/webp_codec.wasm"];

    [Test]
    public async Task ThePayloadDeclaresOneDependencyAndItIsADistTag()
    {
        using var manifest = await ReadJsonAsync("package.json");

        var dependencies = manifest.RootElement.GetProperty("dependencies")
            .EnumerateObject()
            .Select(property => (property.Name, Value: property.Value.GetString()))
            .ToList();

        // playwright-core arrives as @playwright/mcp's own exact dependency. npm's `latest` of it is
        // another version, so declaring it here would install the wrong one without an error.
        await Assert.That(dependencies.Select(dependency => dependency.Name))
            .IsEquivalentTo(ExpectedDependencies);

        // `latest` makes the payload build resolve again on every run. A range like `^0.0.79` looks as
        // loose, and pins everything for a 0.0.x package.
        await Assert.That(dependencies[0].Value).IsEqualTo("latest");
    }

    [Test]
    public async Task TheLockRecordsUpstreamsOwnExactPinOfPlaywrightCore()
    {
        var declared = await DeclaredPlaywrightCoreAsync();

        // An exact version and no range, or the payload would float on a second axis. The comparison
        // with the resolved version below also fails when an `overrides` entry is added.
        await Assert.That(declared).DoesNotContain("^");
        await Assert.That(declared).DoesNotContain("~");
        await Assert.That(declared).DoesNotContain("*");
        await Assert.That(declared).DoesNotContain(" ");

        var resolved = (await ReadJsonAsync("package-lock.json")).RootElement
            .GetProperty("packages")
            .GetProperty("node_modules/playwright-core")
            .GetProperty("version")
            .GetString();

        await Assert.That(resolved)
            .IsEqualTo(declared)
            .Because(
                "playwright-core ships as @playwright/mcp's own exact dependency and nothing else resolves it. "
                + "A resolved version that is not the declared one means something in build/payload/package.json "
                + "is holding it somewhere else -- which between 2026-09-17 and 2026-09-21 was a dated exception "
                + "with a written exit, and is now a change to the versioning policy rather than a build detail. "
                + "See internals/DECISIONS.md, 'The two exceptions to the versioning policy'.");
    }

    /// <summary>
    /// The worked example in <c>internals/DECISIONS.md</c> section 2 states the versions the committed
    /// records state.
    /// </summary>
    /// <remarks>
    /// The versions come from <c>build/payload/package-lock.json</c> and
    /// <c>upstream-snapshots/browsers.json</c>, so this runs with no payload assembled. The sentence
    /// above the example is the anchor, and rewording it fails the test on purpose.
    /// </remarks>
    [Test]
    public async Task TheWorkedExampleStatesTheChainTheCommittedRecordsState()
    {
        var example = await WorkedExampleAsync();
        var disagreements = new List<string>();

        string wrapper;
        string resolved;

        using (var lockFile = await ReadJsonAsync("package-lock.json"))
        {
            var packages = lockFile.RootElement.GetProperty("packages");

            wrapper = packages.GetProperty("node_modules/@playwright/mcp").GetProperty("version").GetString()!;
            resolved = packages.GetProperty("node_modules/playwright-core").GetProperty("version").GetString()!;
        }

        Disagrees(disagreements, example, WrapperInExample(), "@playwright/mcp", wrapper, "the payload lock");
        Disagrees(disagreements, example, ResolvedCoreInExample(), "playwright-core", resolved, "the payload lock");

        Disagrees(
            disagreements,
            example,
            ChromiumRevisionInExample(),
            "the chromium revision",
            BrowserAiPaths.RevisionOf("chromium"),
            "the committed browsers.json snapshot");

        Disagrees(
            disagreements,
            example,
            ChromiumBrowserVersionInExample(),
            "the chromium browser version",
            BrowserAiPaths.BrowserVersionOf("chromium"),
            "the committed browsers.json snapshot");

        await Assert.That(disagreements).IsEmpty();
    }

    [Test]
    public async Task TheAssembledManifestDeclaresWhatTheCommittedLockRecords()
    {
        // The running child is built from the assembled manifest and the other tests read the committed
        // lock, so the two have to say the same.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(
            RepositoryPayload.Layout.Root, "mcp", "node_modules", "@playwright", "mcp", "package.json")));

        await Assert.That(manifest.RootElement.GetProperty("dependencies").GetProperty("playwright-core").GetString())
            .IsEqualTo(await DeclaredPlaywrightCoreAsync());

        using var installed = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(
            RepositoryPayload.Layout.Root, "mcp", "node_modules", "playwright-core", "package.json")));

        await Assert.That(installed.RootElement.GetProperty("version").GetString())
            .IsEqualTo(await DeclaredPlaywrightCoreAsync());
    }

    [Test]
    public async Task TheVendoredTreeCarriesNoPlatformNativeBinary()
    {
        // That the tree has no native binary makes the JS half of the payload portable text. A dependency
        // upstream adds can end that without a word, and a `.node` file would need a toolchain the
        // installer does not carry. `node\` is outside the scan: `node.exe` is a native binary.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var mcp = new DirectoryInfo(Path.Combine(RepositoryPayload.Layout.Root, "mcp"));

        var native = mcp.EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(file => NativeExtensions.Contains(file.Extension))
            .Select(file => Path.GetRelativePath(mcp.FullName, file.FullName))
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(string.Join(", ", native)).IsEmpty();
    }

    [Test]
    public async Task TheOneNonJavaScriptArtefactInTheTreeIsPortableAndIsNamed()
    {
        // The one file that is not JavaScript is a `.wasm`, which is portable bytecode. It is allowed by
        // name and not by extension, so that a second one fails.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var mcp = new DirectoryInfo(Path.Combine(RepositoryPayload.Layout.Root, "mcp"));

        var portable = mcp.EnumerateFiles("*.wasm", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(mcp.FullName, file.FullName).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(portable).IsEquivalentTo(TheOnePortableBinary);
    }

    [Test]
    public async Task TheAssembledPayloadSatisfiesTheFourChecksThatLivedOnlyInTheBuildScript()
    {
        // A payload that was assembled wrongly is caught here, because the suite never runs the build
        // script that checks the same.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var layout = RepositoryPayload.Layout;
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(layout.Root, "payload.json")));

        // 1: node.exe says its version itself. The manifest beside it proves nothing about the program.
        var recorded = manifest.RootElement.GetProperty("node").GetProperty("version").GetString();
        var (versionExit, versionOutput) = await RunAsync(layout.NodeExecutable, ["--version"]);

        await Assert.That(versionExit).IsEqualTo(0);
        await Assert.That(versionOutput.Trim()).IsEqualTo(recorded);

        // 2: the vendored cli.js runs under that node, so a tree that installs and cannot start is caught.
        var (helpExit, helpOutput) = await RunAsync(layout.NodeExecutable, [layout.PlaywrightMcpCli, "--help"]);

        await Assert.That(helpExit).IsEqualTo(0);
        await Assert.That(helpOutput).Contains("Usage:");

        // 3: Node's LICENSE has to ship, or the payload may not be redistributed. `.links/` appears when
        // somebody runs an installer with PLAYWRIGHT_BROWSERS_PATH pointed at the staging tree.
        await Assert.That(Directory.Exists(Path.Combine(layout.Root, "mcp", ".links"))).IsFalse();
        await Assert.That(Directory.Exists(Path.Combine(layout.Root, "node", ".links"))).IsFalse();
        await Assert.That(File.Exists(Path.Combine(layout.Root, "node", "LICENSE"))).IsTrue();
    }

    [Test]
    public async Task TheBrowsersRootHoldsFullChromiumAndNoHeadlessShell()
    {
        // BrowserAI uses full Chromium in every mode, so `--no-shell` has to stay: without it every
        // machine downloads a headless shell of 268 MB that nothing uses. The outer directory of
        // upstream's path uses underscores and the inner one dashes.
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        await Assert.That(File.Exists(BrowserAiPaths.ExpectedChromiumExecutable)).IsTrue();
        await Assert.That(BrowserAiPaths.ExpectedChromiumExecutable).Contains("chrome-win64");
        await Assert.That(BrowserAiPaths.ChromiumDirectory).Contains("chromium-");
        await Assert.That(Directory.Exists(BrowserAiPaths.HeadlessShellDirectory)).IsFalse();
    }

    [Test]
    public async Task UpstreamStillSerialisesEveryInstallOnOneLockOverTheWholeBrowsersRoot()
    {
        // BrowserAI's provisioning mutex is per browsers root and family, so a chromium and a firefox
        // install run at the same time, and both write `ffmpeg` and `winldd` into the one root. Only
        // upstream keeps those two apart: `registry.install()` holds a lock at
        // `<PLAYWRIGHT_BROWSERS_PATH>\__dirlock` for the whole install. A Playwright that drops the lock
        // fails here. See internals/kb/playwright/provisioning-and-timings.md.
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var bundle = await File.ReadAllTextAsync(Path.Combine(
            RepositoryPayload.Layout.Root,
            "mcp",
            "node_modules",
            "playwright-core",
            "lib",
            "coreBundle.js"));

        // Each text occurs once in the bundle, so an index names one place. A rename upstream fails here.
        var install = bundle.IndexOf("async install(executablesToInstall", StringComparison.Ordinal);
        var lockfileName = bundle.IndexOf("\"__dirlock\"", StringComparison.Ordinal);
        var acquire = bundle.IndexOf("await lock(registryDirectory", StringComparison.Ordinal);
        var perExecutable = bundle.IndexOf("executable._install(", StringComparison.Ordinal);
        var release = bundle.IndexOf("releaseLock()", StringComparison.Ordinal);

        await Assert.That(install).IsGreaterThanOrEqualTo(0);
        await Assert.That(lockfileName).IsGreaterThanOrEqualTo(0);
        await Assert.That(acquire).IsGreaterThanOrEqualTo(0);
        await Assert.That(perExecutable).IsGreaterThanOrEqualTo(0);
        await Assert.That(release).IsGreaterThanOrEqualTo(0);

        // Taken before the loop over the executables and released after it. A lock per executable would
        // not keep two installs apart.
        await Assert.That(lockfileName).IsGreaterThan(install);
        await Assert.That(acquire).IsGreaterThan(lockfileName);
        await Assert.That(perExecutable).IsGreaterThan(acquire);
        await Assert.That(release).IsGreaterThan(perExecutable);

        // And it covers the root both families are pointed at.
        await Assert.That(bundle).Contains("registryDirectory = ", StringComparison.Ordinal);
        await Assert.That(bundle).Contains("getFromENV(\"PLAYWRIGHT_BROWSERS_PATH\")", StringComparison.Ordinal);
    }

    /// <summary>A payload that resolved to other versions makes the published binary stale.</summary>
    /// <remarks>
    /// A publish copies the payload beside the executable, so without this the tests would drive an
    /// old payload that reads as fresh. The list of watched files is asserted, because a freshness
    /// check says nothing about a file it does not watch. The walk of the repository leaves out every
    /// directory named <c>payload</c>, so the lock has to be added to the list by its exact path.
    /// </remarks>
    [Test]
    public async Task TheFreshnessCheckWatchesThePayloadsProvenanceStamp()
    {
        var watched = PublishedSlice.FreshnessInputs
            .Select(file => Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName).Replace('\\', '/'))
            .ToList();

        // The control: an empty list cannot pass.
        await Assert.That(watched).Contains("src/BrowserAI/Program.cs");
        await Assert.That(watched).Contains("third-party/sqlite/sqlite3.c");

        await Assert.That(watched)
            .Contains("build/payload/package-lock.json")
            .Because("a publish copies the resolved payload beside the executable, so a re-resolve that moved @playwright/mcp, playwright-core or node must make the publish stale -- and the lock is the committed record of exactly that resolution, while the resolved tree itself is gitignored and pruned from every walk");

        // A FileInfo of a missing file has a write time of 1601, so it is never newer than the binary and
        // would watch nothing.
        await Assert.That(PublishedSlice.PayloadProvenanceStamp.Exists)
            .IsTrue()
            .Because("a missing file never reads as newer than the binary, so a freshness input that is not there is indistinguishable from one that never fires");
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string executable, string[] arguments)
    {
        // Through the product's launcher, which opens no console window and parks no thread on a pipe.
        // The working directory is explicit, because an unset one is the test host's.
        var run = await ChildRunner.RunAsync(executable, arguments, RepositoryLayout.Root.FullName, TestDefaults.ProcessHang);

        return (run.ExitCode ?? -1, run.StandardOutput + run.StandardError);
    }

    /// <summary>The exact <c>playwright-core</c> version <c>@playwright/mcp</c> pins, as the committed lock records it.</summary>
    private static async Task<string?> DeclaredPlaywrightCoreAsync()
    {
        using var lockFile = await ReadJsonAsync("package-lock.json");

        return lockFile.RootElement
            .GetProperty("packages")
            .GetProperty("node_modules/@playwright/mcp")
            .GetProperty("dependencies")
            .GetProperty("playwright-core")
            .GetString();
    }

    // Nothing here ranks playwright-core versions: upstream's shapes differ, such as
    // `1.64.0-alpha-1789764292000`, so a version is only ever compared for equality.

    private static async Task<JsonDocument> ReadJsonAsync(string name) =>
        JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "build", "payload", name)));

    /// <summary>The fenced chain <c>internals/DECISIONS.md</c> section 2 prints as what ships today, without its fences.</summary>
    private static async Task<string> WorkedExampleAsync()
    {
        var decisions = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "internals", "DECISIONS.md"));
        var anchor = decisions.IndexOf(WorkedExampleAnchor, StringComparison.Ordinal);

        if (anchor < 0)
        {
            throw new InvalidOperationException(
                $"internals/DECISIONS.md carries no '{WorkedExampleAnchor}' sentence, which is this check's anchor: the "
                + "worked example in section 2 was reworded or moved, and nothing here can say which chain it "
                + "prints as today's. Re-anchor this test on the new wording rather than deleting it.");
        }

        var fence = decisions.IndexOf(Fence, anchor, StringComparison.Ordinal);
        var start = fence < 0 ? -1 : decisions.IndexOf('\n', fence, StringComparison.Ordinal) + 1;
        var close = start <= 0 ? -1 : decisions.IndexOf(Fence, start, StringComparison.Ordinal);

        if (close < 0)
        {
            throw new InvalidOperationException(
                "internals/DECISIONS.md's worked-example anchor is no longer followed by a fenced block, so section 2 "
                + "prints no chain for this check to read.");
        }

        return decisions[start..close];
    }

    /// <summary>Records one link of the worked example that disagrees with its source.</summary>
    private static void Disagrees(
        List<string> disagreements,
        string example,
        Regex pattern,
        string what,
        string expected,
        string source)
    {
        var match = pattern.Match(example);

        if (!match.Success)
        {
            // A pattern that stopped matching is another failure than a wrong number, and has to say so.
            disagreements.Add(
                $"internals/DECISIONS.md section 2's worked example no longer states {what}, so nothing here can tell whether "
                + $"that link moved with the payload. {source} says '{expected}'.");

            return;
        }

        if (match.Groups["version"].Value != expected)
        {
            disagreements.Add(
                $"internals/DECISIONS.md section 2's worked example says {what} '{match.Groups["version"].Value}' and "
                + $"{source} says '{expected}'. Correct the example by addition, with a stamp.");
        }
    }

    [GeneratedRegex(@"@playwright/mcp (?<version>\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex WrapperInExample();

    [GeneratedRegex(@"└── playwright-core (?<version>\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex ResolvedCoreInExample();

    [GeneratedRegex(@"chromium rev (?<version>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex ChromiumRevisionInExample();

    [GeneratedRegex(@"chromium rev \d+ \((?<version>[^)]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex ChromiumBrowserVersionInExample();
}
