// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;

namespace BrowserAI.Runtime;

/// <summary>The config file BrowserAI generates for one child. It never takes one from a caller.</summary>
/// <remarks>
/// <para>
/// A key in the file is no proof that the child honours it: upstream reads the file with a bare
/// <c>JSON.parse</c> and drops an unknown key in silence. So every key is listed in
/// <see cref="GeneratedConfig.Opinions"/> and read back out of a running child through
/// <c>browser_get_config</c>.
/// </para>
/// <para>
/// <c>browserName</c> and the channel are always both written. Without both, upstream starts the
/// user's own Google Chrome; without the channel alone, the headless shell, which is never
/// provisioned. <c>outputMaxSize</c> is never set, because upstream would then delete the oldest
/// files of the output folder at every answer. The capabilities are written here and never passed
/// as <c>--caps</c>, which replaces the list. The sandbox is not in the file, because
/// <see cref="ChildLaunch.SandboxFlag"/> sets it.
/// </para>
/// <para>
/// <c>allowUnrestrictedFileAccess</c> is written as <c>false</c>. BrowserAI checks no path itself,
/// so this is all that keeps a caller's path inside the session's output folder: upstream then
/// refuses a path outside the output folder and the working directory, which is the same folder
/// here, and every <c>file:</c> address. It guards against mistakes and is no security boundary,
/// as upstream says itself.
/// </para>
/// </remarks>
internal static class BrowserConfiguration
{
    /// <summary>The default browser family. Never left to upstream, whose default is the user's Chrome.</summary>
    public const string BrowserName = ProvisionedBrowsers.Chromium;

    /// <summary>The extension of a captured HTTP Archive.</summary>
    public const string HarExtension = ".har";

    /// <summary>
    /// The Chromium channel, as upstream spells it: never <c>chrome</c>, which is the user's Google
    /// Chrome, and never absent, which selects the headless shell.
    /// </summary>
    /// <remarks>Chromium only: upstream drops the key for another browser, so it would never come back in the round trip.</remarks>
    public const string Channel = "chrome-for-testing";

    /// <summary>The console level of every session. An agent is offered no argument for it.</summary>
    /// <remarks>
    /// The lowest level costs almost nothing, because an answer carries a pointer to the console log and
    /// not the messages. <c>browser_console_messages</c> takes a level of its own when it reads.
    /// </remarks>
    public const string ConsoleLevel = "debug";

    /// <summary>Upstream's code generation, off: it adds a block of Playwright code to every answer, which nothing here reads.</summary>
    public const string Codegen = "none";

    /// <summary>How the child writes a file path in an answer: absolute, where upstream's default is relative.</summary>
    /// <remarks>
    /// The reader is a model, which cannot resolve a path against the child's working directory. Nothing
    /// else would fail when the key is left out;
    /// <c>ConfigRoundTripTests.TheChildHonoursFilePathsAndHandsBackAbsoluteWhereUpstreamDefaultsToRelative</c>
    /// checks a running child.
    /// </remarks>
    public const string FilePaths = "absolute";

    /// <summary>Upstream's own idle timeout for a browser. No launch writes it: every launch writes <see cref="NoIdleTimeout"/>.</summary>
    public const int IdleTimeoutMilliseconds = SessionTimes.UpstreamIdleTimeoutMilliseconds;

    /// <summary>What every launch writes for upstream's idle timeout. Zero means that upstream never closes an idle browser.</summary>
    /// <remarks>
    /// BrowserAI has its own countdown, which every call that names the session restarts and which an
    /// agent may set longer than upstream's hour, or to never. A window that a person uses must not be
    /// closed by upstream's timer either. Written and not left out, so that <c>browser_get_config</c>
    /// can read it back.
    /// </remarks>
    public const int NoIdleTimeout = 0;

    /// <summary>The Chromium switch that reopens a profile's last session at launch.</summary>
    /// <remarks>
    /// It brings back the tabs with their history, <c>sessionStorage</c>, typed text, scroll position and
    /// session cookies. It does not bring back which tab was selected, and a page that was a form POST
    /// reopens as <c>chrome-error://chromewebdata/</c>. With nothing to restore, Chromium starts on
    /// <c>chrome://new-tab-page/</c>.
    /// </remarks>
    public const string RestoreLastSessionSwitch = "--restore-last-session";

    /// <summary>The Chromium switch that writes <c>localStorage</c> to disk within about a second.</summary>
    /// <remarks>
    /// A client that ends BrowserAI kills its browsers with it. Without this switch a write needs about
    /// 5 seconds in Chromium 154, and a second batch up to 55. Cookies take about 30 seconds either way.
    /// </remarks>
    public const string AggressiveDomStorageFlushingSwitch = "--enable-aggressive-domstorage-flushing";

    /// <summary>The Chromium switch that lets a browser that was killed restore its last session.</summary>
    /// <remarks>
    /// A killed browser leaves <c>exit_type</c> at <c>Crashed</c> in its profile, and Chromium then does
    /// not restore, so <see cref="RestoreLastSessionSwitch"/> alone would bring nothing back. The name of
    /// the switch is about a bubble, but this is what it does. The price: a page that crashes the browser
    /// may crash it again at every launch.
    /// </remarks>
    public const string HideCrashRestoreBubbleSwitch = "--hide-crash-restore-bubble";

    /// <summary>The Chromium switch that turns WebMCP on, without which <c>playwright-core</c> 1.66 lists no page's tools and says nothing about it.</summary>
    /// <remarks>
    /// It repeats Playwright's own two features, because Chromium keeps only the last
    /// <c>--enable-features</c> of a command line. <c>WebMcpLaunchTests</c> compares it with the
    /// payload's list.
    /// </remarks>
    public const string WebMcpFeatureSwitch = "--enable-features=WebMCP,CDPScreenshotNewSurface,SkipListAccountsWithoutGaiaCookies";

    /// <summary>The Chromium switch for the session's language, which the tabs of a restore need.</summary>
    /// <remarks>
    /// Playwright sets the locale once it has attached to a page, and a restored tab asks its server
    /// before that: without the switch, 14 of 15 tabs asked in the machine's language in Chrome for
    /// Testing 160. It does not set the locale of <c>Intl</c> or the time zone, for which Chromium has no
    /// switch.
    /// </remarks>
    public const string AcceptLanguageSwitch = "--accept-lang=";

    /// <summary>The argument by which Playwright opens one blank page, left out of a Chromium launch.</summary>
    /// <remarks>
    /// With it, every close and resume would add a blank tab. A Firefox launch keeps it: Playwright waits
    /// for the first page to load, and a restored Firefox tab that cannot load would hold the launch for
    /// its whole 180 seconds. <see cref="Sessions.FirefoxRestore"/> closes that page.
    /// </remarks>
    public const string DefaultPageArgument = "about:blank";

    /// <summary>The switch with which Playwright lets any page open windows, left out of a Chromium launch.</summary>
    /// <remarks>
    /// Without it a window that no click asked for is stopped, as in a normal browser. What an agent does
    /// counts as a click for about five seconds. Nothing says that a window was stopped, which the note on
    /// <c>browser_tabs</c> tells.
    /// </remarks>
    public const string PopupsAllowedSwitch = "--disable-popup-blocking";

    /// <summary>The Firefox preference that stops a window no click asked for. Playwright switches it off, and a session's launch switches it on again.</summary>
    public const string FirefoxPopupBlockingPreference = "dom.disable_open_during_load";

    /// <summary>The Firefox preferences that reopen the last session at launch, with all its tabs loaded at once.</summary>
    /// <remarks>
    /// The last two are needed because Firefox otherwise loads a tab only when it is selected. A page that
    /// was a form POST is fetched again with a GET.
    /// </remarks>
    public static IReadOnlyList<KeyValuePair<string, bool>> FirefoxSessionRestorePreferences { get; } =
    [
        new("browser.sessionstore.resume_session_once", true),
        new("browser.sessionstore.restore_on_demand", false),
        new("browser.sessionstore.restore_tabs_lazily", false),
    ];

    /// <summary>The Firefox preferences that turn WebMCP on. <c>playwright-core</c> 1.66 needs both.</summary>
    /// <remarks>
    /// The second one, though named for testing, exposes <c>getTools()</c> and <c>invokeTool()</c>, through
    /// which Playwright works. It gives a page's own scripts the same reach.
    /// </remarks>
    public static IReadOnlyList<KeyValuePair<string, bool>> FirefoxWebMcpPreferences { get; } =
    [
        new("dom.modelcontext.enabled", true),
        new("dom.modelcontext.testing.enabled", true),
    ];

    /// <summary>What every page of a Chromium session may do without a prompt, which an agent could not answer.</summary>
    /// <remarks>
    /// <c>clipboard-read</c> would show a prompt. The others are what a plain Chromium allows without
    /// asking, and they are named because a grant refuses every permission it does not name. Chromium
    /// only: Firefox does not know <c>clipboard-read</c> and exits when the context is made, so writing
    /// this for Firefox would make every Firefox session unusable.
    /// </remarks>
    public static IReadOnlyList<string> Permissions { get; } =
    [
        "clipboard-read",
        "clipboard-write",
        "screen-wake-lock",
        "accelerometer",
        "gyroscope",
        "magnetometer",
        "background-sync",
        "payment-handler",
    ];

    /// <summary>The key that lifts upstream's file guard; see the remarks of this class. It is a top-level key, not one under <c>browser</c>.</summary>
    public const string AllowUnrestrictedFileAccessKey = "allowUnrestrictedFileAccess";

    /// <summary>The capabilities of every session: all of them, because MCP has one tool list per server and every child has to answer all of it.</summary>
    /// <remarks>
    /// <c>config</c> makes <c>browser_get_config</c> callable, which proves that this file reached the
    /// child. Naming a <c>core</c> capability would do nothing, because upstream always grants those.
    /// </remarks>
    public static IReadOnlyList<string> GrantedCapabilities { get; } =
        ["config", "vision", "devtools", "storage", "network", "pdf", "testing"];

    /// <summary>The size of a page when the caller names none.</summary>
    /// <remarks>
    /// A screenshot at 1920x1080 costs 2,691 visual tokens. At 2560x1440 it costs 4,784, exactly the most
    /// the API takes per image, and nothing scales a screenshot down.
    /// </remarks>
    public static ViewportSize DefaultViewport { get; } = new(1920, 1080);

    /// <summary>This machine's locale as a BCP-47 tag, so that a site shows what a person at this desk sees.</summary>
    /// <remarks>Read at every use, from the copy .NET keeps, which <see cref="HostRegion.Read"/> renews.</remarks>
    public static string HostLocale => CultureInfo.CurrentCulture.Name is { Length: > 0 } name
        ? name
        : "en-US";

    /// <summary>This machine's time zone by its IANA name, or <see langword="null"/> when Windows' own name cannot be converted.</summary>
    /// <remarks>
    /// Playwright takes IANA names only and refuses the launch for a Windows one, so this is
    /// <see langword="null"/> and never a guess. It is converted with the country set in Windows, because
    /// the browsers look there too. Windows gives names, <c>Asia/Calcutta</c> for one, that Playwright's
    /// Firefox refuses; see <see cref="BrowserConfigurationRequest.MachineTimeZone"/>.
    /// </remarks>
    public static string? HostTimeZone =>
        TimeZoneInfo.Local is { HasIanaId: false } local
            ? IanaNameOf(local.Id, RegionInfo.CurrentRegion.TwoLetterISORegionName)
            : TimeZoneInfo.Local.Id;

    /// <summary>The IANA name of a Windows time zone in one region, or its name for the world when the region has none, or <see langword="null"/>.</summary>
    public static string? IanaNameOf(string windowsId, string? region) =>
        TimeZoneInfo.TryConvertWindowsIdToIanaId(windowsId, region, out var regional) ? regional
            : TimeZoneInfo.TryConvertWindowsIdToIanaId(windowsId, out var world) ? world
            : null;

    /// <summary>The switches every Chromium launch of a session gets.</summary>
    /// <remarks>
    /// <c>--enable-automation</c> stops Chromium offering to save a password, a prompt an agent cannot
    /// answer; the profile setting for that has no effect in Chromium 154.
    /// <c>--disable-blink-features=AutomationControlled</c> repeats upstream's own switch, which upstream
    /// leaves out when the config gives arguments of its own. The session's user agent and language are
    /// added after these.
    /// </remarks>
    public static IReadOnlyList<string> ChromiumArguments { get; } =
    [
        "--enable-automation",
        "--disable-blink-features=AutomationControlled",
        RestoreLastSessionSwitch,
        AggressiveDomStorageFlushingSwitch,
        HideCrashRestoreBubbleSwitch,
        WebMcpFeatureSwitch,
    ];

    /// <summary>The keys a session's config must carry for the session to be what was asked for.</summary>
    /// <remarks>
    /// Written down and not derived from the generator, or a deleted key would vanish from both sides of
    /// the round trip. A Firefox preference's name contains dots, so these paths cannot be split on dots.
    /// </remarks>
    /// <param name="browser">The family, as upstream names it.</param>
    /// <param name="timeZone">The session's time zone, as its run was asked for it.</param>
    /// <param name="screen">The screen this launch gives a page, or <see langword="null"/> for none.</param>
    /// <returns>The keys, as dotted paths.</returns>
    public static IReadOnlyList<string> RequiredSessionOpinions(string browser, string? timeZone, ViewportSize? screen) =>
    [
        "browser.browserName",
        "browser.userDataDir",
        .. IsFirefox(browser)
            ? new[]
            {
                $"browser.launchOptions.firefoxUserPrefs.{FirefoxProfile.RestartRegistrationPreference}",
                $"browser.launchOptions.firefoxUserPrefs.{FirefoxProfile.RememberSignonsPreference}",
                $"browser.launchOptions.firefoxUserPrefs.{FirefoxPopupBlockingPreference}",
            }
                .Concat(FirefoxSessionRestorePreferences.Select(preference => $"browser.launchOptions.firefoxUserPrefs.{preference.Key}"))
                .Concat(FirefoxWebMcpPreferences.Select(preference => $"browser.launchOptions.firefoxUserPrefs.{preference.Key}"))
            : ["browser.launchOptions.channel", "browser.launchOptions.args"],

        // Without it, every restore of a Chromium session adds a blank tab. Empty for Firefox, which keeps the page.
        "browser.launchOptions.ignoreDefaultArgs",
        "browser.launchOptions.headless",
        "browser.launchOptions.downloadsPath",
        "browser.contextOptions.viewport.width",
        "browser.contextOptions.viewport.height",

        // The screen only where the launch gives one. The theme always, because Playwright's default is light
        // whatever Windows has.
        .. screen is null ? [] : new[] { "browser.contextOptions.screen.width", "browser.contextOptions.screen.height" },
        "browser.contextOptions.colorScheme",
        "browser.contextOptions.locale",
        "browser.contextOptions.ignoreHTTPSErrors",

        // Chromium only; see Permissions.
        .. IsFirefox(browser) ? [] : new[] { "browser.contextOptions.permissions" },

        // Absent when the machine's zone has no IANA name, and for a Firefox session in the machine's own
        // zone; see BrowserConfigurationRequest.MachineTimeZone.
        .. timeZone is null || (IsFirefox(browser) && timeZone == HostTimeZone) ? [] : new[] { "browser.contextOptions.timezoneId" },

        "capabilities",
        "outputDir",
        "saveSession",
        AllowUnrestrictedFileAccessKey,
        "console.level",
        "snapshot.boxes",
        "codegen",

        // Named, because nothing else would fail when the key is left out.
        "timeouts.idle",

        // Named, because without the key the child answers with relative paths and nothing else would fail.
        "filePaths",

        // The only way a model learns that a page offers tools.
        "webmcp",
    ];

    /// <summary>The config one session's child is started with.</summary>
    /// <param name="session">The session directory, in which every path of the config lies.</param>
    /// <param name="headed">Whether this launch has a window.</param>
    /// <param name="browser">
    /// The family from the session's own record. A profile belongs to the browser that made it, and
    /// nothing would report one browser being pointed at the other's.
    /// </param>
    /// <param name="transcript">
    /// Whether upstream writes <c>session.md</c>, a transcript of the calls, into the output directory.
    /// Upstream calls it <c>saveSession</c>; it is no Playwright trace.
    /// </param>
    /// <param name="run">The settings the caller gave for this launch.</param>
    /// <param name="hiddenUserAgent">
    /// The user agent a Chromium of this build sends with a window, or <see langword="null"/> when it could
    /// not be had. Used for a hidden Chromium only.
    /// </param>
    /// <param name="machineTimeZone">This machine's time zone, or <see langword="null"/> to read it here.</param>
    /// <param name="look">The person's monitor and theme, or <see langword="null"/> to read them from Windows here.</param>
    /// <returns>The bytes to write, and every key they carry.</returns>
    public static GeneratedConfig ForSession(
        SessionPath session,
        bool headed,
        string browser,
        bool transcript,
        RunOptions run,
        string? hiddenUserAgent = null,
        string? machineTimeZone = null,
        WindowsLook? look = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentException.ThrowIfNullOrWhiteSpace(browser);

        look ??= WindowsLook.Read();

        // A name this Playwright does not have is refused where a call is read, so this is one of its own.
        var device = run.Device is { } named
            ? DeviceCatalogue.Find(named) ?? throw new ArgumentException($"'{named}' is not a device this Playwright knows.", nameof(run))
            : null;

        var output = Path.Combine(session.FullPath, SessionLayout.OutputFolderName);

        return Generate(new BrowserConfigurationRequest
        {
            Browser = browser,
            Headless = !headed,
            UserDataDirectory = Path.Combine(session.FullPath, SessionLayout.ProfileFolderName),
            OutputDirectory = output,
            DownloadsDirectory = Path.Combine(session.FullPath, SessionLayout.DownloadsFolderName),
            Capabilities = GrantedCapabilities,
            SaveSession = transcript,
            Viewport = run.Viewport,
            Device = device,
            StartsOnAnAppPage = DeviceTabs.Concern(browser, run),
            Screen = device is null ? ScreenFor(browser, headed, run.Viewport, look.Monitor) : null,
            ColorScheme = look.ColorScheme,
            Locale = run.Locale,
            TimeZone = run.TimeZone,
            MachineTimeZone = machineTimeZone ?? HostTimeZone,
            IgnoreHttpsErrors = run.IgnoreHttpsErrors,

            // Only a hidden Chromium needs the user agent of a visible one. A device's own is given with a
            // window as well, so that what Chromium sends before a page exists says the same as the page.
            // Firefox has no such switch and needs none.
            UserAgent = IsFirefox(browser) ? null : device is not null ? device.UserAgent : headed ? null : hiddenUserAgent,

            HarPath = run.CaptureNetwork ? Path.Combine(output, NewHarName(DateTimeOffset.Now)) : null,
        });
    }

    /// <summary>A new name for the archive of one launch, which says when it started.</summary>
    /// <remarks>
    /// The whole archive is written over the file it is given when the context closes, so with a name that was
    /// there before a resumed session would destroy the capture of an earlier run. The time alone does not
    /// prevent that: a clock shows the same time twice when summer time ends or when it is set back.
    /// </remarks>
    internal static string NewHarName(DateTimeOffset started) =>
        $"network-{started.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture)}-{Guid.NewGuid().ToString("N")[..8]}{HarExtension}";

    /// <summary>
    /// The config of the run in which Chromium keeps a session's tabs for a phone or a tablet: the
    /// session's own profile and folders, no window, and none of the session's pages
    /// (<see cref="DeviceTabs.KeepAsync"/>).
    /// </summary>
    public static GeneratedConfig ForTheTabsOfADevice(SessionPath session)
    {
        ArgumentNullException.ThrowIfNull(session);

        return Generate(new BrowserConfigurationRequest
        {
            Headless = true,
            UserDataDirectory = Path.Combine(session.FullPath, SessionLayout.ProfileFolderName),
            OutputDirectory = Path.Combine(session.FullPath, SessionLayout.OutputFolderName),
            DownloadsDirectory = Path.Combine(session.FullPath, SessionLayout.DownloadsFolderName),
            Capabilities = GrantedCapabilities,
            StartsOnAnAppPage = true,
        });
    }

    /// <summary>The screen a page of one launch is told, or <see langword="null"/> where the launch gives none.</summary>
    /// <remarks>
    /// <para>
    /// The person's main monitor, where it is larger than the page in both directions. Playwright
    /// otherwise tells a Chromium page that the screen is exactly as large as the page, which only a
    /// full-screen window has. A monitor that is not larger is not given, because no real page is larger
    /// than its screen.
    /// </para>
    /// <para>
    /// A Firefox with a window gets none, because it then answers with the monitor itself and takes the
    /// taskbar off, as the person's own Firefox does. A hidden Firefox always gets one: without it, it
    /// answers 1366x768 under a page of 1920x1080, whatever the monitor is
    /// (internals/kb/firefox.md).
    /// </para>
    /// </remarks>
    /// <param name="browser">The family, as upstream names it.</param>
    /// <param name="headed">Whether this launch has a window.</param>
    /// <param name="viewport">The page's size.</param>
    /// <param name="monitor">The main monitor's size, or <see langword="null"/> where there is none to read.</param>
    /// <returns>The screen in the page's own pixels, each of which is a physical one.</returns>
    public static ViewportSize? ScreenFor(string browser, bool headed, ViewportSize viewport, ViewportSize? monitor)
    {
        ArgumentNullException.ThrowIfNull(viewport);

        var larger = monitor is not null && monitor.Width > viewport.Width && monitor.Height > viewport.Height;

        return IsFirefox(browser)
            ? headed ? null : larger ? monitor : viewport
            : larger ? monitor : null;
    }

    /// <summary>Writes a generated config over whatever is at the path, and makes the directories it names.</summary>
    public static async Task WriteToAsync(string path, GeneratedConfig config)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(config);

        // All directories in one item on the file-system thread.
        await FileSystemThread.RunAsync(() =>
        {
            foreach (var directory in config.Directories)
            {
                _ = FileSystemThread.Here.CreateDirectory(directory);
            }
        }).ConfigureAwait(false);

        await File.WriteAllBytesAsync(path, config.Json).ConfigureAwait(false);
    }

    /// <summary>Builds the config's bytes and the list of the keys they carry.</summary>
    /// <exception cref="ArgumentException">A path is relative.</exception>
    public static GeneratedConfig Generate(BrowserConfigurationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        Absolute(request.UserDataDirectory, nameof(request.UserDataDirectory));
        Absolute(request.OutputDirectory, nameof(request.OutputDirectory));
        Absolute(request.DownloadsDirectory, nameof(request.DownloadsDirectory));

        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = true,

            // A person may read the file, and the default encoder escapes characters a Windows path may contain.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();

            writer.WriteStartObject("browser");
            writer.WriteString("browserName", request.Browser);
            writer.WriteString("userDataDir", request.UserDataDirectory);

            writer.WriteStartObject("launchOptions");

            if (IsFirefox(request.Browser))
            {
                // Keeps Windows from starting this Firefox again after a restart, with no session that knows it.
                //
                // Playwright hands these preferences over once the browser has started, and writes no user.js. One
                // that Firefox reads at run time, as this one, holds before the first page. One that it reads only
                // at its start holds from the profile's second launch, from what the first left in prefs.js
                // (internals/kb/firefox.md).
                writer.WriteStartObject("firefoxUserPrefs");
                writer.WriteBoolean(FirefoxProfile.RestartRegistrationPreference, false);

                // No prompt to save a password. Read at run time.
                writer.WriteBoolean(FirefoxProfile.RememberSignonsPreference, false);

                // A window that no click asked for is stopped. Read at run time.
                writer.WriteBoolean(FirefoxPopupBlockingPreference, true);

                // The session restore. Firefox decides what to restore before these arrive, so a launch restores by
                // what the launch before it left in prefs.js.
                foreach (var (name, value) in FirefoxSessionRestorePreferences)
                {
                    writer.WriteBoolean(name, value);
                }

                // WebMCP; see FirefoxWebMcpPreferences.
                foreach (var (name, value) in FirefoxWebMcpPreferences)
                {
                    writer.WriteBoolean(name, value);
                }

                writer.WriteEndObject();
            }
            else
            {
                writer.WriteString("channel", Channel);

                writer.WriteStartArray("args");

                foreach (var argument in ChromiumArguments)
                {
                    writer.WriteStringValue(argument);
                }

                // The browser's own switch and not Playwright's override per page, which comes too late for the
                // first requests of a restored tab. See HeadedUserAgent.
                if (request.UserAgent is { } userAgent)
                {
                    writer.WriteStringValue(HeadedUserAgent.Switch + userAgent);
                }

                // For the same reason; see AcceptLanguageSwitch.
                writer.WriteStringValue(AcceptLanguageSwitch + request.Locale);

                // At a phone's or a tablet's launch Playwright closes the first page, which must not be one of the
                // session's tabs. See DeviceTabs.
                if (request.StartsOnAnAppPage)
                {
                    writer.WriteStringValue(DeviceTabs.FirstPageArgument);
                }

                writer.WriteEndArray();
            }

            // Written for Firefox too, empty, so that browser_get_config can read the key back.
            // See DefaultPageArgument for why the two families differ.
            writer.WriteStartArray("ignoreDefaultArgs");

            if (!IsFirefox(request.Browser))
            {
                writer.WriteStringValue(DefaultPageArgument);

                // Without it Chromium stops a window that no click asked for.
                writer.WriteStringValue(PopupsAllowedSwitch);
            }

            writer.WriteEndArray();

            writer.WriteBoolean("headless", request.Headless);
            writer.WriteString("downloadsPath", request.DownloadsDirectory);
            writer.WriteEndObject();

            // Upstream passes this object straight to Playwright's launchPersistentContext, so its keys are
            // Playwright's and its own config.d.ts names none of them.
            writer.WriteStartObject("contextOptions");

            // With a device the browser server takes the size from the device's name (ChildLaunch).
            if (request.Device is null)
            {
                writer.WriteStartObject("viewport");
                writer.WriteNumber("width", request.Viewport.Width);
                writer.WriteNumber("height", request.Viewport.Height);
                writer.WriteEndObject();
            }

            // The person's monitor, where this launch gives one; see ScreenFor.
            if (request.Screen is { } screen)
            {
                writer.WriteStartObject("screen");
                writer.WriteNumber("width", screen.Width);
                writer.WriteNumber("height", screen.Height);
                writer.WriteEndObject();
            }

            // The theme Windows shows apps in. Left out, a page is told light while a Chromium's first request
            // can say dark. browser_emulate_media still changes it for a page.
            writer.WriteString("colorScheme", request.ColorScheme);

            writer.WriteString("locale", request.Locale);

            // Left out for a Firefox session in the machine's own zone; see
            // BrowserConfigurationRequest.MachineTimeZone.
            if (request.TimeZone is { } zone
                && !(IsFirefox(request.Browser) && string.Equals(zone, request.MachineTimeZone, StringComparison.Ordinal)))
            {
                writer.WriteString("timezoneId", zone);
            }

            writer.WriteBoolean("ignoreHTTPSErrors", request.IgnoreHttpsErrors);

            // Chromium only: Firefox exits on the name clipboard-read; see Permissions.
            if (!IsFirefox(request.Browser))
            {
                writer.WriteStartArray("permissions");

                foreach (var permission in Permissions)
                {
                    writer.WriteStringValue(permission);
                }

                writer.WriteEndArray();
            }

            if (request.HarPath is { } har)
            {
                // Needed for a complete archive: a request that a service worker answers from its cache never
                // reaches the network layer the archive is written from. It changes what a site does, which the
                // argument's description tells.
                writer.WriteString("serviceWorkers", "block");

                writer.WriteStartObject("recordHar");
                writer.WriteString("path", har);

                // Minimal leaves the response bodies out.
                writer.WriteString("mode", "full");

                // Attach writes the bodies as separate files beside the archive.
                writer.WriteString("content", "embed");
                writer.WriteEndObject();
            }

            writer.WriteEndObject();

            writer.WriteEndObject();

            if (request.Capabilities.Count is not 0)
            {
                writer.WriteStartArray("capabilities");

                foreach (var capability in request.Capabilities)
                {
                    writer.WriteStringValue(capability);
                }

                writer.WriteEndArray();
            }

            writer.WriteString("outputDir", request.OutputDirectory);
            writer.WriteBoolean("saveSession", request.SaveSession);

            // Written although it is upstream's default, and there is no way to ask for true: it is all that
            // keeps a caller's path inside the session's output folder. See the remarks of this class.
            writer.WriteBoolean(AllowUnrestrictedFileAccessKey, false);

            writer.WriteStartObject("console");
            writer.WriteString("level", ConsoleLevel);
            writer.WriteEndObject();

            // Off: boxes made a snapshot 66 percent larger in @playwright/mcp 0.0.82, and browser_snapshot
            // returns it inline.
            // A model that needs coordinates passes boxes: true on that one call, which the notes on the
            // browser_mouse_*_xy tools tell it.
            writer.WriteStartObject("snapshot");
            writer.WriteBoolean("boxes", false);
            writer.WriteEndObject();

            // See Codegen.
            writer.WriteString("codegen", Codegen);

            // See FilePaths. The one key here that upstream's config.d.ts does not declare.
            writer.WriteString("filePaths", FilePaths);

            // Zero, so that BrowserAI's own countdown is the only one; see NoIdleTimeout.
            writer.WriteStartObject("timeouts");
            writer.WriteNumber("idle", NoIdleTimeout);
            writer.WriteEndObject();

            // Lets a page add its own tools to the child's list, and their names and descriptions to every
            // snapshot. That is text of a page reaching a model, and it is also the only list a model has of the
            // tools it can call through browserai_page_tool. Written although it is upstream's default, so that
            // a change of that default does not take the tools away unseen.
            writer.WriteBoolean("webmcp", true);

            writer.WriteEndObject();
        }

        var json = buffer.ToArray();

        return new GeneratedConfig
        {
            Browser = request.Browser,
            ProfileDirectory = request.UserDataDirectory,
            Device = request.Device?.Name,
            HarPath = request.HarPath,
            Json = json,
            Opinions = Flatten(json),
            Directories =
            [
                request.UserDataDirectory,
                request.OutputDirectory,
                request.DownloadsDirectory,

                // The archive's folder too, so that a missing one cannot fail the launch.
                .. request.HarPath is { } archive && Path.GetDirectoryName(archive) is { Length: > 0 } folder
                    ? new[] { folder }
                    : [],
            ],
        };
    }

    /// <summary>Whether a family name is Firefox's.</summary>
    public static bool IsFirefox(string browser) =>
        string.Equals(browser, ProvisionedBrowsers.Firefox, StringComparison.OrdinalIgnoreCase);

    private static void Absolute(string path, string name)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException(
                $"'{path}' is not absolute, and every path in a generated config must be: upstream resolves a relative one against the config file's directory, which is not where the caller meant.",
                name);
        }
    }

    /// <summary>Every leaf of the config as a dotted path and its value, which the round trip looks up in the child's answer.</summary>
    /// <remarks>Read back out of the bytes, so that the list cannot claim a key the file does not carry.</remarks>
    private static List<ConfigOpinion> Flatten(byte[] json)
    {
        var opinions = new List<ConfigOpinion>();
        Walk(JsonNode.Parse(json)!.AsObject(), string.Empty, opinions);
        return opinions;
    }

    private static void Walk(JsonObject node, string prefix, List<ConfigOpinion> opinions)
    {
        foreach (var (name, value) in node)
        {
            var path = prefix.Length is 0 ? name : $"{prefix}.{name}";

            if (value is JsonObject nested)
            {
                Walk(nested, path, opinions);
            }
            else if (value is not null)
            {
                // An array is one value: upstream replaces it whole, and a check per element would pass a list that
                // was merged with something else.
                opinions.Add(new ConfigOpinion(path, value));
            }
        }
    }
}

/// <summary>What one child's config is for.</summary>
internal sealed record BrowserConfigurationRequest
{
    /// <summary>The browser family, as upstream names it.</summary>
    public string Browser { get; init; } = BrowserConfiguration.BrowserName;

    /// <summary>Whether the browser runs without a window.</summary>
    /// <remarks>Always written: on Windows upstream takes an absent key for a window.</remarks>
    public required bool Headless { get; init; }

    /// <summary>The browser profile directory. Absolute.</summary>
    public required string UserDataDirectory { get; init; }

    /// <summary>Where the child writes its files. Absolute.</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>Where the browser puts downloads. Absolute.</summary>
    public required string DownloadsDirectory { get; init; }

    /// <summary>The capabilities to enable beside the <c>core</c> ones, which are always on.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>Whether upstream writes its transcript into the output directory.</summary>
    public bool SaveSession { get; init; }

    /// <summary>The size every page gets.</summary>
    public ViewportSize Viewport { get; init; } = BrowserConfiguration.DefaultViewport;

    /// <summary>The screen a page is told, or <see langword="null"/> to leave it to upstream: see <see cref="BrowserConfiguration.ScreenFor"/>.</summary>
    public ViewportSize? Screen { get; init; }

    /// <summary>The device the launch acts as, whose size, sharpness and touch the browser server takes from its name, or <see langword="null"/>.</summary>
    public Device? Device { get; init; }

    /// <summary>Whether a Chromium's first page is an empty app window's and no tab: see <see cref="DeviceTabs"/>.</summary>
    public bool StartsOnAnAppPage { get; init; }

    /// <summary>The theme a page is told, <c>light</c> or <c>dark</c>: see <see cref="WindowsLook"/>.</summary>
    public string ColorScheme { get; init; } = WindowsLook.Read().ColorScheme;

    /// <summary>The BCP-47 locale the browser reports and formats with.</summary>
    public string Locale { get; init; } = BrowserConfiguration.HostLocale;

    /// <summary>The IANA time zone the browser reports, or <see langword="null"/> to leave upstream's default.</summary>
    public string? TimeZone { get; init; } = BrowserConfiguration.HostTimeZone;

    /// <summary>
    /// This machine's time zone. A Firefox session in this zone gets no <c>timezoneId</c>, because its
    /// browser is in it already.
    /// </summary>
    /// <remarks>
    /// Playwright's Firefox takes a zone only under the name Firefox lists, and Windows keeps older names
    /// for some: in <c>firefox-1588</c>, <c>Asia/Calcutta</c> and <c>Europe/Kiev</c> end every browser call
    /// with "Invalid timezone ID". Without the key Firefox reports the machine's zone under its own
    /// name for it. Chromium takes every name Windows gives, so it always gets the key. A property, so that
    /// a test can be a machine in another country.
    /// </remarks>
    public string? MachineTimeZone { get; init; } = BrowserConfiguration.HostTimeZone;

    /// <summary>Whether TLS errors are ignored for every page.</summary>
    public bool IgnoreHttpsErrors { get; init; }

    /// <summary>The user agent for Chromium's <c>--user-agent</c> switch, or <see langword="null"/> to leave the browser's own.</summary>
    public string? UserAgent { get; init; }

    /// <summary>Where the HTTP Archive goes, or <see langword="null"/> for no capture. Each launch needs a path of its own.</summary>
    public string? HarPath { get; init; }
}

/// <summary>The size of a page, in CSS pixels.</summary>
internal sealed record ViewportSize(int Width, int Height)
{
    /// <summary>The smallest a side may be. A page of a few pixels lays out as nothing and gives an empty screenshot.</summary>
    public const int Smallest = 200;

    /// <summary>The largest a side may be. Nothing scales a screenshot down, and the API refuses one that is larger.</summary>
    public const int Largest = 4096;

    /// <summary>The size as a caller writes it, <c>WIDTHxHEIGHT</c>.</summary>
    public override string ToString() =>
        $"{Width.ToString(CultureInfo.InvariantCulture)}x{Height.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Reads a size written as <c>WIDTHxHEIGHT</c>, and refuses one outside the bounds above.</summary>
    public static bool TryParse(string? text, out ViewportSize size)
    {
        size = BrowserConfiguration.DefaultViewport;

        if (text is null)
        {
            return false;
        }

        var parts = text.Split('x', StringSplitOptions.TrimEntries);

        if (parts.Length is not 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var width)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var height)
            || width is < Smallest or > Largest
            || height is < Smallest or > Largest)
        {
            return false;
        }

        size = new ViewportSize(width, height);
        return true;
    }
}

/// <summary>The settings a caller gives one launch of a session. Another launch of the same session may have others.</summary>
internal sealed record RunOptions
{
    /// <summary>What a call that named no setting gets, as this machine is now.</summary>
    public static RunOptions Default => new();

    /// <summary>The size every page gets.</summary>
    public ViewportSize Viewport { get; init; } = BrowserConfiguration.DefaultViewport;

    /// <summary>The BCP-47 locale, by default the machine's.</summary>
    public string Locale { get; init; } = BrowserConfiguration.HostLocale;

    /// <summary>The IANA time zone, by default the machine's.</summary>
    public string? TimeZone { get; init; } = BrowserConfiguration.HostTimeZone;

    /// <summary>
    /// The device this run acts as, by Playwright's name for it (<see cref="DeviceCatalogue"/>), or
    /// <see langword="null"/> for none. With one, <see cref="Viewport"/> is not used.
    /// </summary>
    public string? Device { get; init; }

    /// <summary>Whether TLS errors are ignored.</summary>
    public bool IgnoreHttpsErrors { get; init; }

    /// <summary>Whether this launch writes an HTTP Archive.</summary>
    public bool CaptureNetwork { get; init; }
}

/// <summary>A generated config: the bytes, and every key in them.</summary>
internal sealed record GeneratedConfig
{
    /// <summary>The browser family this config selects.</summary>
    public required string Browser { get; init; }

    /// <summary>The device the browser server is started as, by Playwright's name, or <see langword="null"/>.</summary>
    /// <remarks>It has no key in the file: <see cref="ChildLaunch.CreateAsync"/> passes it as <c>--device</c>.</remarks>
    public string? Device { get; init; }

    /// <summary>The profile directory this config points the browser at.</summary>
    public required string ProfileDirectory { get; init; }

    /// <summary>Where this launch's HTTP Archive goes, or <see langword="null"/> when nothing is captured.</summary>
    /// <remarks><c>browserai_init</c> tells the caller this path, because the archive holds credentials in plain text.</remarks>
    public string? HarPath { get; init; }

    /// <summary>The file's bytes, UTF-8, no BOM.</summary>
    public required byte[] Json { get; init; }

    /// <summary>Every leaf key and its value, for the <c>browser_get_config</c> round trip.</summary>
    public required IReadOnlyList<ConfigOpinion> Opinions { get; init; }

    /// <summary>The directories this config names, which must exist before the child starts.</summary>
    public required IReadOnlyList<string> Directories { get; init; }
}

/// <summary>One generated key, as a dotted path, and the value BrowserAI wrote.</summary>
internal sealed record ConfigOpinion(string Path, JsonNode Value);
