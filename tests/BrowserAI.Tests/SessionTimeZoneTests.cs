// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The time zone of a session whose caller names none: this machine's, by the name the browsers give it in
/// this country. A Firefox session is then left to the browser itself.
/// </summary>
/// <remarks>
/// A Windows time zone spans countries, so without the country a machine in Finland is given
/// <c>Europe/Kiev</c>. Playwright's Firefox starts only with a name on Firefox's own list, on which
/// <c>Europe/Kiev</c> and <c>Asia/Calcutta</c> do not stand, and refuses others with "Invalid timezone ID".
/// Another country is tested through the config and never by changing the zone of this machine.
/// </remarks>
internal sealed class SessionTimeZoneTests
{
    private const string TimeZoneKey = "browser.contextOptions.timezoneId";

    /// <summary>
    /// The names are those of Unicode's <c>windowsZones</c>, which Windows and the browsers read. The last three
    /// fall back to the name for the world. When Windows moves to a newer name, such as <c>Asia/Kolkata</c>, a
    /// pair fails here, and then the pair has to change.
    /// </summary>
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

    [Test]
    public async Task AWindowsTimeZoneThatDoesNotExistHasNoName()
    {
        await Assert.That(BrowserConfiguration.IanaNameOf("No Such Standard Time", "NL")).IsNull();
        await Assert.That(BrowserConfiguration.IanaNameOf("No Such Standard Time", null)).IsNull();
    }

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

        // A zone that is not the machine's reaches both, also when the machine's own zone has no name.
        await Assert.That(zoneOf(ProvisionedBrowsers.Firefox, Tokyo, India)).IsEqualTo(Tokyo);
        await Assert.That(zoneOf(ProvisionedBrowsers.Chromium, Tokyo, India)).IsEqualTo(Tokyo);
        await Assert.That(zoneOf(ProvisionedBrowsers.Firefox, Tokyo, null)).IsEqualTo(Tokyo);

        await Assert.That(zoneOf(ProvisionedBrowsers.Firefox, null, null)).IsNull();
        await Assert.That(zoneOf(ProvisionedBrowsers.Chromium, null, null)).IsNull();
    }

    /// <summary>
    /// The background that opens sessions outlives a journey, so the machine's zone and region are read for each
    /// session. The comparison that leaves the key out for Firefox has to use the same reading.
    /// </summary>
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
    /// .NET hands out the same <see cref="TimeZoneInfo"/> until its copy is dropped. A test cannot change this
    /// machine's zone, so what is seen here is that the copy is renewed.
    /// </summary>
    /// <remarks>
    /// <c>CultureInfo.ClearCachedData</c> drops the zone as well as <c>TimeZoneInfo.ClearCachedData</c>, so this
    /// passes with either of the two.
    /// </remarks>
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
    /// The same for the zone in which BrowserAI's page and its update notice write a time.
    /// </summary>
    [Test]
    public async Task TheZoneAPersonReadsATimeInIsReadAfresh()
    {
        var before = TimeZoneInfo.Local;
        var read = LocalZone.Read();

        await Assert.That(ReferenceEquals(before, read)).IsFalse().Because(".NET still hands out the zone it read before");
        await Assert.That(read.HasSameRules(before)).IsTrue();
    }

    /// <summary>
    /// The published binary is compiled ahead of time and this process is not, so this shows that the region is
    /// read there too. Where the region has no name of its own for the zone, it shows nothing about that.
    /// </summary>
    [Test]
    [Property("Ring", "Program")]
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
    /// The clock is compared on every machine, and the name only where Firefox lists the one that Windows gives.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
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
