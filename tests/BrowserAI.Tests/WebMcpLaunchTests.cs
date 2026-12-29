// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A Chromium session's browser runs WebMCP, and every feature that Playwright's own <c>--enable-features</c>
/// names is still on beside it.
/// </summary>
/// <remarks>
/// <c>playwright-core</c> (1.66.0-alpha-2026-11-09) lists a page's tools only for a browser whose launch arguments
/// turn WebMCP on, and answers any other with an empty list. Chromium 158 keeps only the last
/// <c>--enable-features</c> on a command line, so <see cref="BrowserConfiguration.WebMcpFeatureSwitch"/> has to
/// repeat Playwright's own features. These tests notice when that copy is out of date: one reads Playwright's list
/// in the payload, the other asks a real browser which features it runs.
/// </remarks>
internal sealed partial class WebMcpLaunchTests
{
    /// <summary>The feature added to a copy of the bundle, which has to be reported as missing.</summary>
    private static readonly string[] AddedLater = ["SomeFeaturePlaywrightAddedLater"];

    /// <summary>Features BrowserAI's switch has.</summary>
    private static readonly string[] AlreadyCarried = ["WebMCP", "CDPScreenshotNewSurface"];

    /// <summary>What the session's child runs to read the features.</summary>
    /// <remarks>
    /// <c>Browser.getBrowserCommandLine</c> answers only a browser started with <c>--enable-automation</c>. The running
    /// features come from <c>chrome://version</c>, because <c>SystemInfo.getFeatureState</c> does not know these three.
    /// The answer is one line without a quote in it, because the child puts a returned string in quotes.
    /// </remarks>
    private const string ReadFeatures =
        "async (page) => { const s = await page.context().browser().newBrowserCDPSession(); "
        + "const { arguments: args } = await s.send('Browser.getBrowserCommandLine'); "
        + "const named = [...new Set(args.filter((a) => a.startsWith('--enable-features=')).flatMap((a) => a.slice('--enable-features='.length).split(',')).filter(Boolean))]; "
        + "const version = await page.context().newPage(); await version.goto('chrome://version/?show-variations-cmd'); "
        + "const text = await version.evaluate(() => document.getElementById('variations-cmd').textContent); await version.close(); "
        + "const m = text.match(/--enable-features=\"?([^\" ]*)/); const on = m ? m[1].split(',').map((f) => f.split('<')[0]) : []; "
        + "const off = named.filter((f) => !on.includes(f)); "
        + "return 'FEATURES named=' + named.join(',') + ' running=' + on.join(',') + ' off=' + off.join(',') + ' END'; }";

    [Test]
    public async Task EveryFeaturePlaywrightsOwnSwitchEnablesIsInBrowserAisWebMcpSwitch()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var bundle = await File.ReadAllTextAsync(Path.Combine(
            RepositoryPayload.Layout.Root,
            "mcp",
            "node_modules",
            "playwright-core",
            "lib",
            "coreBundle.js"));

        var playwrights = PlaywrightsEnabledFeatures(bundle);

        await Assert.That(playwrights.Count).IsGreaterThan(0).Because("the payload's chromiumSwitches named no --enable-features list, so this arm read nothing");
        await Assert.That(string.Join(", ", MissingFromBrowserAisSwitch(playwrights))).IsEmpty();

        // A feature that Playwright adds is caught, and a feature BrowserAI already has is not.
        var doctored = bundle.Replace("enabledFeatures = () => [", "enabledFeatures = () => [\n      \"SomeFeaturePlaywrightAddedLater\",", StringComparison.Ordinal);

        await Assert.That(MissingFromBrowserAisSwitch(PlaywrightsEnabledFeatures(doctored))).IsEquivalentTo(AddedLater);
        await Assert.That(MissingFromBrowserAisSwitch(AlreadyCarried)).IsEmpty();
    }

    [Test]
    [Property("Ring", "Browser")]
    public async Task AgainstARealChromiumASessionsBrowserRunsWebMcpBesidePlaywrightsOwnFeatures()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);

        // The features are read with a script beside the page.
        await sessions.OwnCode.SwitchAsync(on: true);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "real-webmcp");

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose browser's features the suite reads",
            ["browser"] = ProvisionedBrowsers.Chromium,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var read = await CallAsync(rig, "browser_run_code_unsafe", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite reading which features the session's browser runs",
            ["code"] = ReadFeatures,
        });

        var text = TextOf(read);
        await Assert.That((bool?)read["isError"]).IsNotEqualTo(true).Because(text);

        var line = Answer().Match(text);
        await Assert.That(line.Success).IsTrue().Because(text);

        var named = line.Groups["named"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var running = line.Groups["running"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries);

        await Assert.That(running).Contains("WebMCP").Because(line.Value);
        await Assert.That(named.Length).IsGreaterThan(1).Because(line.Value);
        await Assert.That(line.Groups["off"].Value).IsEmpty().Because(line.Value);
    }

    /// <summary>The features the payload's own list of Chromium switches enables.</summary>
    private static List<string> PlaywrightsEnabledFeatures(string bundle)
    {
        var block = EnabledFeaturesBlock().Match(bundle);

        return block.Success
            ? [.. StringLiteral().Matches(block.Groups["body"].Value).Select(literal => literal.Groups[1].Value).Where(name => name.Length > 0)]
            : [];
    }

    /// <summary>The features BrowserAI's switch does not have, in order.</summary>
    private static List<string> MissingFromBrowserAisSwitch(IEnumerable<string> features)
    {
        var carried = BrowserConfiguration.WebMcpFeatureSwitch["--enable-features=".Length..].Split(',');

        return [.. features.Where(feature => !carried.Contains(feature, StringComparer.Ordinal))];
    }

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));

    [GeneratedRegex(@"FEATURES named=(?<named>\S*) running=(?<running>\S*) off=(?<off>\S*) END")]
    private static partial Regex Answer();

    [GeneratedRegex(@"enabledFeatures = \(\) => \[(?<body>.*?)\]\.filter\(Boolean\)", RegexOptions.Singleline)]
    private static partial Regex EnabledFeaturesBlock();

    [GeneratedRegex("\"([^\"]*)\"")]
    private static partial Regex StringLiteral();
}
