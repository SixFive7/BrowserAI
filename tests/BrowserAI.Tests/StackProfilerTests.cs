// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A Chromium session's browser starts without Chromium's stack sampling profiler, which can crash the whole
/// browser: its stack walk ended Chrome for Testing 155 with 0xC0000005 inside Windows' unwinder.
/// </summary>
/// <remarks>
/// <para>
/// BrowserAI does nothing for this itself. <c>playwright-core</c> passes <c>--disable-stack-profiler</c> since
/// 1.66.0-alpha-2026-11-09 (microsoft/playwright#43364), and Chrome for Testing 158 starts no such profiler of
/// its own (Chromium CL 8573923). A new version that loses both gives no error, so the test looks for the
/// profiler's thread and not for the switch. How to check it by hand is in
/// <c>internals/kb/playwright/configuration.md</c>.
/// </para>
/// <para>
/// Chromium starts that thread as soon as its thread pool exists, so it is there before the first page loads.
/// </para>
/// </remarks>
internal sealed class StackProfilerTests
{
    /// <summary>The name that Chromium gives the profiler's thread.</summary>
    private const string ProfilerThread = "StackSamplingProfiler";

    /// <summary>
    /// The name of the browser's main thread. Finding it shows that the names were read at all.
    /// </summary>
    private const string MainThread = "CrBrowserMain";

    [Test]
    public async Task AgainstARealChromiumASessionsBrowserStartsNoStackSamplingProfiler()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "real-profiler");

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose browser's threads the suite reads",
            ["browser"] = ProvisionedBrowsers.Chromium,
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
            ["url"] = "data:text/html,<p>threads</p>",
        });

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));

        var child = sessions.RealSessionChildren.Single();
        var executable = Path.Combine(BrowserAiPaths.BrowsersDirectory, $"chromium-{BrowserAiPaths.ChromiumRevision}", ProvisionedBrowsers.ExecutableWithin(ProvisionedBrowsers.Chromium)!);

        using var browser = BrowserProcesses.HoldTheEarliest(child.JobProcessIds(), executable)
            ?? throw new InvalidOperationException($"No process in the session's job runs '{executable}'.");

        var threads = ThreadDescriptions.Of(browser.ProcessId);
        var named = string.Join(", ", threads.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

        await Assert.That(threads).Contains(MainThread).Because($"the browser's threads read as: {named}");
        await Assert.That(threads).DoesNotContain(ProfilerThread).Because($"the browser's threads read as: {named}");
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
