// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The time zone a session has when its caller names none: this machine's, under the name the
/// browsers give it here, and in a Firefox session left to the browser itself.
/// </summary>
/// <remarks>
/// <para>
/// <b>Two defects, both found and measured on 2026-12-26.</b> A Windows time zone spans
/// countries, and the conversion was made without the country, so a machine in Finland was
/// given <c>Europe/Kiev</c>. And Playwright's Firefox starts only with a name on Firefox's own
/// list, which <c>Europe/Kiev</c> and <c>Asia/Calcutta</c> are not: a Firefox session with
/// default settings opened no page on such a machine, <i>"Invalid timezone ID"</i>.
/// </para>
/// <para>
/// <b>A machine in another country is a config here and never a running browser</b>, because
/// the zone of this machine is its owner's. The real session holds the other half: a Firefox
/// started without the key is in the machine's zone.
/// </para>
/// </remarks>
internal sealed class SessionTimeZoneTests
{
    private const string TimeZoneKey = "browser.contextOptions.timezoneId";

    /// <summary>
    /// A Windows time zone is named for its region, and by the name it has for the world where
    /// the region has none of its own.
    /// </summary>
    /// <remarks>
    /// <b>The names are those of Unicode's <c>windowsZones</c>, which Windows' ICU and the
    /// browsers' read</b>, written here and derived from nothing in the product. The last three
    /// are the ways back to the world's name: a region with no name of its own, no region at
    /// all, and letters that are no region. A Windows whose ICU has moved on to a newer name,
    /// <c>Asia/Kolkata</c>, turns a pair red, and then it is the pair that changes.
    /// </remarks>
    /// <param name="windowsId">The Windows zone.</param>
    /// <param name="region">The region, or <see langword="null"/>.</param>
    /// <param name="expected">Its name there.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments("FLE Standard Time", "FI", "Europe/Helsinki")]
    [Arguments("FLE Standard Time", "UA", "Europe/Kiev")]
    [Arguments("India Standard Time", "IN", "Asia/Calcutta")]
    [Arguments("SE Asia Standard Time", "VN", "Asia/Saigon")]
    [Arguments("W. Europe Standard Time", "NL", "Europe/Amsterdam")]
    [Arguments("Romance Standard Time", "BE", "Europe/Brussels")]
    [Arguments("W. Europe Standard Time", "US", "Europe/Berlin")]
    [Arguments("W. Europe Standard Time", null, "Europe/Berlin")]
    [Arguments("W. Europe Standard Time", "XX", "Europe/Berlin")]
    public async Task AWindowsTimeZoneIsNamedForItsRegionAndElseForTheWorld(string windowsId, string? region, string expected) =>
        await Assert.That(BrowserConfiguration.IanaNameOf(windowsId, region)).IsEqualTo(expected);

    /// <summary>A zone Windows does not have has no name, with a region and without one.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AWindowsTimeZoneThatDoesNotExistHasNoName()
    {
        await Assert.That(BrowserConfiguration.IanaNameOf("No Such Standard Time", "NL")).IsNull();
        await Assert.That(BrowserConfiguration.IanaNameOf("No Such Standard Time", null)).IsNull();
    }

    /// <summary>
    /// On a machine whose own zone Firefox does not take by Windows' name, a Firefox session
    /// in that zone is started without the key and a Chromium one with it; and in any other
    /// zone both are started with it.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFirefoxSessionInTheMachinesOwnZoneIsStartedWithoutTheKeyAndEveryOtherSessionWithIt()
    {
        var root = Path.Combine(await ScratchRoot.PathAsync(), $"zone-config-{Guid.NewGuid():N}");

        string? zoneOf(string browser, string? zone, string? machine) =>
            BrowserConfiguration.Generate(new BrowserConfigurationRequest
            {
                Browser = browser,
                Headless = true,
                UserDataDirectory = Path.Combine(root, "profile"),
                OutputDirectory = Path.Combine(root, "output"),
                DownloadsDirectory = Path.Combine(root, "downloads"),
                TimeZone = zone,
                MachineTimeZone = machine,
            }).Opinions.SingleOrDefault(opinion => opinion.Path == TimeZoneKey)?.Value.GetValue<string>();

        const string India = "Asia/Calcutta";
        const string Tokyo = "Asia/Tokyo";

        await Assert.That(zoneOf(ProvisionedBrowsers.Firefox, India, India)).IsNull();
        await Assert.That(zoneOf(ProvisionedBrowsers.Chromium, India, India)).IsEqualTo(India);

        // A zone that is not the machine's reaches both, and so does one on a machine whose own
        // zone has no name.
        await Assert.That(zoneOf(ProvisionedBrowsers.Firefox, Tokyo, India)).IsEqualTo(Tokyo);
        await Assert.That(zoneOf(ProvisionedBrowsers.Chromium, Tokyo, India)).IsEqualTo(Tokyo);
        await Assert.That(zoneOf(ProvisionedBrowsers.Firefox, Tokyo, null)).IsEqualTo(Tokyo);

        await Assert.That(zoneOf(ProvisionedBrowsers.Firefox, null, null)).IsNull();
        await Assert.That(zoneOf(ProvisionedBrowsers.Chromium, null, null)).IsNull();
    }

    /// <summary>
    /// A session opened after the machine moved to another time zone and region is in the new
    /// one, and a Firefox session that asks by name for the zone the machine left is given it.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28.</b> The zone and the locale were read once for each process, and the
    /// background that opens the sessions outlives a journey. The Firefox half failed twice over:
    /// the key is left out for a session in the machine's own zone, and that comparison was made
    /// with the zone the machine had left.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASessionOpenedAfterTheMachineMovedIsInTheZoneTheMachineIsInNow()
    {
        const string Left = "Asia/Tokyo";
        const string Arrived = "America/New_York";

        var machine = new HostRegion("ja-JP", Left);

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, hostRegion: () => machine);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        await InstallationMarker.WriteAsync(Path.Combine(sessions.Environment.Paths.BrowsersDirectory, $"firefox-{BrowserAiPaths.FirefoxRevision}"));

        async Task<(string? Zone, string? Locale)> openedAsync(string name, string browser, string? zone = null)
        {
            var arguments = new JsonObject
            {
                ["directory"] = Path.Combine(sessions.Root, name),
                ["purpose"] = "a session whose time zone the suite reads from its config",
                ["browser"] = browser,
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            };

            if (zone is not null)
            {
                arguments["timezone"] = zone;
            }

            _ = await AnsweredAsync(rig, SessionToolSurface.Init, arguments);

            var launched = sessions.Launches[^1].Arguments.ToList();
            var options = JsonNode.Parse(await File.ReadAllTextAsync(launched[launched.IndexOf("--config") + 1]))!["browser"]!["contextOptions"]!;

            return ((string?)options["timezoneId"], (string?)options["locale"]);
        }

        await Assert.That(await openedAsync("before", ProvisionedBrowsers.Chromium)).IsEqualTo((Left, "ja-JP"));

        machine = new HostRegion("en-US", Arrived);

        await Assert.That(await openedAsync("after", ProvisionedBrowsers.Chromium)).IsEqualTo((Arrived, "en-US"))
            .Because("the machine moved before this session was opened");

        await Assert.That(await openedAsync("after-firefox", ProvisionedBrowsers.Firefox)).IsEqualTo((null, "en-US"))
            .Because("a Firefox session in the machine's own zone is left to the browser");

        await Assert.That(await openedAsync("after-firefox-asked", ProvisionedBrowsers.Firefox, Left)).IsEqualTo((Left, "en-US"))
            .Because("the zone asked for is no longer the machine's, so Firefox has to be told");
    }

    /// <summary>
    /// What is read when a session opens is what Windows says at that moment, and not the copy
    /// .NET made earlier.
    /// </summary>
    /// <remarks>
    /// <b>The copy is seen being renewed, because this machine's zone cannot be changed by a
    /// run</b>: .NET hands out the same <see cref="TimeZoneInfo"/> until its copy is dropped, and
    /// a new one after that. Nothing here says what a running process is told when Windows' zone
    /// really changes. Seen red on 2026-12-28 with both lines of <see cref="HostRegion.Read"/>
    /// that drop a copy taken out, and green with <c>TimeZoneInfo.ClearCachedData</c> alone taken
    /// out, because <c>CultureInfo.ClearCachedData</c> drops the zone as well.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ReadingTheMachinesZoneDropsTheCopyDotNetKeeps()
    {
        var before = TimeZoneInfo.Local;
        var read = HostRegion.Read();

        await Assert.That(ReferenceEquals(before, TimeZoneInfo.Local)).IsFalse()
            .Because(".NET still hands out the zone it read before");
        await Assert.That(read).IsEqualTo(new HostRegion(BrowserConfiguration.HostLocale, BrowserConfiguration.HostTimeZone));
    }

    /// <summary>
    /// The zone a time on BrowserAI's page and on its update notice is written in is the one
    /// Windows says at that moment, and a time turned to local after it follows.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28</b>, seen the way <see cref="ReadingTheMachinesZoneDropsTheCopyDotNetKeeps"/>
    /// sees it, and with the same limit: a run cannot change this machine's zone.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheZoneAPersonReadsATimeInIsReadAfresh()
    {
        var before = TimeZoneInfo.Local;
        var read = LocalZone.Read();

        await Assert.That(ReferenceEquals(before, read)).IsFalse().Because(".NET still hands out the zone it read before");
        await Assert.That(read.HasSameRules(before)).IsTrue();
    }

    /// <summary>
    /// The published binary's own tool list names this machine's zone by its region, on both
    /// tools that open a session.
    /// </summary>
    /// <remarks>
    /// <b>The binary is compiled ahead of time and this process is not</b>, so this is what
    /// shows that the region is read there too. The name is asked of the framework here and
    /// not of the product, and where the region has none of its own for the zone, this arm
    /// says nothing about the region.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ThePublishedToolListNamesThisMachinesZoneWithItsRegion()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        var local = TimeZoneInfo.Local;
        var expected = local.HasIanaId ? local.Id
            : TimeZoneInfo.TryConvertWindowsIdToIanaId(local.Id, RegionInfo.CurrentRegion.TwoLetterISORegionName, out var regional) ? regional
            : null;
        var tools = (await SliceRun.SharedAsync()).ToolList;

        foreach (var tool in new[] { SessionToolSurface.Init, SessionToolSurface.Resume })
        {
            var description = (string?)tools.Single(entry => (string?)entry!["name"] == tool)!["inputSchema"]!["properties"]!["timezone"]!["description"];

            await Assert.That(description).Contains(expected is null ? "could not be determined" : $"which is '{expected}'").Because(tool);
        }
    }

    /// <summary>
    /// Against a <b>real</b> Firefox: a session with default settings opens a page, and the
    /// page is in this machine's time zone.
    /// </summary>
    /// <remarks>
    /// <b>The clock is what every machine can hold it to.</b> The name is compared where
    /// Firefox lists the one Windows gives, and where it does not the page has Firefox's own
    /// name for the same zone.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AgainstARealFirefoxADefaultSessionIsInThisMachinesTimeZone()
    {
        await SuiteEnvironment.RequireProvisionedFirefoxAsync();

        using var site = LoopbackSite.Start();

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "firefox-default-zone");

        _ = await AnsweredAsync(rig, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a Firefox session with default settings whose zone the suite reads",
            ["browser"] = ProvisionedBrowsers.Firefox,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await AnsweredAsync(rig, "browser_navigate", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite opening a page to read its time zone",
            ["url"] = site.Url("zone"),
        });

        var year = DateTime.UtcNow.Year;
        var host = BrowserConfiguration.HostTimeZone;

        var read = await AnsweredAsync(rig, "browser_evaluate", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite reading the page's time zone",
            ["function"] = $"() => [new Date(Date.UTC({year}, 0, 1)).getTimezoneOffset(), new Date(Date.UTC({year}, 6, 1)).getTimezoneOffset(), Intl.supportedValuesOf('timeZone').includes('{host}') ? Intl.DateTimeFormat().resolvedOptions().timeZone : '{host}'].join(' ')",
        });

        // JavaScript counts the minutes from local time to UTC, so its sign is the other way round.
        string offset(int month) =>
            ((int)-TimeZoneInfo.Local.GetUtcOffset(new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero)).TotalMinutes).ToString(CultureInfo.InvariantCulture);

        await Assert.That(read).Contains($"\"{offset(1)} {offset(7)} {host}\"");
    }

    private static async Task<string> AnsweredAsync(McpTestHarness rig, string tool, JsonObject arguments)
    {
        var result = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

        var text = string.Concat((result["content"]?.AsArray() ?? []).Select(block => (string?)block?["text"] ?? string.Empty));

        await Assert.That((bool?)result["isError"]).IsNotEqualTo(true).Because($"{tool}: {text}");

        return text;
    }
}
