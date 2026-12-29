// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>Which browser really runs, and that nothing runs when BrowserAI's own is missing.</summary>
/// <remarks>
/// Without a channel in the config, Playwright starts <c>chromium-headless-shell</c> for a
/// hidden browser, which BrowserAI never downloads. And with an empty browsers folder and no
/// browser named in the config, it starts the user's own Google Chrome, so a missing one would
/// go unseen.
/// </remarks>
internal sealed class HeadlessBinaryTests
{
    [Test]
    [Property("Ring", "Program")]
    public async Task TheResolvedBrowserIsOurChromiumAndNotTheHeadlessShell()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var run = await SliceRun.SharedAsync();
        var browser = run.BrowserProcess(BrowserAiPaths.BrowsersDirectory);

        // The exact revision the payload names, because one left by an earlier version lies under
        // the same folder.
        await Assert.That(browser.ImagePath).IsEqualTo(BrowserAiPaths.ExpectedChromiumExecutable, StringComparison.OrdinalIgnoreCase);

        // Hidden, which is the case where Playwright would take the shell.
        await Assert.That(browser.CommandLine).Contains("--headless");

        // From the browser's own command line and not from the config. Chromium can use another
        // profile than the one it was given, for example by a UserDataDir policy on the machine,
        // while the config still names ours.
        await Assert.That(browser.CommandLine)
            .Contains(Path.Combine(run.SessionDirectory, SessionLayout.ProfileFolderName));

        // The shell is not there at all, so a lost channel fails at once.
        await Assert.That(Directory.Exists(BrowserAiPaths.HeadlessShellDirectory)).IsFalse();
    }

    [Test]
    public async Task AnEmptyBrowsersDirectoryFailsRatherThanFallingBackToSystemChrome()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var scratch = await ScratchDirectory.CreateAsync("empty-browsers-root");

        var browsers = Path.Combine(scratch.Path, "browsers");
        var work = Path.Combine(scratch.Path, "work");
        _ = Directory.CreateDirectory(browsers);
        _ = Directory.CreateDirectory(work);

        // The product's own config and launch options, with only the browsers folder changed, so
        // that a change in BrowserConfiguration reaches this test.
        var options = await ChildLaunch.CreateAsync(
            RepositoryPayload.Layout,
            browsers,
            work,
            Path.Combine(work, "playwright-mcp.config.json"),

            BrowserConfiguration.ForSession(SessionPath.For(Path.Combine(scratch.Path, "session")), headed: false, BrowserConfiguration.BrowserName, transcript: false, RunOptions.Default));

        await using var client = await RawStdioClient.StartAsync(
            options.Command,
            options.Arguments,
            options.WorkingDirectory,
            options.Environment);

        // These two succeed without a browser, so they prove nothing about it.
        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);
        var tools = await client.RoundTripAsync("tools/list", new JsonObject());
        await Assert.That(tools["tools"]!.AsArray().Count).IsGreaterThan(0);

        var navigate = await client.EnvelopeAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = SliceRun.TargetUrl },
        });

        var failed = navigate.ContainsKey("error")
            || (bool?)navigate["result"]?["isError"] is true;

        await Assert.That(failed).IsTrue();

        // It failed for the right reason: Playwright did not find our browser.
        var report = navigate.ToJsonString();
        await Assert.That(report).Contains("chrome-for-testing");
    }
}
