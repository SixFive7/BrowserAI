// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The arguments of one run, and the settings that are the same for every session, as they reach the
/// config the child is started with.
/// </summary>
/// <remarks>
/// The tests read the generated config and not the tool schema, because a parameter that a model
/// sees and the product ignores is what they are for. That the child honours each key is
/// <c>ConfigRoundTripTests</c>' to prove.
/// </remarks>
internal sealed partial class RunOptionTests
{
    [Test]
    public async Task TheDefaultViewportIsTheOneMeasuredAgainstTheImageCap()
    {
        var opinions = await OpinionsOfAsync(RunOptions.Default);

        await Assert.That(opinions["browser.contextOptions.viewport.width"]).IsEqualTo("1920");
        await Assert.That(opinions["browser.contextOptions.viewport.height"]).IsEqualTo("1080");

        // The product's own constant agrees, so the description a model reads and the config a browser
        // gets cannot drift apart.
        await Assert.That(BrowserConfiguration.DefaultViewport.ToString()).IsEqualTo("1920x1080");
    }

    [Test]
    [Arguments("1280x720", 1280, 720)]
    [Arguments("2560x1440", 2560, 1440)]
    [Arguments(" 800 x 600 ", 800, 600)]
    [Arguments("1920", 0, 0)]
    [Arguments("1920x", 0, 0)]
    [Arguments("0x0", 0, 0)]
    [Arguments("100x100", 0, 0)]
    [Arguments("8000x1080", 0, 0)]
    [Arguments("-1920x-1080", 0, 0)]
    [Arguments("1920x1080x720", 0, 0)]
    public async Task AViewportIsParsedOrRefusedAndNeverRounded(string written, int width, int height)
    {
        var parsed = ViewportSize.TryParse(written, out var size);

        if (width is 0)
        {
            // Refused and not clamped: a server that silently used the default would answer every later
            // question about the page at a size nobody chose.
            await Assert.That(parsed).IsFalse();
            return;
        }

        await Assert.That(parsed).IsTrue();
        await Assert.That(size.Width).IsEqualTo(width);
        await Assert.That(size.Height).IsEqualTo(height);
    }

    [Test]
    public async Task LocaleAndTimeZoneComeFromTheHostAndAnArgumentOverridesThem()
    {
        var host = await OpinionsOfAsync(RunOptions.Default);

        await Assert.That(host["browser.contextOptions.locale"]).IsEqualTo($"\"{BrowserConfiguration.HostLocale}\"");

        // The host's locale is the machine's own, so it is compared with the framework.
        await Assert.That(BrowserConfiguration.HostLocale)
            .IsEqualTo(System.Globalization.CultureInfo.CurrentCulture.Name);

        // Playwright accepts IANA names only. On a host whose Windows name cannot be converted the
        // key is left out: a Windows name would fail the launch.
        if (BrowserConfiguration.HostTimeZone is { } zone)
        {
            await Assert.That(host["browser.contextOptions.timezoneId"]).IsEqualTo($"\"{zone}\"");
            await Assert.That(zone).Contains("/");
            await Assert.That(zone).DoesNotContain("Standard Time");
        }
        else
        {
            await Assert.That(host.ContainsKey("browser.contextOptions.timezoneId")).IsFalse();
        }

        var overridden = await OpinionsOfAsync(RunOptions.Default with { Locale = "de-DE", TimeZone = "America/New_York" });

        await Assert.That(overridden["browser.contextOptions.locale"]).IsEqualTo("\"de-DE\"");
        await Assert.That(overridden["browser.contextOptions.timezoneId"]).IsEqualTo("\"America/New_York\"");
    }

    [Test]
    public async Task TlsErrorsAreNotIgnoredUnlessAskedFor()
    {
        await Assert.That((await OpinionsOfAsync(RunOptions.Default))["browser.contextOptions.ignoreHTTPSErrors"]).IsEqualTo("false");

        await Assert.That((await OpinionsOfAsync(RunOptions.Default with { IgnoreHttpsErrors = true }))["browser.contextOptions.ignoreHTTPSErrors"])
            .IsEqualTo("true");
    }

    /// <summary>
    /// Network capture writes a HAR and blocks service workers. The two belong together: a request
    /// that a worker answers from its cache never reaches the layer the HAR is written from, so without
    /// the block the capture is silently incomplete.
    /// </summary>
    [Test]
    public async Task NetworkCaptureWritesAHarAndBlocksServiceWorkers()
    {
        var off = await OpinionsOfAsync(RunOptions.Default);

        await Assert.That(off.Keys.Any(key => key.Contains("recordHar", StringComparison.Ordinal))).IsFalse();
        await Assert.That(off.ContainsKey("browser.contextOptions.serviceWorkers")).IsFalse();

        var on = await OpinionsOfAsync(RunOptions.Default with { CaptureNetwork = true });

        await Assert.That(on["browser.contextOptions.serviceWorkers"]).IsEqualTo("\"block\"");
        await Assert.That(on["browser.contextOptions.recordHar.mode"]).IsEqualTo("\"full\"");
        await Assert.That(on["browser.contextOptions.recordHar.content"]).IsEqualTo("\"embed\"");
    }

    /// <summary>
    /// The description of <c>captureNetwork</c> says that a browser that is killed loses the archive.
    /// Playwright writes it only when the browser context closes
    /// (<c>internals/facts/playwright-files.md</c>).
    /// </summary>
    [Test]
    public async Task TheNetworkCaptureDescriptionSaysAKilledBrowserLosesTheArchive()
    {
        var surface = SessionToolSurface.Rewrite(new JsonObject { ["tools"] = new JsonArray() }, RepositoryVerdicts.Committed);

        foreach (var tool in (string[])[SessionToolSurface.Init, SessionToolSurface.Resume])
        {
            var description = (string)surface["tools"]!.AsArray()
                .Single(entry => (string?)entry!["name"] == tool)!["inputSchema"]!["properties"]!["captureNetwork"]!["description"]!;

            await Assert.That(description).Contains("only when the browser closes properly, so a browser that is killed loses what it recorded");
        }
    }

    /// <summary>
    /// Every launch gets an archive file of its own at the root of the output folder. Playwright
    /// truncates the path it is given, so a name that was used before would destroy an earlier run's
    /// capture when a session is resumed.
    /// </summary>
    [Test]
    public async Task EveryLaunchGetsItsOwnArchiveFilenameAtTheOutputRoot()
    {
        var session = SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), $"har-{Guid.NewGuid():N}"));

        var config = BrowserConfiguration.ForSession(
            session,
            headed: false,
            SessionManager.DefaultBrowser,
            transcript: false,
            RunOptions.Default with { CaptureNetwork = true });

        await Assert.That(config.HarPath).IsNotNull();

        // The output folder itself, not a folder under it.
        await Assert.That(Path.GetDirectoryName(config.HarPath!))
            .IsEqualTo(Path.Combine(session.FullPath, SessionLayout.OutputFolderName));

        await Assert.That(TimestampedArchive().IsMatch(Path.GetFileName(config.HarPath!))).IsTrue();

        // Also when the clock shows the same moment again, as it does when summer time ends.
        var moment = DateTimeOffset.Now;

        await Assert.That(BrowserConfiguration.NewHarName(moment)).IsNotEqualTo(BrowserConfiguration.NewHarName(moment));

        // The folder is created with the rest of the config's directories, so a missing one cannot fail
        // a launch.
        await Assert.That(config.Directories).Contains(Path.GetDirectoryName(config.HarPath!)!);
    }

    /// <summary>
    /// The settings no argument changes. Both browsers run headed and headless here, because a value
    /// written on only one branch of the generator would look right on the other.
    /// </summary>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium, false)]
    [Arguments(ProvisionedBrowsers.Chromium, true)]
    [Arguments(ProvisionedBrowsers.Firefox, false)]
    [Arguments(ProvisionedBrowsers.Firefox, true)]
    public async Task TheHardCodedOpinionsAreTheSameForEverySession(string browser, bool headed)
    {
        var opinions = BrowserConfiguration.ForSession(
                SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), $"hard-coded-{browser}-{headed}")),
                headed,
                browser,
                transcript: false,
                RunOptions.Default)
            .Opinions.ToDictionary(opinion => opinion.Path, opinion => opinion.Value.ToJsonString(), StringComparer.Ordinal);

        // The console level is always `debug`. It costs a few characters an answer, because the answer
        // carries a pointer to the events and not their text.
        await Assert.That(opinions["console.level"]).IsEqualTo("\"debug\"");

        // Code generation is off: it adds a `### Ran Playwright code` block to every answer for a
        // feature this product does not have.
        await Assert.That(opinions["codegen"]).IsEqualTo("\"none\"");

        // Snapshot boxes are off, which is also Playwright's default, written out all the same.
        // browser_snapshot returns the snapshot inline, and with boxes nine pages cost 175,611 tokens
        // against 105,804. A model that needs coordinates asks browser_snapshot for `boxes: true` on
        // that one call, and a note on each browser_mouse_*_xy tool says so.
        await Assert.That(opinions["snapshot.boxes"]).IsEqualTo("false");

        // The one setting that differs per browser: a Firefox handed these exits at once with
        // `Unknown permission: clipboard-read`. Of the others Playwright's Firefox knows only
        // screen-wake-lock.
        if (BrowserConfiguration.IsFirefox(browser))
        {
            await Assert.That(opinions.ContainsKey("browser.contextOptions.permissions")).IsFalse();
        }
        else
        {
            await Assert.That(opinions["browser.contextOptions.permissions"])
                .IsEqualTo("""["clipboard-read","clipboard-write","screen-wake-lock","accelerometer","gyroscope","magnetometer","background-sync","payment-handler"]""");
        }
    }

    /// <summary>
    /// The arguments survive the front door, and a bad viewport is refused there with a sentence that
    /// names the form.
    /// </summary>
    [Test]
    public async Task TheArgumentsSurviveTheFrontDoorAndABadViewportIsRefused()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "front-door-run-options");

        var opened = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session opened with every per-run argument set",
            ["viewport"] = "1280x720",
            ["locale"] = "de-DE",
            ["timezone"] = "America/New_York",
            ["ignoreHTTPSErrors"] = true,
            ["captureNetwork"] = true,
            ["headed"] = false,
            ["transcript"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true);

        var text = TextOf(opened);

        // The answer says what a screenshot will cost and that a file with credentials in clear text
        // is written. The caller has just chosen both, and sees them nowhere else.
        await Assert.That(text).Contains("viewport: 1280x720");
        await Assert.That(text).Contains("NETWORK CAPTURE IS ON");

        // The browser writes the file as it closes.
        await Assert.That(text).Contains("that file is written in clear text when the browser closes properly");
        await Assert.That(text).Contains($"Close with {SessionToolSurface.Close} before you read it");
        await Assert.That(text).Contains("Service workers are BLOCKED");

        var config = await ConfigOfAsync(sessions, directory);

        await Assert.That((int?)config["browser"]?["contextOptions"]?["viewport"]?["width"]).IsEqualTo(1280);
        await Assert.That((string?)config["browser"]?["contextOptions"]?["locale"]).IsEqualTo("de-DE");
        await Assert.That((string?)config["browser"]?["contextOptions"]?["timezoneId"]).IsEqualTo("America/New_York");
        await Assert.That((bool?)config["browser"]?["contextOptions"]?["ignoreHTTPSErrors"]).IsTrue();
        await Assert.That((string?)config["browser"]?["contextOptions"]?["serviceWorkers"]).IsEqualTo("block");

        // The refusal, from the front door, naming the form.
        var refused = await CallAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = Path.Combine(sessions.Root, "never-created"),
            ["purpose"] = "should never be created",
            ["viewport"] = "enormous",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains("WIDTHxHEIGHT");
        await Assert.That(TextOf(refused)).Contains("Nothing was created");
        await Assert.That(Directory.Exists(Path.Combine(sessions.Root, "never-created"))).IsFalse();
    }

    /// <summary>The generated config for one set of run options, as dotted key to serialised value.</summary>
    private static async Task<Dictionary<string, string>> OpinionsOfAsync(RunOptions run) =>
        BrowserConfiguration.ForSession(
                SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), $"run-options-{Guid.NewGuid():N}")),
                headed: false,
                SessionManager.DefaultBrowser,
                transcript: false,
                run)
            .Opinions.ToDictionary(opinion => opinion.Path, opinion => opinion.Value.ToJsonString(), StringComparer.Ordinal);

    /// <summary>
    /// The config file the rig generated for one session, read off disk: that file is what the child is
    /// started with.
    /// </summary>
    private static async Task<JsonObject> ConfigOfAsync(RigSessionEnvironment sessions, string directory)
    {
        var hash = SessionPath.For(directory).Hash[..16];
        var file = Directory.EnumerateFiles(sessions.Environment.InstanceDirectory, $"playwright-mcp-{hash}.json").Single();

        return JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();
    }

    [GeneratedRegex(@"^network-\d{8}-\d{9}-[0-9a-f]{8}\.har$")]
    private static partial Regex TimestampedArchive();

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
