// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Win32;

namespace BrowserAI.Tests;

/// <summary>
/// What a site sees of the user's Windows through a session is what it sees in the user's own browser: the size of
/// the main monitor, the theme, and a pop-up nobody asked for that is stopped.
/// </summary>
/// <remarks>
/// What a page in a session with a window reads is not tested, because it would put a window on the user's screen.
/// <c>internals/facts/playwright.md</c> and <c>internals/facts/firefox.md</c> say how to look at it by hand.
/// </remarks>
internal sealed partial class WindowsLookTests
{
    /// <summary>A monitor larger than any page asked for here.</summary>
    private static readonly WindowsLook Large = new(new ViewportSize(3840, 2160), Dark: true);

    /// <summary>
    /// The page: it opens a window by itself while it loads, and tells the site what it read in a header of one
    /// request. <c>Accept-CH</c> asks the browser to send its theme with that request.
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
    /// A page is told the user's main monitor where that is larger than the page in both directions, and otherwise
    /// nothing.
    /// </summary>
    /// <remarks>
    /// Firefox differs. With a window it is told nothing, because it answers the monitor itself. Hidden, it is always
    /// told something, because it would name a screen smaller than its page: the page's own size where no larger
    /// monitor is there.
    /// </remarks>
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
    /// Every launch gets the theme Windows shows apps in, and lets the browser stop a window nobody asked for.
    /// </summary>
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

    /// <summary>A theme that Windows does not let this account read is the light one, as a missing one is, and nothing fails.</summary>
    [Test]
    public async Task AThemeThatMayNotBeReadIsTheLightOne()
    {
        var key = $@"Software\BrowserAI-suite-{Guid.NewGuid():N}";

        await Assert.That(WindowsLook.IsDark(key)).IsFalse();

        using (var theme = Registry.CurrentUser.CreateSubKey(key, writable: true))
        {
            theme.SetValue("AppsUseLightTheme", 0);
        }

        try
        {
            await Assert.That(WindowsLook.IsDark(key)).IsTrue();

            using (RegistryDenial.Apply(key))
            {
                await Assert.That(WindowsLook.IsDark(key)).IsFalse();
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }
    }

    /// <summary>
    /// Playwright starts Chromium with the switch that BrowserAI leaves out, and turns Firefox's preference off, so
    /// both settings above still change something.
    /// </summary>
    /// <remarks>When Playwright stops doing either, BrowserAI's half of it can go.</remarks>
    [Test]
    [Property("Ring", "Browser")]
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
    /// The monitor is the main one in its own pixels, whatever the scaling, and there is none in a remote session.
    /// </summary>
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
    /// In a real browser without a window, a page reads the user's screen and theme. A window the page opens by itself
    /// is stopped, and one the AI opens is not.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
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

        using var site = LoopbackSite.Start(new Dictionary<string, string>(StringComparer.Ordinal) { ["look"] = Page });
        using var scratch = await ScratchDirectory.CreateAsync("windows-look");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, [Program.McpArgument], scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var directory = Path.Combine(scratch.Path, "session");

        // The waits for what the page asks of the site last longer than the usual idle time.
        var opened = await LongIdle.OpenAsync((tool, arguments) => CallAsync(client, tool, arguments), SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose page the suite asks what it reads of this PC",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        _ = await CallOkAsync(client, "browser_navigate", In(directory, new JsonObject { ["url"] = site.Url("look") }));

        var look = WindowsLook.Read();
        var (sent, read) = await ReadAsync(site);
        var expected = BrowserConfiguration.ScreenFor(browser, headed: false, BrowserConfiguration.DefaultViewport, look.Monitor) ?? BrowserConfiguration.DefaultViewport;

        await Assert.That(read["page"]).IsEqualTo(BrowserConfiguration.DefaultViewport.ToString());
        await Assert.That(read["screen"]).IsEqualTo(expected.ToString());
        await Assert.That(read["theme"]).IsEqualTo(look.ColorScheme);
        await Assert.That(read["itself"]).IsEqualTo("stopped");

        // Firefox has no such header.
        await Assert.That(sent).IsEqualTo(browser is ProvisionedBrowsers.Chromium ? look.ColorScheme : null);

        // What the AI does opens a window, and the site is asked for each. The click is made again while Playwright's
        // five seconds for one run out.
        var clicks = 0;
        var clicked = await AskedAgain.WhileUpstreamsTimeRunsOutAsync("browser_click", () =>
        {
            clicks++;
            return client.EnvelopeAsync("tools/call", new JsonObject { ["name"] = "browser_click", ["arguments"] = In(directory, new JsonObject { ["element"] = "open", ["target"] = "#opens" }) });
        });

        await Assert.That(clicked.Envelope["result"]).IsNotNull().Because(clicked.Said);
        await Assert.That((bool?)clicked.Envelope["result"]!["isError"]).IsNotEqualTo(true).Because(clicked.Said);
        await Assert.That(LinesOf(await CallOkAsync(client, "browser_evaluate", In(directory, new JsonObject { ["function"] = "() => window.open('/by-evaluate') ? 'opened' : 'stopped'" })))).Contains("\"opened\"", StringComparison.Ordinal);

        // Each session starts in the user's theme, and an AI that wants the other one sets it.
        var other = look.Dark ? "light" : "dark";

        _ = await CallOkAsync(client, "browser_emulate_media", In(directory, new JsonObject { ["colorScheme"] = other }));
        await Assert.That(LinesOf(await CallOkAsync(client, "browser_evaluate", In(directory, new JsonObject { ["function"] = "() => matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'" })))).Contains($"\"{other}\"", StringComparison.Ordinal);

        // With the emulation cleared, Chromium answers what it reads from Windows itself.
        _ = await CallOkAsync(client, "browser_emulate_media", In(directory, new JsonObject { ["colorScheme"] = null }));
        await Assert.That(LinesOf(await CallOkAsync(client, "browser_evaluate", In(directory, new JsonObject { ["function"] = "() => matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'" })))).Contains($"\"{look.ColorScheme}\"", StringComparison.Ordinal);

        // A window asks for its page by itself, and no call above waits for that. The destroy closes the browser.
        await WaitUntilAsync(
            () => site.Requests.Any(request => request.Name == "by-a-click") && site.Requests.Any(request => request.Name == "by-evaluate"),
            "the site was never asked for the two windows that the AI opened",
            TestDefaults.BrowserHang);

        _ = await CallOkAsync(client, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = directory,
            [SessionToolSurface.WhyParameter] = "the suite done with the session",
        });

        // The window that code of an AI's own opens is tried in OwnCodeSwitchTests: that tool waits for the person's
        // switch, and the program started here reads the switch of the person at this PC. A click whose time ran out can
        // have opened its window all the same, so there is one for each click at the most.
        var windows = site.Requests.Select(request => request.Name).Where(name => name.StartsWith("by-", StringComparison.Ordinal)).ToList();

        await Assert.That(windows.Count(name => name is "by-evaluate")).IsEqualTo(1);
        await Assert.That(windows.Count(name => name is "by-a-click")).IsBetween(1, clicks);
        await Assert.That(windows.Where(name => name is not ("by-evaluate" or "by-a-click"))).IsEmpty();
    }

    /// <summary>The config of one launch on a PC with this monitor and theme.</summary>
    private static async Task<JsonNode> ConfigAsync(string browser, bool headed, WindowsLook look, string page = "1920x1080") =>
        JsonNode.Parse(BrowserConfiguration.ForSession(
            SessionPath.For(Path.Combine(await ScratchRoot.PathAsync(), "windows-look-config")),
            headed,
            browser,
            transcript: false,
            RunOptions.Default with { Viewport = SizeOf(page)! },
            look: look).Json)!;

    /// <summary>Reads a size written as <c>WIDTHxHEIGHT</c>, or nothing for nothing.</summary>
    private static ViewportSize? SizeOf(string? text) =>
        text is null ? null : ViewportSize.TryParse(text, out var size) ? size : throw new ArgumentException($"'{text}' is no size.", nameof(text));

    /// <summary>
    /// Waits for the page's own request, and gives the theme the browser sent with it and what the page read.
    /// </summary>
    private static async Task<(string? Sent, Dictionary<string, string> Read)> ReadAsync(LoopbackSite site)
    {
        await WaitUntilAsync(() => site.Requests.Any(request => request.Name == "read"), "the page never said what it read", TestDefaults.BrowserHang);

        var headers = site.Requests.First(request => request.Name == "read").Headers;

        return (headers.GetValueOrDefault("Sec-CH-Prefers-Color-Scheme"), JsonSerializer.Deserialize<Dictionary<string, string>>(headers["x-look"])!);
    }

    /// <summary>A browser tool's arguments with the session and the reason that every one takes.</summary>
    private static JsonObject In(string session, JsonObject arguments)
    {
        arguments[SessionToolSurface.SessionParameter] = session;
        arguments[SessionToolSurface.WhyParameter] = "the suite reading what a page is told of this PC";

        return arguments;
    }

    /// <summary>Reads the size of the main screen without the product's own code.</summary>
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
