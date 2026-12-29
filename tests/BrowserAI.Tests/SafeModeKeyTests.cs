// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A Firefox session's browser starts with its safe-mode key switched off.
/// </summary>
/// <remarks>
/// On Windows a Firefox that starts while Shift is held enters safe mode, and then never answers
/// Playwright's launch, unless <c>MOZ_DISABLE_SAFE_MODE_KEY</c> is in its environment. Playwright
/// 1.66 sets the variable itself and 1.64 did not, so BrowserAI does not set it. The test reads the
/// environment of the session's real Firefox process, so it fails on the day Playwright stops
/// setting it. <c>SafeModeWatch</c> covers safe mode by any other route.
/// </remarks>
internal sealed class SafeModeKeyTests
{
    /// <summary>The entry the test looks for.</summary>
    private const string KeySwitchedOff = "MOZ_DISABLE_SAFE_MODE_KEY=1";

    /// <summary>An entry BrowserAI hands every child, which shows that the reading worked.</summary>
    private const string BrowsersPathPrefix = "PLAYWRIGHT_BROWSERS_PATH=";

    [Test]
    [Property("Ring", "Browser")]
    public async Task AgainstARealFirefoxASessionsBrowserStartsWithItsSafeModeKeySwitchedOff()
    {
        await SuiteEnvironment.RequireProvisionedFirefoxAsync();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "real-safe-mode-key");

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose Firefox's environment the suite reads",
            ["browser"] = ProvisionedBrowsers.Firefox,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var navigated = await CallAsync(rig, "browser_navigate", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite starting the session's browser",
            ["url"] = "data:text/html,<p>environment</p>",
        });

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));

        var child = sessions.RealSessionChildren.Single();

        using var browser = BrowserProcesses.HoldStartedBy(child.Job!, child.ProcessId!.Value, BrowserAiPaths.FirefoxExecutable)
            ?? throw new InvalidOperationException($"No process in the session's job runs '{BrowserAiPaths.FirefoxExecutable}'.");

        var environment = ProcessEnvironment.Of(browser.ProcessId);
        var read = string.Join(", ", environment.Select(entry => entry.Split('=', 2)[0]).Order(StringComparer.OrdinalIgnoreCase));

        await Assert.That(environment.Any(entry => entry.StartsWith(BrowsersPathPrefix, StringComparison.OrdinalIgnoreCase))).IsTrue().Because($"the browser's environment read as: {read}");
        await Assert.That(environment).Contains(KeySwitchedOff).Because($"the browser's environment read as: {read}");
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
}
