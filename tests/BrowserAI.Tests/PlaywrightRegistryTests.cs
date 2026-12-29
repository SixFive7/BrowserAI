// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A browser a session opens is not listed in Playwright's own registry of browsers, where
/// another program could find it and attach to it.
/// </summary>
/// <remarks>
/// <para>
/// The registry has one file per browser under <c>%LOCALAPPDATA%\ms-playwright\b</c>, which names the
/// pipe to attach to. <c>@playwright/mcp</c> 0.0.88 writes one only when it is asked to bind the
/// browser, by <c>--bind</c>, <c>PLAYWRIGHT_MCP_BIND</c> or <c>browser.bind</c>, and BrowserAI asks
/// for none of them.
/// </para>
/// <para>
/// The real directory is read, because nothing that moves it reaches a session's child. Only
/// a file that names the session's own profile counts, and nothing here writes there.
/// </para>
/// </remarks>
internal sealed class PlaywrightRegistryTests
{
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task ABrowserASessionOpensIsNotListedInPlaywrightsRegistry(string browser)
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        if (browser is ProvisionedBrowsers.Firefox)
        {
            await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        }
        else
        {
            await SuiteEnvironment.RequireProvisionedChromiumAsync();
        }

        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync($"unlisted-{browser}");

        var registry = RegistryDirectory();
        var before = FilesIn(registry);

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var session = Path.Combine(scratch.Path, "unlisted");

        var opened = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite checking that a session's browser is not listed in Playwright's registry",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        // Playwright starts the browser at its first use, and a version that binds writes its file before
        // that first call is answered.
        var navigated = await CallAsync(client, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite starting the session's browser",
        });

        await Assert.That((bool?)navigated["isError"]).IsNotEqualTo(true).Because(TextOf(navigated));

        var during = FilesIn(registry);
        var naming = await DescriptorsNamingAsync(registry, session);

        var said = string.Create(
            CultureInfo.InvariantCulture,
            $"{browser}: {before} file(s) in '{registry}' before the session's browser started, {during} while it was up, and {naming.Count} of them naming the session's profile{(naming.Count is 0 ? string.Empty : ": " + string.Join(", ", naming))}");

        await (TestContext.Current?.OutputWriter.WriteLineAsync(said) ?? Task.CompletedTask);

        // The browser is closed before the verdict, so that a failure leaves none running.
        var destroyed = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = session,
            [SessionToolSurface.WhyParameter] = "the suite ending the session it checked",
        });

        await DestroyAnswer.AccountsForWhatItLeftAsync(TextOf(destroyed), (bool?)destroyed["isError"], session);

        await Assert.That(naming.Count)
            .IsEqualTo(0)
            .Because($"a browser BrowserAI starts should not be listed where another program can attach to it, and {said}");
    }

    /// <summary>The registry's directory, as <c>playwright-core</c>'s <c>registryDirectory()</c> computes it on Windows.</summary>
    private static string RegistryDirectory() =>
        Path.Combine(
            Environment.GetEnvironmentVariable("LOCALAPPDATA")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local"),
            "ms-playwright",
            "b");

    private static int FilesIn(string registry) =>
        Directory.Exists(registry) ? Directory.EnumerateFiles(registry).Count() : 0;

    /// <summary>The files in the registry whose profile is inside one session's folder.</summary>
    private static async Task<List<string>> DescriptorsNamingAsync(string registry, string session)
    {
        var naming = new List<string>();

        if (!Directory.Exists(registry))
        {
            return naming;
        }

        foreach (var file in Directory.EnumerateFiles(registry))
        {
            JsonNode? descriptor;

            try
            {
                descriptor = JsonNode.Parse(await File.ReadAllTextAsync(file));
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                // Another program's file, being written or removed while this reads. A session's own is
                // whole by now.
                continue;
            }

            var profile = (string?)descriptor?["browser"]?["userDataDir"];

            if (profile is not null && profile.StartsWith(session, StringComparison.OrdinalIgnoreCase))
            {
                naming.Add(file);
            }
        }

        return naming;
    }

    private static async Task<JsonObject> CallAsync(RawStdioClient client, string tool, JsonObject arguments) =>
        await client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

    private static string TextOf(JsonObject answer) =>
        string.Join(
            "\n",
            (answer["content"]?.AsArray() ?? [])
                .Where(block => (string?)block!["type"] == "text")
                .Select(block => (string?)block!["text"] ?? string.Empty));
}
