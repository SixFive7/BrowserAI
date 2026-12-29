// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The shape of the child's environment allowlist, asserted without starting a
/// process.
/// </summary>
/// <remarks>
/// The end-to-end half -- that a child really is handed this and nothing else --
/// is in <see cref="DirectStdioClientTransportTests"/>. This half is what makes
/// the list itself reviewable: a name moved from <c>Refused</c> into
/// <c>InheritedWhenSet</c> is a deliberate edit that fails here, and not a
/// behaviour change nobody notices until a download starts failing against one
/// mirror.
/// </remarks>
internal sealed class ChildEnvironmentTests
{
    /// <summary>The three names set on every child whatever this process carries.</summary>
    /// <remarks>
    /// ⚠️ <b>Two again since 2026-11-17 (previously three), the maintainer's 197 b, in his
    /// words verbatim: <i>"197 b"</i>.</b> <c>MOZ_DISABLE_SAFE_MODE_KEY</c> arrived with Q312 b
    /// on 2026-10-03 and left when Playwright began setting it itself; <c>SafeModeKeyTests</c>
    /// reads the started Firefox's own environment for it since.
    /// </remarks>
    private static readonly string[] TheForcedNames =
    [
        "NoDefaultCurrentDirectoryInExePath",
        "PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD",
        "PLAYWRIGHT_SKIP_BROWSER_GC",
    ];

    /// <summary>
    /// The five names a machine behind a corporate proxy or TLS inspection
    /// cannot provision a browser without.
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
    /// The one variable that would switch off the only containment this product
    /// has left, and the five beside it that redirect the child's config, its
    /// output root, the scripts it runs or how it renders a path back to a
    /// caller.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Read out of the shipped bundle and not from a changelog</b>:
    /// <c>playwright-core</c>'s <c>configFromEnv</c> maps every one of these onto
    /// a config key, and the merge order is config file → environment → CLI, so
    /// an inherited value wins over the key BrowserAI generates.
    /// </para>
    /// <para>
    /// ⚠️ <b>Six since 2026-09-17 (previously five).</b>
    /// <c>PLAYWRIGHT_MCP_FILE_PATHS</c> maps onto <c>filePaths</c>, which the
    /// generator now writes as <c>absolute</c>. An inherited <c>relative</c>
    /// would not fail -- it would silently put the child back to naming every
    /// artifact with a path a model cannot resolve, which is the whole defect
    /// the key was adopted to end.
    /// </para>
    /// </remarks>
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
    /// The five names that override a key the generator writes are refused by
    /// name, not merely absent.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>None of these was a hole and none of them is one now -- the finding
    /// is against the list's own stated purpose (2026-08-26).</b> The allowlist
    /// is the child's entire block by construction, so all six were already
    /// absent; what <c>Refused</c> exists for, in its own words, is to turn
    /// <i>absent because nobody added it</i> into <i>absent because it is
    /// refused</i>. <c>PLAYWRIGHT_MCP_ALLOW_UNRESTRICTED_FILE_ACCESS</c> is the
    /// one that makes the omission worth a test: it switches off
    /// <c>allowUnrestrictedFileAccess: false</c>, which
    /// <c>BrowserConfiguration</c> calls the only containment this product has
    /// left, and it was not named on the day that key became load-bearing.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheVariablesThatWouldOverrideAGeneratedConfigKeyAreRefusedByName()
    {
        foreach (var name in TheSixThatOverrideAGeneratedKey)
        {
            await Assert.That(ChildEnvironment.Refused.Contains(name)).IsTrue();

            // And refused for a caller too, not only absent from the inherited
            // set -- which is the difference between a property and an accident.
            _ = Assert.Throws<ArgumentException>(
                () => ChildEnvironment.Build([new KeyValuePair<string, string>(name, "1")]));
        }
    }

    [Test]
    public async Task TheRefusedNamesAreTheOnesTheDesignNames()
    {
        // Spelled out, not counted. Every one of these is a documented
        // silent failure -- a collapsed download mirror list, an evicted output
        // file, a browsers path resolved against an npm ancestor's directory,
        // a wiped capability list, or a line on stderr that trips the error
        // classifier merely by the variable being set.
        await Assert.That(ChildEnvironment.Refused.Order(StringComparer.Ordinal)).IsEquivalentTo(EveryRefusedName);
    }

    [Test]
    public async Task TheProxyAndCertificateNamesTheDownloadPathNeedsSurviveIntoAChildsBlock()
    {
        // The one half of the allowlist whose absence is invisible on the
        // machine that writes it. Deleting NODE_EXTRA_CA_CERTS costs nothing
        // here and nothing in CI, and costs everything on a laptop behind TLS
        // inspection: the 203.8 MB provision fails on a certificate the host
        // was configured to trust and BrowserAI never asked for. Every other
        // name in the list is asserted by shape -- refused, forced, or covered
        // by the closed-world check below -- and these five were covered by
        // nothing until 2026-08-17.
        //
        // Asserted through Build() and not against the set, because the
        // set is only half the mechanism: an inherited name reaches a child
        // only if this process has it, so the test seeds each one first.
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
    /// No upstream test variable reaches a child, Playwright's registry path included.
    /// </summary>
    /// <remarks>
    /// <b>Corrected 2026-12-21 (previously
    /// <c>ThePlaywrightRegistryPathIsForwardedWhenTheHostHasItAndIsAbsentWhenItDoesNot</c>,
    /// T7 of 2026-09-24).</b> <c>PWTEST_SERVER_REGISTRY</c> was forwarded so that the
    /// registry reaper and the child whose browser wrote the descriptors read one
    /// directory. <c>@playwright/mcp</c> 0.0.88 writes no descriptor for a browser
    /// BrowserAI starts, so the reaper went, and a machine that carries the variable
    /// moves nothing a session's child does. Asserted over the two lists
    /// <c>Build()</c> reads and over what it returns, never by setting the variable on
    /// this process: an arm that planted a process-wide variable would reach every
    /// child every other arm starts. <c>Build</c>'s argument is the caller's own
    /// additions, which it always keeps, so handing it the variable proves nothing
    /// about the host's.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

    /// <summary>The forced names are exactly the two that must not depend on the host.</summary>
    /// <remarks>
    /// ⚠️ <b>Renamed 2026-11-17 (previously
    /// <c>TheForcedVariablesAreTheThreeThatMustNotDependOnTheHost</c>)</b>, when the
    /// maintainer's 197 b made the set two again, the name it carried before 2026-10-03, when
    /// Q312 b had made it three.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheForcedVariablesAreTheThreeThatMustNotDependOnTheHost()
    {
        await Assert.That(ChildEnvironment.Forced.Keys.Order(StringComparer.Ordinal))
            .IsEquivalentTo(TheForcedNames);

        await Assert.That(ChildEnvironment.Forced["PLAYWRIGHT_SKIP_BROWSER_GC"]).IsEqualTo("1");
        await Assert.That(ChildEnvironment.Forced["PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD"]).IsEqualTo("1");
        await Assert.That(ChildEnvironment.Forced["NoDefaultCurrentDirectoryInExePath"]).IsEqualTo("1");
    }

    // ⚠️ DELETED 2026-11-17: EveryChildIsStartedWithFirefoxsSafeModeKeySwitchedOff, which held
    // MOZ_DISABLE_SAFE_MODE_KEY=1 in ChildEnvironment.Forced and in Build() from Q312 b of
    // 2026-10-03, and was the second named exception to the plant-it-red rule, because no run can
    // hold Shift down at a browser's start. The maintainer's 197 b of 2026-11-17, in his words
    // verbatim: "197 b", took BrowserAI's copy out once Playwright set the variable itself, and
    // SafeModeKeyTests reads the started Firefox's own environment in its place, which a run can
    // plant red. (Corrected 2026-11-18, previously "plant red: the payload of @playwright/mcp
    // 0.0.83 does not set it": a binary built for 0.0.85 refuses a session child whose tool list
    // differs from the one compiled into it, so the plant forced the variable empty instead.)

    [Test]
    public async Task ARefusedVariableCannotBeAddedByACaller()
    {
        // The escape hatch a later step reaches for -- "just pass NODE_OPTIONS
        // through for this one child" -- is closed here and not by review.
        var thrown = Assert.Throws<ArgumentException>(
            () => ChildEnvironment.Build([new KeyValuePair<string, string>("NODE_OPTIONS", "--max-old-space-size=4096")]));

        await Assert.That(thrown!.Message).Contains("NODE_OPTIONS");
    }

    [Test]
    public async Task ARefusedVariableCannotBeAddedUnderADifferentCasing()
    {
        // Windows environment blocks are case-insensitive. An ordinal set here
        // would let `Init_Cwd` through as a different name and the child would
        // read it as INIT_CWD.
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
