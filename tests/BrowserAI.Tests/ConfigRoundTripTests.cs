// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// Every opinion BrowserAI generates is read back out of the running child.
/// </summary>
/// <remarks>
/// <para>
/// <b>Generating a key is not the same as the child honouring it, and the
/// failure is silent.</b> <c>loadConfig</c> is a bare <c>JSON.parse</c> with no
/// schema validation, so a renamed or removed key is discarded without a word --
/// <c>--output-mode</c> was a no-op for its entire life and nobody noticed. This
/// is the test that makes a key we set and the child ignores a red build and
/// not a mystery in production.
/// </para>
/// <para>
/// <b>Two halves, and both are needed.</b> The first walks every leaf of the
/// generated file and requires it back, which catches a key the child drops. The
/// second requires a <i>named</i> list of keys to be in the generated file at
/// all, which catches a key the generator stops writing -- deleting one from
/// <see cref="BrowserConfiguration"/> would otherwise remove it from both sides
/// of the first comparison and leave this green.
/// </para>
/// </remarks>
internal sealed class ConfigRoundTripTests
{
    [Test]
    public async Task EveryGeneratedOpinionComesBackFromTheChild()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SessionRun.SharedAsync();
        var resolved = ResolvedConfig(run);
        var missing = new List<string>();

        // 6 b, 2026-10-04: a hidden Chromium launch carries the headed user agent,
        // which the published server read off the provisioned browser and kept
        // beside it. Asked the same way here, so the expectation is the browser's
        // own and not a string written into this file; with no browser provisioned
        // it is the expected one on both sides, since 2026-12-28 (previously null).
        var hiddenUserAgent = (File.Exists(BrowserAiPaths.ExpectedChromiumExecutable)
            ? await HeadedUserAgent.ForAsync(BrowserAiPaths.ExpectedChromiumExecutable, await ScratchRoot.PathAsync(), NullLogger.Instance, CancellationToken.None)
            : null) ?? HeadedUserAgent.Expected();

        foreach (var opinion in Expected(run, hiddenUserAgent).Opinions)
        {
            var actual = Follow(resolved, opinion.Path);

            if (actual is null)
            {
                missing.Add($"{opinion.Path}: absent from the child's resolved config");
                continue;
            }

            if (!string.Equals(actual.ToJsonString(), opinion.Value.ToJsonString(), StringComparison.Ordinal))
            {
                missing.Add($"{opinion.Path}: generated {opinion.Value.ToJsonString()}, child resolved {actual.ToJsonString()}");
            }
        }

        await Assert.That(string.Join(Environment.NewLine, missing)).IsEmpty();
    }

    /// <summary>
    /// The generator still writes every key a session depends on.
    /// </summary>
    /// <remarks>
    /// <b>Deliberately independent of the published binary and of any process.</b>
    /// This is a statement about the generator and not about a run, and
    /// keeping it so is what makes "delete one key and watch it go red" a check
    /// anyone can perform in one build instead of one build plus a minute of
    /// ILC.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheGeneratorStillWritesEveryKeyASessionDependsOn()
    {
        // Both families, because they require different keys and each list is
        // only checked against a config generated for that family. Chromium
        // needs the channel; Firefox has none and needs the
        // restart-registration preference, which is the only thing standing
        // between a Windows update and a resurrected browser.
        //
        // And each in this machine's own time zone and in another one, since
        // 2026-12-26: a Firefox session in the machine's own is started without
        // the zone's key, and that is the only one that may miss it.
        var elsewhere = RunOptions.Default with { TimeZone = BrowserConfiguration.HostTimeZone is "Asia/Tokyo" ? "Europe/London" : "Asia/Tokyo" };

        // On a machine whose monitor is larger than the page, where the screen's keys are
        // required as well since 2026-12-28 (253 a). Where they are not, WindowsLookTests says.
        var look = new WindowsLook(new ViewportSize(3840, 2160), Dark: true);

        foreach (var (browser, run) in ProvisionedBrowsers.Families.SelectMany(family => new[] { (family, RunOptions.Default), (family, elsewhere) }))
        {
            var config = BrowserConfiguration.ForSession(
                SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), "generator-shape")),
                headed: false,
                browser,
                transcript: true,
                run,
                look: look);

            var written = config.Opinions
                .Select(opinion => opinion.Path)
                .ToHashSet(StringComparer.Ordinal);

            // This is the half that turns "delete one key from the generator"
            // red. The list is written down, not derived, because a
            // derived list shrinks in step with the deletion.
            var dropped = BrowserConfiguration.RequiredSessionOpinions(browser, run.TimeZone, look.Monitor)
                .Where(path => !written.Contains(path))
                .ToList();

            await Assert.That(string.Join(", ", dropped)).IsEmpty();
        }
    }

    /// <summary>
    /// Every session launch carries the browser's own session restore, Chromium's
    /// launches flush DOM storage early, and a headed launch turns upstream's
    /// idle timeout off.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's P1, Q326 a and the root's e1, all 2026-10-03.</b> The
    /// restore is a launch option and nothing else in BrowserAI drives it, so a
    /// generator that dropped any of these keys would leave every other
    /// assertion green while every resume came back on a blank page, a write a
    /// kill could take sat unflushed for five seconds longer, or a person's
    /// window closed after an hour without a call.
    /// </para>
    /// <para>
    /// <b>Generator-level, like the arm above</b>, so deleting one key and
    /// watching this go red is one build and no browser. That the child honours
    /// the keys is <see cref="EveryGeneratedOpinionComesBackFromTheChild"/>'s,
    /// and that the restore actually restores is
    /// <c>SessionCloseTests.AResumeReopensTheTabsThatWereOpenWhenTheBrowserWasClosed</c>'s,
    /// and after a kill <c>SessionCloseTests.AResumeAfterTheBrowserWasKilledReopensTheTabsItHadOnDisk</c>'s.
    /// </para>
    /// <para>
    /// ⚠️ <b>And Chromium's <c>--hide-crash-restore-bubble</c> since 2026-10-04,
    /// Q376 a</b>, without which a browser that was killed and not closed restores
    /// nothing at its next launch.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EverySessionLaunchCarriesTheBrowsersOwnRestoreAndAHeadedOneNoIdleTimeout()
    {
        var session = SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), "generator-restore"));

        var chromium = JsonNode.Parse(BrowserConfiguration.ForSession(session, headed: false, ProvisionedBrowsers.Chromium, transcript: false, RunOptions.Default).Json)!;
        var firefox = JsonNode.Parse(BrowserConfiguration.ForSession(session, headed: false, ProvisionedBrowsers.Firefox, transcript: false, RunOptions.Default).Json)!;
        var headed = JsonNode.Parse(BrowserConfiguration.ForSession(session, headed: true, ProvisionedBrowsers.Chromium, transcript: false, RunOptions.Default).Json)!;

        var arguments = chromium["browser"]!["launchOptions"]!["args"]!.AsArray().Select(node => (string?)node).ToList();

        await Assert.That(arguments).Contains("--restore-last-session");
        await Assert.That(arguments).Contains("--enable-aggressive-domstorage-flushing");

        // Q376 a: without it a Chromium that was killed and not closed restores
        // nothing at the next launch, 0 of 27 runs, and with it 11 of 11 that had
        // the tabs on disk (kb, durability, 2026-10-03).
        await Assert.That(arguments).Contains("--hide-crash-restore-bubble");

        // ⚠️ Chromium alone leaves Playwright's blank page out since 2026-10-13, the
        // maintainer's 161, in his words verbatim: "161 your recommendation" (previously
        // both families). A Firefox launch keeps it, so the launch waits for that page and
        // not for a restored tab Firefox's error page holds without a load, and the key is
        // still written, empty.
        //
        // Since 2026-12-28 Chromium leaves out the switch that lets every page open windows as
        // well, the maintainer's 253 a.
        await Assert.That(string.Join(",", chromium["browser"]!["launchOptions"]!["ignoreDefaultArgs"]!.AsArray().Select(node => (string?)node)))
            .IsEqualTo($"{BrowserConfiguration.DefaultPageArgument},{BrowserConfiguration.PopupsAllowedSwitch}");
        await Assert.That(firefox["browser"]!["launchOptions"]!["ignoreDefaultArgs"]!.AsArray().Count).IsEqualTo(0);

        var preferences = firefox["browser"]!["launchOptions"]!["firefoxUserPrefs"]!;

        await Assert.That((bool?)preferences["browser.sessionstore.resume_session_once"]).IsTrue();
        await Assert.That((bool?)preferences["browser.sessionstore.restore_on_demand"]).IsFalse();
        await Assert.That((bool?)preferences["browser.sessionstore.restore_tabs_lazily"]).IsFalse();

        // Nothing for any launch since 2026-10-08, E2 and F2 (previously upstream's
        // hour for a headless launch and nothing for a headed one): an agent may set
        // a session's idle time past that hour or to never, and every call that names
        // the session restarts BrowserAI's countdown where upstream's restarts only on
        // a call it receives. Planted red against the generator as it stood.
        await Assert.That((int?)chromium["timeouts"]!["idle"]).IsEqualTo(0);
        await Assert.That((int?)firefox["timeouts"]!["idle"]).IsEqualTo(0);
        await Assert.That((int?)headed["timeouts"]!["idle"]).IsEqualTo(0);
    }

    [Test]
    public async Task TheChildResolvesOurChannelAndOurProfileRatherThanADefault()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SessionRun.SharedAsync();
        var resolved = ResolvedConfig(run);
        var session = Path.Combine(run.Root, "alpha");

        // The channel as the CHILD reports it, which is the half a process-table
        // reading cannot give: `validateBrowserConfig` fills in chrome + the
        // user's own Google Chrome when browserName is absent, and drops the
        // channel entirely for a non-chromium browserName.
        await Assert.That((string?)Follow(resolved, "browser.launchOptions.channel")).IsEqualTo(BrowserConfiguration.Channel);
        await Assert.That((string?)Follow(resolved, "browser.browserName")).IsEqualTo(BrowserConfiguration.BrowserName);

        // The profile is inside the session directory and not in
        // %LOCALAPPDATA%\ms-playwright-mcp, which is what the key exists for.
        await Assert.That((string?)Follow(resolved, "browser.userDataDir"))
            .IsEqualTo(Path.Combine(session, SessionLayout.ProfileFolderName));

        await Assert.That((string?)Follow(resolved, "outputDir"))
            .IsEqualTo(Path.Combine(session, SessionLayout.OutputFolderName));

        // `capabilities` replaces and does not merge, so it arriving intact is
        // also the evidence that nothing on the way in wiped it.
        await Assert.That(Follow(resolved, "capabilities")?.ToJsonString())
            .IsEqualTo(new JsonArray([.. BrowserConfiguration.GrantedCapabilities.Select(capability => (JsonNode)capability)]).ToJsonString());

        // And the browser really used the directory; the key did not merely
        // survive the merge.
        await Assert.That(run.ProfileWasUsed).IsTrue();
    }

    /// <summary>
    /// The child honours <c>filePaths</c>, and hands back <c>absolute</c> where
    /// upstream's default is <c>relative</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Renamed 2026-09-21 (previously
    /// <c>TheChildHonoursFilePathsEvenThoughItsOwnTypingsDoNotDeclareIt</c>),
    /// because the name asserted something that stopped being true.</b>
    /// <c>@playwright/mcp</c> <b>0.0.82</b> declares the key, as
    /// <c>filePaths?: 'relative' | 'absolute'</c>. <i>Previously: "The one key in
    /// the generated config with no entry in the typings this project diffs
    /// ... implemented in <c>playwright-core</c>, which the dated override moved
    /// to 1.64.0-alpha-2026-09-17, while <c>config.d.ts</c> ships with
    /// <c>@playwright/mcp</c>, which has not rolled -- so
    /// <c>config-schema.d.ts</c> is the one golden snapshot that did not move on
    /// adoption."</i> The wrapper rolled, the override was retired with it, and
    /// that snapshot moved like the other three.
    /// </para>
    /// <para>
    /// <b>The arm survives the rename because what it measures was never the
    /// typings.</b> <c>loadConfig</c> is a bare <c>JSON.parse</c> with no schema
    /// validation -- the same property that makes a renamed key vanish in silence
    /// -- so a declaration in <c>config.d.ts</c> is not evidence that a running
    /// child honours the key, and a <i>missing</i> declaration was never evidence
    /// that it does not. A running child saying the value back is. The generic
    /// walk above would cover this too, and <b>a named arm is what keeps the
    /// cover honest</b>: a generator that stopped writing the key would remove
    /// it from both sides of that comparison and leave it green.
    /// </para>
    /// <para>
    /// <b>The value is <c>absolute</c> and upstream's default is
    /// <c>relative</c>.</b> A caller reading a tool result is a model, not
    /// a process with a working directory, so a relative pointer names
    /// nothing it can resolve.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheChildHonoursFilePathsAndHandsBackAbsoluteWhereUpstreamDefaultsToRelative()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SessionRun.SharedAsync();
        var resolved = ResolvedConfig(run);

        await Assert.That((string?)Follow(resolved, "filePaths"))
            .IsEqualTo(BrowserConfiguration.FilePaths)
            .Because("the generated config writes filePaths and the child has to hand it back, or every artifact pointer in every tool result is relative to a directory the model does not have");

        await Assert.That(BrowserConfiguration.FilePaths).IsEqualTo("absolute");
    }

    /// <summary>
    /// Upstream's workspace guardrail is switched on <b>explicitly</b> in every
    /// config this product generates, with no argument that can turn it off.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>Inverted 2026-08-26 (previously
    /// <c>EveryGeneratedConfigLiftsUpstreamsWorkspaceGuardrail</c>, requiring
    /// <see langword="true"/> everywhere on the maintainer's 2026-08-20 answer
    /// of "a always").</b> The guardrail is BrowserAI's containment now.
    /// BrowserAI's own <c>filename</c> gate is deleted -- nothing validates,
    /// rewrites or bounds a caller's path any more -- so upstream's file-access
    /// roots are the only thing left between a caller's string and the
    /// filesystem, and a config that lifted them would leave nothing at all.
    /// </para>
    /// <para>
    /// <b>Written, not merely omitted, and that is the assertion.</b>
    /// <see langword="false"/> is upstream's default, so leaving the key out
    /// produces the same behaviour and says nothing about whether anybody chose
    /// it -- and <see cref="EveryGeneratedOpinionComesBackFromTheChild"/> can
    /// only prove the child honoured an opinion the file actually carries. An
    /// absent key is therefore a failure here exactly as a <see langword="true"/>
    /// one is, which is the both-directions half.
    /// </para>
    /// <para>
    /// <b>What it costs is stated where a reader meets it:</b> <c>file:</c>
    /// navigation is refused outright and <c>browser_file_upload</c> can no
    /// longer reach a file outside the session's output directory. That trade is
    /// the maintainer's, taken knowingly -- see <c>BrowserConfiguration</c>.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryGeneratedConfigKeepsUpstreamsFileAccessRootsAndSaysSoExplicitly()
    {
        var refused = new List<string>();

        foreach (var browser in ProvisionedBrowsers.Families)
        {
            // ⚠️ Both headednesses, not both modes, 2026-08-20. Session
            // modes are gone; what a session's config still varies on is the
            // window, and it varies per RUN, not per directory.
            foreach (var headed in new[] { false, true })
            {
                var config = BrowserConfiguration.ForSession(
                    SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), "unrestricted-file-access")),
                    headed,
                    browser,
                    transcript: false,
                    RunOptions.Default);

                check($"{browser}/headed={headed}", config);
            }
        }

        // ⚠️ The run's own child's config was one more case until 2026-10-08, when
        // that child was deleted with the tool list compiled into the binary.

        await Assert.That(string.Join(Environment.NewLine, refused)).IsEmpty();

        void check(string what, GeneratedConfig config)
        {
            var opinion = config.Opinions
                .FirstOrDefault(entry => string.Equals(entry.Path, BrowserConfiguration.AllowUnrestrictedFileAccessKey, StringComparison.Ordinal));

            if (opinion is null)
            {
                refused.Add($"{what}: '{BrowserConfiguration.AllowUnrestrictedFileAccessKey}' is not written at all. Upstream's default is false and the behaviour would be the same, but nothing then says BrowserAI chose it and the round trip has no opinion to read back -- an omission is not a decision");
                return;
            }

            if (opinion.Value.ToJsonString() is not "false")
            {
                refused.Add($"{what}: '{BrowserConfiguration.AllowUnrestrictedFileAccessKey}' was written {opinion.Value.ToJsonString()} rather than false, which lifts the only containment left now that BrowserAI's own filename gate is gone");
            }
        }
    }

    [Test]
    public async Task NothingCanReplaceTheCapabilityListOnTheWayIn()
    {
        // `--caps` and PLAYWRIGHT_MCP_CAPS both REPLACE the config file's
        // capability list instead of merging with it, so either one silently
        // shrinks the tool surface with no error anywhere. The flag is never
        // built and the variable is refused by name -- absent because it is
        // refused, not absent because nobody added it.
        await Assert.That(ChildEnvironment.Refused.Contains("PLAYWRIGHT_MCP_CAPS")).IsTrue();
        await Assert.That(ChildEnvironment.Build().ContainsKey("PLAYWRIGHT_MCP_CAPS")).IsFalse();

        var offenders = new List<string>();

        foreach (var file in RepositoryLayout.ProductSourceFiles)
        {
            var code = await RepositoryLayout.ReadCodeAsync(file);

            if (code.Contains("\"--caps\"", StringComparison.Ordinal))
            {
                offenders.Add(Path.GetRelativePath(RepositoryLayout.Root.FullName, file.FullName));
            }
        }

        await Assert.That(string.Join(", ", offenders)).IsEmpty();
    }

    /// <summary>
    /// The config the product generated for the run's first session, rebuilt from
    /// the same generator with the same arguments.
    /// </summary>
    private static GeneratedConfig Expected(SessionRun run, string? hiddenUserAgent = null) =>
        BrowserConfiguration.ForSession(
            SessionPath.For(Path.Combine(run.Root, "alpha")),
            headed: false,
            SessionManager.DefaultBrowser,
            transcript: false,
            RunOptions.Default,
            hiddenUserAgent);

    /// <summary>The child's own merged config, as <c>browser_get_config</c> reported it.</summary>
    /// <remarks>
    /// The tool's own body is <c>JSON.stringify(context.config, null, 2)</c>, but
    /// upstream's response builder wraps every text section in a
    /// <c>### &lt;title&gt;</c> heading before it reaches the wire, so the answer
    /// is Markdown with JSON inside it. Sliced from the first brace to the last
    /// and not parsed as a whole -- a heading cannot contain one.
    /// </remarks>
    private static JsonObject ResolvedConfig(SessionRun run)
    {
        var text = run.Text("getConfig");
        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}', StringComparison.Ordinal);

        return (start >= 0 && end > start
            ? JsonNode.Parse(text[start..(end + 1)])?.AsObject()
            : null)
            ?? throw new InvalidOperationException($"browser_get_config returned no JSON object: {text}");
    }

    private static JsonNode? Follow(JsonObject root, string path)
    {
        JsonNode? node = root;

        foreach (var segment in path.Split('.'))
        {
            node = (node as JsonObject)?[segment];

            if (node is null)
            {
                return null;
            }
        }

        return node;
    }
}
