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
/// Every setting BrowserAI writes into the child's configuration comes back from the running child. Playwright
/// reads that file with a bare <c>JSON.parse</c> and drops a key it does not know without a word.
/// </summary>
/// <remarks>
/// Two halves. One walks every key of the generated file, which finds a key the child drops. The other holds a
/// written list of keys the file must have, which finds a key the generator stops writing: that one would
/// vanish from both sides of the first comparison.
/// </remarks>
internal sealed class ConfigRoundTripTests
{
    [Test]
    [Property("Ring", "Browser")]
    public async Task EveryGeneratedOpinionComesBackFromTheChild()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SessionRun.SharedAsync();
        var resolved = ResolvedConfig(run);
        var missing = new List<string>();

        // A hidden Chromium carries the user agent of a window, which the server reads off the installed browser.
        // It is asked the same way here; with no browser installed both sides have the expected one.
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

    /// <summary>About the generator alone, so it needs no published binary and no process.</summary>
    [Test]
    public async Task TheGeneratorStillWritesEveryKeyASessionDependsOn()
    {
        // Both families, because they need different keys: Chromium the channel, and Firefox the preference that
        // keeps a Windows restart from bringing its browser back.
        //
        // And each in this machine's own time zone and in another one. A Firefox session in the machine's own
        // zone is started without the zone's key, and only that one may miss it.
        //
        // The machine's zone is read once, so that somebody who changes it meanwhile changes neither side.
        var machine = BrowserConfiguration.HostTimeZone;
        var here = RunOptions.Default with { TimeZone = machine };
        var elsewhere = RunOptions.Default with { TimeZone = machine is "Asia/Tokyo" ? "Europe/London" : "Asia/Tokyo" };

        // On a machine whose monitor is larger than the page, where the screen's keys are required as well.
        var look = new WindowsLook(new ViewportSize(3840, 2160), Dark: true);

        foreach (var (browser, run) in ProvisionedBrowsers.Families.SelectMany(family => new[] { (family, here), (family, elsewhere) }))
        {
            var config = BrowserConfiguration.ForSession(
                SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), "generator-shape")),
                headed: false,
                browser,
                transcript: true,
                run,
                machineTimeZone: machine,
                look: look);

            var written = config.Opinions
                .Select(opinion => opinion.Path)
                .ToHashSet(StringComparer.Ordinal);

            // The list is written down and not derived, because a derived list shrinks together with a deletion.
            var dropped = BrowserConfiguration.RequiredSessionOpinions(browser, run.TimeZone, machine, look.Monitor)
                .Where(path => !written.Contains(path))
                .ToList();

            await Assert.That(string.Join(", ", dropped)).IsEmpty();
        }
    }

    /// <summary>
    /// The restore of the tabs is a launch option that nothing else in BrowserAI drives. Without one of these keys
    /// every other test passes, while a resume comes back on a blank page, a kill takes a write that sat in memory
    /// for five seconds more, or a window closes after an hour without a call.
    /// </summary>
    /// <remarks>
    /// About the generator alone. That the child honours the keys is held by
    /// <see cref="EveryGeneratedOpinionComesBackFromTheChild"/>, and that the tabs return by <c>SessionCloseTests</c>.
    /// </remarks>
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

        // Without it a Chromium that was killed and not closed restores no tab at its next launch.
        await Assert.That(arguments).Contains("--hide-crash-restore-bubble");

        // Chromium leaves out Playwright's blank page and the switch that lets every page open windows. Firefox
        // keeps the blank page: its launch waits for that page, where it could wait forever for a restored tab that
        // shows an error page, because such a tab never loads.
        await Assert.That(string.Join(",", chromium["browser"]!["launchOptions"]!["ignoreDefaultArgs"]!.AsArray().Select(node => (string?)node)))
            .IsEqualTo($"{BrowserConfiguration.DefaultPageArgument},{BrowserConfiguration.PopupsAllowedSwitch}");
        await Assert.That(firefox["browser"]!["launchOptions"]!["ignoreDefaultArgs"]!.AsArray().Count).IsEqualTo(0);

        var preferences = firefox["browser"]!["launchOptions"]!["firefoxUserPrefs"]!;

        await Assert.That((bool?)preferences["browser.sessionstore.resume_session_once"]).IsTrue();
        await Assert.That((bool?)preferences["browser.sessionstore.restore_on_demand"]).IsFalse();
        await Assert.That((bool?)preferences["browser.sessionstore.restore_tabs_lazily"]).IsFalse();

        // Playwright's own idle timeout is off for every launch. An agent may set a session's idle time longer
        // than Playwright's hour or to never, and calls that Playwright does not receive restart only BrowserAI's
        // countdown.
        await Assert.That((int?)chromium["timeouts"]!["idle"]).IsEqualTo(0);
        await Assert.That((int?)firefox["timeouts"]!["idle"]).IsEqualTo(0);
        await Assert.That((int?)headed["timeouts"]!["idle"]).IsEqualTo(0);
    }

    [Test]
    [Property("Ring", "Browser")]
    public async Task TheChildResolvesOurChannelAndOurProfileRatherThanADefault()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SessionRun.SharedAsync();
        var resolved = ResolvedConfig(run);
        var session = Path.Combine(run.Root, "alpha");

        // The channel as the child reports it, which the process list cannot tell: Playwright picks the
        // person's own Google Chrome when browserName is absent, and drops the channel for another browserName
        // than chromium.
        await Assert.That((string?)Follow(resolved, "browser.launchOptions.channel")).IsEqualTo(BrowserConfiguration.Channel);
        await Assert.That((string?)Follow(resolved, "browser.browserName")).IsEqualTo(BrowserConfiguration.BrowserName);

        // The profile is inside the session's folder and not in %LOCALAPPDATA%\ms-playwright-mcp.
        await Assert.That((string?)Follow(resolved, "browser.userDataDir"))
            .IsEqualTo(Path.Combine(session, SessionLayout.ProfileFolderName));

        await Assert.That((string?)Follow(resolved, "outputDir"))
            .IsEqualTo(Path.Combine(session, SessionLayout.OutputFolderName));

        // The capabilities replace a list and are not merged into it, so an intact one also shows that nothing on
        // the way in wiped it.
        await Assert.That(Follow(resolved, "capabilities")?.ToJsonString())
            .IsEqualTo(new JsonArray([.. BrowserConfiguration.GrantedCapabilities.Select(capability => (JsonNode)capability)]).ToJsonString());

        // The browser really used that folder.
        await Assert.That(run.ProfileWasUsed).IsTrue();
    }

    /// <summary>
    /// The reader of a tool result is a model without a working directory, so a relative path names nothing it can
    /// open. Playwright's default is <c>relative</c>. The key has a test of its own, because a generator that
    /// stopped writing it would leave the walk above green.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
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
    /// Playwright's file-access roots are the only limit between a path an agent gives and the file system, because
    /// BrowserAI does not check such a path itself. The key has to be written although <see langword="false"/> is
    /// Playwright's default: only a written key comes back from the child to be checked.
    /// </summary>
    /// <remarks>
    /// The price is that <c>file:</c> addresses are refused and that <c>browser_file_upload</c> reaches only files in
    /// the session's output folder.
    /// </remarks>
    [Test]
    public async Task EveryGeneratedConfigKeepsUpstreamsFileAccessRootsAndSaysSoExplicitly()
    {
        var refused = new List<string>();

        foreach (var browser in ProvisionedBrowsers.Families)
        {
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
        // --caps and PLAYWRIGHT_MCP_CAPS both replace the capability list of the configuration file, so either
        // one takes tools away without an error anywhere.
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

    /// <summary>The configuration of the run's first session, made again by the same generator with the same arguments.</summary>
    private static GeneratedConfig Expected(SessionRun run, string? hiddenUserAgent = null) =>
        BrowserConfiguration.ForSession(
            SessionPath.For(Path.Combine(run.Root, "alpha")),
            headed: false,
            SessionManager.DefaultBrowser,
            transcript: false,
            RunOptions.Default,
            hiddenUserAgent);

    /// <summary>
    /// The child's own merged configuration, as <c>browser_get_config</c> reports it. Playwright puts a Markdown
    /// heading above the JSON, so this takes the text from the first brace to the last.
    /// </summary>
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
