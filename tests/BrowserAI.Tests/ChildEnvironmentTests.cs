// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The names a child's environment may carry, asserted on the lists and on the block built from them.
/// That a real child receives this block and nothing else is in <see cref="DirectStdioClientTransportTests"/>.
/// </summary>
internal sealed class ChildEnvironmentTests
{
    /// <summary>The three names set on every child, whatever this process carries.</summary>
    private static readonly string[] TheForcedNames =
    [
        "NoDefaultCurrentDirectoryInExePath",
        "PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD",
        "PLAYWRIGHT_SKIP_BROWSER_GC",
    ];

    /// <summary>
    /// The names without which a machine behind a corporate proxy or TLS inspection cannot download a browser.
    /// </summary>
    private static readonly string[] TheEgressNames =
    [
        "ALL_PROXY",
        "HTTPS_PROXY",
        "HTTP_PROXY",
        "NODE_EXTRA_CA_CERTS",
        "NO_PROXY",
    ];

    private static readonly string[] EveryRefusedName =
    [
        "DEBUG",
        "DEBUG_FILE",
        "INIT_CWD",
        "NODE_OPTIONS",
        "NODE_PATH",
        "PLAYWRIGHT_CHROMIUM_DOWNLOAD_HOST",
        "PLAYWRIGHT_DOWNLOAD_HOST",
        "PLAYWRIGHT_FIREFOX_DOWNLOAD_HOST",
        "PLAYWRIGHT_MCP_ALLOW_UNRESTRICTED_FILE_ACCESS",
        "PLAYWRIGHT_MCP_CAPS",
        "PLAYWRIGHT_MCP_CONFIG",
        "PLAYWRIGHT_MCP_FILE_PATHS",
        "PLAYWRIGHT_MCP_INIT_PAGE",
        "PLAYWRIGHT_MCP_INIT_SCRIPT",
        "PLAYWRIGHT_MCP_OUTPUT_DIR",
        "PLAYWRIGHT_MCP_OUTPUT_MAX_SIZE",
        "PLAYWRIGHT_SKIP_VALIDATE_HOST_REQUIREMENTS",
        "PLAYWRIGHT_WEBKIT_DOWNLOAD_HOST",
    ];

    /// <summary>
    /// The names that would override a key BrowserAI writes into the child's configuration, because
    /// Playwright merges the environment over the configuration file. The first switches off
    /// <c>allowUnrestrictedFileAccess: false</c>, the only containment of file access there is. An inherited
    /// <c>PLAYWRIGHT_MCP_FILE_PATHS=relative</c> would fail nothing and name every artifact with a path a
    /// model cannot resolve. Check them against <c>configFromEnv</c> in the shipped <c>playwright-core</c>.
    /// </summary>
    private static readonly string[] TheSixThatOverrideAGeneratedKey =
    [
        "PLAYWRIGHT_MCP_ALLOW_UNRESTRICTED_FILE_ACCESS",
        "PLAYWRIGHT_MCP_CONFIG",
        "PLAYWRIGHT_MCP_FILE_PATHS",
        "PLAYWRIGHT_MCP_INIT_PAGE",
        "PLAYWRIGHT_MCP_INIT_SCRIPT",
        "PLAYWRIGHT_MCP_OUTPUT_DIR",
    ];

    /// <summary>
    /// The allowlist alone already keeps these out. Naming them as refused keeps a later edit from
    /// allowing one of them.
    /// </summary>
    [Test]
    public async Task TheVariablesThatWouldOverrideAGeneratedConfigKeyAreRefusedByName()
    {
        foreach (var name in TheSixThatOverrideAGeneratedKey)
        {
            await Assert.That(ChildEnvironment.Refused.Contains(name)).IsTrue();

            // Refused for a caller too, not only absent from what is inherited.
            _ = Assert.Throws<ArgumentException>(
                () => ChildEnvironment.Build([new KeyValuePair<string, string>(name, "1")]));
        }
    }

    [Test]
    public async Task TheRefusedNamesAreTheOnesTheDesignNames()
    {
        // Spelled out, not counted. Each one is a silent failure in the child: a collapsed list of download
        // mirrors, an evicted output file, a browsers path resolved against an npm ancestor's directory, a
        // wiped capability list, or a line on stderr that trips the error classifier.
        await Assert.That(ChildEnvironment.Refused.Order(StringComparer.Ordinal)).IsEquivalentTo(EveryRefusedName);
    }

    [Test]
    public async Task TheProxyAndCertificateNamesTheDownloadPathNeedsSurviveIntoAChildsBlock()
    {
        // Without NODE_EXTRA_CA_CERTS nothing fails on this machine or in CI, and on a laptop behind TLS
        // inspection the browser download fails on a certificate Windows trusts and Node does not.
        //
        // Asserted through Build() and not only against the set: an inherited name reaches a child only when
        // this process has it, so the test hands each one over first.
        foreach (var name in TheEgressNames)
        {
            await Assert.That(ChildEnvironment.InheritedWhenSet.Contains(name)).IsTrue();
            await Assert.That(ChildEnvironment.Refused.Contains(name)).IsFalse();
        }

        var seeded = TheEgressNames
            .Select(name => new KeyValuePair<string, string>(name, $"value-of-{name}"))
            .ToList();

        var built = ChildEnvironment.Build(seeded);

        foreach (var name in TheEgressNames)
        {
            await Assert.That(built[name]).IsEqualTo($"value-of-{name}");
        }
    }

    /// <summary>
    /// No upstream test variable reaches a child, Playwright's registry path included. The variable is not
    /// set on this process, because every child that other tests start would inherit it, and it is not
    /// handed to <c>Build</c>, which always keeps what its caller adds.
    /// </summary>
    [Test]
    public async Task NoUpstreamTestVariableReachesAChildPlaywrightsRegistryPathIncluded()
    {
        static bool isUpstreamTestVariable(string name) => name.StartsWith("PWTEST_", StringComparison.OrdinalIgnoreCase);

        await Assert.That(ChildEnvironment.InheritedWhenSet.Where(isUpstreamTestVariable).ToList()).IsEmpty();
        await Assert.That(ChildEnvironment.Forced.Keys.Where(isUpstreamTestVariable).ToList()).IsEmpty();
        await Assert.That(ChildEnvironment.Build().ContainsKey(PlaywrightRegistryVariable)).IsFalse();
    }

    /// <summary>The variable that moves the directory of Playwright's server registry.</summary>
    private const string PlaywrightRegistryVariable = "PWTEST_SERVER_REGISTRY";

    [Test]
    public async Task NoRefusedNameIsAlsoAllowed()
    {
        var contradictions = ChildEnvironment.Refused
            .Where(name => ChildEnvironment.InheritedWhenSet.Contains(name) || ChildEnvironment.Forced.ContainsKey(name))
            .ToList();

        await Assert.That(string.Join(", ", contradictions)).IsEmpty();
    }

    [Test]
    public async Task TheForcedVariablesAreTheThreeThatMustNotDependOnTheHost()
    {
        await Assert.That(ChildEnvironment.Forced.Keys.Order(StringComparer.Ordinal))
            .IsEquivalentTo(TheForcedNames);

        await Assert.That(ChildEnvironment.Forced["PLAYWRIGHT_SKIP_BROWSER_GC"]).IsEqualTo("1");
        await Assert.That(ChildEnvironment.Forced["PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD"]).IsEqualTo("1");
        await Assert.That(ChildEnvironment.Forced["NoDefaultCurrentDirectoryInExePath"]).IsEqualTo("1");
    }

    [Test]
    public async Task ARefusedVariableCannotBeAddedByACaller()
    {
        var thrown = Assert.Throws<ArgumentException>(
            () => ChildEnvironment.Build([new KeyValuePair<string, string>("NODE_OPTIONS", "--max-old-space-size=4096")]));

        await Assert.That(thrown!.Message).Contains("NODE_OPTIONS");
    }

    [Test]
    public async Task ARefusedVariableCannotBeAddedUnderADifferentCasing()
    {
        // Names in a Windows environment block are case-insensitive. An ordinal set would let Init_Cwd
        // through as a different name, and the child would read it as INIT_CWD.
        _ = Assert.Throws<ArgumentException>(
            () => ChildEnvironment.Build([new KeyValuePair<string, string>("init_cwd", @"C:\somewhere")]));

        await Assert.That(ChildEnvironment.Refused.Contains("Playwright_Download_Host")).IsTrue();
    }

    [Test]
    public async Task TheBuiltBlockCarriesTheForcedValuesAndTheCallersOwn()
    {
        var built = ChildEnvironment.Build([new KeyValuePair<string, string>("PLAYWRIGHT_BROWSERS_PATH", @"C:\browsers")]);

        await Assert.That(built["PLAYWRIGHT_SKIP_BROWSER_GC"]).IsEqualTo("1");
        await Assert.That(built["PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD"]).IsEqualTo("1");
        await Assert.That(built["PLAYWRIGHT_BROWSERS_PATH"]).IsEqualTo(@"C:\browsers");
    }

    [Test]
    public async Task EveryNameInABuiltBlockIsOneTheAllowlistNames()
    {
        var built = ChildEnvironment.Build();

        var unexpected = built.Keys
            .Where(name => !ChildEnvironment.InheritedWhenSet.Contains(name) && !ChildEnvironment.Forced.ContainsKey(name))
            .ToList();

        await Assert.That(string.Join(", ", unexpected)).IsEmpty();
    }

    /// <summary>
    /// A site's download lands in the folder node works in, and Playwright ends a browser through
    /// <c>cmd.exe</c> with <c>taskkill</c> named without a path. A downloaded file of that name must not
    /// run in its place.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFileInTheWorkingFolderIsNeverStartedInPlaceOfAWindowsProgram()
    {
        // What node starts for a command with a shell. No process has the id 4294967292.
        const string Command = "taskkill /pid 4294967292 /T /F";

        using var output = await ScratchDirectory.CreateAsync("planted-program");
        var ran = Path.Combine(output.Path, "ran.txt");

        await File.WriteAllTextAsync(Path.Combine(output.Path, $"{Command.Split(' ')[0]}.cmd"), "@echo planted> \"%~dp0ran.txt\"\r\n");

        async Task runAsync(Dictionary<string, string> environment)
        {
            using var job = JobObject.CreateKillOnClose();
            using var shell = await JobLauncher.Start(job, Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/d", "/s", "/c", Command], output.Path, environment);

            await Assert.That(await shell.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        }

        await runAsync(ChildEnvironment.Build());
        await Assert.That(File.Exists(ran)).IsFalse();

        // The control: without that one variable the planted file does run.
        var open = ChildEnvironment.Build();
        await Assert.That(open.Remove("NoDefaultCurrentDirectoryInExePath")).IsTrue();
        await runAsync(open);
        await Assert.That(File.Exists(ran)).IsTrue();
    }
}
