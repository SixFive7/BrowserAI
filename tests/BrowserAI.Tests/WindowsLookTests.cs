// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What a site sees of the person's Windows through a session is what it sees in their own
/// browser: the size of their main monitor, their theme, and a pop-up nobody asked for that is
/// stopped.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's 253 a, 2026-12-28, in his words verbatim:</b> <i>"253*"</i>, for the
/// choice that read: <i>"The real screen size, light or dark like your Windows, and pop-ups
/// blocked as in a normal browser. Three settings when the browser starts. Screenshots turn dark
/// if your Windows is dark, unless the AI asks for light."</i>
/// </para>
/// <para>
/// <b>What a session with a window answers is measured and not run here</b>, because it would put
/// a page on the person's screen
/// ([kb](../../internals/kb/chromium/fingerprinting.md#the-screen-the-theme-and-the-pop-ups-of-a-session----measured-2026-12-28)).
/// What it is started with is held by <see cref="APageIsToldThePersonsMonitorWhereThatIsLargerThanThePage"/>.
/// </para>
/// </remarks>
internal sealed partial class WindowsLookTests
{
    /// <summary>A monitor larger than any page that is asked for here.</summary>
    private static readonly WindowsLook Large = new(new ViewportSize(3840, 2160), Dark: true);

    /// <summary>
    /// The page: it opens a window as it loads, with nobody having touched it, and hands the
    /// site what it read as a header of one request. <c>Accept-CH</c> asks the browser to send
    /// its theme along with that request.
    /// </summary>
    private const string Page =
        """
        <!doctype html><title>look</title><meta http-equiv="Accept-CH" content="Sec-CH-Prefers-Color-Scheme">
        <button id="opens" onclick="window.open('/by-a-click')">open</button><script>
        const itself = window.open('/by-itself');
        fetch('/read', { headers: { 'x-look': JSON.stringify({
          screen: `${screen.width}x${screen.height}`,
          page: `${innerWidth}x${innerHeight}`,
          theme: matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light',
          itself: itself ? 'opened' : 'stopped',
        }) } });
        </script>
        """;

    /// <summary>
    /// A page is told the person's main monitor where that is larger than the page in both
    /// directions, and nothing is said of the screen anywhere else, but in a hidden Firefox,
    /// which would name a screen smaller than its page.
    /// </summary>
    /// <param name="browser">The family.</param>
    /// <param name="headed">Whether the launch has a window.</param>
    /// <param name="page">The page's size.</param>
    /// <param name="monitor">The main monitor, or nothing where none can be read.</param>
    /// <param name="expected">The screen the config carries, or nothing for none.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium, false, "1920x1080", "3840x2160", "3840x2160")]
    [Arguments(ProvisionedBrowsers.Chromium, true, "1920x1080", "3840x2160", "3840x2160")]
    [Arguments(ProvisionedBrowsers.Chromium, false, "1920x1080", "2560x1440", "2560x1440")]
    [Arguments(ProvisionedBrowsers.Chromium, false, "1920x1080", "1920x1080", null)]
    [Arguments(ProvisionedBrowsers.Chromium, false, "1280x720", "1920x1080", "1920x1080")]
    [Arguments(ProvisionedBrowsers.Chromium, false, "1920x1080", "2560x1080", null)]
    [Arguments(ProvisionedBrowsers.Chromium, false, "1920x1080", "1440x2560", null)]
    [Arguments(ProvisionedBrowsers.Chromium, true, "1920x1080", null, null)]
    [Arguments(ProvisionedBrowsers.Firefox, false, "1920x1080", "3840x2160", "3840x2160")]
    [Arguments(ProvisionedBrowsers.Firefox, false, "1920x1080", "1920x1080", "1920x1080")]
    [Arguments(ProvisionedBrowsers.Firefox, false, "1280x720", null, "1280x720")]
    [Arguments(ProvisionedBrowsers.Firefox, true, "1920x1080", "3840x2160", null)]
    [Arguments(ProvisionedBrowsers.Firefox, true, "1920x1080", null, null)]
    public async Task APageIsToldThePersonsMonitorWhereThatIsLargerThanThePage(string browser, bool headed, string page, string? monitor, string? expected)
    {
        var config = await ConfigAsync(browser, headed, new WindowsLook(SizeOf(monitor), Dark: false), page);
        var screen = config["browser"]!["contextOptions"]!["screen"];

        await Assert.That(screen is null ? null : $"{screen["width"]}x{screen["height"]}").IsEqualTo(expected);
    }

    /// <summary>
    /// Every launch carries the theme Windows shows apps in and lets the browser stop a window
    /// nobody asked for, in both families, hidden and with a window.
    /// </summary>
    /// <param name="browser">The family.</param>
    /// <param name="headed">Whether the launch has a window.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium, false)]
    [Arguments(ProvisionedBrowsers.Chromium, true)]
    [Arguments(ProvisionedBrowsers.Firefox, false)]
    [Arguments(ProvisionedBrowsers.Firefox, true)]
    public async Task EveryLaunchCarriesTheThemeOfWindowsAndStopsPopUps(string browser, bool headed)
    {
        var dark = await ConfigAsync(browser, headed, Large);
        var light = await ConfigAsync(browser, headed, Large with { Dark = false });

        await Assert.That((string?)dark["browser"]!["contextOptions"]!["colorScheme"]).IsEqualTo("dark");
        await Assert.That((string?)light["browser"]!["contextOptions"]!["colorScheme"]).IsEqualTo("light");

        var options = dark["browser"]!["launchOptions"]!;
        var leftOut = options["ignoreDefaultArgs"]!.AsArray().Select(node => (string?)node).ToList();

        await Assert.That(leftOut.Contains("--disable-popup-blocking")).IsEqualTo(browser is ProvisionedBrowsers.Chromium);
        await Assert.That((bool?)options["firefoxUserPrefs"]?["dom.disable_open_during_load"]).IsEqualTo(browser is ProvisionedBrowsers.Chromium ? null : true);
    }

    /// <summary>
    /// Playwright starts Chromium with the switch the launch leaves out and switches Firefox's
    /// preference off, so both settings above still change something.
    /// </summary>
    /// <remarks>
    /// <b>Read in the payload's bundle and in the <c>playwright.cfg</c> that comes with the
    /// Firefox.</b> The day Playwright stops doing either, this says that BrowserAI's half of it
    /// can go.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task PlaywrightStillLetsEveryPageOpenWindowsByItself()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();
        await SuiteEnvironment.RequireProvisionedFirefoxAsync();

        var bundle = await File.ReadAllTextAsync(Path.Combine(RepositoryPayload.Layout.Root, "mcp", "node_modules", "playwright-core", "lib", "coreBundle.js"));

        var preferences = await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(BrowserAiPaths.FirefoxExecutable)!, "playwright.cfg"));

        await Assert.That(bundle).Contains($"\"{BrowserConfiguration.PopupsAllowedSwitch}\"", StringComparison.Ordinal);
        await Assert.That(preferences).Contains($"pref(\"{BrowserConfiguration.FirefoxPopupBlockingPreference}\", false);", StringComparison.Ordinal);
    }

    /// <summary>
    /// The monitor and the theme are the ones another reading of Windows gives: the main
    /// screen's own pixels as its driver has them, whatever the scaling, and none in a remote
    /// session.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheMonitorIsTheMainOneInPhysicalPixels()
    {
        var look = WindowsLook.Read();

        if (Native.GetSystemMetrics(Native.RemoteSession) is not 0)
        {
            await Assert.That(look.Monitor).IsNull();

            return;
        }

        var screen = Native.GetDC(nint.Zero);

        try
        {
            var (width, height) = (Native.GetDeviceCaps(screen, Native.DesktopWidth), Native.GetDeviceCaps(screen, Native.DesktopHeight));

            await Assert.That(look.Monitor).IsEqualTo(new ViewportSize(width, height));
        }
        finally
        {
            _ = Native.ReleaseDC(nint.Zero, screen);
        }
    }

    /// <summary>
    /// Against a <b>real</b> browser without a window, through the published server: the page
    /// reads the person's screen and theme, the theme goes to the server as well where the
    /// browser sends it, a window the page opens by itself is stopped, and one the AI opens, by
    /// a click, by <c>browser_evaluate</c> or by <c>browser_run_code_unsafe</c>, is not.
    /// </summary>
    /// <param name="browser">The family.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task APageOfASessionReadsThePersonsScreenAndThemeAndOpensNothingByItself(string browser)
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        if (browser is ProvisionedBrowsers.Chromium)
        {
            await SuiteEnvironment.RequireProvisionedChromiumAsync();
        }
        else
        {
            await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        }

        PublishedSlice.EnsureFresh();

        using var site = LoopbackSite.Start(new Dictionary<string, string>(StringComparer.Ordinal) { ["look"] = Page });
        using var scratch = await ScratchDirectory.CreateAsync("windows-look");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, [Program.McpArgument], scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var directory = Path.Combine(scratch.Path, "session");

        _ = await CallOkAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose page the suite asks what it reads of this PC",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await CallOkAsync(client, "browser_navigate", In(directory, new JsonObject { ["url"] = site.Url("look") }));

        var look = WindowsLook.Read();
        var (sent, read) = await ReadAsync(site);
        var expected = BrowserConfiguration.ScreenFor(browser, headed: false, BrowserConfiguration.DefaultViewport, look.Monitor) ?? BrowserConfiguration.DefaultViewport;

        await Assert.That(read["page"]).IsEqualTo(BrowserConfiguration.DefaultViewport.ToString());
        await Assert.That(read["screen"]).IsEqualTo(expected.ToString());
        await Assert.That(read["theme"]).IsEqualTo(look.ColorScheme);
        await Assert.That(read["itself"]).IsEqualTo("stopped");

        // Firefox has no such header, so it says nothing there.
        await Assert.That(sent).IsEqualTo(browser is ProvisionedBrowsers.Chromium ? look.ColorScheme : null);

        // What the AI does opens a window, and the site is asked for each.
        _ = await CallOkAsync(client, "browser_click", In(directory, new JsonObject { ["element"] = "open", ["target"] = "#opens" }));
        await Assert.That(await CallOkAsync(client, "browser_evaluate", In(directory, new JsonObject { ["function"] = "() => window.open('/by-evaluate') ? 'opened' : 'stopped'" }))).Contains("\"opened\"", StringComparison.Ordinal);
        await Assert.That(await CallOkAsync(client, "browser_run_code_unsafe", In(directory, new JsonObject { ["code"] = "async (page) => page.evaluate(() => window.open('/by-run-code') ? 'opened' : 'stopped')" }))).Contains("\"opened\"", StringComparison.Ordinal);

        // Each session starts in the person's theme, and an AI that wants the other says so.
        var other = look.Dark ? "light" : "dark";

        _ = await CallOkAsync(client, "browser_emulate_media", In(directory, new JsonObject { ["colorScheme"] = other }));
        await Assert.That(await CallOkAsync(client, "browser_evaluate", In(directory, new JsonObject { ["function"] = "() => matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'" }))).Contains($"\"{other}\"", StringComparison.Ordinal);

        // Cleared, Chromium answers what it reads from Windows itself: an oracle that is not BrowserAI's.
        _ = await CallOkAsync(client, "browser_emulate_media", In(directory, new JsonObject { ["colorScheme"] = null }));
        await Assert.That(await CallOkAsync(client, "browser_evaluate", In(directory, new JsonObject { ["function"] = "() => matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'" }))).Contains($"\"{look.ColorScheme}\"", StringComparison.Ordinal);

        _ = await CallOkAsync(client, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = directory,
            [SessionToolSurface.WhyParameter] = "the suite done with the session",
        });

        await Assert.That(site.Requests.Select(request => request.Name).Where(name => name.StartsWith("by-", StringComparison.Ordinal)))
            .IsEquivalentTo((string[])["by-a-click", "by-evaluate", "by-run-code"]);
    }

    /// <summary>The config of one launch on a machine with this monitor and theme.</summary>
    /// <param name="browser">The family.</param>
    /// <param name="headed">Whether it has a window.</param>
    /// <param name="look">The machine.</param>
    /// <param name="page">The page's size.</param>
    /// <returns>The file's content.</returns>
    private static async Task<JsonNode> ConfigAsync(string browser, bool headed, WindowsLook look, string page = "1920x1080") =>
        JsonNode.Parse(BrowserConfiguration.ForSession(
            SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), "windows-look-config")),
            headed,
            browser,
            transcript: false,
            RunOptions.Default with { Viewport = SizeOf(page)! },
            look: look).Json)!;

    /// <summary>Reads a size, or nothing for nothing.</summary>
    /// <param name="text">The size, as <c>WIDTHxHEIGHT</c>.</param>
    /// <returns>It.</returns>
    private static ViewportSize? SizeOf(string? text) =>
        text is null ? null : ViewportSize.TryParse(text, out var size) ? size : throw new ArgumentException($"'{text}' is no size.", nameof(text));

    /// <summary>Waits for the page's own request.</summary>
    /// <param name="site">The site.</param>
    /// <returns>The theme the browser sent with it, and what the page read.</returns>
    private static async Task<(string? Sent, Dictionary<string, string> Read)> ReadAsync(LoopbackSite site)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            if (site.Requests.FirstOrDefault(request => request.Name == "read").Headers is { } headers)
            {
                return (headers.GetValueOrDefault("Sec-CH-Prefers-Color-Scheme"), JsonSerializer.Deserialize<Dictionary<string, string>>(headers["x-look"])!);
            }

            if (waited.Elapsed > TestDefaults.BrowserHang)
            {
                throw new TimeoutException("the page never said what it read");
            }

            await Task.Delay(25);
        }
    }

    /// <summary>A browser tool's arguments with the session and the reason every one takes.</summary>
    /// <param name="session">The session.</param>
    /// <param name="arguments">The tool's own.</param>
    /// <returns>All of them.</returns>
    private static JsonObject In(string session, JsonObject arguments)
    {
        arguments[SessionToolSurface.SessionParameter] = session;
        arguments[SessionToolSurface.WhyParameter] = "the suite reading what a page is told of this PC";

        return arguments;
    }

    /// <summary>Calls a tool and requires it to succeed.</summary>
    /// <param name="client">The published server.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>Its text.</returns>
    private static async Task<string> CallOkAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var result = await client.RoundTripAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });

        await Assert.That((bool?)result["isError"]).IsNotEqualTo(true).Because($"{tool}: {result.ToJsonString()}");

        return string.Join(Environment.NewLine, result["content"]!.AsArray().Select(part => (string?)part!["text"]));
    }

    /// <summary>The second reading of the main screen's size, by the suite's own declarations.</summary>
    private static partial class Native
    {
        /// <summary><c>SM_REMOTESESSION</c>.</summary>
        public const int RemoteSession = 0x1000;

        /// <summary><c>DESKTOPHORZRES</c>, the width in physical pixels.</summary>
        public const int DesktopWidth = 118;

        /// <summary><c>DESKTOPVERTRES</c>, the height in physical pixels.</summary>
        public const int DesktopHeight = 117;

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("user32.dll")]
        public static partial int GetSystemMetrics(int nIndex);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("user32.dll")]
        public static partial nint GetDC(nint hWnd);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("user32.dll")]
        public static partial int ReleaseDC(nint hWnd, nint hDC);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("gdi32.dll")]
        public static partial int GetDeviceCaps(nint hdc, int index);
    }
}
